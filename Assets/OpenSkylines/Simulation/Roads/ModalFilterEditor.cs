using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>Why a modal filter could not be set (issue #168).</summary>
    public enum ModalFilterProblem : byte
    {
        None,

        /// <summary>No such junction, or the road does not meet it.</summary>
        NoSuchRoad,

        /// <summary>The road is one-way (or carries no traffic): vehicles turned back at the filter would be caught.</summary>
        OneWay,
    }

    /// <summary>
    /// Reads and sets modal filters (issue #168, <see cref="ModalFilters"/>): bollards, bus
    /// gates and closures where a road meets a junction, kept on the road segment
    /// (<see cref="RoadModalFilter"/>). Every change bumps the road network version, so the
    /// lane network, traffic and routes rebuild with it. The API for other code too: a
    /// low-traffic neighbourhood policy (M7) calls <see cref="Set"/> for each road it filters.
    /// </summary>
    public static class ModalFilterEditor
    {
        /// <summary>The vehicles the filter stops where <paramref name="segment"/> meets <paramref name="node"/>; none for no filter.</summary>
        public static VehicleMask Get(EntityManager em, Entity node, Entity segment)
        {
            if (segment == Entity.Null || !em.Exists(segment) || !em.HasComponent<RoadModalFilter>(segment) || !em.HasComponent<RoadSegment>(segment))
            {
                return VehicleMask.None;
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            RoadModalFilter filter = em.GetComponentData<RoadModalFilter>(segment);
            return data.Start == node ? filter.AtStart : data.End == node ? filter.AtEnd : VehicleMask.None;
        }

        /// <summary>The kind of filter where <paramref name="segment"/> meets <paramref name="node"/>.</summary>
        public static ModalFilterKind KindAt(EntityManager em, Entity node, Entity segment) => ModalFilters.KindOf(Get(em, node, segment));

        /// <summary>
        /// Puts a filter stopping <paramref name="stopped"/> where <paramref name="segment"/> meets
        /// <paramref name="node"/> (none takes it away; <see cref="ModalFilters.Stops"/> gives each
        /// kind's). Returns false, with the reason, when the road does not meet the node or is
        /// one-way (<see cref="ModalFilters.CanFilter"/>); taking a filter away is never refused.
        /// </summary>
        public static bool Set(EntityManager em, Entity node, Entity segment, VehicleMask stopped, out ModalFilterProblem problem)
        {
            problem = ModalFilterProblem.NoSuchRoad;
            if (node == Entity.Null || segment == Entity.Null || !em.Exists(node) || !em.Exists(segment) ||
                !em.HasComponent<RoadNode>(node) || !em.HasComponent<RoadSegment>(segment))
            {
                return false;
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (data.Start != node && data.End != node)
            {
                return false;
            }

            stopped = ModalFilters.Normalize(stopped);
            if (stopped != VehicleMask.None && !ModalFilters.CanFilter(Directions(SegmentCrossSection.Read(em, segment))))
            {
                problem = ModalFilterProblem.OneWay;
                return false;
            }

            problem = ModalFilterProblem.None;
            RoadModalFilter filter = em.HasComponent<RoadModalFilter>(segment) ? em.GetComponentData<RoadModalFilter>(segment) : default;
            // A loop road meeting the node at both ends is filtered at both.
            if (data.Start == node) filter.AtStart = stopped;
            if (data.End == node) filter.AtEnd = stopped;
            Write(em, segment, filter);
            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>Every filter in the city: the road, the node it stands at, and the vehicles it stops; in no set order.</summary>
        public static List<(Entity Segment, Entity Node, VehicleMask Stopped)> All(EntityManager em)
        {
            var result = new List<(Entity, Entity, VehicleMask)>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadModalFilter>(), ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
            foreach (Entity segment in segments)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(segment);
                RoadModalFilter filter = em.GetComponentData<RoadModalFilter>(segment);
                if (filter.AtStart != VehicleMask.None) result.Add((segment, data.Start, filter.AtStart));
                if (filter.AtEnd != VehicleMask.None) result.Add((segment, data.End, filter.AtEnd));
            }

            return result;
        }

        /// <summary>The filters of a segment for the lane network builder's input (none and none without any).</summary>
        public static (VehicleMask AtStart, VehicleMask AtEnd) ReadInput(EntityManager em, Entity segment)
        {
            if (!em.HasComponent<RoadModalFilter>(segment))
            {
                return (VehicleMask.None, VehicleMask.None);
            }

            RoadModalFilter filter = em.GetComponentData<RoadModalFilter>(segment);
            return (filter.AtStart, filter.AtEnd);
        }

        /// <summary>
        /// A segment split in two (<see cref="RoadNetworkEditor"/>): the piece from its start keeps
        /// the filter at the start, the piece to its end the one at the end; the new node between
        /// them has none.
        /// </summary>
        public static void CarryOverSplit(EntityManager em, RoadModalFilter filter, Entity startPiece, Entity endPiece)
        {
            if (filter.AtStart != VehicleMask.None && em.Exists(startPiece))
            {
                Write(em, startPiece, new RoadModalFilter { AtStart = filter.AtStart });
            }

            if (filter.AtEnd != VehicleMask.None && em.Exists(endPiece))
            {
                Write(em, endPiece, new RoadModalFilter { AtEnd = filter.AtEnd });
            }
        }

        /// <summary>Stores a segment's filters: the component goes when neither end has one.</summary>
        public static void Write(EntityManager em, Entity segment, RoadModalFilter filter)
        {
            filter.AtStart = ModalFilters.Normalize(filter.AtStart);
            filter.AtEnd = ModalFilters.Normalize(filter.AtEnd);
            bool has = em.HasComponent<RoadModalFilter>(segment);
            if (filter.AtStart == VehicleMask.None && filter.AtEnd == VehicleMask.None)
            {
                if (has) em.RemoveComponent<RoadModalFilter>(segment);
                return;
            }

            if (has) em.SetComponentData(segment, filter);
            else em.AddComponentData(segment, filter);
        }

        static IEnumerable<(LaneType, LaneDirection)> Directions(CrossSection section)
        {
            if (section?.Lanes == null)
            {
                yield break;
            }

            foreach (LaneSpec lane in section.Lanes)
            {
                yield return (lane.Type, lane.Direction);
            }
        }
    }
}
