using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Traffic in saved games (see docs/SAVES.md): every agent with its route
    /// and where it is on it, the queues on lanes and turns, the room promised
    /// on lanes, who waits at which junction, the barriers that are down and
    /// the events still to come, so a loaded game goes on exactly as the saved
    /// one would have. Lane, turn and junction numbers are those of the
    /// network the traffic ran on; a loaded game rebuilds that network from
    /// the same roads, so they match. When they do not (the roads came back
    /// different), agents are put back by their lane's road key as after a
    /// road edit (<see cref="Rebuild"/>), and those whose lane has gone are dropped.
    /// </summary>
    public sealed partial class TrafficSim
    {
        /// <summary>True for traffic read back onto the very network it was saved on (every lane, turn and junction number is the saved one).</summary>
        public bool LoadedExactly { get; private set; }

        /// <summary>The shared profiles, saved by their place here; any other profile is saved by its values.</summary>
        static AgentProfile[] BuiltInProfiles => new[]
        {
            AgentProfile.Car, AgentProfile.Truck, AgentProfile.Bus, AgentProfile.Tram, AgentProfile.Train, AgentProfile.Bike, AgentProfile.Pedestrian,
            TrafficFreightCarrier.Van, TrafficFreightCarrier.Articulated,
        };

        /// <summary>Whether a profile is one of the shared ones (a line's own profile is not: its lanes come from the line).</summary>
        public static bool IsBuiltInProfile(AgentProfile profile) => Array.IndexOf(BuiltInProfiles, profile) >= 0;

        /// <summary>A hash of the network's lanes (road keys, ends, kinds), turns and junctions: equal when two networks number them alike.</summary>
        public static ulong Signature(TrafficNetwork network)
        {
            ulong h = 14695981039346656037UL;
            void Mix(long v)
            {
                for (int i = 0; i < 8; i++)
                {
                    h ^= (byte)(v >> (8 * i));
                    h *= 1099511628211UL;
                }
            }

            Mix(network.Lanes.Count);
            Mix(network.Turns.Count);
            Mix(network.Intersections.Count);
            foreach (Lane lane in network.Lanes)
            {
                Mix(lane.RoadId);
                Mix(lane.From);
                Mix(lane.To);
                Mix((long)lane.Kind);
            }

            foreach (Turn turn in network.Turns)
            {
                Mix(turn.FromLane);
                Mix(turn.ToLane);
                Mix(turn.Intersection);
            }

            return h;
        }

        /// <summary>Writes the whole state, in a fixed order, so the same traffic always gives the same bytes.</summary>
        public void WriteState(BinaryWriter w) => WriteState(w, StateVersion);

        /// <summary>
        /// Writes the state with the agents in the layout of <paramref name="agentLayout"/>: before
        /// version 5 every id in order, forgotten ones as finished cars, finished ones without their
        /// finish tick. Everything else is written as now, so a test cuts the newer tails off to make
        /// an older save. The game always writes <see cref="StateVersion"/>.
        /// </summary>
        public void WriteState(BinaryWriter w, int agentLayout)
        {
            w.Write(Signature(m_Network));
            w.Write(Tick);
            // The players' views (DetailMode.Views) follow the area when there are any, flagged in the mode's top bit:
            // older saves never set it, so the layout needs no new version.
            w.Write((byte)((byte)Detail | (Views.Count > 0 ? ViewsSavedFlag : 0)));
            w.Write(DetailArea.x);
            w.Write(DetailArea.y);
            w.Write(DetailArea.z);
            w.Write(DetailArea.w);
            if (Views.Count > 0)
            {
                Views.Write(w);
            }

            // A road edit rebuilds the traffic before the weather is read again, so the factors in force are part of the state.
            w.Write(WeatherSpeedFactor);
            w.Write(WeatherHeadwayFactor);
            WriteStats(w, Stats);
            w.Write(m_EventSequence);

            // Profiles, in the order agents first use them: a shared one by its place, any other by its
            // values (two with the same values are one, as a loaded game cannot tell them apart).
            AgentProfile[] builtIn = BuiltInProfiles;
            var entries = new List<(int shared, byte[] values)>();
            var byValues = new Dictionary<string, int>();
            var profileIndex = new Dictionary<AgentProfile, int>();
            foreach (TrafficAgent agent in m_Agents.KeptAgents())
            {
                if (profileIndex.ContainsKey(agent.Profile))
                {
                    continue;
                }

                int shared = Array.IndexOf(builtIn, agent.Profile);
                byte[] values = null;
                string key = "b" + shared;
                if (shared < 0)
                {
                    using var bytes = new MemoryStream();
                    using (var bw = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
                    {
                        WriteProfile(bw, agent.Profile, agentLayout);
                    }

                    values = bytes.ToArray();
                    key = "c" + Convert.ToBase64String(values);
                }

                if (!byValues.TryGetValue(key, out int index))
                {
                    index = entries.Count;
                    byValues[key] = index;
                    entries.Add((shared, values));
                }

                profileIndex[agent.Profile] = index;
            }

            // The old layout writes forgotten ids too, as finished cars.
            bool oldLayout = agentLayout < 5;
            if (oldLayout && m_Agents.Kept < m_Agents.Count && !profileIndex.ContainsKey(AgentProfile.Car))
            {
                int car = Array.IndexOf(builtIn, AgentProfile.Car);
                if (!byValues.TryGetValue("b" + car, out int index))
                {
                    index = entries.Count;
                    byValues["b" + car] = index;
                    entries.Add((car, null));
                }

                profileIndex[AgentProfile.Car] = index;
            }

            w.Write(entries.Count);
            foreach ((int shared, byte[] values) in entries)
            {
                w.Write(shared);
                if (shared < 0)
                {
                    w.Write(values);
                }
            }

            // Since version 5: the ids handed out, then only the agents kept (on their way, or
            // finished within the last hour: TrafficSim.Agents.cs), each with its id; finished ones
            // with the tick they finished.
            w.Write(m_Agents.Count);
            if (!oldLayout)
            {
                w.Write(m_Agents.Kept);
            }

            foreach (TrafficAgent a in oldLayout ? m_Agents : m_Agents.KeptAgents())
            {
                if (!oldLayout)
                {
                    w.Write(a.Id);
                }

                w.Write((byte)a.Mode);
                w.Write(profileIndex[a.Profile]);
                w.Write(a.Finished);
                w.Write(a.Arrived);
                w.Write(a.DepartTick);
                w.Write(a.SpawnTick);
                if (a.Finished)
                {
                    if (!oldLayout)
                    {
                        w.Write(a.FinishTick);
                    }

                    continue;
                }

                Route route = a.Route;
                w.Write(route.Steps.Count);
                foreach (RouteStep step in route.Steps)
                {
                    w.Write(step.Traversable);
                    w.Write(step.Forward);
                }

                w.Write(route.StartOffset);
                w.Write(route.EndOffset);
                w.Write(route.Seconds);
                w.Write(a.Step);
                w.Write(a.Distance);
                w.Write(a.Speed);
                w.Write(a.Ticked);
                w.Write(a.Spawned);
                w.Write(a.EndLane);
                w.Write(a.EndDistance);
                w.Write(a.RequestedTurn);
                w.Write(a.Granted);
                w.Write((byte)a.Waiting);
                w.Write(a.EnterTick);
                w.Write(a.EnterDistance);
                w.Write(a.FreeExitTick);
                w.Write(a.EventGeneration);
                w.Write(a.Queued);
                w.Write(a.RequestTick);
                w.Write(a.StoppedSince);
                w.Write(a.BlockedLane);
                w.Write(a.LastProgressTick);

                // Where it is and where it goes by road key, for a network that came back different.
                OnLane(a, out int lane, out float along);
                w.Write(m_Network.Lanes[lane].RoadId);
                w.Write(along);
                w.Write(m_Network.Lanes[lane].Length);
                w.Write(m_Network.Lanes[a.EndLane].RoadId);
                w.Write(m_Network.Lanes[a.EndLane].Length);
            }

            WriteIds(w, m_Active);
            WriteIds(w, m_Pending);

            int queues = 0;
            for (int t = 0; t < m_Queues.Length; t++)
            {
                if (m_Queues[t].Count > 0) queues++;
            }

            w.Write(queues);
            for (int t = 0; t < m_Queues.Length; t++)
            {
                if (m_Queues[t].Count > 0)
                {
                    w.Write(t);
                    WriteIds(w, m_Queues[t]);
                }
            }

            int reserved = 0;
            for (int l = 0; l < m_Reserved.Length; l++)
            {
                if (m_Reserved[l] != 0f) reserved++;
            }

            w.Write(reserved);
            for (int l = 0; l < m_Reserved.Length; l++)
            {
                if (m_Reserved[l] != 0f)
                {
                    w.Write(l);
                    w.Write(m_Reserved[l]);
                }
            }

            int users = 0;
            for (int t = 0; t < m_TurnUsers.Length; t++)
            {
                if (m_TurnUsers[t] != 0) users++;
            }

            w.Write(users);
            for (int t = 0; t < m_TurnUsers.Length; t++)
            {
                if (m_TurnUsers[t] != 0)
                {
                    w.Write(t);
                    w.Write(m_TurnUsers[t]);
                }
            }

            int waiting = 0;
            for (int j = 0; j < m_Waiting.Length; j++)
            {
                if (m_Waiting[j].Count > 0) waiting++;
            }

            w.Write(waiting);
            for (int j = 0; j < m_Waiting.Length; j++)
            {
                if (m_Waiting[j].Count > 0)
                {
                    w.Write(j);
                    WriteIds(w, m_Waiting[j]);
                }
            }

            WriteIds(w, new List<int>(m_BusyJunctions));
            var closed = new List<int>(m_ClosedCrossings);
            closed.Sort();
            WriteIds(w, closed);

            // Events still to come for agents they still concern, in the order they will run.
            var events = new List<(ulong key, long tie, int agent, int generation)>();
            foreach (var item in m_Events.Items)
            {
                TrafficAgent agent = m_Agents[item.value.agent];
                if (!agent.Finished && agent.EventGeneration == item.value.generation)
                {
                    events.Add((item.key, item.tie, item.value.agent, item.value.generation));
                }
            }

            events.Sort((a, b) => a.key != b.key ? a.key.CompareTo(b.key) : a.tie.CompareTo(b.tie));
            w.Write(events.Count);
            foreach ((ulong key, long tie, int agent, int generation) e in events)
            {
                w.Write(e.key);
                w.Write(e.tie);
                w.Write(e.agent);
                w.Write(e.generation);
            }

            // Since version 2 of the section: trips taken off in a gridlock and how often (those queued
            // to go again are pending, with the tick they go), and where gridlocks were lately.
            w.Write(Stats.GridlockRetries);
            int retried = 0;
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && a.GridlockRetries > 0) retried++;
            }

            w.Write(retried);
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && a.GridlockRetries > 0)
                {
                    w.Write(a.Id);
                    w.Write(a.GridlockRetries);
                }
            }

            Gridlocks.Write(w);

            // Since version 3: the measured lane speeds the route costs use, by lane and road key.
            Congestion.Write(w, l => m_Network.Lanes[l].RoadId);

            // Since version 4: lane changes made and given up, and each agent's last change (lane left, tick).
            w.Write(Stats.LaneChanges);
            w.Write(Stats.LaneChangeReroutes);
            int changed = 0;
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && a.LaneChangedFrom >= 0) changed++;
            }

            w.Write(changed);
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && a.LaneChangedFrom >= 0)
                {
                    w.Write(a.Id);
                    w.Write(a.LaneChangedFrom);
                    w.Write(a.LaneChangeTick);
                }
            }

            // Since version 6: traffic beyond the governed municipality (TrafficSim.Outside.cs): hand-overs
            // so far, which trips are out there or have been, and the summed counts by lane and road key.
            if (agentLayout >= 6)
            {
                WriteOutside(w);
            }

            // Since version 7 (issue #174): the cycling totals.
            if (agentLayout >= 7)
            {
                w.Write(Stats.BikesArrived);
                w.Write(Stats.BikeLaneMetres);
                w.Write(Stats.BikeMixedMetres);
            }

            // Since version 8 (issue #179): the congestion commuters expect, by lane and road key.
            if (agentLayout >= 8)
            {
                CommuteCongestion.Write(w, l => m_Network.Lanes[l].RoadId);
            }

            // Since version 10 (issue #182): vans and lorries standing in their lane to load at the kerb, by id, and until when.
            if (agentLayout >= 10)
            {
                var standing = new List<TrafficAgent>();
                foreach (TrafficAgent a in m_Agents.KeptAgents())
                {
                    if (a.Standing)
                    {
                        standing.Add(a);
                    }
                }

                w.Write(standing.Count);
                foreach (TrafficAgent a in standing)
                {
                    w.Write(a.Id);
                    w.Write(a.StandingUntil);
                }
            }

            // Since version 12 (issue #550): the day's copy of the expected congestion commute times route on, if taken yet.
            if (agentLayout >= 12)
            {
                w.Write(m_DailyCommute != null);
                m_DailyCommute?.Write(w, l => m_Network.Lanes[l].RoadId);
            }
        }

        /// <summary>The section version whose layout <see cref="WriteState"/> writes (see <see cref="TrafficSaveSection"/>).</summary>
        public const int StateVersion = 12;

        /// <summary>Top bit of the saved detail mode: the players' views (<see cref="Views"/>) follow the detail area.</summary>
        const byte ViewsSavedFlag = 0x80;

        /// <summary>Where an agent is, in lane coordinates (metres from the lane's start): inside a junction, at the start of the lane it turns into.</summary>
        void OnLane(TrafficAgent a, out int lane, out float along)
        {
            RouteStep at = a.Spawned ? a.CurrentStep : a.Route.Steps[0];
            if (m_Network.IsTurnTraversable(at.Traversable))
            {
                if (a.Step + 1 < a.Route.Steps.Count)
                {
                    RouteStep next = a.Route.Steps[a.Step + 1];
                    lane = next.Traversable;
                    along = next.Forward ? 0f : m_Network.Lanes[lane].Length;
                }
                else
                {
                    lane = m_Network.Turns[m_Network.TurnOf(at.Traversable)].ToLane;
                    along = 0f;
                }

                return;
            }

            lane = at.Traversable;
            float travelled = a.Spawned ? CurrentDistance(a) : a.Route.StartOffset;
            along = at.Forward ? travelled : m_Network.Lanes[lane].Length - travelled;
        }

        /// <summary>
        /// Traffic read back from <see cref="WriteState"/> onto <paramref name="network"/>, the
        /// network rebuilt from the loaded roads. Agents a line runs carry a copy of the line's
        /// profile without its lane rule; the line's service puts its own back.
        /// <paramref name="version"/> is the layout's: version 1 had no gridlock retries or spots
        /// (a trip of such a save that is taken off in a gridlock has all its retries ahead of it);
        /// before version 3 there were no measured lane speeds (routes start from free-flow costs);
        /// before version 4 no lane changes were kept (nobody has changed lately); before version 5
        /// every agent ever was saved, finished ones without their finish tick (those are forgotten
        /// on loading, TrafficSim.Agents.cs); before version 6 nobody was beyond the municipality and nothing was
        /// counted there (TrafficSim.Outside.cs); before version 7 nobody had cycled (the cycling totals start at nought); before version 8 there was no
        /// congestion commuters expect (it starts as the measured lane speeds, issue #179); before version 9 profiles had no
        /// vehicle class (lorries are told by length, issue #166); before version 10 nobody stood at the kerb to load (issue #182).
        /// </summary>
        public static TrafficSim ReadState(BinaryReader r, TrafficNetwork network, int version = StateVersion)
        {
            ulong signature = r.ReadUInt64();
            ulong tick = r.ReadUInt64();
            byte detailByte = r.ReadByte();
            var detail = (DetailMode)(detailByte & ~ViewsSavedFlag);
            var area = new float4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            DetailViews views = (detailByte & ViewsSavedFlag) != 0 ? DetailViews.Read(r) : null;
            float speedFactor = r.ReadSingle();
            float headwayFactor = r.ReadSingle();
            TrafficStats stats = ReadStats(r);
            long eventSequence = r.ReadInt64();

            AgentProfile[] builtIn = BuiltInProfiles;
            int profileCount = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 4, what: "the agent profiles");
            var profiles = new AgentProfile[profileCount];
            var shared = new bool[profileCount];
            for (int i = 0; i < profileCount; i++)
            {
                int index = r.ReadInt32();
                shared[i] = index >= 0 && index < builtIn.Length;
                profiles[i] = index >= 0 ? (index < builtIn.Length ? builtIn[index] : AgentProfile.Car) : ReadProfile(r, version);
            }

            // Version 5 saves the ids handed out and the agents kept, by id; older ones every agent
            // ever, in id order. Finished agents of those are not kept (no finish tick was saved).
            int idCount = r.ReadInt32();
            int agentCount = version >= 5 ? r.ReadInt32() : idCount;
            var agents = new List<TrafficAgent>(Math.Min(agentCount, 1 << 16));
            var byId = new Dictionary<int, TrafficAgent>();
            var places = new List<(long laneKey, float along, float length, long endKey, float endLength, bool shared)>();
            for (int i = 0; i < agentCount; i++)
            {
                int id = version >= 5 ? r.ReadInt32() : i;
                var a = new TrafficAgent { Id = id, Mode = (TravelMode)r.ReadByte() };
                int profile = r.ReadInt32();
                a.Profile = profiles[profile];
                var place = (laneKey: 0L, along: 0f, length: 0f, endKey: 0L, endLength: 0f, shared: shared[profile]);
                a.Finished = r.ReadBoolean();
                a.Arrived = r.ReadBoolean();
                a.DepartTick = r.ReadUInt64();
                a.SpawnTick = r.ReadUInt64();
                if (a.Finished)
                {
                    if (version >= 5)
                    {
                        a.FinishTick = r.ReadUInt64();
                        agents.Add(a);
                        byId[id] = a;
                        places.Add(place);
                    }

                    continue;
                }

                agents.Add(a);
                byId[id] = a;

                var route = new Route();
                int steps = r.ReadInt32();
                for (int s = 0; s < steps; s++)
                {
                    route.Steps.Add(new RouteStep(r.ReadInt32(), r.ReadBoolean()));
                }

                route.StartOffset = r.ReadSingle();
                route.EndOffset = r.ReadSingle();
                route.Seconds = r.ReadSingle();
                a.Route = route;
                a.Step = r.ReadInt32();
                a.Distance = r.ReadSingle();
                a.Speed = r.ReadSingle();
                a.Ticked = r.ReadBoolean();
                a.Spawned = r.ReadBoolean();
                a.EndLane = r.ReadInt32();
                a.EndDistance = r.ReadSingle();
                a.RequestedTurn = r.ReadInt32();
                a.Granted = r.ReadBoolean();
                a.Waiting = (WaitReason)r.ReadByte();
                a.EnterTick = r.ReadUInt64();
                a.EnterDistance = r.ReadSingle();
                a.FreeExitTick = r.ReadUInt64();
                a.EventGeneration = r.ReadInt32();
                a.Queued = r.ReadBoolean();
                a.RequestTick = r.ReadUInt64();
                a.StoppedSince = r.ReadUInt64();
                a.BlockedLane = r.ReadInt32();
                a.LastProgressTick = r.ReadUInt64();
                place.laneKey = r.ReadInt64();
                place.along = r.ReadSingle();
                place.length = r.ReadSingle();
                place.endKey = r.ReadInt64();
                place.endLength = r.ReadSingle();
                places.Add(place);
            }

            List<int> active = ReadIds(r);
            List<int> pending = ReadIds(r);
            var queues = new List<(int traversable, List<int> ids)>();
            int queueCount = r.ReadInt32();
            for (int i = 0; i < queueCount; i++)
            {
                queues.Add((r.ReadInt32(), ReadIds(r)));
            }

            var reserved = new List<(int lane, float metres)>();
            int reservedCount = r.ReadInt32();
            for (int i = 0; i < reservedCount; i++)
            {
                reserved.Add((r.ReadInt32(), r.ReadSingle()));
            }

            var users = new List<(int turn, int count)>();
            int userCount = r.ReadInt32();
            for (int i = 0; i < userCount; i++)
            {
                users.Add((r.ReadInt32(), r.ReadInt32()));
            }

            var waiting = new List<(int junction, List<int> ids)>();
            int waitingCount = r.ReadInt32();
            for (int i = 0; i < waitingCount; i++)
            {
                waiting.Add((r.ReadInt32(), ReadIds(r)));
            }

            List<int> busy = ReadIds(r);
            List<int> closed = ReadIds(r);
            var events = new List<(ulong key, long tie, int agent, int generation)>();
            int eventCount = r.ReadInt32();
            for (int i = 0; i < eventCount; i++)
            {
                events.Add((r.ReadUInt64(), r.ReadInt64(), r.ReadInt32(), r.ReadInt32()));
            }

            GridlockLog gridlocks = new GridlockLog();
            if (version >= 2)
            {
                stats.GridlockRetries = r.ReadInt32();
                int retried = r.ReadInt32();
                for (int i = 0; i < retried; i++)
                {
                    int id = r.ReadInt32();
                    int retries = r.ReadInt32();
                    if (byId.TryGetValue(id, out TrafficAgent retriedAgent))
                    {
                        retriedAgent.GridlockRetries = retries;
                    }
                }

                gridlocks = GridlockLog.Read(r);
            }

            LaneCongestion.Saved congestion = version >= 3 ? LaneCongestion.Read(r) : default;

            // Version 4: lane changes. Older saves start with nobody having changed lately.
            if (version >= 4)
            {
                stats.LaneChanges = r.ReadInt32();
                stats.LaneChangeReroutes = r.ReadInt32();
                int changed = r.ReadInt32();
                for (int i = 0; i < changed; i++)
                {
                    int id = r.ReadInt32();
                    int from = r.ReadInt32();
                    ulong at = r.ReadUInt64();
                    if (byId.TryGetValue(id, out TrafficAgent changedAgent) && from >= 0 && from < network.Lanes.Count)
                    {
                        changedAgent.LaneChangedFrom = from;
                        changedAgent.LaneChangeTick = at;
                    }
                }
            }

            // Version 6: traffic beyond the municipality. Older saves had none: nobody is out there, nothing is counted.
            OutsideFlows.Saved outside = version >= 6 ? ReadOutside(r, stats, byId) : default;

            // Version 7: the cycling totals. Older saves start them at nought.
            if (version >= 7)
            {
                stats.BikesArrived = r.ReadInt32();
                stats.BikeLaneMetres = r.ReadDouble();
                stats.BikeMixedMetres = r.ReadDouble();
            }

            // Version 8: the congestion commuters expect. Older saves start it from the measured lane speeds.
            LaneCongestion.Saved commuteCongestion = version >= 8 ? LaneCongestion.Read(r) : congestion;

            // Version 10: vans and lorries standing at the kerb to load (issue #182). Older saves had none standing.
            if (version >= 10)
            {
                int standing = r.ReadInt32();
                for (int i = 0; i < standing; i++)
                {
                    int id = r.ReadInt32();
                    ulong until = r.ReadUInt64();
                    if (byId.TryGetValue(id, out TrafficAgent standingAgent) && !standingAgent.Finished)
                    {
                        standingAgent.StandingUntil = until;
                    }
                }
            }

            // Version 12: the day's copy of the expected congestion (issue #550). Older saves take their first at the next day's fold.
            bool hasDaily = version >= 12 && r.ReadBoolean();
            LaneCongestion.Saved dailyCommute = hasDaily ? LaneCongestion.Read(r) : default;

            var sim = new TrafficSim(network) { Tick = tick, Stats = stats, Gridlocks = gridlocks };
            sim.SetWeather(speedFactor, headwayFactor);
            if (views != null)
            {
                sim.Views.CopyFrom(views);
            }

            sim.SetDetail(detail, area);

            // Measured speeds go back before any route is found: by lane number on the same roads, by road key otherwise.
            bool sameRoads = signature == Signature(network);
            var laneOfKey = new Dictionary<long, int>();
            if (!sameRoads)
            {
                foreach (Lane lane in network.Lanes)
                {
                    laneOfKey.TryAdd(lane.RoadId, lane.Id);
                }
            }

            sim.Congestion.Restore(congestion, sameRoads, key => laneOfKey.TryGetValue(key, out int l) ? l : -1);
            sim.CommuteCongestion.Restore(commuteCongestion, sameRoads, key => laneOfKey.TryGetValue(key, out int l) ? l : -1);
            if (hasDaily)
            {
                sim.m_DailyCommute = new LaneCongestion(network.Lanes.Count);
                sim.m_DailyCommute.Restore(dailyCommute, sameRoads, key => laneOfKey.TryGetValue(key, out int l) ? l : -1);
            }
            sim.m_OutsideFlows.Restore(outside, sameRoads, key => laneOfKey.TryGetValue(key, out int l) ? l : -1);
            if (signature == Signature(network))
            {
                sim.LoadedExactly = true;
                foreach (TrafficAgent agent in agents)
                {
                    sim.m_Agents.Put(agent);
                }

                sim.m_Agents.SetCount(idCount);
                sim.QueueFinishedKept();
                sim.m_Active.AddRange(active);
                sim.m_Pending.AddRange(pending);
                foreach ((int traversable, List<int> ids) in queues)
                {
                    sim.m_Queues[traversable].AddRange(ids);
                    sim.Renumber(traversable); // each vehicle's place (TrafficSim.Queues.cs)
                }
                foreach ((int lane, float metres) in reserved) sim.m_Reserved[lane] = metres;
                foreach ((int turn, int count) in users) sim.m_TurnUsers[turn] = count;
                foreach ((int junction, List<int> ids) in waiting) sim.m_Waiting[junction].AddRange(ids);
                sim.m_BusyJunctions.UnionWith(busy);
                sim.m_ClosedCrossings.UnionWith(closed);
                foreach ((ulong key, long tie, int agent, int generation) e in events) sim.m_Events.Push(e.key, e.tie, (e.agent, e.generation));
                sim.m_EventSequence = eventSequence;
                return sim;
            }

            // The roads came back different: put each agent back by its lane's road key and find it a new
            // route, as after a road edit. Agents of a line (their profile keeps to the line's lanes) and
            // those whose lane or destination has gone are dropped; junction requests start over.
            var byKey = new Dictionary<long, int>();
            foreach (Lane lane in network.Lanes)
            {
                byKey.TryAdd(lane.RoadId, lane.Id);
            }

            bool Map(long key, float along, float length, out int lane, out float distance)
            {
                distance = 0f;
                if (!byKey.TryGetValue(key, out lane))
                {
                    return false;
                }

                float now = network.Lanes[lane].Length;
                distance = length > 0f ? math.clamp(along / length * now, 0f, now) : 0f;
                return true;
            }

            for (int i = 0; i < agents.Count; i++)
            {
                TrafficAgent saved = agents[i];
                var agent = new TrafficAgent
                {
                    Id = saved.Id,
                    Mode = saved.Mode,
                    Profile = saved.Profile,
                    DepartTick = saved.DepartTick,
                    SpawnTick = saved.SpawnTick,
                    GridlockRetries = saved.GridlockRetries,
                    Beyond = saved.Beyond,
                    HandOvers = saved.HandOvers,
                    Finished = true,
                    Arrived = saved.Arrived,
                    FinishTick = saved.Finished ? saved.FinishTick : tick,
                    StandingUntil = saved.StandingUntil,
                };
                sim.m_Agents.Put(agent);
                if (saved.Finished)
                {
                    continue;
                }

                Route route = null;
                if (places[i].shared && Map(places[i].laneKey, places[i].along, places[i].length, out int startLane, out float startDist) &&
                    Map(places[i].endKey, saved.EndLane >= 0 ? saved.EndDistance : 0f, places[i].endLength, out int endLane, out float endDist))
                {
                    route = sim.m_Pathfinder.Find(saved.Mode, saved.Profile.MaxSpeed, startLane, startDist, endLane, endDist, null, saved.Profile.LaneFilter,
                        saved.Profile.ClassFor(saved.Mode), saved.Profile.RoadClassCost);
                    agent.EndLane = endLane;
                    agent.EndDistance = endDist;
                }

                if (route == null)
                {
                    sim.Stats.EditRemovals++;
                    continue;
                }

                agent.Finished = false;
                agent.Route = route;
                if (saved.Spawned)
                {
                    sim.Place(agent, saved.Speed);
                }
                else
                {
                    sim.m_Pending.Add(agent.Id);
                }
            }

            sim.m_Agents.SetCount(idCount);
            sim.QueueFinishedKept();
            return sim;
        }

        static void WriteIds(BinaryWriter w, List<int> ids)
        {
            w.Write(ids.Count);
            foreach (int id in ids)
            {
                w.Write(id);
            }
        }

        static List<int> ReadIds(BinaryReader r)
        {
            int count = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 4, what: "a list of ids");
            var ids = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                ids.Add(r.ReadInt32());
            }

            return ids;
        }

        static void WriteProfile(BinaryWriter w, AgentProfile p, int layout)
        {
            w.Write(p.Length);
            w.Write(p.MaxSpeed);
            w.Write(p.Accel);
            w.Write(p.Decel);
            w.Write(p.MinGap);
            w.Write(p.Headway);
            w.Write(p.AssetKey != null);
            if (p.AssetKey != null) w.Write(p.AssetKey);
            w.Write(p.Role != null);
            if (p.Role != null) w.Write(p.Role);
            w.Write(p.Cars);
            w.Write(p.EndCars);
            w.Write(p.MiddleAssetKey != null);
            if (p.MiddleAssetKey != null) w.Write(p.MiddleAssetKey);
            // Since version 9 (issue #166): the vehicle class (a lorry, a van), none to tell by length.
            if (layout >= 9) w.Write((byte)p.Class);
        }

        static AgentProfile ReadProfile(BinaryReader r, int version)
        {
            var p = new AgentProfile
            {
                Length = r.ReadSingle(),
                MaxSpeed = r.ReadSingle(),
                Accel = r.ReadSingle(),
                Decel = r.ReadSingle(),
                MinGap = r.ReadSingle(),
                Headway = r.ReadSingle(),
                AssetKey = r.ReadBoolean() ? r.ReadString() : null,
                Role = r.ReadBoolean() ? r.ReadString() : null,
                Cars = r.ReadInt32(),
                EndCars = r.ReadInt32(),
                MiddleAssetKey = r.ReadBoolean() ? r.ReadString() : null,
            };

            // Version 9 (issue #166): the vehicle class. Older saves tell lorries by length, as they did.
            if (version >= 9)
            {
                p.Class = (VehicleClasses)r.ReadByte();
            }

            return p;
        }

        static void WriteStats(BinaryWriter w, TrafficStats s)
        {
            w.Write(s.TripsAdded);
            w.Write(s.NoRoute);
            w.Write(s.Spawned);
            w.Write(s.Arrived);
            w.Write(s.Reroutes);
            w.Write(s.GridlockRemovals);
            w.Write(s.StuckRemovals);
            w.Write(s.FloodReroutes);
            w.Write(s.FloodRemovals);
            w.Write(s.EditRemovals);
            w.Write(s.GridlocksFound);
            w.Write(s.TripSeconds);
            w.Write(s.TollsPaid);
            w.Write(s.TollCents);
        }

        static TrafficStats ReadStats(BinaryReader r) => new TrafficStats
        {
            TripsAdded = r.ReadInt32(),
            NoRoute = r.ReadInt32(),
            Spawned = r.ReadInt32(),
            Arrived = r.ReadInt32(),
            Reroutes = r.ReadInt32(),
            GridlockRemovals = r.ReadInt32(),
            StuckRemovals = r.ReadInt32(),
            FloodReroutes = r.ReadInt32(),
            FloodRemovals = r.ReadInt32(),
            EditRemovals = r.ReadInt32(),
            GridlocksFound = r.ReadInt32(),
            TripSeconds = r.ReadDouble(),
            TollsPaid = r.ReadInt32(),
            TollCents = r.ReadInt64(),
        };
    }
}
