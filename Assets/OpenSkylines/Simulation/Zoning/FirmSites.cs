using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// The economy's view of business premises (<see cref="IFirmSites"/>):
    /// every finished building with shops, offices, industry or farm floor
    /// area is one site a firm can occupy. Rents and assessed values are flat
    /// rates per square metre by use until land value exists (M4), lowered
    /// where sewage problems or floods hit (<see cref="Utilities.SanitationSession.LandValuePermille"/>).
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
                long distance = Position(buildings[i]).DistanceTo(near);
                if (distance < best || (distance == best && slots[i].Id < slots[bestIndex].Id))
                {
                    best = distance;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0) return false;
            site = View(buildings[bestIndex], slots[bestIndex]);
            return true;
        }

        public bool TryGetSite(int siteId, out FirmSite site)
        {
            site = default;
            if (!Find(siteId, out Entity e)) return false;
            site = View(m_EntityManager.GetComponentData<Building>(e), m_EntityManager.GetComponentData<FirmSiteSlot>(e));
            return true;
        }

        public void Occupy(int siteId, int firmId) => SetFirm(siteId, firmId);

        public void Vacate(int siteId) => SetFirm(siteId, -1);

        void SetFirm(int siteId, int firmId)
        {
            if (!Find(siteId, out Entity e)) return;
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

        static MapPoint Position(in Building b) => new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));

        static FirmSite View(in Building b, in FirmSiteSlot slot)
        {
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            long rent = 0, value = 0;
            for (int u = 1; u < ZoneRules.UseCount; u++)
            {
                long area = (long)math.round(b.Area((BuildingUse)u));
                rent += area * RentPerM2Cents[u];
                value += area * ValuePerM2Cents[u];
            }

            // Sewage backing up, spills and floods nearby bring rents and values down.
            int worth = Utilities.SanitationSession.LandValuePermille(new float3(b.Footprint.Centre.x, 0f, b.Footprint.Centre.y));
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
