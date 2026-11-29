using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// A kind of oil pipeline (issue #255). It carries one product group: the
    /// goods whose <see cref="GoodDef.Pipeline"/> is its <see cref="Product"/>
    /// ("crude" for crude oil, "products" for refined fuels). Capacities are
    /// rough real figures: a 300 mm crude line moves about 60 000 barrels
    /// (8 000 t) a day.
    /// </summary>
    public sealed class PipelineType
    {
        public string Id;

        /// <summary>English, translated when shown, with {0} for <see cref="DiameterMm"/>.</summary>
        public string Name;

        /// <summary>The product group it carries (<see cref="GoodDef.Pipeline"/>).</summary>
        public string Product;

        public int DiameterMm;

        /// <summary>Most it moves in a day, kilograms.</summary>
        public long CapacityKgPerDay;

        /// <summary>The name in the player's language.</summary>
        public string Label => Translations.T(Name, Setup.DisplayUnits.Millimetres(DiameterMm));
    }

    /// <summary>One straight length of pipeline between two points of the map.</summary>
    public sealed class PipelineSegment
    {
        public int Id;
        public PipelineType Type;
        public MapPoint A;
        public MapPoint B;
        public long BuiltDay;

        public long LengthM => A.DistanceTo(B);
    }

    /// <summary>
    /// A connected oil pipeline network: the segments of one product that
    /// share ends. Its id is its lowest segment id, so it keeps it while
    /// segments are added elsewhere on it.
    /// </summary>
    public sealed class PipelineNetwork
    {
        public int Id;
        public string Product;

        /// <summary>What the narrowest segment on it moves in a day, kilograms: a network is as wide as its bottleneck.</summary>
        public long CapacityKgPerDay;

        public long LengthM;
        public readonly List<int> Segments = new List<int>();

        /// <summary>The distinct ends and joints of its segments, in segment order.</summary>
        public readonly List<MapPoint> Nodes = new List<MapPoint>();
    }

    /// <summary>
    /// Oil pipelines as the economy sees them (issue #255). The simulation
    /// supplies <see cref="OilPipelines"/>; without one (null) nothing goes by
    /// pipeline inside the city.
    /// </summary>
    public interface IPipelines
    {
        /// <summary>Changes whenever a pipeline is built or removed, or the map's edges move.</summary>
        int Version { get; }

        /// <summary>The network whose pipeline reaches premises at <paramref name="at"/> and carries <paramref name="good"/>, or -1.</summary>
        int NetworkFor(MapPoint at, GoodDef good);

        /// <summary>What a network can still move on day <paramref name="day"/>, kilograms.</summary>
        long RoomKg(int network, long day);

        /// <summary>Books <paramref name="kg"/> moved through a network on day <paramref name="day"/>.</summary>
        void Carry(int network, long kg, long day);

        /// <summary>Adds an external link (mode <see cref="TransportMode.Pipeline"/>) for each pipeline end at the map edge.</summary>
        void GetLinks(List<ExternalLinkView> into);

        /// <summary>
        /// Whether <paramref name="linkId"/> is a pipeline's link; if so, the network it leaves the
        /// map from and the product it carries. Only premises on that network trade through it.
        /// </summary>
        bool OwnsLink(int linkId, out int network, out string product);
    }

    /// <summary>
    /// The city's oil pipelines (issue #255; docs/ECONOMY.md, "Oil pipelines"):
    /// straight segments the player lays between map points. A new end within
    /// <see cref="SnapM"/> of an end of a pipeline of the same product joins it;
    /// segments sharing ends make a network. Premises within <see cref="ReachM"/>
    /// of a network's end or joint are on it: an oil field, a refinery, a
    /// chemical plant, a fuel depot. Two firms on the same network trade what
    /// it carries through it, at the pipeline freight rate and with no lorries,
    /// up to the network's daily capacity; an end within <see cref="EdgeM"/> of
    /// the map edge is an outside connection (an external link of mode
    /// pipeline, to the outside world) that imports and exports what it carries.
    /// The oil companies build and pay for them: the city grants the route.
    /// Whole numbers only; saved by <c>economy.pipelines</c>.
    /// </summary>
    public sealed class OilPipelines : IPipelines
    {
        public const byte FormatVersion = 1;

        /// <summary>An end this near an end of a pipeline of the same product joins it, metres.</summary>
        public const int SnapM = 25;

        /// <summary>Premises this near a pipeline's end or joint are on its network, metres.</summary>
        public const int ReachM = 250;

        /// <summary>An end this near the map edge leaves the map, metres.</summary>
        public const int EdgeM = 40;

        /// <summary>The shortest segment, metres.</summary>
        public const int MinLengthM = 10;

        /// <summary>A click this near a segment picks it, metres.</summary>
        public const int PickM = 30;

        /// <summary>The first pipeline link's id (road links count from 0, rail links from 2^20).</summary>
        public const int LinkIdBase = 1 << 24;

        public static readonly IReadOnlyList<PipelineType> Types = new[]
        {
            new PipelineType { Id = "oil.crude_300", Name = Translations.Mark("Crude oil pipeline, {0}"), Product = "crude", DiameterMm = 300, CapacityKgPerDay = 8_000_000 },
            new PipelineType { Id = "oil.crude_600", Name = Translations.Mark("Crude oil pipeline, {0}"), Product = "crude", DiameterMm = 600, CapacityKgPerDay = 40_000_000 },
            new PipelineType { Id = "oil.products_250", Name = Translations.Mark("Oil products pipeline, {0}"), Product = "products", DiameterMm = 250, CapacityKgPerDay = 5_000_000 },
        };

        public static PipelineType Type(string id)
        {
            foreach (PipelineType t in Types)
            {
                if (t.Id == id) return t;
            }

            return null;
        }

        readonly List<PipelineSegment> m_Segments = new List<PipelineSegment>();
        readonly List<PipelineNetwork> m_Networks = new List<PipelineNetwork>();
        readonly Dictionary<int, PipelineNetwork> m_LinkNetworks = new Dictionary<int, PipelineNetwork>();
        readonly SortedDictionary<int, long> m_UsedKg = new SortedDictionary<int, long>();
        int m_NextId = 1;
        int m_BuiltVersion = -1;
        long m_UsedDay = long.MinValue;
        bool m_HasBounds;
        MapPoint m_Min, m_Max;

        public int Version { get; private set; }

        /// <summary>Everything moved through the city's pipelines since they were first built, kilograms.</summary>
        public long CarriedKg { get; private set; }

        public IReadOnlyList<PipelineSegment> Segments => m_Segments;

        public IReadOnlyList<PipelineNetwork> Networks
        {
            get
            {
                Rebuild();
                return m_Networks;
            }
        }

        public PipelineSegment Get(int id)
        {
            foreach (PipelineSegment s in m_Segments)
            {
                if (s.Id == id) return s;
            }

            return null;
        }

        /// <summary>
        /// The map's edges, for the outside connections (from the map, so not saved). The first
        /// call, as the pipelines are made or read for a map, keeps <see cref="Version"/>, so a
        /// loaded game's economy does not read its links again; moving them later changes it.
        /// </summary>
        public void SetBounds(MapPoint min, MapPoint max)
        {
            if (m_HasBounds && min.Equals(m_Min) && max.Equals(m_Max)) return;
            bool moved = m_HasBounds;
            m_HasBounds = true;
            m_Min = min;
            m_Max = max;
            if (moved) Version++;
        }

        /// <summary>
        /// Lays a pipeline from <paramref name="a"/> to <paramref name="b"/>. Each end joins an end
        /// of the same product within <see cref="SnapM"/>. Null, with <paramref name="reason"/>
        /// (translatable), for an unknown type, ends too close together or a repeat of a segment.
        /// </summary>
        public PipelineSegment Build(string typeId, MapPoint a, MapPoint b, long day, out string reason)
        {
            PipelineType type = Type(typeId);
            if (type == null)
            {
                reason = Translations.Mark("There is no such kind of pipeline.");
                return null;
            }

            a = Snap(a, type.Product);
            b = Snap(b, type.Product);
            if (a.DistanceTo(b) < MinLengthM)
            {
                reason = Translations.T("A pipeline needs its ends at least {0} apart.", Setup.DisplayUnits.Length(MinLengthM));
                return null;
            }

            foreach (PipelineSegment s in m_Segments)
            {
                if (s.Type.Product == type.Product && ((s.A.Equals(a) && s.B.Equals(b)) || (s.A.Equals(b) && s.B.Equals(a))))
                {
                    reason = Translations.Mark("A pipeline already runs there.");
                    return null;
                }
            }

            var seg = new PipelineSegment { Id = m_NextId++, Type = type, A = a, B = b, BuiltDay = day };
            m_Segments.Add(seg);
            Version++;
            reason = null;
            return seg;
        }

        public bool Remove(int id)
        {
            int i = m_Segments.FindIndex(s => s.Id == id);
            if (i < 0) return false;
            m_Segments.RemoveAt(i);
            Version++;
            return true;
        }

        /// <summary>The segment within <see cref="PickM"/> of a point, nearest first (ties to the lower id), or null.</summary>
        public PipelineSegment At(MapPoint p)
        {
            PipelineSegment best = null;
            long bestD = PickM + 1;
            foreach (PipelineSegment s in m_Segments)
            {
                long d = DistanceToSegment(p, s.A, s.B);
                if (d < bestD)
                {
                    bestD = d;
                    best = s;
                }
            }

            return best;
        }

        /// <summary>The network a segment is on, or null.</summary>
        public PipelineNetwork NetworkOf(int segmentId)
        {
            foreach (PipelineNetwork n in Networks)
            {
                if (n.Segments.Contains(segmentId)) return n;
            }

            return null;
        }

        PipelineNetwork Network(int id)
        {
            foreach (PipelineNetwork n in Networks)
            {
                if (n.Id == id) return n;
            }

            return null;
        }

        public int NetworkFor(MapPoint at, GoodDef good)
        {
            string product = good?.Pipeline;
            if (string.IsNullOrEmpty(product)) return -1;
            int best = -1;
            long bestD = ReachM + 1;
            foreach (PipelineNetwork n in Networks)
            {
                if (n.Product != product) continue;
                foreach (MapPoint node in n.Nodes)
                {
                    long d = node.DistanceTo(at);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = n.Id;
                    }
                }
            }

            return best;
        }

        public long RoomKg(int network, long day)
        {
            PipelineNetwork n = Network(network);
            if (n == null) return 0;
            return Math.Max(0, n.CapacityKgPerDay - UsedKg(network, day));
        }

        /// <summary>What a network has moved on day <paramref name="day"/>, kilograms.</summary>
        public long UsedKg(int network, long day) => day == m_UsedDay && m_UsedKg.TryGetValue(network, out long kg) ? kg : 0;

        public void Carry(int network, long kg, long day)
        {
            if (kg <= 0) return;
            if (day != m_UsedDay)
            {
                m_UsedKg.Clear();
                m_UsedDay = day;
            }

            m_UsedKg.TryGetValue(network, out long used);
            m_UsedKg[network] = used + kg;
            CarriedKg += kg;
        }

        public void GetLinks(List<ExternalLinkView> into)
        {
            Rebuild();
            if (!m_HasBounds) return;
            var seen = new HashSet<MapPoint>();
            foreach (PipelineSegment s in m_Segments)
            {
                for (int end = 0; end < 2; end++)
                {
                    MapPoint p = end == 0 ? s.A : s.B;
                    if (!AtEdge(p) || !seen.Add(p)) continue;
                    PipelineNetwork n = NetworkOf(s.Id);
                    int id = LinkIdBase + s.Id * 2 + end;
                    into.Add(new ExternalLinkView
                    {
                        Id = id,
                        Mode = TransportMode.Pipeline,
                        Position = p,
                        RegionId = 0,
                        CapacityKgPerDay = n == null ? -1 : n.CapacityKgPerDay,
                        CommutersPerDay = -1,
                    });
                }
            }
        }

        public bool OwnsLink(int linkId, out int network, out string product)
        {
            network = -1;
            product = null;
            if (linkId < LinkIdBase) return false;
            Rebuild();
            if (!m_LinkNetworks.TryGetValue(linkId, out PipelineNetwork n)) return false;
            network = n.Id;
            product = n.Product;
            return true;
        }

        /// <summary>Whether a point is within <see cref="EdgeM"/> of the map's edge.</summary>
        public bool AtEdge(MapPoint p)
        {
            if (!m_HasBounds) return false;
            long edge = Math.Min(Math.Min((long)p.X - m_Min.X, (long)m_Max.X - p.X), Math.Min((long)p.Z - m_Min.Z, (long)m_Max.Z - p.Z));
            return edge <= EdgeM;
        }

        MapPoint Snap(MapPoint p, string product)
        {
            MapPoint best = p;
            long bestD = SnapM + 1;
            foreach (PipelineSegment s in m_Segments)
            {
                if (s.Type.Product != product) continue;
                long da = s.A.DistanceTo(p);
                if (da < bestD)
                {
                    bestD = da;
                    best = s.A;
                }

                long db = s.B.DistanceTo(p);
                if (db < bestD)
                {
                    bestD = db;
                    best = s.B;
                }
            }

            return best;
        }

        /// <summary>Works the networks out again from the segments after a change (union of segments sharing an end and a product).</summary>
        void Rebuild()
        {
            int version = Version;
            if (m_BuiltVersion == version) return;
            m_BuiltVersion = version;
            m_Networks.Clear();
            m_LinkNetworks.Clear();

            int count = m_Segments.Count;
            var parent = new int[count];
            for (int i = 0; i < count; i++) parent[i] = i;

            int Find(int i)
            {
                while (parent[i] != i)
                {
                    parent[i] = parent[parent[i]];
                    i = parent[i];
                }

                return i;
            }

            var byEnd = new Dictionary<(MapPoint, string), int>();
            for (int i = 0; i < count; i++)
            {
                PipelineSegment s = m_Segments[i];
                foreach (MapPoint p in new[] { s.A, s.B })
                {
                    var key = (p, s.Type.Product);
                    if (byEnd.TryGetValue(key, out int other))
                    {
                        int ra = Find(i), rb = Find(other);
                        // The root is the earlier segment, so a network's first segment names it.
                        if (ra != rb) parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
                    }
                    else
                    {
                        byEnd[key] = i;
                    }
                }
            }

            var byRoot = new Dictionary<int, PipelineNetwork>();
            for (int i = 0; i < count; i++)
            {
                PipelineSegment s = m_Segments[i];
                int root = Find(i);
                if (!byRoot.TryGetValue(root, out PipelineNetwork n))
                {
                    n = new PipelineNetwork { Id = s.Id, Product = s.Type.Product, CapacityKgPerDay = s.Type.CapacityKgPerDay };
                    byRoot[root] = n;
                    m_Networks.Add(n);
                }

                n.Id = Math.Min(n.Id, s.Id);
                n.CapacityKgPerDay = Math.Min(n.CapacityKgPerDay, s.Type.CapacityKgPerDay);
                n.LengthM += s.LengthM;
                n.Segments.Add(s.Id);
                if (!n.Nodes.Contains(s.A)) n.Nodes.Add(s.A);
                if (!n.Nodes.Contains(s.B)) n.Nodes.Add(s.B);
            }

            m_Networks.Sort((x, y) => x.Id.CompareTo(y.Id));
            foreach (PipelineNetwork n in m_Networks)
            {
                foreach (int id in n.Segments)
                {
                    m_LinkNetworks[LinkIdBase + id * 2] = n;
                    m_LinkNetworks[LinkIdBase + id * 2 + 1] = n;
                }
            }
        }

        /// <summary>Distance from a point to a segment, whole metres.</summary>
        public static long DistanceToSegment(MapPoint p, MapPoint a, MapPoint b)
        {
            long dx = (long)b.X - a.X, dz = (long)b.Z - a.Z;
            long len2 = dx * dx + dz * dz;
            if (len2 == 0) return p.DistanceTo(a);
            long t = ((long)p.X - a.X) * dx + ((long)p.Z - a.Z) * dz;
            if (t <= 0) return p.DistanceTo(a);
            if (t >= len2) return p.DistanceTo(b);
            var near = new MapPoint((int)(a.X + dx * t / len2), (int)(a.Z + dz * t / len2));
            return p.DistanceTo(near);
        }

        // ---------------- Saving ----------------

        /// <summary>The format, the next id, the version, then each segment (id, type, ends, day built), then the day's use and what has been carried.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(Version);
            w.Write(m_Segments.Count);
            foreach (PipelineSegment s in m_Segments)
            {
                w.Write(s.Id);
                w.Write(s.Type.Id);
                w.Write(s.A.X);
                w.Write(s.A.Z);
                w.Write(s.B.X);
                w.Write(s.B.Z);
                w.Write(s.BuiltDay);
            }

            w.Write(m_UsedDay);
            w.Write(m_UsedKg.Count);
            foreach (KeyValuePair<int, long> kv in m_UsedKg)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }

            w.Write(CarriedKg);
        }

        public static OilPipelines Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Oil pipelines format " + version + " is newer than this game reads");
            var p = new OilPipelines { m_NextId = r.ReadInt32() };
            int savedVersion = r.ReadInt32();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int id = r.ReadInt32();
                string type = r.ReadString();
                var a = new MapPoint(r.ReadInt32(), r.ReadInt32());
                var b = new MapPoint(r.ReadInt32(), r.ReadInt32());
                long day = r.ReadInt64();
                PipelineType t = Type(type);
                // A kind of pipeline this game no longer has is left out.
                if (t != null) p.m_Segments.Add(new PipelineSegment { Id = id, Type = t, A = a, B = b, BuiltDay = day });
            }

            p.m_UsedDay = r.ReadInt64();
            int used = r.ReadInt32();
            for (int i = 0; i < used; i++)
            {
                int network = r.ReadInt32();
                p.m_UsedKg[network] = r.ReadInt64();
            }

            p.CarriedKg = r.ReadInt64();
            p.Version = savedVersion;
            return p;
        }
    }
}
