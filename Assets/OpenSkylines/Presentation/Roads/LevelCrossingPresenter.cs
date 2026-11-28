using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Barriers and lights at level crossings, for each road arm on its own:
    /// the post stands on the side traffic comes up on, a metre and a half back
    /// from where the arm meets the junction (so clear of the track however the
    /// road and the railway cross), and the boom is square to that arm and spans
    /// its carriageway. Booms come down over a few seconds when the trains'
    /// service closes the crossing (<see cref="BusService.CrossingClosed"/>) and
    /// go up again after; the red lights flash while it is closed. Reads the
    /// simulation only.
    /// </summary>
    public sealed class LevelCrossingPresenter : MonoBehaviour
    {
        const float SetBack = 1.5f, PostAside = 0.7f, PivotHeight = 1.05f, BoomSeconds = 6f;

        static readonly Color PostColor = new(0.55f, 0.56f, 0.58f), BoomWhite = new(0.95f, 0.95f, 0.93f), BoomRed = new(0.85f, 0.12f, 0.1f), LightRed = new(1f, 0.12f, 0.08f);

        /// <summary>One barrier: where its post stands, which way the boom reaches, how long it is, and the junction it closes.</summary>
        struct Barrier
        {
            public float3 Post;
            public float3 Across;
            public float Length;
            public int Junction;
        }

        readonly List<Barrier> m_Barriers = new();
        readonly Dictionary<int, float> m_Lowered = new();
        uint m_BuiltVersion;
        TrafficNetwork m_For;
        Mesh m_Cube;
        readonly List<Matrix4x4> m_Posts = new(), m_White = new(), m_Red = new(), m_Lights = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            TrafficSim sim = TrafficSystem.Of(world);
            BusService trains = TransportSystem.Of(world)?.Buses;
            using (EntityQuery q = em.CreateEntityQuery(typeof(RoadNetwork)))
            {
                if (q.TryGetSingleton(out RoadNetwork network) && (network.Version != m_BuiltVersion || sim?.Network != m_For))
                {
                    m_BuiltVersion = network.Version;
                    m_For = sim?.Network;
                    Build(em, sim?.Network);
                }
            }

            m_Posts.Clear();
            m_White.Clear();
            m_Red.Clear();
            m_Lights.Clear();
            float dt = Time.deltaTime;
            bool flash = (Time.time % 1f) < 0.5f;
            foreach (Barrier b in m_Barriers)
            {
                bool closed = b.Junction >= 0 && trains != null && trains.CrossingClosed(b.Junction);
                m_Lowered.TryGetValue(b.Junction, out float lowered);
                // Lights flash in turn from the moment the crossing closes until its booms are up again.
                Draw(b, lowered, closed || lowered > 0.01f, flash);
            }

            // Lower or raise each crossing's booms towards its state.
            var junctions = new HashSet<int>();
            foreach (Barrier b in m_Barriers) junctions.Add(b.Junction);
            foreach (int j in junctions)
            {
                bool closed = j >= 0 && trains != null && trains.CrossingClosed(j);
                m_Lowered.TryGetValue(j, out float lowered);
                m_Lowered[j] = math.clamp(lowered + (closed ? dt : -dt) / BoomSeconds, 0f, 1f);
            }

            Render(m_Posts, PostColor, true);
            Render(m_White, BoomWhite, true);
            Render(m_Red, BoomRed, true);
            Render(m_Lights, LightRed, false);
        }

        void Draw(in Barrier b, float lowered, bool lightsOn, bool flash)
        {
            float3 up = new float3(0f, 1f, 0f);
            m_Posts.Add(Matrix4x4.TRS(b.Post + up * (PivotHeight * 0.5f + 0.1f), Quaternion.identity, new Vector3(0.2f, PivotHeight + 0.2f, 0.2f)));

            // The boom swings in the vertical plane of the arm's width: straight up when open, flat across when down.
            float angle = math.radians(88f) * (1f - lowered);
            float3 along = b.Across * math.cos(angle) + up * math.sin(angle);
            float3 pivot = b.Post + up * PivotHeight;
            Quaternion turn = Quaternion.LookRotation(along, math.abs(math.dot(along, up)) > 0.99f ? (Vector3)b.Across : (Vector3)up);
            const int stripes = 6;
            for (int i = 0; i < stripes; i++)
            {
                float a = b.Length * i / stripes, c = b.Length * (i + 1) / stripes;
                float3 middle = pivot + along * ((a + c) * 0.5f);
                (i % 2 == 0 ? m_Red : m_White).Add(Matrix4x4.TRS(middle, turn, new Vector3(0.09f, 0.09f, c - a)));
            }

            // Two lamps on a bar across the post's top, flashing in turn.
            if (lightsOn)
            {
                m_Lights.Add(Matrix4x4.TRS(b.Post + up * 2.1f + b.Across * (flash ? 0.25f : -0.25f), Quaternion.identity, Vector3.one * 0.22f));
            }
        }

        /// <summary>A barrier for every road arm of every junction where railway track and road meet on the level.</summary>
        void Build(EntityManager em, TrafficNetwork network)
        {
            m_Barriers.Clear();
            bool leftHand = Core.Setup.GameSetup.Current?.TrafficSides.Road == Core.Setup.TrafficSide.Left;
            using EntityQuery nodes = em.CreateEntityQuery(typeof(RoadNode), typeof(NodeSegment));
            using NativeArray<Entity> entities = nodes.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadNode> data = nodes.ToComponentDataArray<RoadNode>(Allocator.Temp);
            HashSet<int> crossings = network != null ? BusService.LevelCrossings(network) : null;
            for (int i = 0; i < entities.Length; i++)
            {
                DynamicBuffer<NodeSegment> arms = em.GetBuffer<NodeSegment>(entities[i], isReadOnly: true);
                bool rail = false, road = false;
                foreach (NodeSegment a in arms)
                {
                    TrackNetwork kind = SegmentCrossSection.Read(em, a.Segment).Network;
                    rail |= kind == TrackNetwork.Rail;
                    road |= kind == TrackNetwork.Road;
                }

                if (!rail || !road) continue;

                int junction = Nearest(network, crossings, data[i].Position);
                foreach (NodeSegment a in arms)
                {
                    CrossSection section = SegmentCrossSection.Read(em, a.Segment);
                    if (section.Network != TrackNetwork.Road) continue;
                    RoadSegment s = em.GetComponentData<RoadSegment>(a.Segment);
                    bool atStart = s.Start == entities[i];
                    float3 end = s.Curve.Position(atStart ? s.StartT : s.EndT);
                    float3 away = math.normalizesafe(new float3(RoadGeometry.ArmDirection(s.Curve, atStart).x, 0f, RoadGeometry.ArmDirection(s.Curve, atStart).z));
                    float3 right = Bezier3.RightOf(away);
                    float2 cw = section.CarriagewayEdges();
                    cw = atStart ? cw : -cw.yx;
                    if (math.all(cw == float2.zero)) continue;

                    // Traffic comes up to the crossing on its right (left, where it keeps left): the post stands outside that edge.
                    float postOffset = leftHand ? cw.y + PostAside : cw.x - PostAside;
                    float3 post = end + away * SetBack + right * postOffset;
                    post.y = MapSession.GroundHeight(post.x, post.z);
                    m_Barriers.Add(new Barrier
                    {
                        Post = post,
                        Across = leftHand ? -right : right,
                        Length = (cw.y - cw.x) + PostAside - 0.2f,
                        Junction = junction,
                    });
                }
            }
        }

        /// <summary>The traffic's level crossing at a node's position (-1 when the traffic has none there yet).</summary>
        static int Nearest(TrafficNetwork network, HashSet<int> crossings, float3 at)
        {
            if (network == null || crossings == null) return -1;
            int best = -1;
            float bestDistance = 400f; // 20 m
            foreach (int j in crossings)
            {
                float d = math.distancesq(network.Intersections[j].Position.xz, at.xz);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = j;
                }
            }

            return best;
        }

        void Render(List<Matrix4x4> matrices, Color color, bool lit)
        {
            if (matrices.Count == 0) return;
            var parameters = new RenderParams(lit ? CityMaterials.Lit(color) : CityMaterials.Unlit(color))
            {
                shadowCastingMode = lit ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = lit,
            };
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
