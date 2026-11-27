using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Taxis in a country's rules (issue #184), from the ruleset's
    /// <c>transit.taxis</c> table: how many licences the municipality issues
    /// for its population, and the metered tariff. Taxis are private: the
    /// fares go to the drivers, not the budget.
    /// </summary>
    public sealed class TaxiRules
    {
        /// <summary>Licences per 10 000 residents (Portugal: about 13 800 for 10.4 million, 1.3 per 1 000).</summary>
        public int LicencesPer10kResidents = 13;

        /// <summary>Fewest licences a municipality with any residents has (every Portuguese concelho has a few).</summary>
        public int MinLicences = 2;

        /// <summary>Most licences, whatever the population; 0: no cap.</summary>
        public int MaxLicences;

        /// <summary>The meter: flag fall, per kilometre, and per hour of slow or standing time, cents (Portugal 2024: about €3.25, €0.50, €15).</summary>
        public long FlagFallCents = 325;
        public long PerKmCents = 50;
        public long PerHourCents = 1_500;

        /// <summary>Speed below which the meter runs by time rather than distance, m/s (about 15 km/h).</summary>
        public float MeteredSpeed = 4.2f;

        /// <summary>Longest someone waits for a taxi before going another way, seconds of the movement clock.</summary>
        public int MaxWaitSeconds = 15 * 60;

        /// <summary>Furthest a waiting taxi is sent to pick someone up, metres (straight line from its rank).</summary>
        public float MaxPickupMetres = 4_000f;

        /// <summary>Licences issued for a population.</summary>
        public int LicencesFor(int residents)
        {
            if (residents <= 0) return 0;
            long n = ((long)residents * Math.Max(0, LicencesPer10kResidents) + 5_000) / 10_000;
            n = Math.Max(n, MinLicences);
            if (MaxLicences > 0) n = Math.Min(n, MaxLicences);
            return (int)Math.Max(0, Math.Min(int.MaxValue, n));
        }

        /// <summary>
        /// What the meter shows at the end of a ride of <paramref name="metres"/> on the
        /// road taking <paramref name="seconds"/>: the flag fall, the distance, and the
        /// time beyond what the distance would take at <see cref="MeteredSpeed"/>.
        /// </summary>
        public long FareCents(float metres, float seconds)
        {
            metres = Math.Max(0f, metres);
            float slow = Math.Max(0f, seconds - metres / Math.Max(0.1f, MeteredSpeed));
            return FlagFallCents + (long)Math.Round(PerKmCents * metres / 1000.0) + (long)Math.Round(PerHourCents * slow / 3600.0);
        }

        public TaxiRules Clone() => (TaxiRules)MemberwiseClone();
    }

    /// <summary>A taxi rank: reserved kerb bays where taxis wait (a road's <c>BayUse.Taxi</c> bays).</summary>
    public struct TaxiRank
    {
        /// <summary>A stable key (the kerb's parking key), the same on every run.</summary>
        public long Id;
        public float X;
        public float Z;
        public int Bays;
    }

    /// <summary>What a taxi is doing. Part of the save format: append only.</summary>
    public enum TaxiStatus : byte
    {
        /// <summary>Waiting at a rank for a fare.</summary>
        AtRank,
        /// <summary>On its way to pick someone up.</summary>
        ToPickup,
        /// <summary>A passenger on board.</summary>
        Carrying,
        /// <summary>Empty, going back to a rank.</summary>
        ToRank,
    }

    /// <summary>One licensed taxi. Read only outside the fleet.</summary>
    public sealed class Taxi
    {
        public int Id { get; internal set; }
        public TaxiStatus Status { get; internal set; }

        /// <summary>The rank it waits at or goes to (<see cref="TaxiRank.Id"/>).</summary>
        public long Rank { get; internal set; }

        /// <summary>The ride it is on, or 0.</summary>
        public long Ride { get; internal set; }

        /// <summary>The traffic agent driving the leg, or -1 (at a rank, or a leg timed by estimate).</summary>
        public int Agent { get; internal set; } = -1;

        /// <summary>When an estimated leg ends.</summary>
        public ulong Until { get; internal set; }

        /// <summary>Where it is (at a rank) or where the leg goes.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }
    }

    /// <summary>Where a ride is. Part of the save format: append only.</summary>
    public enum TaxiRideStatus : byte
    {
        /// <summary>No taxi free yet.</summary>
        Waiting,
        /// <summary>A taxi is coming.</summary>
        PickingUp,
        /// <summary>On board.</summary>
        Riding,
    }

    /// <summary>A hail: someone wants a taxi from one place to another. Read only outside the fleet.</summary>
    public sealed class TaxiRide
    {
        public long Id { get; internal set; }
        public TaxiRideStatus Status { get; internal set; }
        public float FromX { get; internal set; }
        public float FromZ { get; internal set; }
        public float ToX { get; internal set; }
        public float ToZ { get; internal set; }
        public ulong HailTick { get; internal set; }
        public ulong PickupTick { get; internal set; }
        public int Taxi { get; internal set; }
    }

    /// <summary>A ride that ended: dropped off, or given up waiting.</summary>
    public struct TaxiRideEnd
    {
        public long Ride;
        public bool Arrived;
        public ulong Tick;

        /// <summary>Seconds from the hail to the drop-off (or to giving up).</summary>
        public int TravelSeconds;

        /// <summary>Seconds from the hail to the pick-up.</summary>
        public int WaitSeconds;

        /// <summary>What the meter showed, cents (0 when it never came).</summary>
        public long FareCents;
    }

    /// <summary>What the taxis have done since the game started (saved).</summary>
    public sealed class TaxiStats
    {
        public int Hails;
        public int Pickups;
        public int Rides;
        public int GaveUp;
        public long FareCents;
        public ulong WaitTicks;
        public int Estimated;
    }

    /// <summary>How taxis get about: the simulation's traffic, or in tests anything.</summary>
    public interface ITaxiRoads
    {
        /// <summary>
        /// Puts a taxi on the road for one leg, leaving at <paramref name="tick"/>. Returns
        /// the traffic agent (report its end with <see cref="TaxiFleet.DriveEnded"/>), or -1:
        /// the fleet then times the leg by an estimate.
        /// </summary>
        int Drive(float fromX, float fromZ, float toX, float toZ, ulong tick);
    }

    /// <summary>
    /// The city's taxis (issue #184; see docs/TRANSIT.md "Taxis"). As many
    /// taxis as the municipality's licences wait at the taxi ranks, spread
    /// over them by their bays. A hail (<see cref="Hail"/>) gets the nearest
    /// waiting taxi (straight line, ties by taxi id) within
    /// <see cref="TaxiRules.MaxPickupMetres"/>; it drives to the passenger,
    /// carries them, is paid the meter and drives back to the nearest rank.
    /// Hails no taxi takes within <see cref="TaxiRules.MaxWaitSeconds"/> give up.
    /// Built like the service dispatcher (<c>ServiceDispatcher</c>): pure and
    /// deterministic (fixed orders, the movement clock) and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class TaxiFleet
    {
        public const float MinLegSeconds = 5f;
        public const float DetourFactor = 1.3f;

        /// <summary>Top speed of a taxi in town, m/s (50 km/h), for estimated legs and quotes.</summary>
        public const float Speed = 13.9f;

        /// <summary>Seconds to call or wave down a taxi and get going, added to every quote.</summary>
        public const float HailSeconds = 60f;

        readonly SortedDictionary<long, TaxiRank> m_Ranks = new SortedDictionary<long, TaxiRank>();
        readonly SortedDictionary<int, Taxi> m_Taxis = new SortedDictionary<int, Taxi>();
        readonly SortedDictionary<long, TaxiRide> m_Rides = new SortedDictionary<long, TaxiRide>();
        readonly Dictionary<int, int> m_ByAgent = new Dictionary<int, int>();
        readonly List<TaxiRideEnd> m_Ended = new List<TaxiRideEnd>();
        int m_NextTaxi = 1;
        long m_NextRide = 1;

        public TaxiRules Rules { get; set; } = new TaxiRules();
        public TaxiStats Stats { get; private set; } = new TaxiStats();

        /// <summary>Licences in force: the fleet grows to this at the ranks, and shrinks as taxis come back.</summary>
        public int Licences { get; private set; }

        public IEnumerable<TaxiRank> Ranks => m_Ranks.Values;
        public IEnumerable<Taxi> Taxis => m_Taxis.Values;
        public IEnumerable<TaxiRide> Rides => m_Rides.Values;
        public int Count => m_Taxis.Count;

        public int Waiting
        {
            get
            {
                int n = 0;
                foreach (Taxi t in m_Taxis.Values) if (t.Status == TaxiStatus.AtRank) n++;
                return n;
            }
        }

        public Taxi TaxiById(int id) => m_Taxis.TryGetValue(id, out Taxi t) ? t : null;
        public TaxiRide Ride(long id) => m_Rides.TryGetValue(id, out TaxiRide r) ? r : null;

        /// <summary>The taxi a traffic agent drives, or null.</summary>
        public Taxi TaxiOfAgent(int agent) => m_ByAgent.TryGetValue(agent, out int id) ? TaxiById(id) : null;

        /// <summary>The ranks as they are now (kerb taxi bays). Not saved: set them again after loading.</summary>
        public void SetRanks(IEnumerable<TaxiRank> ranks)
        {
            m_Ranks.Clear();
            if (ranks == null) return;
            foreach (TaxiRank r in ranks)
            {
                if (r.Bays > 0) m_Ranks[r.Id] = r;
            }
        }

        public void SetLicences(int licences) => Licences = Math.Max(0, licences);

        /// <summary>
        /// Whether a taxi would come to a place, and in about how many seconds: the
        /// nearest rank with a waiting taxi not yet promised to a hail, within reach.
        /// </summary>
        public bool Quote(float x, float z, out float waitSeconds)
        {
            waitSeconds = 0f;
            int promised = 0;
            foreach (TaxiRide r in m_Rides.Values) if (r.Status == TaxiRideStatus.Waiting) promised++;
            if (Waiting - promised <= 0) return false;
            if (!TryNearestTaxi(x, z, out Taxi taxi)) return false;
            waitSeconds = HailSeconds + EstimateSeconds(taxi.X, taxi.Z, x, z);
            return true;
        }

        /// <summary>Someone hails a taxi; returns the ride's id (never reused). Taken at the next <see cref="Update"/>.</summary>
        public long Hail(float fromX, float fromZ, float toX, float toZ, ulong tick)
        {
            var ride = new TaxiRide { Id = m_NextRide++, FromX = fromX, FromZ = fromZ, ToX = toX, ToZ = toZ, HailTick = tick, Status = TaxiRideStatus.Waiting };
            m_Rides[ride.Id] = ride;
            Stats.Hails++;
            return ride.Id;
        }

        /// <summary>The rides that ended since the last call, in the order they ended.</summary>
        public List<TaxiRideEnd> TakeEnded()
        {
            var list = new List<TaxiRideEnd>(m_Ended);
            m_Ended.Clear();
            return list;
        }

        /// <summary>Traffic reports that the agent driving a leg arrived or was taken off: the leg ends at the next update.</summary>
        public void DriveEnded(int agent, ulong tick)
        {
            if (!m_ByAgent.TryGetValue(agent, out int id)) return;
            m_ByAgent.Remove(agent);
            Taxi t = m_Taxis[id];
            t.Agent = -1;
            t.Until = tick;
        }

        /// <summary>The traffic changed under the taxis: legs whose agent <paramref name="kept"/> says is gone end now.</summary>
        public void LoseAgents(Predicate<int> kept, ulong tick)
        {
            var lost = new List<int>();
            foreach (KeyValuePair<int, int> a in m_ByAgent)
            {
                if (kept == null || !kept(a.Key)) lost.Add(a.Key);
            }

            lost.Sort();
            foreach (int agent in lost)
            {
                Stats.Estimated++;
                DriveEnded(agent, tick);
            }
        }

        /// <summary>
        /// Moves every taxi on to <paramref name="tick"/>: legs that ended go on to the next,
        /// the fleet follows the licences and the ranks, hails get taxis or give up.
        /// <paramref name="roads"/> null: every leg by estimate.
        /// </summary>
        public void Update(ulong tick, ITaxiRoads roads)
        {
            var due = new List<int>();
            foreach (Taxi t in m_Taxis.Values)
            {
                if (t.Status != TaxiStatus.AtRank && t.Agent < 0 && t.Until <= tick) due.Add(t.Id);
            }

            foreach (int id in due)
            {
                if (m_Taxis.TryGetValue(id, out Taxi t)) Advance(t, tick, roads);
            }

            Balance(tick, roads);
            Assign(tick, roads);
        }

        void Advance(Taxi t, ulong tick, ITaxiRoads roads)
        {
            m_Rides.TryGetValue(t.Ride, out TaxiRide ride);
            switch (t.Status)
            {
                case TaxiStatus.ToPickup:
                    if (ride == null)
                    {
                        GoToRank(t, tick, roads);
                        return;
                    }

                    ride.Status = TaxiRideStatus.Riding;
                    ride.PickupTick = tick;
                    Stats.Pickups++;
                    Stats.WaitTicks += tick - ride.HailTick;
                    t.Status = TaxiStatus.Carrying;
                    StartLeg(t, ride.FromX, ride.FromZ, ride.ToX, ride.ToZ, tick, roads);
                    return;

                case TaxiStatus.Carrying:
                    if (ride != null)
                    {
                        float dx = ride.ToX - ride.FromX, dz = ride.ToZ - ride.FromZ;
                        float metres = (float)Math.Sqrt(dx * dx + dz * dz) * DetourFactor;
                        float seconds = (tick - ride.PickupTick) / (float)SimConstants.TicksPerSecond;
                        long fare = Rules.FareCents(metres, seconds);
                        Stats.Rides++;
                        Stats.FareCents += fare;
                        m_Rides.Remove(ride.Id);
                        m_Ended.Add(new TaxiRideEnd
                        {
                            Ride = ride.Id, Arrived = true, Tick = tick, FareCents = fare,
                            TravelSeconds = Seconds(tick - ride.HailTick),
                            WaitSeconds = Seconds(ride.PickupTick - ride.HailTick),
                        });
                    }

                    t.Ride = 0;
                    if (!Retire(t)) GoToRank(t, tick, roads);
                    return;

                case TaxiStatus.ToRank:
                    if (Retire(t)) return;
                    if (m_Ranks.TryGetValue(t.Rank, out TaxiRank rank))
                    {
                        t.Status = TaxiStatus.AtRank;
                        t.X = rank.X;
                        t.Z = rank.Z;
                        return;
                    }

                    GoToRank(t, tick, roads); // its rank went: the nearest other
                    return;
            }
        }

        static int Seconds(ulong ticks) => (int)Math.Ceiling(ticks / (double)SimConstants.TicksPerSecond);

        /// <summary>A taxi over the licences stops when it is free (it goes off the road).</summary>
        bool Retire(Taxi t)
        {
            if (m_Taxis.Count <= Licences && m_Ranks.Count > 0) return false;
            Remove(t);
            return true;
        }

        void Remove(Taxi t)
        {
            if (t.Agent >= 0) m_ByAgent.Remove(t.Agent);
            m_Taxis.Remove(t.Id);
        }

        void GoToRank(Taxi t, ulong tick, ITaxiRoads roads)
        {
            if (!TryNearestRank(t.X, t.Z, out TaxiRank rank))
            {
                Remove(t);
                return;
            }

            t.Status = TaxiStatus.ToRank;
            t.Rank = rank.Id;
            StartLeg(t, t.X, t.Z, rank.X, rank.Z, tick, roads);
        }

        /// <summary>The nearest rank with a bay free (taxis there and on their way fewer than its bays), else the nearest; ties by id.</summary>
        bool TryNearestRank(float x, float z, out TaxiRank best)
        {
            best = default;
            if (m_Ranks.Count == 0) return false;
            Dictionary<long, int> use = RankUse();
            float bestFree = float.MaxValue, bestAny = float.MaxValue;
            TaxiRank free = default, any = default;
            foreach (TaxiRank r in m_Ranks.Values)
            {
                float dx = r.X - x, dz = r.Z - z;
                float d = dx * dx + dz * dz;
                if (d < bestAny) { bestAny = d; any = r; }
                if ((use.TryGetValue(r.Id, out int n) ? n : 0) < r.Bays && d < bestFree) { bestFree = d; free = r; }
            }

            best = bestFree < float.MaxValue ? free : any;
            return true;
        }

        Dictionary<long, int> RankUse()
        {
            var use = new Dictionary<long, int>();
            foreach (Taxi t in m_Taxis.Values)
            {
                if (t.Status == TaxiStatus.AtRank || t.Status == TaxiStatus.ToRank) use[t.Rank] = (use.TryGetValue(t.Rank, out int n) ? n : 0) + 1;
            }

            return use;
        }

        /// <summary>New licences put taxis at the ranks with the most bays free; fewer licences, or ranks gone, take waiting ones away (newest first).</summary>
        void Balance(ulong tick, ITaxiRoads roads)
        {
            // Taxis waiting at a rank that has gone drive to another.
            var orphans = new List<Taxi>();
            foreach (Taxi t in m_Taxis.Values)
            {
                if (t.Status == TaxiStatus.AtRank && !m_Ranks.ContainsKey(t.Rank)) orphans.Add(t);
            }

            foreach (Taxi t in orphans) GoToRank(t, tick, roads);

            int target = m_Ranks.Count == 0 ? 0 : Licences;
            if (m_Taxis.Count > target)
            {
                var idle = new List<Taxi>();
                foreach (Taxi t in m_Taxis.Values) if (t.Status == TaxiStatus.AtRank) idle.Add(t);
                for (int i = idle.Count - 1; i >= 0 && m_Taxis.Count > target; i--) Remove(idle[i]);
                return;
            }

            if (m_Taxis.Count == target) return;
            Dictionary<long, int> use = RankUse();
            while (m_Taxis.Count < target)
            {
                // Fewest taxis for its bays (n / bays, compared by cross-multiplying), ties by id.
                TaxiRank best = default;
                int bestN = 0;
                bool found = false;
                foreach (TaxiRank r in m_Ranks.Values)
                {
                    int n = use.TryGetValue(r.Id, out int k) ? k : 0;
                    if (!found || (long)n * best.Bays < (long)bestN * r.Bays)
                    {
                        best = r;
                        bestN = n;
                        found = true;
                    }
                }

                var taxi = new Taxi { Id = m_NextTaxi++, Status = TaxiStatus.AtRank, Rank = best.Id, X = best.X, Z = best.Z };
                m_Taxis[taxi.Id] = taxi;
                use[best.Id] = bestN + 1;
            }
        }

        bool TryNearestTaxi(float x, float z, out Taxi best)
        {
            best = null;
            float bestD = Rules.MaxPickupMetres * Rules.MaxPickupMetres;
            foreach (Taxi t in m_Taxis.Values) // by id: ties go to the lower id
            {
                if (t.Status != TaxiStatus.AtRank) continue;
                float dx = t.X - x, dz = t.Z - z;
                float d = dx * dx + dz * dz;
                if (d <= bestD && (best == null || d < bestD))
                {
                    best = t;
                    bestD = d;
                }
            }

            return best != null;
        }

        void Assign(ulong tick, ITaxiRoads roads)
        {
            if (m_Rides.Count == 0) return;
            ulong maxWait = (ulong)Math.Max(1, Rules.MaxWaitSeconds) * SimConstants.TicksPerSecond;
            var waiting = new List<TaxiRide>();
            foreach (TaxiRide r in m_Rides.Values) if (r.Status == TaxiRideStatus.Waiting) waiting.Add(r);
            foreach (TaxiRide ride in waiting) // by id: first hailed, first served
            {
                if (TryNearestTaxi(ride.FromX, ride.FromZ, out Taxi taxi))
                {
                    ride.Status = TaxiRideStatus.PickingUp;
                    ride.Taxi = taxi.Id;
                    taxi.Ride = ride.Id;
                    taxi.Status = TaxiStatus.ToPickup;
                    StartLeg(taxi, taxi.X, taxi.Z, ride.FromX, ride.FromZ, tick, roads);
                    continue;
                }

                if (tick >= ride.HailTick && tick - ride.HailTick >= maxWait)
                {
                    m_Rides.Remove(ride.Id);
                    Stats.GaveUp++;
                    m_Ended.Add(new TaxiRideEnd { Ride = ride.Id, Arrived = false, Tick = tick, TravelSeconds = Seconds(tick - ride.HailTick) });
                }
            }
        }

        void StartLeg(Taxi t, float fromX, float fromZ, float toX, float toZ, ulong tick, ITaxiRoads roads)
        {
            t.X = toX;
            t.Z = toZ;
            int agent = roads?.Drive(fromX, fromZ, toX, toZ, tick) ?? -1;
            if (agent >= 0 && !m_ByAgent.ContainsKey(agent))
            {
                t.Agent = agent;
                m_ByAgent[agent] = t.Id;
                return;
            }

            Stats.Estimated++;
            t.Agent = -1;
            t.Until = tick + (ulong)Math.Ceiling(EstimateSeconds(fromX, fromZ, toX, toZ) * SimConstants.TicksPerSecond);
        }

        /// <summary>Seconds a leg takes when no traffic carries it: <see cref="DetourFactor"/> times the straight line at <see cref="Speed"/>.</summary>
        public static float EstimateSeconds(float fromX, float fromZ, float toX, float toZ)
        {
            float dx = toX - fromX, dz = toZ - fromZ;
            return Math.Max(MinLegSeconds, (float)Math.Sqrt(dx * dx + dz * dz) * DetourFactor / Speed);
        }

        /// <summary>Agents driving taxis now, in agent order.</summary>
        public List<int> Agents()
        {
            var list = new List<int>(m_ByAgent.Keys);
            list.Sort();
            return list;
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>Format of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>Writes the counters, totals, licences, every taxi and ride, and the rides ended but not yet taken. Not the ranks or the rules.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(m_NextTaxi);
            w.Write(m_NextRide);
            w.Write(Licences);
            w.Write(Stats.Hails);
            w.Write(Stats.Pickups);
            w.Write(Stats.Rides);
            w.Write(Stats.GaveUp);
            w.Write(Stats.FareCents);
            w.Write(Stats.WaitTicks);
            w.Write(Stats.Estimated);

            w.Write(m_Taxis.Count);
            foreach (Taxi t in m_Taxis.Values)
            {
                w.Write(t.Id);
                w.Write((byte)t.Status);
                w.Write(t.Rank);
                w.Write(t.Ride);
                w.Write(t.Agent);
                w.Write(t.Until);
                w.Write(t.X);
                w.Write(t.Z);
            }

            w.Write(m_Rides.Count);
            foreach (TaxiRide r in m_Rides.Values)
            {
                w.Write(r.Id);
                w.Write((byte)r.Status);
                w.Write(r.FromX);
                w.Write(r.FromZ);
                w.Write(r.ToX);
                w.Write(r.ToZ);
                w.Write(r.HailTick);
                w.Write(r.PickupTick);
                w.Write(r.Taxi);
            }

            w.Write(m_Ended.Count);
            foreach (TaxiRideEnd e in m_Ended)
            {
                w.Write(e.Ride);
                w.Write(e.Arrived);
                w.Write(e.Tick);
                w.Write(e.TravelSeconds);
                w.Write(e.WaitSeconds);
                w.Write(e.FareCents);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything but the ranks and rules. Then check the agents (<see cref="LoseAgents"/>).</summary>
        public void Read(BinaryReader r, int version = SaveVersion)
        {
            Clear();
            m_NextTaxi = r.ReadInt32();
            m_NextRide = r.ReadInt64();
            Licences = r.ReadInt32();
            Stats = new TaxiStats
            {
                Hails = r.ReadInt32(),
                Pickups = r.ReadInt32(),
                Rides = r.ReadInt32(),
                GaveUp = r.ReadInt32(),
                FareCents = r.ReadInt64(),
                WaitTicks = r.ReadUInt64(),
                Estimated = r.ReadInt32(),
            };

            int taxis = r.ReadInt32();
            for (int i = 0; i < taxis; i++)
            {
                var t = new Taxi
                {
                    Id = r.ReadInt32(),
                    Status = (TaxiStatus)r.ReadByte(),
                    Rank = r.ReadInt64(),
                    Ride = r.ReadInt64(),
                    Agent = r.ReadInt32(),
                    Until = r.ReadUInt64(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                };
                m_Taxis[t.Id] = t;
                if (t.Agent >= 0) m_ByAgent[t.Agent] = t.Id;
            }

            int rides = r.ReadInt32();
            for (int i = 0; i < rides; i++)
            {
                var ride = new TaxiRide
                {
                    Id = r.ReadInt64(),
                    Status = (TaxiRideStatus)r.ReadByte(),
                    FromX = r.ReadSingle(),
                    FromZ = r.ReadSingle(),
                    ToX = r.ReadSingle(),
                    ToZ = r.ReadSingle(),
                    HailTick = r.ReadUInt64(),
                    PickupTick = r.ReadUInt64(),
                    Taxi = r.ReadInt32(),
                };
                m_Rides[ride.Id] = ride;
            }

            int ended = r.ReadInt32();
            for (int i = 0; i < ended; i++)
            {
                m_Ended.Add(new TaxiRideEnd
                {
                    Ride = r.ReadInt64(),
                    Arrived = r.ReadBoolean(),
                    Tick = r.ReadUInt64(),
                    TravelSeconds = r.ReadInt32(),
                    WaitSeconds = r.ReadInt32(),
                    FareCents = r.ReadInt64(),
                });
            }
        }

        /// <summary>No taxis, no rides, the counters and totals from the start. Keeps the ranks and rules.</summary>
        public void Clear()
        {
            m_Taxis.Clear();
            m_Rides.Clear();
            m_ByAgent.Clear();
            m_Ended.Clear();
            m_NextTaxi = 1;
            m_NextRide = 1;
            Licences = 0;
            Stats = new TaxiStats();
        }
    }
}
