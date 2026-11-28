using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// The queues of vehicles on each lane and turn, front first, and two shortcuts over
    /// them (docs/design/TRAFFIC.md, "Queues"):
    /// <list type="bullet">
    /// <item><b>Each vehicle's place in its queue</b> (#553), so finding the vehicle ahead
    /// costs nothing however long the queue. Every change to a queue goes through
    /// <see cref="QueueInsert"/>, <see cref="QueueRemoveAt"/> and <see cref="QueueSet"/>,
    /// which keep the places; a place is checked before it is used and searched for
    /// when it is stale, so the answer is always the queue's own. A queue numbers its
    /// places from a base that moves when the front leaves or a vehicle joins at the
    /// front, so those, the commonest changes, renumber nobody.</item>
    /// <item><b>Where vehicles are drawn</b> (#554): a vehicle moved by events is as far
    /// along as the one ahead lets it be, so its distance walks its queue from the
    /// front. Drawing asks for every vehicle every frame; <see cref="DrawDistance"/>
    /// works out a whole queue in one pass and keeps it until the traffic moves on.
    /// The simulation itself never reads it.</item>
    /// </list>
    /// </summary>
    public sealed partial class TrafficSim
    {
        /// <summary>Per traversable: the number its queue's front place has (places count up from it).</summary>
        int[] m_QueueBase;

        /// <summary>Changes whenever drawn distances may have: every step, and every change to a queue.</summary>
        long m_DrawGeneration;

        int[] QueueBases => m_QueueBase ??= new int[m_Queues.Length];

        /// <summary>The agent's place in the queue of <paramref name="trav"/>, or -1 when it is not in it.</summary>
        int QueueIndexOf(TrafficAgent agent, int trav)
        {
            List<int> queue = m_Queues[trav];
            int baseIndex = QueueBases[trav];
            int i = agent.QueueIndex - baseIndex;
            if ((uint)i < (uint)queue.Count && queue[i] == agent.Id)
            {
                return i;
            }

            i = queue.IndexOf(agent.Id);
            if (i >= 0)
            {
                agent.QueueIndex = baseIndex + i;
            }

            return i;
        }

        /// <summary>Puts a vehicle into a queue at <paramref name="index"/> (0: the front).</summary>
        void QueueInsert(int trav, int index, int id)
        {
            List<int> queue = m_Queues[trav];
            int[] bases = QueueBases;
            m_DrawGeneration++;
            queue.Insert(index, id);
            if (index == 0)
            {
                // Everyone behind moves back a place and the base back one: their numbers stay.
                bases[trav]--;
                m_Agents[id].QueueIndex = bases[trav];
                return;
            }

            Renumber(trav, index);
        }

        /// <summary>Takes the vehicle at <paramref name="index"/> out of a queue.</summary>
        void QueueRemoveAt(int trav, int index)
        {
            List<int> queue = m_Queues[trav];
            int[] bases = QueueBases;
            m_DrawGeneration++;
            m_Agents[queue[index]].QueueIndex = -1;
            queue.RemoveAt(index);
            if (index == 0)
            {
                bases[trav]++;
                return;
            }

            Renumber(trav, index);
        }

        /// <summary>Puts a vehicle at <paramref name="index"/> of a queue in place of the one there.</summary>
        void QueueSet(int trav, int index, int id)
        {
            m_DrawGeneration++;
            m_Queues[trav][index] = id;
            m_Agents[id].QueueIndex = QueueBases[trav] + index;
        }

        /// <summary>Numbers the places of a queue from <paramref name="from"/> on (after a load, or a change in its middle).</summary>
        void Renumber(int trav, int from = 0)
        {
            List<int> queue = m_Queues[trav];
            int baseIndex = QueueBases[trav];
            for (int i = from; i < queue.Count; i++)
            {
                m_Agents[queue[i]].QueueIndex = baseIndex + i;
            }
        }

        /// <summary>
        /// <see cref="CurrentDistance"/> for drawing: the same metres, but worked out for the
        /// agent's whole queue in one pass and kept until the traffic moves on or the queue
        /// changes, so drawing every vehicle costs a pass per queue, not one per vehicle.
        /// Only for what is shown (the traffic, sounds, the camera); the simulation never uses it.
        /// </summary>
        public float DrawDistance(TrafficAgent agent)
        {
            if (agent.Ticked || !agent.Spawned || !agent.IsVehicle)
            {
                return CurrentDistance(agent); // no queue to walk
            }

            if (agent.DrawStamp != m_DrawGeneration)
            {
                FillDrawDistances(agent.CurrentStep.Traversable);
            }

            return agent.DrawStamp == m_DrawGeneration ? agent.DrawDistance : CurrentDistance(agent);
        }

        /// <summary>The distances of every vehicle on a traversable, front first, as <see cref="CurrentDistance"/> gives them.</summary>
        void FillDrawDistances(int trav)
        {
            float limit = float.PositiveInfinity;
            foreach (int id in m_Queues[trav])
            {
                TrafficAgent q = m_Agents[id];
                float d = q.Ticked ? q.Distance : math.max(q.EnterDistance, math.min(FreeDistance(q), limit));
                q.DrawDistance = d;
                q.DrawStamp = m_DrawGeneration;
                limit = d - q.Profile.Footprint;
            }
        }

        /// <summary>Drawing only: each traversable's outline on the ground (min x, min z, max x, max z), worked out when first asked.</summary>
        float4[] m_Outlines;

        /// <summary>
        /// Whether an agent on the network may be within <paramref name="radius"/> metres of
        /// <paramref name="at"/> (on the ground): its lane or turn's outline is (#554). A quick test
        /// before working out where it is, for what is shown or heard near the camera.
        /// </summary>
        public bool MayBeNear(TrafficAgent agent, float2 at, float radius)
        {
            if (!agent.Spawned || agent.Finished || agent.Route == null)
            {
                return false;
            }

            int trav = agent.CurrentStep.Traversable;
            if (m_Outlines == null)
            {
                m_Outlines = new float4[m_Network.TraversableCount];
                for (int t = 0; t < m_Outlines.Length; t++)
                {
                    Core.Traffic.Polyline path = m_Network.PathOf(t);
                    float2 min = path[0].xz, max = min;
                    for (int i = 1; i < path.PointCount; i++)
                    {
                        min = math.min(min, path[i].xz);
                        max = math.max(max, path[i].xz);
                    }

                    m_Outlines[t] = new float4(min, max);
                }
            }

            float4 o = m_Outlines[trav];
            float2 nearest = math.clamp(at, o.xy, o.zw);
            return math.lengthsq(nearest - at) <= radius * radius;
        }

        /// <summary>World position and heading of an agent for drawing (<see cref="DrawDistance"/>); as <see cref="GetPose"/> otherwise.</summary>
        public void GetDrawPose(TrafficAgent agent, out float3 position, out float3 direction) =>
            PoseAt(agent, DrawDistance(agent), out position, out direction);

        /// <summary><see cref="GetPoseBehind"/> for drawing (<see cref="DrawDistance"/>): the cars of a train.</summary>
        public void GetDrawPoseBehind(TrafficAgent agent, float back, out float3 position, out float3 direction) =>
            PoseBehind(agent, DrawDistance(agent), back, out position, out direction);
    }
}
