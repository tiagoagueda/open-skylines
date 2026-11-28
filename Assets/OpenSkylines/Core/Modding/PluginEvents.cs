using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// One thing that happened in the city, for plugins (issue #364): a
    /// building finished, an election, a disaster. A name from
    /// <see cref="PluginEvents.Names"/>, the calendar time, and named fields
    /// (whole numbers, numbers, strings or booleans) in the order they were set,
    /// so what a plugin sees never depends on hashing.
    /// </summary>
    public sealed class PluginEvent
    {
        readonly List<KeyValuePair<string, object>> m_Fields = new List<KeyValuePair<string, object>>();

        public PluginEvent(string name, long calendarMs, long sequence)
        {
            Name = name;
            CalendarMs = calendarMs;
            Sequence = sequence;
        }

        public string Name { get; }

        /// <summary>Calendar time it happened, in calendar milliseconds.</summary>
        public long CalendarMs { get; }

        /// <summary>Its place among the tick's events, from 0.</summary>
        public long Sequence { get; }

        /// <summary>The fields, in the order they were set.</summary>
        public IReadOnlyList<KeyValuePair<string, object>> Fields => m_Fields;

        /// <summary>A field's value (long, double, string or bool), or null when it has none.</summary>
        public object this[string key]
        {
            get
            {
                foreach (KeyValuePair<string, object> f in m_Fields)
                {
                    if (f.Key == key) return f.Value;
                }

                return null;
            }
        }

        public PluginEvent Set(string key, long value) => Put(key, value);
        public PluginEvent Set(string key, int value) => Put(key, (long)value);
        public PluginEvent Set(string key, double value) => Put(key, double.IsNaN(value) || double.IsInfinity(value) ? 0d : value);
        public PluginEvent Set(string key, float value) => Set(key, (double)value);
        public PluginEvent Set(string key, bool value) => Put(key, value);
        public PluginEvent Set(string key, string value) => Put(key, value ?? string.Empty);

        PluginEvent Put(string key, object value)
        {
            if (string.IsNullOrEmpty(key) || key == "name" || key == "time" || key == "date")
            {
                throw new ArgumentException($"plugin event field '{key}' is reserved or empty", nameof(key));
            }

            for (int i = 0; i < m_Fields.Count; i++)
            {
                if (m_Fields[i].Key == key)
                {
                    m_Fields[i] = new KeyValuePair<string, object>(key, value);
                    return this;
                }
            }

            m_Fields.Add(new KeyValuePair<string, object>(key, value));
            return this;
        }

        public override string ToString() => $"{Name}@{CalendarMs}#{Sequence}";
    }

    /// <summary>
    /// The event bus plugins listen to (issue #364; docs/MODDING.md, "Plugin
    /// events"). Simulation code publishes what happened while a tick runs;
    /// at the end of the tick the plugins get the tick's events, in the order
    /// they were published.
    ///
    /// Deterministic by construction: the bus only takes events while a
    /// simulation tick is running (<see cref="Open"/>, between
    /// <see cref="BeginTick"/> and <see cref="EndTick"/>), so a menu, a load
    /// or a toast posted between ticks never reaches a plugin, and every
    /// tick's events are handed out before the tick ends, so nothing is left
    /// over to save. The sources are themselves deterministic and raised in a
    /// fixed order, so the same city replays the same events. Main thread only.
    /// </summary>
    public static class PluginEvents
    {
        /// <summary>Most events one tick hands out; later ones are dropped (and counted in <see cref="Dropped"/>).</summary>
        public const int MaxPerTick = 512;

        /// <summary>A disaster was made and is in its warning phase.</summary>
        public const string DisasterScheduled = "disaster_scheduled";
        /// <summary>The city was warned of a disaster.</summary>
        public const string DisasterWarned = "disaster_warned";
        /// <summary>A disaster strikes.</summary>
        public const string DisasterImpact = "disaster_impact";
        /// <summary>A disaster stopped striking.</summary>
        public const string DisasterAftermath = "disaster_aftermath";
        /// <summary>A disaster is over.</summary>
        public const string DisasterOver = "disaster_over";
        /// <summary>Damage or casualties were added to a disaster's toll.</summary>
        public const string DisasterToll = "disaster_toll";
        /// <summary>A building site was finished.</summary>
        public const string BuildingFinished = "building_finished";
        /// <summary>A local election was held.</summary>
        public const string ElectionHeld = "election_held";
        /// <summary>A political proposal was enacted.</summary>
        public const string ProposalEnacted = "proposal_enacted";
        /// <summary>A political proposal was rejected, struck down or withdrawn.</summary>
        public const string ProposalSettled = "proposal_settled";
        /// <summary>A story in the politics news feed.</summary>
        public const string News = "news";
        /// <summary>An entry on the notification timeline.</summary>
        public const string Notification = "notification";
        /// <summary>The economy closed a month.</summary>
        public const string EconomyMonth = "economy_month";

        static readonly string[] s_Names =
        {
            DisasterScheduled, DisasterWarned, DisasterImpact, DisasterAftermath, DisasterOver, DisasterToll,
            BuildingFinished, ElectionHeld, ProposalEnacted, ProposalSettled, News, Notification, EconomyMonth,
        };

        static readonly List<PluginEvent> s_Queue = new List<PluginEvent>();
        static long s_Sequence;

        /// <summary>Every event name the game publishes, the names a plugin's <c>on</c> table may use.</summary>
        public static IReadOnlyList<string> Names => s_Names;

        public static bool IsKnown(string name) => Array.IndexOf(s_Names, name) >= 0;

        /// <summary>True while a tick runs: only then does <see cref="Publish"/> take events.</summary>
        public static bool Open { get; private set; }

        /// <summary>Events waiting for the end of this tick.</summary>
        public static int PendingCount => s_Queue.Count;

        /// <summary>Events this tick dropped for going over <see cref="MaxPerTick"/>.</summary>
        public static int Dropped { get; private set; }

        /// <summary>The calendar time of the running tick (set by <see cref="BeginTick"/>), for sources that carry none.</summary>
        public static long NowMs { get; private set; }

        /// <summary>Starts taking events: called first thing in a tick. Forgets anything left from before.</summary>
        public static void BeginTick(long calendarMs)
        {
            s_Queue.Clear();
            s_Sequence = 0;
            Dropped = 0;
            NowMs = calendarMs;
            Open = true;
        }

        /// <summary><see cref="Publish(string, long)"/> at the running tick's time.</summary>
        public static PluginEvent Publish(string name) => Publish(name, NowMs);

        /// <summary>
        /// Adds an event, to be filled with <see cref="PluginEvent.Set(string, long)"/>
        /// and its siblings. Returns null (and keeps nothing) when no tick is
        /// running or the tick is full, so callers write
        /// <c>PluginEvents.Publish(...)?.Set(...)</c>.
        /// </summary>
        public static PluginEvent Publish(string name, long calendarMs)
        {
            if (!IsKnown(name))
            {
                throw new ArgumentException($"'{name}' is not a plugin event (add it to PluginEvents.Names and docs/MODDING.md)", nameof(name));
            }

            if (!Open)
            {
                return null;
            }

            if (s_Queue.Count >= MaxPerTick)
            {
                Dropped++;
                return null;
            }

            var e = new PluginEvent(name, calendarMs, s_Sequence++);
            s_Queue.Add(e);
            return e;
        }

        /// <summary>Stops taking events and returns the tick's events, oldest first. Called last thing in a tick.</summary>
        public static List<PluginEvent> EndTick()
        {
            Open = false;
            var events = new List<PluginEvent>(s_Queue);
            s_Queue.Clear();
            return events;
        }

        /// <summary>Closes the bus and drops what it holds (a new game, a load, tests).</summary>
        public static void Reset()
        {
            Open = false;
            s_Queue.Clear();
            s_Sequence = 0;
            Dropped = 0;
            NowMs = 0;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
