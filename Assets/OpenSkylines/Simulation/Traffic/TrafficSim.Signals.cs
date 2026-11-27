using System.Collections.Generic;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Simulation.Traffic
{
    // Actuated and adaptive signals (issue #162; docs/design/TRAFFIC.md, "Junctions"):
    // the detectors, and the running state of every junction whose plan is not fixed time.
    public sealed partial class TrafficSim
    {
        /// <summary>A vehicle this close to the line, heading for one of a stage's movements, calls for that stage (actuated signals).</summary>
        public const float DetectorMetres = 40f;

        readonly SignalControl m_SignalControl = new SignalControl();

        /// <summary>Junctions with actuated or adaptive plans, in id order, worked out again when the network's controls change.</summary>
        readonly List<Detectors> m_Controlled = new List<Detectors>();
        uint m_ControlledRevision = uint.MaxValue;

        sealed class Detectors
        {
            public int Junction;
            public SignalPlan Plan;
            public SignalTiming Timing;

            /// <summary>Vehicle lanes into the junction.</summary>
            public int[] Lanes;

            /// <summary>Per stage, who wants it now.</summary>
            public int[] Demand;
        }

        /// <summary>The running state of actuated and adaptive signals (saved by <c>SignalControlSaveSection</c>).</summary>
        public SignalControl SignalControl => m_SignalControl;

        /// <summary>What a signalled junction's plan shows now, before any pre-emption: fixed time, or its running control.</summary>
        public (int stage, SignalPhase phase, int ticksLeft) PlanState(int junction)
        {
            SignalPlan plan = m_Network.Intersections[junction].Signals;
            if (plan.Mode != SignalMode.FixedTime && m_SignalControl.Count > 0 &&
                m_SignalControl.TryState(junction, Tick, out int stage, out SignalPhase phase, out int ticksLeft) &&
                stage < plan.Stages.Count)
            {
                return (stage, phase, ticksLeft);
            }

            return plan.StateAt(Tick);
        }

        /// <summary>
        /// At the start of each tick, before pre-emption: reads every actuated junction's
        /// detectors and moves every controlled junction on, in junction order.
        /// </summary>
        void StepSignals()
        {
            if (m_ControlledRevision != m_Network.ControlRevision)
            {
                FindControlled();
            }

            foreach (Detectors d in m_Controlled)
            {
                if (!m_SignalControl.Has(d.Junction))
                {
                    (int stage, SignalPhase phase, int ticksLeft) = d.Plan.StateAt(Tick);
                    m_SignalControl.Start(d.Junction, Tick, d.Timing, stage, phase, ticksLeft);
                }

                if (d.Timing.Mode == SignalMode.Actuated)
                {
                    Detect(d);
                }

                m_SignalControl.Step(d.Junction, Tick, d.Timing, d.Demand);
            }
        }

        void FindControlled()
        {
            m_ControlledRevision = m_Network.ControlRevision;
            m_Controlled.Clear();
            var incoming = new Dictionary<int, List<int>>();
            foreach (Lane lane in m_Network.Lanes)
            {
                if (lane.IsWalkway || lane.To < 0) // as TrafficNetwork.IncomingLanes, for every junction at once
                {
                    continue;
                }

                if (!incoming.TryGetValue(lane.To, out List<int> list))
                {
                    incoming[lane.To] = list = new List<int>();
                }

                list.Add(lane.Id);
            }

            for (int j = 0; j < m_Network.Intersections.Count; j++)
            {
                Intersection node = m_Network.Intersections[j];
                SignalPlan plan = node.Signals;
                if (node.Control != IntersectionControl.Signal || plan == null || plan.Mode == SignalMode.FixedTime || plan.Stages.Count == 0)
                {
                    continue;
                }

                m_Controlled.Add(new Detectors
                {
                    Junction = j,
                    Plan = plan,
                    Timing = plan.Timing(StageLanes),
                    Lanes = incoming.TryGetValue(j, out List<int> lanes) ? lanes.ToArray() : System.Array.Empty<int>(),
                    Demand = new int[plan.Stages.Count],
                });
            }

            // Junctions no longer controlled forget their state.
            m_SignalControl.RemoveWhere((junction, stages) => !IsControlled(junction, stages));
        }

        /// <summary>Whether a junction runs actuated or adaptive signals with this many stages.</summary>
        bool IsControlled(int junction, int stages)
        {
            if (junction < 0 || junction >= m_Network.Intersections.Count)
            {
                return false;
            }

            Intersection node = m_Network.Intersections[junction];
            return node.Control == IntersectionControl.Signal && node.Signals != null && node.Signals.Mode != SignalMode.FixedTime &&
                   node.Signals.Stages.Count == stages;
        }

        /// <summary>The distinct vehicle lanes a stage lets go: its saturation flow is this many lanes'.</summary>
        int StageLanes(SignalStage stage)
        {
            var lanes = new HashSet<int>();
            foreach (int turn in stage.Protected)
            {
                if (!m_Network.Turns[turn].IsWalking) lanes.Add(m_Network.Turns[turn].FromLane);
            }

            foreach (int turn in stage.Permitted)
            {
                if (!m_Network.Turns[turn].IsWalking) lanes.Add(m_Network.Turns[turn].FromLane);
            }

            return System.Math.Max(1, lanes.Count);
        }

        /// <summary>
        /// The detectors: per stage, the vehicles within <see cref="DetectorMetres"/> of the
        /// line heading for one of its movements (waiting there included), and the people
        /// waiting to cross on it.
        /// </summary>
        void Detect(Detectors d)
        {
            System.Array.Clear(d.Demand, 0, d.Demand.Length);
            foreach (int lane in d.Lanes)
            {
                int trav = m_Network.LaneTraversable(lane);
                float length = m_Network.Lanes[lane].Length;
                foreach (int id in m_Queues[trav])
                {
                    TrafficAgent q = m_Agents[id];
                    if (!q.IsVehicle || q.Finished)
                    {
                        continue;
                    }

                    if (length - CurrentDistance(q) > DetectorMetres)
                    {
                        break; // the ones behind are further away
                    }

                    int turn = q.RequestedTurn >= 0 ? q.RequestedTurn : NextTurn(q, trav);
                    if (turn >= 0 && m_Network.Turns[turn].Intersection == d.Junction)
                    {
                        Call(d, turn);
                    }
                }
            }

            foreach (int id in m_Waiting[d.Junction])
            {
                TrafficAgent agent = m_Agents[id];
                if (!agent.IsVehicle && agent.RequestedTurn >= 0)
                {
                    Call(d, agent.RequestedTurn);
                }
            }
        }

        static void Call(Detectors d, int turn)
        {
            for (int s = 0; s < d.Plan.Stages.Count; s++)
            {
                if (d.Plan.Allows(s, turn, out _))
                {
                    d.Demand[s]++;
                }
            }
        }

        /// <summary>A vehicle was let through: adaptive signals count it for the stage showing green.</summary>
        void CountServed(Turn turn)
        {
            if (m_Controlled.Count == 0 || turn.IsWalking)
            {
                return;
            }

            Intersection node = m_Network.Intersections[turn.Intersection];
            if (node.Control != IntersectionControl.Signal || node.Signals == null || node.Signals.Mode != SignalMode.Adaptive)
            {
                return;
            }

            (int stage, SignalPhase phase, _) = PlanState(turn.Intersection);
            if (phase == SignalPhase.Green && node.Signals.Allows(stage, turn.Id, out _))
            {
                m_SignalControl.Served(turn.Intersection, stage);
            }
        }

        /// <summary>After a load: drops the state of junctions that are no longer actuated or adaptive, or whose stages changed.</summary>
        internal void CheckSignalControl() => m_SignalControl.RemoveWhere((junction, stages) => !IsControlled(junction, stages));
    }
}
