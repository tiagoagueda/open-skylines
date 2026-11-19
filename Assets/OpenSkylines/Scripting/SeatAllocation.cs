using System;

namespace OpenSkylines.Scripting
{
    /// <summary>How an elected body's seats are shared out among the lists from their votes.</summary>
    public enum SeatMethod
    {
        /// <summary>Highest averages with divisors 1, 2, 3, ... (Portugal, Spain, most of Europe).</summary>
        DHondt,

        /// <summary>Highest averages with divisors 1, 3, 5, ... (more favourable to small lists).</summary>
        SainteLague,

        /// <summary>Sainte-Laguë with a first divisor of 1.4 (Scandinavia).</summary>
        ModifiedSainteLague,

        /// <summary>Hare quota, then the largest remainders.</summary>
        HareLargestRemainder,
    }

    /// <summary>Who gets a seat when two lists are exactly level for it.</summary>
    public enum SeatTieBreak
    {
        /// <summary>The list with fewer votes in total (Portuguese electoral law); then by lot.</summary>
        FewerVotes,

        /// <summary>The list with more votes in total; then by lot.</summary>
        MoreVotes,

        /// <summary>By lot, drawn from the game's seeded random stream.</summary>
        Lot,
    }

    /// <summary>
    /// Shares out seats from votes. Integer arithmetic only (quotients are
    /// compared by cross-multiplying), and ties are broken by rule and then by
    /// a seeded draw, so every machine gets the same assembly from the same
    /// votes. Politics (M7) calls this after an election; rulesets choose the
    /// method per elected body.
    /// </summary>
    public static class SeatAllocation
    {
        /// <param name="votes">Votes per list, in list order.</param>
        /// <param name="seats">Seats to fill.</param>
        /// <param name="thresholdBp">Share of all valid votes a list needs to take part, in basis points (500 = 5 %).</param>
        /// <param name="seed">Seed for ties that only a draw can settle.</param>
        /// <returns>Seats per list, in list order.</returns>
        public static int[] Allocate(SeatMethod method, long[] votes, int seats, int thresholdBp = 0, SeatTieBreak tieBreak = SeatTieBreak.FewerVotes, uint seed = 1)
        {
            if (votes == null)
            {
                throw new ArgumentNullException(nameof(votes));
            }

            if (seats < 0 || thresholdBp < 0 || thresholdBp > 10_000)
            {
                throw new ArgumentOutOfRangeException(seats < 0 ? nameof(seats) : nameof(thresholdBp));
            }

            long total = 0;
            foreach (long v in votes)
            {
                if (v < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(votes), "votes cannot be negative");
                }

                total += v;
            }

            var eligible = new bool[votes.Length];
            bool any = false;
            for (int i = 0; i < votes.Length; i++)
            {
                // votes / total >= threshold, without division.
                eligible[i] = votes[i] > 0 && votes[i] * 10_000 >= (long)thresholdBp * total;
                any |= eligible[i];
            }

            var result = new int[votes.Length];
            if (!any || seats == 0)
            {
                return result;
            }

            var random = new Unity.Mathematics.Random(seed == 0 ? 1u : seed);
            if (method == SeatMethod.HareLargestRemainder)
            {
                return LargestRemainder(votes, eligible, seats, tieBreak, ref random);
            }

            for (int seat = 0; seat < seats; seat++)
            {
                int best = -1;
                for (int i = 0; i < votes.Length; i++)
                {
                    if (!eligible[i])
                    {
                        continue;
                    }

                    if (best < 0)
                    {
                        best = i;
                        continue;
                    }

                    // Compare votes[i] / div(i) with votes[best] / div(best).
                    long left = votes[i] * Divisor(method, result[best]);
                    long right = votes[best] * Divisor(method, result[i]);
                    if (left > right || (left == right && WinsTie(i, best, votes, tieBreak, ref random)))
                    {
                        best = i;
                    }
                }

                result[best]++;
            }

            return result;
        }

        /// <summary>The divisor for a list that already holds <paramref name="held"/> seats, scaled by 5 so the 1.4 of modified Sainte-Laguë is whole.</summary>
        static long Divisor(SeatMethod method, int held)
        {
            switch (method)
            {
                case SeatMethod.DHondt: return 5L * (held + 1);
                case SeatMethod.SainteLague: return 5L * (2 * held + 1);
                case SeatMethod.ModifiedSainteLague: return held == 0 ? 7 : 5L * (2 * held + 1);
                default: throw new ArgumentOutOfRangeException(nameof(method));
            }
        }

        /// <summary>True when challenger <paramref name="a"/> beats the current holder <paramref name="b"/> on a level quotient.</summary>
        static bool WinsTie(int a, int b, long[] votes, SeatTieBreak rule, ref Unity.Mathematics.Random random)
        {
            if (rule == SeatTieBreak.FewerVotes && votes[a] != votes[b])
            {
                return votes[a] < votes[b];
            }

            if (rule == SeatTieBreak.MoreVotes && votes[a] != votes[b])
            {
                return votes[a] > votes[b];
            }

            return random.NextBool();
        }

        static int[] LargestRemainder(long[] votes, bool[] eligible, int seats, SeatTieBreak tieBreak, ref Unity.Mathematics.Random random)
        {
            long total = 0;
            for (int i = 0; i < votes.Length; i++)
            {
                if (eligible[i])
                {
                    total += votes[i];
                }
            }

            var result = new int[votes.Length];
            var remainder = new long[votes.Length];
            int given = 0;
            for (int i = 0; i < votes.Length; i++)
            {
                if (!eligible[i])
                {
                    continue;
                }

                // votes * seats / total, with the remainder kept exact over the common denominator total.
                long scaled = votes[i] * seats;
                result[i] = (int)(scaled / total);
                remainder[i] = scaled % total;
                given += result[i];
            }

            var taken = new bool[votes.Length];
            for (; given < seats; given++)
            {
                int best = -1;
                for (int i = 0; i < votes.Length; i++)
                {
                    if (!eligible[i] || taken[i])
                    {
                        continue;
                    }

                    if (best < 0 || remainder[i] > remainder[best] || (remainder[i] == remainder[best] && WinsTie(i, best, votes, tieBreak, ref random)))
                    {
                        best = i;
                    }
                }

                if (best < 0)
                {
                    // More seats left than lists (only with tiny vote counts): start a new round of remainders.
                    Array.Clear(taken, 0, taken.Length);
                    given--;
                    continue;
                }

                taken[best] = true;
                result[best]++;
            }

            return result;
        }
    }
}
