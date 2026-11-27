using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// One place mail is delivered to in a month (issue #296): the homes at a
    /// spot and the firms there, with the post office whose round takes it.
    /// </summary>
    public struct MailStop
    {
        /// <summary><see cref="ServiceSite.KeyOf"/> of the position.</summary>
        public long Key;
        public float X;
        public float Z;

        /// <summary>Letters and parcels for the month.</summary>
        public int Items;

        /// <summary>The post office serving it (<see cref="ServiceCoverageMap.ServedBy"/>), 0 for none.</summary>
        public int Office;
    }

    /// <summary>
    /// A delivery round (a postman's beat): a set of stops one van takes out
    /// every day from its post office. Planned at the start of each month
    /// (<see cref="PostalRules.Plan"/>), released once a day as one service
    /// call to <see cref="X"/>, <see cref="Z"/> (the stop nearest the round's
    /// middle: the van parks and the round is walked from there).
    /// </summary>
    public sealed class PostRound
    {
        public int Id;
        public int Office;
        public float X;
        public float Z;
        public int Stops;

        /// <summary>Items for the month, and for one day (rounded up).</summary>
        public int MonthlyItems;
        public int DailyItems;

        /// <summary>Time the van stands while the round is walked, movement-clock seconds.</summary>
        public int ServiceSeconds;
    }

    /// <summary>The post's fixed numbers and its pure rules (docs/design/SERVICES.md, "Post").</summary>
    public static class PostalRules
    {
        /// <summary>The service category of post offices and sorting centres (and the ruleset's <c>services</c> entry).</summary>
        public const string Category = "post";

        /// <summary>The effect post offices have on the homes they serve, 0 to 100 points.</summary>
        public const string Effect = "post";

        /// <summary>The handler key of the daily round calls.</summary>
        public const string RoundKind = "post.round";

        /// <summary>Letters and parcels a household receives a month.</summary>
        public const int ItemsPerHouseholdMonth = 25;

        /// <summary>Items a firm receives a month per worker, and at least <see cref="ItemsPerFirmMonth"/>.</summary>
        public const int ItemsPerWorkerMonth = 20;
        public const int ItemsPerFirmMonth = 30;

        /// <summary>A round takes at most this many stops, and this many items a day.</summary>
        public const int MaxStopsPerRound = 40;
        public const int MaxDailyItemsPerRound = 600;

        /// <summary>Time on site: a base plus each stop, at most <see cref="MaxRoundSeconds"/> (movement clock).</summary>
        public const int BaseRoundSeconds = 120;
        public const int SecondsPerStop = 15;
        public const int MaxRoundSeconds = 1800;

        /// <summary>Mail sorted outside the city (no sorting centre, or too little room) arrives on time this per cent of the time.</summary>
        public const int RegionalOnTimePercent = 60;

        /// <summary>Share of the post score, times reliability, added to quality of life.</summary>
        public const int QualityWeightPercent = 5;

        /// <summary>Items a month for <paramref name="households"/> households.</summary>
        public static int HouseholdItems(int households) => Math.Max(0, households) * ItemsPerHouseholdMonth;

        /// <summary>Items a month for a firm of <paramref name="workers"/> workers.</summary>
        public static int FirmItems(int workers) => Math.Max(ItemsPerFirmMonth, Math.Max(0, workers) * ItemsPerWorkerMonth);

        /// <summary>The share of the month's mail sorted in the city's own sorting centres, basis points.</summary>
        public static int SortedShareBp(long capacity, long items)
        {
            if (items <= 0) return capacity > 0 ? EconomyMath.BasisPoints : 0;
            return (int)Math.Min(EconomyMath.BasisPoints, EconomyMath.MulDiv(Math.Max(0, capacity), EconomyMath.BasisPoints, items));
        }

        /// <summary>
        /// Reliability of a post office's deliveries over a month, basis points:
        /// the items delivered on the day, of those due, with mail sorted out of
        /// town counting at <see cref="RegionalOnTimePercent"/>. Full when nothing was due.
        /// </summary>
        public static int ReliabilityBp(long due, long delivered, int sortedShareBp)
        {
            if (due <= 0) return EconomyMath.BasisPoints;
            int sorted = Math.Max(0, Math.Min(EconomyMath.BasisPoints, sortedShareBp));
            long weightBp = sorted + (long)(EconomyMath.BasisPoints - sorted) * RegionalOnTimePercent / 100;
            long onTime = EconomyMath.MulDiv(Math.Min(due, Math.Max(0, delivered)), weightBp, EconomyMath.BasisPoints);
            return (int)Math.Min(EconomyMath.BasisPoints, EconomyMath.MulDiv(onTime, EconomyMath.BasisPoints, due));
        }

        /// <summary>Points of quality of life from the post at a home: its post score times the office's reliability, times <see cref="QualityWeightPercent"/>.</summary>
        public static int QualityBonus(int postScore, int reliabilityBp) =>
            (int)(Math.Max(0, Math.Min(100, postScore)) * (long)Math.Max(0, Math.Min(EconomyMath.BasisPoints, reliabilityBp))
                  * QualityWeightPercent / (100L * EconomyMath.BasisPoints));

        /// <summary>
        /// The month's rounds: each office's stops, swept round it by bearing
        /// (then distance, then key), cut into rounds of at most
        /// <see cref="MaxStopsPerRound"/> stops and <see cref="MaxDailyItemsPerRound"/>
        /// items a day. Stops without an office or without mail are left out.
        /// Deterministic: offices by id, fixed orders, integer amounts.
        /// </summary>
        public static List<PostRound> Plan(IReadOnlyList<MailStop> stops, IReadOnlyList<ServicePoint> offices, int daysInMonth, ref int nextRoundId)
        {
            int days = Math.Max(1, daysInMonth);
            var rounds = new List<PostRound>();
            var byOffice = new SortedDictionary<int, List<MailStop>>();
            foreach (MailStop s in stops)
            {
                if (s.Office == 0 || s.Items <= 0) continue;
                if (!byOffice.TryGetValue(s.Office, out List<MailStop> list)) byOffice[s.Office] = list = new List<MailStop>();
                list.Add(s);
            }

            var where = new Dictionary<int, ServicePoint>();
            foreach (ServicePoint p in offices) where[p.Id] = p;
            foreach (KeyValuePair<int, List<MailStop>> e in byOffice)
            {
                if (!where.TryGetValue(e.Key, out ServicePoint office)) continue;
                List<MailStop> list = e.Value;
                list.Sort((a, b) =>
                {
                    int c = Bearing(office, a).CompareTo(Bearing(office, b));
                    if (c != 0) return c;
                    c = Distance2(office, a).CompareTo(Distance2(office, b));
                    return c != 0 ? c : a.Key.CompareTo(b.Key);
                });

                int start = 0, daily = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    int d = Daily(list[i].Items, days);
                    if (i > start && (i - start >= MaxStopsPerRound || daily + d > MaxDailyItemsPerRound))
                    {
                        rounds.Add(Round(list, start, i, e.Key, days, nextRoundId++));
                        start = i;
                        daily = 0;
                    }

                    daily += d;
                }

                if (start < list.Count) rounds.Add(Round(list, start, list.Count, e.Key, days, nextRoundId++));
            }

            return rounds;
        }

        static int Daily(int items, int days) => (int)((items + (long)days - 1) / days);

        static PostRound Round(List<MailStop> list, int from, int to, int office, int days, int id)
        {
            double sx = 0, sz = 0;
            long items = 0;
            for (int i = from; i < to; i++)
            {
                sx += list[i].X;
                sz += list[i].Z;
                items += list[i].Items;
            }

            int n = to - from;
            double cx = sx / n, cz = sz / n;
            int park = from;
            double best = double.MaxValue;
            for (int i = from; i < to; i++)
            {
                double dx = list[i].X - cx, dz = list[i].Z - cz, d = dx * dx + dz * dz;
                if (d < best)
                {
                    best = d;
                    park = i;
                }
            }

            int monthly = (int)Math.Min(int.MaxValue, items);
            return new PostRound
            {
                Id = id,
                Office = office,
                X = list[park].X,
                Z = list[park].Z,
                Stops = n,
                MonthlyItems = monthly,
                DailyItems = Daily(monthly, days),
                ServiceSeconds = Math.Min(MaxRoundSeconds, BaseRoundSeconds + n * SecondsPerStop),
            };
        }

        /// <summary>A bearing round the office in [0, 4) without trigonometry (the "diamond angle"), so the sweep is the same everywhere.</summary>
        static double Bearing(in ServicePoint office, in MailStop s)
        {
            double dx = s.X - (double)office.X, dz = s.Z - (double)office.Z;
            double sum = Math.Abs(dx) + Math.Abs(dz);
            if (sum == 0) return 0;
            double p = dz / sum;
            if (dx >= 0) return dz >= 0 ? p : 4 + p;
            return 2 - p;
        }

        static double Distance2(in ServicePoint office, in MailStop s)
        {
            double dx = s.X - (double)office.X, dz = s.Z - (double)office.Z;
            return dx * dx + dz * dz;
        }
    }

    /// <summary>
    /// The post's state (issue #296): this month's rounds and the call each has
    /// out, mail due and delivered per post office, last month's reliability
    /// per office, and the totals. Pure and saved (<see cref="Write"/>); the
    /// simulation (<c>Simulation/Services/PostalSystem.cs</c>) feeds it.
    /// </summary>
    public sealed class PostalLedger
    {
        /// <summary>Format of <see cref="Write"/>; 1 is the first.</summary>
        public const int SaveVersion = 1;

        readonly SortedDictionary<int, PostRound> m_Rounds = new SortedDictionary<int, PostRound>();
        readonly SortedDictionary<long, int> m_JobRound = new SortedDictionary<long, int>();
        readonly SortedDictionary<int, long> m_RoundJob = new SortedDictionary<int, long>();
        readonly SortedDictionary<int, long[]> m_Month = new SortedDictionary<int, long[]>(); // office: due, delivered
        readonly SortedDictionary<int, int> m_Reliability = new SortedDictionary<int, int>();

        public int NextRoundId = 1;

        /// <summary>This month's mail: all of it, the part no post office serves, and the share sorted in the city (bp).</summary>
        public long MailThisMonth { get; private set; }
        public long UnservedThisMonth { get; private set; }
        public int SortedShareBp { get; private set; }

        /// <summary>Totals since the game started: items due on rounds, delivered, and rounds that did not get out or back in time.</summary>
        public long TotalDue { get; private set; }
        public long TotalDelivered { get; private set; }
        public int RoundsMissed { get; private set; }

        public IEnumerable<PostRound> Rounds => m_Rounds.Values;
        public int RoundCount => m_Rounds.Count;

        /// <summary>The calls out now (waiting, or a van on the round), in job order.</summary>
        public IEnumerable<long> OpenJobs => m_JobRound.Keys;

        /// <summary>A post office's reliability over last month, basis points; full for an office with no month behind it.</summary>
        public int ReliabilityBp(int office) => m_Reliability.TryGetValue(office, out int bp) ? bp : EconomyMath.BasisPoints;

        /// <summary>Items due and delivered so far this month at an office.</summary>
        public long DueThisMonth(int office) => m_Month.TryGetValue(office, out long[] m) ? m[0] : 0;
        public long DeliveredThisMonth(int office) => m_Month.TryGetValue(office, out long[] m) ? m[1] : 0;

        /// <summary>
        /// Ends the month and starts the next: every office's reliability is
        /// worked out from the month gone (with the sorting share it had), the
        /// rounds are replaced, and the totals of the new month set. Returns the
        /// calls still out, for the caller to cancel (their mail is late).
        /// </summary>
        public List<long> StartMonth(List<PostRound> rounds, long mail, long unserved, int sortedShareBp)
        {
            m_Reliability.Clear();
            foreach (KeyValuePair<int, long[]> e in m_Month)
            {
                m_Reliability[e.Key] = PostalRules.ReliabilityBp(e.Value[0], e.Value[1], SortedShareBp);
            }

            var open = new List<long>(m_JobRound.Keys);
            m_JobRound.Clear();
            m_RoundJob.Clear();
            m_Month.Clear();
            m_Rounds.Clear();
            foreach (PostRound r in rounds ?? new List<PostRound>()) m_Rounds[r.Id] = r;
            MailThisMonth = Math.Max(0, mail);
            UnservedThisMonth = Math.Max(0, unserved);
            SortedShareBp = Math.Max(0, Math.Min(EconomyMath.BasisPoints, sortedShareBp));
            return open;
        }

        /// <summary>
        /// Today's rounds: each round's day of mail falls due; those whose call
        /// from an earlier day is still out are not sent again (that day's mail is
        /// late). Returns the rounds to call, by id.
        /// </summary>
        public List<PostRound> ReleaseDay()
        {
            var send = new List<PostRound>();
            foreach (PostRound r in m_Rounds.Values)
            {
                Month(r.Office)[0] += r.DailyItems;
                TotalDue += r.DailyItems;
                if (m_RoundJob.ContainsKey(r.Id)) RoundsMissed++;
                else send.Add(r);
            }

            return send;
        }

        /// <summary>A round's call was made: <paramref name="job"/> answers it.</summary>
        public void Released(int round, long job)
        {
            m_RoundJob[round] = job;
            m_JobRound[job] = round;
        }

        /// <summary>A round's van finished it: the day's mail is delivered. False for a call this ledger does not know (last month's).</summary>
        public bool Delivered(long job)
        {
            if (!m_JobRound.TryGetValue(job, out int round)) return false;
            Forget(job, round);
            if (!m_Rounds.TryGetValue(round, out PostRound r)) return true;
            Month(r.Office)[1] += r.DailyItems;
            TotalDelivered += r.DailyItems;
            return true;
        }

        /// <summary>A round's call ended without the work (no van, expired, cancelled).</summary>
        public void Failed(long job)
        {
            if (!m_JobRound.TryGetValue(job, out int round)) return;
            Forget(job, round);
            RoundsMissed++;
        }

        void Forget(long job, int round)
        {
            m_JobRound.Remove(job);
            m_RoundJob.Remove(round);
        }

        long[] Month(int office)
        {
            if (!m_Month.TryGetValue(office, out long[] m)) m_Month[office] = m = new long[2];
            return m;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(NextRoundId);
            w.Write(MailThisMonth);
            w.Write(UnservedThisMonth);
            w.Write(SortedShareBp);
            w.Write(TotalDue);
            w.Write(TotalDelivered);
            w.Write(RoundsMissed);

            w.Write(m_Rounds.Count);
            foreach (PostRound r in m_Rounds.Values)
            {
                w.Write(r.Id);
                w.Write(r.Office);
                w.Write(r.X);
                w.Write(r.Z);
                w.Write(r.Stops);
                w.Write(r.MonthlyItems);
                w.Write(r.DailyItems);
                w.Write(r.ServiceSeconds);
            }

            w.Write(m_JobRound.Count);
            foreach (KeyValuePair<long, int> e in m_JobRound)
            {
                w.Write(e.Key);
                w.Write(e.Value);
            }

            w.Write(m_Month.Count);
            foreach (KeyValuePair<int, long[]> e in m_Month)
            {
                w.Write(e.Key);
                w.Write(e.Value[0]);
                w.Write(e.Value[1]);
            }

            w.Write(m_Reliability.Count);
            foreach (KeyValuePair<int, int> e in m_Reliability)
            {
                w.Write(e.Key);
                w.Write(e.Value);
            }
        }

        public static PostalLedger Read(BinaryReader r, int version = SaveVersion)
        {
            var l = new PostalLedger
            {
                NextRoundId = r.ReadInt32(),
                MailThisMonth = r.ReadInt64(),
                UnservedThisMonth = r.ReadInt64(),
                SortedShareBp = r.ReadInt32(),
                TotalDue = r.ReadInt64(),
                TotalDelivered = r.ReadInt64(),
                RoundsMissed = r.ReadInt32(),
            };

            int rounds = r.ReadInt32();
            for (int i = 0; i < rounds; i++)
            {
                var p = new PostRound
                {
                    Id = r.ReadInt32(),
                    Office = r.ReadInt32(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    Stops = r.ReadInt32(),
                    MonthlyItems = r.ReadInt32(),
                    DailyItems = r.ReadInt32(),
                    ServiceSeconds = r.ReadInt32(),
                };
                l.m_Rounds[p.Id] = p;
            }

            int jobs = r.ReadInt32();
            for (int i = 0; i < jobs; i++)
            {
                long job = r.ReadInt64();
                int round = r.ReadInt32();
                l.Released(round, job);
            }

            int months = r.ReadInt32();
            for (int i = 0; i < months; i++)
            {
                int office = r.ReadInt32();
                l.m_Month[office] = new[] { r.ReadInt64(), r.ReadInt64() };
            }

            int rel = r.ReadInt32();
            for (int i = 0; i < rel; i++)
            {
                int office = r.ReadInt32();
                l.m_Reliability[office] = r.ReadInt32();
            }

            return l;
        }
    }
}
