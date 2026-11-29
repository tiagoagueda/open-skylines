using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The open game's warnings (issue #357, docs/design/DISASTERS.md
    /// "Warning systems"): a <see cref="WarningCentre"/> that follows the
    /// disaster scheduler. Each disaster in its warning phase is announced
    /// (<see cref="WarningCentre.Announce"/>) with the lead the city's
    /// warning facilities give (<see cref="WarningNetwork"/>, from the service
    /// buildings whose types have a <c>warning</c>); when its warning goes
    /// out the scheduler is told (<see cref="DisasterScheduler.Warn"/>), which
    /// the evacuation (#358) and the notices hear; a disaster warned by its
    /// own source (a dam's warning plan) puts its warning out at once; the
    /// aftermath is the all clear. <see cref="ReachAt"/> says who was warned
    /// where and how long before. Stepped by <see cref="WarningSystem"/>,
    /// saved by <see cref="WarningSaveSection"/>. Main thread.
    /// </summary>
    public static class WarningSession
    {
        static readonly WarningCentre s_Centre = new WarningCentre();
        static WarningNetwork s_Network;
        static TerrainMap s_Map;
        static uint s_BuildingsVersion;
        static int s_RegistryVersion = -1;
        static long s_NetworkDay = long.MinValue;

        /// <summary>The warnings of the open game.</summary>
        public static WarningCentre Centre
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map != s_Map)
                {
                    s_Map = map;
                    s_Centre.Clear();
                    s_Network = null;
                }

                return s_Centre;
            }
        }

        /// <summary>The city's warning facilities as last read (at most a game day old, or since the buildings changed).</summary>
        public static WarningNetwork Network => s_Network ?? WarningNetwork.None;

        /// <summary>The warning out at a place (for the shelters and evacuation, #358, and the disasters' casualties).</summary>
        public static WarningReach ReachAt(float x, float z) => Centre.ReachAt(x, z);

        /// <summary>The lead a hazard of a kind starting at a place would get now (for a disaster that keeps its own timeline, a tornado).</summary>
        public static WarningLead LeadFor(string kind, float x, float z) => Network.LeadFor(kind, x, z);

        /// <summary>The network, read again from the service buildings when they, the services or the day changed.</summary>
        internal static WarningNetwork Refresh(EntityManager em, long day)
        {
            uint version = ServiceBuildings.Version(em);
            ServiceRegistry registry = ServiceRegistry.Current;
            if (s_Network == null || version != s_BuildingsVersion || registry.Version != s_RegistryVersion || day != s_NetworkDay)
            {
                s_Network = WarningNetwork.From(ServiceBuildings.Points(em), registry);
                s_BuildingsVersion = version;
                s_RegistryVersion = registry.Version;
                s_NetworkDay = day;
            }

            return s_Network;
        }

        /// <summary>One step: follow the scheduler's disasters, move the warnings on, tell the scheduler of those that went out.</summary>
        internal static void Step(EntityManager em, in SimClock clock)
        {
            WarningCentre centre = Centre;
            if (s_Map == null) return;
            WarningNetwork network = Refresh(em, clock.DayNumber);
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            long now = clock.CalendarMs, movementNow = (long)(clock.MovementSeconds * 1000d);
            if (scheduler != null) Follow(centre, scheduler, network, now, movementNow);
            centre.Step(now, movementNow, network);
            foreach (WarningEvent e in centre.TakeEvents())
            {
                DisasterWarning w = centre.Get(e.WarningId);
                if (w == null) continue;
                Disaster d = w.DisasterId != 0 ? scheduler?.Get((int)w.DisasterId) : null;
                if (d != null && d.KindId != w.Kind) d = null;
                switch (e.Kind)
                {
                    case WarningEventKind.Issued:
                        // The scheduler's notice (or the kind's own) says it; a warning with no disaster behind it says it here.
                        if (d != null) scheduler.Warn(d, w.Clock == WarningClock.Calendar ? w.IssueMs : now);
                        else if (w.DisasterId == 0) Post(now, Importance.Critical, WarningReadout.IssuedTitle(w), WarningReadout.IssuedBody(w), w, AlertKind.DisasterWarning);
                        break;
                    case WarningEventKind.Unwarned:
                        if (WarningRules.SensedLeadSeconds(w.Kind) > 0 && (d?.Kind == null || !d.Kind.PostsOwnNotices))
                            Post(now, Importance.Warning, Core.Localization.Translations.T("No warning"), WarningReadout.UnwarnedBody(w), w);
                        break;
                }
            }
        }

        static void Post(long now, Importance importance, string title, string body, DisasterWarning w, AlertKind alert = AlertKind.None) =>
            NotificationFeed.Post(now, NotificationArea.Services, importance, title, body, new float3(w.X, 0f, w.Z), alert: alert);

        /// <summary>Announces the disasters not yet followed, puts out those their source warned, and ends those past their impact.</summary>
        static void Follow(WarningCentre centre, DisasterScheduler scheduler, WarningNetwork network, long now, long movementNow)
        {
            foreach (Disaster d in scheduler.Active)
            {
                DisasterWarning w = centre.Find(d.KindId, d.Id);
                if (d.Phase >= DisasterPhase.Aftermath)
                {
                    if (w != null) centre.End(d.KindId, d.Id, w.Clock == WarningClock.Movement ? movementNow : now);
                    continue;
                }

                if (w == null)
                {
                    if (Followed(centre, d)) continue;
                    // As of when it was scheduled, so a game loaded or stepped late gives the same times.
                    w = centre.Announce(d.KindId, d.Id, WarningClock.Calendar, d.Place.X, d.Place.Z, d.RadiusM, d.ImpactMs, d.ScheduledMs, network, PathOf(d));
                    if (w == null) continue;
                }

                // Warned by its own source (a dam's plan); a kind on the movement clock (a tornado) keeps its own timeline.
                if (d.Warned && w.Stage == WarningStage.Pending && w.Clock == WarningClock.Calendar) centre.IssueNow(d.KindId, d.Id, d.WarnedMs, network);
            }

            // Warnings whose disaster has gone (over, ended by hand, or a game without it).
            var gone = new List<DisasterWarning>();
            foreach (DisasterWarning w in centre.Active)
            {
                if (w.DisasterId == 0) continue;
                Disaster d = scheduler.Get((int)w.DisasterId);
                if (d == null || !d.Active || d.KindId != w.Kind) gone.Add(w);
            }

            foreach (DisasterWarning w in gone) centre.End(w.Kind, w.DisasterId, w.Clock == WarningClock.Movement ? movementNow : now);
        }

        static bool Followed(WarningCentre centre, Disaster d)
        {
            foreach (DisasterWarning w in centre.Recent)
            {
                if (w.Kind == d.KindId && w.DisasterId == d.Id) return true;
            }

            return false;
        }

        /// <summary>A dam break's wave down the valley: each station with the time the wave gets there.</summary>
        static List<WarningPoint> PathOf(Disaster d)
        {
            if (d.KindId != DisasterIds.DamBreak) return null;
            DamSafetyWorks safety = DamSafetySession.Current;
            TerrainMap map = MapSession.Current;
            if (safety == null || map == null) return null;
            DamBreakWave wave = null;
            foreach (DamBreakWave candidate in safety.Waves)
            {
                if (candidate.DamId == d.Place.TargetId) wave = candidate;
            }

            if (wave == null) return null;
            float cell = map.PlayWater.CellSize;
            var path = new List<WarningPoint>(wave.Stations.Count);
            foreach (DamBreakStation s in wave.Stations)
            {
                path.Add(new WarningPoint { X = s.X, Z = s.Z, RadiusM = math.max(100f, s.Radius * cell), AfterMs = (long)(s.ArrivalS * 1000d) + (wave.StartMs - d.ImpactMs) });
            }

            return path;
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w) => Centre.Write(w);

        public static void Read(System.IO.BinaryReader r) => Centre.Read(r);

        /// <summary>Forget the warnings (a new game, a load without them, tests).</summary>
        public static void Reset()
        {
            s_Centre.Clear();
            s_Network = null;
            s_Map = MapSession.Current;
            s_RegistryVersion = -1;
            s_NetworkDay = long.MinValue;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Centre.Clear();
            s_Network = null;
            s_Map = null;
            s_RegistryVersion = -1;
            s_NetworkDay = long.MinValue;
        }
    }

    /// <summary>
    /// Steps the warnings (<see cref="WarningSession"/>) every simulation
    /// step on the calendar clock, after the disasters: a disaster scheduled
    /// this step is announced at once, and its warning goes out its lead
    /// before it strikes.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    public sealed partial class WarningSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            WarningSession.Step(EntityManager, clock);
        }
    }

    /// <summary>
    /// The warnings (<c>disasters.warnings</c>, issue #357): the warnings
    /// pending, out or struck, and the last ones over, with their lead, the
    /// sensor that detected each, the sirens that sounded and the share the
    /// alerts reached. After the disasters they follow. A save without it
    /// starts with none, and the disasters already going on are announced
    /// again at the next step, as of when they were scheduled.
    /// </summary>
    [SaveSection]
    public sealed class WarningSaveSection : SaveSection
    {
        public override string Id => "disasters.warnings";
        public override int Version => 1;

        /// <summary>After the disasters (600) and the volcanoes (601).</summary>
        public override int Order => 602;

        public override void Write(SaveWriter w) => WarningSession.Write(w.Out);

        public override void Read(SaveReader r)
        {
            WarningSession.Reset();
            WarningSession.Read(r.In);
        }

        public override void ReadMissing(SaveReader r) => WarningSession.Reset();
    }
}
