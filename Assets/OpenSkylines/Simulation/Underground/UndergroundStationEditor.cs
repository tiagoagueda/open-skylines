using System;
using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// The box of an underground station (<see cref="TransportFacilityType.IsUndergroundStation"/>),
    /// on its <see cref="TransportFacility"/>: the facility's position is the
    /// ground over the middle of the box, on the track's line, its front the
    /// side the stair heads were sought on first. Part of the save format.
    /// </summary>
    public struct UndergroundStation : IComponentData
    {
        /// <summary>Elevation of the rails through the station (absolute, metres).</summary>
        public float RailLevel;

        /// <summary>The box across the track, metres (from the tracks it was built round).</summary>
        public float BoxWidth;
    }

    /// <summary>A stair head of an underground station at street level. Part of the save format.</summary>
    [InternalBufferCapacity(2)]
    public struct StationEntrance : IBufferElementData
    {
        /// <summary>Centre of its footprint, on the ground.</summary>
        public float3 Position;

        /// <summary>Its front (the way in, where the stairs start) faces the rotated +Z.</summary>
        public float Yaw;
    }

    /// <summary>
    /// Underground stations (issue #203; the pure arithmetic is
    /// <see cref="UndergroundStations"/>): placed on railway track in a tunnel,
    /// the box dug round it at the rails' depth, a stair head near each end
    /// where one can stand by a street. Trains call there like at any rail
    /// station; passengers walk the streets to a stair head and then down to
    /// the platform (<see cref="TransitGraph.Stop.Entrances"/>). Called by
    /// <see cref="TransportEditor"/>, so placing replays the same.
    /// </summary>
    public static class UndergroundStationEditor
    {
        /// <summary>How far from the cursor the tunnel may be, metres (on the ground plane).</summary>
        public const float SnapReach = 40f;

        /// <summary>Everything decided about a station before it is built.</summary>
        public struct Plan
        {
            public float3 Position;
            public float Yaw;
            public float RailLevel;
            public float BoxWidth;
            public float BoxLength;
            public List<StationEntranceSpot> Entrances;

            /// <summary>The box's fit-out, digging and stair heads, and moving the utility lines in its way, cents.</summary>
            public long BuildCents;
            public long RelocateCents;

            public readonly float2 Forward => new float2(math.sin(Yaw), math.cos(Yaw));

            /// <summary>Along the track: the box's length (the model's +X, right of its front).</summary>
            public readonly float2 Along => new float2(Forward.y, -Forward.x);

            public readonly float Ground => Position.y;
            public readonly float RailDepth => Position.y - RailLevel;
        }

        static float GroundAt(float x, float z, float fallback) => MapSession.HasMap ? MapSession.GroundHeight(x, z) : fallback;

        /// <summary>
        /// The tunnelled railway segment nearest <paramref name="p"/> on the
        /// ground plane within <see cref="SnapReach"/>, and where on it (ties to
        /// the lower entity index); Entity.Null when none.
        /// </summary>
        public static Entity NearestTunnelTrack(EntityManager em, float3 p, out float t)
        {
            t = 0f;
            Entity best = Entity.Null;
            float bestDistance = SnapReach;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment s = segments[i];
                if (!s.Vertical.Tunnels())
                {
                    continue;
                }

                float4 b = s.Curve.BoundsXZ();
                if (p.x < b.x - SnapReach || p.x > b.z + SnapReach || p.z < b.y - SnapReach || p.z > b.w + SnapReach)
                {
                    continue;
                }

                if (SegmentCrossSection.Read(em, entities[i]).Network != TrackNetwork.Rail)
                {
                    continue;
                }

                float ct = s.Curve.ClosestT(p);
                float d = math.sqrt(Bezier3.DistanceSqXZ(s.Curve.Position(ct), p));
                if (d < bestDistance || (d == bestDistance && best != Entity.Null && entities[i].Index < best.Index))
                {
                    bestDistance = d;
                    best = entities[i];
                    t = ct;
                }
            }

            return best;
        }

        /// <summary>
        /// Where a station goes for a cursor at <paramref name="p"/>: on the
        /// nearest railway in a tunnel, its middle over the track there, along
        /// the track, its front towards the cursor. False when no tunnel is near.
        /// </summary>
        public static bool Snap(EntityManager em, TransportFacilityType type, float3 p, out Plan plan)
        {
            plan = default;
            Entity segment = NearestTunnelTrack(em, p, out float t);
            if (segment == Entity.Null || type == null)
            {
                return false;
            }

            Bezier3 curve = em.GetComponentData<RoadSegment>(segment).Curve;
            float3 at = curve.Position(t);
            float2 along = math.normalizesafe(curve.Direction(t).xz, new float2(1f, 0f));
            float2 across = new float2(-along.y, along.x);
            float2 forward = math.dot(p.xz - at.xz, across) >= 0f ? across : -across;
            plan.Position = new float3(at.x, GroundAt(at.x, at.z, p.y), at.z);
            plan.Yaw = math.atan2(forward.x, forward.y);
            plan.RailLevel = at.y;
            plan.BoxWidth = UndergroundStations.BoxWidth(SegmentCrossSection.HalfWidth(em, segment));
            plan.BoxLength = UndergroundStations.BoxLength(type.PlatformMetres);
            return true;
        }

        static Vector2 V(float2 v) => new Vector2(v.x, v.y);

        /// <summary>A stair head's footprint on the map.</summary>
        public static Rect2 EntranceFootprint(float2 at, float yaw) =>
            new Rect2(at, new float2(math.sin(yaw), math.cos(yaw)), new float2(UndergroundStations.EntranceWidth, UndergroundStations.EntranceLength) * 0.5f);

        /// <summary>The box's footprint on the map.</summary>
        public static Rect2 BoxFootprint(in Plan plan) => new Rect2(plan.Position.xz, plan.Forward, new float2(plan.BoxLength, plan.BoxWidth) * 0.5f);

        /// <summary>Why a stair head cannot stand here, or null.</summary>
        static string EntranceProblem(EntityManager em, in Rect2 footprint)
        {
            if (MapSession.HasMap)
            {
                Span<float2> corners = stackalloc float2[4];
                footprint.Corners(corners);
                foreach (float2 c in corners)
                {
                    if (!MapSession.Current.Definition.Contains(c) || MapSession.Current.IsWater(c))
                    {
                        return Translations.Mark("Its entrances have no room.");
                    }
                }
            }

            if (TransportEditor.OverlapsRoad(em, footprint) || TransportEditor.OverlapsBuilding(em, footprint) || TransportEditor.OverlapsUtility(em, footprint))
            {
                return Translations.Mark("Its entrances have no room.");
            }

            foreach ((Entity e, TransportFacility other) in TransportEditor.Facilities(em))
            {
                TransportFacilityType otherType = TransportCatalog.Type(other.Type.ToString());
                if (otherType != null && !otherType.IsUndergroundStation && Rect2.Overlap(footprint, other.Footprint(otherType)))
                {
                    return Translations.Mark("Its entrances have no room.");
                }

                if (em.HasBuffer<StationEntrance>(e))
                {
                    foreach (StationEntrance s in em.GetBuffer<StationEntrance>(e, true))
                    {
                        if (Rect2.Overlap(footprint, EntranceFootprint(s.Position.xz, s.Yaw)))
                        {
                            return Translations.Mark("Its entrances have no room.");
                        }
                    }
                }
            }

            if (!UndergroundMallEditor.StreetWithinReach(em, footprint, UndergroundStations.StreetReach))
            {
                return Translations.Mark("Its entrances must reach a street.");
            }

            // Its surface building under the height limits (issue #573), with the service tool's wording.
            return OpenSkylines.Simulation.Roads.OverheadStructures.FootprintHeightLimitRefusal(footprint, EntranceHeight);
        }

        /// <summary>A stair head's canopy over the ground, metres (the metro-entrance model).</summary>
        public const float EntranceHeight = 3.6f;

        /// <summary>
        /// The tunnelled railway segments that run through the box (their
        /// envelopes are the station's own running tunnels, not in its way), by entity index.
        /// </summary>
        static HashSet<int> Hosts(EntityManager em, in Plan plan, float top, float bottom)
        {
            var hosts = new HashSet<int>();
            Rect2 box = BoxFootprint(plan);
            float4 bounds = box.Bounds();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment s = segments[i];
                if (!s.Vertical.Tunnels())
                {
                    continue;
                }

                float4 b = s.Curve.BoundsXZ();
                if (b.z < bounds.x || b.x > bounds.z || b.w < bounds.y || b.y > bounds.w || SegmentCrossSection.Read(em, entities[i]).Network != TrackNetwork.Rail)
                {
                    continue;
                }

                int samples = math.max(2, (int)math.ceil(s.Length / 2f));
                for (int k = 0; k <= samples; k++)
                {
                    float3 q = s.Curve.Position(k / (float)samples);
                    if (q.y < top && q.y > bottom && TransportEditor.DistanceToRect(box, q.xz) <= 0f)
                    {
                        hosts.Add(entities[i].Index);
                        break;
                    }
                }
            }

            return hosts;
        }

        /// <summary>The box's and stair shafts' envelopes (index -1 for one being placed).</summary>
        public static List<UndergroundVolume> Volumes(int index, in Plan plan, List<UndergroundVolume> into = null)
        {
            into ??= new List<UndergroundVolume>();
            into.Add(UndergroundStations.Volume(index, plan.Position.x, plan.Position.z, V(plan.Along), plan.BoxLength, plan.BoxWidth, plan.RailLevel, plan.Ground));
            float top = UndergroundStations.BoxTop(plan.RailLevel, plan.Ground);
            if (plan.Entrances != null)
            {
                foreach (StationEntranceSpot s in plan.Entrances)
                {
                    float ground = GroundAt(s.X, s.Z, plan.Ground);
                    into.Add(UndergroundStations.EntranceVolume(index, s.X, s.Z, s.Yaw, ground, top));
                }
            }

            return into;
        }

        /// <summary>The ground's price factor, basis points, for the soil and rock from the box's roof to its base (<see cref="Excavation.GroundFactorBp"/>).</summary>
        static int GroundFactorBp(in Plan plan)
        {
            if (MapGeology.Current == null)
            {
                return 10_000;
            }

            GroundColumn column = MapGeology.Current.ColumnAt(plan.Position.x, plan.Position.z);
            return Excavation.GroundFactorBp(column, plan.Ground - UndergroundStations.BoxTop(plan.RailLevel, plan.Ground), plan.Ground - UndergroundStations.BoxBottom(plan.RailLevel));
        }

        /// <summary>
        /// Why an underground station cannot go where the cursor
        /// <paramref name="cursor"/> puts it, or null with everything about it
        /// in <paramref name="plan"/> (its price included). Unlocking and who
        /// owns stations are <see cref="TransportEditor.Check"/>'s.
        /// </summary>
        public static string Check(EntityManager em, TransportFacilityType type, float3 cursor, out Plan plan)
        {
            if (!Snap(em, type, cursor, out plan))
            {
                return Translations.Mark("An underground station goes on railway track in a tunnel.");
            }

            if (UndergroundStations.DepthProblem(plan.RailDepth) is string depth)
            {
                return depth;
            }

            Rect2 box = BoxFootprint(plan);
            if (MapSession.HasMap)
            {
                Span<float2> corners = stackalloc float2[4];
                box.Corners(corners);
                foreach (float2 c in corners)
                {
                    if (!MapSession.Current.Definition.Contains(c))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (MapSession.Current.IsWater(c))
                    {
                        return Translations.Mark("Cannot dig a station box under the water.");
                    }
                }
            }

            // A stair head near each end: the first spot that has room and reaches a street.
            (List<StationEntranceSpot> minus, List<StationEntranceSpot> plus) = UndergroundStations.EntranceCandidates(
                plan.Position.x, plan.Position.z, V(plan.Along), plan.BoxLength, plan.BoxWidth, 1);
            plan.Entrances = new List<StationEntranceSpot>();
            string entranceProblem = null;
            foreach (List<StationEntranceSpot> end in new[] { minus, plus })
            {
                foreach (StationEntranceSpot s in end)
                {
                    string problem = EntranceProblem(em, EntranceFootprint(new float2(s.X, s.Z), s.Yaw));
                    if (problem == null)
                    {
                        plan.Entrances.Add(s);
                        break;
                    }

                    entranceProblem ??= problem;
                }
            }

            if (plan.Entrances.Count == 0)
            {
                return entranceProblem ?? Translations.Mark("Its entrances must reach a street.");
            }

            // What is below ground: the tracks it is built round are its own; utility lines move at a price; anything else is in the way.
            float top = UndergroundStations.BoxTop(plan.RailLevel, plan.Ground);
            float bottom = UndergroundStations.BoxBottom(plan.RailLevel);
            HashSet<int> hosts = Hosts(em, plan, top, bottom);
            List<UndergroundVolume> existing = UndergroundIndex.Collect(em, null, ClashCheck.Relevant(UndergroundKind.Station));
            existing.RemoveAll(v => v.Kind == UndergroundKind.Tunnel && hosts.Contains(v.Owner.Index));
            ClashVerdict verdict = ClashCheck.Judge(Volumes(-1, plan), existing, UndergroundKind.Station);
            if (verdict.Blocked)
            {
                return UndergroundIndex.BlockedText(verdict.BlockedBy.Kind);
            }

            plan.RelocateCents = verdict.RelocateCents;
            long volume = UndergroundStations.BoxVolumeM3(plan.BoxLength, plan.BoxWidth, top, bottom);
            plan.BuildCents = UndergroundStations.BuildCostCents(TransportRules.Current.Cost(type.CostKey).FixedCents, volume, plan.Entrances.Count, GroundFactorBp(plan));
            return null;
        }

        /// <summary>
        /// Builds a station planned by <see cref="Check"/>: the facility (where
        /// trains call) with its box and stair heads. <paramref name="costCents"/> is what it is
        /// recorded to have cost (0 in the editor).
        /// </summary>
        public static Entity Create(EntityManager em, TransportFacilityType type, in Plan plan, long costCents)
        {
            Entity e = em.CreateEntity(typeof(TransportFacility), typeof(UndergroundStation));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new TransportFacility
            {
                Type = new FixedString64Bytes(type.Id),
                Position = plan.Position,
                Yaw = plan.Yaw,
                Levels = 1,
                CostCents = costCents,
            });
            em.SetComponentData(e, new UndergroundStation { RailLevel = plan.RailLevel, BoxWidth = plan.BoxWidth });
            DynamicBuffer<StationEntrance> entrances = em.AddBuffer<StationEntrance>(e);
            foreach (StationEntranceSpot s in plan.Entrances)
            {
                entrances.Add(new StationEntrance { Position = new float3(s.X, GroundAt(s.X, s.Z, plan.Ground), s.Z), Yaw = s.Yaw });
            }

            return e;
        }

        /// <summary>A built station's plan again, from its facility and box (no price).</summary>
        public static bool TryGetPlan(EntityManager em, Entity e, out Plan plan)
        {
            plan = default;
            if (!em.HasComponent<UndergroundStation>(e) || !em.HasComponent<TransportFacility>(e))
            {
                return false;
            }

            TransportFacility f = em.GetComponentData<TransportFacility>(e);
            TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
            if (type == null)
            {
                return false;
            }

            UndergroundStation box = em.GetComponentData<UndergroundStation>(e);
            plan.Position = f.Position;
            plan.Yaw = f.Yaw;
            plan.RailLevel = box.RailLevel;
            plan.BoxWidth = box.BoxWidth;
            plan.BoxLength = UndergroundStations.BoxLength(type.PlatformMetres);
            plan.Entrances = new List<StationEntranceSpot>();
            if (em.HasBuffer<StationEntrance>(e))
            {
                foreach (StationEntrance s in em.GetBuffer<StationEntrance>(e, true))
                {
                    plan.Entrances.Add(new StationEntranceSpot(s.Position.x, s.Position.z, s.Yaw, 0, 0));
                }
            }

            return true;
        }

        /// <summary>Adds every station's box and stair shafts, by entity index (an <see cref="UndergroundIndex"/> source).</summary>
        public static void AddVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UndergroundStation>(), ComponentType.ReadOnly<TransportFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity e in sorted)
            {
                if (TryGetPlan(em, e, out Plan plan))
                {
                    Volumes(e.Index, plan, into);
                }
            }
        }

        /// <summary>
        /// Adds every station's two platforms (<see cref="UndergroundStations.Platforms"/>),
        /// by entity index, for the underground view to draw inside the box (#16).
        /// Not an index source: the box's envelope already holds them.
        /// </summary>
        public static void AddPlatformVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UndergroundStation>(), ComponentType.ReadOnly<TransportFacility>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity e in sorted)
            {
                TransportFacilityType type = TransportCatalog.Type(em.GetComponentData<TransportFacility>(e).Type.ToString());
                if (type != null && TryGetPlan(em, e, out Plan plan))
                {
                    into.AddRange(UndergroundStations.Platforms(e.Index, plan.Position.x, plan.Position.z, V(plan.Along), type.PlatformMetres, plan.BoxWidth, plan.RailLevel));
                }
            }
        }

        /// <summary>
        /// The ways in of a station for passengers: each stair head, and the
        /// seconds from it down to the platform (<see cref="UndergroundStations.Route"/>).
        /// Empty for anything but an underground station.
        /// </summary>
        public static List<TransitGraph.StopEntrance> Access(EntityManager em, Entity e)
        {
            var result = new List<TransitGraph.StopEntrance>();
            if (!TryGetPlan(em, e, out Plan plan))
            {
                return result;
            }

            TransportFacilityType type = TransportCatalog.Type(em.GetComponentData<TransportFacility>(e).Type.ToString());
            float2 along = plan.Along, forward = plan.Forward;
            foreach (StationEntranceSpot s in plan.Entrances)
            {
                float2 offset = new float2(s.X, s.Z) - plan.Position.xz;
                float ground = GroundAt(s.X, s.Z, plan.Ground);
                (float level, float climb) = UndergroundStations.Route(math.dot(offset, along), math.dot(offset, forward), type.PlatformMetres, ground - plan.RailLevel);
                result.Add(new TransitGraph.StopEntrance(s.X, s.Z, UndergroundStations.InsideSeconds(level, climb)));
            }

            return result;
        }
    }
}
