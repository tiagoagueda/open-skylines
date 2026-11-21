using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>What the buses have done since the game started (not saved yet, like traffic).</summary>
    public sealed class BusStats
    {
        /// <summary>Times a bus pulled in at a stop.</summary>
        public int StopCalls;

        /// <summary>Legs between stops that set off.</summary>
        public int Legs;

        /// <summary>Legs with no way between their stops (the bus waits and tries again).</summary>
        public int NoRoute;

        /// <summary>Buses taken off the road on the way (gridlock, a road edit); they start again from the depot.</summary>
        public int Lost;
    }

    /// <summary>
    /// Runs the buses of every line on the traffic network: each bus leaves
    /// its depot, drives to the first stop, waits <see cref="DwellTicks"/>,
    /// drives on to the next, and goes round the stops for ever. Buses of a
    /// line set off spread over one round, so they arrive evenly. Each leg
    /// is a bus trip in <see cref="TrafficSim"/>, so buses queue at
    /// junctions with everything else and use bus lanes.
    ///
    /// Owned by <see cref="TransportSystem"/>, rebuilt with the traffic
    /// network and whenever lines, stops or depots change; buses on the
    /// road carry across. Passengers, timetables and fares come later.
    /// </summary>
    public sealed class BusService
    {
        /// <summary>Time at a stop: doors open, people get on and off, the bus pulls out.</summary>
        public static readonly int DwellTicks = 20 * SimConstants.TicksPerSecond;

        /// <summary>Time a bus waits before trying again after a leg with no route or a lost bus.</summary>
        public static readonly int RetryTicks = 60 * SimConstants.TicksPerSecond;

        /// <summary>Typical bus speed in town, stops and lights included, for spreading departures: 18 km/h.</summary>
        public const float ScheduleSpeed = 5f;

        /// <summary>How far a depot's gate or a stop may be from a lane buses use, metres.</summary>
        public const float StopReach = 30f;
        public const float DepotReach = 60f;

        /// <summary>A place a bus drives to: a lane and metres along it.</summary>
        public struct Point
        {
            public long Key;
            public float2 Position;
            public int Lane;
            public float Distance;
            public bool Reachable => Lane >= 0;
        }

        public sealed class Run
        {
            /// <summary>The bus on the road, or -1 while it waits at a stop or the depot.</summary>
            public int Agent = -1;

            /// <summary>The stop it is at or last left (index into the line's stops), or -1 at the depot.</summary>
            public int At = -1;

            /// <summary>Movement-clock tick it may leave.</summary>
            public ulong ReadyTick;
        }

        public sealed class Route
        {
            public int Number;
            public Point Depot;
            public readonly List<Point> Stops = new List<Point>();
            public readonly List<Run> Runs = new List<Run>();
        }

        readonly List<Route> m_Routes = new List<Route>();
        readonly Dictionary<int, Run> m_ByAgent = new Dictionary<int, Run>();
        readonly List<(int agent, bool arrived)> m_Ended = new List<(int, bool)>();
        TrafficSim m_Sim;

        public IReadOnlyList<Route> Routes => m_Routes;
        public BusStats Stats { get; } = new BusStats();

        /// <summary>Buses on the road now.</summary>
        public int Running => m_ByAgent.Count;

        /// <summary>The line a bus agent belongs to, or 0.</summary>
        public int LineOf(int agent)
        {
            if (!m_ByAgent.TryGetValue(agent, out Run run))
            {
                return 0;
            }

            foreach (Route r in m_Routes)
            {
                if (r.Runs.Contains(run))
                {
                    return r.Number;
                }
            }

            return 0;
        }

        /// <summary>
        /// Sets up the lines on a traffic network. Buses already running keep
        /// going (matched by line number and bus number) when the traffic is a
        /// rebuild of the last one; new buses leave the depot from
        /// <paramref name="tick"/>, spread over a round.
        /// </summary>
        public void Rebuild(TrafficSim sim, IReadOnlyList<(int number, (long key, float2 gate) depot, List<(long key, float2 at)> stops, int buses)> lines, ulong tick)
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            bool sameTraffic = sim != null && (sim == m_Sim || sim.Predecessor == m_Sim);
            var old = new Dictionary<int, Route>();
            foreach (Route r in m_Routes)
            {
                old[r.Number] = r;
            }

            m_Sim = sim;
            m_Routes.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            if (sim == null)
            {
                return;
            }

            var locator = new LaneLocator(sim.Network);
            foreach ((int number, (long key, float2 gate) depot, List<(long key, float2 at)> stops, int buses) line in lines)
            {
                int number = line.number, buses = line.buses;
                var route = new Route { Number = number, Depot = Locate(locator, line.depot.key, line.depot.gate, DepotReach) };
                foreach ((long key, float2 at) stop in line.stops)
                {
                    route.Stops.Add(Locate(locator, stop.key, stop.at, StopReach));
                }

                old.TryGetValue(number, out Route before);
                ulong headway = Headway(route, buses);
                for (int i = 0; i < buses; i++)
                {
                    Run run = before != null && i < before.Runs.Count ? before.Runs[i] : new Run { ReadyTick = tick + headway * (ulong)i };
                    if (run.Agent >= 0)
                    {
                        bool alive = sameTraffic && run.Agent < sim.Agents.Count && !sim.Agents[run.Agent].Finished;
                        if (alive)
                        {
                            m_ByAgent[run.Agent] = run;
                        }
                        else
                        {
                            run.Agent = -1;
                            run.At = -1;
                            run.ReadyTick = tick + (ulong)RetryTicks;
                        }
                    }

                    if (run.At >= route.Stops.Count)
                    {
                        run.At = -1;
                    }

                    route.Runs.Add(run);
                }

                m_Routes.Add(route);
            }

            sim.TripEnded += OnTripEnded;
        }

        static Point Locate(LaneLocator locator, long key, float2 at, float reach)
        {
            var p = new Point { Key = key, Position = at, Lane = -1 };
            if (locator.TryNearest(at, TravelMode.Bus, reach, out int lane, out float along, out _))
            {
                p.Lane = lane;
                p.Distance = along;
            }

            return p;
        }

        /// <summary>Ticks between buses of a line: a round at <see cref="ScheduleSpeed"/> with its stops, shared among its buses.</summary>
        public static ulong Headway(Route route, int buses)
        {
            int n = route.Stops.Count;
            if (n == 0 || buses <= 0)
            {
                return 0;
            }

            float metres = 0f;
            for (int i = 0; i < n; i++)
            {
                metres += math.distance(route.Stops[i].Position, route.Stops[(i + 1) % n].Position);
            }

            double seconds = metres / ScheduleSpeed + n * (DwellTicks / (double)SimConstants.TicksPerSecond);
            return (ulong)(seconds * SimConstants.TicksPerSecond / buses);
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_ByAgent.ContainsKey(agent.Id))
            {
                m_Ended.Add((agent.Id, agent.Arrived));
            }
        }

        /// <summary>After the traffic step: buses that reached a stop wait there; buses ready to go set off for the next stop.</summary>
        public void Update(ulong tick)
        {
            if (m_Sim == null)
            {
                return;
            }

            foreach ((int agent, bool arrived) in m_Ended)
            {
                Run run = m_ByAgent[agent];
                m_ByAgent.Remove(agent);
                run.Agent = -1;
                if (arrived)
                {
                    Route route = RouteOf(run);
                    run.At = route == null || route.Stops.Count == 0 ? -1 : (run.At + 1) % route.Stops.Count;
                    run.ReadyTick = tick + (ulong)DwellTicks;
                    Stats.StopCalls++;
                }
                else
                {
                    run.At = -1;
                    run.ReadyTick = tick + (ulong)RetryTicks;
                    Stats.Lost++;
                }
            }

            m_Ended.Clear();

            foreach (Route route in m_Routes)
            {
                if (route.Stops.Count == 0)
                {
                    continue;
                }

                foreach (Run run in route.Runs)
                {
                    if (run.Agent >= 0 || run.ReadyTick > tick)
                    {
                        continue;
                    }

                    Point from = run.At < 0 ? route.Depot : route.Stops[run.At];
                    Point to = route.Stops[(run.At + 1) % route.Stops.Count];
                    int agent = from.Reachable && to.Reachable
                        ? m_Sim.AddTrip(TravelMode.Bus, from.Lane, from.Distance, to.Lane, to.Distance, tick)
                        : -1;
                    if (agent < 0)
                    {
                        // Skip the stop it cannot reach, so one bad stop does not stop the line.
                        Stats.NoRoute++;
                        run.ReadyTick = tick + (ulong)RetryTicks;
                        if (run.At >= 0 || to.Reachable)
                        {
                            run.At = (run.At + 1) % route.Stops.Count;
                        }

                        continue;
                    }

                    run.Agent = agent;
                    m_ByAgent[agent] = run;
                    Stats.Legs++;
                }
            }
        }

        Route RouteOf(Run run)
        {
            foreach (Route r in m_Routes)
            {
                if (r.Runs.Contains(run))
                {
                    return r;
                }
            }

            return null;
        }

        public void Clear()
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            m_Sim = null;
            m_Routes.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
        }
    }
}
