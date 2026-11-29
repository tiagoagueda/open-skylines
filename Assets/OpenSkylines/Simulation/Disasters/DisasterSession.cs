using System;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The open game's disasters (issues #342, #343): its
    /// <see cref="DisasterScheduler"/> on the game's kinds
    /// (<see cref="DisasterRegistry.Default"/>), its settings from the setup
    /// and the ruleset (<see cref="DisasterRules.SettingsFor"/>), the map's
    /// <see cref="DisasterSite"/> rebuilt once a game day, and plain notices
    /// for kinds that post none of their own. Stepped by
    /// <see cref="DisasterSystem"/>; saved by <see cref="DisasterSaveSection"/>.
    /// Main thread. See docs/design/DISASTERS.md.
    /// </summary>
    public static class DisasterSession
    {
        static DisasterScheduler s_Scheduler;
        static TerrainMap s_Map;
        static long s_SiteDay = long.MinValue;

        /// <summary>The open game's scheduler; null without a map.</summary>
        public static DisasterScheduler Scheduler
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Scheduler == null || s_Map != map)
                {
                    s_Scheduler = new DisasterScheduler(DisasterRegistry.Default, GameSetup.Current?.Seed ?? GameSetup.DefaultSeed);
                    s_Scheduler.Raised += Notify;
                    s_Map = map;
                    s_SiteDay = long.MinValue;
                    Configure();
                }

                return s_Scheduler;
            }
        }

        /// <summary>The map's site as last built (null before the first step).</summary>
        public static DisasterSite Site => s_Scheduler?.Site;

        /// <summary>Reads the settings again from the setup and the ruleset (they are fixed for a game; cheap).</summary>
        public static void Configure()
        {
            if (s_Scheduler == null) return;
            s_Scheduler.Settings = DisasterRules.Current.SettingsFor(GameSetup.Current);
        }

        /// <summary>Rebuilds the map's site now (a map change; else once a game day).</summary>
        public static DisasterSite RebuildSite()
        {
            DisasterScheduler s = Scheduler;
            TerrainMap map = MapSession.Current;
            if (s == null || map == null) return null;
            MapDefinition def = map.Definition;
            var site = s.Site ?? new DisasterSite();
            site.MinX = -def.Width / 2f;
            site.MaxX = def.Width / 2f;
            site.MinZ = -def.Length / 2f;
            site.MaxZ = def.Length / 2f;
            site.Rebuild((name, e) => UnityEngine.Debug.LogWarning($"Disaster site builder '{name}' failed: {e.Message}"));
            s.Site = site;
            return site;
        }

        /// <summary>Moves the disasters on to now: the site once a day, the settings, then the scheduler's step.</summary>
        internal static void Step(in SimClock clock)
        {
            DisasterScheduler s = Scheduler;
            if (s == null) return;
            s.Seed = clock.WorldSeed;
            long day = clock.DayNumber;
            if (s.Site == null || day != s_SiteDay)
            {
                s_SiteDay = day;
                Configure();
                RebuildSite();
            }

            s.Step(clock.CalendarMs);
        }

        /// <summary>
        /// Sets a disaster off now: god mode's trigger (issue #343), a
        /// scenario's, the console's. Checks nothing: the command checks god
        /// mode. Null, with the reason, when it cannot.
        /// </summary>
        public static Disaster Trigger(string kindId, double severity, DisasterPlace? place, DisasterOrigin origin, long nowMs, out string reason)
        {
            reason = null;
            DisasterScheduler s = Scheduler;
            if (s == null)
            {
                reason = Translations.Mark("No map is open.");
                return null;
            }

            if (s.Site == null) RebuildSite();
            return s.Start(kindId, severity, place, origin, nowMs, out reason);
        }

        // ------------------------------------------------------------------ notices

        static void Notify(DisasterEvent e)
        {
            Disaster d = e.Disaster;
            if (d == null || d.Kind == null || d.Kind.PostsOwnNotices) return;
            var where = new float3(d.Place.X, 0f, d.Place.Z);
            string name = d.Name;
            switch (e.What)
            {
                case DisasterEventKind.Warned:
                    long left = Math.Max(0, d.ImpactMs - e.NowMs);
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, Importance.Critical, Translations.T("{0} warning", name),
                        Translations.T("{0} is expected to strike in about {1} hours.", name, DisplayUnits.Number(left / (double)DisasterTime.Hour, "0.#")), where,
                        alert: AlertKind.DisasterWarning);
                    break;
                case DisasterEventKind.Impact:
                    // Struck without a warning: this is the first the player hears of it (the auto-pause rules, #709).
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, Importance.Critical, name,
                        d.Origin == DisasterOrigin.ByHand ? Translations.T("{0} set off by hand has struck.", name) : Translations.T("{0} has struck.", name), where,
                        alert: d.Warned ? AlertKind.None : AlertKind.DisasterWarning);
                    break;
                case DisasterEventKind.Over:
                    DisasterToll t = d.Toll;
                    string body = t.IsZero
                        ? Translations.T("{0} is over.", name)
                        : Translations.T("{0} is over: {1} buildings damaged, {2} destroyed, {3} dead, {4} injured; damage {5}.", name,
                            DisplayUnits.Count(t.Damaged), DisplayUnits.Count(t.Destroyed), DisplayUnits.Count(t.Deaths), DisplayUnits.Count(t.Injured),
                            DisplayUnits.Money(t.CostCents / 100.0));
                    NotificationFeed.Post(e.NowMs, NotificationArea.Environment, Importance.Info, Translations.T("{0} is over", name), body, where);
                    break;
            }
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The save layout (<see cref="DisasterSaveSection"/>): 2 adds the day's site (issue #537).</summary>
        public const int SaveVersion = 2;

        /// <summary>
        /// The scheduler, then (version 2) the game day the site was built (long.MinValue: not yet) and the site
        /// itself (<see cref="DisasterSite.Write"/>), so a game loaded mid-day draws from the site the day began
        /// with rather than one built from the dams, rivers and buildings of the moment it was loaded.
        /// </summary>
        public static void Write(System.IO.BinaryWriter w)
        {
            DisasterScheduler s = Scheduler;
            (s ?? new DisasterScheduler(DisasterRegistry.Default)).Write(w);
            DisasterSite site = s?.Site;
            w.Write(site == null ? long.MinValue : s_SiteDay);
            w.Write(site != null);
            site?.Write(w);
        }

        public static void Read(System.IO.BinaryReader r, int version = SaveVersion)
        {
            Reset();
            DisasterScheduler live = Scheduler;
            DisasterScheduler s = live ?? new DisasterScheduler(DisasterRegistry.Default);
            s.Read(r);
            if (version < 2) return;   // Version 1: the site is built again at the first step, as before.

            long day = r.ReadInt64();
            DisasterSite site = r.ReadBoolean() ? DisasterSite.Read(r) : null;
            if (live != null && site != null)
            {
                live.Site = site;
                s_SiteDay = day;
            }
        }

        /// <summary>Forget the disasters (a new game, a load without them, tests).</summary>
        public static void Reset()
        {
            if (s_Scheduler != null) s_Scheduler.Raised -= Notify;
            s_Scheduler = null;
            s_Map = null;
            s_SiteDay = long.MinValue;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Steps the game's disasters (<see cref="DisasterSession"/>) every
    /// simulation step on the calendar clock: phases and the kinds' steps
    /// each step, natural draws once per game hour. After the utilities (dam
    /// breaks act on the water account's dams) and the fires (a quake's fires
    /// are lit into fires already burning).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(Utilities.UtilitySystem))]
    [UpdateAfter(typeof(Services.FireSystem))]
    public sealed partial class DisasterSystem : SystemBase
    {
        EntityQuery m_Buildings;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<Core.Zoning.Building>());
            DisasterSiteBuilders.Register();
        }

        protected override void OnDestroy() => DisasterSession.Reset();

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            DisasterSiteBuilders.HasBuildings = !m_Buildings.IsEmptyIgnoreFilter;
            DisasterSession.Step(clock);
        }
    }

    /// <summary>
    /// The disasters (<c>disasters</c>, issue #342): the scheduler's next id,
    /// last drawn hour, the active disasters with their kinds' data, and the
    /// history; from version 2 (issue #537) the day the site was built and the
    /// site. After the city's systems they act on. A save without it
    /// starts with no disasters; a version 1 save builds the site again at its first step.
    /// </summary>
    [SaveSection]
    public sealed class DisasterSaveSection : SaveSection
    {
        public override string Id => "disasters";
        public override int Version => DisasterSession.SaveVersion;

        /// <summary>After the dams, fires and buildings disasters act on.</summary>
        public override int Order => 600;

        public override void Write(SaveWriter w) => DisasterSession.Write(w.Out);

        public override void Read(SaveReader r) => DisasterSession.Read(r.In, r.Version);

        public override void ReadMissing(SaveReader r) => DisasterSession.Reset();
    }
}
