using System;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Zoning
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
        // Cents per m² per month, and assessed value in cents per m², by use, for an ordinary plot, a new building and base
        // rents. The value is worked out as the rent times RentMarket.PriceMonths, which gives these rates (issue #273).
        public static readonly long[] RentPerM2Cents = { 0, 1200, 1000, 400, 100 };
        public static readonly long[] ValuePerM2Cents = { 0, 150_000, 150_000, 60_000, 20_000 };

        readonly EntityManager m_EntityManager;
        readonly EconomyServices m_Services;

        /// <param name="services">Whose <see cref="EconomyServices.Resources"/> say which sites reach a natural resource (issue #134); null: none does.</param>
        public FirmSites(EntityManager entityManager, EconomyServices services = null)
        {
            m_EntityManager = entityManager;
            m_Services = services;
        }

        public bool TryFindSite(string landUse, int pollutionClass, int minFloorAreaM2, string resource, MapPoint near, out FirmSite site)
        {
            site = default;

            // An extraction site opens only on premises a survey shows a deposit under (issue #134), forestry within reach of mature woods (#311), a fishing fleet by water it can moor in with fish within a day's steaming (#218).
            INaturalResources resources = m_Services?.Resources;
            if (resource != null && resources == null) return false;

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
                if (resource != null && !resources.Reaches(resource, Position(buildings[i]), (int)math.round(BusinessArea(buildings[i])))) continue;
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
            if (resource == null && Underground.UndergroundMallEditor.TryFindUnit(m_EntityManager, landUse, pollutionClass, minFloorAreaM2, near, out FirmSite unit, out long unitDistance) &&
                (bestIndex < 0 || unitDistance < best || (unitDistance == best && unit.Id < slots[bestIndex].Id)))
            {
                site = unit;
                return true;
            }

            // Business units inside placed assets with a [commerce] role (#418), on the plain distance.
            if (resource == null && Assets.AssetCommerceUnits.TryFindUnit(m_EntityManager, landUse, pollutionClass, minFloorAreaM2, near, out FirmSite inside, out long insideDistance) &&
                (bestIndex < 0 || insideDistance < best || (insideDistance == best && inside.Id < slots[bestIndex].Id)))
            {
                site = inside;
                return true;
            }

            if (bestIndex < 0) return false;
            site = View(entities[bestIndex], buildings[bestIndex], slots[bestIndex]);
            return true;
        }

        /// <summary>
        /// Why a firm of an industry may find no premises, for scripted checks (#619): how many
        /// buildings of its land use stand, how many of those fit its pollution and size, are
        /// vacant, and reach its resource (deposit surveyed, inside a permit).
        /// </summary>
        public string Explain(string landUse, int pollutionClass, int minFloorAreaM2, string resource)
        {
            INaturalResources resources = m_Services?.Resources;
            using EntityQuery query = Query();
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<FirmSiteSlot> slots = query.ToComponentDataArray<FirmSiteSlot>(Allocator.Temp);
            int ofUse = 0, fit = 0, vacant = 0, reach = 0;
            for (int i = 0; i < buildings.Length; i++)
            {
                ZoneRules zone = ZoneCatalog.FromValue(buildings[i].Zone);
                if (zone == null || !GroupFits(landUse, zone.Group)) continue;
                ofUse++;
                if (zone.MaxPollutionClass < pollutionClass || BusinessArea(buildings[i]) < minFloorAreaM2) continue;
                fit++;
                if (slots[i].FirmId >= 0) continue;
                vacant++;
                if (resource == null || (resources != null && resources.Reaches(resource, Position(buildings[i]), (int)math.round(BusinessArea(buildings[i]))))) reach++;
            }

            return $"{ofUse} {landUse} premises, {fit} fit, {vacant} vacant, {reach} reach {resource ?? "-"}";
        }

        public bool TryGetSite(int siteId, out FirmSite site)
        {
            site = default;
            if (!Find(siteId, out Entity e))
            {
                return Underground.UndergroundMallEditor.TryGetUnit(m_EntityManager, siteId, out site)
                    || Assets.AssetCommerceUnits.TryGetUnit(m_EntityManager, siteId, out site);
            }

            site = View(e, m_EntityManager.GetComponentData<Building>(e), m_EntityManager.GetComponentData<FirmSiteSlot>(e));
            return true;
        }

        /// <summary>A building's premises as the economy sees them (the rent its owner collects, issue #274); false when it has none.</summary>
        public bool SiteOf(Entity building, out FirmSite site)
        {
            site = default;
            if (!m_EntityManager.HasComponent<FirmSiteSlot>(building) || !m_EntityManager.HasComponent<Building>(building)) return false;
            site = View(building, m_EntityManager.GetComponentData<Building>(building), m_EntityManager.GetComponentData<FirmSiteSlot>(building));
            return true;
        }

        public void Occupy(int siteId, int firmId) => SetFirm(siteId, firmId);

        public void Vacate(int siteId) => SetFirm(siteId, -1);

        void SetFirm(int siteId, int firmId)
        {
            if (!Find(siteId, out Entity e))
            {
                if (!Underground.UndergroundMallEditor.SetUnitFirm(m_EntityManager, siteId, firmId))
                {
                    Assets.AssetCommerceUnits.SetUnitFirm(m_EntityManager, siteId, firmId);
                }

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

        /// <summary>
        /// The premises' asking rent and assessed value (its price for a sale):
        /// by use, the rate per m² for an ordinary plot and a new building,
        /// scaled by what the plot is worth (issue #109: access, services,
        /// views, nuisances, sewage problems and floods), the building's
        /// condition and the use's rent index from demand (issue #273).
        /// </summary>
        FirmSite View(Entity e, in Building b, in FirmSiteSlot slot)
        {
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            RentMarket rents = RentMarketSession.Of(m_EntityManager);
            int worth = LandValueSession.PlotPermille(LandValueSession.Layer(m_EntityManager), b.Footprint);
            int quality = RentMarketSession.QualityPermille(m_EntityManager, e);
            long rent = 0, value = 0;
            for (int u = 1; u < ZoneRules.UseCount; u++)
            {
                long area = (long)math.round(b.Area((BuildingUse)u));
                if (area <= 0) continue;
                long useRent = rents.Rent(u, area * RentPerM2Cents[u], worth, quality);
                rent += useRent;
                value += RentMarket.Price(u, useRent);
            }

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

namespace OpenSquare.Simulation.Zoning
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
            // A save from before environmental permits (issue #136): the extraction sites working in it get theirs.
            Core.Geology.ExtractionPermits permits = Economy.ExtractionPermitSession.Current;
            if (permits.GrandfatherPending && EconomySession.Current != null && SystemAPI.TryGetSingleton(out Core.SimClock clock))
            {
                permits.Grandfather(EconomySession.Current.Firms, clock.DayNumber);
            }

            EconomyServices services = EconomySession.Services;
            if (services == null || ReferenceEquals(services, m_HookedUp))
            {
                return;
            }

            if (services.Sites is VirtualSites || services.Sites == null)
            {
                services.Sites = new FirmSites(EntityManager, services);
            }

            // The map's deposits, which extraction sites reach and empty (issue #134).
            // Quarries and clay pits lower the ground as they dig (issue #135).
            // And its forests, which forestry fells and replants (issue #311).
            // A quarry, mine or field opens only inside an environmental permit (issue #136).
            // And its fish, which fishing fleets landing at its shores and ports catch (issue #218).
            services.Resources ??= new Core.Fishing.FishingResources(() => FishingSession.Current,
                new Core.Forestry.ForestResources(() => ForestrySession.Current,
                    new ExtractionSites(() => Economy.ResourceSurveySession.Deposits, PitGround, () => Economy.ExtractionPermitSession.Current)),
                () => FishingSession.Harbours);

            // Outages at their premises slow or shut the firms there.
            if (services.Utilities is AllServices || services.Utilities == null)
            {
                services.Utilities = new FirmSiteServices(EntityManager);
            }

            m_HookedUp = services;
        }

        static Core.Terrain.TerrainPitGround s_PitGround;

        /// <summary>The open map's ground for open pits, or null with no map.</summary>
        static IPitGround PitGround()
        {
            if (!Core.Terrain.MapSession.HasMap) return null;
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            if (s_PitGround == null || s_PitGround.Map != map) s_PitGround = new Core.Terrain.TerrainPitGround(map);
            return s_PitGround;
        }
    }
}
