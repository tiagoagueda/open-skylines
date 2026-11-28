using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using Unity.Entities;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// What god mode's giant monster treads on (issue #356, <see cref="MonsterKind"/>;
    /// docs/design/DISASTERS.md "Giant-monster attack"). The walk itself is
    /// the kind's, stepped by the scheduler (<see cref="DisasterSystem"/>);
    /// here, each time a monster has walked half its width since the last
    /// pass (and once more as it goes), everything under the ground it
    /// covered (<see cref="MonsterWalk.SweptIntensityAt"/>) is damaged
    /// through the shared damage model (<see cref="DisasterDamage.Where"/>,
    /// an <see cref="DisasterHazard.Impact"/>: buildings and roads under its
    /// body are destroyed, those at its flanks damaged), and the toll is
    /// reported to the scheduler. Main thread; nothing of its own to save
    /// (the walk, with where the last pass left it, is the disaster's data).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    [UpdateBefore(typeof(SimClockSystem))]
    public sealed partial class MonsterAttackSystem : SystemBase
    {
        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || scheduler.Active.Count == 0) return;
            long now = SystemAPI.GetSingleton<SimClock>().CalendarMs;
            Disaster[] active = null;
            for (int i = 0; i < scheduler.Active.Count; i++)
            {
                MonsterWalk walk = MonsterKind.WalkOf(scheduler.Active[i]);
                if (walk != null && Due(walk))
                {
                    active = new Disaster[scheduler.Active.Count];
                    for (int j = 0; j < active.Length; j++) active[j] = scheduler.Active[j];
                    break;
                }
            }

            if (active == null) return;
            CompleteDependency();
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            foreach (Disaster d in active)
            {
                MonsterWalk walk = MonsterKind.WalkOf(d);
                if (walk == null || !Due(walk)) continue;
                (float minX, float minZ, float maxX, float maxZ) = walk.SweptBounds();

                // The people at home in what it treads on, before it comes down on them (issue #580).
                CasualtyCount people = Casualties(EntityManager, d, walk, clock, minX, minZ, maxX, maxZ);
                DamageSummary summary = DisasterDamage.Where(EntityManager, (x, z) => (int)(walk.SweptIntensityAt(x, z) * 1000f),
                    DisasterHazard.Impact, d.Id, DamageTargets.All, minX, minZ, maxX, maxZ);
                walk.MarkSwept();
                DisasterToll toll = summary.Toll;
                toll.Deaths += people.Deaths;
                toll.Injured += people.Injured;
                scheduler.Report(d, toll, now);
            }
        }

        /// <summary>Random stream of who the monster kills or hurts (issue #580). Never reuse it.</summary>
        public const uint CasualtyStream = 0x30D0_0580u;

        /// <summary>
        /// Everyone at home where this pass treads, by how much more of their
        /// building it ruins (<see cref="BuildingCasualties"/>: under its body a
        /// house is crushed), drawn per person; the pass's tick tells passes apart.
        /// </summary>
        static CasualtyCount Casualties(EntityManager em, Disaster d, MonsterWalk walk, in SimClock clock, float minX, float minZ, float maxX, float maxZ)
        {
            int vulnerability = DamageRules.VulnerabilityPermille(DamageTarget.Building, DisasterHazard.Impact);
            return DisasterCasualties.Take(em, d.Id, CasualtyStream, clock.Tick, clock, spot =>
            {
                if (spot.Where == Whereabouts.Out) return default;
                float x = spot.X, z = spot.Z;
                if (x < minX || x > maxX || z < minZ || z > maxZ) return default;
                int blow = (int)(walk.SweptIntensityAt(x, z) * 1000f) * vulnerability / 1000;
                if (blow <= 0) return default;
                int before = spot.Building != Entity.Null ? DisasterDamage.RecordOf(em, spot.Building)?.SeverityPermille ?? 0 : 0;
                return BuildingCasualties.Between(before, DamageRules.Combine(before, blow));
            });
        }

        /// <summary>A pass is due once it has walked half its width, and a last one when it has gone.</summary>
        static bool Due(MonsterWalk walk) => walk.Gone ? walk.SweptM > 0f : walk.SweptM >= walk.Species.WidthM * 0.5f;
    }
}
