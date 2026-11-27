using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>What kind of thing a hub member is, which says what its key is. Part of the save format: append only.</summary>
    public enum HubMemberKind : byte
    {
        /// <summary>
        /// A transport facility or a stop, by the key public transport knows it
        /// by: a placed facility's persistent id (bus stop or interchange, tram
        /// stop, rail or metro station, coach terminal, car park) or a people
        /// mover's station key (<see cref="PeopleMovers.StationKey"/>).
        /// </summary>
        Stop,
        /// <summary>A taxi rank, by <see cref="TaxiRank.Id"/> (issue #184).</summary>
        TaxiRank,
        /// <summary>A bike and scooter share station, by <see cref="BikeShareStation.Id"/> (issue #175).</summary>
        BikeShare,
    }

    /// <summary>What a member does for the hub (for the hub's card and its sign). Part of the save format: append only.</summary>
    public enum HubPart : byte
    {
        Other,
        Bus,
        Tram,
        Rail,
        Coach,
        /// <summary>A cable car, funicular or street lift station.</summary>
        Mover,
        Taxi,
        BikeShare,
        /// <summary>A car park: park-and-ride.</summary>
        CarPark,
    }

    /// <summary>One stop, station, rank, dock or car park of a hub.</summary>
    public readonly struct HubMember : IEquatable<HubMember>
    {
        public readonly HubMemberKind Kind;
        public readonly long Key;
        public readonly HubPart Part;
        public readonly float X;
        public readonly float Z;

        public HubMember(HubMemberKind kind, long key, HubPart part, float x, float z)
        {
            Kind = kind;
            Key = key;
            Part = part;
            X = x;
            Z = z;
        }

        public bool Same(HubMemberKind kind, long key) => Kind == kind && Key == key;

        public bool Equals(HubMember other) => Kind == other.Kind && Key == other.Key;

        public override bool Equals(object obj) => obj is HubMember m && Equals(m);

        public override int GetHashCode() => ((int)Kind * 397) ^ Key.GetHashCode();

        /// <summary>Members in a stable order: by kind, then key.</summary>
        public static int Compare(HubMember a, HubMember b)
        {
            int c = a.Kind.CompareTo(b.Kind);
            return c != 0 ? c : a.Key.CompareTo(b.Key);
        }
    }

    /// <summary>
    /// A multimodal hub (issue #195, docs/TRANSIT.md "Hubs"): one named place
    /// grouping a rail or metro station, bus interchange bays, tram stops, a
    /// taxi rank, a bike share dock and a car park. Its stops share the hub's
    /// id, so the route graph changes between them inside the hub: a short
    /// walk under cover, signposted, with the smaller
    /// <see cref="TransitHubs.TransferPenaltySeconds"/> change penalty.
    /// </summary>
    public sealed class TransitHub
    {
        public int Id { get; internal set; }

        /// <summary>The name the player gave it; empty for the default (<see cref="DisplayName"/>).</summary>
        public string Name { get; internal set; } = "";

        /// <summary>The middle of its members, where its sign goes.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }

        readonly List<HubMember> m_Members = new List<HubMember>();

        /// <summary>Its members by kind, then key.</summary>
        public IReadOnlyList<HubMember> Members => m_Members;

        /// <summary>Its name, or "Hub n" when it has none (translated).</summary>
        public string DisplayName => string.IsNullOrEmpty(Name) ? Translations.T("Hub {0}", Id) : Name;

        public bool Has(HubPart part)
        {
            foreach (HubMember m in m_Members) if (m.Part == part) return true;
            return false;
        }

        public int Count(HubPart part)
        {
            int n = 0;
            foreach (HubMember m in m_Members) if (m.Part == part) n++;
            return n;
        }

        /// <summary>How many of its members are public transport stops (where riders change).</summary>
        public int Stops
        {
            get
            {
                int n = 0;
                foreach (HubMember m in m_Members) if (m.Kind == HubMemberKind.Stop && m.Part != HubPart.CarPark) n++;
                return n;
            }
        }

        public bool Contains(HubMemberKind kind, long key)
        {
            foreach (HubMember m in m_Members) if (m.Same(kind, key)) return true;
            return false;
        }

        internal void Add(HubMember m)
        {
            if (Contains(m.Kind, m.Key)) return;
            m_Members.Add(m);
            m_Members.Sort(HubMember.Compare);
            Centre();
        }

        internal bool Remove(HubMemberKind kind, long key)
        {
            int i = m_Members.FindIndex(m => m.Same(kind, key));
            if (i < 0) return false;
            m_Members.RemoveAt(i);
            Centre();
            return true;
        }

        internal int RemoveWhere(Func<HubMember, bool> drop)
        {
            int n = m_Members.RemoveAll(m => drop(m));
            if (n > 0) Centre();
            return n;
        }

        void Centre()
        {
            if (m_Members.Count == 0) return;
            double x = 0, z = 0;
            foreach (HubMember m in m_Members)
            {
                x += m.X;
                z += m.Z;
            }

            X = (float)(x / m_Members.Count);
            Z = (float)(z / m_Members.Count);
        }
    }

    /// <summary>
    /// The city's multimodal hubs (issue #195): made by grouping the stops,
    /// stations, ranks, docks and car parks near a point (<see cref="Group"/>),
    /// renamed, joined and left; a member belongs to one hub at most. Members
    /// that are demolished drop out (<see cref="Prune"/>), and a hub left with
    /// nothing goes. <see cref="ApplyTo"/> marks the hub's stops in the
    /// public transport graph, which the route graph reads. Deterministic
    /// (ids in order, members sorted) and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class TransitHubs
    {
        /// <summary>The <see cref="Write"/> format's version.</summary>
        public const int SaveVersion = 1;

        /// <summary>How far from the point the player picks the stops, stations, ranks and docks to group are found by default, metres.</summary>
        public const float GroupMetres = 250f;

        /// <summary>Farthest a member may be from the point the hub is grouped at, metres: a hub is one place, not a district.</summary>
        public const float MaxGroupMetres = 600f;

        /// <summary>
        /// Generalised seconds for a change of line inside a hub, instead of
        /// <see cref="JourneyPlanner.TransferPenaltySeconds"/>: the platforms
        /// are signposted and under one roof, the next departures are shown,
        /// and the fare does not change hands (Wardman, Hine and Stradling
        /// 2001; Iseki and Taylor 2009: a well-designed interchange removes
        /// most of the change penalty beyond the walk and the wait).
        /// </summary>
        public const float TransferPenaltySeconds = 60f;

        readonly SortedDictionary<int, TransitHub> m_Hubs = new SortedDictionary<int, TransitHub>();

        /// <summary>The id the next hub gets.</summary>
        public int NextId { get; private set; } = 1;

        /// <summary>Changes on every edit (for presenters and the route graph).</summary>
        public uint Version { get; private set; }

        public int Count => m_Hubs.Count;

        /// <summary>The hubs by id.</summary>
        public IEnumerable<TransitHub> All => m_Hubs.Values;

        public TransitHub Get(int id) => m_Hubs.TryGetValue(id, out TransitHub h) ? h : null;

        /// <summary>The hub a member belongs to, or null.</summary>
        public TransitHub HubOf(HubMemberKind kind, long key)
        {
            foreach (TransitHub h in m_Hubs.Values)
            {
                if (h.Contains(kind, key)) return h;
            }

            return null;
        }

        /// <summary>The candidates within <paramref name="radius"/> metres of (x, z), nearest first (ties by kind and key).</summary>
        public static List<HubMember> Near(IEnumerable<HubMember> candidates, float x, float z, float radius)
        {
            var near = new List<(float d, HubMember m)>();
            var seen = new HashSet<HubMember>();
            foreach (HubMember m in candidates)
            {
                float dx = m.X - x, dz = m.Z - z;
                float d = (float)Math.Sqrt(dx * dx + dz * dz);
                if (d <= radius && seen.Add(m)) near.Add((d, m));
            }

            near.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : HubMember.Compare(a.m, b.m));
            var result = new List<HubMember>(near.Count);
            foreach ((float _, HubMember m) in near) result.Add(m);
            return result;
        }

        /// <summary>
        /// Makes a hub of the candidates within <paramref name="radius"/>
        /// metres of (x, z) (at most <see cref="MaxGroupMetres"/>) that are not
        /// in a hub yet. It needs at least one public transport stop and
        /// something else to group with it (a second stop, a rank, a dock or a
        /// car park). Returns the new hub, or null with the reason.
        /// </summary>
        public TransitHub Group(string name, float x, float z, float radius, IEnumerable<HubMember> candidates, out string reason)
        {
            radius = Math.Min(radius > 0f ? radius : GroupMetres, MaxGroupMetres);
            var members = new List<HubMember>();
            foreach (HubMember m in Near(candidates, x, z, radius))
            {
                if (HubOf(m.Kind, m.Key) == null) members.Add(m);
            }

            return Create(name, members, out reason);
        }

        /// <summary>Makes a hub of exactly these members (a hub placed as a unit). The same rules as <see cref="Group"/>; members already in a hub are refused.</summary>
        public TransitHub Create(string name, IEnumerable<HubMember> members, out string reason)
        {
            var list = new List<HubMember>();
            int stops = 0;
            foreach (HubMember m in members)
            {
                if (list.Contains(m)) continue;
                if (HubOf(m.Kind, m.Key) != null)
                {
                    reason = Translations.Mark("Part of it is already in another hub.");
                    return null;
                }

                list.Add(m);
                if (m.Kind == HubMemberKind.Stop && m.Part != HubPart.CarPark) stops++;
            }

            if (stops == 0)
            {
                reason = Translations.Mark("A hub needs a stop or station.");
                return null;
            }

            if (list.Count < 2)
            {
                reason = Translations.Mark("There is nothing near it to group with.");
                return null;
            }

            var hub = new TransitHub { Id = NextId++, Name = Clean(name) };
            foreach (HubMember m in list) hub.Add(m);
            m_Hubs[hub.Id] = hub;
            Version++;
            reason = null;
            return hub;
        }

        /// <summary>Renames a hub (empty for the default name). False when there is no such hub.</summary>
        public bool Rename(int id, string name)
        {
            TransitHub h = Get(id);
            if (h == null) return false;
            h.Name = Clean(name);
            Version++;
            return true;
        }

        /// <summary>Breaks a hub up: its stops and the rest stay, each on its own again.</summary>
        public bool Remove(int id)
        {
            if (!m_Hubs.Remove(id)) return false;
            Version++;
            return true;
        }

        /// <summary>Adds a member to a hub; null on success, else the reason.</summary>
        public string Join(int id, HubMember member)
        {
            TransitHub h = Get(id);
            if (h == null) return Translations.Mark("There is no such hub.");
            TransitHub other = HubOf(member.Kind, member.Key);
            if (other == h) return null;
            if (other != null) return Translations.Mark("It is already in another hub.");
            float dx = member.X - h.X, dz = member.Z - h.Z;
            if (dx * dx + dz * dz > MaxGroupMetres * MaxGroupMetres) return Translations.Mark("It is too far from the hub.");
            h.Add(member);
            Version++;
            return null;
        }

        /// <summary>Takes a member out of its hub; the hub goes when it has no stop left or nothing to group. False when it was in none.</summary>
        public bool Leave(HubMemberKind kind, long key)
        {
            TransitHub h = HubOf(kind, key);
            if (h == null || !h.Remove(kind, key)) return false;
            DropIfEmpty(h);
            Version++;
            return true;
        }

        /// <summary>Drops the members for which <paramref name="exists"/> is false (demolished) and the hubs left without a stop. Returns how many members went.</summary>
        public int Prune(Func<HubMember, bool> exists)
        {
            int dropped = 0;
            var hubs = new List<TransitHub>(m_Hubs.Values);
            foreach (TransitHub h in hubs)
            {
                int gone = h.RemoveWhere(m => !exists(m));
                dropped += gone;
                if (gone > 0) DropIfEmpty(h);
            }

            if (dropped > 0) Version++;
            return dropped;
        }

        bool DropIfEmpty(TransitHub h)
        {
            if (h.Stops > 0 && h.Members.Count >= 2) return false;
            m_Hubs.Remove(h.Id);
            return true;
        }

        /// <summary>
        /// Marks every stop of <paramref name="graph"/> with the hub it is in
        /// (<see cref="TransitGraph.Stop.Hub"/>; 0 for none), for the route
        /// graph's changes inside hubs. Returns whether any mark changed.
        /// </summary>
        public bool ApplyTo(TransitGraph graph)
        {
            if (graph == null) return false;
            var hubOf = new Dictionary<long, int>();
            foreach (TransitHub h in m_Hubs.Values)
            {
                foreach (HubMember m in h.Members)
                {
                    if (m.Kind == HubMemberKind.Stop) hubOf[m.Key] = h.Id;
                }
            }

            bool changed = false;
            foreach (TransitGraph.Stop s in graph.Stops)
            {
                int hub = hubOf.TryGetValue(s.Key, out int id) ? id : 0;
                if (s.Hub != hub)
                {
                    s.Hub = hub;
                    changed = true;
                }
            }

            return changed;
        }

        public void Clear()
        {
            m_Hubs.Clear();
            NextId = 1;
            Version++;
        }

        static string Clean(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            name = name.Trim();
            return name.Length > 64 ? name.Substring(0, 64) : name;
        }

        /// <summary>Writes the hubs: the next id, then each hub by id with its name and members (kind, key, part, position).</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(NextId);
            w.Write(m_Hubs.Count);
            foreach (TransitHub h in m_Hubs.Values)
            {
                w.Write(h.Id);
                w.Write(h.Name ?? "");
                w.Write(h.Members.Count);
                foreach (HubMember m in h.Members)
                {
                    w.Write((byte)m.Kind);
                    w.Write(m.Key);
                    w.Write((byte)m.Part);
                    w.Write(m.X);
                    w.Write(m.Z);
                }
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote (version <paramref name="version"/>), replacing the hubs.</summary>
        public void Read(BinaryReader r, int version)
        {
            m_Hubs.Clear();
            NextId = Math.Max(1, r.ReadInt32());
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var h = new TransitHub { Id = r.ReadInt32(), Name = r.ReadString() };
                int members = r.ReadInt32();
                for (int k = 0; k < members; k++)
                {
                    var kind = (HubMemberKind)r.ReadByte();
                    long key = r.ReadInt64();
                    var part = (HubPart)r.ReadByte();
                    float x = r.ReadSingle(), z = r.ReadSingle();
                    h.Add(new HubMember(kind, key, part, x, z));
                }

                m_Hubs[h.Id] = h;
                NextId = Math.Max(NextId, h.Id + 1);
            }

            Version++;
        }
    }
}
