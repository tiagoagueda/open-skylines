using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenSkylines.Commands;
using OpenSkylines.Core.Modding;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The entry point of a trusted C# plugin (#368). A package lists its
    /// assemblies under <c>assemblies</c> in its manifest; once the player has
    /// allowed exactly that code (<see cref="TrustedCode"/>), every public,
    /// non-abstract class implementing this with a public parameterless
    /// constructor is created, in order of full type name, and
    /// <see cref="OnLoad"/> is called. The code is not sandboxed: it is
    /// trusted to keep the simulation deterministic like the game's own (no
    /// wall clock, no unseeded randomness, state that matters saved in the
    /// world) and to change the world through commands.
    /// </summary>
    public interface ITrustedPlugin
    {
        /// <summary>When the game's packages load (a new game or an opened save). Do not issue commands here.</summary>
        void OnLoad(TrustedPluginContext context);

        /// <summary>When the game's packages are replaced. Systems added through the context are removed after this.</summary>
        void OnUnload();
    }

    /// <summary>What the game hands a trusted plugin.</summary>
    public sealed class TrustedPluginContext
    {
        readonly List<(ComponentSystemBase System, ComponentSystemGroup Group)> m_Systems = new List<(ComponentSystemBase, ComponentSystemGroup)>();

        public TrustedPluginContext(ModPackage package, World world, Action<string> log)
        {
            Package = package;
            World = world;
            m_Log = log;
        }

        readonly Action<string> m_Log;

        /// <summary>The plugin's package, to read its own files.</summary>
        public ModPackage Package { get; }

        public string PackageId => Package.Id;

        /// <summary>The simulation's world (null in tests without one).</summary>
        public World World { get; }

        /// <summary>Writes to the player log, prefixed with the package id.</summary>
        public void Log(string message) => m_Log?.Invoke($"{PackageId}: {message}");

        /// <summary>
        /// Queues a command for the next tick, issued for the game's host like
        /// a Lua plugin's (<see cref="PluginActors.Host"/>), so the host's
        /// offices decide whether it applies, as for a player's.
        /// </summary>
        public void Issue(ISimCommand command) => CommandQueue.Enqueue(command, PluginActors.Host);

        /// <summary>
        /// Creates a managed system and adds it to the simulation tick group
        /// (or <paramref name="group"/>), where it runs every tick until the
        /// plugin unloads. Late-loaded assemblies are not scanned for systems by
        /// Unity, so a plugin adds its systems this way.
        /// </summary>
        public T AddSystem<T>(ComponentSystemGroup group = null) where T : ComponentSystemBase =>
            (T)AddSystem(typeof(T), group);

        public ComponentSystemBase AddSystem(Type systemType, ComponentSystemGroup group = null)
        {
            if (World == null)
            {
                throw new InvalidOperationException("there is no simulation world to add a system to");
            }

            ComponentSystemBase system = World.GetOrCreateSystemManaged(systemType);
            group ??= World.GetOrCreateSystemManaged<SimulationTickGroup>();
            group.AddSystemToUpdateList(system);
            group.SortSystems();
            m_Systems.Add((system, group));
            return system;
        }

        /// <summary>The Lua queries the plugin registered while it loaded (<see cref="ScriptQueries.Register"/>), removed when it unloads.</summary>
        public List<string> AddedQueries { get; } = new List<string>();

        /// <summary>The script commands it registered while it loaded (<see cref="ScriptCommands.Register"/>), removed when it unloads.</summary>
        public List<string> AddedCommands { get; } = new List<string>();

        /// <summary>Removes and destroys the systems the plugin added, newest first, and the queries and commands it added to the Lua API.</summary>
        internal void RemoveSystems()
        {
            foreach (string q in AddedQueries) ScriptQueries.Unregister(q);
            foreach (string c in AddedCommands) ScriptCommands.Unregister(c);
            AddedQueries.Clear();
            AddedCommands.Clear();

            for (int i = m_Systems.Count - 1; i >= 0; i--)
            {
                (ComponentSystemBase system, ComponentSystemGroup group) = m_Systems[i];
                if (World == null || !World.IsCreated) continue;
                group.RemoveSystemFromUpdateList(system);
                World.DestroySystemManaged(system);
            }

            m_Systems.Clear();
        }
    }

    /// <summary>
    /// Loads the trusted C# plugins of the running game (#368), after the Lua
    /// plugins, in package load order. A package's assemblies load only when
    /// <see cref="TrustedCode.Check(ModPackage, TrustedCodeConsents)"/> allows
    /// them: a signature by a key the player trusts (#361) and the player's
    /// permission for exactly those bytes from that key. Anything else is
    /// reported, never loaded quietly. Assemblies cannot be unloaded from the
    /// running game: unloading calls <see cref="ITrustedPlugin.OnUnload"/> and
    /// removes their systems, and the same bytes are not loaded twice.
    /// </summary>
    public static class TrustedPlugins
    {
        sealed class Running
        {
            public ITrustedPlugin Plugin;
            public TrustedPluginContext Context;
            public string Name;
        }

        static readonly List<Running> s_Running = new List<Running>();
        /// <summary>Assemblies already loaded, by code hash and path: loaded once per run of the game.</summary>
        static readonly Dictionary<string, Assembly> s_Assemblies = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        static bool s_ResolveHooked;
        static TrustedCodeConsents s_Consents;

        /// <summary>The player's permissions (<c>trusted-plugins.toml</c>), read on first use.</summary>
        public static TrustedCodeConsents Consents => s_Consents ??= TrustedCodeConsents.Load(TrustedCodeConsents.DefaultPath);

        public static void SaveConsents()
        {
            try
            {
                Consents.Save(TrustedCodeConsents.DefaultPath);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("OpenSkylines: could not save C# plugin permissions: " + e.Message);
            }
        }

        /// <summary>Whether this build can load assemblies at all (not under IL2CPP).</summary>
        public static bool Supported
        {
            get
            {
#if ENABLE_IL2CPP
                return false;
#else
                return true;
#endif
            }
        }

        /// <summary>Full type names of the plugins running, in load order, as <c>package/Type</c>.</summary>
        public static IReadOnlyList<string> Loaded => s_Running.Select(r => r.Name).ToList();

        /// <summary>Packages whose code was not loaded, and why; also plugins that failed to start.</summary>
        public static List<string> Errors { get; } = new List<string>();

        /// <summary>
        /// Unloads the running plugins, then checks and loads the C# code of
        /// every package in <paramref name="loadOrder"/>. <paramref name="consents"/>
        /// and <paramref name="signatures"/> default to the player's file and
        /// package signing against the player's trusted keys; <paramref name="log"/>
        /// to the player log. <paramref name="loadAssembly"/> (tests) replaces
        /// <see cref="Assembly.Load(byte[])"/>; it receives exactly the checked bytes.
        /// </summary>
        public static void Load(IEnumerable<ModPackage> loadOrder, List<string> errors = null, World world = null,
            TrustedCodeConsents consents = null, Func<ModPackage, CodeSignature> signatures = null, Action<string> log = null,
            Func<byte[], Assembly> loadAssembly = null)
        {
            Clear();
            if (loadAssembly == null) loadAssembly = Assembly.Load;
            consents ??= Consents;
            log ??= m => UnityEngine.Debug.Log("OpenSkylines: " + m);
            world ??= World.DefaultGameObjectInjectionWorld;
            foreach (ModPackage package in loadOrder)
            {
                if (!TrustedCode.HasCode(package))
                {
                    continue;
                }

                TrustedCodeCheck check = signatures == null
                    ? TrustedCode.Check(package, consents)
                    : TrustedCode.Check(package, consents, signatures(package));
                if (!check.CanLoad)
                {
                    foreach (string reason in check.Reasons) Report(reason, errors);
                    continue;
                }

                if (!Supported)
                {
                    Report($"{package}: this build of the game cannot load C# plugins.", errors);
                    continue;
                }

                LoadPackage(check, world, log, errors, loadAssembly);
            }
        }

        static void LoadPackage(TrustedCodeCheck check, World world, Action<string> log, List<string> errors, Func<byte[], Assembly> loadAssembly)
        {
            ModPackage package = check.Package;
            HookResolve();
            var assemblies = new List<Assembly>();
            foreach ((string path, byte[] bytes) in check.Assemblies)
            {
                string key = check.CodeHash + "|" + path;
                try
                {
                    if (!s_Assemblies.TryGetValue(key, out Assembly assembly))
                    {
                        // Exactly the bytes the check hashed and the player allowed; never a second read.
                        assembly = loadAssembly(bytes);
                        s_Assemblies[key] = assembly;
                    }

                    assemblies.Add(assembly);
                }
                catch (Exception e)
                {
                    Report($"{package}: {path} could not be loaded: {e.Message}", errors);
                    return;
                }
            }

            var types = new List<Type>();
            foreach (Assembly assembly in assemblies)
            {
                Type[] all;
                try
                {
                    all = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    all = e.Types.Where(t => t != null).ToArray();
                    Report($"{package}: some types of {assembly.GetName().Name} could not be read: {e.LoaderExceptions.FirstOrDefault()?.Message}", errors);
                }

                types.AddRange(all.Where(t => t.IsClass && !t.IsAbstract && t.IsPublic && typeof(ITrustedPlugin).IsAssignableFrom(t)
                    && t.GetConstructor(Type.EmptyTypes) != null));
            }

            if (types.Count == 0)
            {
                Report($"{package}: its assemblies have no public class implementing ITrustedPlugin.", errors);
                return;
            }

            foreach (Type type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var context = new TrustedPluginContext(package, world, log);
                string name = package.Id + "/" + type.FullName;
                try
                {
                    var plugin = (ITrustedPlugin)Activator.CreateInstance(type);
                    // What it adds to the Lua API is taken away again when it unloads (#587).
                    var queriesBefore = new HashSet<string>(ScriptQueries.Names, StringComparer.Ordinal);
                    var commandsBefore = new HashSet<string>(ScriptCommands.Names, StringComparer.Ordinal);
                    try
                    {
                        plugin.OnLoad(context);
                    }
                    finally
                    {
                        context.AddedQueries.AddRange(ScriptQueries.Names.Where(n => !queriesBefore.Contains(n)));
                        context.AddedCommands.AddRange(ScriptCommands.Names.Where(n => !commandsBefore.Contains(n)).ToList());
                    }

                    s_Running.Add(new Running { Plugin = plugin, Context = context, Name = name });
                    log($"{name} loaded (C#, code {TrustedCode.Short(check.CodeHash)})");
                }
                catch (Exception e)
                {
                    Exception inner = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                    Report($"{name}: failed to start: {inner.Message}", errors);
                    SafeRemoveSystems(context);
                }
            }
        }

        static void HookResolve()
        {
            if (s_ResolveHooked) return;
            s_ResolveHooked = true;
            // One plugin assembly referring to another of the same package (or of a dependency).
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                string wanted = new AssemblyName(args.Name).Name;
                return s_Assemblies.Values.FirstOrDefault(a => a.GetName().Name == wanted);
            };
        }

        static void Report(string message, List<string> errors)
        {
            Errors.Add(message);
            errors?.Add(message);
        }

        static void SafeRemoveSystems(TrustedPluginContext context)
        {
            try
            {
                context.RemoveSystems();
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("OpenSkylines: " + e.Message);
            }
        }

        /// <summary>Calls OnUnload on every running plugin, last loaded first, and removes their systems.</summary>
        public static void Clear()
        {
            for (int i = s_Running.Count - 1; i >= 0; i--)
            {
                Running r = s_Running[i];
                try
                {
                    r.Plugin.OnUnload();
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning($"OpenSkylines: {r.Name}: OnUnload failed: {e.Message}");
                }

                SafeRemoveSystems(r.Context);
            }

            s_Running.Clear();
            Errors.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Clear();
            s_Consents = null;
        }
    }
}
