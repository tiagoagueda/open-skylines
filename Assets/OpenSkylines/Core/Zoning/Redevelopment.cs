using System;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// What a developer weighs before buying a standing building to knock it
    /// down and put up a bigger one (issue #259): how much more floor area the
    /// zone allows on the plot now, how old the building is, how short the city
    /// is of the space it would add, and what the land is worth.
    /// </summary>
    public struct RedevelopmentCase
    {
        /// <summary>Floor area above ground of the building standing, m².</summary>
        public float FloorArea;

        /// <summary>Floor area of the building the zone allows on the plot now, m².</summary>
        public float NewFloorArea;

        /// <summary>Whole years since it went up; negative when unknown (old saves): taken as old enough.</summary>
        public int AgeYears;

        /// <summary>How short the city is of the space the zone's main use needs, thousandths (<see cref="Redevelopment.DemandFromVacancy"/>).</summary>
        public int DemandPermille;

        /// <summary>What the place is worth against the same place clean and dry, thousandths.</summary>
        public int LandValuePermille;

        /// <summary>Anything else that draws or puts off developers there (broadband for offices), thousandths; 1000 is neutral.</summary>
        public int QualityPermille;

        public readonly float Gain => FloorArea <= 0f ? float.PositiveInfinity : NewFloorArea / FloorArea;
    }

    /// <summary>
    /// Redevelopment decisions, pure arithmetic (docs/design/LAND.md,
    /// "Redevelopment"): growth is replacing buildings, not upgrading them in
    /// place. A building is worth redeveloping when the zone now allows a good
    /// deal more floor area on its plot than it has, it has stood long enough,
    /// the city is short of that kind of space and the land is not blighted;
    /// then each day it has a small chance, higher the better the case.
    /// </summary>
    public static class Redevelopment
    {
        /// <summary>The new building must have at least this many times the floor area of the old.</summary>
        public const float MinGain = 1.5f;

        /// <summary>Nobody pulls down a building younger than this, in years.</summary>
        public const int MinAgeYears = 15;

        /// <summary>
        /// Least demand worth building for: with <see cref="HealthyVacancyPermille"/>
        /// at 10 %, a vacancy of 5 % or less.
        /// </summary>
        public const int MinDemandPermille = 500;

        /// <summary>Least land value worth building on, thousandths: blighted land is not redeveloped.</summary>
        public const int MinLandValuePermille = 700;

        /// <summary>A vacancy this high (thousandths) or higher means no demand at all.</summary>
        public const int HealthyVacancyPermille = 100;

        /// <summary>
        /// Chance per day for a building that just meets every threshold at
        /// full demand and land value: about once in ten years. A much better
        /// case is up to <see cref="MaxGainFactor"/> times likelier.
        /// </summary>
        public const float BaseDailyChance = 1f / 3650f;

        /// <summary>How much a large gain multiplies the chance, at most.</summary>
        public const float MaxGainFactor = 3f;

        /// <summary>Most redevelopments a city starts in a day.</summary>
        public const int MaxStartsPerDay = 2;

        /// <summary>
        /// Demand for a kind of space from how much of it stands empty:
        /// 1000 with none empty, falling to 0 at <see cref="HealthyVacancyPermille"/>.
        /// No space at all is no evidence of demand: 0.
        /// </summary>
        public static int DemandFromVacancy(int vacant, int total)
        {
            if (total <= 0) return 0;
            long vacancy = Math.Max(0L, Math.Min(vacant, total)) * 1000L / total;
            return (int)Math.Max(0L, Math.Min(1000L, 1000L - vacancy * 1000L / HealthyVacancyPermille));
        }

        /// <summary>Everything but the gain allows it: old enough, in demand, on land worth building on.</summary>
        public static bool Eligible(int ageYears, int demandPermille, int landValuePermille) =>
            (ageYears < 0 || ageYears >= MinAgeYears) && demandPermille >= MinDemandPermille && landValuePermille >= MinLandValuePermille;

        /// <summary>Whether pulling it down for a bigger building is worth it at all.</summary>
        public static bool Worthwhile(in RedevelopmentCase c) =>
            c.NewFloorArea > 0f && c.Gain >= MinGain && Eligible(c.AgeYears, c.DemandPermille, c.LandValuePermille);

        /// <summary>
        /// Chance today that a developer starts on it: 0 when not worthwhile,
        /// else the base chance scaled by the gain, the demand, the land value
        /// and the quality of the place. Never more than <see cref="UpperChance"/>.
        /// </summary>
        public static float DailyChance(in RedevelopmentCase c)
        {
            if (!Worthwhile(c)) return 0f;
            float gain = Math.Min(MaxGainFactor, c.Gain / MinGain);
            return UpperChance(c.DemandPermille, c.LandValuePermille, c.QualityPermille) * gain / MaxGainFactor;
        }

        /// <summary>The chance for the best possible gain: an upper bound to roll against before working the gain out.</summary>
        public static float UpperChance(int demandPermille, int landValuePermille, int qualityPermille) =>
            BaseDailyChance * MaxGainFactor * Clamp(demandPermille, 0, 1000) / 1000f * Clamp(landValuePermille, 0, 1000) / 1000f
            * Clamp(qualityPermille, 0, 2000) / 1000f;

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
