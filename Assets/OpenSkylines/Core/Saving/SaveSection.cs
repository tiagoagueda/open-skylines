using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Unity.Entities;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// One system's part of a saved game. Every system that keeps state (roads,
    /// traffic, zoning, utilities, people, the economy...) writes and reads its
    /// own section, so systems can be added, changed and versioned on their own.
    ///
    /// <para>To add one: subclass this, give it a unique <see cref="Id"/>
    /// (lower-case, "core.roads", "people.households"...), mark the class with
    /// <see cref="SaveSectionAttribute"/> and give it a parameterless
    /// constructor. It is found automatically, also in C# mods.</para>
    ///
    /// <para>Entities: list the components that make an entity yours in
    /// <see cref="OwnedComponents"/>. Every such entity gets a
    /// <see cref="PersistentId"/>, and when loading it already exists (with only
    /// its PersistentId) before any section reads, so references between
    /// sections resolve in any order: write them with
    /// <see cref="SaveWriter.WriteEntity"/>, read them with
    /// <see cref="SaveReader.ReadEntity"/>. Write your entities in
    /// <see cref="SaveWriter.Owned"/> order so the same city always saves to the
    /// same bytes.</para>
    ///
    /// <para>Changing what a section writes: bump <see cref="Version"/>, and
    /// either read the old layout in <see cref="Read"/> (the reader carries the
    /// version it was written with) or register a byte upgrade with
    /// <see cref="SaveMigrations.RegisterSection"/>.</para>
    /// </summary>
    public abstract class SaveSection
    {
        /// <summary>Unique, stable name of the section in the file.</summary>
        public abstract string Id { get; }

        /// <summary>Layout version this build writes. Starts at 1.</summary>
        public abstract int Version { get; }

        /// <summary>
        /// Read order, lowest first. Writing follows the same order. The map is
        /// 0, the clock 10, game settings 20, networks 100; systems that only
        /// read others' entities can keep the default.
        /// </summary>
        public virtual int Order => 1000;

        /// <summary>
        /// Components that mark an entity as this section's (any of them). Such
        /// entities are listed in the save, get persistent ids, and are
        /// destroyed before a load. Empty for sections that keep no entities
        /// (or only singletons that nothing refers to).
        /// </summary>
        public virtual ComponentType[] OwnedComponents => Array.Empty<ComponentType>();

        /// <summary>Writes this system's state.</summary>
        public abstract void Write(SaveWriter writer);

        /// <summary>Reads the state written by <see cref="Write"/> (of version <see cref="SaveReader.Version"/>).</summary>
        public abstract void Read(SaveReader reader);

        /// <summary>
        /// Called instead of <see cref="Read"/> when the save has no data for
        /// this section, for example a save made before the system existed.
        /// Set up the state of a new game here.
        /// </summary>
        public virtual void ReadMissing(SaveReader reader)
        {
        }
    }

    /// <summary>Marks a <see cref="SaveSection"/> to be found and used by every save and load.</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class SaveSectionAttribute : Attribute
    {
    }

    /// <summary>
    /// The sections every save is made of: those marked with
    /// <see cref="SaveSectionAttribute"/> in any loaded assembly, plus any
    /// registered at run time.
    /// </summary>
    public static class SaveRegistry
    {
        static List<SaveSection> s_Discovered;
        static readonly List<SaveSection> s_Registered = new List<SaveSection>();

        /// <summary>Every section, in read order (<see cref="SaveSection.Order"/>, then id).</summary>
        public static IReadOnlyList<SaveSection> Sections
        {
            get
            {
                s_Discovered ??= Discover();
                var all = new Dictionary<string, SaveSection>();
                foreach (SaveSection s in s_Discovered) all[s.Id] = s;
                foreach (SaveSection s in s_Registered) all[s.Id] = s;
                return Sort(all.Values);
            }
        }

        /// <summary>
        /// Adds a section (or replaces the one with the same id) until the
        /// returned handle is disposed. For mods that build sections at run
        /// time, and tests.
        /// </summary>
        public static IDisposable Register(SaveSection section)
        {
            if (section == null) throw new ArgumentNullException(nameof(section));
            s_Registered.Add(section);
            return new Handle(() => s_Registered.Remove(section));
        }

        public static SaveSection Find(string id) => Sections.FirstOrDefault(s => s.Id == id);

        public static List<SaveSection> Sort(IEnumerable<SaveSection> sections) =>
            sections.OrderBy(s => s.Order).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();

        static List<SaveSection> Discover()
        {
            var found = new List<SaveSection>();
            string core = typeof(SaveSection).Assembly.GetName().Name;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != core && assembly.GetReferencedAssemblies().All(a => a.Name != core))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                {
                    if (type.IsAbstract || !typeof(SaveSection).IsAssignableFrom(type) ||
                        type.GetCustomAttribute<SaveSectionAttribute>() == null || type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        continue;
                    }

                    found.Add((SaveSection)Activator.CreateInstance(type));
                }
            }

            return found;
        }

        sealed class Handle : IDisposable
        {
            Action m_Dispose;
            public Handle(Action dispose) => m_Dispose = dispose;

            public void Dispose()
            {
                m_Dispose?.Invoke();
                m_Dispose = null;
            }
        }

        internal static IDisposable MakeHandle(Action dispose) => new Handle(dispose);
    }
}
