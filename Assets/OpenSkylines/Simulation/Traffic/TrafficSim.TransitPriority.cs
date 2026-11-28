using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    // Transit priority at junctions (#430; docs/design/TRAFFIC.md, "Transit priority"; the rules
    // are Core's TransitPriority): trams, then buses on bus lanes, get green held or brought
    // forward at signals, and trams have right of way where there are none.
    public sealed partial class TrafficSim
    {
        readonly SignalPreemption m_TransitServed = TransitPriority.NewServed();
        readonly List<(int junction, int level, int agent, int turn, int ticksToLine)> m_TransitCalls = new();

        /// <summary>The ruleset's <c>transit_signal_priority</c>: whether trams and buses on bus lanes get green held or brought forward.</summary>
        public bool TransitSignalPriorityEnabled { get; set; } = true;

        /// <summary>The ruleset's <c>tram_priority</c>: whether trams have right of way at junctions without signals.</summary>
        public bool TramPriorityEnabled { get; set; } = true;

        /// <summary>Junctions whose signals serve a tram or a bus now, or cool down after one (saved with the pre-emptions).</summary>
        public SignalPreemption TransitServed => m_TransitServed;

        /// <summary>
        /// What a signalled junction's signals show before any emergency pre-emption: a green
        /// held or brought forward for transit, or its plan (fixed time, actuated or adaptive).
        /// </summary>
        (int stage, SignalPhase phase, int ticksLeft) TransitOrPlanState(int junction)
        {
            if (m_TransitServed.Count > 0 && m_TransitServed.TryState(junction, Tick, out int stage, out SignalPhase phase, out int ticksLeft))
            {
                return (stage, phase, ticksLeft);
            }

            return PlanState(junction);
        }

        /// <summary>Each travel mode's row of the priority table (<see cref="TransitPriority.Modes"/>), by mode, looked up once.</summary>
        static readonly TransitModePriority[] s_ModePriority = ModePriorities();

        static TransitModePriority[] ModePriorities()
        {
            var modes = (TravelMode[])System.Enum.GetValues(typeof(TravelMode));
            int count = 0;
            foreach (TravelMode m in modes) count = math.max(count, (int)m + 1);
            var rows = new TransitModePriority[count];
            foreach (TravelMode m in modes) rows[(int)m] = TransitPriority.For(m.ToString().ToLowerInvariant());
            return rows;
        }

        static TransitModePriority PriorityOf(TravelMode mode) => (int)mode < s_ModePriority.Length ? s_ModePriority[(int)mode] : default;

        /// <summary>
        /// Whether a lane is the mode's own (#430): tram track for trams, a bus lane for buses, rail
        /// for trains; general traffic's lanes are shared.
        /// </summary>
        static bool IsOwnLane(TravelMode mode, LaneKind lane) =>
            mode == TravelMode.Bus ? lane == LaneKind.Bus : lane != LaneKind.Driving && lane != LaneKind.Bike;

        /// <summary>A vehicle's level for transit priority, on the lane it is on (on a turn, the lane it came from).</summary>
        TransitLevel TransitLevelOf(TrafficAgent agent)
        {
            TransitModePriority row = PriorityOf(agent.Mode);
            if (row.Mode == null || !agent.Spawned || agent.Finished)
            {
                return TransitLevel.None;
            }

            int trav = agent.CurrentStep.Traversable;
            int lane = m_Network.IsTurnTraversable(trav) ? m_Network.Turns[m_Network.TurnOf(trav)].FromLane : trav;
            return IsOwnLane(agent.Mode, m_Network.Lanes[lane].Kind) ? row.OnOwnLane : row.InMixedTraffic;
        }

        /// <summary>For the order requests are looked at: 1 for a vehicle with right of way at this junction, else 0.</summary>
        int TransitLevelAtJunction(TrafficAgent agent, Intersection node) => HasRightOfWay(agent, node) ? 1 : 0;

        /// <summary>Whether a vehicle with right of way (a tram) has it at this junction: one without signals, where the junction or the ruleset gives it.</summary>
        bool HasRightOfWay(TrafficAgent agent, Intersection node) =>
            PriorityOf(agent.Mode).RightOfWay && node.Control != IntersectionControl.Signal &&
            TransitPriority.RightOfWay(node.TransitPriority, TramPriorityEnabled);

        /// <summary>Whether a tram at a junction without signals has right of way there (it gives way to trams only).</summary>
        bool TramHasRightOfWay(TrafficAgent agent, Intersection node) => HasRightOfWay(agent, node);

        // ---------------------------------------------------------------- delays (statistics only)

        JunctionDelays m_Delays;

        /// <summary>
        /// How long trams, buses and general traffic waited at each junction, from asking for
        /// their turn to being let through (#430), since this traffic was made or loaded. For the
        /// junction and line panels; the traffic never reads it, and it is not saved.
        /// </summary>
        public JunctionDelays Delays => m_Delays ??= new JunctionDelays(m_Network.Intersections.Count);

        /// <summary>Signalled junctions with queue jumps, counted when first needed (-1: not yet) and again when a junction's control changes.</summary>
        int m_QueueJumpJunctions = -1;
        uint m_QueueJumpRevision;

        /// <summary>Buses in mixed traffic that jumped the queue at a red light (#430), since this traffic was made or loaded.</summary>
        public int QueueJumps { get; private set; }

        /// <summary>Notes the wait of a vehicle let through at a junction.</summary>
        void CountDelay(TrafficAgent agent, Turn turn)
        {
            if (!agent.IsVehicle || agent.Mode == TravelMode.Train || turn.IsWalking)
            {
                return;
            }

            DelayGroup group = agent.Mode == TravelMode.Tram ? DelayGroup.Tram : agent.Mode == TravelMode.Bus ? DelayGroup.Bus : DelayGroup.General;
            Delays.Record(turn.Intersection, group, (long)(Tick - math.min(agent.RequestTick, Tick)));
        }

        // ---------------------------------------------------------------- queue jumps

        /// <summary>
        /// Buses in mixed traffic at junctions with queue jumps (<see cref="TransitPriority.HasQueueJumps"/>:
        /// a short bus lane and a pre-signal on each approach), in id order: one stopped in a queue at a
        /// red light, within <see cref="TransitPriority.QueueJumpMetres"/> of the line, behind vehicles
        /// that are all stopped, goes to the front of the queue; those it passed move back by its length.
        /// </summary>
        void JumpQueues()
        {
            if (m_QueueJumpJunctions < 0 || m_QueueJumpRevision != m_Network.ControlRevision)
            {
                m_QueueJumpRevision = m_Network.ControlRevision;
                m_QueueJumpJunctions = 0;
                foreach (Intersection node in m_Network.Intersections)
                {
                    if (node.Control == IntersectionControl.Signal && TransitPriority.HasQueueJumps(node.TransitPriority)) m_QueueJumpJunctions++;
                }
            }

            if (m_QueueJumpJunctions == 0)
            {
                return;
            }

            for (int i = 0; i < m_Active.Count; i++)
            {
                TrafficAgent agent = m_Agents[m_Active[i]];
                if (agent.Finished || !agent.Spawned || !agent.IsVehicle || !PriorityOf(agent.Mode).QueueJumps || agent.OnLastStep || agent.Standing)
                {
                    continue;
                }

                int trav = agent.CurrentStep.Traversable;
                if (m_Network.IsTurnTraversable(trav) || IsOwnLane(agent.Mode, m_Network.Lanes[trav].Kind))
                {
                    continue; // on a turn, or on its own lane already
                }

                int next = agent.Route.Steps[agent.Step + 1].Traversable;
                if (!m_Network.IsTurnTraversable(next))
                {
                    continue;
                }

                int turn = m_Network.TurnOf(next);
                int junction = m_Network.Turns[turn].Intersection;
                Intersection node = m_Network.Intersections[junction];
                if (node.Control != IntersectionControl.Signal || !TransitPriority.HasQueueJumps(node.TransitPriority))
                {
                    continue;
                }

                TryJumpQueue(agent, trav, turn, node);
            }
        }

        void TryJumpQueue(TrafficAgent agent, int trav, int turn, Intersection node)
        {
            List<int> queue = m_Queues[trav];
            int index = QueueIndexOf(agent, trav);
            if (index <= 0 || !IsStopped(agent) || LaneChangeTarget(agent) >= 0)
            {
                return;
            }

            if (m_Network.LengthOf(trav) - CurrentDistance(agent) > TransitPriority.QueueJumpMetres)
            {
                return;
            }

            (int stage, SignalPhase phase, _) = SignalState(node.Id);
            if (phase == SignalPhase.Green && node.Signals.Allows(stage, turn, out _))
            {
                return; // green: the queue is moving off anyway
            }

            for (int k = 0; k < index; k++)
            {
                TrafficAgent ahead = m_Agents[queue[k]];
                if (ahead.Granted || !IsStopped(ahead) || ahead.Standing || IsEmergencyNow(ahead.Id) || IsStoppedByIncident(ahead)) // never past a wreck (#580)
                {
                    return;
                }
            }

            // The front gives up its request; the bus asks from the line instead.
            TrafficAgent front = m_Agents[queue[0]];
            float frontDistance = CurrentDistance(front);
            CancelRequest(front);
            QueueRemoveAt(trav, index);
            QueueInsert(trav, 0, agent.Id);

            // Vehicles moved every tick take their new places, packed back from the line; those
            // moved by events follow their queue on their own.
            float at = frontDistance;
            for (int k = 0; k <= index; k++)
            {
                TrafficAgent q = m_Agents[queue[k]];
                if (q.Ticked)
                {
                    q.Distance = at;
                    q.Speed = 0f;
                }

                at -= q.Profile.Footprint;
            }

            agent.LastProgressTick = Tick;
            if (!agent.Ticked)
            {
                Schedule(agent, Tick + 1); // at the line: it asks for its turn
            }

            QueueJumps++;
        }

        /// <summary>Standing still: stopped (moved every tick) or waiting at the end of its free run (moved by events).</summary>
        static bool IsStopped(TrafficAgent agent) => agent.Ticked ? agent.Speed < 0.1f : agent.Queued;

        /// <summary>
        /// At a junction without signals where trams have right of way: whether a road user
        /// gives way to a tram waiting there to take a turn that crosses or merges with its own
        /// (unless the tram waits for room or barriers), or about to reach the junction within
        /// <see cref="RoundaboutCriticalGap"/> on such a turn.
        /// </summary>
        bool GivesWayToTram(TrafficAgent agent, Intersection node, Turn turn, List<int> waiting)
        {
            if (node.Control == IntersectionControl.Signal || agent.Mode == TravelMode.Tram || agent.Mode == TravelMode.Train || !agent.IsVehicle ||
                IsEmergencyNow(agent.Id) || !TransitPriority.RightOfWay(node.TransitPriority, TramPriorityEnabled))
            {
                return false;
            }

            foreach (int id in waiting)
            {
                TrafficAgent other = m_Agents[id];
                if (id != agent.Id && other.Mode == TravelMode.Tram && other.Waiting != WaitReason.NoRoom &&
                    other.Waiting != WaitReason.Barrier && turn.ConflictsWith(other.RequestedTurn))
                {
                    return true;
                }
            }

            // Trams coming up to the junction on track that leads into it.
            foreach (int id in node.Turns)
            {
                Turn tramTurn = m_Network.Turns[id];
                int lane = tramTurn.FromLane;
                if (m_Network.Lanes[lane].Kind != LaneKind.Tram || !turn.ConflictsWith(id))
                {
                    continue;
                }

                if (ApproachingWithin(m_Network.LaneTraversable(lane), m_Network.Lanes[lane].Length, 0f, id))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// At the start of each tick, after the emergency vehicles: every tram, and bus on a bus
        /// lane, coming up to a signalled junction or crossing one calls for its stage, the
        /// highest level first at each junction (then the lowest id), and the junctions served
        /// move on. Worked out from positions alone, so a loaded game agrees.
        /// </summary>
        void FindTransitCalls()
        {
            m_TransitCalls.Clear();
            {
                foreach (int id in m_Active) // in id order
                {
                    TrafficAgent agent = m_Agents[id];
                    TransitLevel level = TransitLevelOf(agent);
                    if (level == TransitLevel.None || !TransitCallsAt(agent, out int junction, out int turn, out int ticksToLine) ||
                        !TransitPriority.Serves(m_Network.Intersections[junction].TransitPriority, level, TransitSignalPriorityEnabled))
                    {
                        continue; // none, or not served here (the junction's setting, else the ruleset's)
                    }

                    m_TransitCalls.Add((junction, (int)level, id, turn, ticksToLine));
                }

                if (m_TransitCalls.Count > 1)
                {
                    m_TransitCalls.Sort(TransitCallOrder.Instance);
                }

                int last = -1;
                for (int i = 0; i < m_TransitCalls.Count; i++)
                {
                    var call = m_TransitCalls[i];
                    if (call.junction == last)
                    {
                        continue; // one call a junction: the highest level's
                    }

                    last = call.junction;
                    CallForTransit(call.junction, call.turn, call.ticksToLine);
                }
            }

            if (m_TransitServed.Count > 0)
            {
                m_TransitServed.Update(Tick);
            }

            JumpQueues(); // buses in mixed traffic, where junctions have queue jumps
        }

        /// <summary>By junction, then the highest level, then the lowest agent id.</summary>
        sealed class TransitCallOrder : IComparer<(int junction, int level, int agent, int turn, int ticksToLine)>
        {
            public static readonly TransitCallOrder Instance = new TransitCallOrder();

            public int Compare((int junction, int level, int agent, int turn, int ticksToLine) a, (int junction, int level, int agent, int turn, int ticksToLine) b) =>
                a.junction != b.junction ? a.junction.CompareTo(b.junction) : a.level != b.level ? b.level.CompareTo(a.level) : a.agent.CompareTo(b.agent);
        }

        /// <summary>
        /// Whether a vehicle is crossing a signalled junction or coming up to one within
        /// <see cref="TransitPriority.LeadSeconds"/> (at least <see cref="PreemptMinMetres"/>),
        /// which junction, the turn it takes there and how long it has to the line.
        /// </summary>
        bool TransitCallsAt(TrafficAgent agent, out int junction, out int turn, out int ticksToLine)
        {
            junction = turn = -1;
            ticksToLine = 0;
            int trav = agent.CurrentStep.Traversable;
            if (m_Network.IsTurnTraversable(trav))
            {
                turn = m_Network.TurnOf(trav);
            }
            else if (agent.RequestedTurn >= 0)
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
            }
            else
            {
                return false;
            }

            junction = m_Network.Turns[turn].Intersection;
            if (m_Network.Intersections[junction].Control != IntersectionControl.Signal)
            {
                return false;
            }

            if (!m_Network.IsTurnTraversable(trav))
            {
                float remaining = math.max(0f, m_Network.LengthOf(trav) - CurrentDistance(agent));
                float speed = math.max(MinGapSpeed, agent.Ticked && agent.Speed > MinGapSpeed ? agent.Speed : FreeSpeed(agent, trav));
                float reach = math.max(PreemptMinMetres, speed * TransitPriority.LeadSeconds);
                if (remaining > reach)
                {
                    return false;
                }

                ticksToLine = (int)math.ceil(remaining / speed / Dt);
            }

            return true;
        }

        /// <summary>Calls for the stage that lets <paramref name="turn"/> go, when the rules say it is worth it.</summary>
        void CallForTransit(int junction, int turn, int ticksToLine)
        {
            if (m_Preemption.Count > 0 && m_Preemption.Has(junction))
            {
                return; // an emergency vehicle goes first
            }

            SignalPlan plan = m_Network.Intersections[junction].Signals;
            int stage = StageLetting(plan, turn);
            if (stage < 0)
            {
                return;
            }

            if (m_TransitServed.Has(junction))
            {
                m_TransitServed.Call(junction, stage, Tick, 0, SignalPhase.Green, 0, plan.AmberTicks, plan.AllRedTicks); // keeps its green, or is refused
                return;
            }

            (int planStage, SignalPhase planPhase, int ticksLeft) = PlanState(junction);
            SignalStage showing = planStage >= 0 && planStage < plan.Stages.Count ? plan.Stages[planStage] : null;
            int shown = showing == null ? 0 : math.max(0, showing.GreenTicks - ticksLeft);
            int minGreen = showing?.MinGreen ?? 0;
            if (TransitPriority.ShouldCall(stage, ticksToLine, planStage, planPhase, ticksLeft, shown, minGreen, plan.AmberTicks, plan.AllRedTicks))
            {
                m_TransitServed.Call(junction, stage, Tick, planStage, planPhase, ticksLeft, plan.AmberTicks, plan.AllRedTicks);
            }
        }

        /// <summary>The stage of a plan that lets a turn go: one where it is protected, else permitted; -1 for none.</summary>
        static int StageLetting(SignalPlan plan, int turn)
        {
            if (plan == null)
            {
                return -1;
            }

            for (int i = 0; i < plan.Stages.Count; i++)
            {
                if (plan.Stages[i].Protected.Contains(turn)) return i;
            }

            for (int i = 0; i < plan.Stages.Count; i++)
            {
                if (plan.Stages[i].Permitted.Contains(turn)) return i;
            }

            return -1;
        }

        /// <summary>After a load: drops transit greens at junctions that no longer have signals or the stages named.</summary>
        internal void CheckTransitServed()
        {
            m_TransitServed.RemoveWhere((junction, stage) =>
                junction < 0 || junction >= m_Network.Intersections.Count ||
                m_Network.Intersections[junction].Control != IntersectionControl.Signal ||
                m_Network.Intersections[junction].Signals == null ||
                stage < 0 || stage >= m_Network.Intersections[junction].Signals.Stages.Count);
        }
    }
}
