using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>One ride on one line: board at a place in the line's round, get off at a later one.</summary>
    public struct TransitLeg
    {
        public int Line;

        /// <summary>Indices into the line's <see cref="TransitLine.RoundStops"/>.</summary>
        public int BoardAt;
        public int AlightAt;

        public TransitLeg(int line, int boardAt, int alightAt)
        {
            Line = line;
            BoardAt = boardAt;
            AlightAt = alightAt;
        }
    }

    /// <summary>
    /// Someone on a public transport trip. They wait at a stop, ride, change
    /// lines, and arrive. Times are movement-clock ticks. A rider takes
    /// <see cref="Count"/> places (1, or a group travelling together).
    /// </summary>
    public sealed class Rider
    {
        /// <summary>The people model's trip, reported back when they arrive.</summary>
        public ulong TripId;

        /// <summary>Places this rider takes on a vehicle.</summary>
        public int Count = 1;

        public readonly List<TransitLeg> Legs = new List<TransitLeg>();
        public int LegIndex;

        /// <summary>Tick they reached the stop of the leg they are on, and tick they set off from home.</summary>
        public ulong WaitingSince;
        public ulong StartTick;

        /// <summary>Seconds still to walk from the last stop to the door, added when they arrive.</summary>
        public float EgressSeconds;

        /// <summary>Ticks spent waiting at stops so far, and vehicles they could not get on.</summary>
        public ulong WaitTicks;
        public int Denied;

        /// <summary>Fare paid so far, cents (for every one of <see cref="Count"/>).</summary>
        public long FarePaidCents;

        public TransitLeg Leg => Legs[LegIndex];
        public bool OnLastLeg => LegIndex >= Legs.Count - 1;
    }

    /// <summary>
    /// The people waiting for each line at each place in its round, first come
    /// first served. A stop served by three lines (or a line both ways) has a
    /// queue for each.
    /// </summary>
    public sealed class StopQueues
    {
        readonly Dictionary<(int line, int index), List<Rider>> m_Queues = new Dictionary<(int, int), List<Rider>>();

        public void Enqueue(Rider rider, ulong tick)
        {
            rider.WaitingSince = tick;
            TransitLeg leg = rider.Leg;
            if (!m_Queues.TryGetValue((leg.Line, leg.BoardAt), out List<Rider> q))
            {
                m_Queues[(leg.Line, leg.BoardAt)] = q = new List<Rider>();
            }

            q.Add(rider);
        }

        /// <summary>People waiting for a line at one place of its round.</summary>
        public int Waiting(int line, int index)
        {
            if (!m_Queues.TryGetValue((line, index), out List<Rider> q))
            {
                return 0;
            }

            int n = 0;
            foreach (Rider r in q)
            {
                n += r.Count;
            }

            return n;
        }

        public IReadOnlyList<Rider> Queue(int line, int index) => m_Queues.TryGetValue((line, index), out List<Rider> q) ? q : (IReadOnlyList<Rider>)Array.Empty<Rider>();

        /// <summary>Everyone waiting for a line anywhere.</summary>
        public int WaitingFor(int line)
        {
            int n = 0;
            foreach (KeyValuePair<(int line, int index), List<Rider>> kv in m_Queues)
            {
                if (kv.Key.line == line)
                {
                    foreach (Rider r in kv.Value)
                    {
                        n += r.Count;
                    }
                }
            }

            return n;
        }

        /// <summary>
        /// Takes the riders waiting for a line at one place of its round that
        /// <paramref name="match"/> picks off the stop; returns how many people they were.
        /// </summary>
        public int RemoveWhere(int line, int index, Predicate<Rider> match)
        {
            if (!m_Queues.TryGetValue((line, index), out List<Rider> q))
            {
                return 0;
            }

            int people = 0;
            for (int i = q.Count - 1; i >= 0; i--)
            {
                if (match(q[i]))
                {
                    people += q[i].Count;
                    q.RemoveAt(i);
                }
            }

            if (q.Count == 0)
            {
                m_Queues.Remove((line, index));
            }

            return people;
        }

        /// <summary>Takes everyone waiting for a line off the stops (the line closed), in a fixed order.</summary>
        public List<Rider> RemoveLine(int line)
        {
            var keys = new List<(int line, int index)>();
            foreach ((int line, int index) k in m_Queues.Keys)
            {
                if (k.line == line)
                {
                    keys.Add(k);
                }
            }

            keys.Sort((a, b) => a.index.CompareTo(b.index));
            var riders = new List<Rider>();
            foreach ((int line, int index) k in keys)
            {
                riders.AddRange(m_Queues[k]);
                m_Queues.Remove(k);
            }

            return riders;
        }

        /// <summary>Riders who have waited longer than <paramref name="maxWaitTicks"/> give up, in queue order.</summary>
        public List<Rider> GiveUp(ulong tick, ulong maxWaitTicks)
        {
            var gone = new List<Rider>();
            var keys = new List<(int line, int index)>(m_Queues.Keys);
            keys.Sort((a, b) => a.line != b.line ? a.line.CompareTo(b.line) : a.index.CompareTo(b.index));
            foreach ((int line, int index) k in keys)
            {
                List<Rider> q = m_Queues[k];
                for (int i = 0; i < q.Count; i++)
                {
                    if (tick - q[i].WaitingSince > maxWaitTicks)
                    {
                        gone.Add(q[i]);
                        q.RemoveAt(i--);
                    }
                }
            }

            return gone;
        }

        /// <summary>The places someone waits at, by line then place in its round (for saving).</summary>
        public List<(int line, int index)> Occupied()
        {
            var keys = new List<(int line, int index)>();
            foreach (KeyValuePair<(int line, int index), List<Rider>> kv in m_Queues)
            {
                if (kv.Value.Count > 0)
                {
                    keys.Add(kv.Key);
                }
            }

            keys.Sort((a, b) => a.line != b.line ? a.line.CompareTo(b.line) : a.index.CompareTo(b.index));
            return keys;
        }

        internal List<Rider> QueueForBoarding(int line, int index) => m_Queues.TryGetValue((line, index), out List<Rider> q) ? q : null;

        public void Clear() => m_Queues.Clear();
    }

    /// <summary>Who is on one vehicle.</summary>
    public sealed class VehicleLoad
    {
        public readonly List<Rider> Riders = new List<Rider>();

        public int Passengers
        {
            get
            {
                int n = 0;
                foreach (Rider r in Riders)
                {
                    n += r.Count;
                }

                return n;
            }
        }
    }

    /// <summary>What happened when a vehicle called at a stop.</summary>
    public struct StopCall
    {
        public int Alighted;
        public int Boarded;

        /// <summary>People left on the stop because the vehicle was full.</summary>
        public int Denied;

        /// <summary>On board as the vehicle leaves.</summary>
        public int Load;

        /// <summary>Seconds the doors were open and the vehicle stood, from <see cref="DwellModel"/>.</summary>
        public float DwellSeconds;
    }

    /// <summary>
    /// How long a vehicle stands at a stop: opening and closing the doors and
    /// pulling out, then the longer of everyone getting off and everyone
    /// getting on, spread over the door channels (TCRP Report 165, chapter 6).
    /// Crowded vehicles board slower: above comfort load each person takes
    /// half as long again.
    /// </summary>
    public static class DwellModel
    {
        /// <summary>Level boarding (issue #421): each person on or off takes this share of the time, and the doors open this much sooner (no kneeling, no ramp).</summary>
        public const float LevelBoardingFactor = 0.8f;
        public const float LevelDoorSavingSeconds = 1.5f;

        /// <summary>Tickets checked off the bus (issue #421): each person boards in this share of the time, at every door.</summary>
        public const float OffBoardFareFactor = 0.75f;

        public static float Seconds(TransitVehicleType type, int alighting, int boarding, int loadBefore) => Seconds(type, alighting, boarding, loadBefore, default);

        /// <summary>
        /// The dwell at a stop with <paramref name="stop"/>'s boarding: at a bus rapid
        /// transit station (level platforms, tickets checked at its gates, #421) people
        /// get on through every door and quicker (TCRP Report 165, chapter 6: off-board
        /// payment and level boarding take a quarter and a fifth off each boarding).
        /// </summary>
        public static float Seconds(TransitVehicleType type, int alighting, int boarding, int loadBefore, in StopBoarding stop)
        {
            float door = stop.LevelBoarding ? Math.Max(2f, type.DoorSeconds - LevelDoorSavingSeconds) : type.DoorSeconds;
            if (alighting <= 0 && boarding <= 0)
            {
                return door;
            }

            float level = stop.LevelBoarding ? LevelBoardingFactor : 1f;
            int channels = stop.OffBoardFares ? Math.Max(1, type.DoorChannels) : type.BoardingChannels;
            float board = boarding * type.BoardSeconds * level * (stop.OffBoardFares ? OffBoardFareFactor : 1f) / channels;
            if (loadBefore > type.ComfortCapacity)
            {
                board *= 1.5f;
            }

            float alight = alighting * type.AlightSeconds * level / Math.Max(1, type.DoorChannels);
            return door + Math.Max(board, alight);
        }

        /// <summary>Dwell a timetable allows per stop for an ordinary call (a few people on and off), seconds.</summary>
        public static float PlannedSeconds(TransitVehicleType type) => Seconds(type, 2, 3, 0);
    }

    /// <summary>
    /// A vehicle calling at a stop: those whose leg ends here get off, then
    /// those waiting for this line here get on, first come first served, up to
    /// the vehicle's capacity. Riders stay together (a sampled rider of
    /// several trips boards whole or not at all, so loads stay honest).
    /// </summary>
    public static class Boarding
    {
        public static StopCall Serve(TransitVehicleType type, VehicleLoad load, StopQueues queues, int line, int roundIndex, ulong tick,
            List<Rider> alightedOut, List<Rider> boardedOut = null, StopBoarding stop = default)
        {
            var call = new StopCall();
            int before = load.Passengers;
            for (int i = 0; i < load.Riders.Count; i++)
            {
                Rider r = load.Riders[i];
                if (r.Leg.AlightAt == roundIndex)
                {
                    call.Alighted += r.Count;
                    alightedOut.Add(r);
                    load.Riders.RemoveAt(i--);
                }
            }

            int onBoard = before - call.Alighted;
            List<Rider> q = queues.QueueForBoarding(line, roundIndex);
            if (q != null)
            {
                int i = 0;
                while (i < q.Count)
                {
                    Rider r = q[i];
                    if (onBoard + r.Count > type.Capacity)
                    {
                        call.Denied += r.Count;
                        r.Denied++;
                        i++;
                        continue;
                    }

                    q.RemoveAt(i);
                    r.WaitTicks += tick - r.WaitingSince;
                    onBoard += r.Count;
                    call.Boarded += r.Count;
                    load.Riders.Add(r);
                    boardedOut?.Add(r);
                }
            }

            call.Load = onBoard;
            call.DwellSeconds = DwellModel.Seconds(type, call.Alighted, call.Boarded, before, stop);
            return call;
        }
    }

    /// <summary>How people board at a stop (issue #421): from a level platform, and with tickets checked off the vehicle (a bus rapid transit station). The default is a kerbside stop.</summary>
    public readonly struct StopBoarding
    {
        public readonly bool LevelBoarding;
        public readonly bool OffBoardFares;

        public StopBoarding(bool levelBoarding, bool offBoardFares)
        {
            LevelBoarding = levelBoarding;
            OffBoardFares = offBoardFares;
        }

        public bool Any => LevelBoarding || OffBoardFares;
    }
}
