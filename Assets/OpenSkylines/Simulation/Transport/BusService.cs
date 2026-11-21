using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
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

        /// <summary>Riders who reached their last stop, and riders who gave up or were stranded.</summary>
        public int RidersArrived;
        public int RidersStranded;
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
            /// <summary>The bus on the road, or -1 while it waits at a stop or the depot.</summary>
            public int Agent = -1;

            /// <summary>The place in the round it is at or last left, or -1 at the depot.</summary>
            public int At = -1;

            /// <summary>Movement-clock tick it may leave.</summary>
            public ulong ReadyTick;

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
        }

        public sealed class Line
        {
            public int Number;
            public TransitLine Def;
            public TransitVehicleType Type;

            /// <summary>How its buses drive and look in traffic: the vehicle type's length, acceleration and model.</summary>
            public AgentProfile Profile = AgentProfile.Bus;
            public TransitOperator Operator;
            public Point Depot;

            /// <summary>Where the stops of a round are on the network, in order.</summary>
            public readonly List<Point> Round = new List<Point>();

            /// <summary>Metres and expected seconds (running plus dwell) from each place of the round to the next.</summary>
            public readonly List<float> LegMetres = new List<float>();
            public readonly List<float> LegSeconds = new List<float>();

            public List<int> Termini;
            public readonly List<Run> Runs = new List<Run>();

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
            var old = new Dictionary<int, Line>();
            foreach (Line l in m_Lines)
            {
                old[l.Number] = l;
            }

            m_Sim = sim;
            m_Lines.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            m_LastMinute = -1;
            var kept = new HashSet<int>();
            if (sim != null)
            {
                var locator = new LaneLocator(sim.Network);
                foreach (BusLineInput input in inputs)
                {
                    Line line = Build(locator, input);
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
                        Run run = same && i < before.Runs.Count ? before.Runs[i] : new Run { ReadyTick = tick + (ulong)(i * 10 * SimConstants.TicksPerSecond) };

                        // Lane numbers belong to the old network: find the stops' lanes again.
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
                            }
                        }

                        if (run.At >= line.Round.Count)
                        {
                            run.At = -1;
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
        }

        static bool SameRound(Line a, Line b)
        {
            if (a.Round.Count != b.Round.Count)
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

        static Line Build(LaneLocator locator, BusLineInput input)
        {
            var def = new TransitLine
            {
                Id = input.Number,
                Label = input.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Mode = TransitMode.Bus,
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
                Profile = ProfileOf(type),
                Operator = TransitRules.Current.Operator(input.Operator) ?? TransitRules.Current.DefaultOperatorFor(TransitMode.Bus),
                Depot = Locate(locator, input.Depot.key, input.Depot.gate, DepotReach),
                Termini = def.TerminusIndices(),
            };

            List<long> round = def.RoundStops();
            foreach (long key in round)
            {
                line.Round.Add(Locate(locator, key, positions[key], StopReach));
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

        static readonly Dictionary<TransitVehicleType, AgentProfile> s_Profiles = new Dictionary<TransitVehicleType, AgentProfile>();

        /// <summary>
        /// The traffic profile of a vehicle type: the shared bus profile with
        /// the type's length, acceleration and model (one object per type, so
        /// presentation can group them). Top speed stays the town bus speed.
        /// </summary>
        public static AgentProfile ProfileOf(TransitVehicleType type)
        {
            if (type == null)
            {
                return AgentProfile.Bus;
            }

            if (!s_Profiles.TryGetValue(type, out AgentProfile p))
            {
                AgentProfile bus = AgentProfile.Bus;
                p = new AgentProfile
                {
                    Length = type.LengthMetres > 0 ? type.LengthMetres : bus.Length,
                    MaxSpeed = math.min(bus.MaxSpeed, type.MaxSpeedKmh > 0 ? type.MaxSpeedKmh / 3.6f : bus.MaxSpeed),
                    Accel = type.AccelerationMs2 > 0 ? math.min(type.AccelerationMs2, 1.5f) : bus.Accel,
                    Decel = bus.Decel,
                    MinGap = bus.MinGap,
                    Headway = bus.Headway,
                    Model = type.AssetId,
                    Role = type.Mode == TransitMode.Trolleybus ? "trolleybus" : type.Mode == TransitMode.Coach ? "coach" : "bus",
                };
                s_Profiles[type] = p;
            }

            return p;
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

        static Point Locate(LaneLocator locator, long key, float2 at, float reach)
        {
            var p = new Point { Key = key, Position = at, Lane = -1, Candidates = new List<(int, float)>() };
            List<(int lane, float along, float away)> near = locator.Nearby(at, TravelMode.Bus, reach);
            near.Sort((a, b) => a.away != b.away ? a.away.CompareTo(b.away) : a.lane.CompareTo(b.lane));
            for (int i = 0; i < near.Count && p.Candidates.Count < 4; i++)
            {
                p.Candidates.Add((near[i].lane, near[i].along));
            }

            if (p.Candidates.Count > 0)
            {
                p.Lane = p.Candidates[0].lane;
                p.Distance = p.Candidates[0].along;
            }

            return p;
        }

        /// <summary>Adds the bus trip to whichever lane at the next stop it reaches soonest (the near side of the street, usually). -1 when none.</summary>
        int AddLeg(AgentProfile profile, int fromLane, float fromDistance, Point to, ulong tick, out int endLane, out float endDistance)
        {
            endLane = -1;
            endDistance = 0f;
            float best = float.PositiveInfinity;
            foreach ((int lane, float along) in to.Candidates)
            {
                Route route = m_Sim.Pathfinder.Find(TravelMode.Bus, profile.MaxSpeed, fromLane, fromDistance, lane, along);
                if (route != null && route.Seconds < best)
                {
                    best = route.Seconds;
                    endLane = lane;
                    endDistance = along;
                }
            }

            return endLane < 0 ? -1 : m_Sim.AddTrip(TravelMode.Bus, fromLane, fromDistance, endLane, endDistance, tick, profile);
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
                if (arrived)
                {
                    int next = run.FromDepot ? 0 : (run.At + 1) % line.Round.Count;
                    if (!run.FromDepot)
                    {
                        Account(line, run, tick);
                    }

                    run.FromDepot = false;
                    run.At = next;
                    run.Lane = run.NextLane;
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
                    Stats.Lost++;
                }
            }

            m_Ended.Clear();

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
            Point to;
            int fromLane;
            float fromDistance;
            if (run.At < 0)
            {
                fromLane = line.Depot.Lane;
                fromDistance = line.Depot.Distance;
                to = line.Round[0];
                run.FromDepot = true;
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

            int agent = fromLane >= 0 && to.Reachable ? AddLeg(line.Profile, fromLane, fromDistance, to, tick, out run.NextLane, out run.NextDistance) : -1;
            if (agent < 0)
            {
                // Skip the stop it cannot reach, so one bad stop does not stop the line; its riders are set down here.
                Stats.NoRoute++;
                run.ReadyTick = tick + (ulong)RetryTicks;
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
            run.LegStart = tick;
            m_ByAgent[agent] = (line, run);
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
                Book.Modes.GaveUp += 1;
            }
        }

        public void Clear()
        {
            if (m_Sim != null)
            {
                m_Sim.TripEnded -= OnTripEnded;
            }

            m_Sim = null;
            m_Lines.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            Queues.Clear();
            Graph = new TransitGraph();
        }
    }
}
