using System;
using System.Collections.Generic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// Comfort on the route graph (issue #178), as <see cref="RouteCosts.ComfortSeconds"/>
    /// reads it when <see cref="RouteCosts.TravelComfort"/> is set: crowding on each
    /// line's rides, the weather on walks, rides on a bike and waits at open
    /// stops, and hills climbed on foot (cycling edges have theirs in their
    /// seconds, <see cref="BikeTimes"/>). A separate object rather
    /// than a subclass, so the other cost hooks (congestion #179, parking and
    /// tolls #176) can subclass <see cref="RouteCosts"/> and keep it.
    /// Deterministic: line crowding is looked up by line id, heights are read
    /// from a pure function of the terrain and kept per node of one graph.
    /// Fill it before a batch of searches; do not change it during one.
    /// </summary>
    public sealed class RouteComfort
    {
        public ComfortParams Params = new ComfortParams();

        /// <summary>How much longer walking and cycling feel in the weather now (<c>WeatherEffects.WalkWeatherFactor</c>, <c>BikeWeatherFactor</c>); 1 is fair weather.</summary>
        public float WalkWeather = 1f;
        public float BikeWeather = 1f;

        /// <summary>Ground height at (x, z), metres, for hills; null: flat.</summary>
        public Func<float, float, float> HeightAt;

        readonly Dictionary<int, float> m_Crowding = new Dictionary<int, float>();
        float[] m_Heights;
        RouteGraph m_HeightsOf;

        /// <summary>Sets a line's crowding from the load its vehicles carry now (riders per vehicle) and their seats and capacities (<see cref="TripComfort.CrowdingMultiplier"/>).</summary>
        public void SetLineLoad(int lineId, float riders, int seats, int comfortCapacity, int capacity) =>
            SetCrowding(lineId, TripComfort.CrowdingMultiplier(riders, seats, comfortCapacity, capacity, Params));

        /// <summary>Sets how much longer a ride on the line feels (1: not crowded).</summary>
        public void SetCrowding(int lineId, float multiplier) =>
            m_Crowding[lineId] = float.IsNaN(multiplier) || multiplier < 1f ? 1f : multiplier;

        /// <summary>The line's crowding multiplier (1 when none was set).</summary>
        public float CrowdingOf(int lineId) => m_Crowding.TryGetValue(lineId, out float m) ? m : 1f;

        /// <summary>Forgets the lines' crowding.</summary>
        public void ClearCrowding() => m_Crowding.Clear();

        /// <summary>Forgets the heights read (after the terrain changed).</summary>
        public void ClearHeights()
        {
            if (m_Heights != null)
            {
                for (int i = 0; i < m_Heights.Length; i++) m_Heights[i] = float.NaN;
            }
        }

        /// <summary>The edge's comfort, generalised seconds (never negative), with the costs' weights.</summary>
        public float Seconds(in RouteEdge e, RouteGraph graph, RouteCosts costs)
        {
            float extra = 0f;
            switch (e.Kind)
            {
                case RouteEdgeKind.Walk:
                    extra = e.Seconds * costs.WalkWeight * Above1(WalkWeather)
                        + TripComfort.WalkClimbSeconds(ClimbOf(e, graph), WalkWeather, Params) * costs.WalkWeight;
                    break;
                case RouteEdgeKind.Bike:
                    // The hills are in cycling edges' seconds already (BikeTimes, issue #177): only the weather here.
                    extra = e.Seconds * costs.BikeWeight * Above1(BikeWeather);
                    break;
                case RouteEdgeKind.Park:
                case RouteEdgeKind.Unpark:
                case RouteEdgeKind.LockBike:
                case RouteEdgeKind.UnlockBike:
                    // The edge's own seconds are the walk to or from the vehicle.
                    extra = e.Seconds * costs.WalkWeight * Above1(WalkWeather);
                    break;
                case RouteEdgeKind.Board:
                    if (e.Line >= 0 && e.Line < graph.Lines.Count)
                    {
                        int headway = graph.Lines[e.Line].HeadwaySeconds;
                        extra = TripComfort.ExposedWaitSeconds(headway * 0.5f, WalkWeather, Params) * costs.WaitWeight;
                    }

                    break;
                case RouteEdgeKind.Ride:
                    if (e.Line >= 0 && e.Line < graph.Lines.Count)
                    {
                        extra = e.Seconds * costs.RideWeight * (CrowdingOf(graph.Lines[e.Line].Id) - 1f);
                    }

                    break;
            }

            return float.IsNaN(extra) || extra < 0f ? 0f : extra;
        }

        /// <summary>Metres climbed along the edge, from its ends' ground heights (0 without <see cref="HeightAt"/>).</summary>
        public float ClimbOf(in RouteEdge e, RouteGraph graph)
        {
            if (HeightAt == null || e.From == e.To)
            {
                return 0f;
            }

            return TripComfort.Climb(Height(e.From, graph), Height(e.To, graph));
        }

        float Height(int node, RouteGraph graph)
        {
            if (m_HeightsOf != graph || m_Heights == null || m_Heights.Length != graph.NodeCount)
            {
                m_HeightsOf = graph;
                m_Heights = new float[graph.NodeCount];
                for (int i = 0; i < m_Heights.Length; i++) m_Heights[i] = float.NaN;
            }

            float h = m_Heights[node];
            if (float.IsNaN(h))
            {
                h = HeightAt(graph.X(node), graph.Z(node));
                m_Heights[node] = h = float.IsNaN(h) ? 0f : h;
            }

            return h;
        }

        static float Above1(float factor) => factor > 1f ? factor - 1f : 0f;
    }
}
