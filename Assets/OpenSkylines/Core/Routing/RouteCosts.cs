using System;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// What a leg of a trip costs a traveller, as the <see cref="RouteSearch"/>
    /// minimises it: generalised seconds, the time as people feel it (each kind
    /// of edge with its weight: walking and waiting count double, as in
    /// <see cref="JourneyPlanner"/>) plus the money at the traveller's value
    /// of time plus a comfort term, plus a penalty for each boarding.
    ///
    /// This is the extension point for the issues built on the graph
    /// (docs/design/ROUTING.md, "Extending the costs"): subclass and override
    /// <see cref="Seconds"/> (congested driving times, issue #179),
    /// <see cref="Cents"/> (parking prices by place and tolls: <see cref="Parking"/>
    /// and <see cref="RouteEdge.Cents"/>, #176) or
    /// <see cref="ComfortSeconds"/> (crowding, hills, rain on a bike; #177, #178:
    /// set <see cref="TravelComfort"/>, a <see cref="RouteComfort"/>, for the built-in terms).
    /// Overrides must be deterministic (no clocks, no unordered state): the
    /// simulation replays its trips. Costs must not be negative.
    /// </summary>
    public class RouteCosts
    {
        /// <summary>What a traveller's time is worth, cents an hour (as <see cref="ModeChoiceParams.ValueOfTimeCentsPerHour"/>).</summary>
        public long ValueOfTimeCentsPerHour = 1_000;

        /// <summary>Weights on the seconds of each kind of leg.</summary>
        public float WalkWeight = JourneyPlanner.WalkWeight;
        public float WaitWeight = JourneyPlanner.WaitWeight;
        public float RideWeight = 1f;
        public float BikeWeight = 1f;
        public float DriveWeight = 1f;

        /// <summary>Generalised seconds added at each change of line (as <see cref="JourneyPlanner.TransferPenaltySeconds"/>).</summary>
        public float TransferPenaltySeconds = JourneyPlanner.TransferPenaltySeconds;

        /// <summary>Generalised seconds for a change inside a multimodal hub instead (issue #195): boarding from a hub's transfer node (<see cref="RouteGraphBuilder"/>).</summary>
        public float HubTransferPenaltySeconds = TransitHubs.TransferPenaltySeconds;

        /// <summary>Car running costs drivers feel, cents a kilometre (fuel, mostly).</summary>
        public float CarCentsPerKm = 12f;

        /// <summary>Seconds to get the car out at the start, and to find a space, park and get out at the end (the walk from the space is on the edge).</summary>
        public float UnparkSeconds = 300f;
        public float ParkSeconds = 300f;

        /// <summary>Seconds to get the bike out and to lock it again.</summary>
        public float UnlockBikeSeconds = 60f;
        public float LockBikeSeconds = 60f;

        /// <summary>The costs of a country's travellers, from its mode choice table.</summary>
        public static RouteCosts From(ModeChoiceParams p)
        {
            var c = new RouteCosts();
            if (p != null)
            {
                c.ValueOfTimeCentsPerHour = p.ValueOfTimeCentsPerHour;
                c.CarCentsPerKm = p.CarCostPerKmCents;
                c.UnparkSeconds = c.ParkSeconds = p.CarParkMinutes * 60f;
            }

            return c;
        }

        /// <summary>
        /// Seconds the edge takes: its own, a line's half headway for a boarding
        /// (+infinity when the line is not running: nobody boards), plus the
        /// fixed seconds of getting into or out of a car or onto a bike.
        /// </summary>
        public virtual float Seconds(in RouteEdge e, RouteGraph graph)
        {
            switch (e.Kind)
            {
                case RouteEdgeKind.Board:
                    int headway = graph.Lines[e.Line].HeadwaySeconds;
                    return headway > 0 ? e.Seconds + headway * 0.5f : float.PositiveInfinity;
                case RouteEdgeKind.Unpark: return e.Seconds + UnparkSeconds;
                case RouteEdgeKind.Park: return e.Seconds + ParkSeconds;
                case RouteEdgeKind.UnlockBike: return e.Seconds + UnlockBikeSeconds;
                case RouteEdgeKind.LockBike: return e.Seconds + LockBikeSeconds;
                default: return e.Seconds;
            }
        }

        /// <summary>Money the edge costs, cents: its own charge (a toll) and the car's running costs. Fares are not here (they depend on the whole journey and the rider; see <see cref="FareRules"/>).</summary>
        public virtual float Cents(in RouteEdge e, RouteGraph graph) =>
            e.Cents + (e.Kind == RouteEdgeKind.Drive ? CarCentsPerKm * e.Metres * 0.001f : 0f) + ParkingCents(e, graph);

        /// <summary>What parking costs by place (issue #176): kerbs and car parks, by the hour; null: free everywhere.</summary>
        public ParkingPrices Parking;

        /// <summary>How long the car stays where it parks, hours (by the trip's purpose, as <see cref="CarCharges.WorkStayHours"/> and the others).</summary>
        public float ParkingHours;

        /// <summary>The trip ends where the driver parks free (home, or a building with its own bays): no parking charge.</summary>
        public bool FreeParking;

        /// <summary>The parking charge on a <see cref="RouteEdgeKind.Park"/> edge: the price where the car is left (<c>edge.From</c>) for <see cref="ParkingHours"/>.</summary>
        protected virtual float ParkingCents(in RouteEdge e, RouteGraph graph) =>
            e.Kind != RouteEdgeKind.Park || FreeParking || Parking == null || ParkingHours <= 0f ? 0f : Parking.CentsPerHourAt(graph, e.From) * ParkingHours;

        /// <summary>Comfort (issue #178): crowding by line, weather on walks, bikes and open waits, hills; null: none.</summary>
        public RouteComfort TravelComfort;

        /// <summary>Generalised seconds for how pleasant the edge is (0: neutral; never negative): <see cref="TravelComfort"/>'s, none without one.</summary>
        public virtual float ComfortSeconds(in RouteEdge e, RouteGraph graph) => TravelComfort?.Seconds(e, graph, this) ?? 0f;

        /// <summary>The weight on the edge's seconds.</summary>
        public virtual float Weight(RouteEdgeKind kind) => kind switch
        {
            RouteEdgeKind.Walk => WalkWeight,
            RouteEdgeKind.Board => WaitWeight,
            RouteEdgeKind.Ride or RouteEdgeKind.Alight => RideWeight,
            RouteEdgeKind.Bike or RouteEdgeKind.UnlockBike or RouteEdgeKind.LockBike => BikeWeight,
            _ => DriveWeight,
        };

        /// <summary>
        /// The edge's generalised seconds (what the search minimises), with its
        /// seconds and cents; +infinity when it cannot be used now. Every
        /// boarding carries <see cref="TransferPenaltySeconds"/>; the search
        /// takes one off again for the first (so only changes are penalised).
        /// </summary>
        public float Cost(in RouteEdge e, RouteGraph graph, out float seconds, out float cents)
        {
            seconds = Seconds(e, graph);
            cents = Cents(e, graph);
            if (float.IsPositiveInfinity(seconds) || float.IsNaN(seconds))
            {
                return float.PositiveInfinity;
            }

            float weighted = seconds * Weight(e.Kind);
            if (e.Kind == RouteEdgeKind.Unpark || e.Kind == RouteEdgeKind.Park || e.Kind == RouteEdgeKind.UnlockBike || e.Kind == RouteEdgeKind.LockBike)
            {
                // The edge's own seconds are the walk to or from the vehicle: they weigh as walking.
                float walk = Math.Min(e.Seconds, seconds);
                weighted = walk * WalkWeight + (seconds - walk) * Weight(e.Kind);
            }

            float cost = weighted + cents * CentsToSeconds + Math.Max(0f, ComfortSeconds(e, graph));
            if (e.Kind == RouteEdgeKind.Board)
            {
                // From a hub's transfer node (a Line-layer node reached only by getting off in the hub): a change inside the hub.
                cost += graph.Layer(e.From) == RouteLayer.Line ? HubTransferPenaltySeconds : TransferPenaltySeconds;
            }

            return cost < 0f || float.IsNaN(cost) ? 0f : cost;
        }

        /// <summary>Generalised seconds per cent at <see cref="ValueOfTimeCentsPerHour"/>.</summary>
        public float CentsToSeconds => ValueOfTimeCentsPerHour > 0 ? 3600f / ValueOfTimeCentsPerHour : 0f;
    }
}
