using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Simulation.Shipping
{
    /// <summary>
    /// The water network and the boats of the game in progress (issue #214).
    /// The network's map part is built from the open map the first time it is
    /// asked for (<see cref="Network"/>): the open-water grid from the map's
    /// water depth and the rivers and canals from its water lines; then what
    /// was added in the game is put back from the save. The bridges over the
    /// water follow the road and rail bridges (<see cref="RefreshCrossings"/>).
    /// The boats are <see cref="Traffic"/>, stepped by <see cref="ShippingSystem"/>
    /// and saved by <see cref="ShippingSaveSection"/>.
    ///
    /// <para>For the systems that run boats (ferries, cargo, cruise, fishing,
    /// sea lanes): register an owner (<see cref="BoatTraffic.SetOwner"/>), spawn
    /// with <see cref="BoatTraffic.Spawn(BoatType, Vector2, Vector2, string, long, float)"/>,
    /// and keep your own state by the boat's <see cref="Boat.Tag"/>. Facilities
    /// put their berths on the network with <see cref="WaterwayNetwork.Attach"/>
    /// under a key of their own and find them again with
    /// <see cref="WaterwayNetwork.FindNode"/> (node ids are not kept across loads).
    /// Movable bridges register a gate on <see cref="CrossingKey"/> of their segment.</para>
    /// </summary>
    public static class ShippingSession
    {
        static TerrainMap s_Map;
        static WaterwayNetwork s_Network;
        static byte[] s_PendingAdded;
        static uint s_RoadVersion = uint.MaxValue;

        /// <summary>Longest stretch of a bridge's deck one crossing stands for, metres.</summary>
        public const float MergeLength = 40f;

        /// <summary>The boats; their network is <see cref="Network"/> once there is a map.</summary>
        public static readonly BoatTraffic Traffic = new BoatTraffic();

        /// <summary>Raised when the map's network has been built (and the game's additions put back).</summary>
        public static event Action<WaterwayNetwork> NetworkBuilt;

        /// <summary>The water network of the open map (built on first use), or null with no map.</summary>
        public static WaterwayNetwork Network
        {
            get
            {
                FollowMap();
                if (s_Network == null && MapSession.HasMap)
                {
                    s_Network = Build(MapSession.Current);
                    if (s_PendingAdded != null)
                    {
                        using var reader = new Core.Saving.BoundedBinaryReader(new MemoryStream(s_PendingAdded));
                        s_Network.ReadAdded(reader);
                        s_PendingAdded = null;
                    }

                    Traffic.Network = s_Network;
                    s_RoadVersion = uint.MaxValue;
                    NetworkBuilt?.Invoke(s_Network);
                }

                return s_Network;
            }
        }

        /// <summary>Whether the network has been built for this map yet (without building it).</summary>
        public static bool HasNetwork => s_Network != null && s_Map == MapSession.Current;

        /// <summary>The map's part of the network: the open-water grid and the rivers and canals.</summary>
        public static WaterwayNetwork Build(TerrainMap map)
        {
            MapDefinition d = map.Definition;
            var rivers = new List<WaterwayCentreline>();
            foreach (Core.Terrain.Import.WaterLine line in map.WaterLines)
            {
                if (line?.Points == null || line.Points.Length < 2)
                {
                    continue;
                }

                var points = new Vector2[line.Points.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    points[i] = new Vector2(line.Points[i].x, line.Points[i].y);
                }

                WaterwayKind kind = line.Kind == "canal" ? WaterwayKind.Canal : WaterwayKind.River;
                rivers.Add(new WaterwayCentreline(points, line.Width, line.Depth, kind));
            }

            return WaterwayBuilder.Build(
                new Vector2(d.Min.x, d.Min.y), new Vector2(d.Max.x, d.Max.y),
                (x, z) => map.WaterDepthAt(new float2(x, z)), rivers);
        }

        /// <summary>
        /// The key of the crossings a road or rail segment's bridge makes over
        /// the water: its persistent id, or (not yet saved) minus its entity
        /// index and one. Movable bridges register their gate under it.
        /// </summary>
        public static long CrossingKey(EntityManager em, Entity segment)
        {
            ulong id = PersistentIds.Of(em, segment);
            return id != 0 ? (long)id : -(segment.Index + 1L);
        }

        /// <summary>
        /// Puts the bridges over the water on the network again when the roads
        /// changed (<paramref name="roadVersion"/> is the road network's version;
        /// by default it is read here).
        /// </summary>
        public static void RefreshCrossings(EntityManager em, uint? roadVersion = null, bool force = false)
        {
            WaterwayNetwork net = s_Network;
            if (net == null || !MapSession.HasMap)
            {
                return;
            }

            uint version = roadVersion ?? RoadNetworkEditor.GetVersion(em);
            if (!force && version == s_RoadVersion)
            {
                return;
            }

            s_RoadVersion = version;
            net.SetCrossings(CollectCrossings(em, MapSession.Current));
        }

        /// <summary>
        /// The deck pieces of every road and rail bridge that stand over water,
        /// as crossings: the piece's line on the water and the headroom from the
        /// water to its underside. In persistent-id order, so the same roads
        /// give the same crossings.
        /// </summary>
        public static List<WaterwayCrossing> CollectCrossings(EntityManager em, TerrainMap map)
        {
            var found = new List<WaterwayCrossing>();
            BridgeRules rules = BridgeRules.Current;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            var order = new List<int>();
            for (int i = 0; i < entities.Length; i++)
            {
                if (em.HasBuffer<RoadBridgeSpan>(entities[i])) order.Add(i);
            }

            order.Sort((a, b) =>
            {
                int c = PersistentIds.Of(em, entities[a]).CompareTo(PersistentIds.Of(em, entities[b]));
                return c != 0 ? c : entities[a].Index.CompareTo(entities[b].Index);
            });

            foreach (int i in order)
            {
                Entity e = entities[i];
                DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(e, isReadOnly: true);
                if (spans.Length == 0)
                {
                    continue;
                }

                RoadSegment s = segments[i];
                long key = CrossingKey(em, e);
                for (int k = 0; k < spans.Length; k++)
                {
                    RoadBridgeSpan span = spans[k];
                    float length = math.max(0.01f, (span.T1 - span.T0) * s.Length);
                    int pieces = math.max(1, (int)math.ceil(length / OverheadClearance.PieceLength));
                    float3 p0 = s.Curve.Position(span.T0);
                    float under0 = p0.y - OverheadClearance.DepthUnder(span.Type, length, 0f, span.Above != 0, rules);

                    // Runs of pieces over water, up to MergeLength long, become one crossing with the least headroom.
                    bool inRun = false;
                    float3 runStart = p0;
                    float runClearance = float.PositiveInfinity;
                    for (int j = 1; j <= pieces; j++)
                    {
                        float u = j / (float)pieces;
                        float3 p1 = s.Curve.Position(math.lerp(span.T0, span.T1, u));
                        float under1 = p1.y - OverheadClearance.DepthUnder(span.Type, length, u, span.Above != 0, rules);
                        float2 mid = (p0.xz + p1.xz) * 0.5f;
                        float surface = map.WaterSurfaceAt(mid);
                        bool wet = !float.IsNaN(surface) && map.WaterDepthAt(mid) > 0.05f;
                        if (wet)
                        {
                            if (!inRun)
                            {
                                inRun = true;
                                runStart = p0;
                                runClearance = float.PositiveInfinity;
                            }

                            runClearance = math.min(runClearance, math.min(under0, under1) - surface);
                        }

                        bool flush = inRun && (!wet || j == pieces || math.distance(runStart.xz, p1.xz) >= MergeLength);
                        if (flush)
                        {
                            float3 end = wet ? p1 : p0;
                            found.Add(new WaterwayCrossing(key, new Vector2(runStart.x, runStart.z), new Vector2(end.x, end.z), runClearance));
                            inRun = false;
                        }

                        p0 = p1;
                        under0 = under1;
                    }
                }
            }

            return found;
        }

        static readonly Dictionary<(Vector2, Vector2, float, float, float), WaterwayRoute> s_Routes = new Dictionary<(Vector2, Vector2, float, float, float), WaterwayRoute>();
        static uint s_RoutesRevision = uint.MaxValue;

        /// <summary>
        /// The route a boat of this size takes between two places now (movable
        /// bridges counted as opening), or null when there is none or no
        /// network. Kept until the network changes, so views can ask every
        /// frame. The route is shared: do not change it.
        /// </summary>
        public static WaterwayRoute RouteBetween(Vector2 from, Vector2 to, in BoatFit fit)
        {
            WaterwayNetwork net = Network;
            if (net == null)
            {
                return null;
            }

            uint revision = unchecked(net.Revision * 65599u + Traffic.GatesRevision);
            if (revision != s_RoutesRevision || s_Routes.Count > 4096)
            {
                s_Routes.Clear();
                s_RoutesRevision = revision;
            }

            var key = (from, to, fit.Draught, fit.Beam, fit.AirDraught);
            if (!s_Routes.TryGetValue(key, out WaterwayRoute route))
            {
                route = net.FindRoute(from, to, fit, Traffic);
                s_Routes[key] = route;
            }

            return route;
        }

        /// <summary>
        /// Metres a cargo ship sails inside the map from where a sea lane leaves
        /// it to a quay (issue #216, <c>TrafficFreightCarrier.SeaMetres</c>):
        /// the container feeder's route on the water network, or 0 when the
        /// water does not join them (the carrier then estimates).
        /// </summary>
        public static long CargoLaneMetres(EntityManager em, Vector2 exit, Vector2 quay)
        {
            if (Network == null)
            {
                return 0;
            }

            RefreshCrossings(em);
            BoatType feeder = BoatTypes.Get("container-feeder");
            WaterwayRoute route = feeder == null ? null : RouteBetween(exit, quay, feeder.Fit);
            return route == null ? 0 : (long)Math.Round(route.Length);
        }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the boats already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        /// <summary>No boats and no network yet (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            Traffic.Clear();
            Traffic.Network = null;
            s_Network = null;
            s_PendingAdded = null;
            s_RoadVersion = uint.MaxValue;
            s_Routes.Clear();
            s_RoutesRevision = uint.MaxValue;
            s_Map =MapSession.HasMap ? MapSession.Current : null;
        }

        /// <summary>Writes the game's additions to the network and the boats (the save section's body).</summary>
        public static void Write(BinaryWriter w)
        {
            WaterwayNetwork net = HasNetwork ? s_Network : null;
            if (net != null)
            {
                using var buffer = new MemoryStream();
                using (var bw = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    net.WriteAdded(bw);
                }

                byte[] bytes = buffer.ToArray();
                w.Write(bytes.Length);
                w.Write(bytes);
            }
            else if (s_PendingAdded != null)
            {
                // Loaded but not yet built: keep what was read.
                w.Write(s_PendingAdded.Length);
                w.Write(s_PendingAdded);
            }
            else
            {
                w.Write(0);
            }

            Traffic.Write(w);
        }

        /// <summary>Reads what <see cref="Write"/> wrote; the network is built (and the additions put back) on first use.</summary>
        public static void Read(BinaryReader r, out int dropped)
        {
            Reset();
            int length = r.ReadInt32();
            s_PendingAdded = length > 0 ? r.ReadBytes(length) : null;
            Traffic.Read(r, out dropped);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            NetworkBuilt = null;
        }
    }

    /// <summary>
    /// Moves the boats each movement tick (<see cref="BoatTraffic.Step"/>) and
    /// keeps the bridges over the water up to date with the roads (checked
    /// once a second). Builds the water network the first time there are boats
    /// or someone asks for it.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public partial class ShippingSystem : SystemBase
    {
        EntityQuery m_Roads;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Roads = GetEntityQuery(ComponentType.ReadOnly<RoadNetwork>());
        }

        protected override void OnUpdate()
        {
            ShippingSession.FollowMap();
            if (!MapSession.HasMap)
            {
                return;
            }

            // Built once a map is open, so whoever spawns boats later in the tick finds it with its bridges.
            _ = ShippingSession.Network;
            uint roads = m_Roads.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
            ShippingSession.RefreshCrossings(EntityManager, roads);
            ShippingSession.Traffic.Step(SimConstants.TickSeconds);
        }
    }
}
