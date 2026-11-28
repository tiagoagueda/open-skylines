using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.People
{
    /// <summary>Who ordered an evacuation (issue #358).</summary>
    public enum EvacuationSource : byte
    {
        /// <summary>The player (the mayor, as head of the municipal civil protection), or the console.</summary>
        Order = 0,

        /// <summary>A warning system (#357): sirens, a dam's warning plan, a forecast.</summary>
        Warning = 1,

        /// <summary>A disaster itself (#342), ordered by its kind when it is foreseen.</summary>
        Disaster = 2,

        /// <summary>A scenario's script.</summary>
        Scripted = 3,
    }

    /// <summary>One circle of an evacuation zone: a point on the map and how far round it, metres.</summary>
    public struct EvacuationCircle
    {
        public float X, Z, RadiusM;

        public EvacuationCircle(float x, float z, float radiusM)
        {
            X = x;
            Z = z;
            RadiusM = radiusM;
        }

        public readonly bool Contains(float x, float z)
        {
            double dx = x - (double)X, dz = z - (double)Z;
            return dx * dx + dz * dz <= (double)RadiusM * RadiusM;
        }
    }

    /// <summary>
    /// An area people are told to leave (issue #358): one or more circles (a
    /// disaster's place and reach, the stretches of a valley below a dam),
    /// why, who ordered it, and until when. Counts what happened to the
    /// households living in it.
    /// </summary>
    public sealed class EvacuationZone
    {
        public int Id;

        /// <summary>Why, in English, translated when shown ("River flood"); may be empty.</summary>
        public string Reason = string.Empty;

        public EvacuationSource Source;

        /// <summary>The disaster's or warning's id when one ordered it, else -1.</summary>
        public int SourceId = -1;

        public readonly List<EvacuationCircle> Circles = new List<EvacuationCircle>();

        /// <summary>
        /// Who hears the order, basis points: everyone (10 000) for an order
        /// the police and firefighters take door to door; a warning's alerts
        /// on radio, television and phones reach only a share beyond its
        /// sirens (issue #357, <c>DisasterWarning.BroadcastBp</c>).
        /// </summary>
        public int ReachBp = 10_000;

        /// <summary>Where sirens sounded for it: everyone there hears the order whatever <see cref="ReachBp"/>.</summary>
        public readonly List<EvacuationCircle> Sirens = new List<EvacuationCircle>();

        /// <summary>Calendar time it was ordered.</summary>
        public long OrderedMs;

        /// <summary>Calendar time it ends by itself; 0 for until it is lifted.</summary>
        public long UntilMs;

        /// <summary>Calendar time it was lifted; 0 while it is in force.</summary>
        public long LiftedMs;

        /// <summary>Households told to leave, and their people.</summary>
        public int Households, People;

        /// <summary>People who went to a shelter, who went elsewhere (family and friends, beyond the map) and who stayed at home.</summary>
        public int Sheltered, Elsewhere, Stayed;

        /// <summary>Whether the order, and its lifting, have been announced (notifications; saved so a load does not repeat them).</summary>
        public bool Announced, LiftAnnounced;

        public bool InForce => LiftedMs == 0;

        public bool Contains(float x, float z)
        {
            foreach (EvacuationCircle c in Circles)
            {
                if (c.Contains(x, z)) return true;
            }

            return false;
        }

        /// <summary>The share of the people at (x, z) who hear the order, basis points.</summary>
        public int ReachAt(float x, float z)
        {
            foreach (EvacuationCircle c in Sirens)
            {
                if (c.Contains(x, z)) return 10_000;
            }

            return Math.Max(0, Math.Min(10_000, ReachBp));
        }

        /// <summary>The middle of its circles, for a notification's place.</summary>
        public (float x, float z) Centre
        {
            get
            {
                if (Circles.Count == 0) return (0f, 0f);
                double x = 0, z = 0;
                foreach (EvacuationCircle c in Circles)
                {
                    x += c.X;
                    z += c.Z;
                }

                return ((float)(x / Circles.Count), (float)(z / Circles.Count));
            }
        }
    }

    /// <summary>A shelter as the evacuation sees it: an open service building with places for evacuees.</summary>
    public struct ShelterPlace
    {
        /// <summary>The service building's id.</summary>
        public int Id;

        public float X, Z;

        /// <summary>People it takes in.</summary>
        public int Places;
    }

    /// <summary>A road out of the map: those with no shelter place go this way, to family, friends or a hotel beyond.</summary>
    public struct EvacuationExit
    {
        /// <summary>The external link's id.</summary>
        public int Id;

        public float X, Z;
    }

    /// <summary>A household as the evacuation sees it: where it lives, how many, whether it has a car.</summary>
    public struct EvacuationHome
    {
        public uint HouseholdId;
        public float X, Z;
        public int People;
        public bool Car;
    }

    /// <summary>Whether an evacuee left or stayed.</summary>
    public enum EvacueeStatus : byte
    {
        /// <summary>Leaving at <see cref="Evacuee.LeaveMs"/>, then away.</summary>
        Away = 0,

        /// <summary>Told to leave, but stayed at home.</summary>
        Stayed = 1,
    }

    /// <summary>A household told to leave its home, and where it went.</summary>
    public struct Evacuee
    {
        public uint HouseholdId;
        public int ZoneId;
        public int People;
        public EvacueeStatus Status;

        /// <summary>The shelter it went to, or -1.</summary>
        public int ShelterId;

        /// <summary>The road out of the map it took (no shelter place), or -1; with neither it went to family in town.</summary>
        public int ExitId;

        /// <summary>Where it went (the shelter or the road out), for the trip back.</summary>
        public float ToX, ToZ;

        /// <summary>Calendar time it leaves home.</summary>
        public long LeaveMs;

        public bool Car;

        public readonly bool Sheltered => Status == EvacueeStatus.Away && ShelterId >= 0;

        /// <summary>Gone from home by <paramref name="nowMs"/>.</summary>
        public readonly bool AwayAt(long nowMs) => Status == EvacueeStatus.Away && nowMs >= LeaveMs;
    }

    /// <summary>Which way an evacuation trip goes.</summary>
    public enum EvacuationLeg : byte
    {
        /// <summary>From home to the shelter or the road out.</summary>
        Out = 0,

        /// <summary>From the shelter or the road out back home.</summary>
        Back = 1,

        /// <summary>The order was lifted before the household left: its trip out is called off.</summary>
        Cancel = 2,
    }

    /// <summary>A trip the evacuation asks the people simulation to make (or call off).</summary>
    public struct EvacuationTrip
    {
        public uint HouseholdId;
        public EvacuationLeg Leg;
        public int ShelterId;
        public int ExitId;

        /// <summary>The shelter or the road out: where the trip out ends, and the trip back starts.</summary>
        public float X, Z;

        public long DepartMs;
        public bool Car;
        public int People;
    }

    /// <summary>The evacuations so far, for statistics.</summary>
    public struct EvacuationTotals
    {
        public int Zones;
        public int Households;
        public int People;
        public int Sheltered;
        public int Elsewhere;
        public int Stayed;
        public int Returned;
    }

    /// <summary>
    /// Shelters and evacuation (issue #358, docs/design/SERVICES.md
    /// "Emergency shelters and evacuation"). Pure rules and state: the
    /// evacuation zones in force, the households told to leave and where
    /// they went, the people in each shelter. <see cref="Step"/> is the whole
    /// of it: zones that run out are lifted, households gone are forgotten,
    /// evacuees of lifted zones go home, and households in a zone in force
    /// are sent out, each to the nearest shelter with room outside every
    /// zone, else to the nearest road out of the map, staggered over the
    /// next hour and a half; some stay. It returns the trips to make;
    /// <c>Simulation.People.EvacuationSystem</c> puts them into traffic.
    /// Deterministic: households in id order, draws keyed by the seed, zone
    /// and household.
    /// </summary>
    public sealed class EvacuationLedger
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>
        /// Households that leave when told, out of 10 000. Studies of flood and
        /// hurricane evacuations find 70 to 95 % comply with a mandatory order;
        /// the rest stay to guard their homes or do not believe the danger.
        /// </summary>
        public const int ComplianceBp = 8_500;

        /// <summary>Households leave between these minutes after the order: packing, gathering the family.</summary>
        public const int MinLeaveMinutes = 10, MaxLeaveMinutes = 90;

        /// <summary>Once an order is lifted, households go home over this many minutes.</summary>
        public const int ReturnWindowMinutes = 180;

        /// <summary>Lifted zones kept for the record.</summary>
        public const int History = 16;

        readonly List<EvacuationZone> m_Zones = new List<EvacuationZone>();
        readonly SortedDictionary<uint, Evacuee> m_Evacuees = new SortedDictionary<uint, Evacuee>();
        readonly Dictionary<int, int> m_PeopleIn = new Dictionary<int, int>();
        EvacuationTotals m_Totals;

        /// <summary>Id of the next zone.</summary>
        public int NextZoneId { get; private set; } = 1;

        /// <summary>Changes whenever a zone or an evacuee does.</summary>
        public int Version { get; private set; }

        /// <summary>An order or a lift waits for the next <see cref="Step"/> (the system steps at once, not at the next hour). Saved.</summary>
        public bool Pending { get; private set; }

        /// <summary>Zones in force and the latest lifted ones, in id order.</summary>
        public IReadOnlyList<EvacuationZone> Zones => m_Zones;

        /// <summary>Every household told to leave and not yet home, by household id.</summary>
        public IEnumerable<Evacuee> Evacuees => m_Evacuees.Values;

        public int EvacueeCount => m_Evacuees.Count;

        public EvacuationTotals Totals => m_Totals;

        /// <summary>Whether a step has anything to do: a zone in force, or evacuees to bring home.</summary>
        public bool Busy
        {
            get
            {
                if (m_Evacuees.Count > 0) return true;
                foreach (EvacuationZone z in m_Zones)
                {
                    if (z.InForce) return true;
                }

                return false;
            }
        }

        /// <summary>The places for evacuees of a service type: a shelter's capacity (demand "evacuees"), else its <see cref="ServiceType.Shelter"/> places (a school or a sports hall opened as one).</summary>
        public static int ShelterPlaces(ServiceType type)
        {
            if (type == null) return 0;
            return type.Demand == ServiceDemand.Evacuees ? Math.Max(type.Capacity, type.Shelter) : type.Shelter;
        }

        /// <summary>
        /// Orders an evacuation: gives the zone its id and the time. Households
        /// leave at the next <see cref="Step"/>. Returns the id, or -1 when the
        /// zone has no circle of positive radius.
        /// </summary>
        public int Order(EvacuationZone zone, long nowMs)
        {
            if (zone == null) return -1;
            zone.Circles.RemoveAll(c => !(c.RadiusM > 0f) || float.IsNaN(c.X) || float.IsNaN(c.Z));
            if (zone.Circles.Count == 0) return -1;
            zone.Id = NextZoneId++;
            zone.OrderedMs = nowMs;
            zone.LiftedMs = 0;
            zone.Reason ??= string.Empty;
            zone.Households = zone.People = zone.Sheltered = zone.Elsewhere = zone.Stayed = 0;
            zone.Announced = zone.LiftAnnounced = false;
            m_Zones.Add(zone);
            m_Totals.Zones++;
            Version++;
            Pending = true;
            return zone.Id;
        }

        /// <summary>Lifts a zone in force: its evacuees go home at the next <see cref="Step"/>. False when there is no such zone in force.</summary>
        public bool Lift(int zoneId, long nowMs)
        {
            EvacuationZone z = Find(zoneId);
            if (z == null || !z.InForce) return false;
            z.LiftedMs = Math.Max(1, nowMs);
            Version++;
            Pending = true;
            return true;
        }

        /// <summary>Lifts every zone a disaster or warning ordered (when it is over).</summary>
        public int LiftFrom(EvacuationSource source, int sourceId, long nowMs)
        {
            int n = 0;
            foreach (EvacuationZone z in m_Zones)
            {
                if (z.InForce && z.Source == source && z.SourceId == sourceId && Lift(z.Id, nowMs)) n++;
            }

            return n;
        }

        /// <summary>The zone (in force or kept for the record) a disaster or warning ordered, or null.</summary>
        public EvacuationZone FindFrom(EvacuationSource source, int sourceId)
        {
            foreach (EvacuationZone z in m_Zones)
            {
                if (z.Source == source && z.SourceId == sourceId) return z;
            }

            return null;
        }

        public EvacuationZone Find(int zoneId)
        {
            foreach (EvacuationZone z in m_Zones)
            {
                if (z.Id == zoneId) return z;
            }

            return null;
        }

        /// <summary>The first zone in force over a place, or null.</summary>
        public EvacuationZone ZoneAt(float x, float z, int exceptZoneId = 0)
        {
            foreach (EvacuationZone zone in m_Zones)
            {
                if (zone.InForce && zone.Id != exceptZoneId && zone.Contains(x, z)) return zone;
            }

            return null;
        }

        /// <summary>Whether a place is under an evacuation order.</summary>
        public bool InZone(float x, float z) => ZoneAt(x, z) != null;

        public bool TryGet(uint householdId, out Evacuee evacuee) => m_Evacuees.TryGetValue(householdId, out evacuee);

        /// <summary>Told to leave and leaving or gone (not one who stayed): it makes no trips of its own.</summary>
        public bool IsEvacuating(uint householdId) => m_Evacuees.TryGetValue(householdId, out Evacuee e) && e.Status == EvacueeStatus.Away;

        /// <summary>Gone from home at <paramref name="nowMs"/>: out of harm's way, for disasters counting who is hurt.</summary>
        public bool IsAway(uint householdId, long nowMs) => m_Evacuees.TryGetValue(householdId, out Evacuee e) && e.AwayAt(nowMs);

        /// <summary>People in a shelter (or on their way to it).</summary>
        public int PeopleIn(int shelterId) => m_PeopleIn.TryGetValue(shelterId, out int n) ? n : 0;

        /// <summary>People away from their homes, in shelters, and elsewhere.</summary>
        public (int away, int sheltered, int elsewhere, int stayed) Count()
        {
            int away = 0, sheltered = 0, elsewhere = 0, stayed = 0;
            foreach (Evacuee e in m_Evacuees.Values)
            {
                if (e.Status == EvacueeStatus.Stayed)
                {
                    stayed += e.People;
                    continue;
                }

                away += e.People;
                if (e.ShelterId >= 0) sheltered += e.People;
                else elsewhere += e.People;
            }

            return (away, sheltered, elsewhere, stayed);
        }

        /// <summary>
        /// Runs the evacuation at <paramref name="nowMs"/> and returns the trips
        /// to make, in household id order. <paramref name="homes"/> are the
        /// city's housed households; <paramref name="shelters"/> the open
        /// buildings with places (<see cref="ShelterPlaces"/>);
        /// <paramref name="exits"/> the roads out of the map.
        /// </summary>
        public List<EvacuationTrip> Step(long nowMs, uint seed, IReadOnlyList<EvacuationHome> homes, IReadOnlyList<ShelterPlace> shelters, IReadOnlyList<EvacuationExit> exits)
        {
            var trips = new List<EvacuationTrip>();
            Pending = false;
            homes ??= Array.Empty<EvacuationHome>();
            shelters ??= Array.Empty<ShelterPlace>();
            exits ??= Array.Empty<EvacuationExit>();
            bool changed = false;

            // Zones that run out are lifted.
            foreach (EvacuationZone z in m_Zones)
            {
                if (z.InForce && z.UntilMs > 0 && nowMs >= z.UntilMs)
                {
                    z.LiftedMs = Math.Max(1, nowMs);
                    changed = true;
                }
            }

            var byId = new Dictionary<uint, EvacuationHome>(homes.Count);
            foreach (EvacuationHome h in homes) byId[h.HouseholdId] = h;
            var shelterIds = new Dictionary<int, ShelterPlace>(shelters.Count);
            foreach (ShelterPlace s in shelters) shelterIds[s.Id] = s;

            // Evacuees whose household is gone (left the city, died out, lost its home) are forgotten;
            // those of lifted zones go home, unless their home is in another zone in force; those
            // whose shelter closed, was pulled down or is now in a zone in force move on to family.
            var keys = new List<uint>(m_Evacuees.Keys);
            foreach (uint id in keys)
            {
                Evacuee e = m_Evacuees[id];
                if (!byId.TryGetValue(id, out EvacuationHome home))
                {
                    m_Evacuees.Remove(id);
                    changed = true;
                    continue;
                }

                EvacuationZone zone = Find(e.ZoneId);
                if (zone == null || !zone.InForce)
                {
                    EvacuationZone other = ZoneAt(home.X, home.Z);
                    if (other != null)
                    {
                        e.ZoneId = other.Id;
                        m_Evacuees[id] = e;
                        changed = true;
                        continue;
                    }

                    m_Evacuees.Remove(id);
                    changed = true;
                    if (e.Status != EvacueeStatus.Away) continue;
                    if (e.LeaveMs > nowMs)
                    {
                        trips.Add(new EvacuationTrip { HouseholdId = id, Leg = EvacuationLeg.Cancel, ShelterId = e.ShelterId, ExitId = e.ExitId, X = e.ToX, Z = e.ToZ, DepartMs = nowMs, Car = e.Car, People = e.People });
                        continue;
                    }

                    m_Totals.Returned += e.People;
                    if (e.ShelterId < 0 && e.ExitId < 0) continue;
                    long back = nowMs + Minutes(Draw(seed, e.ZoneId, id, 2) % (ulong)ReturnWindowMinutes);
                    trips.Add(new EvacuationTrip { HouseholdId = id, Leg = EvacuationLeg.Back, ShelterId = e.ShelterId, ExitId = e.ExitId, X = e.ToX, Z = e.ToZ, DepartMs = back, Car = e.Car, People = e.People });
                    continue;
                }

                if (e.Status == EvacueeStatus.Away && e.ShelterId >= 0
                    && (!shelterIds.TryGetValue(e.ShelterId, out ShelterPlace s) || InZone(s.X, s.Z)))
                {
                    e.ShelterId = -1;
                    m_Evacuees[id] = e;
                    changed = true;
                }
            }

            RecountShelters();

            // Households in a zone in force leave: to the nearest shelter with room outside every
            // zone, else the nearest road out of the map outside every zone, else to family in town.
            var ordered = new List<EvacuationHome>(homes);
            ordered.Sort((a, b) => a.HouseholdId.CompareTo(b.HouseholdId));
            foreach (EvacuationZone zone in m_Zones)
            {
                if (!zone.InForce) continue;
                foreach (EvacuationHome h in ordered)
                {
                    if (m_Evacuees.ContainsKey(h.HouseholdId) || !zone.Contains(h.X, h.Z)) continue;
                    int people = Math.Max(1, h.People);
                    var e = new Evacuee
                    {
                        HouseholdId = h.HouseholdId,
                        ZoneId = zone.Id,
                        People = people,
                        ShelterId = -1,
                        ExitId = -1,
                        Car = h.Car,
                        LeaveMs = nowMs,
                    };
                    zone.Households++;
                    zone.People += people;
                    m_Totals.Households++;
                    m_Totals.People += people;
                    changed = true;

                    // Those who do not hear the order, and some who do, stay.
                    ulong leaves = (ulong)ComplianceBp * (ulong)zone.ReachAt(h.X, h.Z) / 10_000UL;
                    if (Draw(seed, zone.Id, h.HouseholdId, 0) % 10_000UL >= leaves)
                    {
                        e.Status = EvacueeStatus.Stayed;
                        zone.Stayed += people;
                        m_Totals.Stayed += people;
                        m_Evacuees[h.HouseholdId] = e;
                        continue;
                    }

                    e.Status = EvacueeStatus.Away;
                    e.LeaveMs = nowMs + Minutes(MinLeaveMinutes + Draw(seed, zone.Id, h.HouseholdId, 1) % (ulong)(MaxLeaveMinutes - MinLeaveMinutes + 1));
                    if (NearestShelter(h, people, shelters, out ShelterPlace shelter))
                    {
                        e.ShelterId = shelter.Id;
                        e.ToX = shelter.X;
                        e.ToZ = shelter.Z;
                        m_PeopleIn[shelter.Id] = PeopleIn(shelter.Id) + people;
                        zone.Sheltered += people;
                        m_Totals.Sheltered += people;
                    }
                    else
                    {
                        zone.Elsewhere += people;
                        m_Totals.Elsewhere += people;
                        if (NearestExit(h, exits, out EvacuationExit exit))
                        {
                            e.ExitId = exit.Id;
                            e.ToX = exit.X;
                            e.ToZ = exit.Z;
                        }
                    }

                    m_Evacuees[h.HouseholdId] = e;
                    if (e.ShelterId >= 0 || e.ExitId >= 0)
                    {
                        trips.Add(new EvacuationTrip { HouseholdId = h.HouseholdId, Leg = EvacuationLeg.Out, ShelterId = e.ShelterId, ExitId = e.ExitId, X = e.ToX, Z = e.ToZ, DepartMs = e.LeaveMs, Car = e.Car, People = people });
                    }
                }
            }

            // Lifted zones nobody refers to any more are kept for the record, the latest few.
            int lifted = 0;
            for (int i = m_Zones.Count - 1; i >= 0; i--)
            {
                EvacuationZone z = m_Zones[i];
                if (z.InForce) continue;
                if (++lifted <= History || Referred(z.Id)) continue;
                m_Zones.RemoveAt(i);
                changed = true;
            }

            if (changed) Version++;
            trips.Sort((a, b) =>
            {
                int c = a.HouseholdId.CompareTo(b.HouseholdId);
                return c != 0 ? c : ((int)a.Leg).CompareTo((int)b.Leg);
            });
            return trips;
        }

        bool Referred(int zoneId)
        {
            foreach (Evacuee e in m_Evacuees.Values)
            {
                if (e.ZoneId == zoneId) return true;
            }

            return false;
        }

        void RecountShelters()
        {
            m_PeopleIn.Clear();
            foreach (Evacuee e in m_Evacuees.Values)
            {
                if (e.Sheltered) m_PeopleIn[e.ShelterId] = PeopleIn(e.ShelterId) + e.People;
            }
        }

        bool NearestShelter(in EvacuationHome h, int people, IReadOnlyList<ShelterPlace> shelters, out ShelterPlace best)
        {
            best = default;
            double bestD = double.MaxValue;
            bool found = false;
            foreach (ShelterPlace s in shelters)
            {
                if (s.Places - PeopleIn(s.Id) < people || InZone(s.X, s.Z)) continue;
                double d = Distance2(h.X, h.Z, s.X, s.Z);
                if (d < bestD || (d == bestD && s.Id < best.Id))
                {
                    best = s;
                    bestD = d;
                    found = true;
                }
            }

            return found;
        }

        bool NearestExit(in EvacuationHome h, IReadOnlyList<EvacuationExit> exits, out EvacuationExit best)
        {
            best = default;
            double bestD = double.MaxValue;
            bool found = false;
            foreach (EvacuationExit x in exits)
            {
                if (InZone(x.X, x.Z)) continue;
                double d = Distance2(h.X, h.Z, x.X, x.Z);
                if (d < bestD || (d == bestD && x.Id < best.Id))
                {
                    best = x;
                    bestD = d;
                    found = true;
                }
            }

            return found;
        }

        static double Distance2(float ax, float az, float bx, float bz)
        {
            double dx = ax - (double)bx, dz = az - (double)bz;
            return dx * dx + dz * dz;
        }

        static long Minutes(ulong minutes) => (long)minutes * 60_000L;

        static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        /// <summary>A draw for a household in a zone: 0 whether it leaves, 1 when, 2 when it comes back; 3 whether its trip is driven at a fast pace.</summary>
        public static ulong Draw(uint seed, int zoneId, uint householdId, int salt) =>
            Mix(Mix(Mix(seed ^ 0x4556414355415445UL) ^ (uint)zoneId) ^ ((ulong)householdId << 8 | (byte)salt));

        public void Clear()
        {
            m_Zones.Clear();
            m_Evacuees.Clear();
            m_PeopleIn.Clear();
            m_Totals = default;
            NextZoneId = 1;
            Pending = false;
            Version++;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The next zone id, whether a step is pending, the totals, every zone kept (with its circles and counts), then every evacuee.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(NextZoneId);
            w.Write(Pending);
            w.Write(m_Totals.Zones);
            w.Write(m_Totals.Households);
            w.Write(m_Totals.People);
            w.Write(m_Totals.Sheltered);
            w.Write(m_Totals.Elsewhere);
            w.Write(m_Totals.Stayed);
            w.Write(m_Totals.Returned);
            w.Write(m_Zones.Count);
            foreach (EvacuationZone z in m_Zones)
            {
                w.Write(z.Id);
                w.Write(z.Reason ?? string.Empty);
                w.Write((byte)z.Source);
                w.Write(z.SourceId);
                w.Write(z.OrderedMs);
                w.Write(z.UntilMs);
                w.Write(z.LiftedMs);
                w.Write(z.Households);
                w.Write(z.People);
                w.Write(z.Sheltered);
                w.Write(z.Elsewhere);
                w.Write(z.Stayed);
                w.Write((byte)((z.Announced ? 1 : 0) | (z.LiftAnnounced ? 2 : 0)));
                w.Write(z.ReachBp);
                WriteCircles(w, z.Circles);
                WriteCircles(w, z.Sirens);
            }

            w.Write(m_Evacuees.Count);
            foreach (Evacuee e in m_Evacuees.Values)
            {
                w.Write(e.HouseholdId);
                w.Write(e.ZoneId);
                w.Write(e.People);
                w.Write((byte)e.Status);
                w.Write(e.ShelterId);
                w.Write(e.ExitId);
                w.Write(e.ToX);
                w.Write(e.ToZ);
                w.Write(e.LeaveMs);
                w.Write(e.Car);
            }
        }

        public void Read(BinaryReader r, int version)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"evacuation save version {version} is not known"); // i18n-ignore: save format error
            Clear();
            NextZoneId = Math.Max(1, r.ReadInt32());
            Pending = r.ReadBoolean();
            m_Totals = new EvacuationTotals
            {
                Zones = r.ReadInt32(),
                Households = r.ReadInt32(),
                People = r.ReadInt32(),
                Sheltered = r.ReadInt32(),
                Elsewhere = r.ReadInt32(),
                Stayed = r.ReadInt32(),
                Returned = r.ReadInt32(),
            };
            int zones = r.ReadInt32();
            for (int i = 0; i < zones; i++)
            {
                var z = new EvacuationZone
                {
                    Id = r.ReadInt32(),
                    Reason = r.ReadString(),
                    Source = (EvacuationSource)r.ReadByte(),
                    SourceId = r.ReadInt32(),
                    OrderedMs = r.ReadInt64(),
                    UntilMs = r.ReadInt64(),
                    LiftedMs = r.ReadInt64(),
                    Households = r.ReadInt32(),
                    People = r.ReadInt32(),
                    Sheltered = r.ReadInt32(),
                    Elsewhere = r.ReadInt32(),
                    Stayed = r.ReadInt32(),
                };
                byte flags = r.ReadByte();
                z.Announced = (flags & 1) != 0;
                z.LiftAnnounced = (flags & 2) != 0;
                z.ReachBp = r.ReadInt32();
                ReadCircles(r, z.Circles);
                ReadCircles(r, z.Sirens);
                m_Zones.Add(z);
                NextZoneId = Math.Max(NextZoneId, z.Id + 1);
            }

            int evacuees = r.ReadInt32();
            for (int i = 0; i < evacuees; i++)
            {
                var e = new Evacuee
                {
                    HouseholdId = r.ReadUInt32(),
                    ZoneId = r.ReadInt32(),
                    People = r.ReadInt32(),
                    Status = (EvacueeStatus)r.ReadByte(),
                    ShelterId = r.ReadInt32(),
                    ExitId = r.ReadInt32(),
                    ToX = r.ReadSingle(),
                    ToZ = r.ReadSingle(),
                    LeaveMs = r.ReadInt64(),
                    Car = r.ReadBoolean(),
                };
                m_Evacuees[e.HouseholdId] = e;
            }

            RecountShelters();
            Version++;
        }

        static void WriteCircles(BinaryWriter w, List<EvacuationCircle> circles)
        {
            w.Write(circles.Count);
            foreach (EvacuationCircle c in circles)
            {
                w.Write(c.X);
                w.Write(c.Z);
                w.Write(c.RadiusM);
            }
        }

        static void ReadCircles(BinaryReader r, List<EvacuationCircle> into)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 1_000_000) throw new InvalidDataException("evacuation zone circles out of range"); // i18n-ignore: save format error
            for (int i = 0; i < n; i++)
            {
                float x = r.ReadSingle();
                float z = r.ReadSingle();
                into.Add(new EvacuationCircle(x, z, r.ReadSingle()));
            }
        }
    }
}
