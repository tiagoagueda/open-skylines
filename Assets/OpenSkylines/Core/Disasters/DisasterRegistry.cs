using System;
using System.Collections.Generic;
using System.Reflection;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The disaster kinds the game knows, by id. <see cref="Default"/> finds
    /// every concrete <see cref="DisasterKind"/> with a parameterless
    /// constructor in the game's assemblies (those named "OpenSkylines*") the
    /// first time it is asked, so a new disaster only has to exist; code may
    /// also <see cref="Register"/> kinds (mods, tests). Kinds are kept in id
    /// order, so every machine walks them the same way.
    /// </summary>
    public sealed class DisasterRegistry
    {
        readonly SortedDictionary<string, DisasterKind> m_Kinds = new SortedDictionary<string, DisasterKind>(StringComparer.Ordinal);
        readonly List<DisasterKind> m_Ordered = new List<DisasterKind>();
        bool m_Discover;
        bool m_Discovered;

        /// <summary>An empty registry (tests); <paramref name="discover"/> makes it find the game's kinds on first use.</summary>
        public DisasterRegistry(bool discover = false) => m_Discover = discover;

        static DisasterRegistry s_Default;

        /// <summary>The game's registry: every kind in the game's assemblies, plus those registered.</summary>
        public static DisasterRegistry Default => s_Default ??= new DisasterRegistry(true);

        /// <summary>Every kind, in id order.</summary>
        public IReadOnlyList<DisasterKind> All
        {
            get
            {
                EnsureDiscovered();
                return m_Ordered;
            }
        }

        /// <summary>The kind with an id, or null.</summary>
        public DisasterKind Get(string id)
        {
            EnsureDiscovered();
            return id != null && m_Kinds.TryGetValue(id, out DisasterKind k) ? k : null;
        }

        /// <summary>Adds a kind, or replaces the one with its id.</summary>
        public void Register(DisasterKind kind)
        {
            if (kind == null) throw new ArgumentNullException(nameof(kind));
            if (string.IsNullOrEmpty(kind.Id)) throw new ArgumentException("A disaster kind needs an id.", nameof(kind));
            m_Kinds[kind.Id] = kind;
            Reorder();
        }

        public bool Unregister(string id)
        {
            if (id == null || !m_Kinds.Remove(id)) return false;
            Reorder();
            return true;
        }

        void Reorder()
        {
            m_Ordered.Clear();
            m_Ordered.AddRange(m_Kinds.Values);
        }

        void EnsureDiscovered()
        {
            if (!m_Discover || m_Discovered) return;
            m_Discovered = true;
            foreach (DisasterKind kind in Discover())
            {
                if (!m_Kinds.ContainsKey(kind.Id)) m_Kinds[kind.Id] = kind;
            }

            Reorder();
        }

        /// <summary>One of every concrete kind in the game's assemblies.</summary>
        public static List<DisasterKind> Discover()
        {
            var found = new List<DisasterKind>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name ?? string.Empty;
                if (!name.StartsWith("OpenSkylines", StringComparison.Ordinal) || name.Contains(".Tests")) continue;
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types;
                }

                foreach (Type t in types)
                {
                    if (t == null || t.IsAbstract || !typeof(DisasterKind).IsAssignableFrom(t) || t.GetConstructor(Type.EmptyTypes) == null) continue;
                    if (t.IsDefined(typeof(NotDiscoveredAttribute), false)) continue;
                    try
                    {
                        if (Activator.CreateInstance(t) is DisasterKind k && !string.IsNullOrEmpty(k.Id)) found.Add(k);
                    }
                    catch (Exception)
                    {
                        // A kind that cannot be made is left out.
                    }
                }
            }

            found.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return found;
        }

        /// <summary>Forgets the game's registry (a new session, tests): it is found again on next use.</summary>
        public static void ResetDefault() => s_Default = null;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => ResetDefault();
    }

    /// <summary>Keeps a kind out of <see cref="DisasterRegistry.Default"/>'s search (register it by hand instead).</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class NotDiscoveredAttribute : Attribute { }
}
