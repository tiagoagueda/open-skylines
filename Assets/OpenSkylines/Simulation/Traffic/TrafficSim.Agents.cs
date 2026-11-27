using System;
using System.Collections;
using System.Collections.Generic;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Where the agents are kept, and how finished ones are let go (issue #143).
    /// Ids are handed out in order and never reused, so an id anyone holds (a
    /// household's trip, a parked car, a freight load, a bus run, the
    /// inspector) always means the same trip. A finished agent is kept for
    /// <see cref="FinishedKeptTicks"/> after its trip ended, so whoever reads
    /// its end late (a bus line, the parking, a test) still sees it, and is then
    /// forgotten: memory and saves hold only the agents on their way and those
    /// that ended lately, however many trips a game has made. A forgotten id
    /// still reads as an agent: a bare finished one (no route; not arrived).
    /// What is forgotten and when depends only on the ticks trips ended, so the
    /// same city keeps the same agents and saves the same bytes.
    /// </summary>
    public sealed partial class TrafficSim
    {
        /// <summary>Ticks a finished agent is kept after its trip ended: an hour of the movement clock.</summary>
        public static readonly ulong FinishedKeptTicks = 60UL * 60UL * (ulong)Core.SimConstants.TicksPerSecond;

        /// <summary>Finished agents still kept, in the order their trips ended (so by finish tick).</summary>
        readonly Queue<int> m_Finished = new();

        /// <summary>Agents kept, finished or not (not the forgotten ones).</summary>
        public int KeptCount => m_Agents.Kept;

        /// <summary>Notes a trip that just ended, to be forgotten later.</summary>
        void NoteFinished(TrafficAgent agent)
        {
            agent.FinishTick = Tick;
            m_Finished.Enqueue(agent.Id);
        }

        /// <summary>Forgets the agents whose trips ended at least <see cref="FinishedKeptTicks"/> ago. At the end of a step.</summary>
        void ForgetFinished()
        {
            while (m_Finished.Count > 0)
            {
                TrafficAgent agent = m_Agents.KeptOrNull(m_Finished.Peek());
                if (agent != null && agent.Finished && Tick < agent.FinishTick + FinishedKeptTicks)
                {
                    return;
                }

                m_Finished.Dequeue();
                if (agent != null && agent.Finished)
                {
                    m_Agents.Forget(agent.Id);
                }
            }
        }

        /// <summary>After a load or a road edit: the finished agents kept, oldest end first (ties by id).</summary>
        void QueueFinishedKept()
        {
            m_Finished.Clear();
            var ended = new List<TrafficAgent>();
            foreach (TrafficAgent agent in m_Agents.KeptAgents())
            {
                if (agent.Finished)
                {
                    ended.Add(agent);
                }
            }

            ended.Sort((a, b) => a.FinishTick != b.FinishTick ? a.FinishTick.CompareTo(b.FinishTick) : a.Id.CompareTo(b.Id));
            foreach (TrafficAgent agent in ended)
            {
                m_Finished.Enqueue(agent.Id);
            }
        }

        /// <summary>
        /// The agents by id: a window of slots from the oldest kept id to the
        /// newest, forgotten ones null. Reading an id is an array lookup, as
        /// with the list it replaces. <see cref="Count"/> is the number of ids
        /// ever handed out.
        /// </summary>
        sealed class AgentTable : IReadOnlyList<TrafficAgent>
        {
            TrafficAgent[] m_Slots = new TrafficAgent[64];

            /// <summary>The id of slot 0.</summary>
            int m_Origin;

            /// <summary>The first slot that may hold an agent (every slot before it is forgotten).</summary>
            int m_First;

            /// <summary>Slots in use, from 0: ids up to m_Origin + m_Used - 1.</summary>
            int m_Used;

            public int Count => m_Origin + m_Used;

            /// <summary>Agents not forgotten.</summary>
            public int Kept { get; private set; }

            public TrafficAgent this[int id]
            {
                get
                {
                    int slot = id - m_Origin;
                    if ((uint)slot < (uint)m_Used)
                    {
                        TrafficAgent agent = m_Slots[slot];
                        if (agent != null)
                        {
                            return agent;
                        }
                    }

                    if (id < 0 || id >= Count)
                    {
                        throw new ArgumentOutOfRangeException(nameof(id), id, "no such agent");
                    }

                    return Forgotten(id);
                }
            }

            /// <summary>A forgotten agent as it reads: its trip over, nothing else known.</summary>
            static TrafficAgent Forgotten(int id) => new() { Id = id, Profile = AgentProfile.Car, Finished = true };

            /// <summary>The agent itself if kept, else null.</summary>
            public TrafficAgent KeptOrNull(int id)
            {
                int slot = id - m_Origin;
                return (uint)slot < (uint)m_Used ? m_Slots[slot] : null;
            }

            /// <summary>Gives the agent the next id and keeps it.</summary>
            public void Add(TrafficAgent agent)
            {
                agent.Id = Count;
                Put(agent);
            }

            /// <summary>
            /// Keeps an agent under its own id, which must be past every id kept so far
            /// (ids between are forgotten). Used to put back a load or a road edit, in id order.
            /// </summary>
            public void Put(TrafficAgent agent)
            {
                if (agent.Id < Count)
                {
                    throw new ArgumentException("agents go back in id order", nameof(agent));
                }

                if (Kept == 0)
                {
                    // Nothing kept: start the window at this id.
                    Array.Clear(m_Slots, 0, m_Used);
                    m_Origin = agent.Id;
                    m_First = 0;
                    m_Used = 0;
                }

                int slot = agent.Id - m_Origin;
                if (slot >= m_Slots.Length)
                {
                    Compact();
                    slot = agent.Id - m_Origin;
                    if (slot >= m_Slots.Length)
                    {
                        Array.Resize(ref m_Slots, Math.Max(slot + 1, m_Slots.Length * 2));
                    }
                }

                m_Slots[slot] = agent;
                m_Used = slot + 1;
                Kept++;
            }

            /// <summary>Ids up to <paramref name="count"/> - 1 exist (the last ones forgotten): after a load, the ids handed out before.</summary>
            public void SetCount(int count)
            {
                if (count <= Count)
                {
                    return;
                }

                if (Kept == 0)
                {
                    Array.Clear(m_Slots, 0, m_Used);
                    m_Origin = count;
                    m_First = 0;
                    m_Used = 0;
                    return;
                }

                // The ids past the last kept one are forgotten: grow the window over them.
                int slots = count - m_Origin;
                if (slots > m_Slots.Length)
                {
                    Array.Resize(ref m_Slots, Math.Max(slots, m_Slots.Length * 2));
                }

                m_Used = slots;
            }

            public void Forget(int id)
            {
                int slot = id - m_Origin;
                if ((uint)slot >= (uint)m_Used || m_Slots[slot] == null)
                {
                    return;
                }

                m_Slots[slot] = null;
                Kept--;
                while (m_First < m_Used && m_Slots[m_First] == null)
                {
                    m_First++;
                }
            }

            /// <summary>Moves the kept window to the start of the array.</summary>
            void Compact()
            {
                if (m_First == 0)
                {
                    return;
                }

                int live = m_Used - m_First;
                Array.Copy(m_Slots, m_First, m_Slots, 0, live);
                Array.Clear(m_Slots, live, m_Used - live);
                m_Origin += m_First;
                m_Used = live;
                m_First = 0;
            }

            /// <summary>The kept agents, in id order.</summary>
            public IEnumerable<TrafficAgent> KeptAgents()
            {
                for (int i = m_First; i < m_Used; i++)
                {
                    if (m_Slots[i] != null)
                    {
                        yield return m_Slots[i];
                    }
                }
            }

            /// <summary>Every id from 0, forgotten ones as bare finished agents (tests and tools; the game reads ids).</summary>
            public IEnumerator<TrafficAgent> GetEnumerator()
            {
                for (int id = 0; id < Count; id++)
                {
                    yield return this[id];
                }
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
