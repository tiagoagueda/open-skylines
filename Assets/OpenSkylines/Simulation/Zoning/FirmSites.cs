using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// The economy's view of business premises (<see cref="IFirmSites"/>):
    /// every finished building with shops, offices, industry or farm floor
    /// area is one site a firm can occupy. Rents and assessed values are rates
    /// per square metre by use for an ordinary plot, scaled by the plot's land
    /// value (issue #109), which takes in sewage problems and floods
    /// (<see cref="LandValueSession.PlotPermille(EntityManager, in Rect2)"/>).
    /// </summary>
    public sealed class FirmSites : IFirmSites
    {
        // Cents per m² per month, and assessed value in cents per m², by use.
        public static readonly long[] RentPerM2Cents = { 0, 1200, 1000, 400, 100 };
        public static readonly long[] ValuePerM2Cents = { 0, 150_000, 150_000, 60_000, 20_000 };

        readonly EntityManager m_EntityManager;

        public FirmSites(EntityManager entityManager) => m_EntityManager = entityManager;

        public bool TryFindSite(string landUse, int pollutionClass, int minFloorAreaM2, string resource, MapPoint near, out FirmSite site)
        {
            site = default;
            if (resource != null)
            {
                // Natural resources (M3) are not on the map yet, so no site reaches one.
                return false;
            }

            using EntityQuery query = Query();
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp);
            long best = long.MaxValue;
            int bestIndex = -1;
            for (int i = 0; i < buildings.Length; i++)
            {
                if (slots[i].FirmId >= 0) continue;
                ZoneRules zone = ZoneCatalog.FromValue(buildings[i].Zone);
                if (zone == null || !GroupFits(landUse, zone.Group) || zone.MaxPollutionClass < pollutionClass) continue;
                if (BusinessArea(buildings[i]) < minFloorAreaM2) continue;
                // Nearest, weighed by the broadband at the premises: offices seek it out, shops less (BroadbandDemand);
                // and by crime around them: shops shun it most (issue #287).
                int factor = BroadbandFactor(entities[i], buildings[i]) * People.CrimeSession.BusinessPermille(buildings[i]) / 1000;
                long distance = BroadbandDemand.WeighedDistance(Position(buildings[i]).DistanceTo(near), factor);
                if (distance < best || (distance == best && slots[i].Id < slots[bestIndex].Id))
                {
                    best = distance;
                    bestIndex = i;
                }
            }

            // Shop units in underground malls compete on the same weighed distance; ties go to the lower site id.
            if (Underground.UndergroundMallEditor.TryFindUnit(m_EntityManager, landUse, pollutionClass, minFloorAreaM2, near, out FirmSite unit, out long unitDistance) &&
                (bestIndex < 0 || unitDistance < best || (unitDistance == best && unit.Id < slots[bestIndex].Id)))
            {
                site = unit;
                return true;
            }

            if (bestIndex < 0) return false;
            site = View(LandValueSession.Layer(m_EntityManager), buildings[bestIndex], slots[bestIndex]);
            return true;
        }

        public bool TryGetSite(int siteId, out FirmSite site)
        {
            site = default;
            if (!Find(siteId, out Entity e)) return Underground.UndergroundMallEditor.TryGetUnit(m_EntityManager, siteId, out site);
            site = View(LandValueSession.Layer(m_EntityManager), m_EntityManager.GetComponentData<Building>(e), m_EntityManager.GetComponentData<FirmSiteSlot>(e));
            return true;
        }

        public void Occupy(int siteId, int firmId) => SetFirm(siteId, firmId);

        public void Vacate(int siteId) => SetFirm(siteId, -1);

        void SetFirm(int siteId, int firmId)
        {
            if (!Find(siteId, out Entity e))
            {
                Underground.UndergroundMallEditor.SetUnitFirm(m_EntityManager, siteId, firmId);
                return;
            }

            FirmSiteSlot slot = m_EntityManager.GetComponentData<FirmSiteSlot>(e);
            slot.FirmId = firmId;
            m_EntityManager.SetComponentData(e, slot);
        }

        bool Find(int siteId, out Entity entity)
        {
            entity = Entity.Null;
            using EntityQuery query = m_EntityManager.CreateEntityQuery(typeof(Building), typeof(FirmSiteSlot));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp);
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i].Id == siteId)
                {
                    entity = entities[i];
                    return true;
                }
            }

            return false;
        }

        /// <summary>Finished buildings with premises (a site under construction cannot take a firm yet, one coming down no longer can).</summary>
        EntityQuery Query() => m_EntityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<FirmSiteSlot>() },
            None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
        });

        /// <summary>A firm asking for commercial land also fits a mixed town centre; anything else must match.</summary>
        public static bool GroupFits(string wanted, string group) =>
            string.Equals(wanted, group, StringComparison.OrdinalIgnoreCase) ||
            (string.Equals(wanted, "commercial", StringComparison.OrdinalIgnoreCase) && group == "mixed");

        public static float BusinessArea(in Building b) => b.ShopsArea + b.OfficesArea + b.IndustryArea + b.FarmingArea;

        /// <summary>How much a building's business floor (homes left out) cares about broadband, thousandths.</summary>
        public static int BroadbandSensitivity(in Building b)
        {
            var area = new long[ZoneRules.UseCount];
            for (int u = 1; u < ZoneRules.UseCount; u++)
            {
                area[u] = (long)math.round(b.Area((BuildingUse)u));
            }

            return BroadbandDemand.MixSensitivityPermille(area);
        }

        /// <summary>
        /// The broadband factor of premises (<see cref="BroadbandDemand.FactorPermille"/>) from
        /// its building's link at the last utility solve; 1000 before the first solve.
        /// </summary>
        int BroadbandFactor(Entity e, in Building b)
        {
            if (Utilities.UtilityStatus.SolvedAtMs == 0 || !m_EntityManager.HasComponent<UtilityService>(e)) return 1000;
            UtilityService s = m_EntityManager.GetComponentData<UtilityService>(e);
            int quality = BroadbandDemand.QualityPermille(Telecom.Felt(s.Data, s.DataKbps), Utilities.UtilityStatus.Telecom.ExpectedKbps);
            return BroadbandDemand.FactorPermille(BroadbandSensitivity(b), quality);
        }

        static MapPoint Position(in Building b) => new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));

        static FirmSite View(Core.Terrain.Layers.NumberLayer landValue, in Building b, in FirmSiteSlot slot)
        {
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            long rent = 0, value = 0;
            for (int u = 1; u < ZoneRules.UseCount; u++)
            {
                long area = (long)math.round(b.Area((BuildingUse)u));
                rent += area * RentPerM2Cents[u];
                value += area * ValuePerM2Cents[u];
            }

            // What the plot is worth (issue #109): access, services, views, nuisances, and sewage problems and floods.
            int worth = LandValueSession.PlotPermille(landValue, b.Footprint);
            rent = rent * worth / 1000;
            value = value * worth / 1000;

            return new FirmSite
            {
                Id = slot.Id,
                Position = Position(b),
                FloorAreaM2 = (int)math.round(BusinessArea(b)),
                LandUse = zone?.Group ?? string.Empty,
                MaxPollutionClass = zone?.MaxPollutionClass ?? 0,
                MonthlyRentCents = rent,
                AssessedValueCents = value,
            };
        }
    }
}

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Hands the economy the real business premises instead of its stand-in,
    /// once each time its services are created. A developer demo or a loaded
    /// save that puts its own stand-in there afterwards keeps it.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class FirmSitesHookupSystem : SystemBase
    {
        EconomyServices m_HookedUp;

        protected override void OnUpdate()
        {
            EconomyServices services = EconomySession.Services;
            if (services == null || ReferenceEquals(services, m_HookedUp))
            {
                return;
            }

            if (services.Sites is VirtualSites || services.Sites == null)
            {
                services.Sites = new FirmSites(EntityManager);
            }

            // Outages at their premises slow or shut the firms there.
            if (services.Utilities is AllServices || services.Utilities == null)
            {
                services.Utilities = new FirmSiteServices(EntityManager);
            }

            m_HookedUp = services;
        }
    }
}
