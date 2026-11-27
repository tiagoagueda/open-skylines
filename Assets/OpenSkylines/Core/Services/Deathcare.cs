using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>Where one of the deceased is (issue #291).</summary>
    public enum DeceasedState : byte
    {
        /// <summary>At home, no hearse called yet (none free, or every cemetery and crematorium full).</summary>
        AtHome,

        /// <summary>At home, a hearse is called or on its way.</summary>
        Called,

        /// <summary>Collected: in the hearse on its way back.</summary>
        InHearse,

        /// <summary>Collected, kept in a deathcare building's cold room until a grave or a cremation is free.</summary>
        Stored,
    }

    /// <summary>One of the deceased the city's deathcare has not laid to rest yet.</summary>
    public sealed class Deceased
    {
        public long Id { get; internal set; }

        /// <summary>Where they are: their home, or the building they are kept at.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }

        public int DiedDay { get; internal set; }
        public uint HouseholdId { get; internal set; }
        public DeceasedState State { get; internal set; }

        /// <summary>The hearse's job (<see cref="ServiceDispatcher"/>), or 0.</summary>
        public long Job { get; internal set; }

        /// <summary>The building keeping them (<see cref="DeceasedState.Stored"/>), or 0.</summary>
        public int Building { get; internal set; }

        /// <summary>Not collected yet: lowers satisfaction and health nearby.</summary>
        public bool Uncollected => State == DeceasedState.AtHome || State == DeceasedState.Called;
    }

    /// <summary>What deathcare has done since the game started (saved).</summary>
    public sealed class DeathcareStats
    {
        public int Deaths;
        public int Buried;
        public int Cremated;

        /// <summary>Taken by the region's undertakers: the city runs no deathcare, or nobody came within <see cref="Deathcare.MaxWaitDays"/>.</summary>
        public int Elsewhere;

        /// <summary>Of <see cref="Elsewhere"/>: those who waited <see cref="Deathcare.MaxWaitDays"/> in a city that has deathcare.</summary>
        public int Overdue;
    }

    /// <summary>
    /// Deathcare (issue #291; docs/design/SERVICES.md "Deathcare"):
    /// cemeteries (<see cref="ServiceDemand.Graves"/>: capacity is graves, which
    /// fill up over the years) and crematoria (<see cref="ServiceDemand.Cremations"/>:
    /// capacity is cremations a month, times staffing). Their hearses (the
    /// type's <c>vehicles</c>) collect the deceased through
    /// <see cref="ServiceDispatcher"/>. The rules and constants; the state is
    /// <see cref="DeathcareLedger"/>.
    /// </summary>
    public static class Deathcare
    {
        /// <summary>The service category (and the ruleset's <c>services</c> entry) of cemeteries and crematoria.</summary>
        public const string Category = "deathcare";

        /// <summary>The dispatcher's handler key for a hearse call.</summary>
        public const string CallKind = "deathcare.body";

        /// <summary>Days the deceased wait for the city's hearses; after that the family turns to the region's undertakers.</summary>
        public const int MaxWaitDays = 10;

        /// <summary>Within this of a home, the uncollected deceased count against it, metres.</summary>
        public const float NuisanceRadiusMetres = 300f;

        /// <summary>Quality of life points lost per uncollected body in reach, waiting since before today.</summary>
        public const int PenaltyPerBody = 5;

        /// <summary>Most quality of life points lost to uncollected bodies.</summary>
        public const int MaxPenalty = 25;

        /// <summary>Share of the quality penalty taken off healthcare access as well (disease risk), per cent.</summary>
        public const int HealthSharePercent = 50;

        /// <summary>Whether a type is a cemetery or a crematorium.</summary>
        public static bool IsDeathcare(ServiceType t) => t != null && (t.Demand == ServiceDemand.Graves || t.Demand == ServiceDemand.Cremations);

        /// <summary>Quality of life points lost to <paramref name="bodies"/> uncollected in reach.</summary>
        public static int Penalty(int bodies) => Math.Min(MaxPenalty, Math.Max(0, bodies) * PenaltyPerBody);

        /// <summary>Healthcare access points lost for a quality penalty.</summary>
        public static int HealthPenalty(int qualityPenalty) => qualityPenalty * HealthSharePercent / 100;

        /// <summary>Cremations a crematorium can do this month at a staffing (0 to 10 000).</summary>
        public static int CremationsPerMonth(ServiceType t, int staffingBp) =>
            t == null ? 0 : (int)((long)t.Capacity * Math.Max(0, Math.Min(10_000, staffingBp)) / 10_000);
    }

    /// <summary>
    /// The city's deathcare, deterministic and saved: the deceased not yet laid
    /// to rest, graves taken in each cemetery, cremations this month at each
    /// crematorium. Every day (<see cref="Day"/>) it calls a hearse for each of
    /// the deceased at home while some cemetery or crematorium has room; the
    /// hearse (this is its <see cref="ServiceJobHandler"/>) collects them, and
    /// back at its building they are buried or cremated there, else at the
    /// nearest building with room, else kept in its cold room until one has.
    /// A city with no cemetery or crematorium at all leaves its dead to the
    /// region, at once, as before #291. Nobody waits more than
    /// <see cref="Deathcare.MaxWaitDays"/>.
    /// </summary>
    public sealed class DeathcareLedger : ServiceJobHandler
    {
        readonly SortedDictionary<long, Deceased> m_Deceased = new SortedDictionary<long, Deceased>();
        readonly SortedDictionary<int, int> m_Graves = new SortedDictionary<int, int>();
        readonly SortedDictionary<int, int> m_Cremations = new SortedDictionary<int, int>();
        readonly SortedDictionary<int, ServicePoint> m_Buildings = new SortedDictionary<int, ServicePoint>();
        ServiceRegistry m_Registry = new ServiceRegistry();
        long m_NextId = 1;
        int m_Today;

        public DeathcareStats Stats { get; private set; } = new DeathcareStats();

        /// <summary>The deceased not yet laid to rest, by id.</summary>
        public IEnumerable<Deceased> Deceased => m_Deceased.Values;

        public Deceased Find(long id) => m_Deceased.TryGetValue(id, out Deceased d) ? d : null;

        /// <summary>The last day <see cref="Day"/> ran.</summary>
        public int Today => m_Today;

        /// <summary>Graves taken in a cemetery.</summary>
        public int GravesUsed(int building) => m_Graves.TryGetValue(building, out int n) ? n : 0;

        /// <summary>Cremations at a crematorium this month.</summary>
        public int CremationsThisMonth(int building) => m_Cremations.TryGetValue(building, out int n) ? n : 0;

        /// <summary>The deceased not collected yet.</summary>
        public int Uncollected
        {
            get
            {
                int n = 0;
                foreach (Deceased d in m_Deceased.Values)
                {
                    if (d.Uncollected) n++;
                }

                return n;
            }
        }

        /// <summary>Whether the city has any cemetery or crematorium (open or not): its dead are then its own to collect.</summary>
        public bool RunsDeathcare
        {
            get
            {
                foreach (ServicePoint p in m_Buildings.Values)
                {
                    if (Deathcare.IsDeathcare(m_Registry.Find(p.TypeKey))) return true;
                }

                return false;
            }
        }

        /// <summary>The service buildings now (only the deathcare ones are used), and their types.</summary>
        public void SetBuildings(IEnumerable<ServicePoint> buildings, ServiceRegistry registry)
        {
            m_Registry = registry ?? new ServiceRegistry();
            m_Buildings.Clear();
            if (buildings == null) return;
            foreach (ServicePoint p in buildings)
            {
                m_Buildings[p.Id] = p;
            }
        }

        /// <summary>Graves left in all open cemeteries.</summary>
        public int GravesLeft()
        {
            int n = 0;
            foreach (ServicePoint p in m_Buildings.Values)
            {
                ServiceType t = m_Registry.Find(p.TypeKey);
                if (p.Open && t != null && t.Demand == ServiceDemand.Graves) n += Math.Max(0, t.Capacity - GravesUsed(p.Id));
            }

            return n;
        }

        /// <summary>Whether a building can take one more now: an open cemetery with a free grave, or an open crematorium under this month's cremations.</summary>
        public bool HasRoom(int building)
        {
            if (!m_Buildings.TryGetValue(building, out ServicePoint p) || !p.Open) return false;
            ServiceType t = m_Registry.Find(p.TypeKey);
            if (t == null) return false;
            if (t.Demand == ServiceDemand.Graves) return GravesUsed(p.Id) < t.Capacity;
            if (t.Demand == ServiceDemand.Cremations) return CremationsThisMonth(p.Id) < Deathcare.CremationsPerMonth(t, p.StaffingBp);
            return false;
        }

        bool AnyRoom()
        {
            foreach (int id in m_Buildings.Keys)
            {
                if (HasRoom(id)) return true;
            }

            return false;
        }

        /// <summary>The building with room nearest a place (ties by id), or 0.</summary>
        int NearestWithRoom(float x, float z)
        {
            int best = 0;
            float bestD = float.MaxValue;
            foreach (ServicePoint p in m_Buildings.Values)
            {
                if (!HasRoom(p.Id)) continue;
                float dx = p.X - x, dz = p.Z - z, d = dx * dx + dz * dz;
                if (d < bestD)
                {
                    bestD = d;
                    best = p.Id;
                }
            }

            return best;
        }

        /// <summary>
        /// Someone died at home at (<paramref name="x"/>, <paramref name="z"/>)
        /// (the homeless: where they were). Returns their id, or 0 when the
        /// city runs no deathcare and the region took them at once.
        /// </summary>
        public long Died(float x, float z, int day, uint householdId)
        {
            Stats.Deaths++;
            if (!RunsDeathcare)
            {
                Stats.Elsewhere++;
                return 0;
            }

            var d = new Deceased { Id = m_NextId++, X = x, Z = z, DiedDay = day, HouseholdId = householdId, State = DeceasedState.AtHome };
            m_Deceased[d.Id] = d;
            return d.Id;
        }

        /// <summary>A new month: every crematorium can cremate its month's capacity again.</summary>
        public void NewMonth() => m_Cremations.Clear();

        /// <summary>
        /// The day's round, in id order: the region takes those who waited too
        /// long (or all, when the city has no deathcare any more); the kept
        /// deceased go to a building with room; hearses are called for those
        /// at home while there is room somewhere. With no hearses (no
        /// dispatcher, or no deathcare type with vehicles) they go to the
        /// nearest building with room at once.
        /// </summary>
        public void Day(int today, ServiceDispatcher dispatcher, ulong tick)
        {
            m_Today = today;
            bool runs = RunsDeathcare;
            var ids = new List<long>(m_Deceased.Keys);
            foreach (long id in ids)
            {
                if (!m_Deceased.TryGetValue(id, out Deceased d)) continue;
                bool overdue = today - d.DiedDay >= Deathcare.MaxWaitDays;
                switch (d.State)
                {
                    case DeceasedState.AtHome:
                        if (!runs || overdue)
                        {
                            Elsewhere(d, runs, dispatcher, tick);
                        }
                        else if (dispatcher == null || !dispatcher.HasFleet(Deathcare.Category))
                        {
                            // No hearses (no dispatcher in this world, or types without vehicles): the family brings them.
                            int to = NearestWithRoom(d.X, d.Z);
                            if (to != 0) LayToRest(d, to);
                        }
                        else if (AnyRoom())
                        {
                            d.State = DeceasedState.Called;
                            d.Job = dispatcher.Call(new ServiceCall
                            {
                                Category = Deathcare.Category, Kind = Deathcare.CallKind, X = d.X, Z = d.Z, Target = d.Id, Amount = 1,
                            }, tick);
                        }

                        break;

                    case DeceasedState.Called:
                        if (dispatcher == null || dispatcher.Job(d.Job) == null)
                        {
                            d.State = DeceasedState.AtHome; // the call was lost (a loaded game without it): call again tomorrow
                            d.Job = 0;
                        }

                        break;

                    case DeceasedState.InHearse:
                        // Its hearse's building was pulled down: the hearse never comes back.
                        if (dispatcher == null || dispatcher.Job(d.Job) == null) Deliver(d, d.Building);
                        break;

                    case DeceasedState.Stored:
                        if (!runs || overdue)
                        {
                            Elsewhere(d, runs, dispatcher, tick);
                        }
                        else
                        {
                            int to = HasRoom(d.Building) ? d.Building : NearestWithRoom(d.X, d.Z);
                            if (to != 0) LayToRest(d, to);
                        }

                        break;
                }
            }

            // Forget the graves of cemeteries that were pulled down (ids are never reused).
            var gone = new List<int>();
            foreach (int b in m_Graves.Keys)
            {
                if (!m_Buildings.ContainsKey(b)) gone.Add(b);
            }

            foreach (int b in gone) m_Graves.Remove(b);
        }

        /// <summary>Uncollected deceased within <see cref="Deathcare.NuisanceRadiusMetres"/> of a place, waiting since before today.</summary>
        public int UncollectedNear(float x, float z)
        {
            if (m_Deceased.Count == 0) return 0;
            const float r2 = Deathcare.NuisanceRadiusMetres * Deathcare.NuisanceRadiusMetres;
            int n = 0;
            foreach (Deceased d in m_Deceased.Values)
            {
                if (!d.Uncollected || d.DiedDay >= m_Today) continue;
                float dx = d.X - x, dz = d.Z - z;
                if (dx * dx + dz * dz <= r2) n++;
            }

            return n;
        }

        /// <summary>Quality of life points a place loses to the uncollected deceased near it.</summary>
        public int PenaltyAt(float x, float z) => Deathcare.Penalty(UncollectedNear(x, z));

        void Elsewhere(Deceased d, bool overdue, ServiceDispatcher dispatcher, ulong tick)
        {
            m_Deceased.Remove(d.Id);
            Stats.Elsewhere++;
            if (overdue) Stats.Overdue++;
            if (d.State == DeceasedState.Called && d.Job != 0) dispatcher?.Cancel(d.Job, tick);
        }

        void LayToRest(Deceased d, int building)
        {
            ServiceType t = m_Buildings.TryGetValue(building, out ServicePoint p) ? m_Registry.Find(p.TypeKey) : null;
            if (t != null && t.Demand == ServiceDemand.Graves)
            {
                m_Graves[building] = GravesUsed(building) + 1;
                Stats.Buried++;
            }
            else
            {
                m_Cremations[building] = CremationsThisMonth(building) + 1;
                Stats.Cremated++;
            }

            m_Deceased.Remove(d.Id);
        }

        /// <summary>Back at <paramref name="building"/>: laid to rest there, else at the nearest with room, else kept there (or wherever they are, when it has gone).</summary>
        void Deliver(Deceased d, int building)
        {
            if (m_Buildings.TryGetValue(building, out ServicePoint home))
            {
                d.X = home.X;
                d.Z = home.Z;
            }

            int to = HasRoom(building) ? building : NearestWithRoom(d.X, d.Z);
            if (to != 0)
            {
                LayToRest(d, to);
                return;
            }

            d.State = DeceasedState.Stored;
            d.Job = 0;
            d.Building = m_Buildings.ContainsKey(building) ? building : 0;
        }

        Deceased Of(ServiceJob job) => job != null && m_Deceased.TryGetValue(job.Call.Target, out Deceased d) && d.Job == job.Id ? d : null;

        // ---------------------------------------------------------------- the hearses

        /// <summary>The hearse is there: they are collected.</summary>
        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            Deceased d = Of(job);
            if (d == null) return;
            d.State = DeceasedState.InHearse;
            d.Building = job.Building;
        }

        /// <summary>Back at its building: buried or cremated there, or at the nearest with room, or kept.</summary>
        public override void Returned(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            Deceased d = Of(job);
            if (d != null) Deliver(d, job.Building);
        }

        /// <summary>No hearse came (none in the city, or cancelled): call again tomorrow.</summary>
        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
        {
            Deceased d = Of(job);
            if (d == null || d.State != DeceasedState.Called) return;
            d.State = DeceasedState.AtHome;
            d.Job = 0;
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Format of <see cref="Write"/>; 1 is the first.</summary>
        public const int SaveVersion = 1;

        /// <summary>Writes the totals, the graves, this month's cremations and the deceased, in id order. Not the buildings.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_NextId);
            w.Write(m_Today);
            w.Write(Stats.Deaths);
            w.Write(Stats.Buried);
            w.Write(Stats.Cremated);
            w.Write(Stats.Elsewhere);
            w.Write(Stats.Overdue);
            WriteCounts(w, m_Graves);
            WriteCounts(w, m_Cremations);
            w.Write(m_Deceased.Count);
            foreach (Deceased d in m_Deceased.Values)
            {
                w.Write(d.Id);
                w.Write(d.X);
                w.Write(d.Z);
                w.Write(d.DiedDay);
                w.Write(d.HouseholdId);
                w.Write((byte)d.State);
                w.Write(d.Job);
                w.Write(d.Building);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything but the buildings.</summary>
        public void Read(BinaryReader r, int version = SaveVersion)
        {
            Clear();
            m_NextId = r.ReadInt64();
            m_Today = r.ReadInt32();
            Stats = new DeathcareStats
            {
                Deaths = r.ReadInt32(),
                Buried = r.ReadInt32(),
                Cremated = r.ReadInt32(),
                Elsewhere = r.ReadInt32(),
                Overdue = r.ReadInt32(),
            };
            ReadCounts(r, m_Graves);
            ReadCounts(r, m_Cremations);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var d = new Deceased
                {
                    Id = r.ReadInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    DiedDay = r.ReadInt32(),
                    HouseholdId = r.ReadUInt32(),
                    State = (DeceasedState)r.ReadByte(),
                    Job = r.ReadInt64(),
                    Building = r.ReadInt32(),
                };
                m_Deceased[d.Id] = d;
            }
        }

        /// <summary>Nobody waiting, no graves taken, the totals from the start. Keeps the buildings.</summary>
        public void Clear()
        {
            m_Deceased.Clear();
            m_Graves.Clear();
            m_Cremations.Clear();
            m_NextId = 1;
            m_Today = 0;
            Stats = new DeathcareStats();
        }

        static void WriteCounts(BinaryWriter w, SortedDictionary<int, int> counts)
        {
            w.Write(counts.Count);
            foreach (KeyValuePair<int, int> c in counts)
            {
                w.Write(c.Key);
                w.Write(c.Value);
            }
        }

        static void ReadCounts(BinaryReader r, SortedDictionary<int, int> counts)
        {
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int key = r.ReadInt32();
                counts[key] = r.ReadInt32();
            }
        }
    }
}
