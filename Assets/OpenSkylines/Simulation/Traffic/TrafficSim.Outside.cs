using System;
using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    // Traffic beyond the governed municipality runs as summed flows, not agents
    // (issue #158; docs/design/TRAFFIC.md, "Beyond the municipality").
    public sealed partial class TrafficSim
    {
        readonly OutsideFlows m_OutsideFlows = new OutsideFlows();
        Func<float, float, byte> m_TerritoryAt;

        /// <summary>
        /// The summed flows on lanes outside the governed municipality, and which lanes
        /// those are (none until <see cref="SetTerritory"/>). Its counts are saved with
        /// the traffic and carried across road edits; read it for flows (the traffic map
        /// mode, a model of the neighbouring municipalities) or put a background flow on
        /// its lanes (<see cref="OutsideFlows.SetBackground"/>; set it again after each
        /// rebuild, the lane numbers change).
        /// </summary>
        public OutsideFlows Outside => m_OutsideFlows;

        /// <summary>The territory lookup in force (x, z in metres to a <c>TerritorySet</c> value), or null: everything governed.</summary>
        public Func<float, float, byte> TerritoryAt => m_TerritoryAt;

        /// <summary>
        /// Tells the traffic which municipality each place is in (the map's territory
        /// layer; null: everything is governed, as on maps without boundaries and in
        /// tests). Each lane takes the territory of its middle. Vehicles already on a lane
        /// keep going as agents; the next lane they enter decides. Call it from the
        /// simulation only (the traffic system, when the network or the territory
        /// changes), so every machine hands over at the same ticks.
        /// </summary>
        public void SetTerritory(Func<float, float, byte> territoryAt)
        {
            m_TerritoryAt = territoryAt;
            if (territoryAt == null)
            {
                m_OutsideFlows.SetLanes(null, null);
                return;
            }

            int lanes = m_Network.Lanes.Count;
            var territory = new byte[lanes];
            var capacity = new int[lanes];
            for (int l = 0; l < lanes; l++)
            {
                Lane lane = m_Network.Lanes[l];
                float3 mid = lane.Path.PointAt(lane.Length * 0.5f);
                territory[l] = territoryAt(mid.x, mid.z);
                capacity[l] = lane.Kind is LaneKind.Driving or LaneKind.Bus ? OutsideFlows.CapacityVph(lane.SpeedLimit) : 0;
            }

            m_OutsideFlows.SetLanes(territory, capacity);
        }

        /// <summary>
        /// Who is handed over beyond the municipality: road vehicles and people on foot.
        /// Trams and trains stay agents everywhere (they run to signals on their own
        /// track, and their services follow them block by block).
        /// </summary>
        static bool HandsOver(TravelMode mode) => mode is TravelMode.Car or TravelMode.Bus or TravelMode.Bike or TravelMode.Walk;

        /// <summary>
        /// Whether an agent entering <paramref name="traversable"/> leaves the agents for the summed flows: a lane
        /// outside the governed municipality. Not an emergency vehicle on an emergency run (#579,
        /// <see cref="IsEmergency"/>): it stays an agent on a neighbour's land, so it keeps its signal
        /// pre-emption and others give way to it there too.
        /// </summary>
        bool GoesBeyond(TrafficAgent agent, int traversable) =>
            m_OutsideFlows.AnyOutside && HandsOver(agent.Mode) && !m_Network.IsTurnTraversable(traversable) && m_OutsideFlows.IsOutside(traversable) &&
            !OnEmergencyRun(agent);

        /// <summary>Whether the services say an agent is on an emergency run now (saved state alone, so every machine agrees).</summary>
        bool OnEmergencyRun(TrafficAgent agent) => IsEmergency != null && agent.IsVehicle && IsEmergency(agent.Id);

        int LaneOfStep(List<RouteStep> steps, int step)
        {
            int trav = steps[step].Traversable;
            return m_Network.IsTurnTraversable(trav) ? -1 : trav;
        }

        /// <summary>
        /// Hands an agent that has just entered an outside lane (<see cref="Enter"/>) to the
        /// summed flows: it gives up the room it took there and leaves the agents; the
        /// stretch to the next governed lane (or to its destination) is driven at the
        /// lanes' free speeds slowed by their summed flows (<see cref="OutsideFlows.SlowdownOf"/>),
        /// and the vehicle is counted on each of them. It waits as a pending trip
        /// (<see cref="TrafficAgent.Beyond"/>) until then; <see cref="ComeBack"/> takes it from there.
        /// Its place in the active list goes at the end of the step (<see cref="Step"/>), as
        /// this can happen while the list is being walked.
        /// </summary>
        void HandOver(TrafficAgent agent)
        {
            int trav = agent.CurrentStep.Traversable;
            if (agent.IsVehicle)
            {
                m_Reserved[trav] = math.max(0f, m_Reserved[trav] - agent.Profile.Footprint);
            }

            List<RouteStep> steps = agent.Route.Steps;
            int resume = m_OutsideFlows.ResumeStep(steps.Count, agent.Step, s => LaneOfStep(steps, s));
            int end = resume < 0 ? steps.Count : resume;
            bool counted = Pathfinder.FeelsCongestion(agent.Mode);
            double seconds = 0;
            for (int s = agent.Step; s < end; s++)
            {
                int t = steps[s].Traversable;
                float to = s == steps.Count - 1 ? agent.Route.EndOffset : m_Network.LengthOf(t);
                float from = s == agent.Step ? agent.Distance : 0f;
                double run = math.max(0f, to - from) / FreeSpeed(agent, t);
                if (counted && !m_Network.IsTurnTraversable(t))
                {
                    run *= m_OutsideFlows.SlowdownOf(t);
                    m_OutsideFlows.Count(t, Tick);
                }

                seconds += run;
            }

            // The rest of the route, from where it was handed over.
            var rest = new Route { StartOffset = agent.Distance, EndOffset = agent.Route.EndOffset, Seconds = agent.Route.Seconds };
            rest.Steps.AddRange(steps.GetRange(agent.Step, steps.Count - agent.Step));
            agent.Route = rest;
            agent.Step = 0;
            agent.EventGeneration++; // any event of its free run no longer counts
            agent.Spawned = false;
            agent.Ticked = false;
            agent.Queued = false;
            agent.Granted = false;
            agent.RequestedTurn = -1;
            agent.Waiting = WaitReason.None;
            agent.LaneChangedFrom = -1;
            agent.Beyond = true;
            agent.HandOvers++;
            agent.DepartTick = Tick + (ulong)math.max(1, (int)math.ceil(seconds / Dt));
            m_Pending.Add(agent.Id);
            Stats.HandedOut++;
        }

        /// <summary>
        /// A trip driven beyond the municipality whose time there is up: it comes back as
        /// an agent at the first governed lane of its route (at that lane's start, when
        /// there is room, like any trip setting off), or, when its trip ends outside, it
        /// arrives. Returns false when it arrived.
        /// </summary>
        bool ComeBack(TrafficAgent agent)
        {
            List<RouteStep> steps = agent.Route.Steps;
            int resume = m_OutsideFlows.ResumeStep(steps.Count, 0, s => LaneOfStep(steps, s));
            agent.Beyond = false;
            if (resume < 0)
            {
                agent.Step = steps.Count - 1;
                agent.Distance = agent.Route.EndOffset;
                agent.Speed = 0f;
                agent.Arrived = true;
                Finish(agent);
                Stats.Arrived++;
                Stats.ArrivedBeyond++;
                Stats.TripSeconds += (Tick - agent.SpawnTick) * (double)Dt;
                return false;
            }

            var back = new Route { StartOffset = 0f, EndOffset = agent.Route.EndOffset, Seconds = agent.Route.Seconds };
            back.Steps.AddRange(steps.GetRange(resume, steps.Count - resume));
            agent.Route = back;
            agent.Step = 0;
            agent.Distance = 0f;
            Stats.HandedIn++;
            return true;
        }

        /// <summary>Route costs see the summed flows: each outside lane with traffic counts as one measure at its share of free speed.</summary>
        void MeasureOutside(LaneCongestion congestion)
        {
            if (!m_OutsideFlows.AnyOutside)
            {
                return;
            }

            foreach (int lane in m_OutsideFlows.CountedLanes)
            {
                if (m_OutsideFlows.IsOutside(lane))
                {
                    congestion.Add(lane, m_OutsideFlows.ShareOf(lane), 1f);
                }
            }

            foreach (int lane in m_OutsideFlows.BackgroundLanes)
            {
                if (m_OutsideFlows.IsOutside(lane) && m_OutsideFlows.CountedOn(lane) == 0)
                {
                    congestion.Add(lane, m_OutsideFlows.ShareOf(lane), 1f);
                }
            }
        }

        /// <summary>Version 6 of the saved state: hand-overs, the agents' part in them, and the summed counts by lane and road key.</summary>
        void WriteOutside(System.IO.BinaryWriter w)
        {
            w.Write(Stats.HandedOut);
            w.Write(Stats.HandedIn);
            w.Write(Stats.ArrivedBeyond);
            int marked = 0;
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && (a.Beyond || a.HandOvers > 0)) marked++;
            }

            w.Write(marked);
            foreach (TrafficAgent a in m_Agents.KeptAgents())
            {
                if (!a.Finished && (a.Beyond || a.HandOvers > 0))
                {
                    w.Write(a.Id);
                    w.Write(a.HandOvers);
                    w.Write(a.Beyond);
                }
            }

            m_OutsideFlows.Write(w, l => m_Network.Lanes[l].RoadId);
        }

        /// <summary>Reads what <see cref="WriteOutside"/> wrote: the counts go to the stats and the agents now; the flows are returned for the traffic made later.</summary>
        static OutsideFlows.Saved ReadOutside(System.IO.BinaryReader r, TrafficStats stats, Dictionary<int, TrafficAgent> byId)
        {
            stats.HandedOut = r.ReadInt32();
            stats.HandedIn = r.ReadInt32();
            stats.ArrivedBeyond = r.ReadInt32();
            int marked = r.ReadInt32();
            for (int i = 0; i < marked; i++)
            {
                int id = r.ReadInt32();
                int handOvers = r.ReadInt32();
                bool beyond = r.ReadBoolean();
                if (byId.TryGetValue(id, out TrafficAgent agent))
                {
                    agent.HandOvers = handOvers;
                    agent.Beyond = beyond;
                }
            }

            return OutsideFlows.Read(r);
        }
    }
}
