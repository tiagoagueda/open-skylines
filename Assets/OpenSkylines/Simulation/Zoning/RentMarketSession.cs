using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// The city's rent levels (<see cref="RentMarket"/>, issue #273), one per
    /// world: the housing market (<see cref="ZonedHousingMarket"/>) and the
    /// firm premises (<see cref="FirmSites"/>) ask their rents and prices
    /// from it. Once a month (<see cref="RentMarketSystem"/>) each segment's
    /// index moves with its vacancy: homes from the housing market (social
    /// homes left out), premises by floor area of each use, empty when no firm
    /// is in them. Saved (<see cref="RentMarketSaveSection"/>). Main thread.
    /// </summary>
    public static class RentMarketSession
    {
        static World s_World;
        static RentMarket s_Market;

        /// <summary>This world's rent levels (base rents in a world that has none yet).</summary>
        public static RentMarket Of(EntityManager em)
        {
            if (s_Market == null || s_World != em.World)
            {
                s_World = em.World;
                s_Market = new RentMarket();
            }

            return s_Market;
        }

        /// <summary>
        /// One month: steps every segment from its vacancy now. Homes are
        /// counted by the housing market (null when the city has only the
        /// stand-in flats: the housing index then stays).
        /// </summary>
        public static void StepMonth(EntityManager em, ZonedHousingMarket housing)
        {
            RentMarket market = Of(em);
            if (housing != null)
            {
                market.Step(RentMarket.Housing, housing.ZonedHomes - housing.SocialHomes, housing.ZonedVacant - housing.SocialVacant);
            }

            var area = new long[RentMarket.SegmentCount];
            var empty = new long[RentMarket.SegmentCount];
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<FirmSiteSlot>(), ComponentType.ReadOnly<Building>(),
                       ComponentType.Exclude<UnderConstruction>(), ComponentType.Exclude<UnderDemolition>()))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            using (NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp))
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    for (int u = 1; u < RentMarket.SegmentCount; u++)
                    {
                        long m2 = (long)math.round(buildings[i].Area((BuildingUse)u));
                        area[u] += m2;
                        if (slots[i].FirmId < 0) empty[u] += m2;
                    }
                }
            }

            for (int u = 1; u < RentMarket.SegmentCount; u++)
            {
                market.Step(u, area[u], empty[u]);
            }
        }

        /// <summary>A building's quality for its rent and price (<see cref="RentMarket.QualityPermille"/>), from its condition; a building without one is as new.</summary>
        public static int QualityPermille(EntityManager em, Entity building)
        {
            int condition = em.HasComponent<BuildingCondition>(building)
                ? em.GetComponentData<BuildingCondition>(building).ConditionPermille
                : BuildingAgeing.Full;
            return RentMarket.QualityPermille(BuildingAgeing.HomeQuality(condition));
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_World = null;
            s_Market = null;
        }
#endif
    }

    /// <summary>The rent indices (issue #273). A save without them opens at base rents.</summary>
    [SaveSection]
    public sealed class RentMarketSaveSection : SaveSection
    {
        public override string Id => "economy.rents";
        public override int Version => 1;

        public override void Write(SaveWriter w) => RentMarketSession.Of(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r) => RentMarketSession.Of(r.EntityManager).Read(r.In);

        public override void ReadMissing(SaveReader reader) => RentMarketSession.Of(reader.EntityManager).Reset();
    }

    /// <summary>
    /// Moves the rent indices on the first day of each month, after the
    /// housing market has counted its homes and before households pay the
    /// month's rent, then has the market ask the new rents.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(HousingMarketSystem))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public partial class RentMarketSystem : SystemBase
    {
        /// <summary>Lets tests hold rents still.</summary>
        public static bool Enabled = true;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewMonth) return;
            CompleteDependency();
            ZonedHousingMarket housing = CityMarkets.Housing as ZonedHousingMarket;
            if (housing != null && !housing.EntityManager.Equals(EntityManager)) housing = null;
            RentMarketSession.StepMonth(EntityManager, housing);
            housing?.Refresh();
        }
    }
}
