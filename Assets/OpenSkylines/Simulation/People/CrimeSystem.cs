using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Crime in the game in progress (issue #287; <see cref="Crime"/>,
    /// docs/design/LAYERS.md "Crime"): gathers the causes each month and steps
    /// the map's saved <c>crime</c> layer (<see cref="CrimeSystem"/>); the
    /// effects read it from here. The layer is saved by
    /// <c>core.number-layers</c>; <see cref="LastMonth"/> is only a report.
    /// </summary>
    public static class CrimeSession
    {
        /// <summary>
        /// Other place sources, added each month (a stadium, a transit hub, a
        /// mod). Order does not matter: <see cref="Crime.StepMonth"/> sorts
        /// them; give each a persistent id.
        /// </summary>
        public static readonly List<Action<EntityManager, List<CrimeSource>>> Providers = new List<Action<EntityManager, List<CrimeSource>>>();

        /// <summary>
        /// How dark a place is at night, 0 (well lit) to 1 (unlit), when a
        /// street lighting model exists; null: everywhere counts as lit. Must
        /// depend only on saved state (deterministic).
        /// </summary>
        public static Func<float, float, float> Darkness;

        /// <summary>What the last month did, for the console, statistics and the map mode's note.</summary>
        public struct Report
        {
            public CrimeMonth Month;

            /// <summary>Recorded crimes last month, across the city.</summary>
            public int Incidents;

            /// <summary>Mean index at people's homes, weighted by residents.</summary>
            public float MeanAtHomes;
        }

        public static Report LastMonth;

        /// <summary>The index at a point on the current map (0 without one or before any crime).</summary>
        public static float At(float x, float z) => MapSession.HasMap ? Crime.At(MapSession.Current.NumberLayers, x, z) : 0f;

        /// <summary>Quality of life crime takes from a home there (<see cref="Crime.QualityPenalty"/>).</summary>
        public static int QualityPenaltyAt(float3 home) => Crime.QualityPenalty(At(home.x, home.z));

        /// <summary>
        /// How willing a firm is to take premises in <paramref name="b"/>,
        /// thousandths (<see cref="Crime.BusinessPermille"/>), by its main use.
        /// </summary>
        public static int BusinessPermille(in Building b)
        {
            float2 c = b.Footprint.Centre;
            float index = At(c.x, c.y);
            if (!(index > Crime.Low)) return 1000;
            return Crime.BusinessPermille(index, b.ShopsArea > 0f && b.ShopsArea >= b.OfficesArea, b.OfficesArea > 0f);
        }

        /// <summary>One month of crime on <paramref name="map"/>.</summary>
        public static Report Run(EntityManager em, TerrainMap map)
        {
            var households = new List<CrimeHousehold>();
            var places = new List<CrimeSource>();
            Gather(em, households, places);
            NumberLayer layer = Crime.Existing(map.NumberLayers);
            if (layer == null && households.Count == 0 && places.Count == 0)
            {
                LastMonth = default;
                return LastMonth;
            }

            layer ??= Crime.Layer(map.NumberLayers);
            // Police: the coverage of their buildings, and patrols' recent presence (issue #285) when there is any.
            Func<float, float, int> safetyAt = null;
            ServiceCoverageMap coverage = ServiceBuildings.Coverage(em);
            bool covered = coverage != null && coverage.AnyWith(Crime.SafetyEffect);
            NumberLayer presence = map.NumberLayers.Get(Crime.PresenceLayer);
            if (presence != null && presence.IsEmpty) presence = null;
            if (covered || presence != null)
            {
                safetyAt = (x, z) => Crime.Safety(covered ? coverage.Score(x, z, Crime.SafetyEffect) : 0, presence != null ? presence.Sample(x, z) : 0f);
            }

            // Courts and prisons (issue #286): 100 when justice works (no change), less when cases pile up or prisons overflow.
            int deterrence = JusticeStore.Deterrence(em);
            var report = new Report { Month = Crime.StepMonth(layer, households, places, safetyAt, Darkness, deterrence) };

            // Recorded crimes and the index people live with, in household id order.
            households.Sort((a, b) => a.Id.CompareTo(b.Id));
            double incidents = 0, weighted = 0;
            long people = 0;
            foreach (CrimeHousehold h in households)
            {
                float index = layer.Sample(h.X, h.Z);
                incidents += Crime.MonthlyIncidents(index, h.People);
                weighted += (double)index * h.People;
                people += h.People;
            }

            report.Incidents = (int)Math.Round(incidents);
            report.MeanAtHomes = people > 0 ? (float)(weighted / people) : 0f;
            LastMonth = report;
            return report;
        }

        /// <summary>Every household and place source in the city now.</summary>
        public static void Gather(EntityManager em, List<CrimeHousehold> households, List<CrimeSource> places)
        {
            Households(em, households);
            Buildings(em, places);
            Nightlife(places);
            foreach (Action<EntityManager, List<CrimeSource>> provider in Providers) provider(em, places);
        }

        static void Households(EntityManager em, List<CrimeHousehold> list)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> data = query.ToComponentDataArray<Household>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                Household h = data[i];
                DynamicBuffer<Person> members = em.GetBuffer<Person>(entities[i], true);
                if (members.Length == 0) continue;
                int seekers = 0;
                for (int m = 0; m < members.Length; m++)
                {
                    if (members[m].Activity == Activity.JobSeeking) seekers++;
                }

                // Homeless households stay around their last home (issue #268).
                float risk = Crime.HouseholdRisk(members.Length, seekers, h.MonthlyIncomeCents, h.HomelessState);
                list.Add(new CrimeHousehold(h.Id, h.HomePosition.x, h.HomePosition.z, members.Length, risk));
            }
        }

        static void Buildings(EntityManager em, List<CrimeSource> list)
        {
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<BuildingCondition>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<BuildingCondition> conditions = query.ToComponentDataArray<BuildingCondition>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                float2 c = b.Plot.HalfSize.x > 0f ? b.Plot.Centre : b.Footprint.Centre;
                if (Crime.BuildingSource(ids[i].Value, c.x, c.y, conditions[i].ConditionPermille, conditions[i].Abandoned, out CrimeSource s)) list.Add(s);
            }
        }

        /// <summary>Bars and clubs open late (issue #272): the economy's active firms whose hours are a night venue's.</summary>
        static void Nightlife(List<CrimeSource> list)
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null) return;
            foreach (Firm f in economy.Firms)
            {
                if (f.State != FirmState.Active || !f.Hours.Nightlife) continue;
                list.Add(new CrimeSource(CrimeCause.Nightlife, (ulong)f.Id, f.Position.X, f.Position.Z, Crime.NightlifeRadius, Crime.NightlifePoints));
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            LastMonth = default;
            // Providers and Darkness are registered by code at start-up and kept.
        }
    }

    /// <summary>
    /// Steps crime once a calendar month (issue #287), after services have
    /// assigned coverage (police) and the courts have reckoned their
    /// deterrence (#286), and before households take stock, so their
    /// satisfaction reads this month's crime.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(ServiceMonthSystem))]
    [UpdateAfter(typeof(JusticeMonthSystem))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public partial class CrimeSystem : SystemBase
    {
        /// <summary>Lets tests stop it.</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewMonth || !MapSession.HasMap) return;
            CompleteDependency();
            CrimeSession.Run(EntityManager, MapSession.Current);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Enabled = true;
    }
}
