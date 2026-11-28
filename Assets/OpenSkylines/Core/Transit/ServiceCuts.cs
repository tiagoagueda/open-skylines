using System;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Public transport under a budget cut (issue #567, docs/TRANSIT.md "Money"): when the
    /// transport department can pay only part of its costs (its service level, basis points,
    /// <c>MunicipalBudget.ServiceLevelBp</c>), the lines run that much of their service, by
    /// longer headways in proportion: at 80 % a 10-minute service runs every 12.5 minutes.
    /// Never below <see cref="FloorBp"/>, so a line still runs (four times as far apart at
    /// worst). Integer arithmetic, so every machine stretches alike.
    /// </summary>
    public static class ServiceCuts
    {
        /// <summary>The full service, basis points.</summary>
        public const int FullBp = 10_000;

        /// <summary>The least service a cut leaves: a quarter.</summary>
        public const int FloorBp = 2_500;

        /// <summary>The service the lines run at a department's service level: within <see cref="FloorBp"/> and <see cref="FullBp"/>.</summary>
        public static int LevelBp(int departmentLevelBp) => Math.Max(FloorBp, Math.Min(FullBp, departmentLevelBp));

        /// <summary>
        /// A timetable's headway, seconds, at a service level (basis points): longer in proportion,
        /// rounded up to the second. 0 or less (no service) stays as it is.
        /// </summary>
        public static int Headway(int headwaySeconds, int levelBp)
        {
            int level = LevelBp(levelBp);
            if (headwaySeconds <= 0 || level >= FullBp)
            {
                return headwaySeconds;
            }

            long stretched = ((long)headwaySeconds * FullBp + level - 1) / level;
            return (int)Math.Min(int.MaxValue, stretched);
        }

        /// <summary>Whether a level cuts the service at all.</summary>
        public static bool Cuts(int levelBp) => LevelBp(levelBp) < FullBp;
    }
}
