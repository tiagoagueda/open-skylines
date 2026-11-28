using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Disasters;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Fire, police and health answering disasters (issue #359,
    /// docs/design/SERVICES.md "Disaster response"), on
    /// <see cref="DisasterResponse"/> and the service dispatcher. Once a
    /// second of the movement clock, after the service vehicles and the
    /// disasters' step (<see cref="DisasterSystem"/>):
    /// <list type="bullet">
    /// <item>reads the disasters striking or in their aftermath from the
    /// disaster scheduler (<see cref="DisasterSession.Scheduler"/>, #342),
    /// those whose hazards call for crews (not an epidemic or a drought), as
    /// <see cref="DisasterScene"/>s: place, reach, severity, the buildings
    /// fallen and damaged from their toll, and the people hurt;</item>
    /// <item>when a disaster is first seen, and every game hour while it
    /// strikes, finds who it hurt: each person at home where it hits
    /// (<c>Disaster.IntensityAt</c>) by their own draw
    /// (<see cref="DisasterResponseRules.IsHurt"/>); each is an emergency of
    /// the health service (<see cref="HealthCare.Report"/>,
    /// <see cref="EmergencyCause.Disaster"/>), so an ambulance takes them to
    /// hospital, and the disaster's toll counts them;</item>
    /// <item>keeps fire engines, police cars and ambulances called to each
    /// scene for the work it needs, as emergencies on the one dispatcher
    /// (<see cref="DisasterResponse.Step"/>);</item>
    /// <item>when a response closes, tells politics how it went
    /// (<see cref="PoliticsWorld.ReportFailure"/>, <see cref="FailureKind.DisasterResponse"/>):
    /// a big disaster handled poorly is a scandal for the mayor.</item>
    /// </list>
    /// Saved by <see cref="DisasterResponseSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ServiceDispatchSystem))]
    [UpdateAfter(typeof(DisasterSystem))]
    public sealed partial class DisasterResponseSystem : SystemBase
    {
        ServiceDispatcher m_Handled;
        readonly List<DisasterScene> m_Scenes = new List<DisasterScene>();
        readonly List<DisasterResponseOutcome> m_Closed = new List<DisasterResponseOutcome>();

        /// <summary>The world's disaster response.</summary>
        public DisasterResponse Response { get; } = new DisasterResponse();

        /// <summary>The disaster response of a world, or null when it has no such system.</summary>
        public static DisasterResponse Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<DisasterResponseSystem>()?.Response;

        /// <summary>Whether a disaster calls for crews on the scene: not an epidemic or a drought (their own systems answer them).</summary>
        public static bool NeedsCrews(DisasterHazard hazards) =>
            (hazards & (DisasterHazard.Water | DisasterHazard.Shaking | DisasterHazard.Fire | DisasterHazard.Wind
                        | DisasterHazard.Ground | DisasterHazard.Impact | DisasterHazard.Ash)) != 0;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();

            // Handlers are code: there before the dispatcher's first update, also in a loaded game.
            Response.HandleOn(World.GetOrCreateSystemManaged<ServiceDispatchSystem>().Dispatcher);
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            ServiceDispatcher dispatcher = Dispatcher();
            if (clock.Tick % SimConstants.TicksPerSecond != 0) return;
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null && Response.Count == 0) return;
            CompleteDependency();

            if (scheduler != null) Follow(scheduler, clock);
            m_Closed.Clear();
            Response.Step(clock.Tick, dispatcher, m_Closed);
            foreach (DisasterResponseOutcome o in m_Closed) Judge(o);
        }

        /// <summary>The world's dispatcher, with the response's handlers registered on it.</summary>
        ServiceDispatcher Dispatcher()
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            if (dispatcher != null && dispatcher != m_Handled)
            {
                Response.HandleOn(dispatcher);
                m_Handled = dispatcher;
            }

            return dispatcher;
        }

        /// <summary>The disasters the crews answer now, with who they hurt; those gone from the list end.</summary>
        void Follow(DisasterScheduler scheduler, in SimClock clock)
        {
            m_Scenes.Clear();
            HealthCare care = HealthSystem.CareOf(World);
            // A copy: reporting a toll raises events whose subscribers may start disasters.
            foreach (Disaster d in new List<Disaster>(scheduler.Active))
            {
                if (d.Phase != DisasterPhase.Impact && d.Phase != DisasterPhase.Aftermath) continue;
                if (d.Kind == null || !NeedsCrews(d.Kind.Hazards)) continue;
                SceneResponse s = Response.Report(SceneOf(d, Response.Scene(d.Id)?.Hurt ?? 0), clock.Tick);
                if (s == null)
                {
                    // Answered already, in a long aftermath: listed so it is not forgotten.
                    m_Scenes.Add(SceneOf(d, 0));
                    continue;
                }

                bool due = s.CasualtiesCheckedMs == long.MinValue
                           || (d.Phase == DisasterPhase.Impact && clock.CalendarMs - s.CasualtiesCheckedMs >= DisasterResponseRules.CasualtyCheckMs);
                if (due)
                {
                    s.CasualtiesCheckedMs = clock.CalendarMs;
                    int hurt = FindHurt(d, s, care, clock);
                    int beyond = s.Hurt - d.Toll.Injured;
                    if (hurt > 0 && beyond > 0) scheduler.Report(d, new DisasterToll { Injured = beyond }, clock.CalendarMs);
                }

                DisasterScene scene = SceneOf(d, s.Hurt);
                Response.Report(scene, clock.Tick);
                m_Scenes.Add(scene);
            }

            Response.Sync(m_Scenes, clock.Tick);
        }

        static DisasterScene SceneOf(Disaster d, int hurt) => new DisasterScene
        {
            Id = d.Id,
            Kind = d.KindId,
            X = d.Place.X,
            Z = d.Place.Z,
            RadiusMetres = d.RadiusM,
            SeverityBp = (int)System.Math.Round(Clamp01(d.Severity) * 10_000),
            Casualties = System.Math.Max(hurt, d.Toll.Injured),
            Collapsed = DisasterResponseRules.RescuesFor(d.Toll.Destroyed, d.Toll.Damaged),
            Active = d.Phase == DisasterPhase.Impact,
        };

        /// <summary>
        /// How hard the disaster hits at a home: its own footprint while it
        /// strikes; once past (a quake over between two looks), the plain
        /// fall-off from its place by its severity.
        /// </summary>
        static float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d.Phase == DisasterPhase.Impact) return d.IntensityAt(x, z, nowMs);
            float r = d.RadiusM;
            if (r <= 0) return 0f;
            float dx = x - d.Place.X, dz = z - d.Place.Z;
            float dist = (float)System.Math.Sqrt(dx * dx + dz * dz);
            if (dist >= r) return 0f;
            float fall = 1f - dist / r;
            return (float)Clamp01(d.Severity) * fall * fall * (3f - 2f * fall);
        }

        static double Clamp01(double v) => double.IsNaN(v) || v < 0 ? 0 : v > 1 ? 1 : v;

        /// <summary>
        /// Everyone at home where the disaster hits, in household order, by
        /// their own draw; each newly hurt is an emergency of the health service
        /// (the first <see cref="DisasterResponseRules.MaxDispatchedCasualties"/>
        /// with an ambulance of their own). Returns how many were newly hurt.
        /// </summary>
        int FindHurt(Disaster d, SceneResponse s, HealthCare care, in SimClock clock)
        {
            // A kind that takes its casualties from the households itself (issue #580) has made its hurt emergencies already.
            if (d.Kind != null && d.Kind.CountsOwnCasualties) return 0;
            EntityManager em = EntityManager;
            int today = (int)clock.DayNumber;
            int found = 0;
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                if (h.IsHomeless) continue;
                float x = h.HomePosition.x, z = h.HomePosition.z;
                float intensity = IntensityAt(d, x, z, clock.CalendarMs);
                if (intensity <= 0f) continue;
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    if (!DisasterResponseRules.IsHurt(clock.WorldSeed, d.Id, p.Id, intensity, d.Warned)) continue;
                    if (!Response.MarkHurt(d.Id, p.Id)) continue;
                    found++;
                    if (care == null) continue;
                    int age = Demography.AgeOn(p.BirthDay, today);
                    Unity.Mathematics.Random random = SimRandom.ForKey(clock.WorldSeed, DisasterResponseRules.InjuryStream + 1, d.Id, p.Id);
                    bool critical = random.NextInt(0, 100) < HealthRules.CriticalPercent(EmergencyCause.Disaster, age);
                    uint draw = random.NextUInt();
                    bool dispatch = s.Hurt <= DisasterResponseRules.MaxDispatchedCasualties;
                    care.Report(h.Id, p.Id, age, EmergencyCause.Disaster, critical, x, z, clock.CalendarMs, draw, dispatch);
                }
            }

            return found;
        }

        /// <summary>A big disaster handled worse than the city is expected to handle it is a scandal for the mayor.</summary>
        static void Judge(in DisasterResponseOutcome o)
        {
            if (o.SeverityBp < DisasterResponseRules.JudgedFromSeverityBp || GameSession.IsScenarioEditor) return;
            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null) return;
            string name = DisasterRegistry.Default.Get(o.Kind)?.Name ?? o.Kind;
            politics.ReportFailure(FailureKind.DisasterResponse, new LocalText("the response to the {0}", new LocalText(name)),
                DisasterResponseRules.ExpectedQualityBp, o.QualityBp, new MapPoint((int)o.X, (int)o.Z));
        }
    }

    /// <summary>
    /// The disaster response in saved games (issue #359,
    /// <see cref="DisasterResponse.Write"/>): the totals and every scene still
    /// answered, with each service's work and its units' calls, and the
    /// people hurt there. After the service vehicles (545), whose jobs it
    /// refers to; jobs the loaded dispatcher lacks are called again. A save
    /// without it had no disaster being answered.
    /// </summary>
    [SaveSection]
    public sealed class DisasterResponseSaveSection : SaveSection
    {
        public override string Id => "services.disaster-response";
        public override int Version => DisasterResponse.SaveVersion;
        public override int Order => 547;

        public override void Write(SaveWriter w)
        {
            DisasterResponse response = DisasterResponseSystem.Of(w.EntityManager.World) ?? new DisasterResponse();
            response.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            DisasterResponse response = DisasterResponseSystem.Of(world) ?? new DisasterResponse();
            response.Read(r.In, r.Version);
            response.Reconcile(ServiceDispatchSystem.Of(world));
        }

        public override void ReadMissing(SaveReader r) => DisasterResponseSystem.Of(r.EntityManager.World)?.Clear();
    }
}
