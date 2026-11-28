using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>
    /// What the household and person inspect panels say (issue #89),
    /// Unity-free so it can be tested. The people enums are passed as their
    /// numbers (<c>Activity</c>, <c>HouseholdRole</c>, <c>HouseholdKind</c>,
    /// <c>TripPurpose</c>, <c>Education</c>), in their declared order. Every
    /// text is English marked for translation; the panel translates it.
    /// </summary>
    public static class HouseholdFacts
    {
        /// <summary>What a person does with their days (<c>Activity</c>).</summary>
        public static string Activity(int activity) => activity switch
        {
            0 => Translations.Mark("Under school age"),
            1 => Translations.Mark("At school"),
            2 => Translations.Mark("At university"),
            3 => Translations.Mark("Working"),
            4 => Translations.Mark("Looking for work"),
            _ => Translations.Mark("Retired"),
        };

        /// <summary>A person's place in the household (<c>HouseholdRole</c>).</summary>
        public static string Role(int role) => role switch
        {
            0 => Translations.Mark("household", "Head"),
            1 => Translations.Mark("household", "Partner"),
            2 => Translations.Mark("household", "Child"),
            _ => Translations.Mark("household", "Lodger or relative"),
        };

        /// <summary>The kind of household, as censuses count them (<c>HouseholdKind</c>).</summary>
        public static string Kind(int kind) => kind switch
        {
            0 => Translations.Mark("Single person"),
            1 => Translations.Mark("Couple"),
            2 => Translations.Mark("Couple with children"),
            3 => Translations.Mark("Single parent"),
            _ => Translations.Mark("Shared household"),
        };

        /// <summary>Highest education completed (<c>Education</c>).</summary>
        public static string Education(int education) => education switch
        {
            0 => Translations.Mark("No schooling"),
            1 => Translations.Mark("Basic school"),
            2 => Translations.Mark("Secondary school"),
            _ => Translations.Mark("University"),
        };

        /// <summary>A worker's skill (<c>SkillLevel</c>), in the "skill" context the people panel uses.</summary>
        public static string Skill(int skill) => skill switch
        {
            0 => Translations.Mark("skill", "Basic"),
            1 => Translations.Mark("skill", "Skilled"),
            2 => Translations.Mark("skill", "Professional"),
            _ => Translations.Mark("skill", "Expert"),
        };

        /// <summary>Why someone travels (<c>TripPurpose</c>), as "to ...".</summary>
        public static string Purpose(int purpose) => purpose switch
        {
            0 => Translations.Mark("To work"),
            1 => Translations.Mark("To school"),
            2 => Translations.Mark("Shopping"),
            3 => Translations.Mark("Going out"),
            6 => Translations.Mark("Evacuating"),
            _ => Translations.Mark("Back home"),
        };

        /// <summary>
        /// How happy a household is, 0 to 100. Households start thinking of
        /// leaving below 50 (see <c>HouseholdRules.LeaveChancePer10000</c>).
        /// </summary>
        public static Fact Satisfaction(int satisfaction) =>
            satisfaction >= 60 ? new Fact(Translations.Mark("Happy here"), FactTone.Good)
            : satisfaction >= 50 ? new Fact(Translations.Mark("Settled"), FactTone.Normal)
            : satisfaction >= 30 ? new Fact(Translations.Mark("Unhappy: may move away"), FactTone.Warning)
            : new Fact(Translations.Mark("Very unhappy: likely to leave the city"), FactTone.Bad);

        /// <summary>
        /// How heavy the rent is on the income, as households feel it: under
        /// 30% is easy, over 50% hurts (see <c>HouseholdRules.Satisfaction</c>).
        /// </summary>
        public static FactTone RentTone(long rentCents, long incomeCents)
        {
            if (rentCents <= 0) return FactTone.Normal;
            if (incomeCents <= 0) return FactTone.Bad;
            int share = SharePermille(rentCents, incomeCents);
            return share < 300 ? FactTone.Good : share > 500 ? FactTone.Bad : FactTone.Normal;
        }

        /// <summary>A part of a whole in tenths of a percent (0 when the whole is not positive).</summary>
        public static int SharePermille(long part, long whole) =>
            whole <= 0 ? 0 : (int)System.Math.Min(int.MaxValue, part * 1000L / whole);

        /// <summary>Health 0 to 100: below 40 is poor, below 60 fragile.</summary>
        public static FactTone HealthTone(int health) =>
            health < 40 ? FactTone.Bad : health < 60 ? FactTone.Warning : FactTone.Normal;

        /// <summary>Savings: debt is bad, less than a month of living costs a worry.</summary>
        public static FactTone SavingsTone(long cashCents, long monthlyCostsCents) =>
            cashCents < 0 ? FactTone.Bad : cashCents < monthlyCostsCents ? FactTone.Warning : FactTone.Normal;
    }
}
