using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>Who in a household a private service is for, and so how much of it the household buys.</summary>
    public enum PrivateClients : byte
    {
        /// <summary>Everyone in it (a health plan).</summary>
        Persons,

        /// <summary>Its members at primary or secondary school (a private school).</summary>
        Pupils,

        /// <summary>The household as one (a security firm watching the home).</summary>
        Household,
    }

    /// <summary>
    /// What makes a service good a private alternative to a public service
    /// (issue #298), from the good's <c>private</c> table in the content:
    /// which effect it gives its subscribers, how strong, who in a household
    /// it is for, how much of it each uses a day, and who takes it up by
    /// income.
    /// </summary>
    public sealed class PrivateServiceDef
    {
        /// <summary><see cref="PrivateServices.Healthcare"/>, <see cref="PrivateServices.School"/> or <see cref="PrivateServices.Safety"/>.</summary>
        public string Effect;

        /// <summary>The effect's strength for a household served the whole month, 0 to 100 (as a public service type's effect points).</summary>
        public int Points = 70;

        public PrivateClients Clients;

        /// <summary>What one client uses a day, milli-units of the good (hours of service times 1000).</summary>
        public long MuPerClientDay = 1000;

        /// <summary>Income per person, thousandths of the reference income, below which nobody takes it up.</summary>
        public int FromIncomeMilli = 1500;

        /// <summary>Income per person, thousandths of the reference income, from which <see cref="MaxSharePermille"/> take it up.</summary>
        public int FullIncomeMilli = 3000;

        /// <summary>Most households that take it up, thousandths, at <see cref="FullIncomeMilli"/> and above.</summary>
        public int MaxSharePermille = 1000;
    }

    /// <summary>
    /// Private schools, clinics and security firms (issue #298,
    /// docs/ECONOMY.md "Private services"): ordinary service firms whose good
    /// households subscribe to by income, and the effects a subscription
    /// gives on top of the public services. Pure arithmetic and the hooks
    /// the people simulation calls; the state is <see cref="PrivateServiceUse"/>.
    /// </summary>
    public static class PrivateServices
    {
        /// <summary>Health plans: healthcare access, as a clinic's <c>healthcare</c> points.</summary>
        public const string Healthcare = "healthcare";

        /// <summary>Private schools: the quality of a pupil's school place, as a school's <c>school</c> points.</summary>
        public const string School = "school";

        /// <summary>Security firms: the share of the crime around the home that no longer spoils its quality of life.</summary>
        public const string Safety = "safety";

        /// <summary>The effects a private service may give.</summary>
        public static readonly string[] Effects = { Healthcare, School, Safety };

        /// <summary>Days of a month served that count as the whole month (February too).</summary>
        public const int FullMonthDays = 28;

        /// <summary>
        /// Households in a thousand, at this income per person (thousandths
        /// of the reference), that take the service up: none below its
        /// <see cref="PrivateServiceDef.FromIncomeMilli"/>, rising in a straight
        /// line to its <see cref="PrivateServiceDef.MaxSharePermille"/> at
        /// <see cref="PrivateServiceDef.FullIncomeMilli"/>.
        /// </summary>
        public static int TakeUpPermille(PrivateServiceDef def, long incomeRatioMilli)
        {
            if (def == null || incomeRatioMilli < def.FromIncomeMilli) return 0;
            if (incomeRatioMilli >= def.FullIncomeMilli) return def.MaxSharePermille;
            long span = Math.Max(1, def.FullIncomeMilli - def.FromIncomeMilli);
            return (int)((incomeRatioMilli - def.FromIncomeMilli) * def.MaxSharePermille / span);
        }

        /// <summary>
        /// A household's own draw for a service, 0 to 999: the same every day
        /// for the same world, household and good, so a household keeps its
        /// subscription while its income does not change (and a richer one is
        /// never dropped for a poorer one).
        /// </summary>
        public static int Draw(uint worldSeed, int householdId, string goodId)
        {
            var rng = new EconomyRandom(worldSeed, Fnv(goodId), householdId);
            return rng.Range(1000);
        }

        /// <summary>Whether a household with this income ratio takes the service up.</summary>
        public static bool TakesUp(PrivateServiceDef def, uint worldSeed, int householdId, string goodId, long incomeRatioMilli) =>
            Draw(worldSeed, householdId, goodId) < TakeUpPermille(def, incomeRatioMilli);

        /// <summary>A household's clients of the service (people, pupils or the household itself).</summary>
        public static int ClientsOf(PrivateServiceDef def, in HouseholdView h)
        {
            if (def == null || h.Persons <= 0) return 0;
            switch (def.Clients)
            {
                case PrivateClients.Pupils: return Math.Max(0, Math.Min(h.Pupils, h.Persons));
                case PrivateClients.Household: return 1;
                default: return h.Persons;
            }
        }

        /// <summary>The share of a month served, basis points, from the days it was: all of it from <see cref="FullMonthDays"/>.</summary>
        public static int ServedBp(int days) => (int)Math.Min(EconomyMath.BasisPoints, (long)Math.Max(0, days) * EconomyMath.BasisPoints / FullMonthDays);

        /// <summary>A service's effect points for a household served <paramref name="days"/> days last month.</summary>
        public static int PointsFor(PrivateServiceDef def, int days) =>
            def == null ? 0 : (int)((long)Math.Max(0, Math.Min(100, def.Points)) * ServedBp(days) / EconomyMath.BasisPoints);

        /// <summary>The household's private points for an effect in the running economy (0 without one).</summary>
        public static int PointsOf(int householdId, string effect)
        {
            EconomyWorld world = EconomySession.Current;
            return world == null ? 0 : world.PrivatePoints(householdId, effect);
        }

        /// <summary>Healthcare access with the household's health plan: the better of the public access and the plan's points.</summary>
        public static int HealthcareFor(int householdId, int publicAccess) => Math.Max(publicAccess, PointsOf(householdId, Healthcare));

        /// <summary>A pupil's school quality with the household's private school: the better of the public place and the private school.</summary>
        public static int SchoolQualityFor(int householdId, int publicQuality) => Math.Max(publicQuality, PointsOf(householdId, School));

        /// <summary>What crime around the home still takes from its quality of life with the household's security firm.</summary>
        public static int CrimePenaltyFor(int householdId, int penalty) => ReducedPenalty(penalty, PointsOf(householdId, Safety));

        /// <summary>A penalty less the share <paramref name="points"/> (0 to 100) of it, rounded towards the penalty.</summary>
        public static int ReducedPenalty(int penalty, int points)
        {
            if (penalty <= 0 || points <= 0) return penalty;
            return penalty - penalty * Math.Min(100, points) / 100;
        }

        static uint Fnv(string s)
        {
            uint h = 2166136261;
            if (s != null)
            {
                foreach (char c in s)
                {
                    h ^= c;
                    h *= 16777619;
                }
            }

            return h;
        }
    }

    /// <summary>
    /// Who subscribes to which private service (issue #298): per household
    /// and private good, the clients it buys for today (planned each morning
    /// by <see cref="EconomyWorld"/>), and the days it was served this month
    /// and last month. Last month's days give the effects. Saved
    /// (<c>economy.private-services</c>).
    /// </summary>
    public sealed class PrivateServiceUse
    {
        public sealed class Entry
        {
            public int HouseholdId;
            public int Good;

            /// <summary>Clients it buys for today; 0 when it does not take the service up.</summary>
            public int Clients;

            /// <summary>Days served this month and last month (whole, up to 255).</summary>
            public int DaysThisMonth;
            public int DaysLastMonth;
        }

        readonly SortedDictionary<long, Entry> m_Entries = new SortedDictionary<long, Entry>();

        static long Key(int householdId, int good) => ((long)householdId << 16) | (uint)(good & 0xFFFF);

        public int Count => m_Entries.Count;

        public IEnumerable<Entry> Entries => m_Entries.Values;

        public Entry Get(int householdId, int good) => m_Entries.TryGetValue(Key(householdId, good), out Entry e) ? e : null;

        Entry GetOrAdd(int householdId, int good)
        {
            long key = Key(householdId, good);
            if (!m_Entries.TryGetValue(key, out Entry e))
            {
                e = new Entry { HouseholdId = householdId, Good = good };
                m_Entries.Add(key, e);
            }

            return e;
        }

        /// <summary>Starts a day's plan: nobody buys until <see cref="Plan"/> says so.</summary>
        public void ClearPlan()
        {
            foreach (Entry e in m_Entries.Values) e.Clients = 0;
        }

        public void Plan(int householdId, int good, int clients)
        {
            if (clients > 0) GetOrAdd(householdId, good).Clients = clients;
        }

        public void Served(int householdId, int good)
        {
            Entry e = GetOrAdd(householdId, good);
            e.DaysThisMonth = Math.Min(255, e.DaysThisMonth + 1);
        }

        /// <summary>Closes a month: this month's days become last month's; households neither served nor subscribed are forgotten.</summary>
        public void CloseMonth()
        {
            List<long> gone = null;
            foreach (KeyValuePair<long, Entry> kv in m_Entries)
            {
                Entry e = kv.Value;
                e.DaysLastMonth = e.DaysThisMonth;
                e.DaysThisMonth = 0;
                if (e.DaysLastMonth == 0 && e.Clients == 0) (gone ??= new List<long>()).Add(kv.Key);
            }

            if (gone != null)
            {
                foreach (long k in gone) m_Entries.Remove(k);
            }
        }

        public void Clear() => m_Entries.Clear();

        /// <summary>Households served at least one day last month, per good index.</summary>
        public int SubscribersLastMonth(int good)
        {
            int n = 0;
            foreach (Entry e in m_Entries.Values)
            {
                if (e.Good == good && e.DaysLastMonth > 0) n++;
            }

            return n;
        }

        /// <summary>The goods by id (so a save survives a catalogue change), then every entry.</summary>
        public void Write(BinaryWriter w, GoodsCatalog catalog)
        {
            const int Version = 1;
            w.Write(Version);
            w.Write(catalog.Goods.Count);
            foreach (GoodDef g in catalog.Goods) w.Write(g.Id);
            w.Write(m_Entries.Count);
            foreach (Entry e in m_Entries.Values)
            {
                w.Write(e.HouseholdId);
                w.Write(e.Good);
                w.Write(e.Clients);
                w.Write((byte)e.DaysThisMonth);
                w.Write((byte)e.DaysLastMonth);
            }
        }

        /// <summary>Reads <see cref="Write"/>; entries of goods the catalogue no longer has (or that are no longer private) are dropped.</summary>
        public void Read(BinaryReader r, GoodsCatalog catalog)
        {
            m_Entries.Clear();
            int version = r.ReadInt32();
            if (version > 1) throw new InvalidDataException($"private services save version {version} is newer than this game");
            int goods = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 1, 65536, "the goods");
            var map = new int[goods];
            for (int i = 0; i < goods; i++)
            {
                GoodDef g = catalog.Good(r.ReadString());
                map[i] = g != null && g.IsPrivateService ? g.Index : -1;
            }

            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int household = r.ReadInt32();
                int saved = r.ReadInt32();
                int clients = r.ReadInt32();
                int daysThis = r.ReadByte();
                int daysLast = r.ReadByte();
                int good = saved >= 0 && saved < map.Length ? map[saved] : -1;
                if (good < 0) continue;
                Entry e = GetOrAdd(household, good);
                e.Clients = clients;
                e.DaysThisMonth = daysThis;
                e.DaysLastMonth = daysLast;
            }
        }
    }
}
