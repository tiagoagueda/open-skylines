using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>Singleton holding the world's <see cref="JusticeLedger"/> (issue #286).</summary>
    public sealed class JusticeState : IComponentData
    {
        public JusticeLedger Ledger = new JusticeLedger();
    }

    /// <summary>
    /// The justice system's entry points for other systems (issue #286,
    /// docs/design/SERVICES.md "Courts and prisons"):
    /// <list type="bullet">
    /// <item><see cref="FileCases"/>: the police (#285) for arrests, crime (#287)
    /// for offences brought to court;</item>
    /// <item><see cref="Deterrence"/>: 0 to 100, what crime reads (100 = a
    /// justice system that works, less = more crime).</item>
    /// </list>
    /// Call them from simulation systems only, so the game stays deterministic.
    /// </summary>
    public static class JusticeStore
    {
        /// <summary>The world's ledger, made on first use.</summary>
        public static JusticeLedger Of(EntityManager em) => State(em).Ledger;

        public static void FileCases(EntityManager em, int cases) => Of(em).FileCases(cases);

        public static int Deterrence(EntityManager em) => Of(em).Deterrence;

        internal static void Replace(EntityManager em, JusticeLedger ledger) => State(em).Ledger = ledger ?? new JusticeLedger();

        static JusticeState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(JusticeState));
            if (!q.IsEmpty) return em.GetComponentData<JusticeState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "Justice"); // i18n-ignore: entity name for the debugger
            var state = new JusticeState();
            em.AddComponentData(e, state);
            return state;
        }

        /// <summary>
        /// One month of justice: the capacity of the city's courts and prisons
        /// (staffed by <see cref="ServiceMonthSystem"/> just before), the
        /// ledger's month, then each court's and prison's <c>Load</c> (cases
        /// heard, prisoners held), shared by room. Public so tests can run it.
        /// </summary>
        public static JusticeMonth RunMonth(EntityManager em)
        {
            int residents = 0;
            using (EntityQuery pq = em.CreateEntityQuery(ComponentType.ReadOnly<PeopleSingleton>(), ComponentType.ReadOnly<PopulationStats>()))
            {
                if (pq.TryGetSingletonEntity<PeopleSingleton>(out Entity pe)) residents = em.GetComponentData<PopulationStats>(pe).Residents;
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            JusticeLedger ledger = Of(em);
            JusticeMonth month = ledger.RunMonth(JusticeCapacity.Of(registry, ServiceBuildings.Points(em), residents), residents);

            var courts = new List<(Entity e, int room)>();
            var prisons = new List<(Entity e, int room)>();
            using (EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding)))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                var sorted = new List<(int id, Entity e)>();
                foreach (Entity e in entities) sorted.Add((em.GetComponentData<ServiceBuilding>(e).Id, e));
                sorted.Sort((a, b) => a.id.CompareTo(b.id));
                foreach ((int _, Entity e) in sorted)
                {
                    ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                    ServiceType type = registry.Find(b.TypeKey);
                    if (type == null) continue;
                    var p = new ServicePoint { Id = b.Id, TypeKey = b.TypeKey, Open = b.Open, StaffingBp = b.StaffingBp };
                    if (type.Demand == ServiceDemand.Cases) courts.Add((e, JusticeCapacity.Room(type, p)));
                    else if (type.Demand == ServiceDemand.Inmates) prisons.Add((e, JusticeCapacity.Room(type, p)));
                }
            }

            SetLoads(em, courts, month.CourtStandIn ? 0 : month.Heard);
            SetLoads(em, prisons, month.PrisonStandIn ? 0 : ledger.Inmates);
            return month;
        }

        static void SetLoads(EntityManager em, List<(Entity e, int room)> buildings, int total)
        {
            var rooms = new List<int>(buildings.Count);
            foreach ((Entity _, int room) in buildings) rooms.Add(room);
            int[] shares = JusticeLedger.ShareOut(total, rooms);
            for (int i = 0; i < buildings.Count; i++)
            {
                ServiceBuilding b = em.GetComponentData<ServiceBuilding>(buildings[i].e);
                b.Load = shares[i];
                em.SetComponentData(buildings[i].e, b);
            }
        }
    }

    /// <summary>
    /// Runs the courts and prisons at the start of each month, right after
    /// the services are staffed and coverage assigned (<see cref="ServiceMonthSystem"/>):
    /// <see cref="JusticeStore.RunMonth"/>. Cases filed during the month wait
    /// in the backlog until then.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    public partial class JusticeMonthSystem : SystemBase
    {
        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            if (!SystemAPI.GetSingleton<SimClock>().StartedNewMonth) return;
            CompleteDependency();
            JusticeStore.RunMonth(EntityManager);
        }
    }

    /// <summary>
    /// Saves the justice ledger (<see cref="JusticeLedger.Write"/>): the
    /// backlog, the prisoners and their release months, the carried
    /// remainders, the last month and the totals. A save without it opens
    /// with an empty backlog and no prisoners.
    /// </summary>
    [SaveSection]
    public sealed class JusticeSaveSection : SaveSection
    {
        public override string Id => "services.justice";
        public override int Version => 1;

        /// <summary>After the service buildings (430) and levels (431).</summary>
        public override int Order => 436;

        public override void Write(SaveWriter w) => JusticeStore.Of(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            JusticeStore.Replace(r.EntityManager, JusticeLedger.Read(i));
        }

        public override void ReadMissing(SaveReader r) => JusticeStore.Replace(r.EntityManager, new JusticeLedger());
    }
}
