using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// A place where vehicles were taken off the road to break a gridlock: the
    /// junction they were waiting at, grouped with any other within the same
    /// <see cref="GridlockLog.CellMetres"/> square, so one jammed crossing is one
    /// spot however its lanes are numbered.
    /// </summary>
    public struct GridlockSpot
    {
        /// <summary>The square it is in (see <see cref="GridlockLog.KeyOf"/>): the same across road edits and loads.</summary>
        public long Key;

        /// <summary>Where it is: the first junction recorded in the square.</summary>
        public float X, Y, Z;

        /// <summary>Vehicles taken off here, whether they try again later or not.</summary>
        public int TakenOff;

        /// <summary>Of those, trips given up for good (no retries left, or no way on).</summary>
        public int GivenUp;

        /// <summary>Movement-clock ticks of the first and the last removal here.</summary>
        public ulong FirstTick, LastTick;
    }

    /// <summary>Removals since the last report, for a notification.</summary>
    public struct GridlockReport
    {
        /// <summary>Vehicles taken off since the last report, and how many of those gave up.</summary>
        public int TakenOff, GivenUp;

        /// <summary>Spots with removals since the last report.</summary>
        public int Places;

        /// <summary>The spot with the most removals since the last report (the lowest key on a tie).</summary>
        public GridlockSpot Worst;

        /// <summary>Removals at <see cref="Worst"/> since the last report.</summary>
        public int AtWorst;
    }

    /// <summary>
    /// What traffic does about trips taken off the road in a gridlock, and the
    /// record of where it happened (docs/design/TRAFFIC.md, "Gridlock").
    ///
    /// <para><b>Retries.</b> A trip taken off waits <see cref="RetryDelayTicks"/>
    /// times the attempt (1, 2, then 3 minutes of the movement clock) and goes
    /// again from where it was taken off, up to <see cref="MaxRetries"/> times;
    /// after that it is given up. Only the movement clock and the trip's own
    /// count decide, so every run of a city retries alike.</para>
    ///
    /// <para><b>Spots.</b> Every removal is added to the spot of its junction;
    /// spots with no removal for <see cref="MemoryTicks"/> are forgotten. The
    /// log is saved with the traffic (<see cref="Write"/>), in key order.</para>
    /// </summary>
    public sealed class GridlockLog
    {
        /// <summary>Times a trip taken off in a gridlock goes again before it is given up.</summary>
        public const int MaxRetries = 3;

        /// <summary>The wait before the first retry; the n-th waits n times this.</summary>
        public const ulong RetryDelayTicks = 60UL * SimConstants.TicksPerSecond;

        /// <summary>A spot with no removal for this long (an hour of the movement clock) is forgotten.</summary>
        public const ulong MemoryTicks = 60UL * 60 * SimConstants.TicksPerSecond;

        /// <summary>Junctions in the same square of this side are one spot.</summary>
        public const float CellMetres = 24f;

        readonly SortedDictionary<long, GridlockSpot> m_Spots = new SortedDictionary<long, GridlockSpot>();

        /// <summary>Whether a trip taken off <paramref name="retriesSoFar"/> times before may try again.</summary>
        public static bool MayRetry(int retriesSoFar) => retriesSoFar < MaxRetries;

        /// <summary>Ticks a trip waits before its <paramref name="attempt"/>-th retry (1 for the first).</summary>
        public static ulong RetryDelay(int attempt) => (ulong)Math.Max(1, attempt) * RetryDelayTicks;

        /// <summary>The square a point is in, as one number.</summary>
        public static long KeyOf(float x, float z)
        {
            long cx = (long)Math.Floor(x / CellMetres);
            long cz = (long)Math.Floor(z / CellMetres);
            return (cx << 32) ^ (cz & 0xFFFFFFFFL);
        }

        /// <summary>The spots remembered now, in key order.</summary>
        public IEnumerable<GridlockSpot> Spots => m_Spots.Values;

        public int Count => m_Spots.Count;

        /// <summary>Goes up with every change, so a map can tell when to draw again.</summary>
        public int Revision { get; private set; }

        /// <summary>Notes a vehicle taken off at a junction at (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>).</summary>
        public void Record(float x, float y, float z, bool givenUp, ulong tick)
        {
            long key = KeyOf(x, z);
            if (!m_Spots.TryGetValue(key, out GridlockSpot spot))
            {
                spot = new GridlockSpot { Key = key, X = x, Y = y, Z = z, FirstTick = tick };
            }

            spot.TakenOff++;
            if (givenUp)
            {
                spot.GivenUp++;
            }

            spot.LastTick = tick;
            m_Spots[key] = spot;
            Revision++;
        }

        /// <summary>Forgets spots with no removal for <see cref="MemoryTicks"/> before <paramref name="tick"/>.</summary>
        public void Forget(ulong tick)
        {
            List<long> old = null;
            foreach (GridlockSpot spot in m_Spots.Values)
            {
                if (tick > spot.LastTick && tick - spot.LastTick > MemoryTicks)
                {
                    (old ??= new List<long>()).Add(spot.Key);
                }
            }

            if (old == null)
            {
                return;
            }

            foreach (long key in old)
            {
                m_Spots.Remove(key);
            }

            Revision++;
        }

        /// <summary>
        /// What happened since the last report: <paramref name="reported"/> holds, per spot,
        /// the removals already reported and the spot's first tick (the caller keeps it; it
        /// is updated here, and forgotten spots leave it). Nothing in the log changes, so reporting or not
        /// never changes the traffic.
        /// </summary>
        public GridlockReport Report(IDictionary<long, (int takenOff, int givenUp, ulong since)> reported)
        {
            var report = new GridlockReport();
            List<long> gone = null;
            foreach (long key in reported.Keys)
            {
                if (!m_Spots.ContainsKey(key))
                {
                    (gone ??= new List<long>()).Add(key);
                }
            }

            if (gone != null)
            {
                foreach (long key in gone)
                {
                    reported.Remove(key);
                }
            }

            foreach (GridlockSpot spot in m_Spots.Values)
            {
                reported.TryGetValue(spot.Key, out (int takenOff, int givenUp, ulong since) before);
                if (before.since != spot.FirstTick)
                {
                    before = default; // forgotten and found again: all of it is new
                }

                int takenOff = spot.TakenOff - before.takenOff;
                if (takenOff <= 0)
                {
                    continue;
                }

                report.TakenOff += takenOff;
                report.GivenUp += Math.Max(0, spot.GivenUp - before.givenUp);
                report.Places++;
                if (takenOff > report.AtWorst)
                {
                    report.AtWorst = takenOff;
                    report.Worst = spot;
                }

                reported[spot.Key] = (spot.TakenOff, spot.GivenUp, spot.FirstTick);
            }

            return report;
        }

        /// <summary>Marks everything in the log as reported, as after a load: nothing old is announced again.</summary>
        public void MarkReported(IDictionary<long, (int takenOff, int givenUp, ulong since)> reported)
        {
            reported.Clear();
            foreach (GridlockSpot spot in m_Spots.Values)
            {
                reported[spot.Key] = (spot.TakenOff, spot.GivenUp, spot.FirstTick);
            }
        }

        /// <summary>A copy, for traffic rebuilt after a road edit (spots are keyed by place, not by junction number).</summary>
        public GridlockLog Clone()
        {
            var copy = new GridlockLog { Revision = Revision };
            foreach (KeyValuePair<long, GridlockSpot> kv in m_Spots)
            {
                copy.m_Spots.Add(kv.Key, kv.Value);
            }

            return copy;
        }

        /// <summary>Writes the spots in key order, so the same log always gives the same bytes.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Spots.Count);
            foreach (GridlockSpot s in m_Spots.Values)
            {
                w.Write(s.Key);
                w.Write(s.X);
                w.Write(s.Y);
                w.Write(s.Z);
                w.Write(s.TakenOff);
                w.Write(s.GivenUp);
                w.Write(s.FirstTick);
                w.Write(s.LastTick);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote.</summary>
        public static GridlockLog Read(BinaryReader r)
        {
            var log = new GridlockLog();
            int count = r.ReadInt32();
            if (count < 0)
            {
                throw new InvalidDataException("The save's gridlock spots have a negative count.");
            }

            for (int i = 0; i < count; i++)
            {
                var s = new GridlockSpot
                {
                    Key = r.ReadInt64(),
                    X = r.ReadSingle(),
                    Y = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    TakenOff = r.ReadInt32(),
                    GivenUp = r.ReadInt32(),
                    FirstTick = r.ReadUInt64(),
                    LastTick = r.ReadUInt64(),
                };
                log.m_Spots[s.Key] = s;
            }

            return log;
        }
    }
}
