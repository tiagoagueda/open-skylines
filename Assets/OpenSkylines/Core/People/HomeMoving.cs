namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Households moving within the city (issue #266): why a household looks
    /// for another home, how likely it is to look in a month, and whether a
    /// home it found is better than the one it has. Also the notice an evicted
    /// household gets before it gives up on the city. Pure rules: the
    /// simulation (<c>HouseholdMonthSystem</c>, <c>HouseholdOps.LoseHome</c>)
    /// asks the housing market and applies them.
    /// </summary>
    public static class HomeMoving
    {
        /// <summary>Random stream for the monthly decision to look for another home ("PEO" M).</summary>
        public const uint StreamId = 0x50454F4Du;

        /// <summary>
        /// Months an evicted household keeps looking for a home in the city
        /// before it may leave: it does not leave while on notice.
        /// </summary>
        public const int EvictionNoticeMonths = 2;

        /// <summary>Days after moving in before a household looks again (about half a year).</summary>
        public const int SettleDays = 180;

        /// <summary>A commute longer than this, in minutes, is a reason to move nearer work.</summary>
        public const int LongCommuteMinutes = 40;

        /// <summary>Share of income above which rent is too much, in percent (the same as <c>HouseholdRules.AffordableRent</c>).</summary>
        public const int RentSharePercent = 40;

        /// <summary>Why a household wants another home; the first that applies, in this order.</summary>
        public enum Reason : byte
        {
            None = 0,

            /// <summary>Fewer bedrooms than the household needs.</summary>
            Crowded = 1,

            /// <summary>Rent above what the household can afford.</summary>
            RentTooHigh = 2,

            /// <summary>Its workers commute too long.</summary>
            FarFromWork = 3,
        }

        /// <summary>Whether a household that moved in on <paramref name="movedInDay"/> has lived there long enough to look again.</summary>
        public static bool Settled(int movedInDay, int today) => today - movedInDay >= SettleDays;

        /// <summary>
        /// Most rent a household can pay, in cents: <see cref="RentSharePercent"/>
        /// of its income, or a twelfth of its savings if that is more (as
        /// newcomers choose their first home).
        /// </summary>
        public static int AffordableRent(int incomeCents, long cashCents)
        {
            long fromIncome = (long)System.Math.Max(0, incomeCents) * RentSharePercent / 100;
            long fromSavings = System.Math.Max(0L, cashCents) / 12;
            return (int)System.Math.Min(int.MaxValue, System.Math.Max(fromIncome, fromSavings));
        }

        /// <summary>Whether the rent is more than the household can afford.</summary>
        public static bool RentTooHigh(int rentCents, int incomeCents, long cashCents) =>
            rentCents > AffordableRent(incomeCents, cashCents);

        /// <summary>Why the household wants another home, or <see cref="Reason.None"/>.</summary>
        public static Reason Why(int bedrooms, int bedroomsNeeded, int rentCents, int incomeCents, long cashCents, int commuteMinutes, bool hasWork)
        {
            if (bedrooms < bedroomsNeeded) return Reason.Crowded;
            if (RentTooHigh(rentCents, incomeCents, cashCents)) return Reason.RentTooHigh;
            if (hasWork && commuteMinutes > LongCommuteMinutes) return Reason.FarFromWork;
            return Reason.None;
        }

        /// <summary>Monthly chance, out of 10 000, that a household with this reason looks for another home.</summary>
        public static int ChancePer10000(Reason reason) => reason switch
        {
            Reason.Crowded => 1500,
            Reason.RentTooHigh => 1000,
            Reason.FarFromWork => 400,
            _ => 0,
        };

        /// <summary>
        /// Most rent to search for: for a cheaper home, less than the rent now;
        /// otherwise what the household can afford, or the rent it already pays
        /// if that is more.
        /// </summary>
        public static int MaxRentFor(Reason reason, int rentCents, int incomeCents, long cashCents)
        {
            if (reason == Reason.RentTooHigh) return System.Math.Max(0, rentCents - 1);
            return System.Math.Max(AffordableRent(incomeCents, cashCents), rentCents);
        }

        /// <summary>
        /// Whether a home found is worth moving to, for the reason the
        /// household looked: more bedrooms when crowded; enough bedrooms and a
        /// lower rent when the rent is too high; enough bedrooms, no dearer than
        /// it can afford and at most three quarters of the distance to work when
        /// far from work. Distances are to the household's work, in metres.
        /// </summary>
        public static bool IsBetter(Reason reason, int bedroomsNeeded,
            int bedrooms, int rentCents, float workDistance,
            int offerBedrooms, int offerRentCents, float offerWorkDistance)
        {
            switch (reason)
            {
                case Reason.Crowded:
                    return offerBedrooms > bedrooms;
                case Reason.RentTooHigh:
                    return offerBedrooms >= bedroomsNeeded && offerRentCents < rentCents;
                case Reason.FarFromWork:
                    return offerBedrooms >= bedroomsNeeded && offerWorkDistance < workDistance * 0.75f;
                default:
                    return false;
            }
        }
    }
}
