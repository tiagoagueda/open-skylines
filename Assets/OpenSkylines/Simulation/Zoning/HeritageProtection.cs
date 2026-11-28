using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Which buildings are protected heritage (issue #277; rules in
    /// <see cref="HeritageListing"/>): listed ones (<see cref="HeritageListed"/>)
    /// and those whose footprint centre is in a protected heritage area of
    /// the open map (<see cref="ProtectedKind.Heritage"/>). What refuses to
    /// change a protected building asks <see cref="IsProtected"/>:
    /// redevelopment, rooftop panels, and demolition (through politics, #324).
    /// </summary>
    public static class HeritageProtection
    {
        /// <summary>Whether the entity is a listed building.</summary>
        public static bool IsListed(EntityManager em, Entity e) =>
            e != Entity.Null && em.Exists(e) && em.HasComponent<HeritageListed>(e);

        /// <summary>Whether the building stands in a protected heritage area of the open map (false with no map, or for an entity that is no building).</summary>
        public static bool InHeritageArea(EntityManager em, Entity e) => InHeritageArea(em, e, MapSession.HasMap ? MapSession.Current : null);

        /// <summary>Whether the building stands in a protected heritage area of <paramref name="map"/> (false with none).</summary>
        public static bool InHeritageArea(EntityManager em, Entity e, TerrainMap map)
        {
            if (map == null || e == Entity.Null || !em.Exists(e) || !em.HasComponent<Building>(e)) return false;
            return (ProtectedAreas.At(map, em.GetComponentData<Building>(e).Footprint.Centre) & ProtectedKind.Heritage) != 0;
        }

        /// <summary>Whether the building is protected heritage: listed, or in a protected heritage area of the open map.</summary>
        public static bool IsProtected(EntityManager em, Entity e) => IsListed(em, e) || InHeritageArea(em, e);

        /// <summary>Whether the building is protected heritage: listed, or in a protected heritage area of <paramref name="map"/>.</summary>
        public static bool IsProtected(EntityManager em, Entity e, TerrainMap map) => IsListed(em, e) || InHeritageArea(em, e, map);

        /// <summary>Lists (or with <paramref name="listed"/> false, delists) a building, in <paramref name="year"/> (0 when unknown). Returns whether anything changed.</summary>
        public static bool SetListed(EntityManager em, Entity e, bool listed, int year = 0)
        {
            if (e == Entity.Null || !em.Exists(e) || !em.HasComponent<Building>(e)) return false;
            bool now = em.HasComponent<HeritageListed>(e);
            if (now == listed) return false;
            if (listed) em.AddComponentData(e, new HeritageListed { ListedYear = (short)math.clamp(year, 0, short.MaxValue) });
            else em.RemoveComponent<HeritageListed>(e);
            return true;
        }

        /// <summary>
        /// The building under a point: the one whose real outline holds it,
        /// else the first whose plot does (the one <see cref="BuildingPlacement.Demolish"/>
        /// takes); <see cref="Entity.Null"/> when none.
        /// </summary>
        public static Entity BuildingAt(EntityManager em, float2 point)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            Entity onPlot = Entity.Null;
            for (int i = 0; i < buildings.Length; i++)
            {
                if (!buildings[i].Plot.Contains(point)) continue;
                FootprintOutline outline = BuildingOutlines.Of(em, entities[i]);
                if (outline != null && outline.Contains(point.x, point.y)) return entities[i];
                if (onPlot == Entity.Null) onPlot = entities[i];
            }

            return onPlot;
        }

        /// <summary>How many buildings are listed.</summary>
        public static int ListedCount(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<HeritageListed>(), ComponentType.ReadOnly<Building>());
            return query.CalculateEntityCount();
        }
    }

    /// <summary>
    /// Listed buildings in saved games (issue #277): each listed building by
    /// its persistent id (the building is <c>zoning.buildings</c>'s), with the
    /// year it was listed. Protected heritage areas are a map layer and save
    /// with the map's layer changes.
    /// </summary>
    [SaveSection]
    public sealed class HeritageSaveSection : SaveSection
    {
        public override string Id => "zoning.heritage";
        public override int Version => 1;

        /// <summary>After the buildings (410) it marks.</summary>
        public override int Order => 415;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> listed = w.Owned(ComponentType.ReadOnly<HeritageListed>(), ComponentType.ReadOnly<Building>());
            w.Out.Write(listed.Count);
            foreach (Entity e in listed)
            {
                w.WriteEntity(e);
                w.Out.Write(em.GetComponentData<HeritageListed>(e).ListedYear);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                short year = r.In.ReadInt16();
                if (e != Entity.Null && em.Exists(e)) em.AddComponentData(e, new HeritageListed { ListedYear = year });
            }
        }
    }
}
