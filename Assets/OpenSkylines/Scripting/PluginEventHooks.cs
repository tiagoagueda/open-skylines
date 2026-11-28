using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// A plugin's event handlers (issue #364, docs/MODDING.md "Plugin
    /// events"): functions in its table's <c>on</c> table, by event name, and
    /// <c>on_event</c> for every event.
    /// <code>
    /// on = {
    ///   building_finished = function(e) game.log("built " .. e.zone) end,
    ///   disaster_impact = function(e) end,
    /// },
    /// on_event = function(e) end,   -- every event; e.name says which
    /// </code>
    /// Handlers run at the end of the tick the event happened in, and may
    /// issue commands, which apply at the start of the next tick.
    /// </summary>
    public sealed partial class Plugin
    {
        readonly Dictionary<string, LuaValue> m_On = new Dictionary<string, LuaValue>(StringComparer.Ordinal);
        LuaValue m_OnEvent;

        /// <summary>True when the plugin has any event handler (and they are not off, <see cref="HandlersOff"/>).</summary>
        public bool HasEventHandlers => !HandlersOff && (m_On.Count > 0 || m_OnEvent.Type == LuaValueType.Function);

        /// <summary>True when an event of this name would call one of the plugin's handlers.</summary>
        public bool ListensTo(string name) => !HandlersOff && (m_OnEvent.Type == LuaValueType.Function || m_On.ContainsKey(name));

        void ReadEvents(LuaTableReader reader)
        {
            m_OnEvent = reader.Function("on_event");
            foreach ((string name, LuaValue handler) in reader.Entries("on"))
            {
                if (!PluginEvents.IsKnown(name))
                {
                    throw reader.Error($"on.{name}: there is no such event (the events are {string.Join(", ", PluginEvents.Names)})");
                }

                if (handler.Type != LuaValueType.Function)
                {
                    throw reader.Error($"on.{name} must be a function");
                }

                m_On[name] = handler;
            }
        }

        /// <summary>
        /// Calls the plugin's handlers for one event: its <c>on</c> entry,
        /// then <c>on_event</c>. Throws <see cref="ScriptException"/> when one fails.
        /// </summary>
        public void RunEvent(PluginEvent e, in SimClock clock)
        {
            bool specific = m_On.TryGetValue(e.Name, out LuaValue handler);
            bool all = m_OnEvent.Type == LuaValueType.Function;
            if (!specific && !all)
            {
                return;
            }

            m_Sandbox.Enter(clock);
            // Within the plugin's allowance for the tick; repeated budget stops turn its handlers off (#512).
            RunHandlers(() =>
            {
                if (specific)
                {
                    m_Sandbox.Call(handler, "on." + e.Name, ToLua(e));
                }

                if (all)
                {
                    // A fresh table: the specific handler may have changed its copy.
                    m_Sandbox.Call(m_OnEvent, "on_event", ToLua(e));
                }
            });
        }

        /// <summary>The table a handler gets: <c>name</c>, <c>date</c> (year, month, day, hour, minute) and the event's fields.</summary>
        public static LuaTable ToLua(PluginEvent e)
        {
            var t = new LuaTable();
            t["name"] = e.Name;
            CalendarDate d = GameCalendar.ToDate(e.CalendarMs);
            var date = new LuaTable();
            date["year"] = (double)d.Year;
            date["month"] = (double)d.Month;
            date["day"] = (double)d.Day;
            date["hour"] = (double)d.Hour;
            date["minute"] = (double)d.Minute;
            t["date"] = date;
            foreach (KeyValuePair<string, object> f in e.Fields)
            {
                switch (f.Value)
                {
                    case long l: t[f.Key] = (double)l; break;
                    case double n: t[f.Key] = n; break;
                    case bool b: t[f.Key] = b; break;
                    case string s: t[f.Key] = s; break;
                }
            }

            return t;
        }
    }

    /// <summary>Hands the bus's events to the loaded plugins.</summary>
    public static class PluginEventDelivery
    {
        /// <summary>
        /// For trusted C# plugins (<see cref="ITrustedPlugin"/>, issue #368):
        /// raised with each event after the Lua plugins had it. Subscribe in
        /// OnLoad and unsubscribe in OnUnload; like a Lua handler, change the
        /// world only by issuing commands.
        /// </summary>
        public static event Action<PluginEvent> Heard;

        /// <summary>True when some loaded plugin has an event handler (or a C# plugin listens): only then does the bus open.</summary>
        public static bool AnyListener()
        {
            if (Heard != null) return true;
            foreach (Plugin p in Plugins.Loaded)
            {
                if (p.HasEventHandlers) return true;
            }

            return false;
        }

        /// <summary>
        /// Hands events to the plugins: each event, in order, to every plugin
        /// that listens, in load order. A failing handler is reported through
        /// <paramref name="report"/> and the plugin keeps its handlers, as it
        /// would in a game loaded from a save.
        /// </summary>
        public static void Deliver(IReadOnlyList<PluginEvent> events, in SimClock clock, Action<Plugin, ScriptException> report)
        {
            foreach (PluginEvent e in events)
            {
                foreach (Plugin p in Plugins.Loaded)
                {
                    if (!p.ListensTo(e.Name)) continue;
                    try
                    {
                        p.RunEvent(e, clock);
                    }
                    catch (ScriptException x)
                    {
                        report?.Invoke(p, x);
                    }
                }

                if (Heard == null) continue;
                foreach (Action<PluginEvent> listener in Heard.GetInvocationList())
                {
                    try
                    {
                        listener(e);
                    }
                    catch (Exception x)
                    {
                        UnityEngine.Debug.LogException(x);
                    }
                }
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Heard = null;

        /// <summary>
        /// Publishes a timeline entry (<see cref="PluginEvents.Notification"/>):
        /// area, importance, source, the language-free message (<c>message</c>,
        /// the title's English id, and its values <c>arg1</c>... with
        /// <c>args</c> their count) and x, z when it has a place. Not its
        /// title and body: they are in the player's language, so a handler
        /// that read them could act differently on each machine (#513). The
        /// plugins' own failure reports (source "plugins") are left out.
        /// </summary>
        public static PluginEvent PublishNotification(in Notification n)
        {
            if (n.Source == "plugins") return null;
            PluginEvent p = PluginEvents.Publish(PluginEvents.Notification, n.CalendarMs);
            if (p == null) return null;
            p.Set("area", PluginEventSources.SnakeCase(n.Area.ToString()))
                .Set("importance", PluginEventSources.SnakeCase(n.Importance.ToString()))
                .Set("source", n.Source)
                .Set("message", n.MessageId); // the English id, "" when posted as plain text
            PluginEventSources.SetMessageArgs(p, n.MessageArgs);
            if (n.HasLocation) p.Set("x", n.Location.x).Set("z", n.Location.z);
            return p;
        }
    }

    /// <summary>
    /// Opens the plugin event bus (<see cref="PluginEvents"/>) first thing
    /// in each tick, when a loaded plugin listens, and keeps it connected to
    /// the running disasters, politics and economy and to the timeline.
    /// </summary>
    [UpdateInGroup(typeof(SimTickBeginGroup), OrderFirst = true)]
    public partial class PluginEventBeginSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            NotificationFeed.Posted += OnPosted;
        }

        protected override void OnDestroy()
        {
            NotificationFeed.Posted -= OnPosted;
            PluginEventSources.Unfollow();
            PluginEvents.Reset();
        }

        static void OnPosted(Notification n) => PluginEventDelivery.PublishNotification(n);

        protected override void OnUpdate()
        {
            if (!PluginEventDelivery.AnyListener())
            {
                PluginEvents.Reset();
                return;
            }

            PluginEventSources.Follow(PoliticsSession.Current, EconomySession.Current);
            PluginEvents.BeginTick(SystemAPI.GetSingleton<SimClock>().CalendarMs);
        }
    }

    /// <summary>
    /// Closes the plugin event bus last thing in each tick, before the clock
    /// moves on, and hands the tick's events to the plugins' handlers
    /// (<see cref="Plugin.RunEvent"/>). Commands they issue apply at the
    /// start of the next tick. No event outlives its tick, so the bus has
    /// nothing to save. A failing handler is logged and posted to the
    /// timeline once per message; the city carries on.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderLast = true)]
    [UpdateBefore(typeof(SimClockSystem))]
    public partial class PluginEventSystem : SystemBase
    {
        readonly HashSet<string> m_Reported = new HashSet<string>(StringComparer.Ordinal);

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!PluginEvents.Open)
            {
                return;
            }

            List<PluginEvent> events = PluginEvents.EndTick();
            if (events.Count == 0)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            EntityManager em = EntityManager;
            RulesQueries.IsUnlocked = id => RulesStateAccess.IsUnlocked(em, id);
            ScriptWorld.Bind(em); // the plugin API's permission checks see this world (#365, PluginApi.cs)
            long now = clock.CalendarMs;
            PluginEventDelivery.Deliver(events, clock, (plugin, e) =>
            {
                if (!m_Reported.Add(e.Message))
                {
                    return;
                }

                UnityEngine.Debug.LogError(e.Message);
                ModRuntimeErrors.Record(plugin.PackageId, "plugins", e.Message);
                NotificationFeed.Post(now, NotificationArea.General, Importance.Warning,
                    Translations.T("Plugin {0} failed", plugin.Name), e.Message, source: "plugins");
            });
        }
    }
}
