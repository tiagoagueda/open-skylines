using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Road incidents (issue #580, docs/design/DISASTERS.md "Road incidents";
    /// the model is <see cref="RoadIncidentRules"/>). Once a second of the
    /// movement clock, while <see cref="IncidentsOn"/>:
    /// <list type="bullet">
    /// <item><b>Crashes.</b> Each lane with cars on it (cars, vans, lorries) is
    /// drawn once, keyed by (<see cref="Seed"/>, the stream, the tick, the
    /// lane): its moving vehicles' expected incidents in the second, more on
    /// snow, ice or ash (the lane's snow loss counts the ash), in bad weather
    /// and at speed. The vehicle hit is picked by its share, in the lane's
    /// order; how bad by its speed.</item>
    /// <item><b>Stalls in flood water.</b> A car or bus on a lane under water
    /// too deep for it (<see cref="TrafficNetwork.IsFloodedFor"/>) stops there.</item>
    /// </list>
    /// A stopped vehicle stands where it stopped (moved every tick, at
    /// nought): those behind queue at it or change lanes round it, and those
    /// coming slow on the lane's measured speeds. A crash with nobody hurt
    /// drives on after <see cref="RoadIncidentRules.ClearMinutes"/>; any other
    /// is towed away (its trip given up), a stall
    /// <see cref="RoadIncidentRules.TowMinutes"/> after the water falls below
    /// what it could drive through. The people are drawn by the traffic
    /// system (TrafficSystem.Incidents.cs). Saved by <see cref="RoadIncidentsSaveSection"/>.
    /// </summary>
    public sealed partial class TrafficSim
    {
        RoadIncidentLog m_Incidents = new RoadIncidentLog();
        readonly List<double> m_IncidentShares = new List<double>();
        readonly List<int> m_IncidentCandidates = new List<int>();

        /// <summary>Whether crashes and flood stalls happen (the game turns them on; off for a bare simulation, so tests run as before).</summary>
        public bool IncidentsOn { get; set; }

        /// <summary>The world seed the incidents' draws are keyed by; set by the traffic system before each step.</summary>
        public uint Seed { get; set; }

        /// <summary>The vehicles stopped by incidents now, and the totals.</summary>
        public RoadIncidentLog Incidents => m_Incidents;

        /// <summary>Whether an agent is stopped in its lane by an incident.</summary>
        public bool IsStoppedByIncident(TrafficAgent agent) => m_Incidents.Count > 0 && m_Incidents.Has(agent.Id);

        /// <summary>A loaded game's incidents (<see cref="RoadIncidentsSaveSection"/>): those whose vehicle is no longer on the road are dropped.</summary>
        public void RestoreIncidents(RoadIncidentLog log)
        {
            m_Incidents = log ?? new RoadIncidentLog();
            foreach (int id in m_Incidents.Agents())
            {
                if (id < 0 || id >= m_Agents.Count || m_Agents[id].Finished || !m_Agents[id].Spawned)
                {
                    m_Incidents.End(id);
                }
            }
        }

        /// <summary>After a road edit (<see cref="Rebuild"/>): the incidents of vehicles put back on the new lanes go on, held where they were put.</summary>
        void CarryIncidentsFrom(TrafficSim old)
        {
            IncidentsOn = old.IncidentsOn;
            Seed = old.Seed;
            m_Incidents = old.m_Incidents;
            foreach (int id in m_Incidents.Agents())
            {
                TrafficAgent agent = id >= 0 && id < m_Agents.Count ? m_Agents[id] : null;
                if (agent == null || agent.Finished || !agent.Spawned || m_Network.IsTurnTraversable(agent.CurrentStep.Traversable))
                {
                    m_Incidents.End(id);
                    continue;
                }

                HoldStill(agent);
            }
        }

        /// <summary>The once-a-second incidents step (before anyone moves): incidents cleared, then new ones.</summary>
        void StepIncidents()
        {
            if (m_Incidents.Count > 0)
            {
                // Every tick: one the detail mode put on a free run since (SetDetail) is held again where it stands.
                foreach (RoadIncident i in m_Incidents.All)
                {
                    TrafficAgent stopped = i.Agent >= 0 && i.Agent < m_Agents.Count ? m_Agents[i.Agent] : null;
                    if (stopped != null && !stopped.Ticked && stopped.Spawned && !stopped.Finished)
                    {
                        HoldStill(stopped);
                    }
                }
            }

            if (Tick % (ulong)SimConstants.TicksPerSecond != 0)
            {
                return;
            }

            if (m_Incidents.Count > 0)
            {
                ClearIncidents();
            }

            if (!IncidentsOn)
            {
                return;
            }

            int lanes = m_Network.Lanes.Count;
            bool wet = m_Network.WetLanes > 0;
            for (int lane = 0; lane < lanes; lane++)
            {
                List<int> queue = m_Queues[lane];
                if (queue.Count == 0)
                {
                    continue;
                }

                if (wet && m_Network.WaterOn(lane) > 0)
                {
                    StallInWater(lane, queue);
                }

                MaybeCrash(lane, queue);
            }
        }

        /// <summary>Every car or bus on a lane under water too deep for it stops where it is.</summary>
        void StallInWater(int lane, List<int> queue)
        {
            m_IncidentCandidates.Clear();
            foreach (int id in queue)
            {
                TrafficAgent agent = m_Agents[id];
                if ((agent.Mode == TravelMode.Car || agent.Mode == TravelMode.Bus) && !agent.Finished && agent.Spawned && !agent.Standing && !m_Incidents.Has(id) &&
                    m_Network.IsFloodedFor(lane, agent.Mode))
                {
                    m_IncidentCandidates.Add(id);
                }
            }

            int water = m_Network.WaterOn(lane);
            foreach (int id in m_IncidentCandidates)
            {
                Stop(m_Agents[id], RoadIncidentKind.FloodStall, RoadIncidentSeverity.DamageOnly, ulong.MaxValue, water);
            }
        }

        /// <summary>One lane's draw for a crash this second.</summary>
        void MaybeCrash(int lane, List<int> queue)
        {
            m_IncidentShares.Clear();
            double expected = 0;
            int loss = m_Network.SnowLossOn(lane);
            foreach (int id in queue)
            {
                TrafficAgent agent = m_Agents[id];
                double e = agent.Mode == TravelMode.Car && !agent.Finished && agent.Spawned && !agent.Standing && !m_Incidents.Has(id)
                    ? RoadIncidentRules.Expected(agent.CurrentSpeed, loss, WeatherSpeedFactor, 1.0)
                    : 0;
                m_IncidentShares.Add(e);
                expected += e;
            }

            if (!RoadIncidentRules.Strikes(Seed, Tick, lane, expected, out double pick, out double severityDraw))
            {
                return;
            }

            int at = RoadIncidentRules.Pick(m_IncidentShares, pick);
            if (at < 0)
            {
                return;
            }

            TrafficAgent hit = m_Agents[queue[at]];
            RoadIncidentSeverity severity = RoadIncidentRules.SeverityOf(hit.CurrentSpeed, severityDraw);
            Stop(hit, RoadIncidentKind.Crash, severity, Tick + RoadIncidentRules.Ticks(RoadIncidentRules.ClearMinutes(severity)), 0);
        }

        /// <summary>A vehicle stops in its lane: its junction request is given up and it stands where it is.</summary>
        void Stop(TrafficAgent agent, RoadIncidentKind kind, RoadIncidentSeverity severity, ulong clearTick, int waterMm)
        {
            GetPose(agent, out float3 position, out _);
            if (m_Incidents.Begin(agent.Id, kind, severity, Tick, clearTick, position.x, position.z, waterMm) == null)
            {
                return;
            }

            CancelRequest(agent);
            HoldStill(agent);
        }

        /// <summary>Moved every tick from where it is now, at a standstill (a vehicle on its free run is caught where it has got to).</summary>
        void HoldStill(TrafficAgent agent)
        {
            if (!agent.Ticked)
            {
                agent.Distance = CurrentDistance(agent);
                agent.Ticked = true;
                agent.EventGeneration++; // its free run's end is called off
                agent.Queued = false;
            }

            agent.Speed = 0f;
            agent.LastProgressTick = Tick;
        }

        /// <summary>In <see cref="MoveOne"/>: a vehicle stopped by an incident stays put (and is not stuck). Whether it was one.</summary>
        bool HoldIfStopped(TrafficAgent agent)
        {
            if (!m_Incidents.Has(agent.Id))
            {
                return false;
            }

            agent.Speed = 0f;
            agent.LastProgressTick = Tick;
            return true;
        }

        void ClearIncidents()
        {
            foreach (int id in m_Incidents.Agents())
            {
                RoadIncident incident = m_Incidents.Of(id);
                TrafficAgent agent = id >= 0 && id < m_Agents.Count ? m_Agents[id] : null;
                if (agent == null || agent.Finished || !agent.Spawned)
                {
                    m_Incidents.End(id); // taken off some other way (a gridlock, a bulldozed road)
                    continue;
                }

                if (!agent.Ticked)
                {
                    HoldStill(agent); // put back by road key after a load on other lanes
                }

                if (incident.Kind == RoadIncidentKind.FloodStall)
                {
                    int water = m_Network.WaterOnTraversable(agent.CurrentStep.Traversable);
                    incident.WaterMm = water;
                    if (incident.ClearTick == ulong.MaxValue && StreetFlooding.Passable(TrafficNetwork.WaderOf(agent.Mode), water))
                    {
                        incident.ClearTick = Tick + RoadIncidentRules.Ticks(RoadIncidentRules.TowMinutes);
                    }
                }

                if (Tick < incident.ClearTick)
                {
                    continue;
                }

                m_Incidents.End(id);
                if (incident.DrivesOn)
                {
                    agent.LastProgressTick = Tick;
                    continue;
                }

                m_Incidents.TowedAway++;
                Remove(agent);
            }
        }
    }
}
