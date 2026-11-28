using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>
    /// What the policies in force mean for the systems that carry them out, read from a
    /// <see cref="PolicyBook"/> and the definitions (<see cref="PolicyCatalog"/>): plain
    /// functions of the state, so the same on every machine. Each mechanism asks with the
    /// district of the place it is about (0 for land in no district: only city-wide ones hold).
    /// </summary>
    public static class PolicyEffects
    {
        /// <summary>
        /// Every policy in force at a place in <paramref name="district"/>, with its definition:
        /// a district's own entry instead of the city-wide one of the same policy. Those no
        /// definition knows are left out.
        /// </summary>
        public static IEnumerable<(PolicyDefinition Definition, PolicyInForce Entry)> At(PolicyBook book, PolicyCatalog catalog, byte district)
        {
            IReadOnlyList<PolicyInForce> all = book.All;
            for (int i = 0; i < all.Count; i++)
            {
                PolicyInForce p = all[i];
                if (p.District != 0 && p.District != district)
                {
                    continue;
                }

                // A city-wide entry gives way where the district has its own (it comes right after, in order).
                if (p.District == 0 && district != 0 && book.IsInForce(p.Id, district))
                {
                    continue;
                }

                PolicyDefinition d = catalog.Find(p.Id);
                if (d != null) yield return (d, p);
            }
        }

        /// <summary>The value of the strongest policy of a mechanism in force there, by <paramref name="pick"/>; null for none.</summary>
        static int? Value(PolicyBook book, PolicyCatalog catalog, byte district, PolicyMechanism mechanism, Func<int, int, int> pick)
        {
            int? value = null;
            foreach ((PolicyDefinition d, PolicyInForce e) in At(book, catalog, district))
            {
                if (d.Mechanism != mechanism) continue;
                value = value.HasValue ? pick(value.Value, e.Value) : e.Value;
            }

            return value;
        }

        /// <summary>
        /// The speed limit policies set for local streets and collectors there, km/h: the lowest
        /// in force; 0 for none. Main roads (arterials and faster) keep their limits.
        /// </summary>
        public static int SpeedCapKmh(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.SpeedLimit, Math.Min) ?? 0;

        /// <summary>Whether a speed limit policy applies to a road of this kind (local streets and collectors only).</summary>
        public static bool SpeedCapApplies(Roads.Lanes.RoadClass roadClass) =>
            roadClass == Roads.Lanes.RoadClass.Local || roadClass == Roads.Lanes.RoadClass.Collector;

        /// <summary>A road's speed limit, m/s, under a cap of <paramref name="capKmh"/> (0: none): never raised.</summary>
        public static float CappedLimit(float limitMetresPerSecond, int capKmh) =>
            capKmh <= 0 ? limitMetresPerSecond : Math.Min(limitMetresPerSecond, capKmh / 3.6f);

        /// <summary>Whether any speed limit policy is in force in a district (not counting city-wide ones).</summary>
        public static bool AnyDistrictSpeedCap(PolicyBook book, PolicyCatalog catalog)
        {
            foreach (PolicyInForce p in book.All)
            {
                if (p.District != 0 && catalog.Find(p.Id)?.Mechanism == PolicyMechanism.SpeedLimit) return true;
            }

            return false;
        }

        /// <summary>
        /// A stamp that changes whenever the speed limits policies set may have changed: the
        /// speed limit policies in force (ids, districts, values), and the district layer's
        /// revision when one is in force in a district (repainting moves streets in or out).
        /// </summary>
        public static ulong SpeedCapStamp(PolicyBook book, PolicyCatalog catalog, uint districtLayerRevision)
        {
            ulong h = 0xCBF29CE484222325UL;
            bool district = false;
            foreach (PolicyInForce p in book.All)
            {
                if (catalog.Find(p.Id)?.Mechanism != PolicyMechanism.SpeedLimit) continue;
                h = PoliticsRandom.Mix(h ^ (ulong)StableHash(p.Id));
                h = PoliticsRandom.Mix(h ^ p.District);
                h = PoliticsRandom.Mix(h ^ (uint)p.Value);
                district |= p.District != 0;
            }

            return district ? PoliticsRandom.Mix(h ^ districtLayerRevision) : h;
        }

        /// <summary>A string's hash that is the same in every run (string.GetHashCode is not).</summary>
        public static uint StableHash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s ?? string.Empty)
            {
                h = (h ^ c) * 16777619;
            }

            return h;
        }

        /// <summary>The ride-hailing cap in force there, cars per 10 000 residents (the lowest); null for none (issue #422).</summary>
        public static int? RideHailCapPer10k(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.RideHailCap, Math.Min);

        /// <summary>Whether a free-floating car sharing zone is in force in the district (issue #424).</summary>
        public static bool CarShareZone(PolicyBook book, PolicyCatalog catalog, byte district) =>
            district != 0 && Value(book, catalog, district, PolicyMechanism.CarShareZone, Math.Max).HasValue;

        /// <summary>Whether any district is a free-floating car sharing zone.</summary>
        public static bool AnyCarShareZone(PolicyBook book, PolicyCatalog catalog)
        {
            foreach (PolicyInForce p in book.All)
            {
                if (p.District != 0 && catalog.Find(p.Id)?.Mechanism == PolicyMechanism.CarShareZone) return true;
            }

            return false;
        }

        /// <summary>
        /// The rules on-demand mobility keeps to there (issues #422 to #424): the
        /// ruleset's, with the policies in force over them (the lowest cap, the
        /// highest levy and licence, the strictest rule on self-driving vehicles).
        /// </summary>
        public static Transit.OnDemandPolicy OnDemandAt(PolicyBook book, PolicyCatalog catalog, byte district, Transit.OnDemandRules rules)
        {
            Transit.OnDemandPolicy p = Transit.OnDemandPolicy.Of(rules ?? new Transit.OnDemandRules());
            if (book == null || catalog == null || book.Count == 0) return p;
            int? cap = RideHailCapPer10k(book, catalog, district);
            if (cap.HasValue) p.RideHailCapPer10k = Math.Max(0, cap.Value);
            int? levy = Value(book, catalog, district, PolicyMechanism.RideHailLevy, Math.Max);
            if (levy.HasValue) p.LevyCents = Math.Max(0, levy.Value);
            int? av = Value(book, catalog, district, PolicyMechanism.AutonomousVehicles, Math.Min);
            if (av.HasValue) p.Autonomous = (Transit.AutonomousPermit)Math.Max(0, Math.Min(2, av.Value));
            int? licence = Value(book, catalog, district, PolicyMechanism.CarShareLicence, Math.Max);
            if (licence.HasValue) p.CarShareLicenceCentsPerYear = Math.Max(0, licence.Value);
            return p;
        }

        /// <summary>The change to property tax rates there, per cent of the rate (the sum of those in force); 0 for none.</summary>
        public static int PropertyTaxChangePercent(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.PropertyTax, (a, b) => a + b) ?? 0;

        /// <summary>A tax rate under a change of <paramref name="percent"/> of it, kept within the tax's legal range.</summary>
        public static int AdjustedRateBp(int rateBp, int minRateBp, int maxRateBp, int percent)
        {
            if (percent == 0)
            {
                return rateBp;
            }

            long rate = (long)rateBp * (100 + percent) / 100;
            long lo = Math.Max(0, minRateBp);
            long hi = maxRateBp > 0 ? Math.Max(lo, maxRateBp) : long.MaxValue; // a tax with no range given keeps only to zero
            return (int)Math.Max(lo, Math.Min(hi, rate));
        }

        /// <summary>The hourly parking charge policies set there, cents; null for none (the highest when several are).</summary>
        public static int? ParkingChargeCents(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.ParkingCharge, Math.Max);

        /// <summary>The parking time limit policies set there, minutes; null for none (the shortest when several are).</summary>
        public static int? ParkingTimeLimitMinutes(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.ParkingTimeLimit, Math.Min);

        /// <summary>The residents' permit scheme there: 0 none, 1 residents exempt, 2 residents only (the stricter when several are).</summary>
        public static int ResidentsParking(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.ResidentsParking, Math.Max) ?? 0;

        /// <summary>The heavy-traffic ban there: 0 none, 1 no through lorries, 2 no lorries (the stricter when several are).</summary>
        public static int LorryBan(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.LorryBan, Math.Max) ?? 0;

        /// <summary>The low-traffic neighbourhood there: 0 none, 1 with bollards, 2 with bus gates.</summary>
        public static int LowTraffic(PolicyBook book, PolicyCatalog catalog, byte district) =>
            Value(book, catalog, district, PolicyMechanism.LowTraffic, Math.Min) ?? 0;

        /// <summary>
        /// How the policies in force where a household lives move its satisfaction with a
        /// topic, basis points: each one's resident effect at its value
        /// (<see cref="PolicyDefinition.EffectScaleBp"/>), summed, at most 3 000 either way.
        /// </summary>
        public static int TopicShiftBp(PolicyBook book, PolicyCatalog catalog, byte district, Topic topic)
        {
            long shift = 0;
            foreach ((PolicyDefinition d, PolicyInForce e) in At(book, catalog, district))
            {
                int bp = d.ResidentImpactBp[(int)topic];
                if (bp != 0) shift += (long)bp * d.EffectScaleBp(e.Value) / 10_000;
            }

            return (int)Math.Max(-3_000, Math.Min(3_000, shift));
        }
    }

    /// <summary>
    /// The policies' part in households' opinions (<see cref="IPolicyOpinion"/>): what is in
    /// force where each lives, from <see cref="PolicySession"/> and the district of its home.
    /// </summary>
    public sealed class PolicyOpinion : IPolicyOpinion
    {
        readonly Func<MapPoint, byte> m_DistrictAt;
        readonly Func<PolicyBook> m_Book;
        readonly Func<PolicyCatalog> m_Catalog;

        /// <param name="districtAt">The district at a place (0 for none); null when there are no districts.</param>
        public PolicyOpinion(Func<MapPoint, byte> districtAt, Func<PolicyBook> book = null, Func<PolicyCatalog> catalog = null)
        {
            m_DistrictAt = districtAt;
            m_Book = book ?? (() => PolicySession.Book);
            m_Catalog = catalog ?? (() => PolicySession.Catalog);
        }

        public int TopicShiftBp(in VoterHousehold v, Topic topic)
        {
            PolicyBook book = m_Book();
            if (book == null || book.Count == 0)
            {
                return 0;
            }

            byte district = m_DistrictAt?.Invoke(v.Home) ?? 0;
            return PolicyEffects.TopicShiftBp(book, m_Catalog(), district, topic);
        }
    }

    /// <summary>
    /// Property tax by district (<see cref="PolicyMechanism.PropertyTax"/>) for the economy
    /// (<see cref="ITaxZones"/>): the rate on homes and premises in a district with such a
    /// policy, within the tax's legal range.
    /// </summary>
    public sealed class PolicyTaxZones : ITaxZones
    {
        readonly Func<MapPoint, byte> m_DistrictAt;
        readonly Func<PolicyBook> m_Book;
        readonly Func<PolicyCatalog> m_Catalog;

        public PolicyTaxZones(Func<MapPoint, byte> districtAt, Func<PolicyBook> book = null, Func<PolicyCatalog> catalog = null)
        {
            m_DistrictAt = districtAt;
            m_Book = book ?? (() => PolicySession.Book);
            m_Catalog = catalog ?? (() => PolicySession.Catalog);
        }

        public int PropertyRateBp(in TaxRate tax, MapPoint where)
        {
            PolicyBook book = m_Book();
            if (book == null || book.Count == 0 || tax.SetByState)
            {
                return tax.RateBp;
            }

            byte district = m_DistrictAt?.Invoke(where) ?? 0;
            int percent = PolicyEffects.PropertyTaxChangePercent(book, m_Catalog(), district);
            return PolicyEffects.AdjustedRateBp(tax.RateBp, tax.MinRateBp, tax.MaxRateBp, percent);
        }
    }
}
