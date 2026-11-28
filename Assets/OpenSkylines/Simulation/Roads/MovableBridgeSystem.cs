using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Shipping;
using OpenSkylines.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The movable bridges of the game in progress (#39, <see cref="MovableBridges"/>):
    /// found on the map by <see cref="MovableBridgeSystem"/>, saved by
    /// <see cref="MovableBridgeSaveSection"/>. Boats (#214) reach them here:
    /// <c>MovableBridgeSession.Bridges.OnPath(...)</c> for the bridges on their
    /// way, <c>RequestPassage</c> to ask, <c>BoatPassed</c> once through.
    /// </summary>
    public static class MovableBridgeSession
    {
        static TerrainMap s_Map;

        /// <summary>This map's movable bridges.</summary>
        public static MovableBridges Bridges { get; } = new MovableBridges();

        /// <summary>The simulated second last stepped (long.MinValue before the first).</summary>
        public static long LastSecond { get; set; } = long.MinValue;

        /// <summary>
        /// The boat-request hook for boats (#214): boat <paramref name="boat"/>
        /// with its air draft (metres above the water) asks to pass bridge
        /// <paramref name="bridge"/>. See <see cref="MovableBridges.RequestPassage"/>.
        /// </summary>
        public static PassageAnswer RequestPassage(int bridge, int boat, float airDraft) => Bridges.RequestPassage(bridge, boat, airDraft);

        /// <summary>The boat is through the bridge (or turned back); it may shut.</summary>
        public static void BoatPassed(int bridge, int boat, bool through = true) => Bridges.BoatPassed(bridge, boat, through);

        /// <summary>The movable bridges a straight course from (x0, z0) to (x1, z1) passes under, nearest first.</summary>
        public static List<int> OnPath(float x0, float z0, float x1, float z1)
        {
            var found = new List<int>();
            Bridges.OnPath(x0, z0, x1, z1, found);
            return found;
        }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the bridges already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map) Reset();
        }

        /// <summary>No bridges (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            Bridges.Clear();
            LastSecond = long.MinValue;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Runs the movable bridges (#39). Finds them on the map whenever the roads
    /// or the placed assets change: each movable span a road was built with
    /// (<see cref="RoadBridgeSpan"/> of a <see cref="BridgeTypeKinds.IsMovable(BridgeType)"/>
    /// type, its closed headroom the deck's underside over the water there) and
    /// each placed structure asset with a <c>[movable]</c> table (Tower Bridge).
    /// Steps them once a simulated second (<see cref="MovableBridges.Step"/>) with
    /// the traffic at each, and lowers or raises their barriers across the lanes
    /// on the movable span (<see cref="TrafficSim.SetLaneBarred"/>): road and rail
    /// traffic and people on foot wait while one is open, the same way as at a
    /// level crossing. Before the traffic, so a loaded game's barriers are down
    /// from its first tick. Deterministic: sites in key order, bridges in id
    /// order, stepped by the simulation clock.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    [UpdateBefore(typeof(TrafficSystem))]
    public partial class MovableBridgeSystem : SystemBase
    {
        /// <summary>Most seconds stepped at once (a longer jump of the clock is not stepped).</summary>
        public const int MaxSecondsAtOnce = 600;

        /// <summary>Lanes count as on the span when within this many metres of its deck, up or down (roads under it are not).</summary>
        public const float DeckTolerance = 8f;

        uint m_RoadVersion = uint.MaxValue, m_PlacedVersion = uint.MaxValue;
        TerrainMap m_SyncedMap;
        TrafficSim m_LanesSim;
        TrafficNetwork m_LanesNetwork;
        uint m_LanesRevision = uint.MaxValue;
        bool m_SitesMoved;
        readonly Dictionary<int, int[]> m_Lanes = new Dictionary<int, int[]>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            MovableBridgeSession.FollowMap();
            if (!MapSession.HasMap) return;
            MovableBridges bridges = MovableBridgeSession.Bridges;
            SyncSites(bridges);
            KeepGates(bridges);

            TrafficSim sim = TrafficSystem.Of(World);
            FindLanes(bridges, sim);

            long second = (long)(SystemAPI.GetSingleton<SimClock>().Tick / (ulong)SimConstants.TicksPerSecond);
            long last = MovableBridgeSession.LastSecond;
            if (last == long.MinValue || second < last)
            {
                MovableBridgeSession.LastSecond = second;
            }
            else if (second > last)
            {
                int steps = (int)Math.Min(MaxSecondsAtOnce, second - last);
                MovableBridgeSession.LastSecond = second;
                long calendarMs = SystemAPI.GetSingleton<SimClock>().CalendarMs;
                int minute = (int)((calendarMs - GameCalendar.DayNumber(calendarMs) * GameCalendar.MsPerDay) / 60_000L);
                for (int s = 0; s < steps; s++)
                {
                    bridges.Step(minute, b => TrafficAt(b, sim));
                }
            }

            ApplyBarriers(bridges, sim);
        }

        /// <summary>The traffic at a bridge this second: whether its span is clear, who waits at its barriers.</summary>
        MovableTraffic TrafficAt(MovableBridge b, TrafficSim sim)
        {
            var t = MovableTraffic.None;
            if (sim == null || !m_Lanes.TryGetValue(b.Id, out int[] lanes)) return t;
            foreach (int lane in lanes)
            {
                t.SpanClear &= sim.IsLaneEmpty(lane);
                t.Held += sim.WaitingToEnter(lane, out bool train, out bool emergency);
                t.TrainWaiting |= train;
                t.EmergencyWaiting |= emergency;

                // Due within the next minute or so, not yet at the barriers: the opening waits for them too (#564).
                if (!t.TrainWaiting || !t.EmergencyWaiting)
                {
                    sim.DueAt(lane, out bool trainDue, out bool emergencyDue);
                    t.TrainWaiting |= trainDue;
                    t.EmergencyWaiting |= emergencyDue;
                }
            }

            return t;
        }

        void ApplyBarriers(MovableBridges bridges, TrafficSim sim)
        {
            if (sim == null) return;
            foreach (MovableBridge b in bridges.All)
            {
                if (!m_Lanes.TryGetValue(b.Id, out int[] lanes)) continue;
                foreach (int lane in lanes) sim.SetLaneBarred(lane, b.TrafficStopped);
            }
        }

        // ------------------------------------------------------------------ sites

        void SyncSites(MovableBridges bridges)
        {
            EntityManager em = EntityManager;
            uint roads = SystemAPI.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
            uint placed = PlacedAssets.Version(em);
            if (roads == m_RoadVersion && placed == m_PlacedVersion && m_SyncedMap == MapSession.Current) return;
            m_RoadVersion = roads;
            m_PlacedVersion = placed;
            m_SyncedMap = MapSession.Current;
            var crossings = new Dictionary<string, List<long>>();
            bridges.Sync(Sites(em, MapSession.Current, crossings));
            m_SitesMoved = true;
            RegisterGates(bridges, crossings);
        }

        /// <summary>
        /// Registers each bridge as the boats' gate (#214, <see cref="BoatTraffic.SetGate"/>)
        /// under the crossing keys of the road segments it carries, and takes
        /// away the gates of bridges no longer there.
        /// </summary>
        void RegisterGates(MovableBridges bridges, Dictionary<string, List<long>> crossings)
        {
            BoatTraffic traffic = ShippingSession.Traffic;
            var now = new Dictionary<long, int>();
            foreach (MovableBridge b in bridges.All)
            {
                if (!crossings.TryGetValue(b.Site.Key ?? string.Empty, out List<long> keys)) continue;
                foreach (long key in keys) now.TryAdd(key, b.Id);
            }

            foreach (KeyValuePair<long, int> old in m_Gates)
            {
                if (!now.ContainsKey(old.Key) && traffic.Gate(old.Key) is MovableBridgeGate) traffic.SetGate(old.Key, null);
            }

            foreach (KeyValuePair<long, int> gate in now)
            {
                if (!(traffic.Gate(gate.Key) is MovableBridgeGate g) || g.Bridge != gate.Value || m_GatesFor != traffic)
                {
                    traffic.SetGate(gate.Key, new MovableBridgeGate(bridges, gate.Value));
                }
            }

            m_Gates.Clear();
            foreach (KeyValuePair<long, int> gate in now) m_Gates[gate.Key] = gate.Value;
            m_GatesFor = traffic;
            m_Crossings = crossings;
            m_GatesRevision = traffic.GatesRevision;
        }

        /// <summary>Puts the gates back when the boats' gates were changed by someone else (a new game cleared them).</summary>
        void KeepGates(MovableBridges bridges)
        {
            BoatTraffic traffic = ShippingSession.Traffic;
            if (m_Crossings != null && (traffic != m_GatesFor || traffic.GatesRevision != m_GatesRevision))
            {
                foreach (KeyValuePair<long, int> gate in m_Gates)
                {
                    if (!(traffic.Gate(gate.Key) is MovableBridgeGate)) m_GatesFor = null;
                }

                if (m_GatesFor != traffic) RegisterGates(bridges, m_Crossings);
                else m_GatesRevision = traffic.GatesRevision;
            }
        }

        Dictionary<string, List<long>> m_Crossings;
        uint m_GatesRevision;

        readonly Dictionary<long, int> m_Gates = new Dictionary<long, int>();
        BoatTraffic m_GatesFor;

        /// <summary>
        /// Every movable span on the map now: the roads' and the placed
        /// structures'. A road's movable span under a movable structure asset
        /// (an OpenStreetMap bascule way under Tower Bridge) is the asset's: it
        /// is left out, and its segment's crossing key goes to the asset. Each
        /// site's crossing keys (<see cref="ShippingSession.CrossingKey"/>, the
        /// road segments whose bridges boats pass under there) go in <paramref name="crossings"/>.
        /// </summary>
        public static List<MovableBridgeSite> Sites(EntityManager em, TerrainMap map, Dictionary<string, List<long>> crossings = null)
        {
            crossings ??= new Dictionary<string, List<long>>();
            var sites = new List<MovableBridgeSite>();
            // Every bridged segment's crossing key and a few points along its bridge spans, for the assets.
            var bridged = new List<(long key, List<float3> points)>();
            BridgeRules rules = BridgeRules.Current;
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadBridgeSpan>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(e, isReadOnly: true);
                    RoadSegment segment = em.GetComponentData<RoadSegment>(e);
                    CrossSection section = null;
                    long crossing = ShippingSession.CrossingKey(em, e);
                    var points = new List<float3>();
                    for (int k = 0; k < spans.Length; k++)
                    {
                        for (int j = 0; j <= 8; j++) points.Add(segment.Curve.Position(math.lerp(spans[k].T0, spans[k].T1, j / 8f)));
                    }

                    bridged.Add((crossing, points));
                    for (int k = 0; k < spans.Length; k++)
                    {
                        RoadBridgeSpan span = spans[k];
                        if (!span.Type.IsMovable()) continue;
                        section ??= SegmentCrossSection.Read(em, e);
                        float tm = (span.T0 + span.T1) * 0.5f;
                        float3 p = segment.Curve.Position(tm);
                        float3 d = segment.Curve.Direction(tm);
                        float length = math.max(1f, math.abs(span.T1 - span.T0) * segment.Length);
                        float underside = p.y - rules.DepthAt(span.Type, length);
                        float water = map != null && map.WaterDepthAt(p.xz) > 0f ? map.WaterSurfaceAt(p.xz) : map?.HeightAt(p.xz) ?? 0f;
                        float closed = math.max(0f, underside - water);
                        string key = $"road:{LaneNetworkSystem.SegmentKey(em, e)}:{k}";
                        sites.Add(MovableBridgeSite.Of(span.Type.Movable(), key, p.x, p.y, p.z,
                            math.degrees(math.atan2(d.x, d.z)), length, section != null ? section.HalfWidth * 2f : 12f, closed,
                            rules.OpenClearance(span.Type, closed)));
                        crossings[key] = new List<long> { crossing };
                    }
                }
            }

            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog != null && map != null)
            {
                foreach (PlacedAsset a in PlacedAssets.All(em))
                {
                    AssetDefinition def = catalog.Find(a.AssetKey)?.Definition;
                    if (def?.Movable == null) continue;
                    float y = StructureSpec.BaseHeight(def, MapSession.GroundHeight(a.Position.x, a.Position.y), map.Definition.SeaLevel);
                    MovableBridgeSite site = def.Movable.SiteAt($"asset:{a.Id}", a.Position.x, y, a.Position.y, a.Yaw);
                    var keys = new List<long>();
                    foreach ((long key, List<float3> points) in bridged)
                    {
                        foreach (float3 p in points)
                        {
                            if (site.Covers(p.x, p.z, 2f) && math.abs(p.y - site.Y) <= DeckTolerance)
                            {
                                keys.Add(key);
                                break;
                            }
                        }
                    }

                    // The roads' own movable spans under it are its own.
                    sites.RemoveAll(r => r.Key.StartsWith("road:", StringComparison.Ordinal) && site.Covers(r.X, r.Z, 5f));
                    sites.Add(site);
                    crossings[site.Key] = keys;
                }
            }

            return sites;
        }

        // ------------------------------------------------------------------ lanes

        void FindLanes(MovableBridges bridges, TrafficSim sim)
        {
            TrafficNetwork network = sim?.Network;
            if (sim == m_LanesSim && network == m_LanesNetwork && bridges.Revision == m_LanesRevision && !m_SitesMoved) return;

            // Raise the barriers this sim had on lanes no longer under a bridge.
            if (sim != null && sim == m_LanesSim && network == m_LanesNetwork)
            {
                foreach (int[] old in m_Lanes.Values)
                {
                    foreach (int lane in old) sim.SetLaneBarred(lane, false);
                }
            }

            m_LanesSim = sim;
            m_LanesNetwork = network;
            m_LanesRevision = bridges.Revision;
            m_SitesMoved = false;
            m_Lanes.Clear();
            if (network == null) return;
            foreach (MovableBridge b in bridges.All)
            {
                m_Lanes[b.Id] = LanesOn(network, b.Site).ToArray();
            }
        }

        /// <summary>The lanes that run over a movable span (within a metre of its deck's outline and <see cref="DeckTolerance"/> of its level), in lane order.</summary>
        public static List<int> LanesOn(TrafficNetwork network, in MovableBridgeSite site)
        {
            var lanes = new List<int>();
            float reach = site.Span * 0.5f + site.Width * 0.5f + 2f;
            foreach (Lane lane in network.Lanes)
            {
                Polyline path = lane.Path;
                if (path == null || path.PointCount == 0) continue;
                float3 s = path.Start, e = path.End;
                // Quick reject: both ends far on the same side.
                if ((s.x < site.X - reach && e.x < site.X - reach && path.Length < 2f * reach) ||
                    (s.x > site.X + reach && e.x > site.X + reach && path.Length < 2f * reach))
                {
                    continue;
                }

                float length = path.Length;
                int samples = Math.Max(1, (int)Math.Ceiling(length / 3f));
                for (int i = 0; i <= samples; i++)
                {
                    float3 p = path.PointAt(length * i / samples);
                    if (math.abs(p.y - site.Y) <= DeckTolerance && site.Covers(p.x, p.z, 1f))
                    {
                        lanes.Add(lane.Id);
                        break;
                    }
                }
            }

            return lanes;
        }
    }
}
