using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    // Emergency vehicles at junctions (issue #157; docs/design/TRAFFIC.md, "Junctions"):
    // signal pre-emption, others giving way, and going through red with care.
    public sealed partial class TrafficSim
    {
        /// <summary>An emergency vehicle calls for green this many seconds (at the lane's limit) before the line...</summary>
        public const float PreemptLeadSeconds = 10f;

        /// <summary>...and never less than this many metres before it.</summary>
        public const float PreemptMinMetres = 60f;

        /// <summary>An emergency vehicle facing red goes through, once the junction is clear, after standing this long at the line.</summary>
        public static readonly int EmergencyRedStopTicks = 2 * SimConstants.TicksPerSecond;

        /// <summary>The speed it keeps to while going through red, metres per second (15 km/h).</summary>
        public const float EmergencyRedSpeed = 15f / 3.6f;

        readonly SignalPreemption m_Preemption = new SignalPreemption();
        readonly HashSet<int> m_EmergencyNow = new HashSet<int>();
        readonly List<int> m_EmergencyCandidates = new List<int>();

        /// <summary>
        /// Which agents are emergency vehicles now (blue lights), or null for none: the
        /// service dispatcher's <c>IsEmergency</c>, set by the services when they drive on
        /// this traffic. It is asked only about vehicles near a junction, once per tick,
        /// and must depend on saved state alone.
        /// </summary>
        public Predicate<int> IsEmergency { get; set; }

        /// <summary>The ruleset's <c>emergency_signal_preemption</c>: whether emergency vehicles turn signals green for themselves.</summary>
        public bool SignalPreemptionEnabled { get; set; } = true;

        /// <summary>Junctions whose signals are pre-empted now (saved by <c>SignalPreemptionSaveSection</c>).</summary>
        public SignalPreemption Preemption => m_Preemption;

        /// <summary>Whether an agent was an emergency vehicle near a junction at the start of this tick.</summary>
        public bool IsEmergencyNow(int agent) => m_EmergencyNow.Count > 0 && m_EmergencyNow.Contains(agent);

        /// <summary>What a signalled junction shows now: its plan (fixed time, actuated or adaptive), or a pre-emption, which overrides any plan.</summary>
        public (int stage, SignalPhase phase, int ticksLeft) SignalState(int junction)
        {
            if (m_Preemption.Count > 0 && m_Preemption.TryState(junction, Tick, out int stage, out SignalPhase phase, out int ticksLeft))
            {
                return (stage, phase, ticksLeft);
            }

            return TransitOrPlanState(junction); // transit priority (TrafficSim.TransitPriority.cs), else fixed time, or actuated or adaptive control (TrafficSim.Signals.cs)
        }

        /// <summary>
        /// At the start of each tick: finds the emergency vehicles near junctions (waiting at
        /// one, crossing a signalled one, or coming up to one within
        /// <see cref="PreemptLeadSeconds"/>), lets each call for green, in id order, and moves
        /// the pre-emptions on. Worked out from positions alone, so a loaded game agrees.
        /// </summary>
        void FindEmergencies()
        {
            m_EmergencyNow.Clear();
            Predicate<int> isEmergency = IsEmergency;
            if (isEmergency != null)
            {
                m_EmergencyCandidates.Clear();
                foreach (int id in m_Active) // in id order
                {
                    TrafficAgent agent = m_Agents[id];
                    if (agent.Finished || !agent.Spawned || !agent.IsVehicle || agent.Mode == TravelMode.Train || agent.Mode == TravelMode.Tram)
                    {
                        continue;
                    }

                    if (CallsAt(agent, out _, out _) && isEmergency(id))
                    {
                        m_EmergencyNow.Add(id);
                        m_EmergencyCandidates.Add(id);
                    }
                }

                if (SignalPreemptionEnabled)
                {
                    foreach (int id in m_EmergencyCandidates)
                    {
                        TrafficAgent agent = m_Agents[id];
                        if (CallsAt(agent, out int junction, out int turn) && junction >= 0)
                        {
                            CallForGreen(junction, turn);
                        }
                    }
                }
            }

            if (m_Preemption.Count > 0)
            {
                m_Preemption.Update(Tick);
            }
        }

        /// <summary>
        /// Whether a vehicle is near a junction for these rules, and, when that junction has
        /// signals, which one and the turn it takes there (else -1).
        /// </summary>
        bool CallsAt(TrafficAgent agent, out int junction, out int turn)
        {
            junction = -1;
            turn = -1;
            int trav = agent.CurrentStep.Traversable;
            if (m_Network.IsTurnTraversable(trav))
            {
                // Crossing: it keeps its green until it is through.
                turn = m_Network.TurnOf(trav);
                junction = m_Network.Turns[turn].Intersection;
                if (m_Network.Intersections[junction].Control != IntersectionControl.Signal)
                {
                    junction = turn = -1;
                    return false;
                }

                return true;
            }

            if (agent.RequestedTurn >= 0)
            {
                turn = agent.RequestedTurn;
            }
            else if (!agent.OnLastStep)
            {
                int next = agent.Route.Steps[agent.Step + 1].Traversable;
                if (!m_Network.IsTurnTraversable(next))
                {
                    return false;
                }

                turn = m_Network.TurnOf(next);
                int at = m_Network.Turns[turn].Intersection;
                if (m_Network.Intersections[at].Control != IntersectionControl.Signal)
                {
                    return false;
                }

                float remaining = m_Network.LengthOf(trav) - CurrentDistance(agent);
                float reach = math.max(PreemptMinMetres, m_Network.SpeedLimitOf(trav) * PreemptLeadSeconds);
                if (remaining > reach)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }

            junction = m_Network.Turns[turn].Intersection;
            if (m_Network.Intersections[junction].Control != IntersectionControl.Signal)
            {
                junction = turn = -1;
            }

            return true;
        }

        /// <summary>Calls for the stage that lets <paramref name="turn"/> go (one where it is protected, else permitted).</summary>
        void CallForGreen(int junction, int turn)
        {
            SignalPlan plan = m_Network.Intersections[junction].Signals;
            if (plan == null || plan.Stages.Count == 0)
            {
                return;
            }

            int stage = -1;
            for (int i = 0; i < plan.Stages.Count && stage < 0; i++)
            {
                if (plan.Stages[i].Protected.Contains(turn)) stage = i;
            }

            for (int i = 0; i < plan.Stages.Count && stage < 0; i++)
            {
                if (plan.Stages[i].Permitted.Contains(turn)) stage = i;
            }

            if (stage < 0)
            {
                return; // a movement the plan never lets go
            }

            (int planStage, SignalPhase planPhase, int ticksLeft) = TransitOrPlanState(junction); // what shows without it, transit priority included
            m_Preemption.Call(junction, stage, Tick, planStage, planPhase, ticksLeft, plan.AmberTicks, plan.AllRedTicks);
        }

        /// <summary>
        /// Others give way to an emergency vehicle waiting at the junction for a turn that
        /// crosses or merges with theirs (people on foot too), unless it waits for room or
        /// a train. Trains never stop for it.
        /// </summary>
        bool GivesWayToEmergency(TrafficAgent agent, Turn turn, List<int> waiting)
        {
            if (m_EmergencyNow.Count == 0 || agent.Mode == TravelMode.Train || m_EmergencyNow.Contains(agent.Id))
            {
                return false;
            }

            foreach (int id in waiting)
            {
                if (id == agent.Id || !m_EmergencyNow.Contains(id))
                {
                    continue;
                }

                TrafficAgent other = m_Agents[id];
                if (other.Waiting != WaitReason.NoRoom && other.Waiting != WaitReason.Barrier && turn.ConflictsWith(other.RequestedTurn))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// An emergency vehicle facing red: while a pre-emption is clearing the junction for
        /// its stage it waits for the green; otherwise, once it has stood
        /// <see cref="EmergencyRedStopTicks"/> at the line, it goes through (the usual
        /// conflict and room checks still apply; others waiting give way to it), at
        /// <see cref="EmergencyRedSpeed"/>.
        /// </summary>
        WaitReason EmergencyOnRed(TrafficAgent agent, int junction, Turn turn)
        {
            int called = m_Preemption.CalledStage(junction);
            if (called >= 0 && m_Network.Intersections[junction].Signals.Allows(called, turn.Id, out _))
            {
                return WaitReason.Signal; // green is on its way
            }

            if (agent.StoppedSince == ulong.MaxValue || Tick - agent.StoppedSince < (ulong)EmergencyRedStopTicks)
            {
                return WaitReason.Signal;
            }

            return WaitReason.None;
        }

        /// <summary>An emergency vehicle on a turn its signal doesn't show green to keeps to <see cref="EmergencyRedSpeed"/>.</summary>
        float EmergencySpeedCap(TrafficAgent agent, int trav, float speed)
        {
            if (m_EmergencyNow.Count == 0 || !m_Network.IsTurnTraversable(trav) || !m_EmergencyNow.Contains(agent.Id))
            {
                return speed;
            }

            int turn = m_Network.TurnOf(trav);
            int junction = m_Network.Turns[turn].Intersection;
            Intersection node = m_Network.Intersections[junction];
            if (node.Control != IntersectionControl.Signal)
            {
                return speed;
            }

            (int stage, SignalPhase phase, _) = SignalState(junction);
            if (phase == SignalPhase.Green && node.Signals.Allows(stage, turn, out _))
            {
                return speed;
            }

            return math.min(speed, EmergencyRedSpeed);
        }

        /// <summary>After a road edit: the rebuilt traffic keeps the rules and who is an emergency vehicle; pre-emptions start over.</summary>
        void CarryEmergencyFrom(TrafficSim old)
        {
            IsEmergency = old.IsEmergency;
            SignalPreemptionEnabled = old.SignalPreemptionEnabled;
            TransitSignalPriorityEnabled = old.TransitSignalPriorityEnabled; // TrafficSim.TransitPriority.cs
            TramPriorityEnabled = old.TramPriorityEnabled;
            BurstMovement = old.BurstMovement; // TrafficSim.Burst.cs
        }

        /// <summary>After a load: drops pre-emptions of junctions that no longer have signals or the stages named.</summary>
        internal void CheckPreemptions()
        {
            m_Preemption.RemoveWhere((junction, stage) =>
                junction < 0 || junction >= m_Network.Intersections.Count ||
                m_Network.Intersections[junction].Control != IntersectionControl.Signal ||
                m_Network.Intersections[junction].Signals == null ||
                stage < 0 || stage >= m_Network.Intersections[junction].Signals.Stages.Count);
        }
    }
}
