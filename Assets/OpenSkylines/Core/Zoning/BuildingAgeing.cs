using System;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>How a building looks after: from its condition and whether it stands abandoned (<see cref="BuildingAgeing.LevelOf"/>).</summary>
    public enum ConditionLevel : byte
    {
        /// <summary>Kept up: <see cref="BuildingAgeing.WornBelow"/> or better.</summary>
        Good = 0,

        /// <summary>Showing its age: owners start to think about renovating.</summary>
        Worn = 1,

        /// <summary>Neglected: below <see cref="BuildingAgeing.DerelictBelow"/>, less attractive to live or work in.</summary>
        Derelict = 2,

        /// <summary>Empty and left to rot: nobody lives or works in it.</summary>
        Abandoned = 3,
    }

    /// <summary>
    /// What a building's owner faces in a month (issue #269): how old the
    /// building is, how full, what the land is worth and how short the city is
    /// of the space it offers.
    /// </summary>
    public struct AgeingCase
    {
        /// <summary>Condition now, thousandths (1000 as new).</summary>
        public int ConditionPermille;

        /// <summary>Whole years since it went up or was last renovated; negative when unknown.</summary>
        public int AgeYears;

        /// <summary>Share of its homes (or premises) in use, thousandths.</summary>
        public int OccupiedPermille;

        /// <summary>What the place is worth against the same place clean and dry, thousandths.</summary>
        public int LandValuePermille;

        /// <summary>How short the city is of the space it offers, thousandths (<see cref="Redevelopment.DemandFromVacancy"/>).</summary>
        public int DemandPermille;

        /// <summary>The municipality's encouragement to renovate (tax reductions, subsidies), thousandths; 1000 is none.</summary>
        public int IncentivePermille;

        /// <summary>Whether it stands abandoned.</summary>
        public bool Abandoned;

        /// <summary>Whether it has homes or shops inside a tanker terminal's safety distance (issue #428): it wears faster and nobody renovates it.</summary>
        public bool InSafetyZone;
    }

    /// <summary>
    /// Ageing, renovation, dereliction and abandonment, pure arithmetic
    /// (issue #269; docs/design/LAND.md, "Ageing and renovation"). Every
    /// building has a condition from 0 to 1000 that wears a little each month,
    /// faster when it is old, half empty or on blighted land. Once worn, its
    /// owner may renovate it when that pays (the land is worth it and people
    /// want the space), which makes it as new. Neglected ones fall derelict,
    /// which makes them less attractive, and at the bottom they are abandoned:
    /// emptied, until the land is worth bringing them back or a developer
    /// replaces them (<see cref="Redevelopment"/>).
    /// </summary>
    public static class BuildingAgeing
    {
        /// <summary>A new or just renovated building.</summary>
        public const int Full = 1000;

        /// <summary>Below this a building is worn and its owner may renovate it.</summary>
        public const int WornBelow = 600;

        /// <summary>Below this a building is derelict.</summary>
        public const int DerelictBelow = 300;

        /// <summary>Below this a building is abandoned, full or not.</summary>
        public const int AbandonBelow = 100;

        /// <summary>
        /// Wear every month, thousandths: about 2.4 % a year, so an unrenovated
        /// building turns worn after some 17 years and derelict after some 29.
        /// </summary>
        public const int BaseDecayPerMonth = 2;

        /// <summary>Extra wear a month for every <see cref="OldAgeYears"/> of age, up to <see cref="MaxAgeDecay"/>.</summary>
        public const int OldAgeYears = 40;

        public const int MaxAgeDecay = 2;

        /// <summary>Extra wear a month when less than half of it is in use: nobody keeps it up.</summary>
        public const int EmptyDecay = 2;

        /// <summary>Extra wear a month on blighted land (below <see cref="Redevelopment.MinLandValuePermille"/>).</summary>
        public const int BlightDecay = 1;

        /// <summary>
        /// Extra wear a month for homes and shops inside a tanker terminal's safety distance (issue #428):
        /// with the base wear and the blight there, a new building goes derelict in some 6 years and is abandoned in some 8.
        /// </summary>
        public const int SafetyZoneDecay = 6;

        /// <summary>Owners do not renovate on land worth less than this, thousandths.</summary>
        public const int RenovateMinLandValuePermille = 500;

        /// <summary>Nor when the city wants so little of the space, thousandths.</summary>
        public const int RenovateMinDemandPermille = 100;

        /// <summary>An abandoned building is brought back only when the space is in this much demand, thousandths.</summary>
        public const int RehabilitateMinDemandPermille = Redevelopment.MinDemandPermille;

        /// <summary>Chance a month, out of 10 000, that the owner of a just-worn building renovates it, all else ideal.</summary>
        public const int BaseRenovatePer10000 = 150;

        /// <summary>Chance a month, out of 10 000, that an abandoned building is brought back, all else ideal.</summary>
        public const int BaseRehabilitatePer10000 = 100;

        /// <summary>Condition a building found without one starts at when its age is unknown (old saves, real places).</summary>
        public const int UnknownAgeCondition = 800;

        /// <summary>Lowest condition a building found without one starts at, so that loading never abandons buildings.</summary>
        public const int LowestStartCondition = 400;

        /// <summary>Wear this month, thousandths.</summary>
        public static int MonthlyDecay(in AgeingCase c)
        {
            int decay = BaseDecayPerMonth;
            if (c.AgeYears > 0) decay += Math.Min(MaxAgeDecay, c.AgeYears / OldAgeYears);
            if (c.OccupiedPermille < 500) decay += EmptyDecay;
            if (c.LandValuePermille < Redevelopment.MinLandValuePermille) decay += BlightDecay;
            if (c.InSafetyZone) decay += SafetyZoneDecay;
            return decay;
        }

        /// <summary>The condition a building is taken to have when first looked at: as new, less the wear of its years.</summary>
        public static int InitialCondition(int ageYears)
        {
            if (ageYears < 0) return UnknownAgeCondition;
            long worn = Full - (long)ageYears * 12 * BaseDecayPerMonth;
            return (int)Math.Max(LowestStartCondition, Math.Min(Full, worn));
        }

        /// <summary>
        /// Chance this month, out of 10 000, that the owner renovates it (or,
        /// abandoned, that someone brings it back): none while it is in good
        /// condition or where it would not pay; likelier the worse it is, the
        /// more the land is worth and the more the municipality encourages it.
        /// </summary>
        public static int RenovateChancePer10000(in AgeingCase c)
        {
            int land = Clamp(c.LandValuePermille, 0, 1000);
            int incentive = Clamp(c.IncentivePermille, 0, 5000);
            // Nobody puts money into homes or shops inside a tanker terminal's safety distance (issue #428).
            if (c.InSafetyZone) return 0;
            if (c.Abandoned)
            {
                if (c.DemandPermille < RehabilitateMinDemandPermille || land < Redevelopment.MinLandValuePermille) return 0;
                return (int)((long)BaseRehabilitatePer10000 * land / 1000 * Clamp(c.DemandPermille, 0, 1000) / 1000 * incentive / 1000);
            }

            if (c.ConditionPermille >= WornBelow || land < RenovateMinLandValuePermille || c.DemandPermille < RenovateMinDemandPermille) return 0;
            // Twice as likely by the time it is derelict, three times at the bottom.
            long chance = BaseRenovatePer10000 + (long)BaseRenovatePer10000 * 2 * (WornBelow - Clamp(c.ConditionPermille, 0, WornBelow)) / WornBelow;
            return (int)Math.Min(10000L, chance * land / 1000 * incentive / 1000);
        }

        /// <summary>Whether a building in use goes abandoned: at the very bottom, or derelict with nobody left in it.</summary>
        public static bool ShouldAbandon(int conditionPermille, int occupiedPermille) =>
            conditionPermille < AbandonBelow || (conditionPermille < DerelictBelow && occupiedPermille <= 0);

        /// <summary>
        /// The month for one building, from a random number in [0, 1): it wears,
        /// may be renovated (as new, and no longer abandoned) and may be
        /// abandoned. Returns what happened.
        /// </summary>
        public static AgeingOutcome Step(in AgeingCase c, float roll, out int conditionPermille, out bool abandoned)
        {
            abandoned = c.Abandoned;
            if (roll * 10000f < RenovateChancePer10000(c))
            {
                conditionPermille = Full;
                abandoned = false;
                return c.Abandoned ? AgeingOutcome.Rehabilitated : AgeingOutcome.Renovated;
            }

            conditionPermille = Math.Max(0, Clamp(c.ConditionPermille, 0, Full) - MonthlyDecay(c));
            if (!c.Abandoned && ShouldAbandon(conditionPermille, c.OccupiedPermille))
            {
                abandoned = true;
                return AgeingOutcome.Abandoned;
            }

            return AgeingOutcome.Wore;
        }

        public static ConditionLevel LevelOf(int conditionPermille, bool abandoned) =>
            abandoned ? ConditionLevel.Abandoned
            : conditionPermille < DerelictBelow ? ConditionLevel.Derelict
            : conditionPermille < WornBelow ? ConditionLevel.Worn
            : ConditionLevel.Good;

        /// <summary>
        /// How much the building's state draws people, thousandths: 1000 when
        /// in good condition, falling to 400 at the bottom; nothing abandoned.
        /// </summary>
        public static int AttractionPermille(int conditionPermille, bool abandoned)
        {
            if (abandoned) return 0;
            int c = Clamp(conditionPermille, 0, WornBelow);
            return 400 + 600 * c / WornBelow;
        }

        /// <summary>A home's quality out of 100 (<c>HomeOffer.Quality</c>): 30 at the bottom, 70 as new.</summary>
        public static int HomeQuality(int conditionPermille) => 30 + Clamp(conditionPermille, 0, Full) * 40 / Full;

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>
    /// Which buildings the "clear ruins automatically" option pulls down
    /// (issue #690, <c>GameSetup.ClearRuins</c>): abandoned, burnt-out and
    /// destroyed ones. Not one that is still burning, nor one a disaster
    /// damaged short of destroying it (it stands empty only while it is
    /// repaired), nor protected heritage (only politics pulls that down).
    /// </summary>
    public static class RuinRules
    {
        /// <param name="abandoned"><c>BuildingCondition.Abandoned</c>.</param>
        /// <param name="burntOut">A fire left it a shell.</param>
        /// <param name="burning">It is on fire now.</param>
        /// <param name="underRepair">It has a disaster's damage record: assessed or being repaired.</param>
        /// <param name="destroyed">That damage destroyed it (rebuilt from the ground up).</param>
        /// <param name="heritage">Listed, or in a protected heritage area.</param>
        public static bool ShouldClear(bool abandoned, bool burntOut, bool burning, bool underRepair, bool destroyed, bool heritage)
        {
            if (burning || heritage) return false;
            if (underRepair) return destroyed;
            return abandoned || burntOut;
        }
    }

    /// <summary>What happened to a building in a month (<see cref="BuildingAgeing.Step"/>).</summary>
    public enum AgeingOutcome : byte
    {
        Wore = 0,
        Renovated = 1,
        Abandoned = 2,
        Rehabilitated = 3,
    }
}
