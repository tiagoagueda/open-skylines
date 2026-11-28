using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Railway signals and track ends. A main signal stands at the entrance
    /// of every block a train can run into (each railway lane that a railway
    /// turn leads into, a little way in from where it starts), beside the
    /// track on the right of the trains that come up to it, facing them. It
    /// shows red while a train holds its block, amber while the block is free
    /// but the next one is held, and green otherwise (<see cref="BusService.BlockOf"/>).
    /// The model is core.europe-railways' rail-signal; the lit lamp glows in
    /// front of its lens. Where three or more tracks run side by side, pairs
    /// of tracks going the same way share a signal gantry over them instead
    /// of posts (#436).
    ///
    /// <para>Open track ends (#417, <see cref="TrackEnds"/>): the lane leaving
    /// one gets no signal, since nothing comes up to it; the track ends in a
    /// buffer stop (the kind of railway's end piece, <see cref="TrackEnds.EndPieceFor"/>),
    /// one per track end, facing the trains; and a short dead-end track (a
    /// siding) gets a ground shunting signal where it runs out to the points
    /// (#436). All of it follows the network: placed again whenever the
    /// track is built, extended or bulldozed. Reads the simulation only.</para>
    /// </summary>
    public sealed class RailSignalPresenter : MonoBehaviour
    {
        public const string SignalModel = "core.europe-railways/rail-signal";
        public const string GantryModel = "core.europe-railways/signal-gantry";
        public const string ShuntingSignalModel = "core.europe-railways/shunting-signal";

        /// <summary>How far into its block a signal stands, and how far beside the track's centre, metres; a shunting signal stands lower and nearer.</summary>
        const float Inset = 6f, Aside = 2.6f, ShuntingAside = 1.8f;

        /// <summary>
        /// The lamps' heights on the post (green, amber, red) and how far in
        /// front of the post they are. The game negates glTF X (AssetModels),
        /// so the lenses the generator draws on the model's -X face the
        /// game's +X: the post is turned to put that side towards the trains.
        /// </summary>
        static readonly float[] LampHeights = { 4.95f, 4.61f, 4.27f };
        const float LampForward = 0.3f;

        /// <summary>The gantry's lamps (green, amber, red) over each track, how far in front of the girder, and the track spacing it is drawn for (Tools/assets/europe_railways.py).</summary>
        static readonly float[] GantryLampHeights = { 7.25f, 6.91f, 6.57f };
        const float GantryLampForward = 0.82f, GantrySpacing = 4.5f;

        /// <summary>How much a gantry may be stretched across to reach two tracks further apart or nearer than it is drawn for.</summary>
        const float GantryStretchMin = 0.8f, GantryStretchMax = 1.4f;

        /// <summary>Tracks side by side, both ways together, from which their signals hang from gantries.</summary>
        const int GantryFromTracks = 3;

        /// <summary>The buffer stop's buffers stand this far, metres, before its model's origin towards the trains (its rails run 5 m either way).</summary>
        const float BufferFaceFromOrigin = 0.68f;

        static readonly Color Green = new(0.25f, 1f, 0.45f), Amber = new(1f, 0.72f, 0.15f), Red = new(1f, 0.15f, 0.12f);

        struct Signal
        {
            public int Lane;
            public float3 Position;
            public float3 Facing;
            public bool OnGantry;
        }

        readonly List<Signal> m_Signals = new();
        readonly ModelSet m_Models = new();
        TrafficNetwork m_For;
        int m_ForCatalog = -1;
        Mesh m_Cube;
        readonly List<Matrix4x4>[] m_Lit = { new(), new(), new() };
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];

        /// <summary>The buffer stops placed, for the debug overlay and tests.</summary>
        public int BufferStopCount { get; private set; }

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            TrafficSim sim = TrafficSystem.Of(world);
            BusService trains = TransportSystem.Of(world)?.Buses;
            if (sim == null || trains == null)
            {
                return;
            }

            if (sim.Network != m_For || AssetCatalog.Generation != m_ForCatalog)
            {
                Place(sim.Network);
            }

            m_Models.Draw();
            foreach (List<Matrix4x4> list in m_Lit) list.Clear();
            foreach (Signal s in m_Signals)
            {
                int aspect = AspectOf(sim.Network, trains, s.Lane);
                float3 lamp = s.Position + s.Facing * (s.OnGantry ? GantryLampForward : LampForward)
                              + new float3(0f, (s.OnGantry ? GantryLampHeights : LampHeights)[aspect], 0f);
                m_Lit[aspect].Add(Matrix4x4.TRS(lamp, Quaternion.identity, Vector3.one * 0.2f));
            }

            Draw(m_Lit[0], Green);
            Draw(m_Lit[1], Amber);
            Draw(m_Lit[2], Red);
        }

        /// <summary>0 green, 1 amber, 2 red for the signal at the entrance of <paramref name="lane"/>.</summary>
        static int AspectOf(TrafficNetwork network, BusService trains, int lane)
        {
            if (trains.BlockHeld(BusService.BlockOf(network.Lanes[lane])))
            {
                return 2;
            }

            foreach (int turn in network.Lanes[lane].TurnsAtEnd)
            {
                Lane next = network.Lanes[network.Turns[turn].ToLane];
                if (next.Kind == LaneKind.Rail && trains.BlockHeld(BusService.BlockOf(next)))
                {
                    return 1;
                }
            }

            return 0;
        }

        /// <summary>Whether a railway turn joins this lane at its start (into it) or at its end (out of it).</summary>
        static bool RailTurn(TrafficNetwork network, Lane lane, bool atStart)
        {
            foreach (int t in atStart ? lane.TurnsAtStart : lane.TurnsAtEnd)
            {
                Turn turn = network.Turns[t];
                if (network.Lanes[atStart ? turn.FromLane : turn.ToLane].Kind == LaneKind.Rail) return true;
            }

            return false;
        }

        /// <summary>The yaw that turns a model drawn facing glTF -X (lenses, buffers) to face trains running along <paramref name="d"/>: its game +X along -d.</summary>
        static float FacingTrains(float3 d) => AssetModels.YawOf(new float2(d.z, -d.x));

        static float3 Flat(float3 v) => math.normalizesafe(new float3(v.x, 0f, v.z), new float3(0f, 0f, 1f));

        void Place(TrafficNetwork network)
        {
            m_For = network;
            m_ForCatalog = AssetCatalog.Generation;
            m_Signals.Clear();
            m_Models.Clear();
            AssetCatalog catalog = AssetCatalog.Current;
            uint signalKey = catalog?.Find(SignalModel)?.Key ?? 0;
            uint gantryKey = catalog?.Find(GantryModel)?.Key ?? 0;
            uint shuntingKey = catalog?.Find(ShuntingSignalModel)?.Key ?? 0;

            // Tracks side by side on each road (both ways), for the gantries.
            var railLanesOnRoad = new Dictionary<long, int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Rail || lane.RoadId == 0) continue;
                railLanesOnRoad.TryGetValue(lane.RoadId, out int n);
                railLanesOnRoad[lane.RoadId] = n + 1;
            }

            var ends = new List<TrackEnds.LaneEnd>();
            var gantryGroups = new Dictionary<(long road, int from), List<(int lane, float3 at, float3 d)>>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Rail) continue;
                bool joinedIn = RailTurn(network, lane, atStart: true), joinedOut = RailTurn(network, lane, atStart: false);
                float3 start = lane.Path.PointAt(0f), end = lane.Path.PointAt(lane.Length);
                float3 dStart = Flat(lane.Path.DirectionAt(0f)), dEnd = Flat(lane.Path.DirectionAt(lane.Length));
                ends.Add(new TrackEnds.LaneEnd { Lane = lane.Id, AtStart = true, X = start.x, Y = start.y, Z = start.z, OutX = -dStart.x, OutZ = -dStart.z, Joined = joinedIn, RailKind = lane.RailKind });
                ends.Add(new TrackEnds.LaneEnd { Lane = lane.Id, AtStart = false, X = end.x, Y = end.y, Z = end.z, OutX = dEnd.x, OutZ = dEnd.z, Joined = joinedOut, RailKind = lane.RailKind });

                if (lane.Length < Inset * 2f) continue;

                // A siding's way out: a ground shunting signal before the points.
                if (shuntingKey != 0 && TrackEnds.ShuntingSignalAtExit(joinedIn, joinedOut, lane.Length))
                {
                    float3 at = lane.Path.PointAt(lane.Length - Inset);
                    float3 d = Flat(lane.Path.DirectionAt(lane.Length - Inset));
                    float3 p = at + new float3(d.z, 0f, -d.x) * ShuntingAside;
                    p.y = MapSession.GroundHeight(p.x, p.z);
                    m_Models.Add(shuntingKey, p, FacingTrains(d));
                }

                // No main signal where nothing comes up to it (#417).
                if (!TrackEnds.SignalAtEntrance(joinedIn)) continue;
                float3 entrance = lane.Path.PointAt(Inset);
                float3 dir = Flat(lane.Path.DirectionAt(Inset));
                if (gantryKey != 0 && lane.RoadId != 0 && railLanesOnRoad.TryGetValue(lane.RoadId, out int tracks) && tracks >= GantryFromTracks)
                {
                    var k = (lane.RoadId, lane.From);
                    if (!gantryGroups.TryGetValue(k, out var group)) gantryGroups[k] = group = new List<(int, float3, float3)>();
                    group.Add((lane.Id, entrance, dir));
                    continue;
                }

                AddPost(signalKey, lane.Id, entrance, dir);
            }

            // Gantries over pairs of tracks going the same way, left to right; a track left over keeps its post.
            foreach (var group in gantryGroups.Values)
            {
                float3 right = new float3(group[0].d.z, 0f, -group[0].d.x);
                group.Sort((a, b) => math.dot(a.at - group[0].at, right).CompareTo(math.dot(b.at - group[0].at, right)));
                int i = 0;
                for (; i + 1 < group.Count; i++)
                {
                    var a = group[i];
                    var b = group[i + 1];
                    float spacing = math.length((b.at - a.at).xz);
                    float stretch = spacing / GantrySpacing;
                    if (stretch < GantryStretchMin || stretch > GantryStretchMax)
                    {
                        AddPost(signalKey, a.lane, a.at, a.d);
                        continue;
                    }

                    float3 mid = (a.at + b.at) * 0.5f;
                    mid.y = MapSession.GroundHeight(mid.x, mid.z);
                    m_Models.Add(gantryKey, Matrix4x4.TRS(mid, Quaternion.Euler(0f, FacingTrains(a.d), 0f), new Vector3(1f, 1f, stretch)));
                    foreach (var t in new[] { a, b })
                    {
                        float3 over = t.at;
                        over.y = mid.y;
                        m_Signals.Add(new Signal { Lane = t.lane, Position = over, Facing = -t.d, OnGantry = true });
                    }

                    i++;
                }

                for (; i < group.Count; i++) AddPost(signalKey, group[i].lane, group[i].at, group[i].d);
            }

            // Buffer stops at the open ends, their buffers just short of the end of the track.
            TerrainMap map = MapSession.Current;
            double halfW = map != null ? map.Definition.Width * 0.5 : 0, halfL = map != null ? map.Definition.Length * 0.5 : 0;
            List<TrackEnds.Stop> stops = TrackEnds.Find(ends, halfW, halfL);
            BufferStopCount = 0;
            foreach (TrackEnds.Stop stop in stops)
            {
                string piece = TrackEnds.EndPieceFor(stop.RailKind);
                uint key = piece != null ? catalog?.Find(piece)?.Key ?? 0 : 0;
                if (key == 0) continue;
                var d = new float3((float)stop.OutX, 0f, (float)stop.OutZ);
                var at = new float3((float)stop.X, (float)stop.Y, (float)stop.Z) - d * (float)(TrackEnds.Clearance + BufferFaceFromOrigin);
                m_Models.Add(key, (Vector3)at, FacingTrains(d));
                BufferStopCount++;
            }

            PlaceSignalBoxes(network, catalog?.Find(TrackEnds.SignalBox)?.Key ?? 0);
        }

        /// <summary>The signal box's footprint (its model, 9 m along the track by 6.6 m) and how far from any lane its middle must stay, metres.</summary>
        const float BoxAside = 9f, BoxClear = 7f;

        /// <summary>Where along the track before a junction's points a signal box may stand, metres back from them.</summary>
        static readonly float[] BoxBack = { 40f, 70f, 110f };

        /// <summary>The signal boxes placed, for the debug overlay and tests.</summary>
        public int SignalBoxCount { get; private set; }

        /// <summary>
        /// One signal box per junction area (#436, <see cref="TrackEnds.JunctionAreas"/>):
        /// beside the track that runs into the area's first junction's points, a
        /// little way back from them, its glazed front to the line, on the first
        /// side and distance where it keeps clear of every lane (track, roads,
        /// pavements). An area with no clear spot has none. Drawn only.
        /// </summary>
        void PlaceSignalBoxes(TrafficNetwork network, uint key)
        {
            SignalBoxCount = 0;
            if (key == 0) return;
            // Points: a railway lane with two or more railway turns at its end splits the track there.
            var points = new Dictionary<int, int>();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Rail) continue;
                int splits = 0;
                foreach (int t in lane.TurnsAtEnd)
                {
                    if (network.Lanes[network.Turns[t].ToLane].Kind == LaneKind.Rail) splits++;
                }

                if (splits >= 2 && (!points.TryGetValue(lane.To, out int first) || lane.Id < first)) points[lane.To] = lane.Id;
            }

            var junctions = new List<(int id, double x, double z)>();
            foreach (int j in points.Keys)
            {
                float3 p = network.Intersections[j].Position;
                junctions.Add((j, p.x, p.z));
            }

            foreach (int j in TrackEnds.JunctionAreas(junctions))
            {
                Lane lane = network.Lanes[points[j]];
                bool placed = false;
                foreach (float back in BoxBack)
                {
                    if (placed || back >= lane.Length) break;
                    float s = lane.Length - back;
                    float3 at = lane.Path.PointAt(s);
                    float3 d = Flat(lane.Path.DirectionAt(s));
                    float3 right = new float3(d.z, 0f, -d.x);
                    foreach (float side in new[] { 1f, -1f })
                    {
                        float3 c = at + right * (side * BoxAside);
                        if (!ClearOfLanes(network, c.xz, BoxClear)) continue;
                        c.y = MapSession.GroundHeight(c.x, c.z);
                        // Its glazed front (+Z) to the track.
                        m_Models.Add(key, (Vector3)c, AssetModels.YawOf((-right * side).xz));
                        SignalBoxCount++;
                        placed = true;
                        break;
                    }
                }
            }
        }

        /// <summary>Whether no lane of the network passes within <paramref name="clear"/> metres of a point, seen from above.</summary>
        static bool ClearOfLanes(TrafficNetwork network, float2 p, float clear)
        {
            float clear2 = clear * clear;
            foreach (Lane lane in network.Lanes)
            {
                Polyline path = lane.Path;
                for (int i = 0; i + 1 < path.PointCount; i++)
                {
                    float2 a = path[i].xz, b = path[i + 1].xz, ab = b - a;
                    float len2 = math.lengthsq(ab);
                    float t = len2 > 1e-6f ? math.saturate(math.dot(p - a, ab) / len2) : 0f;
                    if (math.distancesq(p, a + ab * t) < clear2) return false;
                }
            }

            return true;
        }

        /// <summary>A main signal on its post beside the track, on the right of the trains, facing them.</summary>
        void AddPost(uint signalKey, int lane, float3 at, float3 d)
        {
            float3 right = new float3(d.z, 0f, -d.x);
            float3 p = at + right * Aside;
            p.y = MapSession.GroundHeight(p.x, p.z);
            if (signalKey != 0) m_Models.Add(signalKey, (Vector3)p, FacingTrains(d));
            m_Signals.Add(new Signal { Lane = lane, Position = p, Facing = -d });
        }

        void Draw(List<Matrix4x4> matrices, Color color)
        {
            if (matrices.Count == 0) return;
            var parameters = new RenderParams(CityMaterials.Unlit(color)) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            for (int start = 0; start < matrices.Count; start += m_Buffer.Length)
            {
                int count = Mathf.Min(m_Buffer.Length, matrices.Count - start);
                matrices.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = InstanceBounds.Of(m_Cube, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }
    }
}
