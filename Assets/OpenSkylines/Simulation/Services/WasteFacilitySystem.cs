using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Where collected waste goes (issue #284, docs/design/SERVICES.md "Waste
    /// facilities"): the city's landfills, recycling, composting and transfer
    /// stations (service types with a <c>waste</c> table) and the utilities'
    /// waste-to-energy plants, as one sink (<see cref="WasteFacilities"/>) put
    /// first in the waste ledger's <see cref="WasteLedger.Sinks"/>. The sites are
    /// read from the ECS whenever the buildings change (a hash), also before every
    /// load, so a loaded game and the running one see the same. Each day it
    /// starts the facilities' daily intakes again and shows each one's
    /// intake (a landfill: its fill) as its <see cref="ServiceBuilding.Load"/>,
    /// in tonnes. Landfills contaminate the ground around them
    /// (<see cref="GroundContaminationSystem.Providers"/>); smell and noise near
    /// a facility are read by <see cref="ServiceCityLife"/> and land value.
    /// Saved by <see cref="WasteFacilitySaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    public sealed partial class WasteFacilitySystem : SystemBase
    {
        static readonly Action<EntityManager, List<ContaminationSource>> s_Contamination = Contamination;

        ulong m_Signature;
        bool m_Synced;
        ServiceRegistry m_Registry;
        int m_RegistryVersion = -1;
        WasteLedger m_Ledger;

        /// <summary>The world's waste facilities: the sink, the landfills' fill, totals.</summary>
        public WasteFacilities Facilities { get; } = new WasteFacilities();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Facilities.Pay = (line, cents) => EconomySession.Current?.Budget.Pay(line, cents);
            Facilities.Receive = (line, cents) => EconomySession.Current?.Budget.Receive(line, cents);
            Facilities.BeforeAccept = Sync;
            // Sinks are code, not state: there before a loaded game's first tick.
            Attach(World.GetOrCreateSystemManaged<WasteCollectionSystem>().Ledger);
            if (!GroundContaminationSystem.Providers.Contains(s_Contamination)) GroundContaminationSystem.Providers.Add(s_Contamination);
        }

        void Attach(WasteLedger ledger)
        {
            if (ledger == null || ledger == m_Ledger) return;
            if (!ledger.Sinks.Contains(Facilities)) ledger.Sinks.Insert(0, Facilities);
            m_Ledger = ledger;
        }

        protected override void OnUpdate()
        {
            Attach(WasteCollectionSystem.Of(World));
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            Sync();
            Facilities.NewDay();
            ShowLoads(EntityManager, Facilities);
        }

        /// <summary>The sites are read again at the next use (a loaded game).</summary>
        internal void Resync() => m_Synced = false;

        /// <summary>
        /// Hands the sink the facilities whenever the service buildings (ids,
        /// types, places, opening, staffing), the waste-to-energy plants or the
        /// registry changed.
        /// </summary>
        void Sync()
        {
            if (m_Ledger != null) Facilities.ExportCentsPerTonne = m_Ledger.Export.CentsPerTonne;
            List<ServicePoint> points = ServiceBuildings.Points(EntityManager);
            List<(ulong id, float x, float z)> plants = WasteToEnergyPlants(EntityManager);
            ulong h = 14695981039346656037UL;
            void Mix(long v) => h = (h ^ (ulong)v) * 1099511628211UL;
            Mix(points.Count);
            foreach (ServicePoint p in points)
            {
                Mix(p.Id);
                Mix(p.TypeKey);
                Mix(p.Open ? 1 : 0);
                Mix(p.StaffingBp);
                Mix(BitConverter.SingleToInt32Bits(p.X));
                Mix(BitConverter.SingleToInt32Bits(p.Z));
            }

            Mix(plants.Count);
            foreach ((ulong id, float x, float z) in plants)
            {
                Mix((long)id);
                Mix(BitConverter.SingleToInt32Bits(x));
                Mix(BitConverter.SingleToInt32Bits(z));
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            if (m_Synced && h == m_Signature && registry == m_Registry && registry.Version == m_RegistryVersion) return;
            m_Synced = true;
            m_Signature = h;
            m_Registry = registry;
            m_RegistryVersion = registry.Version;
            var sites = new List<WasteFacilitySite>();
            foreach (ServicePoint p in points)
            {
                if (WasteFacilitySite.From(p, registry.Find(p.TypeKey), out WasteFacilitySite site)) sites.Add(site);
            }

            foreach ((ulong id, float x, float z) in plants) sites.Add(WasteFacilitySite.WasteToEnergy(id, x, z));
            Facilities.SetSites(sites);
        }

        /// <summary>The utilities' waste-to-energy plants, by persistent id.</summary>
        static List<(ulong id, float x, float z)> WasteToEnergyPlants(EntityManager em)
        {
            var plants = new List<(ulong id, float x, float z)>();
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(e);
                if (f.Type.ToString() != WasteFacilityRules.WasteToEnergyType) continue;
                plants.Add((PersistentIds.Of(em, e), f.Position.x, f.Position.z));
            }

            plants.Sort((a, b) => a.id.CompareTo(b.id));
            return plants;
        }

        /// <summary>A landfill's load is the tonnes it holds; the others', the tonnes they took yesterday.</summary>
        static void ShowLoads(EntityManager em, WasteFacilities facilities)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                if (!facilities.TryGetSite(b.Id, out WasteFacilitySite site)) continue;
                long grams = site.Kind == WasteFacilityKind.Landfill ? facilities.Filled(b.Id) : facilities.Yesterday(b.Id);
                int load = (int)Math.Min(int.MaxValue, grams / 1_000_000);
                if (load == b.Load) continue;
                b.Load = load;
                em.SetComponentData(e, b);
            }
        }

        /// <summary>Landfills leach into the ground around them, open, closed or full; transfer stations spill a little.</summary>
        static void Contamination(EntityManager em, List<ContaminationSource> sources)
        {
            WasteFacilities facilities = Of(em.World);
            if (facilities == null) return;
            foreach (WasteFacilitySite s in facilities.Sites)
            {
                if (s.Key <= 0) continue; // the waste-to-energy plants are counted as utility facilities
                if (s.Kind == WasteFacilityKind.Landfill)
                    sources.Add(new ContaminationSource(ContaminationSourceKind.Landfill, (ulong)s.Key, s.X, s.Z, 80f, GroundContamination.LandfillPerYear));
                else if (s.Kind == WasteFacilityKind.Transfer)
                    sources.Add(new ContaminationSource(ContaminationSourceKind.Leak, (ulong)s.Key, s.X, s.Z, 30f, GroundContamination.IndustryPerYear(1)));
            }
        }

        /// <summary>Smell and noise of waste facilities at a place, 0 to 100 (<see cref="WasteFacilities.NuisanceAt"/>).</summary>
        public static int NuisanceAt(World world, float x, float z) => Of(world)?.NuisanceAt(x, z) ?? 0;

        /// <summary>The waste facilities of a world, or null when it has no such system.</summary>
        public static WasteFacilities Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<WasteFacilitySystem>()?.Facilities;
    }

    /// <summary>
    /// Waste facilities in saved games: the totals, each landfill's fill and
    /// the facilities' intakes of today and yesterday, by key
    /// (<see cref="WasteFacilities.Write"/>). A save without it (before #284)
    /// had empty landfills.
    /// </summary>
    [SaveSection]
    public sealed class WasteFacilitySaveSection : SaveSection
    {
        public override string Id => "services.waste-facilities";
        public override int Version => WasteFacilities.SaveVersion;

        public override int Order => 548;

        public override void Write(SaveWriter w)
        {
            WasteFacilities facilities = WasteFacilitySystem.Of(w.EntityManager.World);
            w.Out.Write(facilities != null);
            facilities?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            WasteFacilities facilities = WasteFacilitySystem.Of(world);
            if (!r.In.ReadBoolean()) facilities?.Clear();
            else (facilities ?? new WasteFacilities()).Read(r.In, r.Version);
            world.GetExistingSystemManaged<WasteFacilitySystem>()?.Resync();
        }

        public override void ReadMissing(SaveReader r)
        {
            World world = r.EntityManager.World;
            WasteFacilitySystem.Of(world)?.Clear();
            world.GetExistingSystemManaged<WasteFacilitySystem>()?.Resync();
        }
    }
}
