using System;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Utilities
{
    /// <summary>
    /// Whether each of a standing facility's needs is met (issue #609), from the
    /// lines joined to it and the last solve (<see cref="UtilityStatus"/>).
    /// Reads only; for the selected card.
    /// </summary>
    public static class UtilityNeedsState
    {
        public static bool Met(EntityManager em, Entity entity, in UtilityFacility facility, FacilityType type, UtilityNeed need)
        {
            switch (need.Kind)
            {
                case FacilityNeed.Line:
                    if (GasPressure.IsRegulator(type)) return Joined(em, facility.PointA, type, 0, Pipeline) || Joined(em, facility.PointB, type, 0, Pipeline);
                    return Joined(em, facility.PointA, type, type.Rating, null);
                case FacilityNeed.SecondLine:
                    if (GasPressure.IsRegulator(type)) return Joined(em, facility.PointA, type, 0, Mains) || Joined(em, facility.PointB, type, 0, Mains);
                    return Joined(em, facility.PointB, type, type.LowRating, null);
                case FacilityNeed.Supply:
                    return Supplied(entity, type);
                case FacilityNeed.Electricity:
                    return UtilityStatus.Facilities.TryGetValue(entity, out FacilityStatus status) && status.Powered;
                case FacilityNeed.GasPipeline:
                case FacilityNeed.GasMains:
                    return GasComes(entity);
                case FacilityNeed.Treatment:
                    return UtilityStatus.Graphs.TryGetValue(UtilityKind.Water, out var water) &&
                           SourceNode(water.graph, entity.Index, out int from) && UtilityReach.ReachesTreatment(water.graph, from);
                case FacilityNeed.WindSubstation:
                    return UtilityStatus.WindTurbines.TryGetValue(entity, out WindTurbineStatus turbine) && turbine.Farm != Entity.Null;
                case FacilityNeed.Turbines:
                    return UtilityStatus.WindFarms.TryGetValue(entity, out WindFarmSummary farm) && farm.Turbines > 0;
                case FacilityNeed.Dam:
                    return HydroPower.IsHydro(type)
                        ? DamSession.Current?.At(facility.Position.x, facility.Position.z, HydroPower.PowerhouseReachM + type.Size * 0.5f) != null
                        : ReservoirWaterSession.DamAt(facility.Position.xz, type.Size * 0.5f + ReservoirIntakes.SiteReachM) != null;
                case FacilityNeed.LngJetty:
                    return TankerSession.LngJettyNear(facility.Position.x, facility.Position.z) != null;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether a standing depot's, stop's or station's need is met
        /// (<see cref="TransportNeeds"/>), from the lines, the other facilities
        /// and the last power solve.
        /// </summary>
        public static bool Met(EntityManager em, Entity entity, in TransportFacility facility, TransportFacilityType type, string need)
        {
            switch (need)
            {
                case TransportNeeds.Line:
                    foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
                    {
                        if (line.Depot == entity) return true;
                        foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
                        {
                            if (s.Stop == entity) return true;
                        }
                    }

                    return false;
                case TransportNeeds.Stops:
                case TransportNeeds.Depot:
                    int stations = 0, stops = 0;
                    foreach ((Entity _, TransportFacility other) in TransportEditor.Facilities(em))
                    {
                        TransportFacilityType t = TransportCatalog.Type(other.Type.ToString());
                        if (t == null) continue;
                        if (need == TransportNeeds.Depot)
                        {
                            // A combined depot's tram yard runs the trams that call at a stop (#829).
                            if (TransportNeeds.IsDepotFor(type, t)) return true;
                        }
                        else if (t.Kind == TransportFacilityKind.RailStation)
                        {
                            stations++;
                        }
                        else if (t.Kind == TransportFacilityKind.BusStop || t.Kind == TransportFacilityKind.CoachTerminal)
                        {
                            railStops++;
                        }
                        else if (t.Kind == TransportFacilityKind.BusStop || t.Kind == TransportFacilityKind.CoachTerminal)
                        {
                            roadStops++;
                        }
                    }

                    return need == TransportNeeds.Stops && TransportNeeds.StopsMet(type, stations, stops);
                case TransportNeeds.Power:
                    // What draws now says whether it is fed; before any line runs, whether a line is near enough to feed it.
                    return TractionPower.Draws(entity) ? TractionPower.IsPowered(entity) : PowerLineNear(em, facility.Position, TractionPower.Reach);
                default:
                    return false;
            }
        }

        /// <summary>Whether a power line of 15 kV or below, drawn or under a road, runs within reach of a point.</summary>
        static bool PowerLineNear(EntityManager em, float3 at, float reach)
        {
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>()))
            using (NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp))
            {
                foreach (UtilityLine line in lines)
                {
                    LineType t = UtilityCatalog.Line(line.Type.ToString());
                    if (t == null || t.Kind != UtilityKind.Power || t.Rating > 150) continue;
                    if (UtilityEditor.DistanceToSegmentXZ(at, em.GetComponentData<UtilityPoint>(line.A).Position,
                            em.GetComponentData<UtilityPoint>(line.B).Position, out _) <= reach) return true;
                }
            }

            using EntityQuery roads = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<SegmentUndergroundModule>());
            using NativeArray<Entity> segments = roads.ToEntityArray(Allocator.Temp);
            foreach (Entity segment in segments)
            {
                bool cable = false;
                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segment, true);
                for (int i = 0; i < modules.Length; i++) cable |= modules[i].Module.Kind == UtilityKind.Power && modules[i].Module.Rating <= 150;
                if (!cable) continue;
                RoadSegment seg = em.GetComponentData<RoadSegment>(segment);
                if (UtilityEditor.DistanceToSegmentXZ(at, seg.Curve.A, seg.Curve.D, out _) <= reach) return true;
            }

            return false;
        }

        static bool Pipeline(LineType t) => GasPressure.TierOf(t) == GasPressureTier.Transmission;
        static bool Mains(LineType t) => GasPressure.TierOf(t) == GasPressureTier.Distribution;

        /// <summary>Whether a drawn line, or a module under a road meeting there, ends at a facility's point.</summary>
        static bool Joined(EntityManager em, Entity point, FacilityType type, ushort rating, Func<LineType, bool> which)
        {
            if (point == Entity.Null || !em.Exists(point) || !em.HasComponent<UtilityPoint>(point)) return false;
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>()))
            using (NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp))
            {
                foreach (UtilityLine line in lines)
                {
                    if (line.A != point && line.B != point) continue;
                    LineType t = UtilityCatalog.Line(line.Type.ToString());
                    if (t != null && (which == null || which(t))) return true;
                }
            }

            Entity junction = em.GetComponentData<UtilityPoint>(point).RoadNode;
            if (junction == Entity.Null || !em.Exists(junction)) return false;
            using EntityQuery roads = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<SegmentUndergroundModule>());
            using NativeArray<Entity> segments = roads.ToEntityArray(Allocator.Temp);
            foreach (Entity segment in segments)
            {
                RoadSegment seg = em.GetComponentData<RoadSegment>(segment);
                if (seg.Start != junction && seg.End != junction) continue;
                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segment, true);
                for (int i = 0; i < modules.Length; i++)
                {
                    UndergroundModule m = modules[i].Module;
                    if (m.Kind != type.Kind || (m.Kind == UtilityKind.Power && m.Rating != rating)) continue;
                    LineType t = UtilityCatalog.ForModule(m.Kind, m.Rating);
                    if (t != null && (which == null || which(t))) return true;
                }
            }

            return false;
        }

        /// <summary>Whether something supplies a transformer's, pump's, works', regulator's or reservoir's inlet side.</summary>
        static bool Supplied(Entity entity, FacilityType type)
        {
            if (!UtilityStatus.Graphs.TryGetValue(type.Kind, out var network)) return false;
            UtilityGraph graph = network.graph;
            int self = entity.Index;
            foreach (UtilityGraphLink link in graph.Links)
            {
                if (link.Tag != self || link.Kind == UtilityLinkKind.Line) continue;
                // A wind farm's substation takes power from its turbines: its supply is the grid on its other side.
                return UtilityReach.Supplied(graph, link.A, self);
            }

            foreach (UtilityReservoir r in graph.Reservoirs)
            {
                if (r.Tag == self) return UtilityReach.Supplied(graph, r.Node, self);
            }

            return false;
        }

        static bool SourceNode(UtilityGraph graph, int tag, out int node)
        {
            foreach (UtilitySource s in graph.Sources)
            {
                if (s.Tag != tag) continue;
                node = s.Node;
                return true;
            }

            node = -1;
            return false;
        }

        /// <summary>Whether a plant that burns network gas got it at the last solve (it asks for a token even when idle).</summary>
        static bool GasComes(Entity entity)
        {
            if (!UtilityStatus.Graphs.TryGetValue(UtilityKind.Gas, out (UtilityGraph graph, PowerResult result) gas) || gas.result == null) return false;
            for (int i = 0; i < gas.graph.Consumers.Count; i++)
            {
                if (gas.graph.Consumers[i].Tag == entity.Index) return gas.result.Consumer[i] == PowerService.On;
            }

            return false;
        }
    }
}
