using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transport
{
    /// <summary>Where a parking place is.</summary>
    public enum ParkingPlaceKind : byte
    {
        /// <summary>A stretch of a road's parking lane: bays parallel to the kerb.</summary>
        Kerb,
        /// <summary>A car park the player placed.</summary>
        CarPark,
        /// <summary>
        /// A building's own bays, in its yard (on the plot) or its basement
        /// (<see cref="ParkingPlace.Basement"/>): private, for the people who
        /// live, work or call there (<see cref="ParkingPlace.Private"/>).
        /// </summary>
        Building,
    }

    /// <summary>
    /// The ground a building stands on, a rectangle turned to face its street,
    /// in map metres: a destination inside it is that building's, so its bays
    /// are the ones to park in.
    /// </summary>
    public readonly struct BuildingFootprint
    {
        public readonly double X, Z;
        public readonly double ForwardX, ForwardZ;
        public readonly double HalfWidth, HalfDepth;

        /// <param name="forwardX">With <paramref name="forwardZ"/>: a unit vector towards the street.</param>
        public BuildingFootprint(double x, double z, double forwardX, double forwardZ, double halfWidth, double halfDepth)
        {
            X = x;
            Z = z;
            ForwardX = forwardX;
            ForwardZ = forwardZ;
            HalfWidth = halfWidth;
            HalfDepth = halfDepth;
        }

        /// <summary>Whether a point is on the footprint, or within <paramref name="margin"/> metres of it.</summary>
        public bool Contains(double x, double z, double margin = 0)
        {
            double dx = x - X, dz = z - Z;
            double along = dx * ForwardX + dz * ForwardZ;
            double across = dx * ForwardZ - dz * ForwardX;
            return Math.Abs(across) <= HalfWidth + margin && Math.Abs(along) <= HalfDepth + margin;
        }
    }

    /// <summary>
    /// What a building offers drivers (see <c>Building.ParkingSurface</c> and
    /// <c>ParkingUnderground</c>, sized by the ruleset's parking norms by use
    /// and floor area): bays in its yard and in its basement, reached from
    /// <see cref="EntranceX"/>, <see cref="EntranceZ"/> at the front of the plot.
    /// </summary>
    public struct BuildingBays
    {
        /// <summary>The building's persistent id.</summary>
        public ulong Building;
        public BuildingFootprint Footprint;
        public double EntranceX, EntranceZ;
        public int Yard;
        public int Basement;
    }

    /// <summary>
    /// One place cars can park: a car park, or up to <see cref="ParkingSupply.KerbChunkSpaces"/>
    /// bays of a road's parking lane. Counts are whole cars.
    /// </summary>
    public sealed class ParkingPlace
    {
        /// <summary>Position in the supply's list; the tie-breaker when two places are as near.</summary>
        public int Index { get; internal set; }

        /// <summary>
        /// Stable across rebuilds: a car park's persistent id, or a kerb
        /// stretch's road lane key and stretch number (<see cref="ParkingSupply.KerbKey"/>).
        /// </summary>
        public long Key { get; internal set; }

        public ParkingPlaceKind Kind { get; internal set; }

        /// <summary>Map metres.</summary>
        public double X { get; internal set; }
        public double Z { get; internal set; }

        public int Capacity { get; internal set; }
        public int Parked { get; internal set; }

        /// <summary>Cars on their way here that hold a bay.</summary>
        public int Reserved { get; internal set; }

        public int Free => Closed ? 0 : Math.Max(0, Capacity - Parked - Reserved);

        /// <summary>
        /// Closed to parking (issue #572: an underground car park standing
        /// flooded): no bay is free, no car arrives; the cars in it stay until
        /// it opens again (<see cref="ParkingSupply.Park"/> refuses them).
        /// </summary>
        public bool Closed { get; set; }

        /// <summary>What a car pays an hour, in cents, and to whom: the municipality's car parks and kerbs pay into its budget.</summary>
        public long FeePerHourCents { get; set; }
        public bool Municipal { get; set; }

        /// <summary>Where drivers reach it on the traffic network: a lane id and metres along it, or -1 when no road reaches it.</summary>
        public int DriveLane { get; set; } = -1;
        public float DriveDistance { get; set; }

        /// <summary>Where people on foot leave it: a sidewalk lane and metres along it, or -1.</summary>
        public int WalkLane { get; set; } = -1;
        public float WalkDistance { get; set; }

        public bool Reachable => DriveLane >= 0;

        /// <summary>Kerb stretches: the parking lane and where along it the stretch starts, metres, for drawing the cars.</summary>
        public int KerbLane { get; set; } = -1;
        public float KerbStart { get; set; }

        /// <summary>Kerb length of one bay, metres, and the angle cars stand at to the kerb, degrees (0 parallel).</summary>
        public float BayMetres { get; set; } = ParkingSupply.KerbBayMetres;
        public float BayAngle { get; set; }

        /// <summary>Who may park here; private cars only use <see cref="BayUse.General"/> bays.</summary>
        public BayUse Use { get; set; }

        /// <summary>A building's bays: the building's persistent id (0 for any other place), and whether these are the basement's (or the yard's).</summary>
        public ulong Building { get; internal set; }
        public bool Basement { get; internal set; }

        /// <summary>A building's bays: the footprint whose visitors may use them.</summary>
        public BuildingFootprint Footprint { get; internal set; }

        /// <summary>Only for the people of one building (residents, workers, callers): searches for any free bay skip it.</summary>
        public bool Private => Kind == ParkingPlaceKind.Building;

        /// <summary>Charging bays: the charger, and the parking lane's road lane key its power and load are booked under (<see cref="ChargingGrid"/>).</summary>
        public ChargerKind Charger { get; set; }
        public long LaneKey { get; set; }

        /// <summary>A charging bay with a free bay and power, that a car can drive to.</summary>
        public bool CanCharge => Use == BayUse.EvCharging && Reachable && Free > 0 && ChargingGrid.IsPowered(LaneKey);

        /// <summary>The district the place stands in (0 for none), from the district layer when the supply was built or the districts changed (<see cref="ParkingSupply.ApplyZones"/>).</summary>
        public byte District { get; set; }

        /// <summary>The zone's on-street rules where they apply (<see cref="Zoned"/>), else <see cref="ParkingZoneRules.Default"/>.</summary>
        public ParkingZoneRules Zone { get; set; } = ParkingZoneRules.Default;

        /// <summary>Whether the zones' parking rules (issue #183) apply here: the general bays on a kerb. Car parks keep their tariff, reserved bays their use.</summary>
        public bool Zoned => Kind == ParkingPlaceKind.Kerb && Use == BayUse.General;

        /// <summary>Whether a driver may park here for <paramref name="stayHours"/> (a resident of the place's district or not): see <see cref="ParkingZoneRules.Allows"/>.</summary>
        public bool OpenTo(bool resident, double stayHours) => !Zoned || Zone.Allows(resident, stayHours);

        /// <summary>The district's residents count as residents here (permits cover them), when <paramref name="homeDistrict"/> is the place's own.</summary>
        public bool IsResident(byte homeDistrict) => homeDistrict != 0 && homeDistrict == District;

        /// <summary>What a driver pays an hour here, cents: the zone's charge on a zoned kerb (none with a permit), else the place's own fee.</summary>
        public long HourlyFee(bool resident = false) => Zoned ? Zone.HourlyFee(FeePerHourCents, resident) : Math.Max(0L, FeePerHourCents);

        /// <summary>What a stay of <paramref name="hours"/> costs here, whole cents rounded down.</summary>
        public long ChargeFor(bool resident, double hours) =>
            hours <= 0 || double.IsNaN(hours) ? 0 : (long)Math.Floor(HourlyFee(resident) * hours + 1e-9);
    }

    /// <summary>
    /// Every parking bay of the city, on the kerb and in car parks, and how
    /// many are taken or promised. Plain data, rebuilt whenever the roads or
    /// car parks change; <see cref="CarryFrom"/> keeps the parked cars
    /// across. Searches go outwards over a 100 m grid and break ties by
    /// <see cref="ParkingPlace.Index"/>, so the same city always gives the
    /// same answer.
    /// </summary>
    public sealed class ParkingSupply
    {
        /// <summary>A parallel bay: a 5 m car and room to pull in and out (Portuguese and most European kerbs mark 5 to 6 m).</summary>
        public const float KerbBayMetres = 5.5f;

        /// <summary>A parking lane is split into stretches of this many bays, so cars park near where they go on long streets.</summary>
        public const int KerbChunkSpaces = 10;

        const double Cell = 100;

        readonly List<ParkingPlace> m_Places = new List<ParkingPlace>();
        readonly Dictionary<long, ParkingPlace> m_ByKey = new Dictionary<long, ParkingPlace>();
        readonly Dictionary<(long, long), List<int>> m_Cells = new Dictionary<(long, long), List<int>>();

        public IReadOnlyList<ParkingPlace> Places => m_Places;

        /// <summary>Bays along a parking lane of this length.</summary>
        public static int KerbSpaces(float laneMetres) => laneMetres <= 0 ? 0 : (int)Math.Floor(laneMetres / KerbBayMetres + 1e-4);

        /// <summary>Key of a kerb stretch: the road lane's stable key and the stretch number. Negative, so it never meets a car park's persistent id.</summary>
        public static long KerbKey(long roadLaneKey, int chunk) => -1 - ((roadLaneKey << 12) | (uint)(chunk & 0xFFF));

        public ParkingPlace Add(ParkingPlaceKind kind, long key, double x, double z, int capacity)
        {
            if (m_ByKey.ContainsKey(key))
            {
                throw new ArgumentException($"parking place {key} added twice");
            }

            var place = new ParkingPlace { Index = m_Places.Count, Key = key, Kind = kind, X = x, Z = z, Capacity = Math.Max(0, capacity) };
            m_Places.Add(place);
            m_ByKey[key] = place;
            (long, long) cell = CellOf(x, z);
            if (!m_Cells.TryGetValue(cell, out List<int> list))
            {
                m_Cells[cell] = list = new List<int>();
            }

            list.Add(place.Index);
            return place;
        }

        public ParkingPlace ByKey(long key) => m_ByKey.TryGetValue(key, out ParkingPlace p) ? p : null;

        /// <summary>Set in the key of a building's basement bays; persistent ids never come near it.</summary>
        public const long BasementBit = 1L << 62;

        /// <summary>
        /// Farthest a building's entrance may be from a point on its footprint,
        /// metres: how far <see cref="BuildingAt"/> looks.
        /// </summary>
        public const double BuildingReach = 150;

        /// <summary>
        /// Key of a building's yard or basement bays: its persistent id, with
        /// <see cref="BasementBit"/> for the basement. From the same counter as
        /// car parks' ids, so it never meets a car park's key. Kerb keys
        /// (<see cref="KerbKey"/>) come from hashed road lane keys and may have
        /// either sign; meeting one is as unlikely as two road lanes sharing a key.
        /// </summary>
        public static long BuildingKey(ulong building, bool basement) => (long)building | (basement ? BasementBit : 0L);

        /// <summary>Adds a building's yard and basement bays (none for a part it lacks). Returns them, null for a missing part.</summary>
        public (ParkingPlace yard, ParkingPlace basement) AddBuilding(in BuildingBays b)
        {
            ParkingPlace yard = null, basement = null;
            if (b.Building == 0)
            {
                return (null, null);
            }

            if (b.Yard > 0)
            {
                yard = Add(ParkingPlaceKind.Building, BuildingKey(b.Building, false), b.EntranceX, b.EntranceZ, b.Yard);
                yard.Building = b.Building;
                yard.Footprint = b.Footprint;
            }

            if (b.Basement > 0)
            {
                basement = Add(ParkingPlaceKind.Building, BuildingKey(b.Building, true), b.EntranceX, b.EntranceZ, b.Basement);
                basement.Building = b.Building;
                basement.Basement = true;
                basement.Footprint = b.Footprint;
            }

            return (yard, basement);
        }

        /// <summary>A building's yard or basement bays, or null when it has none there.</summary>
        public ParkingPlace BuildingPlace(ulong building, bool basement) => building == 0 ? null : ByKey(BuildingKey(building, basement));

        /// <summary>
        /// The building with bays whose footprint holds a point (within
        /// <paramref name="margin"/> metres), nearest entrance first, ties by
        /// index; 0 when none: the point is not at a building that has parking.
        /// </summary>
        public ulong BuildingAt(double x, double z, double margin = 2)
        {
            ParkingPlace p = Nearest(x, z, BuildingReach, q => q.Kind == ParkingPlaceKind.Building && q.Footprint.Contains(x, z, margin));
            return p?.Building ?? 0;
        }

        public int Capacity { get { int n = 0; foreach (ParkingPlace p in m_Places) n += p.Capacity; return n; } }
        public int Parked { get { int n = 0; foreach (ParkingPlace p in m_Places) n += p.Parked; return n; } }
        public int Reserved { get { int n = 0; foreach (ParkingPlace p in m_Places) n += p.Reserved; return n; } }

        /// <summary>General bays of a kind of place (reserved bays are counted by <see cref="BaysFor"/>).</summary>
        public int CapacityOf(ParkingPlaceKind kind) { int n = 0; foreach (ParkingPlace p in m_Places) if (p.Kind == kind && p.Use == BayUse.General) n += p.Capacity; return n; }

        /// <summary>Bays reserved for (or open to) one use.</summary>
        public int BaysFor(BayUse use) { int n = 0; foreach (ParkingPlace p in m_Places) if (p.Use == use) n += p.Capacity; return n; }
        public int ParkedIn(ParkingPlaceKind kind) { int n = 0; foreach (ParkingPlace p in m_Places) if (p.Kind == kind) n += p.Parked; return n; }

        /// <summary>The nearest reachable public place with a free bay within <paramref name="maxMetres"/>, or null (buildings' private bays are not offered).</summary>
        public ParkingPlace NearestFree(double x, double z, double maxMetres) => Nearest(x, z, maxMetres, p => p.Reachable && p.Free > 0 && p.Use == BayUse.General && !p.Private);

        /// <summary>The nearest reachable public place with a parked car within <paramref name="maxMetres"/>, or null: where someone's car waits.</summary>
        public ParkingPlace NearestParked(double x, double z, double maxMetres) => Nearest(x, z, maxMetres, p => p.Reachable && p.Parked > 0 && p.Use == BayUse.General && !p.Private);

        /// <summary>
        /// A charger to stop at on the way from one point to another: among the
        /// places <paramref name="accept"/> takes within <paramref name="maxFromMetres"/>
        /// of the start (crow-fly), the one that adds least to the trip, DC
        /// chargers counted a third nearer (the stop is shorter); ties by index. Null when none.
        /// </summary>
        public ParkingPlace ChargingStop(double fromX, double fromZ, double toX, double toZ, double maxFromMetres, Func<ParkingPlace, bool> accept)
        {
            ParkingPlace best = null;
            double bestCost = double.PositiveInfinity;
            foreach (ParkingPlace p in m_Places)
            {
                if (p.Use != BayUse.EvCharging)
                {
                    continue;
                }

                double a = Math.Sqrt((p.X - fromX) * (p.X - fromX) + (p.Z - fromZ) * (p.Z - fromZ));
                if (a > maxFromMetres || !accept(p))
                {
                    continue;
                }

                double b = Math.Sqrt((toX - p.X) * (toX - p.X) + (toZ - p.Z) * (toZ - p.Z));
                bool dc = p.Charger == ChargerKind.DcFast || p.Charger == ChargerKind.DcHigh;
                double cost = (a + b) * (dc ? 2.0 / 3.0 : 1.0);
                if (cost < bestCost)
                {
                    best = p;
                    bestCost = cost;
                }
            }

            return best;
        }

        // ---------------------------------------------------------------- zones' parking rules (issue #183)

        Func<double, double, byte> m_DistrictAt;

        /// <summary>Goes up whenever <see cref="ApplyZones"/> changes a place's district or rules, so caches of prices can tell.</summary>
        public uint ZoneRevision { get; private set; }

        /// <summary>The district at a point (0 for none, or when no districts are known): whose residents a driver's household counts among.</summary>
        public byte DistrictAt(double x, double z) => m_DistrictAt?.Invoke(x, z) ?? 0;

        /// <summary>
        /// Gives every place its district (<paramref name="districtAt"/>, null for
        /// none) and every zoned kerb its district's rules (<paramref name="rulesOf"/>,
        /// null for none). Call after building the supply and whenever the districts
        /// or their rules change; cheap when nothing did.
        /// </summary>
        public void ApplyZones(Func<double, double, byte> districtAt, Func<byte, ParkingZoneRules> rulesOf)
        {
            m_DistrictAt = districtAt;
            bool changed = false;
            foreach (ParkingPlace p in m_Places)
            {
                byte district = districtAt?.Invoke(p.X, p.Z) ?? 0;
                ParkingZoneRules rules = p.Zoned && district != 0 && rulesOf != null ? rulesOf(district) : ParkingZoneRules.Default;
                if (district != p.District || !rules.Equals(p.Zone))
                {
                    p.District = district;
                    p.Zone = rules;
                    changed = true;
                }
            }

            if (changed)
            {
                ZoneRevision++;
            }
        }

        /// <summary>
        /// Up to <paramref name="count"/> places <paramref name="accept"/> takes within
        /// <paramref name="maxMetres"/>, cheapest first to a driver: the walk plus the
        /// charge (<paramref name="chargeOf"/>, cents for the stay) weighed by
        /// <see cref="ParkingChoice.MetresPerCent"/>; ties by distance, then index, so
        /// the same city always gives the same order. With no charges anywhere it is
        /// nearest first.
        /// </summary>
        public List<ParkingPlace> Cheapest(double x, double z, double maxMetres, Func<ParkingPlace, bool> accept, Func<ParkingPlace, long> chargeOf, int count)
        {
            var found = new List<(double cost, double d, ParkingPlace p)>();
            (long cx, long cz) = CellOf(x, z);
            int rings = (int)Math.Ceiling(maxMetres / Cell) + 1;
            for (long i = cx - rings; i <= cx + rings; i++)
            {
                for (long j = cz - rings; j <= cz + rings; j++)
                {
                    if (!m_Cells.TryGetValue((i, j), out List<int> list))
                    {
                        continue;
                    }

                    foreach (int index in list)
                    {
                        ParkingPlace p = m_Places[index];
                        double dx = p.X - x, dz = p.Z - z;
                        double d = Math.Sqrt(dx * dx + dz * dz);
                        if (d > maxMetres || !accept(p))
                        {
                            continue;
                        }

                        found.Add((ParkingChoice.Cost(d, chargeOf?.Invoke(p) ?? 0), d, p));
                    }
                }
            }

            found.Sort((a, b) => a.cost != b.cost ? a.cost.CompareTo(b.cost) : a.d != b.d ? a.d.CompareTo(b.d) : a.p.Index.CompareTo(b.p.Index));
            var best = new List<ParkingPlace>(Math.Min(Math.Max(0, count), found.Count));
            for (int k = 0; k < found.Count && k < count; k++)
            {
                best.Add(found[k].p);
            }

            return best;
        }

        public ParkingPlace Nearest(double x, double z, double maxMetres, Func<ParkingPlace, bool> accept)
        {
            (long cx, long cz) = CellOf(x, z);
            int rings = (int)Math.Ceiling(maxMetres / Cell) + 1;
            ParkingPlace best = null;
            double bestDist = double.PositiveInfinity;
            for (int ring = 0; ring <= rings; ring++)
            {
                // Anything in a further ring is at least (ring - 1) cells away.
                if (best != null && (ring - 1) * Cell > bestDist)
                {
                    break;
                }

                for (long i = cx - ring; i <= cx + ring; i++)
                {
                    for (long j = cz - ring; j <= cz + ring; j++)
                    {
                        if (Math.Max(Math.Abs(i - cx), Math.Abs(j - cz)) != ring || !m_Cells.TryGetValue((i, j), out List<int> list))
                        {
                            continue;
                        }

                        foreach (int index in list)
                        {
                            ParkingPlace p = m_Places[index];
                            double dx = p.X - x, dz = p.Z - z;
                            double d = Math.Sqrt(dx * dx + dz * dz);
                            if (d > maxMetres || !accept(p))
                            {
                                continue;
                            }

                            if (d < bestDist || (d == bestDist && p.Index < best.Index))
                            {
                                best = p;
                                bestDist = d;
                            }
                        }
                    }
                }
            }

            return best;
        }

        /// <summary>Holds a bay for a car on its way. False when none is free.</summary>
        public bool Reserve(ParkingPlace place)
        {
            if (place == null || place.Free <= 0)
            {
                return false;
            }

            place.Reserved++;
            return true;
        }

        /// <summary>Gives a held bay back (the trip ended elsewhere).</summary>
        public void Unreserve(ParkingPlace place)
        {
            if (place != null && place.Reserved > 0)
            {
                place.Reserved--;
            }
        }

        /// <summary>The car arrived: its held bay becomes a parked car. False if the place no longer had room (it shrank in a rebuild).</summary>
        public bool Park(ParkingPlace place, bool reserved)
        {
            if (place == null)
            {
                return false;
            }

            if (reserved)
            {
                Unreserve(place);
            }

            if (place.Closed || place.Parked >= place.Capacity)
            {
                return false;
            }

            place.Parked++;
            return true;
        }

        /// <summary>A parked car leaves.</summary>
        public bool Leave(ParkingPlace place)
        {
            if (place == null || place.Parked <= 0)
            {
                return false;
            }

            place.Parked--;
            return true;
        }

        /// <summary>
        /// Takes the parked cars of an older supply, place by place through
        /// <see cref="ParkingPlace.Key"/>, up to each place's capacity. Returns
        /// how many cars had nowhere to stay (their place went or shrank).
        /// Reservations are not carried: their owners hold them by key and
        /// take them again.
        /// </summary>
        public int CarryFrom(ParkingSupply old)
        {
            if (old == null)
            {
                return 0;
            }

            int lost = 0;
            foreach (ParkingPlace before in old.m_Places)
            {
                ParkingPlace now = ByKey(before.Key);
                int keep = now == null ? 0 : Math.Min(before.Parked, now.Capacity - now.Parked);
                if (now != null)
                {
                    now.Parked += keep;
                }

                lost += before.Parked - keep;
            }

            return lost;
        }

        /// <summary>Takes a bay for a car already on its way here (after a rebuild). False when the place is gone or full.</summary>
        public bool Rereserve(long key)
        {
            ParkingPlace p = ByKey(key);
            if (p == null || p.Closed || p.Parked + p.Reserved >= p.Capacity)
            {
                return false;
            }

            p.Reserved++;
            return true;
        }

        static (long, long) CellOf(double x, double z) => ((long)Math.Floor(x / Cell), (long)Math.Floor(z / Cell));
    }
}
