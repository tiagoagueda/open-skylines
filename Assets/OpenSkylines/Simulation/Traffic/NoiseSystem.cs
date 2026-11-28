using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// The traffic noise of the game in progress (issue #110): the mean
    /// traffic on each road and railway that the noise layers are built from
    /// (<see cref="TrafficNoise"/>), and the vehicles counted since the last
    /// build. Stepped by <see cref="NoiseSystem"/>, saved by
    /// <see cref="NoiseSaveSection"/>; the layers themselves are derived
    /// (rebuilt after a load from what is saved here, so they come out the same).
    /// </summary>
    public static class NoiseSession
    {
        static readonly Dictionary<Entity, SegmentTraffic> s_Average = new Dictionary<Entity, SegmentTraffic>();
        static readonly Dictionary<Entity, SegmentTraffic> s_Pending = new Dictionary<Entity, SegmentTraffic>();
        static INoiseAttenuation s_Attenuation;
        static TerrainMap s_Map;

        /// <summary>Each segment's mean traffic as of the last build (vehicles on it at a time).</summary>
        public static IReadOnlyDictionary<Entity, SegmentTraffic> Average => s_Average;

        /// <summary>The vehicles counted on each segment, summed over the hourly counts since the last build.</summary>
        public static IReadOnlyDictionary<Entity, SegmentTraffic> Pending => s_Pending;

        /// <summary>How many hourly counts <see cref="Pending"/> sums.</summary>
        public static int PendingCounts { get; set; }

        /// <summary>Calendar hour last counted (long.MinValue before the first).</summary>
        public static long LastHour { get; set; } = long.MinValue;

        /// <summary>Set when the layers must be built again now (a load, a reset, a new barrier model).</summary>
        public static bool Stale { get; set; } = true;

        /// <summary>
        /// Anything more that takes sound away between roads and homes, on top
        /// of the built-in screening by the ground and noise walls
        /// (<see cref="NoiseScreening"/>, issue #111): buildings, a mod's
        /// obstacles. Null: nothing more. Setting it rebuilds the layers on the
        /// next tick. It must be deterministic and depend only on saved state,
        /// so a loaded game builds the same layers.
        /// </summary>
        public static INoiseAttenuation Attenuation
        {
            get => s_Attenuation;
            set
            {
                s_Attenuation = value;
                Stale = true;
            }
        }

        /// <summary>The noise at a point, dB(A): <see cref="TrafficNoise.LevelAt"/> on the current map (0 without one).</summary>
        public static float LevelAt(float x, float z) =>
            MapSession.HasMap ? TrafficNoise.LevelAt(MapSession.Current.NumberLayers, x, z) : 0f;

        /// <summary>Quality of life the noise takes from a home there (<see cref="TrafficNoise.QualityPenalty"/>).</summary>
        public static int QualityPenaltyAt(float3 home) => TrafficNoise.QualityPenalty(LevelAt(home.x, home.z));

        /// <summary>Adds one hourly count to the pending sums.</summary>
        public static void AddCount(Entity segment, SegmentTraffic now)
        {
            s_Pending.TryGetValue(segment, out SegmentTraffic before);
            s_Pending[segment] = before + now;
        }

        /// <summary>Puts back a saved state.</summary>
        public static void Set(Dictionary<Entity, SegmentTraffic> average, Dictionary<Entity, SegmentTraffic> pending, int pendingCounts, long lastHour)
        {
            s_Average.Clear();
            s_Pending.Clear();
            foreach (KeyValuePair<Entity, SegmentTraffic> kv in average) s_Average[kv.Key] = kv.Value;
            foreach (KeyValuePair<Entity, SegmentTraffic> kv in pending) s_Pending[kv.Key] = kv.Value;
            PendingCounts = pendingCounts;
            LastHour = lastHour;
            Stale = true;
        }

        /// <summary>
        /// Folds the pending counts into the averages, segments in the given
        /// (persistent-id) order: a segment seen for the first time takes its
        /// mean at once; others keep <paramref name="keep"/> of their average.
        /// Segments not given are dropped (removed roads).
        /// </summary>
        public static void Fold(Entity[] segments, float keep)
        {
            var next = new Dictionary<Entity, SegmentTraffic>(s_Average.Count);
            float share = PendingCounts > 0 ? 1f / PendingCounts : 0f;
            foreach (Entity e in segments)
            {
                if (e == Entity.Null) continue;
                bool had = s_Average.TryGetValue(e, out SegmentTraffic average);
                s_Pending.TryGetValue(e, out SegmentTraffic pending);
                if (PendingCounts == 0)
                {
                    if (had) next[e] = average;
                    continue;
                }

                SegmentTraffic mean = pending * share;
                SegmentTraffic blended = had ? SegmentTraffic.Blend(average, mean, keep) : mean;
                // Below a hundredth of a vehicle the road is quiet: dropped, so the save stays small.
                if (blended.Light + blended.Heavy + blended.Trains + blended.Trams >= 0.01f) next[e] = blended;
            }

            s_Average.Clear();
            foreach (KeyValuePair<Entity, SegmentTraffic> kv in next) s_Average[kv.Key] = kv.Value;
            s_Pending.Clear();
            PendingCounts = 0;
        }

        /// <summary>Starts afresh when another map opened (a new game); a loaded game's section has set the state already.</summary>
        public static void FollowMap()
        {
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (map != s_Map)
            {
                Reset();
            }
        }

        /// <summary>No traffic heard yet (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_Average.Clear();
            s_Pending.Clear();
            PendingCounts = 0;
            LastHour = long.MinValue;
            Stale = true;
            s_Map = MapSession.HasMap ? MapSession.Current : null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Attenuation = null;
            Reset();
        }
    }

    /// <summary>
    /// Hears the traffic and rebuilds the noise layers (issue #110). Once a
    /// calendar hour it counts the road vehicles, trains and trams on each
    /// segment (<see cref="TrafficSystem.CountRoadVehiclesBySegment"/>,
    /// <see cref="TrafficSystem.CountRailVehiclesBySegment"/>); every
    /// <see cref="BuildEveryHours"/> hours it folds the counts into each
    /// segment's mean (half-life <see cref="HalfLifeHours"/>, so the map shows
    /// about a day's noise rather than a moment's) and rebuilds the layers
    /// <see cref="TrafficNoise.LayerName"/> and <see cref="TrafficNoise.NearLayerName"/>.
    /// It also rebuilds them, from the same means, when the roads change and
    /// after a load, so a loaded game reads exactly the noise the saved one did.
    /// Runs before the people, who read the noise at their homes.
    /// Deterministic: segments in the lane network's (persistent-id) order,
    /// stepped by the calendar.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    [UpdateBefore(typeof(PeopleSystemGroup))]
    public partial class NoiseSystem : SystemBase
    {
        public const int BuildEveryHours = 6;
        public const float HalfLifeHours = 12f;

        /// <summary>Longest straight piece a curved segment is cut into, metres.</summary>
        public const float PieceMetres = 40f;

        readonly Dictionary<Entity, int> m_Light = new Dictionary<Entity, int>();
        readonly Dictionary<Entity, int> m_Heavy = new Dictionary<Entity, int>();
        readonly Dictionary<Entity, int> m_Trains = new Dictionary<Entity, int>();
        readonly Dictionary<Entity, int> m_Trams = new Dictionary<Entity, int>();
        Entity[] m_BuiltSegments;
        NoiseScreening m_Screening;
        TerrainMap m_ScreeningMap;
        uint m_BuiltTerrain;
        readonly List<NoiseWall> m_Walls = new List<NoiseWall>();
        EntityQuery m_Networks, m_UtilityFacilities;
        uint m_UtilityVersion = uint.MaxValue;
        long m_TurbineSignature = long.MinValue;

        /// <summary>Longest straight panel a curved noise wall is cut into, metres.</summary>
        public const float WallPieceMetres = 20f;

        /// <summary>How far outside the outermost strip a noise wall stands (half its thickness), metres.</summary>
        public const float WallOutside = 0.15f;

        /// <summary>The ground and the noise walls of the last build (for tests and the console).</summary>
        public NoiseScreening Screening => m_Screening;

        /// <summary>The noise lines of the last build (for the console and the inspector).</summary>
        public int LineCount { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Networks = GetEntityQuery(ComponentType.ReadOnly<Core.Utilities.UtilityNetworks>());
            m_UtilityFacilities = GetEntityQuery(ComponentType.ReadOnly<Core.Utilities.UtilityFacility>());
        }

        protected override void OnUpdate()
        {
            NoiseSession.FollowMap();
            if (!MapSession.HasMap)
            {
                return;
            }

            Entity[] segments = LaneNetworkSystem.Get(EntityManager)?.Segments;
            long hour = SystemAPI.GetSingleton<SimClock>().CalendarMs / GameCalendar.MsPerHour;
            long last = NoiseSession.LastHour;
            // Terraforming changes what the ground hides: rebuild with it, as a load would.
            bool build = NoiseSession.Stale || segments != m_BuiltSegments || MapSession.Current.DeltaRevision != m_BuiltTerrain ||
                         MapSession.Current != m_ScreeningMap || TurbinesChanged();
            if (last == long.MinValue || hour < last)
            {
                NoiseSession.LastHour = hour; // a new game: start counting from this hour
            }
            else if (hour != last)
            {
                NoiseSession.LastHour = hour;
                if (segments != null)
                {
                    Count(segments);
                }

                if (hour / BuildEveryHours != last / BuildEveryHours && segments != null)
                {
                    int hours = (int)Math.Min(hour - last, 30 * 24);
                    // Hours between counts (a jump of the calendar) fade the old mean as if counted.
                    float keep = (float)Math.Pow(0.5, Math.Max(BuildEveryHours, hours) / (double)HalfLifeHours);
                    NoiseSession.Fold(segments, keep);
                    // The planes' take-offs and landings are heard from now on as they are now (issue #220).
                    OpenSkylines.Simulation.Transport.AirTrafficSession.Traffic.FoldNoise();
                    build = true;
                }
            }

            if (build)
            {
                Build(segments);
            }
        }

        /// <summary>Counts the vehicles on each segment now, into the pending sums.</summary>
        void Count(Entity[] segments)
        {
            m_Light.Clear();
            m_Heavy.Clear();
            m_Trains.Clear();
            m_Trams.Clear();
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            if (traffic != null)
            {
                traffic.CountRoadVehiclesBySegment(m_Light, m_Heavy);
                traffic.CountRailVehiclesBySegment(m_Trains, m_Trams);
            }

            foreach (Entity e in segments)
            {
                if (e == Entity.Null) continue;
                m_Light.TryGetValue(e, out int light);
                m_Heavy.TryGetValue(e, out int heavy);
                m_Trains.TryGetValue(e, out int trains);
                m_Trams.TryGetValue(e, out int trams);
                if (light + heavy + trains + trams > 0)
                {
                    NoiseSession.AddCount(e, new SegmentTraffic(light, heavy, trains, trams));
                }
            }

            NoiseSession.PendingCounts++;
        }

        /// <summary>Rebuilds both layers from every segment's mean traffic, in the lane network's order.</summary>
        void Build(Entity[] segments)
        {
            TerrainMap map = MapSession.Current;
            if (m_Screening == null || map != m_ScreeningMap)
            {
                m_Screening = new NoiseScreening((x, z) => map.HeightAt(new float2(x, z)));
                m_ScreeningMap = map;
            }
            else if (NoiseSession.Stale || map.DeltaRevision != m_BuiltTerrain)
            {
                m_Screening.InvalidateTerrain();
            }

            m_BuiltTerrain = map.DeltaRevision;
            var lines = new List<NoiseLine>();
            if (segments != null)
            {
                foreach (Entity e in segments)
                {
                    if (e == Entity.Null || !NoiseSession.Average.TryGetValue(e, out SegmentTraffic traffic) || !EntityManager.Exists(e) ||
                        !EntityManager.HasComponent<RoadSegment>(e))
                    {
                        continue;
                    }

                    RoadSegment segment = EntityManager.GetComponentData<RoadSegment>(e);
                    CrossSection section = SegmentCrossSection.Read(EntityManager, e);
                    float kmh = section != null && section.SpeedLimit > 0f ? section.SpeedLimit * 3.6f : 50f;
                    float power = TrafficNoise.LinePowerDb(traffic, Math.Max(1f, segment.Length), kmh);
                    if (TrafficNoise.Reach(power) <= 0f)
                    {
                        continue;
                    }

                    AddPieces(lines, map, segment, section != null ? section.Class : RoadClass.Local, power);
                }
            }

            AddWindTurbines(lines, map);
            // Surface depots' yards and sheds (#433): shunting, the wash, compressors; underground ones make none at the street.
            foreach ((Entity _, OpenSkylines.Simulation.Transport.TransportFacility f) in OpenSkylines.Simulation.Transport.TransportEditor.Facilities(EntityManager))
            {
                Core.Transport.TransportFacilityType type = Core.Transport.TransportCatalog.Type(f.Type.ToString());
                if (type != null && type.NoiseDb > 0f && !type.BelowGround)
                {
                    lines.Add(Core.Transit.DepotYards.NoiseOf(type, f.Position.x, f.Position.y, f.Position.z, f.Yaw));
                }
            }

            // The flight paths (issue #220): take-off runs, climbs, final approaches and landing runs, from saved state.
            OpenSkylines.Simulation.Transport.AirTrafficSession.Traffic.NoiseLines(lines);
            // Helicopter shuttles' take-offs and landings at their pads (#425).
            OpenSkylines.Simulation.Transport.HeliShuttleSystem.NoiseLines(World, lines);
            CollectWalls(segments, map);
            m_Screening.SetWalls(m_Walls);
            INoiseAttenuation attenuation = CombinedNoiseAttenuation.Of(m_Screening, NoiseSession.Attenuation);
            TrafficNoise.Build(lines, TrafficNoise.Field(map.NumberLayers), TrafficNoise.Near(map.NumberLayers), attenuation);
            LineCount = lines.Count;
            m_BuiltSegments = segments;
            NoiseSession.Stale = false;
        }

        /// <summary>
        /// The noise walls of every road and railway that has them (issue #111),
        /// in the lane network's order: along each walled edge, just outside the
        /// outermost strip, between the junctions, cut into straight panels of
        /// at most <see cref="WallPieceMetres"/>, their tops the road's height
        /// plus the wall's. None in tunnels.
        /// </summary>
        void CollectWalls(Entity[] segments, TerrainMap map)
        {
            m_Walls.Clear();
            if (segments == null)
            {
                return;
            }

            foreach (Entity e in segments)
            {
                AddWalls(EntityManager, e, map, m_Walls);
            }
        }

        /// <summary>
        /// Adds the noise walls of one segment, if it has any, to <paramref name="walls"/>
        /// (left edge first); returns their height above the road, metres (0: none).
        /// The noise and the wall meshes both use this, so what is drawn is what screens.
        /// </summary>
        public static float AddWalls(EntityManager em, Entity e, TerrainMap map, List<NoiseWall> walls)
        {
            if (e == Entity.Null || !em.Exists(e) || !em.HasComponent<RoadSegment>(e) || !em.HasComponent<RoadCrossSectionInfo>(e))
            {
                return 0f;
            }

            RoadCrossSectionInfo info = em.GetComponentData<RoadCrossSectionInfo>(e);
            if (info.NoiseWalls == NoiseWallSides.None)
            {
                return 0f;
            }

            RoadSegment segment = em.GetComponentData<RoadSegment>(e);
            float height = info.NoiseWallHeight > 0f ? info.NoiseWallHeight : CrossSection.DefaultNoiseWallHeight;
            float offset = info.HalfWidth + WallOutside;
            if ((info.NoiseWalls & NoiseWallSides.Left) != 0) AddWall(walls, map, segment, info.Class, -offset, height);
            if ((info.NoiseWalls & NoiseWallSides.Right) != 0) AddWall(walls, map, segment, info.Class, offset, height);
            return height;
        }

        /// <summary>One edge's wall, <paramref name="offset"/> metres right of the centre line (negative: left).</summary>
        static void AddWall(List<NoiseWall> walls, TerrainMap map, RoadSegment segment, RoadClass roadClass, float offset, float height)
        {
            float t0 = segment.StartT, t1 = segment.EndT;
            float length = segment.Length * (t1 - t0);
            if (!(length > 0.5f))
            {
                return;
            }

            int pieces = math.clamp((int)math.ceil(length / WallPieceMetres), 1, 64);
            float3 from = EdgeAt(segment.Curve, t0, offset);
            for (int p = 1; p <= pieces; p++)
            {
                float t = math.lerp(t0, t1, p / (float)pieces);
                float tMid = math.lerp(t0, t1, (p - 0.5f) / pieces);
                float3 to = EdgeAt(segment.Curve, t, offset);
                if (!segment.InTunnelAt(tMid, map.HeightAt(segment.Curve.Position(tMid).xz), roadClass))
                {
                    walls.Add(new NoiseWall(from.x, from.z, from.y + height, to.x, to.z, to.y + height));
                }

                from = to;
            }
        }

        /// <summary>The point <paramref name="offset"/> metres to the right of the centre line at t, at the road's height.</summary>
        static float3 EdgeAt(in Bezier3 curve, float t, float offset)
        {
            float3 right = curve.Right(t);
            float2 across = math.normalizesafe(right.xz);
            float3 centre = curve.Position(t);
            return new float3(centre.x + across.x * offset, centre.y, centre.z + across.y * offset);
        }

        /// <summary>
        /// The wind turbines (issue #43), as sources of their own: the whirr of
        /// the blades at the hub (<see cref="Core.Utilities.WindFarms.NoiseOf"/>),
        /// so homes near a wind farm hear it and lose land value like those by
        /// a busy road; with them the dispatched power plants (issue #247,
        /// <see cref="Core.Utilities.PowerPlants.NoiseOf"/>). In a fixed order (by position), so a load builds the same layers.
        /// </summary>
        void AddWindTurbines(List<NoiseLine> lines, TerrainMap map)
        {
            List<(float x, float z, Core.Utilities.FacilityType type, float y)> turbines = Turbines();
            m_TurbineSignature = Signature(turbines);
            foreach ((float x, float z, Core.Utilities.FacilityType type, float y) in turbines)
            {
                // Offshore, the hub stands above the sea's surface, not the sea bed.
                float baseY = map.IsWater(new float2(x, z)) ? math.max(y, map.WaterSurfaceAt(new float2(x, z))) : y;
                // Dispatched power plants (issue #247) hum at their boiler house and fans; turbines whirr at the hub.
                lines.Add(Core.Utilities.PowerPlants.IsDispatched(type) ? Core.Utilities.PowerPlants.NoiseOf(type, x, y, z)
                    : Core.Utilities.WindFarms.NoiseOf(type, x, baseY, z));
            }
        }

        /// <summary>Whether turbines were placed or removed since the last build (checked only when the utility networks change).</summary>
        bool TurbinesChanged()
        {
            if (m_Networks.CalculateEntityCount() != 1)
            {
                return false;
            }

            uint version = m_Networks.GetSingleton<Core.Utilities.UtilityNetworks>().Version;
            if (version == m_UtilityVersion)
            {
                return false;
            }

            m_UtilityVersion = version;
            return Signature(Turbines()) != m_TurbineSignature;
        }

        List<(float x, float z, Core.Utilities.FacilityType type, float y)> Turbines()
        {
            var turbines = new List<(float x, float z, Core.Utilities.FacilityType type, float y)>();
            using Unity.Collections.NativeArray<Core.Utilities.UtilityFacility> all = m_UtilityFacilities.ToComponentDataArray<Core.Utilities.UtilityFacility>(Unity.Collections.Allocator.Temp);
            foreach (Core.Utilities.UtilityFacility f in all)
            {
                Core.Utilities.FacilityType type = Core.Utilities.UtilityCatalog.Facility(f.Type.ToString());
                if (Core.Utilities.WindFarms.IsTurbine(type) || Core.Utilities.PowerPlants.IsDispatched(type))
                {
                    turbines.Add((f.Position.x, f.Position.z, type, f.Position.y));
                }
            }

            turbines.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));
            return turbines;
        }

        static long Signature(List<(float x, float z, Core.Utilities.FacilityType type, float y)> turbines)
        {
            long s = turbines.Count;
            foreach (var t in turbines)
            {
                s = s * 31 + (long)math.round(t.x * 10f);
                s = s * 31 + (long)math.round(t.z * 10f);
            }

            return s;
        }

        /// <summary>Cuts a segment's centre line into straight pieces, leaving out those in a tunnel.</summary>
        static void AddPieces(List<NoiseLine> lines, TerrainMap map, RoadSegment segment, RoadClass roadClass, float power)
        {
            float3 a = segment.Curve.Position(0f), d = segment.Curve.Position(1f);
            float chord = math.distance(a.xz, d.xz);
            int pieces = segment.Length - chord < 0.5f ? 1 : math.clamp((int)math.ceil(segment.Length / PieceMetres), 1, 32);
            float3 from = a;
            for (int p = 1; p <= pieces; p++)
            {
                float3 to = segment.Curve.Position(p / (float)pieces);
                float tMid = (p - 0.5f) / pieces;
                float3 mid = segment.Curve.Position(tMid);
                if (!segment.InTunnelAt(tMid, map.HeightAt(mid.xz), roadClass))
                {
                    lines.Add(new NoiseLine(from.x, from.y, from.z, to.x, to.y, to.z, power));
                }

                from = to;
            }
        }
    }
}
