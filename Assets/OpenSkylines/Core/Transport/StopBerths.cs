using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transport
{
    /// <summary>
    /// The bays of a bus stop: how many buses it takes at once, and whether
    /// they stand in the traffic lane at the kerb or off the carriageway, in a
    /// lay-by or an interchange (see docs/TRANSIT.md, "Stops and bays").
    /// A kerbside stop's bays are on one side of the street, so buses going
    /// the other way have their own; a lay-by's or interchange's are shared
    /// by buses coming from either way. A bus that finds every bay taken
    /// waits, doors shut, until one is free, first come first served.
    /// </summary>
    public readonly struct StopBerths
    {
        /// <summary>Buses that can stand at once; 0 for no limit (stops the game knows nothing of, and stations, where trains keep to their blocks).</summary>
        public readonly int Bays;

        /// <summary>Whether the bays are off the carriageway: a bus there leaves the traffic lane free, and waits for a gap to pull out again.</summary>
        public readonly bool OffStreet;

        /// <summary>How people board there (a bus rapid transit station's level platform and ticket gates, #421).</summary>
        public readonly Transit.StopBoarding Boarding;

        public StopBerths(int bays, bool offStreet) : this(bays, offStreet, default)
        {
        }

        public StopBerths(int bays, bool offStreet, Transit.StopBoarding boarding)
        {
            Bays = Math.Max(0, bays);
            OffStreet = offStreet;
            Boarding = boarding;
        }

        /// <summary>No limit: any number of buses stand at once.</summary>
        public static readonly StopBerths Unlimited = new StopBerths(0, false);

        public bool Limited => Bays > 0;

        /// <summary>
        /// Seconds a bus leaving an off-street bay waits for a gap in the
        /// traffic to pull out again (re-entry delay, TCRP Report 165,
        /// chapter 6: a few seconds in town traffic).
        /// </summary>
        public const float PullOutSeconds = 5f;

        /// <summary>Metres between two buses standing one behind the other in a row of bays, or queuing for one.</summary>
        public const float GapMetres = 2f;

        /// <summary>The bays of a stop of this type: its stop bays (at least one for a stop), or no limit for anything else.</summary>
        public static StopBerths Of(TransportFacilityType type)
        {
            if (type == null || type.Kind != TransportFacilityKind.BusStop)
            {
                return Unlimited;
            }

            return new StopBerths(Math.Max(1, type.StopBays), type.OffStreet, new Transit.StopBoarding(type.LevelBoarding, type.OffBoardFares));
        }

        /// <summary>The lowest-numbered bay not in <paramref name="taken"/>, or -1 when all <paramref name="bays"/> are.</summary>
        public static int FreeBay(int bays, ICollection<int> taken)
        {
            for (int b = 0; b < bays; b++)
            {
                if (!taken.Contains(b))
                {
                    return b;
                }
            }

            return -1;
        }

        /// <summary>
        /// The order buses waiting for a bay are let in: who came first, then by
        /// line number and the bus's place in its line, so it replays the same.
        /// </summary>
        public static int CompareWaiting((ulong since, int line, int run) a, (ulong since, int line, int run) b)
        {
            int c = a.since.CompareTo(b.since);
            if (c != 0) return c;
            c = a.line.CompareTo(b.line);
            return c != 0 ? c : a.run.CompareTo(b.run);
        }

        /// <summary>
        /// Metres back along the kerb from the stop's point where a bus stands:
        /// the first bay at the stop, each further bay one bus and a gap behind,
        /// and a bus waiting for a bay behind them all, in its place in the queue.
        /// </summary>
        public static float StandBack(int bay, int bays, int queued, float busLength)
        {
            float pitch = busLength + GapMetres;
            return bay >= 0 ? bay * pitch : (Math.Max(1, bays) + Math.Max(0, queued)) * pitch;
        }
    }
}
