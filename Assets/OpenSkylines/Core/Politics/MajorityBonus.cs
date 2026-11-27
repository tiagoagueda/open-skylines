using System;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// A majority bonus (prime majoritaire): the list in first place takes a
    /// share of the seats outright, and every list, the winner included,
    /// shares the rest proportionally. French municipal elections give half
    /// the seats (Code électoral, L262): the half is rounded up when there are
    /// more than four seats and down when there are fewer. The game holds one
    /// round, so the list with most votes always gets the bonus (in France,
    /// an absolute majority in the first round or most votes in the second).
    /// </summary>
    public static class MajorityBonus
    {
        /// <summary>Seats the winning list takes as a bonus: <paramref name="shareBp"/> of <paramref name="seats"/>, rounded as L262 does.</summary>
        public static int BonusSeats(int seats, int shareBp)
        {
            if (seats < 0 || shareBp < 0 || shareBp > 10_000)
            {
                throw new ArgumentOutOfRangeException(seats < 0 ? nameof(seats) : nameof(shareBp));
            }

            long scaled = (long)seats * shareBp;
            long whole = scaled / 10_000;
            bool fraction = scaled % 10_000 != 0;
            return (int)(fraction && seats > 4 ? whole + 1 : whole);
        }

        /// <summary>
        /// The list that gets the bonus: the most votes; level leaders are
        /// settled by the seed (the French law picks the list with the oldest
        /// average age, which the game does not know). -1 when no list has a vote.
        /// </summary>
        public static int Winner(long[] votes, uint seed)
        {
            long most = 0;
            int leaders = 0;
            foreach (long v in votes)
            {
                if (v > most) { most = v; leaders = 1; }
                else if (v == most && v > 0) { leaders++; }
            }

            if (leaders == 0)
            {
                return -1;
            }

            int pick = (int)(seed % (uint)leaders);
            for (int i = 0; i < votes.Length; i++)
            {
                if (votes[i] == most && pick-- == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Seats per list with the bonus: the winner's bonus, plus the rest
        /// shared by <paramref name="proportional"/> (votes, seats) => seats per
        /// list, which applies the body's own method and threshold.
        /// </summary>
        public static int[] Allocate(long[] votes, int seats, int shareBp, uint seed, Func<long[], int, int[]> proportional)
        {
            if (votes == null) throw new ArgumentNullException(nameof(votes));
            if (proportional == null) throw new ArgumentNullException(nameof(proportional));

            int winner = Winner(votes, seed);
            int bonus = winner < 0 ? 0 : BonusSeats(seats, shareBp);
            int[] result = proportional(votes, seats - bonus);
            if (winner >= 0)
            {
                result[winner] += bonus;
            }

            return result;
        }
    }
}
