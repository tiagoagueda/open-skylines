using System.Collections.Generic;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Simulation.Traffic
{
    // Live congestion in route costs: lane speeds measured from the simulated
    // traffic at fixed ticks feed the pathfinder, and drivers facing a jam look
    // for another way at the next junction (docs/design/TRAFFIC.md, "Routes").
    public sealed partial class TrafficSim
    {
        /// <summary>Route searches drivers may make to get round jams in one tick; the rest keep their way until their next junction.</summary>
        public const int JamSearchesPerTick = 16;

        int m_JamSearchesLeft;

        /// <summary>
        /// Measured lane speeds the route costs use (<see cref="LaneCongestion"/>): measured
        /// every <see cref="LaneCongestion.IntervalTicks"/> ticks at the end of a step, saved
        /// with the traffic and carried across road edits.
        /// </summary>
        public LaneCongestion Congestion => m_Pathfinder.Congestion;

        LaneCongestion m_CommuteCongestion;

        /// <summary>
        /// The congestion commuters expect (<see cref="TypicalCongestion"/>, issue #179): a slow,
        /// traffic-weighted mean of the measured lane speeds, folded every
        /// <see cref="TypicalCongestion.FoldTicks"/> ticks. Commute times for the economy and mode
        /// choice route on it (TrafficTravelTimes); saved with the traffic (version 8) and carried across road edits.
        /// </summary>
        public LaneCongestion CommuteCongestion => m_CommuteCongestion ??= new LaneCongestion(m_Network.Lanes.Count);

        /// <summary>Drivers that took another way round a jam since this traffic was made or loaded (not saved; for tests and the console).</summary>
        public int JamReroutes { get; private set; }

        /// <summary>
        /// Measures every road vehicle's speed against the speed it could go on its lane
        /// (vehicles moved by events count as stopped when queued and free on a free run).
        /// </summary>
        void MeasureCongestion()
        {
            LaneCongestion congestion = m_Pathfinder.Congestion;
            congestion.Begin();
            foreach (int id in m_Active)
            {
                TrafficAgent agent = m_Agents[id];
                if (agent.Finished || !agent.Spawned || !Pathfinder.FeelsCongestion(agent.Mode))
                {
                    continue;
                }

                int trav = agent.CurrentStep.Traversable;
                if (m_Network.IsTurnTraversable(trav))
                {
                    continue;
                }

                float free = FreeSpeed(agent, trav);
                float speed = agent.Ticked ? agent.Speed : agent.Queued ? 0f : free;
                congestion.Add(trav, speed, free);

                // Speed against the limit, for the statistics (#590): never read by the traffic.
                float limit = m_Network.SpeedLimitOf(trav, agent.Mode, agent.Profile.IsHeavy(agent.Mode));
                Stats.SpeedShareSum += System.Math.Min(1f, speed / System.Math.Max(0.1f, limit));
                Stats.SpeedSamples++;
            }

            MeasureOutside(congestion); // the summed flows beyond the municipality: TrafficSim.Outside.cs
            congestion.End(Tick);
            if (TypicalCongestion.IsDue(Tick))
            {
                TypicalCongestion.Fold(CommuteCongestion, congestion);
            }

            if (TypicalCongestion.IsDailyDue(Tick))
            {
                TakeDailyCommuteCongestion();
            }
        }

        LaneCongestion m_DailyCommute;

        /// <summary>
        /// The congestion commuters expect as it was at the last daily copy (issue #550,
        /// <see cref="TypicalCongestion.IsDailyDue"/>), or <see cref="CommuteCongestion"/>
        /// itself before the first one. Commute times route on it, so their cache lasts a
        /// day of the movement clock. Saved with the traffic (version 12) and carried across road edits.
        /// </summary>
        public LaneCongestion DailyCommuteCongestion => m_DailyCommute ?? CommuteCongestion;

        /// <summary>Copies <see cref="CommuteCongestion"/> into <see cref="DailyCommuteCongestion"/> (once a day; tests).</summary>
        public void TakeDailyCommuteCongestion()
        {
            var copy = new LaneCongestion(m_Network.Lanes.Count);
            copy.CarryFrom(CommuteCongestion, l => l);
            m_DailyCommute = copy;
        }

        /// <summary>
        /// At the end of a lane, before asking for the next turn: if a lane still ahead on
        /// the route is slower than <see cref="LaneCongestion.RerouteBelow"/> of its free
        /// speed, the driver looks for another way from here and takes it when it is clearly
        /// quicker (<see cref="LaneCongestion.WorthRerouting"/>). Returns whether the agent
        /// should go on to ask for its (possibly new) next turn.
        /// </summary>
        bool AvoidJams(TrafficAgent agent)
        {
            if (m_JamSearchesLeft <= 0 || agent.OnLastStep || !Pathfinder.FeelsCongestion(agent.Mode))
            {
                return true;
            }

            LaneCongestion congestion = m_Pathfinder.Congestion;
            List<RouteStep> steps = agent.Route.Steps;
            bool jammed = false;
            for (int i = agent.Step + 1; i < steps.Count && !jammed; i++)
            {
                int trav = steps[i].Traversable;
                jammed = !m_Network.IsTurnTraversable(trav) && congestion.ShareOf(trav) < LaneCongestion.RerouteBelow;
            }

            if (!jammed)
            {
                return true;
            }

            m_JamSearchesLeft--;
            int lane = agent.CurrentStep.Traversable;
            float distance = CurrentDistance(agent);
            float along = agent.CurrentStep.Forward ? distance : m_Network.LengthOf(lane) - distance;
            Route route = m_Pathfinder.Find(agent.Mode, agent.Profile.MaxSpeed, lane, along, agent.EndLane, agent.EndDistance, null,
                agent.Profile.LaneFilter, agent.Profile.ClassFor(agent.Mode), agent.Profile.RoadClassCost);
            if (route == null || route.Steps[0].Traversable != lane || route.Steps[0].Forward != agent.CurrentStep.Forward)
            {
                return true;
            }

            float ahead = m_Pathfinder.SecondsAhead(agent.Mode, agent.Profile.MaxSpeed, agent.Route, agent.Step, distance, agent.Profile.ClassFor(agent.Mode));
            if (!LaneCongestion.WorthRerouting(ahead, route.Seconds))
            {
                return true;
            }

            agent.Route = route;
            agent.Step = 0;
            agent.Distance = distance;
            JamReroutes++;
            if (agent.OnLastStep)
            {
                // The destination is just ahead on this lane after all.
                agent.Distance = System.Math.Max(distance, Target(agent));
                ArriveOrStand(agent); // a van or lorry may stand at the kerb to load, as at any arrival (#542)
                return false;
            }

            return true;
        }
    }
}
