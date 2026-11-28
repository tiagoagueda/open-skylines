using System;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transport
{
    /// <summary>Who a district's residents' permit scheme lets park on its kerbs. Part of the save format: append only.</summary>
    public enum ParkingPermits : byte
    {
        /// <summary>No scheme: everyone parks on the same terms.</summary>
        None,

        /// <summary>Residents with a permit park free and for as long as they like; everyone else pays and keeps to the time limit.</summary>
        ResidentsExempt,

        /// <summary>Only residents with a permit may park on the district's kerbs.</summary>
        ResidentsOnly,
    }

    /// <summary>
    /// A district's on-street parking rules (issue #183; see
    /// docs/design/TRAFFIC.md, "Parking rules by zone"): an hourly charge, a
    /// time limit and a residents' permit scheme for the general bays on its
    /// kerbs. Car parks keep their own tariff, buildings' bays stay private
    /// and reserved bays (disabled, loading, charging...) keep their use.
    /// Who counts as a resident is a household whose home is in the district.
    /// <see cref="Default"/> is no rules at all: the city's kerb charge, no
    /// limit, no permits. Plain data; saved with the districts.
    /// </summary>
    public readonly struct ParkingZoneRules : IEquatable<ParkingZoneRules>
    {
        /// <summary>The <see cref="FeePerHourCents"/> that means "the city's kerb charge" (the ruleset's <c>street_parking_fee_per_hour</c>).</summary>
        public const long CityFee = -1;

        /// <summary>Highest hourly charge a district may set, cents (€20).</summary>
        public const long MaxFeePerHourCents = 2_000;

        /// <summary>Longest time limit, minutes (a day); 0 is no limit.</summary>
        public const int MaxStayLimitMinutes = 24 * 60;

        /// <summary>Highest yearly price of a resident's permit, cents (€1 000).</summary>
        public const long MaxPermitCentsPerYear = 100_000;

        /// <summary>Days a permit's yearly price is spread over.</summary>
        public const int DaysPerYear = 365;

        /// <summary>The hourly charge on the district's kerbs, cents; <see cref="CityFee"/> for the city's, 0 for free.</summary>
        public readonly long FeePerHourCents;

        /// <summary>Longest a car may stay, minutes; 0 for no limit.</summary>
        public readonly int MaxStayMinutes;

        public readonly ParkingPermits Permits;

        /// <summary>What a resident's permit costs a year, cents, for each car it covers (0: free permits).</summary>
        public readonly long PermitCentsPerYear;

        public ParkingZoneRules(long feePerHourCents, int maxStayMinutes, ParkingPermits permits, long permitCentsPerYear = 0)
        {
            FeePerHourCents = feePerHourCents < 0 ? CityFee : feePerHourCents;
            MaxStayMinutes = Math.Max(0, maxStayMinutes);
            Permits = permits;
            PermitCentsPerYear = permits == ParkingPermits.None ? 0 : Math.Max(0, permitCentsPerYear);
        }

        /// <summary>No rules: the city's kerb charge, no time limit, no permits.</summary>
        public static ParkingZoneRules Default => new ParkingZoneRules(CityFee, 0, ParkingPermits.None);

        /// <summary>Whether anything differs from <see cref="Default"/>.</summary>
        public bool Any => FeePerHourCents != CityFee || MaxStayMinutes > 0 || Permits != ParkingPermits.None;

        public bool HasPermits => Permits != ParkingPermits.None;

        /// <summary>Whether a driver's permit covers them here: a resident, where there is a scheme.</summary>
        public bool Exempt(bool resident) => resident && HasPermits;

        /// <summary>
        /// Whether a driver may park here for <paramref name="stayHours"/>:
        /// residents with a permit always; in a residents-only zone nobody
        /// else; elsewhere anyone whose stay is within the time limit.
        /// </summary>
        public bool Allows(bool resident, double stayHours)
        {
            if (Exempt(resident))
            {
                return true;
            }

            if (Permits == ParkingPermits.ResidentsOnly)
            {
                return false;
            }

            return MaxStayMinutes <= 0 || Math.Max(0, stayHours) * 60 <= MaxStayMinutes + 1e-6;
        }

        /// <summary>What a driver pays an hour here, cents: nothing with a permit, else the district's charge or <paramref name="cityFeeCents"/>.</summary>
        public long HourlyFee(long cityFeeCents, bool resident)
        {
            if (Exempt(resident))
            {
                return 0;
            }

            return Math.Max(0, FeePerHourCents == CityFee ? cityFeeCents : FeePerHourCents);
        }

        /// <summary>What a stay of <paramref name="hours"/> costs, whole cents rounded down.</summary>
        public long Charge(long cityFeeCents, bool resident, double hours) =>
            hours <= 0 || double.IsNaN(hours) ? 0 : (long)Math.Floor(HourlyFee(cityFeeCents, resident) * hours + 1e-9);

        /// <summary>What a resident's permit costs on calendar day <paramref name="day"/>: the yearly price spread so that 365 days add up to it exactly.</summary>
        public long PermitCentsOnDay(long day)
        {
            if (!HasPermits || PermitCentsPerYear <= 0)
            {
                return 0;
            }

            long d = ((day % DaysPerYear) + DaysPerYear) % DaysPerYear;
            return PermitCentsPerYear * (d + 1) / DaysPerYear - PermitCentsPerYear * d / DaysPerYear;
        }

        /// <summary>
        /// These rules under the parking policies in force in the district (issue #319's
        /// <c>parking_charges</c>, <c>parking_time_limit</c> and <c>residents_parking</c>):
        /// a policy's charge or time limit replaces the district's own, and its permit
        /// scheme (1 residents exempt, 2 residents only) holds when stricter. Null or 0: no
        /// such policy. Values are kept to the rules' ranges.
        /// </summary>
        public ParkingZoneRules WithPolicies(int? chargeCents, int? limitMinutes, int residentsParking)
        {
            long fee = chargeCents.HasValue ? Math.Min(MaxFeePerHourCents, Math.Max(0, chargeCents.Value)) : FeePerHourCents;
            int limit = limitMinutes.HasValue ? Math.Min(MaxStayLimitMinutes, Math.Max(0, limitMinutes.Value)) : MaxStayMinutes;
            var permits = (ParkingPermits)Math.Max((int)Permits, Math.Min((int)ParkingPermits.ResidentsOnly, Math.Max(0, residentsParking)));
            return new ParkingZoneRules(fee, limit, permits, PermitCentsPerYear);
        }

        /// <summary>Why these rules are not allowed (English, marked for translation), or null.</summary>
        public string Check()
        {
            if (FeePerHourCents != CityFee && (FeePerHourCents < 0 || FeePerHourCents > MaxFeePerHourCents))
            {
                return Translations.Mark("That parking charge is out of range.");
            }

            if (MaxStayMinutes < 0 || MaxStayMinutes > MaxStayLimitMinutes)
            {
                return Translations.Mark("A parking time limit must be at most a day.");
            }

            if (PermitCentsPerYear < 0 || PermitCentsPerYear > MaxPermitCentsPerYear)
            {
                return Translations.Mark("That price of a residents' permit is out of range.");
            }

            if (!Enum.IsDefined(typeof(ParkingPermits), Permits))
            {
                return Translations.Mark("There is no such permit scheme.");
            }

            return null;
        }

        public bool Equals(ParkingZoneRules o) =>
            FeePerHourCents == o.FeePerHourCents && MaxStayMinutes == o.MaxStayMinutes && Permits == o.Permits && PermitCentsPerYear == o.PermitCentsPerYear;

        public override bool Equals(object obj) => obj is ParkingZoneRules o && Equals(o);

        public override int GetHashCode() => HashCode.Combine(FeePerHourCents, MaxStayMinutes, (int)Permits, PermitCentsPerYear);

        /// <summary>For the console and logs: "fee 150/h, 120 min, residents-exempt (permit 1200/yr)", or "none".</summary>
        public override string ToString()
        {
            if (!Any)
            {
                return "none";
            }

            string fee = FeePerHourCents == CityFee ? "city fee" : $"fee {FeePerHourCents}/h";
            string limit = MaxStayMinutes > 0 ? $", {MaxStayMinutes} min" : string.Empty;
            string permits = Permits == ParkingPermits.None ? string.Empty
                : $", {(Permits == ParkingPermits.ResidentsOnly ? "residents-only" : "residents-exempt")} (permit {PermitCentsPerYear}/yr)";
            return fee + limit + permits;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(FeePerHourCents);
            w.Write(MaxStayMinutes);
            w.Write((byte)Permits);
            w.Write(PermitCentsPerYear);
        }

        public static ParkingZoneRules Read(BinaryReader r)
        {
            long fee = r.ReadInt64();
            int limit = r.ReadInt32();
            var permits = (ParkingPermits)r.ReadByte();
            long permit = r.ReadInt64();
            if (!Enum.IsDefined(typeof(ParkingPermits), permits))
            {
                throw new InvalidDataException($"The save has parking permits of kind {(int)permits}, which this game does not know.");
            }

            return new ParkingZoneRules(fee, limit, permits, permit);
        }
    }

    /// <summary>
    /// What the zones' parking rules have done since the game started (issue
    /// #183): bays drivers passed over because of a permit scheme or a time
    /// limit, and charges and permits paid to the municipality. Saved
    /// (<c>transport.parking-rules</c>).
    /// </summary>
    public sealed class ParkingRuleStats
    {
        /// <summary>Bays a driver passed over: residents only and not one, or a stay longer than the time limit.</summary>
        public int SkippedPermits;
        public int SkippedTimeLimit;

        /// <summary>Households' cars that left a charged bay in a zone and paid, and what they paid, cents.</summary>
        public int CarsCharged;
        public long ChargesCents;

        /// <summary>Residents' cars that parked free on a permit, and permit days paid for, cents.</summary>
        public int PermitParkings;
        public long PermitCents;

        public const int SaveVersion = 1;

        public void Clear()
        {
            SkippedPermits = SkippedTimeLimit = CarsCharged = PermitParkings = 0;
            ChargesCents = PermitCents = 0;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(SkippedPermits);
            w.Write(SkippedTimeLimit);
            w.Write(CarsCharged);
            w.Write(ChargesCents);
            w.Write(PermitParkings);
            w.Write(PermitCents);
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            SkippedPermits = r.ReadInt32();
            SkippedTimeLimit = r.ReadInt32();
            CarsCharged = r.ReadInt32();
            ChargesCents = r.ReadInt64();
            PermitParkings = r.ReadInt32();
            PermitCents = r.ReadInt64();
        }
    }

    /// <summary>
    /// The parking rules of every district that has some (issue #183), by
    /// district number, and what they have done (<see cref="Stats"/>). Kept
    /// apart from the districts' names so the district save stays as it was;
    /// a district deleted takes its rules with it (<see cref="Retain"/>).
    /// Saved as <c>transport.parking-rules</c>.
    /// </summary>
    public sealed class ParkingZoneSet
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        readonly System.Collections.Generic.SortedDictionary<byte, ParkingZoneRules> m_Rules = new System.Collections.Generic.SortedDictionary<byte, ParkingZoneRules>();

        public ParkingRuleStats Stats { get; } = new ParkingRuleStats();

        /// <summary>Goes up whenever a district's rules change.</summary>
        public uint Revision { get; private set; }

        /// <summary>Districts with rules, in number order.</summary>
        public System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<byte, ParkingZoneRules>> All => m_Rules;

        public int Count => m_Rules.Count;

        /// <summary>A district's rules; <see cref="ParkingZoneRules.Default"/> for none, or land in no district.</summary>
        public ParkingZoneRules Of(byte district) => m_Rules.TryGetValue(district, out ParkingZoneRules r) ? r : ParkingZoneRules.Default;

        /// <summary>Sets a district's rules (default rules take them away). False for district 0 or when nothing changed.</summary>
        public bool Set(byte district, ParkingZoneRules rules)
        {
            if (district == 0 || Of(district).Equals(rules))
            {
                return false;
            }

            if (rules.Any) m_Rules[district] = rules;
            else m_Rules.Remove(district);
            Revision++;
            return true;
        }

        /// <summary>Forgets the rules of districts <paramref name="exists"/> says are gone. Returns how many went.</summary>
        public int Retain(Func<byte, bool> exists)
        {
            var gone = new System.Collections.Generic.List<byte>();
            foreach (byte id in m_Rules.Keys)
            {
                if (exists == null || !exists(id)) gone.Add(id);
            }

            foreach (byte id in gone) m_Rules.Remove(id);
            if (gone.Count > 0) Revision++;
            return gone.Count;
        }

        public void Clear()
        {
            m_Rules.Clear();
            Stats.Clear();
            Revision++;
        }

        /// <summary>The rules in district order, then the statistics.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_Rules.Count);
            foreach (System.Collections.Generic.KeyValuePair<byte, ParkingZoneRules> e in m_Rules)
            {
                w.Write(e.Key);
                e.Value.Write(w);
            }

            Stats.Write(w);
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 255)
            {
                throw new InvalidDataException($"The save has parking rules for {count} districts.");
            }

            var read = new System.Collections.Generic.SortedDictionary<byte, ParkingZoneRules>();
            for (int k = 0; k < count; k++)
            {
                byte id = r.ReadByte();
                ParkingZoneRules rules = ParkingZoneRules.Read(r);
                if (id == 0 || read.ContainsKey(id))
                {
                    throw new InvalidDataException($"The save has parking rules for district {id} out of range or twice.");
                }

                if (rules.Any) read[id] = rules;
            }

            m_Rules.Clear();
            foreach (System.Collections.Generic.KeyValuePair<byte, ParkingZoneRules> e in read) m_Rules[e.Key] = e.Value;
            Stats.Read(r, version);
            Revision++;
        }
    }

    /// <summary>
    /// How drivers weigh a charge against a longer walk when they choose a bay
    /// (issue #183): each cent is worth <see cref="MetresPerCent"/> of extra
    /// walking, from a value of walking time of about €25 an hour at 1.4 m/s.
    /// So €1 is worth 200 m: a commuter facing €1.50 an hour for a working
    /// day walks the whole 400 m to a free kerb, a shopper staying an hour at
    /// €1 walks 200 m further but no more.
    /// </summary>
    public static class ParkingChoice
    {
        public const double MetresPerCent = 2.0;

        /// <summary>The cost of a bay to a driver, in metres of walking: the walk to the door and the charge for the stay.</summary>
        public static double Cost(double walkMetres, long chargeCents) => Math.Max(0, walkMetres) + Math.Max(0, chargeCents) * MetresPerCent;
    }
}
