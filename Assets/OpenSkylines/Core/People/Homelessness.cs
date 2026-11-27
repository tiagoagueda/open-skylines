namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Homelessness as a lasting state (issue #268): a household without a
    /// home stays in the city, sleeping rough or in a shelter, keeps looking
    /// for a home every month (<see cref="HomeMoving"/>), and only some leave.
    /// Pure rules: <c>HouseholdMonthSystem</c> hands out the city's shelter
    /// beds (<c>IShelters</c>) and applies them.
    /// </summary>
    public static class Homelessness
    {
        /// <summary>Where a household without a home spends its nights.</summary>
        public enum State : byte
        {
            /// <summary>It has a home.</summary>
            Housed = 0,

            /// <summary>Homeless, with no shelter bed.</summary>
            RoughSleeping = 1,

            /// <summary>Homeless, in a shelter bed this month.</summary>
            Sheltered = 2,
        }

        /// <summary>Months of rough sleeping after which the household that is still here has made the city its own and rarely leaves.</summary>
        public const int LongTermMonths = 6;

        /// <summary>Monthly chance, out of 10 000, that a household sleeping rough leaves the city in its first months.</summary>
        public const int RoughSleepingLeavePer10000 = 1000;

        /// <summary>Monthly chance, out of 10 000, that a long-term rough sleeper leaves.</summary>
        public const int LongTermLeavePer10000 = 300;

        /// <summary>Monthly chance, out of 10 000, that a sheltered household leaves.</summary>
        public const int ShelteredLeavePer10000 = 200;

        /// <summary>Satisfaction (0 to 100) sleeping rough, and in a shelter.</summary>
        public const int RoughSleepingSatisfaction = 5;

        public const int ShelteredSatisfaction = 20;

        /// <summary>Health target taken off each member every month, sleeping rough and in a shelter.</summary>
        public const int RoughSleepingHealthPenalty = 15;

        public const int ShelteredHealthPenalty = 5;

        /// <summary>Extra monthly chance, out of 10 000, that a worker sleeping rough loses the job (on top of the usual).</summary>
        public const int RoughSleepingJobLossPer10000 = 300;

        /// <summary>The state of a household: housed, sleeping rough or sheltered.</summary>
        public static State Of(bool homeless, bool sheltered) =>
            !homeless ? State.Housed : sheltered ? State.Sheltered : State.RoughSleeping;

        /// <summary>
        /// Monthly chance, out of 10 000, that a homeless household leaves the
        /// city: none on notice after an eviction, little in a shelter, more
        /// sleeping rough, less again once it has slept rough here for
        /// <see cref="LongTermMonths"/>.
        /// </summary>
        public static int LeaveChancePer10000(State state, int homelessMonths, bool onNotice)
        {
            if (onNotice || state == State.Housed) return 0;
            if (state == State.Sheltered) return ShelteredLeavePer10000;
            return homelessMonths >= LongTermMonths ? LongTermLeavePer10000 : RoughSleepingLeavePer10000;
        }

        /// <summary>Satisfaction of a homeless household, 0 to 100.</summary>
        public static int Satisfaction(State state) =>
            state == State.Sheltered ? ShelteredSatisfaction : RoughSleepingSatisfaction;

        /// <summary>Health target taken off each member this month.</summary>
        public static int HealthPenalty(State state) => state switch
        {
            State.RoughSleeping => RoughSleepingHealthPenalty,
            State.Sheltered => ShelteredHealthPenalty,
            _ => 0,
        };

        /// <summary>Extra monthly job loss chance, out of 10 000, for its workers.</summary>
        public static int ExtraJobLossPer10000(State state) =>
            state == State.RoughSleeping ? RoughSleepingJobLossPer10000 : 0;

        /// <summary>One more month homeless, stopping at 255.</summary>
        public static byte NextMonth(byte homelessMonths) => homelessMonths >= byte.MaxValue ? byte.MaxValue : (byte)(homelessMonths + 1);

        /// <summary>
        /// Whether a homeless household of <paramref name="people"/> gets a
        /// shelter bed for each of them from the <paramref name="bedsLeft"/>
        /// still free this month, which it then takes. Households are offered
        /// beds in household id order; a household is never split, so one
        /// too big for the beds left goes without and a smaller one after it
        /// may still fit.
        /// </summary>
        public static bool TryShelter(int people, ref int bedsLeft)
        {
            if (people <= 0 || people > bedsLeft) return false;
            bedsLeft -= people;
            return true;
        }
    }
}
