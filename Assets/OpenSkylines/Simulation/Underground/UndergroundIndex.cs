using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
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

        /// <summary>Adds the volumes of one kind of underground works, in a fixed order (by entity index).</summary>
        public delegate void Source(EntityManager em, List<UndergroundVolume> into);

        readonly struct Registered
        {
            public readonly Source Add;
            public readonly uint Kinds;

            public Registered(Source add, uint kinds)
            {
                Add = add;
                Kinds = kinds;
            }
        }

        /// <summary>The sources, run in ordinal key order so every machine lists the volumes the same way.</summary>
        static readonly SortedList<string, Registered> s_Sources = new SortedList<string, Registered>(System.StringComparer.Ordinal);

        static UndergroundIndex()
        {
            // The built-in sources. New underground works (galleries, malls, service lines...) add theirs
            // here or with Register, with a key that puts them where they belong in the order.
            Register("10 road modules", AddRoadModules, UndergroundKind.UtilityLine);
            Register("20 buried lines", AddBuriedLines, UndergroundKind.UtilityLine);
            Register("30 car parks", AddCarParks, UndergroundKind.CarPark);
            Register("40 foundations", AddFoundations, UndergroundKind.Foundation);
            Register("50 road tunnels", UndergroundTunnels.AddVolumes, UndergroundKind.Tunnel);
            Register("55 tunnel works", UndergroundTunnels.AddWorkVolumes, UndergroundKind.Tunnel);
            Register("60 utility galleries", UtilityGalleryEditor.AddVolumes, UndergroundKind.Gallery);
            Register("70 underground malls", UndergroundMallEditor.AddVolumes, UndergroundKind.Station);
            Register("75 underground stations", UndergroundStationEditor.AddVolumes, UndergroundKind.Station);
        }

        /// <summary>
        /// Adds (or, with the same key, replaces) a source of underground volumes:
        /// everything the index collects, the underground view draws and new works
        /// are checked against (<see cref="Judge"/>). <paramref name="kinds"/> are
        /// the kinds it adds, so a check that does not care about them skips it.
        /// Sources run in ordinal order of <paramref name="key"/>.
        /// </summary>
        public static void Register(string key, Source add, params UndergroundKind[] kinds)
        {
            uint mask = 0;
            foreach (UndergroundKind k in kinds)
            {
                mask |= ClashCheck.Mask(k);
            }

            s_Sources[key] = new Registered(add, kinds.Length == 0 ? ClashCheck.AllKinds : mask);
        }

        /// <summary>Removes a source added with <see cref="Register"/>; false when there was none under that key.</summary>
        public static bool Unregister(string key) => s_Sources.Remove(key);

        /// <summary>
        /// Every volume below ground, in a fixed order (roads, lines, car parks,
        /// buildings, tunnels, then what else is registered; each by entity index).
        /// <see cref="UndergroundOwner.Index"/>
        /// is the owning entity's index; for a line under a road
        /// <see cref="UndergroundOwner.Detail"/> is its <see cref="UtilityKind"/> plus one.
        /// </summary>
        public static List<UndergroundVolume> Collect(EntityManager em, List<UndergroundVolume> into = null) =>
            Collect(em, into, ClashCheck.AllKinds);

        /// <summary>The volumes of the kinds in <paramref name="kinds"/> (a <see cref="ClashCheck.Mask"/> mask) only, in the same order.</summary>
        public static List<UndergroundVolume> Collect(EntityManager em, List<UndergroundVolume> into, uint kinds)
        {
            into ??= new List<UndergroundVolume>();
            into.Clear();
            foreach (Registered source in s_Sources.Values)
            {
                if ((source.Kinds & kinds) == 0)
                {
                    continue;
                }

                int start = into.Count;
                source.Add(em, into);
                if ((source.Kinds & ~kinds) == 0)
                {
                    continue;
                }

                // A source of several kinds: keep only those asked for.
                int kept = start;
                for (int i = start; i < into.Count; i++)
                {
                    if ((ClashCheck.Mask(into[i].Kind) & kinds) != 0)
                    {
                        into[kept++] = into[i];
                    }
                }

                into.RemoveRange(kept, into.Count - kept);
            }

            return into;
        }

        /// <summary>
        /// Checks new works of kind <paramref name="works"/> against what is
        /// below the city now, by the rules of <see cref="ClashCheck.Action"/>
        /// (only the kinds that matter to them are collected).
        /// </summary>
        public static ClashVerdict Judge(EntityManager em, IReadOnlyList<UndergroundVolume> candidate, UndergroundKind works)
        {
            List<UndergroundVolume> existing = Collect(em, null, ClashCheck.Relevant(works));
            return ClashCheck.Judge(candidate, existing, works);
        }

        /// <summary>Why works cannot go where <paramref name="kind"/> is in the way (English, marked for translation).</summary>
        public static string BlockedText(UndergroundKind kind) => kind switch
        {
            UndergroundKind.Foundation => Translations.Mark("Runs into the basement of a building."),
            UndergroundKind.CarPark => Translations.Mark("Runs into an underground car park."),
            UndergroundKind.Tunnel => Translations.Mark("Runs into another tunnel."),
            UndergroundKind.Station => Translations.Mark("Runs into a station."),
            UndergroundKind.Gallery => Translations.Mark("Runs into a utility gallery."),
            _ => Translations.Mark("Runs into something below ground."),
        };

        /// <summary>
        /// Why a new buried utility line of <paramref name="type"/> from
        /// <paramref name="a"/> to <paramref name="b"/> (where its ends will be)
        /// cannot go there, or null. It may cross other lines; it may not cut
        /// through a tunnel, car park, station or basement. Overhead lines pass.
        /// </summary>
        public static string CheckBuriedLine(EntityManager em, LineType type, float3 a, float3 b)
        {
            if (type == null || type.Overhead)
            {
                return null;
            }

            var candidate = new List<UndergroundVolume>();
            BuriedLine(new UndergroundOwner(UndergroundKind.UtilityLine, -1, (int)type.Kind + 1), type.Kind, a, b, candidate);
            ClashVerdict verdict = Judge(em, candidate, UndergroundKind.UtilityLine);
            return verdict.Blocked ? BlockedText(verdict.BlockedBy.Kind) : null;
        }

        /// <summary>
        /// Checks a new underground car park: what is in the way, and the price
        /// of moving the lines through it (<paramref name="relocateCents"/>).
        /// Returns why it cannot go there, or null.
        /// </summary>
        public static string CheckCarPark(EntityManager em, TransportFacilityType type, float3 position, float2 forward, int levels, out long relocateCents)
        {
            relocateCents = 0;
            if (type == null || !type.IsUnderground)
            {
                return null;
            }

            ClashVerdict verdict = Judge(em, new[] { CarPark(-1, type, position, forward, levels) }, UndergroundKind.CarPark);
            if (verdict.Blocked)
            {
                return BlockedText(verdict.BlockedBy.Kind);
            }

            relocateCents = verdict.RelocateCents;
            return null;
        }

        /// <summary>
        /// Whether a building's basement and foundations clear everything below
        /// ground that they may not cut into (tunnels, car parks, stations...;
        /// see <see cref="ClashCheck.Action"/>). <paramref name="blockedBy"/> is
        /// the first thing in the way.
        /// </summary>
        public static bool BasementClear(EntityManager em, in Building b, out UndergroundKind blockedBy)
        {
            ClashVerdict verdict = Judge(em, new[] { Foundation(-1, b) }, UndergroundKind.Foundation);
            blockedBy = verdict.BlockedBy.Kind;
            return !verdict.Blocked;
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

                if (em.HasComponent<InGallery>(e))
                {
                    // Laid in a utility gallery: the gallery's envelope holds it.
                    continue;
                }

                float radius = UndergroundModuleDefaults.Clearance(type.Kind);
                float drop = UndergroundModuleDefaults.Depth(type.Kind) + radius;
                var owner = new UndergroundOwner(UndergroundKind.UtilityLine, e.Index, (int)type.Kind + 1);
                UtilityPoint pa = em.GetComponentData<UtilityPoint>(line.A);
                UtilityPoint pb = em.GetComponentData<UtilityPoint>(line.B);
                BuriedLine(owner, type.Kind, pa.Position, pb.Position, into);

                // Where an end joins a road's lines of the same kind, the joint to them.
                AddJoint(em, owner, pa, Buried(pa.Position, drop), type.Kind, type.Rating, radius, into);
                AddJoint(em, owner, pb, Buried(pb.Position, drop), type.Kind, type.Rating, radius, into);
            }
        }

        /// <summary>
        /// The envelope of a line of <paramref name="kind"/> buried between two
        /// points: along the ground at its depth, in short straight pieces, so it
        /// never rises out of a dip between its two ends.
        /// </summary>
        public static void BuriedLine(UndergroundOwner owner, UtilityKind kind, float3 a, float3 b, List<UndergroundVolume> into)
        {
            float radius = UndergroundModuleDefaults.Clearance(kind);
            float drop = UndergroundModuleDefaults.Depth(kind) + radius;
            float length = math.distance(a.xz, b.xz);
            int steps = math.max(1, (int)math.ceil(length / ModulePiece));
            float3 previous = Buried(a, drop);
            for (int s = 1; s <= steps; s++)
            {
                float3 p = Buried(math.lerp(a, b, s / (float)steps), drop);
                into.Add(UndergroundVolume.Line(owner, V(previous), V(p), radius));
                previous = p;
            }
        }

        /// <summary><paramref name="drop"/> metres under the ground at p (under p itself without a map).</summary>
        static float3 Buried(float3 p, float drop) =>
            new float3(p.x, (MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y) - drop, p.z);

        static void AddJoint(EntityManager em, UndergroundOwner owner, UtilityPoint point, float3 lineEnd, UtilityKind kind, ushort rating,
            float radius, List<UndergroundVolume> into)
        {
            if (point.RoadNode == Entity.Null || !RoadModuleEnd(em, point.RoadNode, kind, rating, lineEnd.xz, out float3 moduleEnd, out float moduleDrop))
            {
                return;
            }

            float3 joined = moduleEnd - new float3(0f, moduleDrop, 0f);
            if (math.distancesq(joined, lineEnd) > 0.01f)
            {
                into.Add(UndergroundVolume.Line(owner, V(lineEnd), V(joined), radius));
            }
        }

        /// <summary>
        /// Where a road's underground line of <paramref name="kind"/> ends at a
        /// junction: of the segments meeting at <paramref name="node"/> that
        /// carry one (the same rating first, for power), the end nearest
        /// <paramref name="near"/>. <paramref name="end"/> is on the road's
        /// surface, beside its centre by the line's offset; the line lies
        /// <paramref name="drop"/> metres below it (to its centre). False when
        /// no road there carries that kind, or it runs in a tunnel's ducts.
        /// </summary>
        public static bool RoadModuleEnd(EntityManager em, Entity node, UtilityKind kind, ushort rating, float2 near,
            out float3 end, out float drop)
        {
            end = default;
            drop = 0f;
            float best = float.MaxValue;
            bool bestSameRating = false;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<SegmentUndergroundModule>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                RoadSegment segment = em.GetComponentData<RoadSegment>(e);
                if ((segment.Start != node && segment.End != node) || InTunnel(em, e))
                {
                    continue;
                }

                float t = segment.Start == node ? 0f : 1f;
                foreach (SegmentUndergroundModule m in em.GetBuffer<SegmentUndergroundModule>(e, true))
                {
                    if (m.Module.Kind != kind)
                    {
                        continue;
                    }

                    bool sameRating = kind != UtilityKind.Power || m.Module.Rating == rating;
                    float3 p = segment.Curve.Offset(m.Module.Offset).Position(t);
                    float d = math.distancesq(p.xz, near);
                    if ((sameRating && !bestSameRating) || (sameRating == bestSameRating && d < best))
                    {
                        best = d;
                        bestSameRating = sameRating;
                        end = p;
                        drop = m.Module.Depth + UndergroundModuleDefaults.Clearance(kind);
                    }
                }
            }

            return best < float.MaxValue;
        }

        static bool InTunnel(EntityManager em, Entity segment) => UndergroundTunnels.IsTunnel(em, segment);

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
                into.Add(Foundation(e.Index, em.GetComponentData<Building>(e)));
            }
        }

        /// <summary>The envelope of a building's basement and foundations (also for one about to grow, with index -1).</summary>
        public static UndergroundVolume Foundation(int index, in Building b)
        {
            Rect2 f = b.Footprint;
            return UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Foundation, index), f.Centre.x, f.Centre.y,
                new Vector2(f.Forward.x, f.Forward.y), f.HalfSize.y * 2f, f.HalfSize.x * 2f,
                b.GroundLevel, b.GroundLevel - b.BasementDepth - FoundationRaft);
        }

        /// <summary>Entities in index order, so every machine lists the volumes the same way.</summary>
        static void Sort(NativeArray<Entity> entities) => entities.Sort(new ByIndex());

        struct ByIndex : IComparer<Entity>
        {
            public int Compare(Entity a, Entity b) => a.Index.CompareTo(b.Index);
        }
    }
}
