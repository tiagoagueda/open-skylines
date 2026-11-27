using System;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// What migrants see of one neighbouring municipality (issue #271): how
    /// many live there, how many of them are out of work and how good life is.
    /// </summary>
    public struct NeighbourOutlook
    {
        public int Population;

        /// <summary>Unemployment there, in tenths of a percent.</summary>
        public int UnemploymentPermille;

        /// <summary>Quality of life there, 0 to 100.</summary>
        public int QualityOfLife;
    }

    /// <summary>
    /// The neighbouring municipalities as migrants see them. The coarse
    /// neighbour simulation (issue #334) provides this; until it does,
    /// <see cref="NoNeighbours"/> stands in and migration compares with
    /// outside only (<c>PeopleSettings</c>). Implementations must be
    /// deterministic and list the neighbours in a fixed order.
    /// </summary>
    public interface INeighbourOutlooks
    {
        int Count { get; }

        NeighbourOutlook Get(int index);
    }

    /// <summary>No neighbours: migration compares with outside only.</summary>
    public sealed class NoNeighbours : INeighbourOutlooks
    {
        public int Count => 0;

        public NeighbourOutlook Get(int index) => throw new ArgumentOutOfRangeException(nameof(index));
    }

    /// <summary>
    /// How the city compares with its neighbours for people deciding where to
    /// live (issue #271). Newcomers weigh the city against a mix of the wider
    /// country (<c>PeopleSettings</c>) and the neighbours; households
    /// already here are more or less likely to leave as the neighbours are
    /// better or worse than the city. Pure integer rules, so deterministic.
    /// </summary>
    public static class NeighbourMigration
    {
        /// <summary>Share, in percent, of the neighbours in what newcomers compare with; the rest is the wider country.</summary>
        public const int NeighbourWeightPercent = 50;

        /// <summary>Bounds of <see cref="LeaveChancePercent"/>.</summary>
        public const int MinLeavePercent = 50;

        public const int MaxLeavePercent = 200;

        /// <summary>
        /// The neighbours together, weighted by population. False when there
        /// are none, or none with people.
        /// </summary>
        public static bool TryAverage(INeighbourOutlooks neighbours, out NeighbourOutlook average)
        {
            average = default;
            if (neighbours == null)
            {
                return false;
            }

            long people = 0;
            long unemployment = 0;
            long quality = 0;
            for (int i = 0; i < neighbours.Count; i++)
            {
                NeighbourOutlook n = neighbours.Get(i);
                if (n.Population <= 0)
                {
                    continue;
                }

                people += n.Population;
                unemployment += (long)n.Population * n.UnemploymentPermille;
                quality += (long)n.Population * n.QualityOfLife;
            }

            if (people == 0)
            {
                return false;
            }

            average = new NeighbourOutlook
            {
                Population = (int)Math.Min(people, int.MaxValue),
                UnemploymentPermille = (int)(unemployment / people),
                QualityOfLife = (int)(quality / people),
            };
            return true;
        }

        /// <summary>
        /// What newcomers compare the city with: outside (the settings) alone
        /// without neighbours, otherwise a mix of outside and the neighbours.
        /// </summary>
        public static void Reference(int outsideUnemploymentPermille, int outsideQualityOfLife, INeighbourOutlooks neighbours,
            out int unemploymentPermille, out int qualityOfLife)
        {
            unemploymentPermille = outsideUnemploymentPermille;
            qualityOfLife = outsideQualityOfLife;
            if (!TryAverage(neighbours, out NeighbourOutlook n))
            {
                return;
            }

            unemploymentPermille = Mix(outsideUnemploymentPermille, n.UnemploymentPermille);
            qualityOfLife = Mix(outsideQualityOfLife, n.QualityOfLife);
        }

        static int Mix(int outside, int neighbours) =>
            (outside * (100 - NeighbourWeightPercent) + neighbours * NeighbourWeightPercent) / 100;

        /// <summary>
        /// 0 to 100: how attractive the city is to people deciding where to
        /// live, against what they compare it with (<see cref="Reference"/>).
        /// </summary>
        public static int Attraction(int referenceUnemploymentPermille, int referenceQualityOfLife,
            int unemploymentPermille, int qualityOfLife, int openJobs, int jobSeekers)
        {
            int attraction = 40
                + (referenceUnemploymentPermille - unemploymentPermille) / 4
                + (qualityOfLife - referenceQualityOfLife)
                + (openJobs > jobSeekers ? 30 : 0);
            return Math.Clamp(attraction, 0, 100);
        }

        /// <summary>
        /// The usual chance of a household leaving, in percent (100 = as
        /// without neighbours): up where the neighbours have fewer people out
        /// of work or a better life than this home, down where they are worse.
        /// Each point of quality of life or 4 tenths of a percent of
        /// unemployment counts two percent.
        /// </summary>
        public static int LeaveChancePercent(INeighbourOutlooks neighbours, int unemploymentPermille, int qualityOfLife)
        {
            if (!TryAverage(neighbours, out NeighbourOutlook n))
            {
                return 100;
            }

            int pull = (unemploymentPermille - n.UnemploymentPermille) / 4 + (n.QualityOfLife - qualityOfLife);
            return Math.Clamp(100 + 2 * pull, MinLeavePercent, MaxLeavePercent);
        }

        /// <summary>A monthly leave chance (out of 10 000) scaled by <see cref="LeaveChancePercent"/>.</summary>
        public static int ScaleLeaveChance(int chancePer10000, int percent) =>
            (int)Math.Min(10000L, (long)chancePer10000 * percent / 100);
    }
}
