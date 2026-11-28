using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Rules;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// A general Lua plugin: a file listed under <c>plugins</c> in a package
    /// manifest, run in its own <see cref="LuaSandbox"/> with the same
    /// <c>game.*</c> API as rulesets. The file returns a table:
    /// <code>
    /// return {
    ///   id = "hello",                                -- optional; defaults to the file name
    ///   name = "Hello",                              -- optional
    ///   on_load = function() game.log("hi") end,     -- once, when the game's packages load
    ///   on_new_day = function(date) end,             -- the calendar hooks rulesets have
    ///   on_new_month = function(date) end,
    ///   on_new_year = function(date) end,
    ///   on_unload = function() end,                  -- once, when the packages are replaced
    ///   tools = { { id = "survey", on_click = function(at, keys) end } },  -- toolbar tools (PluginTool, #366)
    ///   on = { building_finished = function(e) end },  -- event handlers (PluginEventHooks, #364)
    ///   on_event = function(e) end,                  -- every event
    /// }
    /// </code>
    /// on_load and on_unload may not issue commands: they also run when a
    /// save is opened or left, so a command there would change the world twice.
    /// A plugin keeps no state of its own (docs/SAVES.md): anything it must
    /// remember lives in the world, changed through <c>game.command</c>.
    /// </summary>
    public sealed partial class Plugin : IDisposable
    {
        public string PackageId { get; private set; }
        public string Id { get; private set; }
        /// <summary><c>package/id</c>.</summary>
        public string FullId { get; private set; }
        public string Name { get; private set; }
        /// <summary>The file inside the package.</summary>
        public string Path { get; private set; }

        readonly LuaSandbox m_Sandbox;
        CalendarHooks m_Hooks;
        LuaValue m_OnLoad;
        LuaValue m_OnUnload;

        Plugin(LuaSandbox sandbox)
        {
            m_Sandbox = sandbox;
        }

        /// <summary>For tests and tools: where this plugin's game.command and print go.</summary>
        public LuaSandbox Sandbox => m_Sandbox;

        /// <summary>The id a plugin gets when its table names none: the file name without its extension.</summary>
        public static string DefaultId(string path)
        {
            string file = path.Substring(path.LastIndexOf('/') + 1);
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file.Substring(0, dot) : file;
        }

        /// <summary>Runs a plugin file and reads its table. Does not call on_load.</summary>
        public static Plugin FromSource(string packageId, string source, string path, in SimClock clock)
        {
            string id = DefaultId(path);
            // A plugin, not the rules (plugin API, docs/PLUGINS.md): only what it declares, acting for the host.
            var sandbox = new LuaSandbox(packageId + "/" + id)
            {
                Caller = ScriptCaller.Plugin,
                Grants = PluginGrants.None,
                ActorSource = () => PluginActors.Host,
            };
            try
            {
                sandbox.Enter(clock);
                Action<ISimCommand> sink = sandbox.CommandSink;
                bool commanded = false;
                sandbox.CommandSink = _ => commanded = true;
                LuaValue[] returned;
                try
                {
                    returned = sandbox.Run(source, path);
                }
                finally
                {
                    sandbox.CommandSink = sink;
                }

                if (commanded)
                {
                    // Reading the file also happens when a save is opened: a command here would change the world twice.
                    throw new ScriptException($"{packageId}: {path} may not call game.command while it is read; change the world from a hook");
                }

                if (returned.Length == 0 || !returned[0].TryRead(out LuaTable table))
                {
                    throw new ScriptException($"{packageId}: {path} must return a table");
                }

                var reader = new LuaTableReader(table, $"{packageId}: {path}");
                var p = new Plugin(sandbox) { PackageId = packageId, Path = path };
                p.Id = reader.String("id", id);
                p.FullId = packageId + "/" + p.Id;
                p.Name = reader.String("name", p.Id);
                p.ReadApi(reader); // plugin API: api_level and permissions (#365), PluginApi.cs
                p.m_OnLoad = reader.Function("on_load");
                p.m_OnUnload = reader.Function("on_unload");
                p.m_Hooks = new CalendarHooks(reader);
                p.ReadPanels(table); // UI panels (#367), PluginPanels.cs
                p.ReadTools(reader); // toolbar tools (#366), PluginTool.cs
                p.ReadEvents(reader); // event handlers (#364), PluginEventHooks.cs
                return p;
            }
            catch
            {
                sandbox.Dispose();
                throw;
            }
        }

        /// <summary>Calls on_load, if the plugin has one. Throws <see cref="ScriptException"/> when it fails or issues a command.</summary>
        public void Load(in SimClock clock) => CallWithoutCommands(m_OnLoad, "on_load", clock);

        /// <summary>Calls on_unload, if the plugin has one. Throws <see cref="ScriptException"/> when it fails or issues a command.</summary>
        public void Unload(in SimClock clock) => CallWithoutCommands(m_OnUnload, "on_unload", clock);

        /// <summary>Runs the calendar hooks that apply this tick. Called by <see cref="PluginHookSystem"/>.</summary>
        public void RunCalendarHooks(in SimClock clock) => m_Hooks.Run(m_Sandbox, clock);

        void CallWithoutCommands(LuaValue function, string what, in SimClock clock)
        {
            if (function.Type != LuaValueType.Function)
            {
                return;
            }

            Action<ISimCommand> sink = m_Sandbox.CommandSink;
            bool refused = false;
            m_Sandbox.CommandSink = _ => refused = true;
            try
            {
                m_Sandbox.Enter(clock);
                m_Sandbox.Call(function, what);
            }
            finally
            {
                m_Sandbox.CommandSink = sink;
            }

            if (refused)
            {
                throw new ScriptException($"{FullId}: {what} may not call game.command (it also runs when a save is opened); change the world from a calendar hook");
            }
        }

        public void Dispose() => m_Sandbox.Dispose();

        public override string ToString() => FullId;
    }

    /// <summary>
    /// The plugins of the running game, in package load order (then in the
    /// order each manifest lists them). A plugin that fails to load is left
    /// out and reported; the game goes on without it.
    /// </summary>
    public static class Plugins
    {
        static readonly List<Plugin> s_Loaded = new List<Plugin>();
        static SimClock s_LoadClock;

        public static IReadOnlyList<Plugin> Loaded => s_Loaded;

        /// <summary>Plugins of the loaded packages that could not be loaded, with the reason.</summary>
        public static List<string> Errors { get; } = new List<string>();

        /// <summary>Raised after <see cref="Load"/> and <see cref="Clear"/>, so what shows plugins' tools and panels can rebuild.</summary>
        public static event Action Changed;

        /// <summary>
        /// Unloads the current plugins, then reads every plugin of
        /// <paramref name="loadOrder"/> and calls on_load on each, in order.
        /// Failures go to <see cref="Errors"/> (and <paramref name="errors"/>
        /// when given); they never stop the others.
        /// </summary>
        public static void Load(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            Clear();
            s_LoadClock = clock;
            var read = new List<Plugin>();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.Manifest.Plugins)
                {
                    try
                    {
                        Plugin p = FromPackage(package, path, clock);
                        if (read.Any(other => other.FullId == p.FullId))
                        {
                            p.Dispose();
                            throw new ScriptException($"{package.Id}: {path}: plugin id '{p.Id}' is used twice in this package");
                        }

                        read.Add(p);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException)
                    {
                        Report(e.Message, errors);
                    }
                }
            }

            foreach (Plugin p in read)
            {
                try
                {
                    p.Load(clock);
                    s_Loaded.Add(p);
                }
                catch (ScriptException e)
                {
                    Report(e.Message, errors);
                    p.Dispose();
                }
            }

            Changed?.Invoke();
        }

        static Plugin FromPackage(ModPackage package, string path, in SimClock clock) =>
            Plugin.FromSource(package.Id, package.ReadText(path), path, clock);

        static void Report(string message, List<string> errors)
        {
            Errors.Add(message);
            errors?.Add(message);
        }

        /// <summary>
        /// Runs every plugin's calendar hooks, in load order. A plugin whose
        /// hook fails is reported through <paramref name="report"/> and keeps
        /// running on later days, exactly as it would in a game loaded from a
        /// save: dropping it would make the two differ.
        /// </summary>
        public static void RunCalendarHooks(in SimClock clock, Action<Plugin, ScriptException> report)
        {
            foreach (Plugin p in s_Loaded)
            {
                try
                {
                    p.RunCalendarHooks(clock);
                }
                catch (ScriptException e)
                {
                    report?.Invoke(p, e);
                }
            }
        }

        /// <summary>Calls on_unload on every plugin, last loaded first, and disposes them.</summary>
        public static void Clear()
        {
            for (int i = s_Loaded.Count - 1; i >= 0; i--)
            {
                try
                {
                    s_Loaded[i].Unload(s_LoadClock);
                }
                catch (ScriptException e)
                {
                    UnityEngine.Debug.LogWarning("OpenSkylines: " + e.Message);
                }

                s_Loaded[i].Dispose();
            }

            s_Loaded.Clear();
            Errors.Clear();
            Changed?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Changed = null;
            Clear();
        }
    }

    /// <summary>
    /// Runs the plugins' calendar hooks (on_new_day, on_new_month,
    /// on_new_year) on the main thread, after the ruleset, the scenario,
    /// politics and governance, in package load order. Commands a hook issues
    /// apply at the start of the next tick, like a player's. A failing hook is
    /// logged and posted to the timeline once per message; the city carries on.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GovernanceSystem))]
    public partial class PluginHookSystem : SystemBase
    {
        readonly HashSet<string> m_Reported = new HashSet<string>(StringComparer.Ordinal);

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (Plugins.Loaded.Count == 0)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay)
            {
                return;
            }

            EntityManager em = EntityManager;
            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            ScriptWorld.Bind(em); // the plugin API's permission checks see this world (PluginApi.cs)
            long now = clock.CalendarMs;
            Plugins.RunCalendarHooks(clock, (plugin, e) =>
            {
                // Only the report is limited; the plugin keeps running (see Plugins.RunCalendarHooks).
                if (!m_Reported.Add(e.Message))
                {
                    return;
                }

                UnityEngine.Debug.LogError(e.Message);
                ModRuntimeErrors.Record(plugin.PackageId, "plugins", e.Message); // shown next to its package on the Content page (#406)
                NotificationFeed.Post(now, NotificationArea.General, Importance.Warning,
                    Translations.T("Plugin {0} failed", plugin.Name), e.Message, source: "plugins");
            });
        }
    }
}
