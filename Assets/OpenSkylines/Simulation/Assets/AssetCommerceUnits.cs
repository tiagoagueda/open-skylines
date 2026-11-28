using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Assets
{
    /// <summary>
    /// One business unit inside a placed asset (#418, <see cref="AssetCommerce"/>):
    /// a firm site the economy lets like a shop unit in a mall. Kept on the
    /// placed asset's entity and saved with it (<see cref="AssetCommerceSaveSection"/>).
    /// </summary>
    [InternalBufferCapacity(2)]
    public struct CommerceUnit : IBufferElementData
    {
        public int SiteId;

        /// <summary>The firm in it; -1 while vacant.</summary>
        public int FirmId;

        public int FloorAreaM2;
        public CommerceKind Kind;
    }

    /// <summary>
    /// The business units of placed assets with a <c>[commerce]</c> role
    /// (#418). <see cref="AssetCommerceSystem"/> gives a placed asset its units
    /// the first tick it stands (site ids from the buildings' registry, so
    /// they never clash with buildings' or malls' premises), in placed-asset
    /// id order so every machine gives the same ids; <see cref="FirmSites"/>
    /// offers them to firms with the buildings' premises and the malls' units.
    /// Commercial land use, no pollution.
    /// </summary>
    public static class AssetCommerceUnits
    {
        static IEnumerable<(Entity Entity, PlacedAsset Asset)> WithUnits(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PlacedAsset>(), ComponentType.ReadOnly<CommerceUnit>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<PlacedAsset> assets = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp);
            var list = new List<(Entity, PlacedAsset)>(entities.Length);
            for (int i = 0; i < entities.Length; i++) list.Add((entities[i], assets[i]));
            list.Sort((a, b) => a.Item2.Id.CompareTo(b.Item2.Id));
            return list;
        }

        /// <summary>Gives every placed asset whose definition has [commerce] its units, once; true when any were added.</summary>
        public static bool Ensure(EntityManager em, AssetCatalog catalog)
        {
            if (catalog == null) return false;
            var missing = new List<(Entity Entity, AssetCommerce Commerce)>();
            using (EntityQuery q = em.CreateEntityQuery(new EntityQueryDesc
                   {
                       All = new[] { ComponentType.ReadOnly<PlacedAsset>() },
                       None = new[] { ComponentType.ReadOnly<CommerceUnit>() },
                   }))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<PlacedAsset> assets = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp))
            {
                var order = new List<int>();
                for (int i = 0; i < entities.Length; i++) order.Add(i);
                order.Sort((a, b) => assets[a].Id.CompareTo(assets[b].Id));
                foreach (int i in order)
                {
                    AssetCommerce commerce = catalog.Find(assets[i].AssetKey)?.Definition?.Commerce;
                    if (commerce != null && commerce.Units.Count > 0) missing.Add((entities[i], commerce));
                }
            }

            foreach ((Entity e, AssetCommerce commerce) in missing)
            {
                // Site ids first: taking one may create the registry, a structural change.
                var ids = new int[commerce.Units.Count];
                for (int i = 0; i < ids.Length; i++) ids[i] = BuildingPlacement.Bump(em, true);
                DynamicBuffer<CommerceUnit> units = em.AddBuffer<CommerceUnit>(e);
                for (int i = 0; i < ids.Length; i++)
                {
                    units.Add(new CommerceUnit { SiteId = ids[i], FirmId = -1, FloorAreaM2 = commerce.Units[i].FloorAreaM2, Kind = commerce.Units[i].Kind });
                }
            }

            return missing.Count > 0;
        }

        static FirmSite View(in PlacedAsset a, in CommerceUnit u) => new FirmSite
        {
            Id = u.SiteId,
            Position = new MapPoint((int)math.round(a.Position.x), (int)math.round(a.Position.y)),
            FloorAreaM2 = u.FloorAreaM2,
            LandUse = "commercial",
            MaxPollutionClass = 0,
            MonthlyRentCents = FirmSites.RentPerM2Cents[1] * u.FloorAreaM2,
            AssessedValueCents = FirmSites.ValuePerM2Cents[1] * u.FloorAreaM2,
            // Owner and revenue per role (#418): a municipal asset's rents are the city's.
            CityLandlord = AssetCatalog.Current?.Find(a.AssetKey)?.Definition?.Commerce?.Owner == Core.Services.AttractionOwner.Municipal,
        };

        /// <summary>The nearest free unit that suits a firm (commercial, no pollution, floor enough), with its distance; ties to the lower site id.</summary>
        public static bool TryFindUnit(EntityManager em, string landUse, int pollutionClass, int minFloorAreaM2, MapPoint near, out FirmSite site, out long distance)
        {
            site = default;
            distance = long.MaxValue;
            if (pollutionClass > 0 || !FirmSites.GroupFits(landUse, "commercial")) return false;
            bool found = false;
            foreach ((Entity e, PlacedAsset a) in WithUnits(em))
            {
                DynamicBuffer<CommerceUnit> units = em.GetBuffer<CommerceUnit>(e, true);
                for (int i = 0; i < units.Length; i++)
                {
                    CommerceUnit u = units[i];
                    if (u.FirmId >= 0 || u.FloorAreaM2 < minFloorAreaM2) continue;
                    FirmSite s = View(a, u);
                    long d = s.Position.DistanceTo(near);
                    if (!found || d < distance || (d == distance && s.Id < site.Id))
                    {
                        found = true;
                        distance = d;
                        site = s;
                    }
                }
            }

            return found;
        }

        static bool Find(EntityManager em, int siteId, out Entity entity, out int index)
        {
            foreach ((Entity e, PlacedAsset _) in WithUnits(em))
            {
                DynamicBuffer<CommerceUnit> units = em.GetBuffer<CommerceUnit>(e, true);
                for (int i = 0; i < units.Length; i++)
                {
                    if (units[i].SiteId != siteId) continue;
                    entity = e;
                    index = i;
                    return true;
                }
            }

            entity = Entity.Null;
            index = -1;
            return false;
        }

        public static bool TryGetUnit(EntityManager em, int siteId, out FirmSite site)
        {
            site = default;
            if (!Find(em, siteId, out Entity e, out int index)) return false;
            site = View(em.GetComponentData<PlacedAsset>(e), em.GetBuffer<CommerceUnit>(e, true)[index]);
            return true;
        }

        /// <summary>Sets the firm renting a unit (-1: vacant); false when no placed asset has that site.</summary>
        public static bool SetUnitFirm(EntityManager em, int siteId, int firmId)
        {
            if (!Find(em, siteId, out Entity e, out int index)) return false;
            DynamicBuffer<CommerceUnit> units = em.GetBuffer<CommerceUnit>(e);
            CommerceUnit u = units[index];
            u.FirmId = firmId;
            units[index] = u;
            return true;
        }

        /// <summary>A placed asset's units, for the inspector; empty when it has none.</summary>
        public static List<CommerceUnit> Of(EntityManager em, Entity placed)
        {
            var list = new List<CommerceUnit>();
            if (!em.HasBuffer<CommerceUnit>(placed)) return list;
            foreach (CommerceUnit u in em.GetBuffer<CommerceUnit>(placed, true)) list.Add(u);
            return list;
        }
    }

    /// <summary>Gives placed assets with a [commerce] role their business units (#418), after the tick's commands placed them.</summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class AssetCommerceSystem : SystemBase
    {
        uint m_PlacedVersion = uint.MaxValue;
        int m_CatalogGeneration = int.MinValue;

        protected override void OnUpdate()
        {
            uint version = PlacedAssets.Version(EntityManager);
            int generation = AssetCatalog.Generation;
            if (version == m_PlacedVersion && generation == m_CatalogGeneration) return;
            m_PlacedVersion = version;
            m_CatalogGeneration = generation;
            AssetCommerceUnits.Ensure(EntityManager, AssetCatalog.Current);
        }
    }

    /// <summary>
    /// The business units of placed assets (#418): for each placed asset with
    /// units, its id, then each unit's site id, firm, floor area and kind.
    /// After the placed assets (120), whose ids it names. A save without it
    /// gives the assets their units again on the first tick (new site ids,
    /// all vacant).
    /// </summary>
    [SaveSection]
    public sealed class AssetCommerceSaveSection : SaveSection
    {
        public override string Id => "assets.commerce";
        public override int Version => 1;
        public override int Order => 121;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var withUnits = new List<(Entity, PlacedAsset)>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PlacedAsset>(), ComponentType.ReadOnly<CommerceUnit>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<PlacedAsset> assets = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++) withUnits.Add((entities[i], assets[i]));
            }

            withUnits.Sort((a, b) => a.Item2.Id.CompareTo(b.Item2.Id));
            w.Out.Write(withUnits.Count);
            foreach ((Entity e, PlacedAsset a) in withUnits)
            {
                DynamicBuffer<CommerceUnit> units = em.GetBuffer<CommerceUnit>(e, true);
                w.Out.Write(a.Id);
                w.Out.Write(units.Length);
                foreach (CommerceUnit u in units)
                {
                    w.Out.Write(u.SiteId);
                    w.Out.Write(u.FirmId);
                    w.Out.Write(u.FloorAreaM2);
                    w.Out.Write((byte)u.Kind);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            var byId = new Dictionary<int, Entity>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PlacedAsset>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<PlacedAsset> assets = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++) byId[assets[i].Id] = entities[i];
            }

            int count = r.ReadCount(8, 1 << 20, "placed assets with business units");
            for (int i = 0; i < count; i++)
            {
                int id = r.In.ReadInt32();
                int n = r.ReadCount(13, AssetCommerce.MaxUnits, "a placed asset's business units");
                var read = new CommerceUnit[n];
                for (int k = 0; k < n; k++)
                {
                    read[k] = new CommerceUnit { SiteId = r.In.ReadInt32(), FirmId = r.In.ReadInt32(), FloorAreaM2 = r.In.ReadInt32(), Kind = (CommerceKind)r.In.ReadByte() };
                }

                if (!byId.TryGetValue(id, out Entity e) || em.HasBuffer<CommerceUnit>(e))
                {
                    r.Warnings.Add($"business units of placed asset {id}, which is not in the city, are left out");
                    continue;
                }

                DynamicBuffer<CommerceUnit> buffer = em.AddBuffer<CommerceUnit>(e);
                foreach (CommerceUnit u in read) buffer.Add(u);
            }
        }
    }
}
