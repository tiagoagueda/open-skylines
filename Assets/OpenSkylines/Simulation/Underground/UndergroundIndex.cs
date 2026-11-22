using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Everything below ground in the city, as clearance envelopes at true
    /// scale: utility lines under roads and on their own, building basements
    /// and foundations, underground car parks and tunnels. Built on demand
    /// from the entities (nothing here is saved); the underground view draws
    /// it and the tools check new works against it. Main thread only.
    /// </summary>
    public static class UndergroundIndex
    {
        /// <summary>Raft and blinding under the lowest basement, metres.</summary>
        public const float FoundationRaft = 0.5f;

        /// <summary>Road modules are cut into straight pieces about this long, metres.</summary>
        public const float ModulePiece = 10f;

        /// <summary>
        /// Every volume below ground, in a fixed order (roads, lines, car parks,
        /// buildings, tunnels; each by entity index). <see cref="UndergroundOwner.Index"/>
        /// is the owning entity's index; for a line under a road
        /// <see cref="UndergroundOwner.Detail"/> is its <see cref="UtilityKind"/> plus one.
        /// </summary>
        public static List<UndergroundVolume> Collect(EntityManager em, List<UndergroundVolume> into = null)
        {
            into ??= new List<UndergroundVolume>();
            into.Clear();
            AddRoadModules(em, into);
            AddBuriedLines(em, into);
            AddCarParks(em, into);
            AddFoundations(em, into);
            UndergroundTunnels.AddVolumes(em, into);
            return into;
        }

        static Vector3 V(float3 p) => new Vector3(p.x, p.y, p.z);

        static void AddRoadModules(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<SegmentUndergroundModule>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Sort(entities);
            foreach (Entity e in entities)
            {
                RoadSegment segment = em.GetComponentData<RoadSegment>(e);
                if (UndergroundTunnels.IsTunnel(em, e))
                {
                    // Lines through a road tunnel run in its own ducts; the tunnel's envelope holds them.
                    continue;
                }

                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(e, true);
                int steps = math.max(1, (int)math.ceil(segment.Length / ModulePiece));
                for (int m = 0; m < modules.Length; m++)
                {
                    UndergroundModule module = modules[m].Module;
                    float radius = UndergroundModuleDefaults.Clearance(module.Kind);
                    var owner = new UndergroundOwner(UndergroundKind.UtilityLine, e.Index, (int)module.Kind + 1);
                    Bezier3 curve = segment.Curve.Offset(module.Offset);
                    float drop = module.Depth + radius;
                    float3 previous = curve.Position(0f) - new float3(0f, drop, 0f);
                    for (int s = 1; s <= steps; s++)
                    {
                        float3 p = curve.Position(s / (float)steps) - new float3(0f, drop, 0f);
                        into.Add(UndergroundVolume.Line(owner, V(previous), V(p), radius));
                        previous = p;
                    }
                }
            }
        }

        static void AddBuriedLines(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Sort(entities);
            foreach (Entity e in entities)
            {
                UtilityLine line = em.GetComponentData<UtilityLine>(e);
                LineType type = UtilityCatalog.Line(line.Type.ToString());
                if (type == null || type.Overhead || !em.Exists(line.A) || !em.Exists(line.B))
                {
                    continue;
                }

                float radius = UndergroundModuleDefaults.Clearance(type.Kind);
                float drop = UndergroundModuleDefaults.Depth(type.Kind) + radius;
                float3 a = em.GetComponentData<UtilityPoint>(line.A).Position - new float3(0f, drop, 0f);
                float3 b = em.GetComponentData<UtilityPoint>(line.B).Position - new float3(0f, drop, 0f);
                into.Add(UndergroundVolume.Line(new UndergroundOwner(UndergroundKind.UtilityLine, e.Index, (int)type.Kind + 1), V(a), V(b), radius));
            }
        }

        static void AddCarParks(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<TransportFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Sort(entities);
            foreach (Entity e in entities)
            {
                TransportFacility f = em.GetComponentData<TransportFacility>(e);
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || !type.IsUnderground)
                {
                    continue;
                }

                into.Add(CarPark(e.Index, type, f.Position, f.Forward, f.Levels));
            }
        }

        /// <summary>The envelope of an underground car park (also for one being placed, with index -1).</summary>
        public static UndergroundVolume CarPark(int index, TransportFacilityType type, float3 position, float2 forward, int levels)
        {
            float top = position.y;
            return UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.CarPark, index), position.x, position.z,
                new Vector2(forward.x, forward.y), type.Depth, type.Width, top, top - type.DepthBelowGround(levels));
        }

        static void AddFoundations(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Sort(entities);
            foreach (Entity e in entities)
            {
                Building b = em.GetComponentData<Building>(e);
                Rect2 f = b.Footprint;
                into.Add(UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Foundation, e.Index), f.Centre.x, f.Centre.y,
                    new Vector2(f.Forward.x, f.Forward.y), f.HalfSize.y * 2f, f.HalfSize.x * 2f,
                    b.GroundLevel, b.GroundLevel - b.BasementDepth - FoundationRaft));
            }
        }

        /// <summary>Entities in index order, so every machine lists the volumes the same way.</summary>
        static void Sort(NativeArray<Entity> entities) => entities.Sort(new ByIndex());

        struct ByIndex : IComparer<Entity>
        {
            public int Compare(Entity a, Entity b) => a.Index.CompareTo(b.Index);
        }
    }
}
