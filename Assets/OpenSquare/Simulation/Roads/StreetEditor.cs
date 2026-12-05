using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Naming;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using Unity.Collections;
using Unity.Entities;

namespace OpenSquare.Simulation.Roads
{
    /// <summary>
    /// The street a road segment is part of (issue #627): every segment of a
    /// street has its id, and its name in <see cref="RoadName"/>. 0 marks a
    /// segment that is no street (a railway, tram track of its own); a
    /// segment without it has not been looked at yet (<see cref="StreetSystem"/>).
    /// Kept by both pieces of a split; saved by <see cref="StreetNameSaveSection"/>.
    /// </summary>
    public struct RoadStreet : IComponentData
    {
        public uint Id;
    }

    /// <summary>
    /// Streets in the world (issue #627): gives new segments their street
    /// (<see cref="StreetNetwork.Assign"/>), and renames, joins and splits
    /// streets. Only commands and <see cref="StreetSystem"/> change them.
    /// </summary>
    public static class StreetEditor
    {
        /// <summary>The segment's street; 0 for none (yet).</summary>
        public static uint StreetOf(EntityManager em, Entity segment) =>
            segment != Entity.Null && em.Exists(segment) && em.HasComponent<RoadStreet>(segment) ? em.GetComponentData<RoadStreet>(segment).Id : 0u;

        /// <summary>Puts a segment in a street (0: no street).</summary>
        public static void SetStreet(EntityManager em, Entity segment, uint street)
        {
            if (segment == Entity.Null || !em.Exists(segment)) return;
            if (em.HasComponent<RoadStreet>(segment)) em.SetComponentData(segment, new RoadStreet { Id = street });
            else em.AddComponentData(segment, new RoadStreet { Id = street });
        }

        /// <summary>Whether a segment can be a street: anything but railway or tram track of its own.</summary>
        public static bool IsStreet(EntityManager em, Entity segment)
        {
            if (!em.HasBuffer<SegmentLane>(segment)) return true;
            bool tram = false;
            foreach (SegmentLane lane in em.GetBuffer<SegmentLane>(segment, isReadOnly: true))
            {
                LaneType type = lane.Lane.Type;
                if (type == LaneType.Rail) return false;
                if (type == LaneType.LightRail) tram = true;
                else if (type.IsForMovingVehicles() || type.IsWalkable() || type == LaneType.Parking) return true;
            }

            return !tram;
        }

        /// <summary>The road network as streets see it, with the entity of each piece.</summary>
        public static StreetNetwork Snapshot(EntityManager em, List<Entity> entities)
        {
            var network = new StreetNetwork();
            entities.Clear();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
            var sorted = new List<Entity>(segments.Length);
            foreach (Entity e in segments) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity segment in sorted)
            {
                bool has = em.HasComponent<RoadStreet>(segment);
                uint street = has ? em.GetComponentData<RoadStreet>(segment).Id : 0u;
                // Looked at before and no street: a railway. Not looked at: checked now.
                if (has && street == 0) continue;
                if (!has && !IsStreet(em, segment)) continue;
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                bool info = em.HasComponent<RoadCrossSectionInfo>(segment);
                RoadCrossSectionInfo section = info ? em.GetComponentData<RoadCrossSectionInfo>(segment) : default;
                network.Add(new StreetNetwork.Piece
                {
                    Id = segment.Index,
                    Start = data.Start.Index,
                    End = data.End.Index,
                    StartOut = new System.Numerics.Vector2(data.Curve.B.x - data.Curve.A.x, data.Curve.B.z - data.Curve.A.z),
                    EndOut = new System.Numerics.Vector2(data.Curve.C.x - data.Curve.D.x, data.Curve.C.z - data.Curve.D.z),
                    Class = info ? section.Class : RoadClass.Local,
                    Ring = info && section.PresetId.ToString().StartsWith(RoundaboutDesign.PresetPrefix, System.StringComparison.Ordinal),
                    Name = StreetNameEditor.Get(em, segment),
                    Street = street,
                    Length = data.Length,
                });
                entities.Add(segment);
            }

            return network;
        }

