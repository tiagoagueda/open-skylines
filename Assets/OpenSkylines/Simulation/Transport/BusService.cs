using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>What the buses have done since the game started (saved with the traffic).</summary>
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

        /// <summary>Riders who reached their last stop, and riders who gave up or were stranded.</summary>
        public int RidersArrived;
        public int RidersStranded;

        /// <summary>Times a tram or trolleybus could not set off: no power on the wires, or not enough battery to reach the wires again.</summary>
        public int NoPower;

        /// <summary>Legs a trolleybus ran partly off the wire, on its battery.</summary>
        public int BatteryLegs;
    }

    /// <summary>A line as the game hands it to the buses.</summary>
    public sealed class BusLineInput
    {
        public int Number;
        public LineShape Shape = LineShape.Loop;
        public Timetable Timetable = Timetable.UrbanDefault();
        public string VehicleType = "bus.city";
        public string Operator = TransitOperator.MunicipalId;
        public (long key, float2 gate) Depot;
        public readonly List<(long key, float2 at)> Stops = new List<(long, float2)>();
        public int Buses;

        /// <summary>Whether the depot's feed has power, so the line's wires are live (trams and trolleybuses).</summary>
        public bool Powered = true;
    }

    /// <summary>
    /// Runs the buses of every line on the traffic network with the transit
    /// model (see docs/TRANSIT.md). Each bus leaves its depot for the first
    /// terminus and goes round the line's stops: round and round a loop, or out
    /// to the far terminus and back on a two-way line. At each stop people get
    /// off, then those waiting get on up to the bus's capacity, and the bus
    /// stands for the dwell their numbers need. At a terminus it rests at
    /// least its layover and leaves at the headway the timetable gives for the
    /// calendar hour, so extra buses wait there off-peak and nobody leaves at
    /// night. Each leg is a bus trip in <see cref="TrafficSim"/>, so buses
    /// queue at junctions with everything else and use bus lanes.
    ///
    /// Riders are handed in by the people model's trips (see
    /// <see cref="TransitDemandSystem"/>); they change lines at shared stops,
    /// give up after <see cref="TransitRules.MaxWaitSeconds"/>, and come out in
    /// <see cref="TakeFinished"/>. Running costs and fares go to the budget
    /// through <see cref="TakeMoney"/>, by each line's operator terms.
    ///
    /// Owned by <see cref="TransportSystem"/>, rebuilt with the traffic network
    /// and whenever lines, stops or depots change; buses on the road and their
    /// riders carry across when their line is unchanged.
    /// </summary>
    public sealed class BusService
    {
        /// <summary>Time a bus waits before trying again after a leg with no route or a lost bus.</summary>
        public static readonly int RetryTicks = 60 * SimConstants.TicksPerSecond;

        /// <summary>Bus speed between stops in town for planning, lights included: 25 km/h.</summary>
        public const float RunningSpeed = 7f;

        /// <summary>Streets are this much longer than the straight line between stops.</summary>
        public const float StreetDetour = 1.25f;

        /// <summary>How far a depot's gate or a stop may be from a lane buses use, metres.</summary>
        public const float StopReach = 30f;

        /// <summary>How often a train held at a signal (its way's block taken) tries again.</summary>
        public const int BlockWaitTicks = 5 * SimConstants.TicksPerSecond;

        /// <summary>How far short of the end of a passing place's track a train waiting there for the single track ahead stops, metres.</summary>
        public const float HoldShortMetres = 5f;
        public const float DepotReach = 60f;

        /// <summary>A place a bus drives to: a lane and metres along it.</summary>
        public struct Point
        {
            public long Key;
            public float2 Position;

            /// <summary>The nearest lane buses use, and metres along it.</summary>
            public int Lane;
            public float Distance;

            /// <summary>Lanes within reach, nearest first: a stop beside a two-way street serves buses in either direction.</summary>
            public List<(int lane, float along)> Candidates;

            public bool Reachable => Lane >= 0;
        }

        public sealed class Run
        {
            /// <summary>A trolleybus's traction battery (full at the depot).</summary>
            public TrolleyBattery Battery;

            /// <summary>The bus on the road, or -1 while it waits at a stop or the depot.</summary>
            public int Agent = -1;

            /// <summary>The place in the round it is at or last left, or -1 at the depot.</summary>
            public int At = -1;

            /// <summary>Movement-clock tick it may leave.</summary>
            public ulong ReadyTick;

            /// <summary>Movement-clock tick it pulled in at the place it stands at (doors open from then until <see cref="ReadyTick"/>; display only).</summary>
            public ulong ArrivedTick;

            /// <summary>Tick it left on the leg it is on, and the dwell before it.</summary>
            public ulong LegStart;
            public float DwellSeconds;

            /// <summary>Whether the leg it is on runs empty from the depot.</summary>
            public bool FromDepot;

            /// <summary>The lane and place it stopped at last (-1 at the depot).</summary>
            public int Lane = -1;
            public float Distance;

            /// <summary>Where the leg it is on ends.</summary>
            public int NextLane = -1;
            public float NextDistance;

            public readonly VehicleLoad Load = new VehicleLoad();

            /// <summary>Trains: the blocks of track it holds (<see cref="BlockOf"/>): those ahead on its leg, and its platform while it stands.</summary>
            public readonly List<long> Blocks = new List<long>();

            /// <summary>Trains: blocks it holds beyond its leg, the rest of the single-track section it stops in, up to the next passing place (#204); kept while it stands.</summary>
            public readonly List<long> Onward = new List<long>();

            /// <summary>Trains: the leg it is on (or stands at the end of) stops at a passing place short of its next stop, to wait there for the single track ahead (#204).</summary>
            public bool ShortLeg;

            /// <summary>Trains: movement-clock tick it was first held at a signal on its way, <see cref="NotWaiting"/> while it is not; the first to ask goes first (#204).</summary>
            public ulong WaitingSince = NotWaiting;

            /// <summary>Trains held at a signal: the blocks they asked for last.</summary>
            public readonly List<long> Wants = new List<long>();
        }

        /// <summary>A train not held at a signal (<see cref="Run.WaitingSince"/>).</summary>
        public const ulong NotWaiting = ulong.MaxValue;

        public sealed class Line
        {
            public int Number;
            public TransitLine Def;
            public TransitVehicleType Type;

            /// <summary>The line's mode, from its vehicle: bus, trolleybus or tram.</summary>
            public TransitMode Mode => Type.Mode;

            /// <summary>How its vehicles move in traffic: on tram track or on roads.</summary>
            public TravelMode Travel;

            /// <summary>Its vehicles in traffic, keeping to what they can use (track of their gauge, wires); trolleybuses also have <see cref="OffWire"/>.</summary>
            public AgentProfile Profile;

            /// <summary>A trolleybus on its battery: any lane buses use.</summary>
            public AgentProfile OffWire;

            /// <summary>Whether the depot's feed has power (always for diesel buses).</summary>
            public bool Powered = true;
            public TransitOperator Operator;
            public Point Depot;

            /// <summary>Where the stops of a round are on the network, in order.</summary>
            public readonly List<Point> Round = new List<Point>();

            /// <summary>Metres and expected seconds (running plus dwell) from each place of the round to the next.</summary>
            public readonly List<float> LegMetres = new List<float>();
            public readonly List<float> LegSeconds = new List<float>();

            public List<int> Termini;
            public readonly List<Run> Runs = new List<Run>();

            /// <summary>
            /// Set when the depot cannot reach every stop with the line's vehicles
            /// (<see cref="Reachable"/>): the line is suspended, no vehicle sets
            /// off, and this is the first cut leg (input keys; the depot's for the depot).
            /// </summary>
            public (long from, long to)? CutLeg;

            public bool Suspended => CutLeg.HasValue;

            /// <summary>The cut leg in words, for the line's panel and the news (set by the transport system, which knows the stops' names).</summary>
            public string CutReason;

            /// <summary>Tick a bus last left each terminus.</summary>
            public readonly Dictionary<int, ulong> LastDeparture = new Dictionary<int, ulong>();

            /// <summary>Seconds between buses now, as the timetable and the fleet allow; 0 while it does not run.</summary>
            public int HeadwayNow;

            /// <summary>What the timetable asks for now.</summary>
            public int TimetableHeadway;

            /// <summary>The round as it runs now (leg times are learnt from the buses), its layover and the buses its headways need.</summary>
            public ServicePlan Plan => ServicePlan.Of(Def, LegSeconds, 0f);

            public bool IsTerminus(int index) => Termini.Contains(index);

            /// <summary>Riders aboard every bus of the line.</summary>
            public int OnBoard
            {
                get
                {
                    int n = 0;
                    foreach (Run r in Runs) n += r.Load.Passengers;
                    return n;
                }
            }
        }

        readonly List<Line> m_Lines = new List<Line>();
        readonly Dictionary<int, (Line line, Run run)> m_ByAgent = new Dictionary<int, (Line, Run)>();
        readonly List<(int agent, bool arrived)> m_Ended = new List<(int, bool)>();
        readonly List<(Rider rider, bool arrived, ulong tick)> m_Finished = new List<(Rider, bool, ulong)>();
        readonly List<(string budgetLine, long cents)> m_Income = new List<(string, long)>();
        readonly List<(string budgetLine, long cents)> m_Costs = new List<(string, long)>();
        readonly List<Rider> m_Alighted = new List<Rider>();
        readonly List<Rider> m_Boarded = new List<Rider>();
        TrafficSim m_Sim;
        int m_LastMinute = -1;
        double m_OperatingCarry, m_ConcessionCarry;

        public IReadOnlyList<Line> Lines => m_Lines;
        public BusStats Stats { get; } = new BusStats();
        public StopQueues Queues { get; } = new StopQueues();
        public TransitStatsBook Book { get; } = new TransitStatsBook();

        /// <summary>The network as passengers see it, for journey planning; rebuilt with the lines, headways kept current.</summary>
        public TransitGraph Graph { get; private set; } = new TransitGraph();

        /// <summary>Calendar time per movement time (24 at the default pace): what one bus-hour on the road stands for in the accounts.</summary>
        public int TimeScale { get; set; } = 24;

        /// <summary>Buses on the road now.</summary>
        public int Running => m_ByAgent.Count;

        public Line LineByNumber(int number)
        {
            foreach (Line l in m_Lines)
            {
                if (l.Number == number) return l;
            }

            return null;
        }

        /// <summary>The line a bus agent belongs to, or 0.</summary>
        public int LineOf(int agent) => m_ByAgent.TryGetValue(agent, out (Line line, Run run) x) ? x.line.Number : 0;

        /// <summary>Passengers on a bus agent, or 0.</summary>
        public int LoadOf(int agent) => m_ByAgent.TryGetValue(agent, out (Line line, Run run) x) ? x.run.Load.Passengers : 0;

        /// <summary>The line and run (its index in the line's runs) a vehicle agent drives; false when it is not a line's (read only).</summary>
        public bool TryRunOf(int agent, out Line line, out int run)
        {
            if (m_ByAgent.TryGetValue(agent, out (Line line, Run run) x))
            {
                line = x.line;
                run = x.line.Runs.IndexOf(x.run);
                return run >= 0;
            }

            line = null;
            run = -1;
            return false;
        }

        /// <summary>Riders who arrived or gave up since the last call, in order, with the tick.</summary>
        public List<(Rider rider, bool arrived, ulong tick)> TakeFinished()
        {
            var list = new List<(Rider, bool, ulong)>(m_Finished);
            m_Finished.Clear();
            return list;
        }

        /// <summary>Money for the budget since the last call: income lines and cost lines, cents.</summary>
        public void TakeMoney(List<(string line, long cents)> income, List<(string line, long cents)> costs)
        {
            income.AddRange(m_Income);
            costs.AddRange(m_Costs);
            m_Income.Clear();
            m_Costs.Clear();
        }

        /// <summary>A rider starts a journey: they wait at the stop of their first leg.</summary>
        public bool AddRider(Rider rider, ulong tick)
        {
            Line line = rider.Legs.Count == 0 ? null : LineByNumber(rider.Legs[0].Line);
            if (line == null)
            {
                return false;
            }

            rider.StartTick = tick;
            Queues.Enqueue(rider, tick);
            return true;
        }

        /// <summary>
        /// A fare paid for a journey whose first ride is on <paramref name="lineNumber"/>.
        /// The municipality takes it for its own company and on gross-cost
        /// concessions; on a net-cost concession the operator keeps it.
        /// </summary>
        public void ChargeFare(int lineNumber, long cents)
        {
            if (cents <= 0)
            {
                return;
            }

            Line line = LineByNumber(lineNumber);
            TransitOperator op = line?.Operator ?? TransitRules.Current.DefaultOperatorFor(TransitMode.Bus);
            Book.Line(lineNumber).FaresCents += cents;
            bool municipal = op.Kind == OperatorKind.Municipal || (op.Kind == OperatorKind.Concession && op.Contract == ConcessionContract.GrossCost);
            if (municipal)
            {
                m_Income.Add((FareIncomeLine, cents));
            }
        }

        public const string FareIncomeLine = "fee:transit_fares";
        public const string OperatingCostLine = "transit:operations";
        public const string ConcessionCostLine = "transit:concessions";

        /// <summary>
        /// Sets up the lines on a traffic network. A line whose stops are
        /// unchanged keeps its buses (on the road too when the traffic is a
        /// rebuild of the last one), their riders and the people waiting for
        /// it; riders of a line that changed or closed are stranded.
        /// </summary>
        public void Rebuild(TrafficSim sim, IReadOnlyList<BusLineInput> inputs, ulong tick)
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            bool sameTraffic = sim != null && (sim == m_Sim || sim.Predecessor == m_Sim);

            // A vehicle standing at a stop keeps its place over a road edit: lanes are found again by their road's key.
            TrafficNetwork oldNetwork = m_Sim?.Network;
            Dictionary<long, int> laneByKey = null;
            bool Stays(Run run, out int lane, out float distance)
            {
                lane = -1;
                distance = 0f;
                if (!sameTraffic || oldNetwork == null || run.Agent >= 0 || (run.At < 0 && !run.ShortLeg) || run.Lane < 0 || run.Lane >= oldNetwork.Lanes.Count)
                {
                    return false;
                }

                if (oldNetwork == sim.Network)
                {
                    lane = run.Lane;
                    distance = run.Distance;
                    return true;
                }

                if (laneByKey == null)
                {
                    laneByKey = new Dictionary<long, int>();
                    foreach (Lane l in sim.Network.Lanes) laneByKey.TryAdd(l.RoadId, l.Id);
                }

                Lane before = oldNetwork.Lanes[run.Lane];
                if (!laneByKey.TryGetValue(before.RoadId, out lane))
                {
                    lane = -1;
                    return false;
                }

                float length = sim.Network.Lanes[lane].Length;
                distance = before.Length > 0f ? math.clamp(run.Distance / before.Length * length, 0f, length) : 0f;
                return true;
            }
            var old = new Dictionary<int, Line>();
            foreach (Line l in m_Lines)
            {
                old[l.Number] = l;
            }

            m_Sim = sim;
            m_Lines.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            m_Blocks.Clear();
            m_Crossings.Clear();
            if (sim != null) m_Crossings.UnionWith(LevelCrossings(sim.Network));
            m_Sections = sim != null ? SectionsOf(sim.Network) : new HashSet<long>();
            m_LastMinute = -1;
            var kept = new HashSet<int>();
            if (sim != null)
            {
                var locator = new LaneLocator(sim.Network);
                foreach (BusLineInput input in inputs)
                {
                    Line line = Build(locator, input);
                    line.Powered = input.Powered || !line.Type.UsesWire;
                    if (!Reachable(sim, input, out long cutFrom, out long cutTo))
                    {
                        line.CutLeg = (cutFrom, cutTo);
                    }
                    old.TryGetValue(input.Number, out Line before);
                    bool same = before != null && SameRound(before, line);
                    if (same)
                    {
                        kept.Add(input.Number);
                        foreach (KeyValuePair<int, ulong> d in before.LastDeparture)
                        {
                            line.LastDeparture[d.Key] = d.Value;
                        }

                        for (int i = 0; i < before.LegSeconds.Count && i < line.LegSeconds.Count; i++)
                        {
                            line.LegSeconds[i] = before.LegSeconds[i];
                        }
                    }

                    for (int i = 0; i < input.Buses; i++)
                    {
                        Run run = same && i < before.Runs.Count ? before.Runs[i] : new Run { ReadyTick = tick + (ulong)(i * 10 * SimConstants.TicksPerSecond), Battery = TrolleyBattery.Full(line.Type) };

                        // Lane numbers belong to the old network: find the stops' lanes again.
                        bool stays = Stays(run, out int stoodOn, out float stoodAt);
                        run.Lane = -1;
                        run.NextLane = -1;
                        if (run.Agent >= 0)
                        {
                            bool alive = sameTraffic && run.Agent < sim.Agents.Count && !sim.Agents[run.Agent].Finished;
                            if (alive)
                            {
                                m_ByAgent[run.Agent] = (line, run);
                            }
                            else
                            {
                                Strand(run.Load.Riders, tick);
                                run.Load.Riders.Clear();
                                run.Agent = -1;
                                run.At = -1;
                                run.ReadyTick = tick + (ulong)RetryTicks;
                                ForgetWay(run);
                            }
                        }

                        if (run.At >= line.Round.Count)
                        {
                            run.At = -1;
                        }

                        if (run.Agent < 0 && run.ShortLeg)
                        {
                            // Waiting at a passing place short of its stop: there still, or (that track gone) back at the stop.
                            if (stays)
                            {
                                run.Lane = stoodOn;
                                run.Distance = stoodAt;
                            }

                            run.ShortLeg = stays;
                        }

                        if (run.Agent < 0 && run.At >= 0 && !run.ShortLeg)
                        {
                            // Standing at a stop: on the lane it stood on, or (that road gone or split) at the stop's nearest lane.
                            Point stop = line.Round[run.At];
                            run.Lane = stays ? stoodOn : stop.Lane;
                            run.Distance = stays ? stoodAt : stop.Distance;
                        }

                        // Blocks are held afresh on the new lanes: a standing train keeps its platform; a moving one holds the rest of its way.
                        run.Blocks.Clear();
                        if (line.Travel == TravelMode.Train)
                        {
                            if (run.Agent >= 0 && m_ByAgent.ContainsKey(run.Agent))
                            {
                                TrafficAgent moving = sim.Agents[run.Agent];
                                var ahead = new List<long>();
                                for (int k = moving.Step; k < moving.Route.Steps.Count; k++)
                                {
                                    int t = moving.Route.Steps[k].Traversable;
                                    if (!sim.Network.IsTurnTraversable(t)) ahead.Add(BlockOf(sim.Network.Lanes[t]));
                                }

                                Hold(run, ahead);
                            }
                            else if (run.Agent < 0 && run.Lane >= 0)
                            {
                                Hold(run, new List<long> { BlockOf(sim.Network.Lanes[run.Lane]) });
                            }

                            // The single track it has claimed beyond its leg stays its own, where no other train has taken it.
                            run.Onward.RemoveAll(b => BlockHeld(b, run));
                            Hold(run, run.Onward);
                        }

                        line.Runs.Add(run);
                    }

                    // Buses taken off a line that keeps its stops: their riders are set down.
                    if (same)
                    {
                        for (int i = input.Buses; i < before.Runs.Count; i++)
                        {
                            Strand(before.Runs[i].Load.Riders, tick);
                        }
                    }

                    m_Lines.Add(line);
                }

                sim.TripEnded += OnTripEnded;
            }

            foreach (KeyValuePair<int, Line> kv in old)
            {
                if (kept.Contains(kv.Key))
                {
                    continue;
                }

                foreach (Run r in kv.Value.Runs)
                {
                    Strand(r.Load.Riders, tick);
                }

                Strand(Queues.RemoveLine(kv.Key), tick);
            }

            BuildGraph();
            if (m_Saved != null && sim != null)
            {
                ApplySaved();
            }
        }

        static bool SameRound(Line a, Line b)
        {
            if (a.Round.Count != b.Round.Count || a.Type != b.Type)
            {
                return false;
            }

            for (int i = 0; i < a.Round.Count; i++)
            {
                if (a.Round[i].Key != b.Round[i].Key)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Whether a line's vehicles can serve it: from the depot to its first
        /// stop, along every leg of its round (which wraps back to the first
        /// stop), and from its last stop back to the depot, on what they can
        /// use (road or track, gauge, wires or third rail, grades). The way is
        /// followed as a vehicle would: it leaves a stop from the lane it
        /// pulled in on, except that a train may change ends there and leave
        /// from the track the other way (<see cref="ReverseHere"/>). False with
        /// the first cut leg's ends (input keys; the depot's for the depot).
        /// </summary>
        public static bool Reachable(TrafficSim sim, BusLineInput input, out long fromKey, out long toKey)
        {
            fromKey = toKey = 0;
            if (sim == null || input.Stops.Count == 0)
            {
                return true;
            }

            Line line = Build(new LaneLocator(sim.Network), input);
            List<long> keys = line.Def.RoundStops();
            int n = line.Round.Count;

            bool Leg(Point from, IEnumerable<(int lane, float along)> starts, Point to, HashSet<(int, float)> arrivals)
            {
                foreach ((int lane, float along) s in starts)
                {
                    foreach ((int lane, float along) q in to.Candidates)
                    {
                        if (arrivals.Contains(q)) continue;
                        if (Routes(sim, line, s.lane, s.along, q.lane, q.along)) arrivals.Add(q);
                    }
                }

                return arrivals.Count > 0;
            }

            IEnumerable<(int, float)> StartsAt(Point p, HashSet<(int, float)> arrived, bool stuck) =>
                stuck && ReverseHere(line) ? p.Candidates : arrived;

            // Depot to the first stop.
            var arrivals = new HashSet<(int, float)>[n];
            for (int i = 0; i < n; i++) arrivals[i] = new HashSet<(int, float)>();
            if (!Leg(line.Depot, line.Depot.Candidates, line.Round[0], arrivals[0]))
            {
                fromKey = input.Depot.key;
                toKey = keys[0];
                return false;
            }

            // Round the line twice, so arrivals that only come round the loop count too.
            for (int step = 0; step < 2 * n; step++)
            {
                int i = step % n, j = (i + 1) % n;
                bool any = Leg(line.Round[i], arrivals[i], line.Round[j], arrivals[j]) ||
                           (ReverseHere(line) && Leg(line.Round[i], StartsAt(line.Round[i], arrivals[i], true), line.Round[j], arrivals[j]));
                if (!any)
                {
                    fromKey = keys[i];
                    toKey = keys[j];
                    return false;
                }
            }

            // And back to the depot from the last stop.
            Point last = line.Round[n - 1];
            var home = new HashSet<(int, float)>();
            if (!Leg(last, arrivals[n - 1], line.Depot, home) && !(ReverseHere(line) && Leg(last, last.Candidates, line.Depot, home)))
            {
                fromKey = keys[n - 1];
                toKey = input.Depot.key;
                return false;
            }

            return true;
        }

        /// <summary>Whether the line's vehicles may change ends at a stop and leave on the track the other way: trains (double-ended, or a locomotive running round).</summary>
        static bool ReverseHere(Line line) => line.Travel == TravelMode.Train;

        /// <summary>Whether a vehicle of the line can get from one place to another: on its own profile, or a trolleybus on its battery.</summary>
        static bool Routes(TrafficSim sim, Line line, int fromLane, float fromAlong, int toLane, float toAlong) =>
            sim.Pathfinder.Find(line.Travel, line.Profile.MaxSpeed, fromLane, fromAlong, toLane, toAlong, null, line.Profile.LaneFilter) != null ||
            (line.OffWire != null && sim.Pathfinder.Find(line.Travel, line.OffWire.MaxSpeed, fromLane, fromAlong, toLane, toAlong, null, line.OffWire.LaneFilter) != null);

        /// <summary>
        /// The way a line's vehicles go round it, stop to stop along the lanes
        /// and track they would take, for drawing the line on the map. A leg
        /// that does not route (or before traffic exists) is a straight line
        /// between its stops. Not for the simulation: it plans each leg afresh.
        /// </summary>
        public List<float3> RoutePath(Line line)
        {
            var points = new List<float3>();
            int n = line?.Round.Count ?? 0;
            if (n == 0)
            {
                return points;
            }

            for (int i = 0; i < n; i++)
            {
                Point from = line.Round[i];
                Point to = line.Round[(i + 1) % n];
                if (n == 1)
                {
                    points.Add(new float3(from.Position.x, 0f, from.Position.y));
                    break;
                }

                Route route = LegRoute(line, from, to);
                if (route == null || route.Steps.Count == 0)
                {
                    points.Add(new float3(from.Position.x, 0f, from.Position.y));
                    points.Add(new float3(to.Position.x, 0f, to.Position.y));
                    continue;
                }

                TrafficNetwork network = m_Sim.Network;
                for (int s = 0; s < route.Steps.Count; s++)
                {
                    Polyline path = network.PathOf(route.Steps[s].Traversable);
                    float a = s == 0 ? route.StartOffset : 0f;
                    float b = s == route.Steps.Count - 1 ? route.EndOffset : path.Length;
                    AppendPart(points, path, math.clamp(a, 0f, path.Length), math.clamp(b, 0f, path.Length));
                }
            }

            return points;
        }

        Route LegRoute(Line line, Point from, Point to)
        {
            if (m_Sim == null || from.Candidates == null || to.Candidates == null)
            {
                return null;
            }

            // The first pair that routes, on the line's profile or (a trolleybus) on its battery.
            foreach ((int lane, float along) s in from.Candidates)
            {
                foreach ((int lane, float along) q in to.Candidates)
                {
                    Route r = m_Sim.Pathfinder.Find(line.Travel, line.Profile.MaxSpeed, s.lane, s.along, q.lane, q.along, null, line.Profile.LaneFilter);
                    if (r == null && line.OffWire != null)
                    {
                        r = m_Sim.Pathfinder.Find(line.Travel, line.OffWire.MaxSpeed, s.lane, s.along, q.lane, q.along, null, line.OffWire.LaneFilter);
                    }

                    if (r != null)
                    {
                        return r;
                    }
                }
            }

            return null;
        }

        /// <summary>Adds the part of a path from <paramref name="a"/> to <paramref name="b"/> metres along it.</summary>
        static void AppendPart(List<float3> points, Polyline path, float a, float b)
        {
            points.Add(path.PointAt(a));
            float along = 0f;
            for (int k = 1; k < path.PointCount; k++)
            {
                along += math.distance(path[k - 1], path[k]);
                if (along > a && along < b)
                {
                    points.Add(path[k]);
                }
            }

            points.Add(path.PointAt(b));
        }

        static Line Build(LaneLocator locator, BusLineInput input)
        {
            var def = new TransitLine
            {
                Id = input.Number,
                Label = input.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Mode = (TransitVehicleCatalog.Type(input.VehicleType) ?? TransitVehicleCatalog.DefaultFor(TransitMode.Bus)).Mode,
                Shape = input.Shape,
                VehicleType = input.VehicleType,
                Operator = input.Operator,
                Depot = input.Depot.key,
                Timetable = input.Timetable ?? Timetable.UrbanDefault(),
                MaxVehicles = input.Buses,
            };
            var positions = new Dictionary<long, float2>();
            foreach ((long key, float2 at) s in input.Stops)
            {
                def.Outbound.Add(s.key);
                positions[s.key] = s.at;
            }

            TransitVehicleType type = TransitVehicleCatalog.Type(input.VehicleType) ?? TransitVehicleCatalog.DefaultFor(TransitMode.Bus);
            var line = new Line
            {
                Number = input.Number,
                Def = def,
                Type = type,
                Travel = TrainRoutes.KindOf(type.Mode) != null ? TravelMode.Train : type.Mode == TransitMode.Tram ? TravelMode.Tram : TravelMode.Bus,
                Operator = TransitRules.Current.Operator(input.Operator) ?? TransitRules.Current.DefaultOperatorFor(type.Mode),
                Termini = def.TerminusIndices(),
            };
            MakeProfiles(line);
            line.Depot = Locate(locator, line, input.Depot.key, input.Depot.gate, DepotReach);

            List<long> round = def.RoundStops();
            foreach (long key in round)
            {
                Point stop = Locate(locator, line, key, positions[key], StopReach);
                if (line.Travel == TravelMode.Train)
                {
                    // A train stands along the platform, centred on the station: its front half its length past it.
                    for (int c = 0; c < stop.Candidates.Count; c++)
                    {
                        (int lane, float along) = stop.Candidates[c];
                        stop.Candidates[c] = (lane, math.min(along + line.Profile.Length * 0.5f, locator.Network.Lanes[lane].Length));
                    }

                    if (stop.Candidates.Count > 0) stop.Distance = stop.Candidates[0].along;
                }

                line.Round.Add(stop);
            }

            float dwell = DwellModel.PlannedSeconds(type);
            for (int i = 0; i < round.Count; i++)
            {
                float metres = math.max(1f, math.distance(line.Round[i].Position, line.Round[(i + 1) % round.Count].Position) * StreetDetour);
                line.LegMetres.Add(metres);
                line.LegSeconds.Add(metres / RunningSpeed + dwell);
            }

            return line;
        }

        void BuildGraph()
        {
            var g = new TransitGraph();
            foreach (Line line in m_Lines)
            {
                foreach (Point p in line.Round)
                {
                    g.AddStop(p.Key, p.Position.x, p.Position.y);
                }

                g.AddLine(TransitGraph.Line.Of(line.Def, line.LegSeconds, line.LegMetres, line.HeadwayNow));
            }

            Graph = g;
        }

        /// <summary>
        /// The agent profiles of a line's vehicles: the model and its length,
        /// and the lanes it keeps to. A tram keeps to wired track of its gauge
        /// on slopes it climbs; a trolleybus to the wires, or, with a battery,
        /// anywhere buses go (<see cref="Line.OffWire"/>) as long as the battery lasts.
        /// </summary>
        static void MakeProfiles(Line line)
        {
            TransitVehicleType type = line.Type;
            if (TrainRoutes.KindOf(type.Mode) != null)
            {
                line.Profile = TrainProfile(type);
                return;
            }

            AgentProfile profile = (type.Mode == TransitMode.Tram ? AgentProfile.Tram : AgentProfile.Bus).Clone();
            profile.AssetKey = type.AssetId;
            profile.Role = type.Mode == TransitMode.Tram ? "tram" : type.Mode == TransitMode.Trolleybus ? "trolleybus" : "bus";
            AssetDefinition model = AssetCatalog.Current?.Find(type.AssetId)?.Definition;
            if (model != null && model.DepthMetres > 1.0)
            {
                profile.Length = (float)model.DepthMetres;
            }

            if (model != null && model.MaxSpeedKmh > 1.0)
            {
                profile.MaxSpeed = math.min(profile.MaxSpeed, (float)(model.MaxSpeedKmh / 3.6));
            }

            if (type.AccelerationMs2 > 0f)
            {
                profile.Accel = math.min(type.AccelerationMs2, 1.5f);
            }

            if (type.Mode == TransitMode.Tram)
            {
                profile.LaneFilter = lane => lane.Wired && Traction.GaugeFits(type.GaugeMm, lane.GaugeMm) && Traction.Climbs(type, lane.GradePermille);
            }
            else if (type.UsesWire)
            {
                profile.LaneFilter = lane => lane.Wired;
                if (type.BatteryRangeMetres > 0)
                {
                    line.OffWire = profile.Clone();
                    line.OffWire.LaneFilter = null;
                }
            }

            line.Profile = profile;
        }

        /// <summary>
        /// A train's profile: the whole consist's length and top speed, and the
        /// railway it may run on (<see cref="TrainRoutes"/>): its kind of line,
        /// its gauge (or either of a variable-gauge train's, through a gauge
        /// changer), its wire or third rail, and grades it climbs.
        /// </summary>
        static AgentProfile TrainProfile(TransitVehicleType type)
        {
            AgentProfile profile = AgentProfile.Train.Clone();
            profile.AssetKey = type.AssetId;
            if (type.LengthMetres > 1f) profile.Length = type.LengthMetres;
            profile.Cars = System.Math.Max(1, type.Cars);
            profile.EndCars = type.EndCars;
            profile.MiddleAssetKey = type.MiddleAssetId;
            if (type.MaxSpeedKmh > 1f) profile.MaxSpeed = type.MaxSpeedKmh / 3.6f;
            if (type.AccelerationMs2 > 0f) profile.Accel = math.min(type.AccelerationMs2, 1.2f);
            int gauge = TrainRoutes.GaugeOf(type, OpenSkylines.Core.Rail.RailRules.Current);
            profile.LaneFilter = lane => lane.Kind == LaneKind.Rail &&
                TrainRoutes.CanRun(type, gauge, lane.RailKind, lane.GaugeMm, lane.Wired, lane.ThirdRail, lane.GaugeChanger) &&
                Traction.Climbs(type, lane.GradePermille);
            return profile;
        }

        /// <summary>Whether a lane is one the line's vehicles can stop on: track they run on for trams and trains; for road vehicles, any lane buses use (a trolleybus may stop off the wire on its battery).</summary>
        static bool CanStopOn(Line line, Lane lane) =>
            (line.Mode != TransitMode.Tram && line.Travel != TravelMode.Train) || line.Profile.LaneFilter(lane);

        static Point Locate(LaneLocator locator, Line line, long key, float2 at, float reach)
        {
            var p = new Point { Key = key, Position = at, Lane = -1, Candidates = new List<(int, float)>() };
            List<(int lane, float along, float away)> near = locator.Nearby(at, line.Travel, reach);
            near.Sort((a, b) => a.away != b.away ? a.away.CompareTo(b.away) : a.lane.CompareTo(b.lane));
            for (int i = 0; i < near.Count && p.Candidates.Count < 4; i++)
            {
                if (CanStopOn(line, locator.Network.Lanes[near[i].lane]))
                {
                    p.Candidates.Add((near[i].lane, near[i].along));
                }
            }

            if (p.Candidates.Count > 0)
            {
                p.Lane = p.Candidates[0].lane;
                p.Distance = p.Candidates[0].along;
            }

            return p;
        }

        /// <summary>
        /// Adds the vehicle's trip to whichever lane at the next stop it reaches
        /// soonest (the near side of the street, usually). -1 when none. A
        /// trolleybus keeps to the wires; with no way under them (or the wires
        /// dead) it goes on its battery if the charge lasts the way.
        /// </summary>
        // ---------------------------------------------------------------- blocks

        /// <summary>Who holds each block of railway track: one train per block, so trains keep apart and share a single track safely.</summary>
        readonly Dictionary<long, Run> m_Blocks = new Dictionary<long, Run>();

        /// <summary>Set by <see cref="AddLeg"/> when a train could go but its way is held by another: it waits, it is not lost.</summary>
        bool m_HeldBack;

        /// <summary>Not a block: a lane off the railway (block ids are lane keys, so any other value, negative ones too, is a block).</summary>
        public const long NoBlock = long.MinValue;

        /// <summary>The block a railway lane is part of: the stretch of track between two junctions, the same block both ways on a single track; <see cref="NoBlock"/> off the railway.</summary>
        public static long BlockOf(Lane lane) =>
            lane.Kind == LaneKind.Rail ? (long)((ulong)lane.RoadId & ~Core.Roads.Lanes.TrafficNetworkAdapter.ReverseKeyBit) : NoBlock;

        /// <summary>Blocks held now, for tests and the debug overlay.</summary>
        public int HeldBlocks => m_Blocks.Count;

        /// <summary>Whether a block is held by another train than <paramref name="run"/>.</summary>
        public bool BlockHeld(long block, Run run = null) => m_Blocks.TryGetValue(block, out Run holder) && holder != run;

        /// <summary>The blocks a route runs through (lanes only; turns are inside junctions), in order.</summary>
        List<long> BlocksOn(Route route)
        {
            var blocks = new List<long>();
            TrafficNetwork network = m_Sim.Network;
            foreach (RouteStep step in route.Steps)
            {
                if (network.IsTurnTraversable(step.Traversable)) continue;
                long b = BlockOf(network.Lanes[step.Traversable]);
                if (b != NoBlock && !blocks.Contains(b)) blocks.Add(b);
            }

            return blocks;
        }

        void Hold(Run run, List<long> blocks)
        {
            foreach (long b in blocks)
            {
                if (b == NoBlock) continue;
                m_Blocks[b] = run;
                if (!run.Blocks.Contains(b)) run.Blocks.Add(b);
            }
        }

        /// <summary>Lets go of a train's blocks, all but <paramref name="keep"/> (its platform while it stands) and the single track it has claimed beyond (<see cref="Run.Onward"/>).</summary>
        void Release(Run run, long keep = NoBlock)
        {
            for (int i = run.Blocks.Count - 1; i >= 0; i--)
            {
                long b = run.Blocks[i];
                if (b == keep || run.Onward.Contains(b)) continue;
                if (m_Blocks.TryGetValue(b, out Run holder) && holder == run) m_Blocks.Remove(b);
                run.Blocks.RemoveAt(i);
            }
        }

        /// <summary>A moving train lets go of the blocks it has left behind (none of its route from the step it is on).</summary>
        void ReleasePassed(Run run, TrafficAgent agent)
        {
            // Not yet on the track, or pulling in: its arrival hands the blocks over (all but the platform).
            if (run.Blocks.Count == 0 || !agent.Spawned || agent.Finished || agent.Route == null) return;
            var ahead = new HashSet<long>(run.Onward);
            TrafficNetwork network = m_Sim.Network;
            // The platform it is heading for stays its own until it has pulled in (the trip ends a tick after its last step).
            int lastStep = agent.Route.Steps.Count - 1;
            if (lastStep >= 0 && !network.IsTurnTraversable(agent.Route.Steps[lastStep].Traversable))
            {
                ahead.Add(BlockOf(network.Lanes[agent.Route.Steps[lastStep].Traversable]));
            }

            for (int i = agent.Step; i < agent.Route.Steps.Count; i++)
            {
                int t = agent.Route.Steps[i].Traversable;
                if (!network.IsTurnTraversable(t)) ahead.Add(BlockOf(network.Lanes[t]));
            }

            for (int i = run.Blocks.Count - 1; i >= 0; i--)
            {
                long b = run.Blocks[i];
                if (ahead.Contains(b)) continue;
                if (m_Blocks.TryGetValue(b, out Run holder) && holder == run) m_Blocks.Remove(b);
                run.Blocks.RemoveAt(i);
            }
        }

        // ---------------------------------------------------------------- single track (#204)

        /// <summary>The single-track sections of the railway (<see cref="Core.Rail.SingleTrack.Sections"/>), found again whenever the lines are built.</summary>
        HashSet<long> m_Sections = new HashSet<long>();

        /// <summary>Whether a block is a single-track section: two-way track no train can get round.</summary>
        public bool IsSingleTrack(long block) => m_Sections.Contains(block);

        /// <summary>The single-track sections of a network: two-way railway blocks that are bridges of its track graph.</summary>
        public static HashSet<long> SectionsOf(TrafficNetwork network)
        {
            var tracks = new List<Core.Rail.SingleTrack.Track>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Rail) continue;
                bool twoWay = ((ulong)lane.RoadId & Core.Roads.Lanes.TrafficNetworkAdapter.ReverseKeyBit) != 0;
                tracks.Add(new Core.Rail.SingleTrack.Track(BlockOf(lane), lane.From, lane.To, twoWay));
            }

            return Core.Rail.SingleTrack.Sections(tracks);
        }

        /// <summary>A train lost or taken off its way: no single track claimed beyond, no short leg, not held at a signal.</summary>
        static void ForgetWay(Run run)
        {
            run.Onward.Clear();
            run.ShortLeg = false;
            run.WaitingSince = NotWaiting;
            run.Wants.Clear();
        }

        bool Free(List<long> blocks, Run run)
        {
            foreach (long b in blocks)
            {
                if (BlockHeld(b, run)) return false;
            }

            return true;
        }

        /// <summary>The line's profile kept off the blocks other trains hold: to find the free track of a loop or a station.</summary>
        AgentProfile Avoiding(Line line, Run run)
        {
            var held = new HashSet<long>();
            foreach (KeyValuePair<long, Run> kv in m_Blocks)
            {
                if (kv.Value != run) held.Add(kv.Key);
            }

            if (held.Count == 0) return line.Profile;
            AgentProfile profile = line.Profile.Clone();
            System.Func<Lane, bool> keep = line.Profile.LaneFilter;
            profile.LaneFilter = lane => (keep == null || keep(lane)) && !held.Contains(BlockOf(lane));
            return profile;
        }

        /// <summary>
        /// What a train claims for a leg along <paramref name="way"/> to the stop at
        /// <paramref name="toIndex"/> of its round (<see cref="Core.Rail.SingleTrack.Claim"/>):
        /// the leg's blocks and, when it stops inside a single-track section, the
        /// section on along its next legs (found on <paramref name="profile"/>) up to
        /// the next passing place.
        /// </summary>
        List<long> ClaimFor(Line line, List<long> way, int endLane, float endDistance, int toIndex, AgentProfile profile, out List<long> onward, out bool reached)
        {
            var beyond = new List<long>();
            if (way.Count > 0 && m_Sections.Contains(way[way.Count - 1]) && toIndex >= 0 && endLane >= 0)
            {
                int lane = endLane;
                float along = endDistance;
                int at = toIndex;
                for (int legs = 0; legs < line.Round.Count; legs++)
                {
                    int next = (at + 1) % line.Round.Count;
                    Route r = Best(line.Travel, profile, lane, along, line.Round[next], out int nextLane, out float nextAlong);
                    if (r == null && line.Round[at].Candidates != null)
                    {
                        // Changing ends at a stop it cannot go on from.
                        foreach ((int other, float otherAlong) in line.Round[at].Candidates)
                        {
                            if (other == lane) continue;
                            r = Best(line.Travel, profile, other, otherAlong, line.Round[next], out nextLane, out nextAlong);
                            if (r != null) break;
                        }
                    }

                    if (r == null) break;
                    List<long> blocks = BlocksOn(r);
                    beyond.AddRange(blocks);
                    if (blocks.Exists(b => !m_Sections.Contains(b))) break;
                    lane = nextLane;
                    along = nextAlong;
                    at = next;
                }
            }

            return Core.Rail.SingleTrack.Claim(way, beyond, m_Sections, out onward, out reached);
        }

        /// <summary>
        /// Whether a train should let another go first onto track they both want: one
        /// held at a signal before it (<see cref="Core.Rail.SingleTrack.Before"/>), about to
        /// try again, wanting some of <paramref name="claim"/>, and able to go now (none of
        /// what it wants held by a third train, nor by this one).
        /// </summary>
        bool Yields(Line line, Run run, List<long> claim, ulong tick)
        {
            int me = line.Runs.IndexOf(run);
            foreach (Line other in m_Lines)
            {
                if (other.Travel != TravelMode.Train) continue;
                for (int i = 0; i < other.Runs.Count; i++)
                {
                    Run w = other.Runs[i];
                    if (w == run || w.Agent >= 0 || w.WaitingSince == NotWaiting || w.ReadyTick > tick + (ulong)BlockWaitTicks) continue;
                    if (!Core.Rail.SingleTrack.Before(w.WaitingSince, other.Number, i, run.WaitingSince, line.Number, me)) continue;
                    if (!w.Wants.Exists(claim.Contains) || !Free(w.Wants, w)) continue;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The last lane of a route on <paramref name="block"/>, -1 if it does not run there.</summary>
        int LastLaneOn(Route route, long block)
        {
            TrafficNetwork network = m_Sim.Network;
            for (int i = route.Steps.Count - 1; i >= 0; i--)
            {
                int t = route.Steps[i].Traversable;
                if (!network.IsTurnTraversable(t) && BlockOf(network.Lanes[t]) == block) return t;
            }

            return -1;
        }

        /// <summary>
        /// A train's next leg (#12, #204). It sets off only when every block on its way,
        /// its platform too, is free or its own and, when it will stop inside a
        /// single-track section, the rest of that section up to the next passing place
        /// too. Where its way is held it takes the free track of a loop or a station if
        /// there is one, or else goes on meanwhile as far as a passing place short of the
        /// single track it cannot have yet, and waits there; otherwise it waits where it
        /// stands. Trains wanting the same track go in the order they asked.
        /// </summary>
        int TrainLeg(Line line, Run run, int fromLane, float fromDistance, Point to, int toIndex, ulong tick, out int endLane, out float endDistance)
        {
            Route plain = Best(line.Travel, line.Profile, fromLane, fromDistance, to, out endLane, out endDistance);
            if (plain == null) return -1;
            List<long> way = BlocksOn(plain);
            List<long> claim = ClaimFor(line, way, endLane, endDistance, toIndex, line.Profile, out List<long> onward, out _);
            if (Free(claim, run) && !Yields(line, run, claim, tick))
            {
                return SetOff(line, run, line.Profile, plain, claim, onward, false, fromLane, fromDistance, endLane, endDistance, tick);
            }

            AgentProfile avoiding = Avoiding(line, run);
            if (avoiding != line.Profile)
            {
                // The single track on beyond its stop, to the free track of the passing place there.
                List<long> on = ClaimFor(line, way, endLane, endDistance, toIndex, avoiding, out List<long> onOnward, out bool onReached);
                if (onReached && Free(on, run) && !Yields(line, run, on, tick))
                {
                    return SetOff(line, run, line.Profile, plain, on, onOnward, false, fromLane, fromDistance, endLane, endDistance, tick);
                }

                // Round the held track: the free track of a loop or a station.
                Route other = Best(line.Travel, avoiding, fromLane, fromDistance, to, out int otherLane, out float otherDistance);
                if (other != null)
                {
                    List<long> otherClaim = ClaimFor(line, BlocksOn(other), otherLane, otherDistance, toIndex, avoiding, out List<long> otherOnward, out bool otherReached);
                    if (otherReached && Free(otherClaim, run) && !Yields(line, run, otherClaim, tick))
                    {
                        endLane = otherLane;
                        endDistance = otherDistance;
                        return SetOff(line, run, avoiding, other, otherClaim, otherOnward, false, fromLane, fromDistance, endLane, endDistance, tick);
                    }
                }
            }

            // Meanwhile as far as a passing place short of the single track, to wait there.
            int k = Core.Rail.SingleTrack.HoldAt(way, m_Sections, b => !BlockHeld(b, run));
            int holdLane = k > 0 ? LastLaneOn(plain, way[k]) : -1;
            if (holdLane >= 0)
            {
                float holdAt = math.max(0f, m_Sim.Network.Lanes[holdLane].Length - HoldShortMetres);
                Route part = m_Sim.Pathfinder.Find(line.Travel, line.Profile.MaxSpeed, fromLane, fromDistance, holdLane, holdAt, null, line.Profile.LaneFilter);
                if (part != null)
                {
                    List<long> partWay = BlocksOn(part);
                    if (Free(partWay, run) && !Yields(line, run, partWay, tick))
                    {
                        endLane = holdLane;
                        endDistance = holdAt;
                        return SetOff(line, run, line.Profile, part, partWay, new List<long>(), true, fromLane, fromDistance, endLane, endDistance, tick);
                    }
                }
            }

            // Held at the signal: it waits where it stands and asks again shortly, in its turn.
            if (run.WaitingSince == NotWaiting) run.WaitingSince = tick;
            run.Wants.Clear();
            run.Wants.AddRange(claim);
            m_HeldBack = true;
            endLane = -1;
            return -1;
        }

        int SetOff(Line line, Run run, AgentProfile profile, Route route, List<long> claim, List<long> onward, bool shortLeg,
            int fromLane, float fromDistance, int endLane, float endDistance, ulong tick)
        {
            Hold(run, claim);
            run.Onward.Clear();
            run.Onward.AddRange(onward);
            run.ShortLeg = shortLeg;
            run.WaitingSince = NotWaiting;
            run.Wants.Clear();
            if (line.Type.UsesWire)
            {
                run.Battery.Run((int)math.round(RouteMetres(route)), wired: true);
            }

            return m_Sim.AddTrip(line.Travel, fromLane, fromDistance, endLane, endDistance, tick, profile);
        }

        // ---------------------------------------------------------------- level crossings

        /// <summary>How far ahead of a train its level crossings close, metres (about half a minute at line speed).</summary>
        public const float CrossingApproachMetres = 300f;

        /// <summary>Junctions where railway track and roads cross on the level.</summary>
        readonly HashSet<int> m_Crossings = new HashSet<int>();
        readonly HashSet<int> m_ClosedNow = new HashSet<int>();

        /// <summary>The level crossings of a network: junctions with both railway turns and road vehicles' turns.</summary>
        public static HashSet<int> LevelCrossings(TrafficNetwork network)
        {
            var rail = new HashSet<int>();
            var road = new HashSet<int>();
            foreach (Turn turn in network.Turns)
            {
                if (turn.IsWalking) continue;
                bool track = network.Lanes[turn.FromLane].Kind == LaneKind.Rail;
                (track ? rail : road).Add(turn.Intersection);
            }

            rail.IntersectWith(road);
            return rail;
        }

        /// <summary>
        /// Lowers the barriers of every level crossing a train is coming up to
        /// (within <see cref="CrossingApproachMetres"/> on its way) or still
        /// crossing (its last car not yet clear), along its own route through the
        /// junction, whatever the angle; raises the rest.
        /// </summary>
        void KeepCrossings()
        {
            if (m_Crossings.Count == 0) return;
            m_ClosedNow.Clear();
            TrafficNetwork network = m_Sim.Network;
            foreach (KeyValuePair<int, (Line line, Run run)> moving in m_ByAgent)
            {
                if (moving.Value.line.Travel != TravelMode.Train || moving.Key >= m_Sim.Agents.Count) continue;
                TrafficAgent agent = m_Sim.Agents[moving.Key];
                if (agent.Finished || agent.Route == null) continue;
                List<RouteStep> steps = agent.Route.Steps;
                float along = m_Sim.CurrentDistance(agent);

                // Ahead: from the front to each crossing turn on the way.
                float ahead = -along;
                for (int i = agent.Step; i < steps.Count && ahead <= CrossingApproachMetres; i++)
                {
                    int t = steps[i].Traversable;
                    if (network.IsTurnTraversable(t))
                    {
                        int j = network.Turns[network.TurnOf(t)].Intersection;
                        if (m_Crossings.Contains(j)) m_ClosedNow.Add(j);
                    }

                    ahead += network.LengthOf(t);
                }

                // Behind: crossings the train's length still spans.
                float behind = along;
                for (int i = agent.Step - 1; i >= 0 && behind < agent.Profile.Length; i--)
                {
                    int t = steps[i].Traversable;
                    if (network.IsTurnTraversable(t))
                    {
                        int j = network.Turns[network.TurnOf(t)].Intersection;
                        if (m_Crossings.Contains(j)) m_ClosedNow.Add(j);
                    }

                    behind += network.LengthOf(t);
                }
            }

            foreach (int j in m_Crossings)
            {
                m_Sim.SetCrossingClosed(j, m_ClosedNow.Contains(j));
            }
        }

        /// <summary>Whether a level crossing's barriers are down now.</summary>
        public bool CrossingClosed(int junction) => m_Sim != null && m_Sim.IsCrossingClosed(junction);

        int AddLeg(Line line, Run run, int fromLane, float fromDistance, Point to, ulong tick, out int endLane, out float endDistance, int toIndex = -1)
        {
            endLane = -1;
            endDistance = 0f;
            if (line.Type.UsesWire && !line.Powered && line.OffWire == null)
            {
                Stats.NoPower++;
                return -1;
            }

            if (line.Powered && line.Travel == TravelMode.Train)
            {
                // One train per block, and single track to the next passing place (#12, #204).
                int train = TrainLeg(line, run, fromLane, fromDistance, to, toIndex, tick, out endLane, out endDistance);
                if (train >= 0 || line.OffWire == null) return train;
            }
            else if (line.Powered)
            {
                Route wired = Best(line.Travel, line.Profile, fromLane, fromDistance, to, out endLane, out endDistance);
                if (wired != null)
                {
                    if (line.Type.UsesWire)
                    {
                        run.Battery.Run((int)math.round(RouteMetres(wired)), wired: true);
                    }

                    return m_Sim.AddTrip(line.Travel, fromLane, fromDistance, endLane, endDistance, tick, line.Profile);
                }
            }

            if (line.OffWire == null)
            {
                return -1;
            }

            Route free = Best(line.Travel, line.OffWire, fromLane, fromDistance, to, out endLane, out endDistance);
            if (free == null)
            {
                return -1;
            }

            List<(int metres, bool wired)> stretches = Stretches(free, line.Powered);
            if (!run.Battery.CanRun(stretches))
            {
                Stats.NoPower++;
                endLane = -1;
                return -1;
            }

            foreach ((int metres, bool wired) in stretches)
            {
                run.Battery.Run(metres, wired);
            }

            Stats.BatteryLegs++;
            return m_Sim.AddTrip(line.Travel, fromLane, fromDistance, endLane, endDistance, tick, line.OffWire);
        }

        Route Best(TravelMode travel, AgentProfile profile, int fromLane, float fromDistance, Point to, out int endLane, out float endDistance)
        {
            endLane = -1;
            endDistance = 0f;
            Route best = null;
            foreach ((int lane, float along) in to.Candidates)
            {
                Route route = m_Sim.Pathfinder.Find(travel, profile.MaxSpeed, fromLane, fromDistance, lane, along, null, profile.LaneFilter);
                if (route != null && (best == null || route.Seconds < best.Seconds))
                {
                    best = route;
                    endLane = lane;
                    endDistance = along;
                }
            }

            return best;
        }

        /// <summary>Metres a route runs, from where it starts on its first step to where it ends on its last.</summary>
        float RouteMetres(Route route)
        {
            TrafficNetwork network = m_Sim.Network;
            float total = 0f;
            for (int i = 0; i < route.Steps.Count; i++)
            {
                total += network.LengthOf(route.Steps[i].Traversable);
            }

            return math.max(0f, total - route.StartOffset - (network.LengthOf(route.Steps[route.Steps.Count - 1].Traversable) - route.EndOffset));
        }

        /// <summary>A route as stretches under the wire and off it (all off it while the wires are dead), whole metres, in order.</summary>
        List<(int metres, bool wired)> Stretches(Route route, bool live)
        {
            TrafficNetwork network = m_Sim.Network;
            var stretches = new List<(int, bool)>();
            float metres = 0f;
            bool current = false;
            for (int i = 0; i < route.Steps.Count; i++)
            {
                int t = route.Steps[i].Traversable;
                float length = network.LengthOf(t);
                if (i == 0) length -= route.StartOffset;
                if (i == route.Steps.Count - 1) length -= network.LengthOf(t) - route.EndOffset;
                bool wired = live && (network.IsTurnTraversable(t)
                    ? network.Lanes[network.Turns[network.TurnOf(t)].FromLane].Wired && network.Lanes[network.Turns[network.TurnOf(t)].ToLane].Wired
                    : network.Lanes[t].Wired);
                if (i > 0 && wired != current)
                {
                    stretches.Add(((int)math.round(metres), current));
                    metres = 0f;
                }

                current = wired;
                metres += math.max(0f, length);
            }

            stretches.Add(((int)math.round(metres), current));
            return stretches;
        }

        /// <summary>The depot's feed went on or off: trams stand while it is off, trolleybuses run on their batteries.</summary>
        public void SetPowered(int lineNumber, bool powered)
        {
            Line line = LineByNumber(lineNumber);
            if (line != null)
            {
                line.Powered = powered || !line.Type.UsesWire;
            }
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_ByAgent.ContainsKey(agent.Id))
            {
                m_Ended.Add((agent.Id, agent.Arrived));
            }
        }

        /// <summary>
        /// After the traffic step: buses that reached a stop serve it; buses
        /// ready to go set off for the next stop, from a terminus only at the
        /// headway of <paramref name="calendarMs"/>'s hour.
        /// </summary>
        public void Update(ulong tick, long calendarMs)
        {
            if (m_Sim == null)
            {
                return;
            }

            long dayNumber = GameCalendar.DayNumber(calendarMs);
            int day = (int)dayNumber;
            int minute = (int)((calendarMs - dayNumber * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            Book.Roll(day);
            if (minute != m_LastMinute)
            {
                m_LastMinute = minute;
                UpdateHeadways(Timetable.DayOf(day), minute);
            }

            int hour = minute / 60;
            foreach ((int agent, bool arrived) in m_Ended)
            {
                (Line line, Run run) = m_ByAgent[agent];
                m_ByAgent.Remove(agent);
                run.Agent = -1;
                if (arrived && run.ShortLeg)
                {
                    // At a passing place short of its stop (#204): it waits there, doors shut, and goes on as soon as the single track ahead is its own.
                    run.Lane = run.NextLane;
                    run.Distance = run.NextDistance;
                    Release(run, run.Lane >= 0 ? BlockOf(m_Sim.Network.Lanes[run.Lane]) : NoBlock);
                    run.ReadyTick = tick;
                }
                else if (arrived)
                {
                    int next = run.FromDepot ? 0 : (run.At + 1) % line.Round.Count;
                    if (!run.FromDepot)
                    {
                        Account(line, run, tick);
                    }

                    run.FromDepot = false;
                    run.At = next;
                    run.Lane = run.NextLane;
                    Release(run, run.Lane >= 0 ? BlockOf(m_Sim.Network.Lanes[run.Lane]) : NoBlock);
                    run.Distance = run.NextDistance;
                    Serve(line, run, next, tick, hour);
                }
                else
                {
                    Strand(run.Load.Riders, tick);
                    run.Load.Riders.Clear();
                    run.At = -1;
                    run.Lane = -1;
                    run.ReadyTick = tick + (ulong)RetryTicks;
                    ForgetWay(run);
                    Release(run);
                    Stats.Lost++;
                }
            }

            m_Ended.Clear();

            // Moving trains let go of the blocks behind them.
            foreach (KeyValuePair<int, (Line line, Run run)> moving in m_ByAgent)
            {
                if (moving.Value.line.Travel == TravelMode.Train && moving.Key < m_Sim.Agents.Count)
                {
                    ReleasePassed(moving.Value.run, m_Sim.Agents[moving.Key]);
                }
            }

            KeepCrossings();

            if (tick % (ulong)SimConstants.TicksPerSecond == 0)
            {
                ulong maxWait = (ulong)TransitRules.Current.MaxWaitSeconds * (ulong)SimConstants.TicksPerSecond;
                Strand(Queues.GiveUp(tick, maxWait), tick);
            }

            foreach (Line line in m_Lines)
            {
                if (line.Round.Count < 2)
                {
                    continue;
                }

                foreach (Run run in line.Runs)
                {
                    if (run.Agent >= 0 || run.ReadyTick > tick)
                    {
                        continue;
                    }

                    Depart(line, run, tick, hour);
                }
            }
        }

        void UpdateHeadways(ServiceDay day, int minute)
        {
            bool changed = false;
            foreach (Line line in m_Lines)
            {
                int wanted = line.Def.Timetable.HeadwayAt(day, minute);
                int now = line.Plan.HeadwayWith(line.Runs.Count, wanted);
                if (now != line.HeadwayNow || wanted != line.TimetableHeadway)
                {
                    line.HeadwayNow = now;
                    line.TimetableHeadway = wanted;
                    changed = true;
                }
            }

            if (changed)
            {
                foreach (TransitGraph.Line gl in Graph.Lines)
                {
                    gl.HeadwaySeconds = LineByNumber(gl.Id)?.HeadwayNow ?? 0;
                }
            }
        }

        void Depart(Line line, Run run, ulong tick, int hour)
        {
            if (line.Suspended)
            {
                // The depot cannot reach every stop: nothing sets off until the way is open again.
                run.ReadyTick = tick + (ulong)RetryTicks;
                return;
            }

            if (line.Mode == TransitMode.Tram && !line.Powered)
            {
                // No power on the wires: the trams stand where they are until it comes back.
                Stats.NoPower++;
                run.ReadyTick = tick + (ulong)RetryTicks;
                return;
            }

            Point to;
            int fromLane;
            float fromDistance;
            int toIndex = run.At < 0 ? 0 : (run.At + 1) % line.Round.Count;
            if (run.ShortLeg && run.Lane < 0) run.ShortLeg = false;
            bool goingOn = run.ShortLeg;
            if (goingOn)
            {
                // Waiting at a passing place short of its stop (#204): on to that stop from where it stands.
                fromLane = run.Lane;
                fromDistance = run.Distance;
                to = line.Round[toIndex];
            }
            else if (run.At < 0)
            {
                fromLane = line.Depot.Lane;
                fromDistance = line.Depot.Distance;
                to = line.Round[0];
                run.FromDepot = true;
                run.Battery.Recharge();
            }
            else
            {
                if (line.IsTerminus(run.At))
                {
                    // Leave a terminus only at the headway, and not while the line is not running.
                    if (line.HeadwayNow <= 0)
                    {
                        run.ReadyTick = tick + (ulong)RetryTicks;
                        return;
                    }

                    ulong headway = (ulong)line.HeadwayNow * (ulong)SimConstants.TicksPerSecond;
                    if (line.LastDeparture.TryGetValue(run.At, out ulong last) && tick < last + headway)
                    {
                        run.ReadyTick = last + headway;
                        return;
                    }

                    // Those who came while it stood get on as it leaves.
                    m_Alighted.Clear();
                    m_Boarded.Clear();
                    StopCall late = Boarding.Serve(line.Type, run.Load, Queues, line.Number, run.At, tick, m_Alighted, m_Boarded);
                    RecordBoarding(line, run.At, tick, hour, late, m_Boarded, includeLeg: false);
                    line.LastDeparture[run.At] = tick;
                    Book.Line(line.Number).Departures[hour]++;
                }

                Point from = line.Round[run.At];
                fromLane = run.Lane >= 0 ? run.Lane : from.Lane;
                fromDistance = run.Lane >= 0 ? run.Distance : from.Distance;
                to = line.Round[(run.At + 1) % line.Round.Count];
                run.FromDepot = false;
            }

            m_HeldBack = false;
            int agent = fromLane >= 0 && to.Reachable ? AddLeg(line, run, fromLane, fromDistance, to, tick, out run.NextLane, out run.NextDistance, toIndex) : -1;
            if (agent < 0 && to.Reachable && ReverseHere(line) && !goingOn)
            {
                // A train that cannot go on forwards changes ends and leaves on the track the other way, from the same place.
                Point here = run.At < 0 ? line.Depot : line.Round[run.At];
                foreach ((int lane, float along) in here.Candidates)
                {
                    if (lane == fromLane) continue;
                    agent = AddLeg(line, run, lane, along, to, tick, out run.NextLane, out run.NextDistance, toIndex);
                    if (agent >= 0) break;
                }
            }

            if (agent < 0 && m_HeldBack)
            {
                // The way is clear but another train holds a block of it: wait where it stands and try again shortly.
                run.ReadyTick = tick + (ulong)BlockWaitTicks;
                return;
            }
            if (agent < 0)
            {
                // Skip the stop it cannot reach, so one bad stop does not stop the line; its riders are set down here.
                Stats.NoRoute++;
                run.ReadyTick = tick + (ulong)RetryTicks;
                run.ShortLeg = false;
                if (run.At >= 0)
                {
                    int skipped = (run.At + 1) % line.Round.Count;
                    SetDown(run, skipped, tick);
                    run.At = skipped;
                }
                else if (to.Reachable)
                {
                    run.At = 0;
                }

                return;
            }

            run.Agent = agent;
            m_ByAgent[agent] = (line, run);
            if (goingOn) return;
            run.LegStart = tick;
            Stats.Legs++;
        }

        /// <summary>A bus pulls in at a place of its round: people get off, then on, and it stands for the dwell.</summary>
        void Serve(Line line, Run run, int index, ulong tick, int hour)
        {
            m_Alighted.Clear();
            m_Boarded.Clear();
            StopCall call = Boarding.Serve(line.Type, run.Load, Queues, line.Number, index, tick, m_Alighted, m_Boarded);
            Stats.StopCalls++;
            foreach (Rider r in m_Alighted)
            {
                if (r.OnLastLeg)
                {
                    m_Finished.Add((r, true, tick));
                    Stats.RidersArrived++;
                }
                else
                {
                    r.LegIndex++;
                    Queues.Enqueue(r, tick);
                }
            }

            RecordBoarding(line, index, tick, hour, call, m_Boarded, includeLeg: true);
            run.ArrivedTick = tick;
            run.DwellSeconds = call.DwellSeconds;
            run.ReadyTick = tick + (ulong)math.ceil(call.DwellSeconds * SimConstants.TicksPerSecond);
            if (line.IsTerminus(index))
            {
                ulong layover = (ulong)line.Plan.LayoverSeconds * (ulong)SimConstants.TicksPerSecond;
                run.ReadyTick = math.max(run.ReadyTick, tick + layover);
            }
        }

        void RecordBoarding(Line line, int index, ulong tick, int hour, in StopCall call, List<Rider> boarded, bool includeLeg)
        {
            float wait = 0f;
            foreach (Rider r in boarded)
            {
                wait += (tick - r.WaitingSince) / (float)SimConstants.TicksPerSecond * r.Count;
            }

            float metres = includeLeg ? line.LegMetres[index] : 0f;
            Book.RecordCall(line.Number, hour, call, wait, line.Type.ComfortCapacity, line.Type.Capacity, metres);
        }

        /// <summary>The leg just run: learn how long it takes, and pay for it.</summary>
        void Account(Line line, Run run, ulong tick)
        {
            int index = run.At;
            if (index < 0 || index >= line.LegSeconds.Count)
            {
                return;
            }

            float seconds = (tick - run.LegStart) / (float)SimConstants.TicksPerSecond + run.DwellSeconds;
            line.LegSeconds[index] = line.LegSeconds[index] * 0.8f + seconds * 0.2f;
            TransitGraph.Line gl = Graph.LineById(line.Number);
            if (gl != null && index < gl.LegSeconds.Count)
            {
                gl.LegSeconds[index] = line.LegSeconds[index];
            }

            double km = line.LegMetres[index] / 1000.0 * TimeScale;
            double hours = seconds / 3600.0 * TimeScale;
            Book.Line(line.Number).VehicleKm += km;
            Book.Line(line.Number).VehicleHours += hours;

            // Running costs by the operator's terms; the fleet's fixed costs are a monthly line (TransportSystem).
            LineAccounts a = TransitAccounting.Settle(line.Operator, line.Type, new LineMonth { VehicleKm = km, VehicleHours = hours });
            m_OperatingCarry += a.OperatingCostCents;
            m_ConcessionCarry += a.ConcessionPaymentCents;
            Flush(ref m_OperatingCarry, OperatingCostLine);
            Flush(ref m_ConcessionCarry, ConcessionCostLine);
        }

        void Flush(ref double carry, string budgetLine)
        {
            long whole = (long)carry;
            if (whole >= 100)
            {
                m_Costs.Add((budgetLine, whole));
                carry -= whole;
            }
        }

        void SetDown(Run run, int index, ulong tick)
        {
            for (int i = 0; i < run.Load.Riders.Count; i++)
            {
                Rider r = run.Load.Riders[i];
                if (r.Leg.AlightAt == index)
                {
                    m_Finished.Add((r, false, tick));
                    Stats.RidersStranded++;
                    run.Load.Riders.RemoveAt(i--);
                }
            }
        }

        void Strand(List<Rider> riders, ulong tick)
        {
            foreach (Rider r in riders)
            {
                m_Finished.Add((r, false, tick));
                Stats.RidersStranded++;
                Book.Modes.GaveUp += Book.TripsPerRider; // the mode split counts real trips, not riders
            }
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>A loaded game's lines in motion, until the lines are built on the loaded traffic.</summary>
        sealed class SavedRuns
        {
            public byte[] Bytes;
            public int LastMinute;
            public double OperatingCarry, ConcessionCarry;
            public readonly int[] Stats = new int[8];
            public readonly List<Rider> Riders = new List<Rider>();
            public readonly List<(int line, int index, List<int> riders)> Queues = new List<(int, int, List<int>)>();
            public readonly List<(int rider, bool arrived, ulong tick)> Finished = new List<(int, bool, ulong)>();
            public readonly List<(string line, long cents)> Income = new List<(string, long)>();
            public readonly List<(string line, long cents)> Costs = new List<(string, long)>();
            public readonly List<SavedLine> Lines = new List<SavedLine>();
            public readonly List<(long block, int line, int run)> Blocks = new List<(long, int, int)>();
        }

        sealed class SavedLine
        {
            public int Number;
            public string Type;
            public readonly List<long> Round = new List<long>();
            public bool Powered;
            public int HeadwayNow, TimetableHeadway;
            public readonly List<float> LegSeconds = new List<float>();
            public readonly List<(int place, ulong tick)> LastDeparture = new List<(int, ulong)>();
            public readonly List<(Run run, bool offWire, long laneKey, long nextLaneKey)> Runs = new List<(Run, bool, long, long)>();
        }

        SavedRuns m_Saved;

        /// <summary>A lane with no road key (none, or not on this network).</summary>
        const long NoLaneKey = long.MinValue;

        long LaneKeyOf(int lane) => m_Sim != null && lane >= 0 && lane < m_Sim.Network.Lanes.Count ? m_Sim.Network.Lanes[lane].RoadId : NoLaneKey;

        /// <summary>
        /// Writes the lines in motion for a save (see <see cref="TransitRunsSaveSection"/>): every
        /// vehicle of every line, where it stands or which trip it is on, who is aboard and the
        /// track it holds; the people waiting at the stops; riders whose journey just ended; and
        /// the money and totals not yet booked. Returns the riders in the order they were
        /// written, so who they are can be written alongside.
        /// </summary>
        internal List<Rider> WriteState(System.IO.BinaryWriter w)
        {
            if (m_Saved != null)
            {
                // Read from a save and not yet put on the lines: exactly as read.
                w.Write(m_Saved.Bytes.Length);
                w.Write(m_Saved.Bytes);
                return m_Saved.Riders;
            }

            var riders = new List<Rider>();
            var index = new Dictionary<Rider, int>();
            int IndexOf(Rider r)
            {
                if (!index.TryGetValue(r, out int i))
                {
                    i = riders.Count;
                    index[r] = i;
                    riders.Add(r);
                }

                return i;
            }

            List<(int line, int index)> waiting = Queues.Occupied();
            foreach ((int line, int place) in waiting)
            {
                foreach (Rider r in Queues.Queue(line, place)) IndexOf(r);
            }

            foreach (Line line in m_Lines)
            {
                foreach (Run run in line.Runs)
                {
                    foreach (Rider r in run.Load.Riders) IndexOf(r);
                }
            }

            foreach ((Rider rider, bool _, ulong _) in m_Finished) IndexOf(rider);

            using var block = new System.IO.MemoryStream();
            using (var b = new System.IO.BinaryWriter(block, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                b.Write(m_LastMinute);
                b.Write(m_OperatingCarry);
                b.Write(m_ConcessionCarry);
                b.Write(Stats.StopCalls);
                b.Write(Stats.Legs);
                b.Write(Stats.NoRoute);
                b.Write(Stats.Lost);
                b.Write(Stats.RidersArrived);
                b.Write(Stats.RidersStranded);
                b.Write(Stats.NoPower);
                b.Write(Stats.BatteryLegs);

                b.Write(riders.Count);
                foreach (Rider r in riders) WriteRider(b, r);

                b.Write(waiting.Count);
                foreach ((int line, int place) in waiting)
                {
                    IReadOnlyList<Rider> queue = Queues.Queue(line, place);
                    b.Write(line);
                    b.Write(place);
                    b.Write(queue.Count);
                    foreach (Rider r in queue) b.Write(index[r]);
                }

                b.Write(m_Finished.Count);
                foreach ((Rider rider, bool arrived, ulong tick) f in m_Finished)
                {
                    b.Write(index[f.rider]);
                    b.Write(f.arrived);
                    b.Write(f.tick);
                }

                WriteMoney(b, m_Income);
                WriteMoney(b, m_Costs);

                var runPlace = new Dictionary<Run, (int line, int run)>();
                b.Write(m_Lines.Count);
                foreach (Line line in m_Lines)
                {
                    b.Write(line.Number);
                    b.Write(line.Type?.Id ?? "");
                    b.Write(line.Round.Count);
                    foreach (Point p in line.Round) b.Write(p.Key);
                    b.Write(line.Powered);
                    b.Write(line.HeadwayNow);
                    b.Write(line.TimetableHeadway);
                    b.Write(line.LegSeconds.Count);
                    foreach (float s in line.LegSeconds) b.Write(s);
                    var departures = new List<int>(line.LastDeparture.Keys);
                    departures.Sort();
                    b.Write(departures.Count);
                    foreach (int d in departures)
                    {
                        b.Write(d);
                        b.Write(line.LastDeparture[d]);
                    }

                    b.Write(line.Runs.Count);
                    for (int i = 0; i < line.Runs.Count; i++)
                    {
                        Run run = line.Runs[i];
                        runPlace[run] = (line.Number, i);
                        bool offWire = run.Agent >= 0 && line.OffWire != null && m_Sim != null && run.Agent < m_Sim.Agents.Count &&
                                       m_Sim.Agents[run.Agent].Profile == line.OffWire;
                        b.Write(run.Battery.RangeMetres);
                        b.Write(run.Battery.ChargeMetres);
                        b.Write(run.Agent);
                        b.Write(offWire);
                        b.Write(run.At);
                        b.Write(run.ReadyTick);
                        b.Write(run.ArrivedTick);
                        b.Write(run.LegStart);
                        b.Write(run.DwellSeconds);
                        b.Write(run.FromDepot);
                        b.Write(run.Lane);
                        b.Write(LaneKeyOf(run.Lane));
                        b.Write(run.Distance);
                        b.Write(run.NextLane);
                        b.Write(LaneKeyOf(run.NextLane));
                        b.Write(run.NextDistance);
                        b.Write(run.Load.Riders.Count);
                        foreach (Rider r in run.Load.Riders) b.Write(index[r]);
                        b.Write(run.Blocks.Count);
                        foreach (long held in run.Blocks) b.Write(held);
                    }
                }

                var blocks = new List<long>(m_Blocks.Keys);
                blocks.Sort();
                int known = 0;
                foreach (long held in blocks)
                {
                    if (runPlace.ContainsKey(m_Blocks[held])) known++;
                }

                b.Write(known);
                foreach (long held in blocks)
                {
                    if (runPlace.TryGetValue(m_Blocks[held], out (int line, int run) at))
                    {
                        b.Write(held);
                        b.Write(at.line);
                        b.Write(at.run);
                    }
                }

                // Single-track working (#204), last so saves from before it still read: per vehicle, in the order above.
                foreach (Line line in m_Lines)
                {
                    foreach (Run run in line.Runs)
                    {
                        b.Write(run.ShortLeg);
                        b.Write(run.WaitingSince);
                        b.Write(run.Onward.Count);
                        foreach (long on in run.Onward) b.Write(on);
                        b.Write(run.Wants.Count);
                        foreach (long want in run.Wants) b.Write(want);
                    }
                }
            }

            byte[] bytes = block.ToArray();
            w.Write(bytes.Length);
            w.Write(bytes);
            return riders;
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote and returns the riders in their saved order.
        /// They go on the lines now if the lines are built on traffic, else when they are
        /// (<see cref="Rebuild"/>, on the loaded traffic).
        /// </summary>
        internal List<Rider> ReadState(System.IO.BinaryReader r)
        {
            var s = new SavedRuns { Bytes = r.ReadBytes(r.ReadInt32()) };
            using (var block = new System.IO.MemoryStream(s.Bytes))
            using (var b = new System.IO.BinaryReader(block, System.Text.Encoding.UTF8))
            {
                s.LastMinute = b.ReadInt32();
                s.OperatingCarry = b.ReadDouble();
                s.ConcessionCarry = b.ReadDouble();
                for (int i = 0; i < s.Stats.Length; i++) s.Stats[i] = b.ReadInt32();
                int riders = b.ReadInt32();
                for (int i = 0; i < riders; i++) s.Riders.Add(ReadRider(b));
                int queues = b.ReadInt32();
                for (int i = 0; i < queues; i++)
                {
                    int line = b.ReadInt32();
                    int place = b.ReadInt32();
                    s.Queues.Add((line, place, ReadIndices(b)));
                }

                int finished = b.ReadInt32();
                for (int i = 0; i < finished; i++)
                {
                    int rider = b.ReadInt32();
                    bool arrived = b.ReadBoolean();
                    s.Finished.Add((rider, arrived, b.ReadUInt64()));
                }

                ReadMoney(b, s.Income);
                ReadMoney(b, s.Costs);
                int lines = b.ReadInt32();
                for (int i = 0; i < lines; i++)
                {
                    var line = new SavedLine { Number = b.ReadInt32(), Type = b.ReadString() };
                    int round = b.ReadInt32();
                    for (int k = 0; k < round; k++) line.Round.Add(b.ReadInt64());
                    line.Powered = b.ReadBoolean();
                    line.HeadwayNow = b.ReadInt32();
                    line.TimetableHeadway = b.ReadInt32();
                    int legs = b.ReadInt32();
                    for (int k = 0; k < legs; k++) line.LegSeconds.Add(b.ReadSingle());
                    int departures = b.ReadInt32();
                    for (int k = 0; k < departures; k++)
                    {
                        int at = b.ReadInt32();
                        line.LastDeparture.Add((at, b.ReadUInt64()));
                    }

                    int runs = b.ReadInt32();
                    for (int k = 0; k < runs; k++)
                    {
                        var run = new Run();
                        run.Battery.RangeMetres = b.ReadInt32();
                        run.Battery.ChargeMetres = b.ReadInt32();
                        run.Agent = b.ReadInt32();
                        bool offWire = b.ReadBoolean();
                        run.At = b.ReadInt32();
                        run.ReadyTick = b.ReadUInt64();
                        run.ArrivedTick = b.ReadUInt64();
                        run.LegStart = b.ReadUInt64();
                        run.DwellSeconds = b.ReadSingle();
                        run.FromDepot = b.ReadBoolean();
                        run.Lane = b.ReadInt32();
                        long laneKey = b.ReadInt64();
                        run.Distance = b.ReadSingle();
                        run.NextLane = b.ReadInt32();
                        long nextLaneKey = b.ReadInt64();
                        run.NextDistance = b.ReadSingle();
                        foreach (int rider in ReadIndices(b)) run.Load.Riders.Add(s.Riders[rider]);
                        int held = b.ReadInt32();
                        for (int h = 0; h < held; h++) run.Blocks.Add(b.ReadInt64());
                        line.Runs.Add((run, offWire, laneKey, nextLaneKey));
                    }

                    s.Lines.Add(line);
                }

                int blocks = b.ReadInt32();
                for (int i = 0; i < blocks; i++)
                {
                    long held = b.ReadInt64();
                    int line = b.ReadInt32();
                    s.Blocks.Add((held, line, b.ReadInt32()));
                }

                // Single-track working (#204); a save from before it has none.
                if (block.Position < block.Length)
                {
                    foreach (SavedLine line in s.Lines)
                    {
                        foreach ((Run run, bool _, long _, long _) in line.Runs)
                        {
                            run.ShortLeg = b.ReadBoolean();
                            run.WaitingSince = b.ReadUInt64();
                            int onward = b.ReadInt32();
                            for (int k = 0; k < onward; k++) run.Onward.Add(b.ReadInt64());
                            int wants = b.ReadInt32();
                            for (int k = 0; k < wants; k++) run.Wants.Add(b.ReadInt64());
                        }
                    }
                }
            }

            m_Saved = s;
            if (m_Sim != null)
            {
                ApplySaved();
            }

            return s.Riders;
        }

        /// <summary>
        /// Puts a loaded game's vehicles, riders and queues on the lines just built on the loaded
        /// traffic. A line that came back different (its stops or vehicles changed) starts afresh
        /// and its riders are set down, as when a line changes; so are riders of a vehicle the
        /// traffic no longer has, which waits and starts again.
        /// </summary>
        void ApplySaved()
        {
            SavedRuns s = m_Saved;
            m_Saved = null;
            ulong tick = m_Sim.Tick;
            m_OperatingCarry = s.OperatingCarry;
            m_ConcessionCarry = s.ConcessionCarry;
            Stats.StopCalls = s.Stats[0];
            Stats.Legs = s.Stats[1];
            Stats.NoRoute = s.Stats[2];
            Stats.Lost = s.Stats[3];
            Stats.RidersArrived = s.Stats[4];
            Stats.RidersStranded = s.Stats[5];
            Stats.NoPower = s.Stats[6];
            Stats.BatteryLegs = s.Stats[7];
            foreach ((int rider, bool arrived, ulong at) in s.Finished) m_Finished.Add((s.Riders[rider], arrived, at));
            m_Income.AddRange(s.Income);
            m_Costs.AddRange(s.Costs);

            // Lane numbers are the saved ones when the traffic came back on the very network; otherwise found by road key.
            Dictionary<long, int> laneByKey = null;
            int MapLane(int saved, long key, ref float distance)
            {
                if (m_Sim.LoadedExactly || saved < 0)
                {
                    return saved;
                }

                if (laneByKey == null)
                {
                    laneByKey = new Dictionary<long, int>();
                    foreach (Lane l in m_Sim.Network.Lanes) laneByKey.TryAdd(l.RoadId, l.Id);
                }

                if (key == NoLaneKey || !laneByKey.TryGetValue(key, out int lane))
                {
                    return -1;
                }

                distance = math.clamp(distance, 0f, m_Sim.Network.Lanes[lane].Length);
                return lane;
            }

            var kept = new Dictionary<int, Line>();
            foreach (SavedLine saved in s.Lines)
            {
                Line line = LineByNumber(saved.Number);
                bool same = line != null && line.Type != null && line.Type.Id == saved.Type && line.Round.Count == saved.Round.Count;
                for (int i = 0; same && i < saved.Round.Count; i++)
                {
                    same = line.Round[i].Key == saved.Round[i];
                }

                if (!same)
                {
                    foreach ((Run run, bool _, long _, long _) in saved.Runs) Strand(run.Load.Riders, tick);
                    continue;
                }

                kept[line.Number] = line;
                line.Powered = saved.Powered;
                line.HeadwayNow = saved.HeadwayNow;
                line.TimetableHeadway = saved.TimetableHeadway;
                for (int i = 0; i < saved.LegSeconds.Count && i < line.LegSeconds.Count; i++)
                {
                    line.LegSeconds[i] = saved.LegSeconds[i];
                }

                line.LastDeparture.Clear();
                foreach ((int place, ulong at) in saved.LastDeparture) line.LastDeparture[place] = at;
                for (int i = 0; i < saved.Runs.Count; i++)
                {
                    (Run run, bool offWire, long laneKey, long nextLaneKey) = saved.Runs[i];
                    if (i >= line.Runs.Count)
                    {
                        Strand(run.Load.Riders, tick);
                        continue;
                    }

                    float distance = run.Distance;
                    run.Lane = MapLane(run.Lane, laneKey, ref distance);
                    run.Distance = distance;
                    float next = run.NextDistance;
                    run.NextLane = MapLane(run.NextLane, nextLaneKey, ref next);
                    run.NextDistance = next;
                    if (run.At >= line.Round.Count)
                    {
                        run.At = -1;
                    }

                    if (run.Agent >= 0)
                    {
                        if (run.Agent < m_Sim.Agents.Count && !m_Sim.Agents[run.Agent].Finished)
                        {
                            // On its way: the traffic has the vehicle; it keeps to the line's lanes again.
                            m_ByAgent[run.Agent] = (line, run);
                            AgentProfile profile = offWire && line.OffWire != null ? line.OffWire : line.Profile;
                            m_Sim.Agents[run.Agent].Profile = profile;
                        }
                        else
                        {
                            Strand(run.Load.Riders, tick);
                            run.Load.Riders.Clear();
                            run.Blocks.Clear();
                            ForgetWay(run);
                            run.Agent = -1;
                            run.At = -1;
                            run.Lane = -1;
                            run.ReadyTick = tick + (ulong)RetryTicks;
                        }
                    }

                    line.Runs[i] = run;
                }
            }

            foreach ((long held, int number, int index) in s.Blocks)
            {
                if (kept.TryGetValue(number, out Line line) && index < line.Runs.Count && line.Runs[index].Blocks.Contains(held))
                {
                    m_Blocks[held] = line.Runs[index];
                }
            }

            foreach ((int number, int place, List<int> riders) in s.Queues)
            {
                foreach (int i in riders)
                {
                    Rider rider = s.Riders[i];
                    if (kept.ContainsKey(number))
                    {
                        Queues.Enqueue(rider, rider.WaitingSince);
                    }
                    else
                    {
                        Strand(new List<Rider> { rider }, tick);
                    }
                }
            }

            BuildGraph();
            m_LastMinute = s.LastMinute;
        }

        static void WriteRider(System.IO.BinaryWriter b, Rider r)
        {
            b.Write(r.TripId);
            b.Write(r.Count);
            b.Write(r.Legs.Count);
            foreach (TransitLeg leg in r.Legs)
            {
                b.Write(leg.Line);
                b.Write(leg.BoardAt);
                b.Write(leg.AlightAt);
            }

            b.Write(r.LegIndex);
            b.Write(r.WaitingSince);
            b.Write(r.StartTick);
            b.Write(r.EgressSeconds);
            b.Write(r.WaitTicks);
            b.Write(r.Denied);
            b.Write(r.FarePaidCents);
        }

        static Rider ReadRider(System.IO.BinaryReader b)
        {
            var r = new Rider { TripId = b.ReadUInt64(), Count = b.ReadInt32() };
            int legs = b.ReadInt32();
            for (int i = 0; i < legs; i++)
            {
                int line = b.ReadInt32();
                int board = b.ReadInt32();
                r.Legs.Add(new TransitLeg(line, board, b.ReadInt32()));
            }

            r.LegIndex = b.ReadInt32();
            r.WaitingSince = b.ReadUInt64();
            r.StartTick = b.ReadUInt64();
            r.EgressSeconds = b.ReadSingle();
            r.WaitTicks = b.ReadUInt64();
            r.Denied = b.ReadInt32();
            r.FarePaidCents = b.ReadInt64();
            return r;
        }

        static List<int> ReadIndices(System.IO.BinaryReader b)
        {
            int count = b.ReadInt32();
            var list = new List<int>(count);
            for (int i = 0; i < count; i++) list.Add(b.ReadInt32());
            return list;
        }

        static void WriteMoney(System.IO.BinaryWriter b, List<(string budgetLine, long cents)> money)
        {
            b.Write(money.Count);
            foreach ((string line, long cents) in money)
            {
                b.Write(line);
                b.Write(cents);
            }
        }

        static void ReadMoney(System.IO.BinaryReader b, List<(string line, long cents)> into)
        {
            int count = b.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string line = b.ReadString();
                into.Add((line, b.ReadInt64()));
            }
        }

        public void Clear()
        {
            m_Saved = null;
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            m_Sim = null;
            m_Lines.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            m_Blocks.Clear();
            m_Sections = new HashSet<long>();
            Queues.Clear();
            Graph = new TransitGraph();
        }
    }
}
