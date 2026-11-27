using System.Collections.Generic;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Road tunnels: which parts of a tunnelled road run below ground, their
    /// clearance envelopes, and what digging them means (method, price, time,
    /// clashes with what is already there). The road editor plans and builds
    /// with it; the underground view draws its envelopes. Main thread only.
    /// </summary>
    public static class UndergroundTunnels
    {
        /// <summary>What the tunnels of a planned road would take.</summary>
        public struct Result
        {
            /// <summary>Metres of road in tunnel.</summary>
            public double Length;

            /// <summary>Price in euros: digging plus moving utility lines out of the way (0 in the scenario editor).</summary>
            public double Cost;

            /// <summary>Of <see cref="Cost"/>, the utility lines moved.</summary>
            public double RelocateCost;

            /// <summary>Days of works, the longest tunnel of the road.</summary>
            public int Days;

            /// <summary>The method used for the longest tunnel (the chosen one, or the recommended one).</summary>
            public DigMethod? Method;

            /// <summary>The ground most of the tunnel runs through.</summary>
            public DigClass Ground;

            /// <summary>Metres of tunnel below the water table.</summary>
            public double Wet;

            /// <summary>Why the tunnels cannot be dug, in English (translated when shown), or null.</summary>
            public string Problem;

            /// <summary>The first existing work it runs into that cannot be moved, when that is the problem.</summary>
            public UndergroundKind? BlockedBy;

            /// <summary>Metres deeper that would clear what blocks it (NaN when none).</summary>
            public float Deeper;

            /// <summary>Metres of tunnel under open water (river, lake, sea).</summary>
            public double UnderWater;

            /// <summary>The bores of the longest tunnel.</summary>
            public TunnelSection Section;

            /// <summary>Equipment of all the road's tunnels, summed.</summary>
            public int JetFanPairs, VentilationShafts, CrossPassages, ExitShafts, LayBys, Portals;
            public double EscapeGallery;

            /// <summary>Of <see cref="Cost"/>, the fit-out and safety works.</summary>
            public double EquipmentCost;

            /// <summary>Electric load while open (kW) and upkeep a year (euros) of all the road's tunnels.</summary>
            public double LoadKw, UpkeepPerYear;

            /// <summary>Lowest speed limit inside, km/h (0 when no tunnel).</summary>
            public int SpeedLimitKmh;

            public static Result operator +(Result a, Result b)
            {
                bool bLonger = b.Length > a.Length;
                return new Result
                {
                    Length = a.Length + b.Length,
                    Cost = a.Cost + b.Cost,
                    RelocateCost = a.RelocateCost + b.RelocateCost,
                    Days = math.max(a.Days, b.Days),
                    Method = bLonger ? b.Method : a.Method,
                    Ground = bLonger ? b.Ground : a.Ground,
                    Wet = a.Wet + b.Wet,
                    Problem = a.Problem ?? b.Problem,
                    BlockedBy = a.Problem != null ? a.BlockedBy : b.BlockedBy,
                    Deeper = a.Problem != null ? a.Deeper : b.Deeper,
                    UnderWater = a.UnderWater + b.UnderWater,
                    Section = bLonger ? b.Section : a.Section,
                    JetFanPairs = a.JetFanPairs + b.JetFanPairs,
                    VentilationShafts = a.VentilationShafts + b.VentilationShafts,
                    CrossPassages = a.CrossPassages + b.CrossPassages,
                    ExitShafts = a.ExitShafts + b.ExitShafts,
                    LayBys = a.LayBys + b.LayBys,
                    Portals = a.Portals + b.Portals,
                    EscapeGallery = a.EscapeGallery + b.EscapeGallery,
                    EquipmentCost = a.EquipmentCost + b.EquipmentCost,
                    LoadKw = a.LoadKw + b.LoadKw,
                    UpkeepPerYear = a.UpkeepPerYear + b.UpkeepPerYear,
                    SpeedLimitKmh = a.SpeedLimitKmh == 0 ? b.SpeedLimitKmh : b.SpeedLimitKmh == 0 ? a.SpeedLimitKmh : math.min(a.SpeedLimitKmh, b.SpeedLimitKmh),
                };
            }
        }

        /// <summary>Outside width of a tunnel for a road <paramref name="halfWidth"/> wide each side.</summary>
        public static float Width(float halfWidth) => halfWidth * 2f + RoadEngineering.TunnelWall * 2f;

        /// <summary>Outside height of a tunnel for a road of this class: floor slab, clear height, roof.</summary>
        public static float Height(RoadClass roadClass) => RoadEngineering.TunnelFloor + RoadEngineering.MinClearance(roadClass) + RoadEngineering.TunnelRoof;

        /// <summary>Height of a tunnel's centre above the road surface.</summary>
        static float CentreAbove(RoadClass roadClass) => Height(roadClass) * 0.5f - RoadEngineering.TunnelFloor;

        /// <summary>Which profile points of a tunnelled road are in a tunnel.</summary>
        public static bool[] InTunnel(TerrainMap map, float3[] profile, RoadClass roadClass)
        {
            var result = new bool[profile.Length];
            if (map == null)
            {
                return result;
            }

            float from = RoadEngineering.TunnelFrom(roadClass);
            for (int k = 0; k < profile.Length; k++)
            {
                result[k] = map.HeightAt(profile[k].xz) - profile[k].y >= from;
            }

            return result;
        }

        /// <summary>Runs of consecutive tunnel points, as first and last profile index.</summary>
        public static List<(int first, int last)> Runs(bool[] inTunnel)
        {
            var runs = new List<(int, int)>();
            int start = -1;
            for (int k = 0; k <= inTunnel.Length; k++)
            {
                bool on = k < inTunnel.Length && inTunnel[k];
                if (on && start < 0) start = k;
                if (!on && start >= 0)
                {
                    if (k - 1 > start) runs.Add((start, k - 1));
                    start = -1;
                }
            }

            return runs;
        }

        /// <summary>The envelope of one straight piece of road tunnel, the road surface at a and b.</summary>
        public static UndergroundVolume Volume(UndergroundOwner owner, float3 a, float3 b, float halfWidth, RoadClass roadClass)
        {
            float up = CentreAbove(roadClass);
            return new UndergroundVolume(owner, new Vector3(a.x, a.y + up, a.z), new Vector3(b.x, b.y + up, b.z),
                Width(halfWidth) * 0.5f, Height(roadClass) * 0.5f);
        }

        /// <summary>
        /// The envelopes of one straight piece of a tunnel with these bores, the
        /// road surface at a and b: one per bore (owner detail = bore number), a
        /// box with a cell per direction counted as one.
        /// </summary>
        public static void Volumes(UndergroundOwner owner, float3 a, float3 b, in TunnelSection section, List<UndergroundVolume> into)
        {
            float2 along = b.xz - a.xz;
            float2 side = math.lengthsq(along) > 1e-6f ? math.normalize(new float2(along.y, -along.x)) : new float2(1f, 0f);
            if (section.Shape == TunnelShape.Box || section.Bores <= 1)
            {
                float w = section.Shape == TunnelShape.Box ? section.TotalWidth : section.OuterWidth;
                into.Add(new UndergroundVolume(owner, new Vector3(a.x, a.y + section.CentreAbove, a.z), new Vector3(b.x, b.y + section.CentreAbove, b.z),
                    w * 0.5f, section.OuterHeight * 0.5f));
                return;
            }

            for (int bore = 0; bore < section.Bores; bore++)
            {
                float2 o = side * section.BoreOffset(bore);
                into.Add(new UndergroundVolume(new UndergroundOwner(owner.Kind, owner.Index, bore + 1),
                    new Vector3(a.x + o.x, a.y + section.CentreAbove, a.z + o.y), new Vector3(b.x + o.x, b.y + section.CentreAbove, b.z + o.y),
                    section.OuterWidth * 0.5f, section.OuterHeight * 0.5f));
            }
        }

        /// <summary>What runs in a road's tunnel: its traffic lanes, which way, and the clearance of its class.</summary>
        public static RoadTunnelNeeds NeedsOf(CrossSection section)
        {
            int lanes = 0;
            float width = 0f;
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus || lane.Type == LaneType.LightRail)
                {
                    lanes++;
                    width += lane.Width;
                }
            }

            return new RoadTunnelNeeds
            {
                Lanes = math.max(1, lanes),
                OneWay = section.IsOneWay,
                LaneWidth = lanes > 0 ? width / lanes : 3.5f,
                // Trolleybus wires and tram contact wire hang from the roof: room for the wire and its hangers (#34).
                Clearance = TunnelProfiles.WiredClearance(RoadEngineering.MinClearance(section.Class),
                    (section.Overhead & OverheadWires.Trolleybus) != 0, (section.Overhead & OverheadWires.TramCatenary) != 0),
            };
        }

        /// <summary>Whether the road has a hard shoulder (then a tunnel needs no lay-bys).</summary>
        static bool HasShoulder(CrossSection section) => section.Has(LaneType.Shoulder);

        /// <summary>The bores of a road's or railway's tunnel dug with a method, laid out as asked, for its length and ground.</summary>
        public static TunnelSection SectionOf(CrossSection section, DigMethod method, TunnelLayout layout, float length, DigClass ground)
        {
            RoadTunnelNeeds needs = NeedsOf(section);
            needs.JetFans = length >= TunnelRules.Current.MechanicalVentilationFrom;
            return Bores(section, needs, TunnelProfiles.ShapeOf(method), layout, length, ground);
        }

        /// <summary>Whether a section is a railway (its tunnels sized for trains, not road traffic).</summary>
        static bool IsRailway(CrossSection section) => section.Network == TrackNetwork.Rail;

        /// <summary>
        /// The bores for what runs in a section: a railway by its kind, tracks,
        /// overhead wire and gauge (<see cref="TunnelProfiles.Rail(RailCrossSection, TunnelShape, TunnelLayout, float, DigClass, RailRules, TunnelRules)"/>),
        /// a road or tram track by its lanes.
        /// </summary>
        static TunnelSection Bores(CrossSection section, RoadTunnelNeeds road, TunnelShape shape, TunnelLayout layout, float length, DigClass ground)
        {
            if (!IsRailway(section))
            {
                return TunnelProfiles.Road(road, shape, layout, length, ground);
            }

            RailCrossSection rail = RailSections.RailOf(section);
            if (rail != null)
            {
                return TunnelProfiles.Rail(rail, shape, layout, length, ground);
            }

            // Not a railway preset (a gauge changer): its tracks, wire and gauge as laid.
            int tracks = 0;
            foreach (LaneSpec lane in section.Lanes)
            {
                if (lane.Type == LaneType.Rail) tracks++;
            }

            Electrification wire = (section.Overhead & OverheadWires.RailCatenary) != 0 ? Electrification.Overhead
                : (section.Overhead & OverheadWires.ThirdRail) != 0 ? Electrification.ThirdRail
                : Electrification.None;
            return TunnelProfiles.Rail(RailKind.Heavy, tracks, wire, section.TrackGaugeMm, shape, layout, length, ground);
        }

        /// <summary>Open water's surface at a map point, NaN where dry.</summary>
        public static float WaterAt(float x, float z)
        {
            if (!MapSession.HasMap)
            {
                return float.NaN;
            }

            var xz = new float2(x, z);
            return MapSession.Current.IsWater(xz) ? MapSession.Current.WaterSurfaceAt(xz) : float.NaN;
        }

        public static bool IsTunnel(EntityManager em, Entity segment) =>
            em.HasComponent<RoadSegment>(segment) && em.GetComponentData<RoadSegment>(segment).Vertical.Tunnels();

        /// <summary>
        /// Whether a segment's lanes run in a tunnel, where the tunnel's limits
        /// hold (speed, no lane changes, longer gaps): a tunnelled segment with
        /// its <see cref="RoadTunnel"/>. Roads built since tunnels were split
        /// from their approaches have the tunnel stretch as segments of its own
        /// (<see cref="RoadTunnel.Stretch"/>); in older saves the whole tunnelled
        /// segment counts, approaches included.
        /// </summary>
        public static bool IsInTunnel(EntityManager em, Entity segment) =>
            em.HasComponent<RoadTunnel>(segment) && IsTunnel(em, segment);

        /// <summary>Whether the whole segment is a tunnel stretch, split from its approaches at the portals.</summary>
        public static bool IsStretch(EntityManager em, Entity segment) =>
            em.HasComponent<RoadTunnel>(segment) && em.GetComponentData<RoadTunnel>(segment).Stretch;

        /// <summary>
        /// Which points of a built segment's profile are in its tunnel: all of
        /// them for a tunnel stretch, else those deep enough below the ground
        /// (<see cref="InTunnel(TerrainMap, float3[], RoadClass)"/>).
        /// </summary>
        public static bool[] InTunnel(EntityManager em, Entity segment, TerrainMap map, float3[] profile)
        {
            if (IsStretch(em, segment))
            {
                var all = new bool[profile.Length];
                for (int k = 0; k < all.Length; k++) all[k] = true;
                return all;
            }

            return InTunnel(map, profile, ClassOf(em, segment));
        }

        /// <summary>
        /// Whether a tunnel stretch comes out of the ground at one of its ends:
        /// no other tunnelled segment goes on from the node there (a stretch
        /// split by a junction or a toll goes on underground).
        /// </summary>
        public static bool PortalAtEnd(EntityManager em, Entity segment, bool atEnd)
        {
            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            Entity node = atEnd ? s.End : s.Start;
            if (!em.HasBuffer<NodeSegment>(node))
            {
                return true;
            }

            DynamicBuffer<NodeSegment> arms = em.GetBuffer<NodeSegment>(node);
            for (int i = 0; i < arms.Length; i++)
            {
                if (arms[i].Segment != segment && IsInTunnel(em, arms[i].Segment))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Adds the envelopes of every road tunnel, segment by segment in entity order.</summary>
        public static void AddVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using Unity.Collections.NativeArray<Entity> entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (Entity e in sorted)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                if (!s.Vertical.Tunnels())
                {
                    continue;
                }

                CrossSection cross = SegmentCrossSection.Read(em, e);
                RoadTunnel how = em.HasComponent<RoadTunnel>(e)
                    ? em.GetComponentData<RoadTunnel>(e)
                    : new RoadTunnel { Method = DigMethod.TunnelBoring, Layout = TunnelLayout.Auto };
                float3[] profile = RoadGrading.CurveProfile(s.Curve);
                bool[] tunnel = InTunnel(em, e, MapSession.Current, profile);
                foreach ((int first, int last) in Runs(tunnel))
                {
                    float length = 0f;
                    for (int k = first + 1; k <= last; k++) length += math.distance(profile[k - 1].xz, profile[k].xz);
                    TunnelSection bores = SectionOf(cross, how.Method, how.Layout, length, DigClass.Soil);
                    var owner = new UndergroundOwner(UndergroundKind.Tunnel, e.Index);
                    for (int k = first + 1; k <= last; k++)
                    {
                        Volumes(owner, profile[k - 1], profile[k], bores, into);
                    }
                }
            }
        }

        /// <summary>
        /// The safety works of one tunnel run of a built segment (profile points
        /// <paramref name="first"/> to <paramref name="last"/>, bores
        /// <paramref name="bores"/>): equipped by the tunnel rules as the road
        /// tool designed it (<see cref="TunnelSafety"/>) and placed along the
        /// run (<see cref="TunnelWorks.Place"/>). Each stretch is equipped on
        /// its own. Derived from the road and the ground, so nothing is saved.
        /// </summary>
        public static List<TunnelWork> Works(CrossSection cross, float3[] profile, int first, int last, in TunnelSection bores, List<TunnelWork> into = null)
        {
            into ??= new List<TunnelWork>();
            var route = new List<Vector3>(last - first + 1);
            for (int k = first; k <= last; k++) route.Add(new Vector3(profile[k].x, profile[k].y, profile[k].z));
            RoadTunnelNeeds needs = NeedsOf(cross);
            TunnelBrief brief = TunnelWorks.Brief(route, bores, IsRailway(cross), !needs.OneWay, HasShoulder(cross), Surface, WaterAt);
            TunnelEquipment equipment = TunnelSafety.Equip(brief);
            return TunnelWorks.Place(route, equipment, Surface, WaterAt, into);
        }

        /// <summary>
        /// Adds the envelopes of every road tunnel's safety works (shafts,
        /// cross-passages, exit stairs, lay-bys), segment by segment in entity
        /// order; owner detail <see cref="TunnelWorks.Detail"/> plus the kind.
        /// </summary>
        public static void AddWorkVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using Unity.Collections.NativeArray<Entity> entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            var sorted = new List<Entity>(entities.Length);
            foreach (Entity e in entities) sorted.Add(e);
            sorted.Sort((a, b) => a.Index.CompareTo(b.Index));
            var works = new List<TunnelWork>();
            foreach (Entity e in sorted)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                if (!s.Vertical.Tunnels())
                {
                    continue;
                }

                CrossSection cross = SegmentCrossSection.Read(em, e);
                RoadTunnel how = em.HasComponent<RoadTunnel>(e)
                    ? em.GetComponentData<RoadTunnel>(e)
                    : new RoadTunnel { Method = DigMethod.TunnelBoring, Layout = TunnelLayout.Auto };
                float3[] profile = RoadGrading.CurveProfile(s.Curve);
                bool[] tunnel = InTunnel(em, e, MapSession.Current, profile);
                var owner = new UndergroundOwner(UndergroundKind.Tunnel, e.Index);
                foreach ((int first, int last) in Runs(tunnel))
                {
                    float length = 0f;
                    for (int k = first + 1; k <= last; k++) length += math.distance(profile[k - 1].xz, profile[k].xz);
                    TunnelSection bores = SectionOf(cross, how.Method, how.Layout, length, DigClass.Soil);
                    works.Clear();
                    Works(cross, profile, first, last, bores, works);
                    foreach (TunnelWork w in works)
                    {
                        TunnelWorks.Volumes(owner, bores, w, into);
                    }
                }
            }
        }

        /// <summary>Adds the envelopes of the tunnel parts of a profile.</summary>
        public static void AddVolumes(UndergroundOwner owner, float3[] profile, float halfWidth, RoadClass roadClass, List<UndergroundVolume> into)
        {
            bool[] tunnel = InTunnel(MapSession.Current, profile, roadClass);
            for (int k = 1; k < profile.Length; k++)
            {
                if (tunnel[k - 1] && tunnel[k])
                {
                    into.Add(Volume(owner, profile[k - 1], profile[k], halfWidth, roadClass));
                }
            }
        }

        public static RoadClass ClassOf(EntityManager em, Entity segment) =>
            em.HasComponent<RoadCrossSectionInfo>(segment) ? em.GetComponentData<RoadCrossSectionInfo>(segment).Class : RoadClass.Local;

        static float Surface(float x, float z) => MapSession.GroundHeight(x, z);

        /// <summary>
        /// Designs and prices the tunnels of a planned road's profile: each run
        /// sized for the road's lanes or the railway's tracks (<see cref="TunnelProfiles"/>), dug with
        /// <paramref name="method"/> (null: the recommended one for that run) in
        /// the bore <paramref name="layout"/>, under land or water, equipped
        /// by the tunnel rules, and checked against <paramref name="existing"/>
        /// (the city's underground, leaving out the roads in
        /// <paramref name="exempt"/>, which it joins). Utility lines in the way
        /// are moved at a price; anything else stops it. Each tunnel's own
        /// result goes into <paramref name="perRun"/> when given, in the order of
        /// <see cref="Runs"/>.
        /// </summary>
        public static Result Assess(float3[] profile, bool[] inTunnel, CrossSection section, DigMethod? method, TunnelLayout layout,
            IReadOnlyList<UndergroundVolume> existing, HashSet<int> exempt, bool priced, List<Result> perRun = null)
        {
            var total = new Result { Deeper = float.NaN };
            List<(int first, int last)> runs = Runs(inTunnel);
            if (runs.Count == 0)
            {
                return total;
            }

            var others = new List<UndergroundVolume>();
            if (existing != null)
            {
                foreach (UndergroundVolume v in existing)
                {
                    if (exempt != null && (v.Kind == UndergroundKind.Tunnel || v.Kind == UndergroundKind.UtilityLine) && exempt.Contains(v.Owner.Index))
                    {
                        // Its own street's lines and the tunnels it joins.
                        continue;
                    }

                    others.Add(v);
                }
            }

            RoadTunnelNeeds needs = NeedsOf(section);
            bool hardShoulder = HasShoulder(section);
            var owner = new UndergroundOwner(UndergroundKind.Tunnel, -1);
            foreach ((int first, int last) in runs)
            {
                var route = new List<Vector3>();
                float length = 0f;
                for (int k = first; k <= last; k++)
                {
                    route.Add(new Vector3(profile[k].x, profile[k].y, profile[k].z));
                    if (k > first) length += math.distance(profile[k - 1].xz, profile[k].xz);
                }

                RoadTunnelNeeds runNeeds = needs;
                runNeeds.JetFans = length >= TunnelRules.Current.MechanicalVentilationFrom;
                TunnelDesign design = TunnelDesigner.Design(route,
                    (shape, ground) => Bores(section, runNeeds, shape, layout, length, ground),
                    method, rail: IsRailway(section), twoWayBore: !needs.OneWay, hardShoulder, GroundModel.Current, Surface, WaterAt);

                var run = new Result
                {
                    Deeper = float.NaN,
                    Length = design.Dig.Length,
                    Ground = design.Dig.MainGround,
                    Wet = design.Dig.LengthBelowWaterTable,
                    UnderWater = design.Dig.LengthUnderWater,
                    Method = design.Method,
                    Days = design.Days,
                    Section = design.Section,
                    Problem = design.Problem,
                    JetFanPairs = design.Equipment.JetFanPairs,
                    VentilationShafts = design.Equipment.VentilationShafts,
                    CrossPassages = design.Equipment.CrossPassages,
                    ExitShafts = design.Equipment.ExitShafts,
                    LayBys = design.Equipment.LayBys,
                    Portals = design.Equipment.Portals,
                    EscapeGallery = design.Equipment.EscapeGallery,
                    LoadKw = design.Equipment.LoadKw,
                    UpkeepPerYear = design.Equipment.UpkeepPerYearCents / 100.0,
                    SpeedLimitKmh = design.Equipment.SpeedLimitKmh,
                };

                if (priced && design.Problem == null)
                {
                    run.Cost = design.CostCents / 100.0;
                    run.EquipmentCost = design.Equipment.CostCents / 100.0;
                }

                var volumes = new List<UndergroundVolume>();
                for (int k = first + 1; k <= last; k++)
                {
                    Volumes(owner, profile[k - 1], profile[k], design.Section, volumes);
                }

                // A railway through a station box at its rails' level, between its platforms, is the
                // station's own track (#16): laid later, or extended from track ending there.
                List<UndergroundVolume> against = others;
                if (IsRailway(section))
                {
                    against = others.FindAll(v => !(v.Kind == UndergroundKind.Station && v.Owner.Detail == UndergroundStations.BoxDetail
                                                     && UndergroundStations.RunsThrough(v, route, section.HalfWidth)));
                }

                ClashResolution clash = ClashCheck.Resolve(volumes, against, Surface, RoadEngineering.TunnelMinCover);
                if (!clash.Clear)
                {
                    if (clash.CanRelocate)
                    {
                        if (priced)
                        {
                            run.RelocateCost = clash.RelocateCents / 100.0;
                            run.Cost += run.RelocateCost;
                        }
                    }
                    else if (run.Problem == null)
                    {
                        List<Clash> clashes = ClashCheck.Find(volumes, against);
                        foreach (Clash c in clashes)
                        {
                            if (c.Owner.Kind != UndergroundKind.UtilityLine)
                            {
                                run.BlockedBy = c.Owner.Kind;
                                break;
                            }
                        }

                        run.Deeper = clash.Deeper;
                        run.Problem = BlockedText(run.BlockedBy);
                    }
                }

                perRun?.Add(run);
                total += run;
            }

            return total;
        }

        static string BlockedText(UndergroundKind? kind) => kind switch
        {
            UndergroundKind.Foundation => Core.Localization.Translations.Mark("Runs into the basement of a building."),
            UndergroundKind.CarPark => Core.Localization.Translations.Mark("Runs into an underground car park."),
            UndergroundKind.Tunnel => Core.Localization.Translations.Mark("Runs into another tunnel."),
            UndergroundKind.Station => Core.Localization.Translations.Mark("Runs into a station."),
            UndergroundKind.Gallery => Core.Localization.Translations.Mark("Runs into a utility gallery."),
            _ => Core.Localization.Translations.Mark("Runs into something below ground."),
        };
    }
}