        /// <summary>The seed generated names come from: the world's.</summary>
        static uint Seed(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.TryGetSingleton(out SimClock clock)) return clock.WorldSeed;
            return GameSetup.Current?.Seed ?? 0u;
        }

        /// <summary>A new street's name: generated in the ruleset country's style for its kind, never one in use while the style has others.</summary>
        public static string NewName(uint seed, uint street, StreetNetwork.Piece first, ICollection<string> inUse) =>
            StreetNameCatalog.Current.Generate(CityNameCatalog.RulesetCountry, StreetNameCatalog.KindOf(first.Class, first.Ring), seed, street, inUse);

        /// <summary>
        /// Gives every segment not looked at yet its street: the one it
        /// continues, or a new one with a name. Railways get 0. Returns how
        /// many segments changed.
        /// </summary>
        public static int Assign(EntityManager em)
        {
            var entities = new List<Entity>();
            StreetNetwork network = Snapshot(em, entities);
            uint seed = Seed(em);
            List<int> changed = network.Assign((street, first, inUse) => NewName(seed, street, first, inUse));
            foreach (int i in changed)
            {
                StreetNetwork.Piece piece = network.Pieces[i];
                SetStreet(em, entities[i], piece.Street);
                StreetNameEditor.Set(em, entities[i], piece.Name);
            }

            // What is left without a street is no street.
            using EntityQuery rest = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.Exclude<RoadStreet>());
            using NativeArray<Entity> others = rest.ToEntityArray(Allocator.Temp);
            foreach (Entity e in others) em.AddComponentData(e, new RoadStreet { Id = 0 });
            return changed.Count;
        }

        /// <summary>Every segment of a street.</summary>
        public static List<Entity> SegmentsOf(EntityManager em, uint street)
        {
            var list = new List<Entity>();
            if (street == 0) return list;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadStreet>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadStreet> streets = query.ToComponentDataArray<RoadStreet>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                if (streets[i].Id == street) list.Add(segments[i]);
            }

            list.Sort((a, b) => a.Index.CompareTo(b.Index));
            return list;
        }

        /// <summary>A street's length, metres.</summary>
        public static float LengthOf(EntityManager em, uint street)
        {
            float length = 0f;
            foreach (Entity e in SegmentsOf(em, street)) length += em.GetComponentData<RoadSegment>(e).Length;
            return length;
        }

        /// <summary>Names every segment of a street. Returns how many changed.</summary>
        public static int Rename(EntityManager em, uint street, string name)
        {
            int renamed = 0;
            foreach (Entity e in SegmentsOf(em, street))
            {
                if (StreetNameEditor.Set(em, e, name)) renamed++;
            }

            return renamed;
        }

        /// <summary>
        /// Splits a segment's street at one of its nodes: the segments on the
        /// segment's side of the node become a new street with a new name.
        /// Returns the new street's id, 0 when the street does not go on past
        /// the node (nothing to split).
        /// </summary>
        public static uint Split(EntityManager em, Entity segment, Entity node)
        {
            var entities = new List<Entity>();
            StreetNetwork network = Snapshot(em, entities);
            int piece = entities.IndexOf(segment);
            if (piece < 0 || network.Pieces[piece].Street == 0) return 0;
            uint street = network.Pieces[piece].Street;
            List<int> side = network.SideOf(piece, node.Index);
            if (side.Count >= network.Of(street).Count) return 0;

            uint next = 1;
            var inUse = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (StreetNetwork.Piece p in network.Pieces)
            {
                next = System.Math.Max(next, p.Street + 1);
                if (!string.IsNullOrEmpty(p.Name)) inUse.Add(p.Name);
            }

            string name = NewName(Seed(em), next, network.Pieces[piece], inUse);
            foreach (int i in side)
            {
                SetStreet(em, entities[i], next);
                StreetNameEditor.Set(em, entities[i], name);
            }

            return next;
        }

        /// <summary>
        /// Joins street <paramref name="other"/> to <paramref name="street"/>:
        /// its segments take that street's id and name. Only streets that meet
        /// at a node. Returns how many segments moved.
        /// </summary>
        public static int Join(EntityManager em, uint street, uint other)
        {
            if (street == 0 || other == 0 || street == other) return 0;
            var entities = new List<Entity>();
            StreetNetwork network = Snapshot(em, entities);
            if (!network.Touch(street, other)) return 0;
            List<int> keep = network.Of(street);
            string name = keep.Count > 0 ? network.Pieces[keep[0]].Name : string.Empty;
            int moved = 0;
            foreach (int i in network.Of(other))
            {
                SetStreet(em, entities[i], street);
                StreetNameEditor.Set(em, entities[i], name);
                moved++;
            }

            return moved;
        }
    }

    /// <summary>
    /// Gives new road segments their street (issue #627) at the start of each
    /// tick, after the commands: roads built, imported or loaded from a save
    /// from before streets. Splits carry the street themselves
    /// (<see cref="StreetNameEditor.Carry"/>). Deterministic: every machine
    /// gives the same segments the same streets and names.
    /// </summary>
    [UpdateInGroup(typeof(SimTickBeginGroup), OrderLast = true)]
    public partial class StreetSystem : SystemBase
    {
        EntityQuery m_New;

        protected override void OnCreate()
        {
            m_New = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.Exclude<RoadStreet>());
            RequireForUpdate(m_New);
        }

        protected override void OnUpdate()
        {
            CompleteDependency();
            EntityManager.CompleteAllTrackedJobs();
            StreetEditor.Assign(EntityManager);
        }
    }
}
