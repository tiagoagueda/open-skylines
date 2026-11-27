using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// The traffic map mode: every road lane (driving, bus, bike and tram lanes)
    /// as a ribbon coloured by how fast its vehicles go against the speed they
    /// could go there (<see cref="TrafficFlowMap"/>): green flowing, yellow
    /// busy, orange slow, red jammed, grey empty. It looks at the traffic
    /// <see cref="LookSeconds"/> apart, not every frame, and only while shown;
    /// the ribbons are laid once per road network and only re-sorted between
    /// colours when a lane changes level, so big maps stay cheap. Reads the
    /// simulation only.
    /// </summary>
    public sealed class TrafficFlowView : MonoBehaviour
    {
        /// <summary>Whether the map mode is on (the HUD's overlay list).</summary>
        public static bool Shown;

        /// <summary>Seconds of real time between two looks at the traffic.</summary>
        public const float LookSeconds = 0.25f;

        const float HalfWidth = 1.1f, Lift = 0.6f, Piece = 8f;

        static readonly TrafficFlowMap s_Flow = new TrafficFlowMap();

        /// <summary>The last look (for the legend); empty while the map mode is off.</summary>
        public static TrafficFlowMap Flow => s_Flow;

        static readonly Color[] s_Colours =
        {
            new Color(0.45f, 0.45f, 0.48f),  // empty
            new Color(0.25f, 0.8f, 0.35f),   // free
            new Color(0.98f, 0.85f, 0.2f),   // busy
            new Color(0.98f, 0.55f, 0.12f),  // slow
            new Color(0.88f, 0.16f, 0.14f),  // jammed
        };

        /// <summary>The colour of a level on the map (and in the legend).</summary>
        public static Color ColourOf(TrafficFlowLevel level) => s_Colours[(int)level];

        /// <summary>The colour of the rings round places where vehicles were taken off in gridlocks (and their legend entry).</summary>
        public static readonly Color GridlockColour = new Color(0.75f, 0.2f, 0.9f);

        /// <summary>Gridlock spots ringed now, and the vehicles taken off at them (for the legend); 0 while off.</summary>
        public static int GridlockPlaces { get; private set; }
        public static int GridlockVehicles { get; private set; }

        /// <summary>Lanes drawn: the road's own, not sidewalks, parking or railway track.</summary>
        public static bool IsDrawn(LaneKind kind) =>
            kind == LaneKind.Driving || kind == LaneKind.Bus || kind == LaneKind.Bike || kind == LaneKind.Tram;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = new List<int>[s_Colours.Length];

        /// <summary>Per lane: its first vertex and how many quads its ribbon has (0 when not drawn).</summary>
        (int first, int quads)[] m_Ribbons = System.Array.Empty<(int, int)>();

        Mesh m_Mesh;
        Material[] m_Materials;
        TrafficSim m_Sim;
        TrafficNetwork m_Network;
        float m_NextLook;
        bool m_Sort;

        Mesh m_Marks;
        Material m_MarkMaterial;
        GridlockLog m_MarkedLog;
        int m_MarkedRevision;

        void Awake()
        {
            m_Marks = new Mesh { name = "Gridlock spots" };
            m_MarkMaterial = CityMaterials.Unlit(GridlockColour);
            m_Mesh = new Mesh { name = "Traffic flow" };
            m_Mesh.MarkDynamic();
            m_Materials = new Material[s_Colours.Length];
            for (int i = 0; i < s_Colours.Length; i++)
            {
                m_Materials[i] = CityMaterials.Unlit(s_Colours[i]);
                m_Triangles[i] = new List<int>();
            }
        }

        void OnDestroy()
        {
            Destroy(m_Mesh);
            Destroy(m_Marks);
        }

        void LateUpdate()
        {
            if (!Shown)
            {
                if (m_Sim != null)
                {
                    // Forget it all, so turning the map mode on again starts from a fresh look.
                    m_Sim = null;
                    m_Network = null;
                    s_Flow.Reset(0);
                    m_MarkedLog = null;
                    GridlockPlaces = 0;
                    GridlockVehicles = 0;
                }

                return;
            }

            TrafficSim sim = TrafficSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (sim == null)
            {
                return;
            }

            if (sim != m_Sim)
            {
                // A new road network (an edit rebuilds the traffic): lay the ribbons again.
                m_Sim = sim;
                if (sim.Network != m_Network)
                {
                    m_Network = sim.Network;
                    LayRibbons(m_Network);
                }

                s_Flow.Reset(m_Network.Lanes.Count);
                m_NextLook = 0f;
                m_Sort = true;
            }

            if (Time.unscaledTime >= m_NextLook)
            {
                m_NextLook = Time.unscaledTime + LookSeconds;
                if (Look(sim) > 0)
                {
                    m_Sort = true;
                }
            }

            if (m_Sort)
            {
                m_Sort = false;
                Sort();
            }

            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
                }
            }

            GridlockLog log = sim.Gridlocks;
            if (log != m_MarkedLog || log.Revision != m_MarkedRevision)
            {
                m_MarkedLog = log;
                m_MarkedRevision = log.Revision;
                LayMarks(log);
            }

            if (m_Marks.vertexCount > 0)
            {
                Graphics.RenderMesh(new RenderParams(m_MarkMaterial), m_Marks, 0, Matrix4x4.identity);
            }
        }

        /// <summary>
        /// A ring round each place where vehicles were taken off in a gridlock lately
        /// (<see cref="TrafficSim.Gridlocks"/>), wider the more were taken off there.
        /// Laid again only when the log changes.
        /// </summary>
        void LayMarks(GridlockLog log)
        {
            const int Segments = 20;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            int places = 0, vehicles = 0;
            foreach (GridlockSpot spot in log.Spots)
            {
                places++;
                vehicles += spot.TakenOff;
                float outer = math.min(8f + 3f * math.sqrt(spot.TakenOff), 24f);
                float inner = outer - 2.5f;
                Vector3 centre = OnGround(new float3(spot.X, spot.Y, spot.Z)) + Vector3.up * 0.3f;
                int first = vertices.Count;
                for (int s = 0; s < Segments; s++)
                {
                    float angle = s * (2f * math.PI / Segments);
                    var dir = new Vector3(math.cos(angle), 0f, math.sin(angle));
                    vertices.Add(centre + dir * inner);
                    vertices.Add(centre + dir * outer);
                }

                for (int s = 0; s < Segments; s++)
                {
                    int a = first + s * 2, b = first + (s + 1) % Segments * 2;
                    triangles.Add(a);
                    triangles.Add(b + 1);
                    triangles.Add(a + 1);
                    triangles.Add(a);
                    triangles.Add(b);
                    triangles.Add(b + 1);
                }
            }

            GridlockPlaces = places;
            GridlockVehicles = vehicles;
            m_Marks.Clear();
            m_Marks.indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m_Marks.SetVertices(vertices);
            m_Marks.SetTriangles(triangles, 0);
            m_Marks.RecalculateBounds();
        }

        /// <summary>Counts every vehicle on a drawn lane at its speed now. Returns how many lanes changed level.</summary>
        static int Look(TrafficSim sim)
        {
            TrafficNetwork network = sim.Network;
            s_Flow.Begin();
            foreach (int id in sim.Active)
            {
                TrafficAgent agent = sim.Agents[id];
                if (agent.Finished || !agent.Spawned || !agent.IsVehicle)
                {
                    continue;
                }

                // In a junction it counts on neither lane; the queue it left behind shows the wait.
                int trav = agent.CurrentStep.Traversable;
                if (network.IsTurnTraversable(trav) || !IsDrawn(network.Lanes[trav].Kind))
                {
                    continue;
                }

                s_Flow.Add(trav, agent.CurrentSpeed, FreeSpeed(sim, agent, trav));
            }

            // Beyond the municipality traffic is summed, not agents: each lane with a flow shows its share of free speed.
            OutsideFlows outside = sim.Outside;
            if (outside.AnyOutside)
            {
                foreach (int lane in outside.CountedLanes)
                {
                    if (outside.IsOutside(lane) && lane < network.Lanes.Count && IsDrawn(network.Lanes[lane].Kind))
                    {
                        s_Flow.Add(lane, outside.ShareOf(lane), 1f);
                    }
                }

                foreach (int lane in outside.BackgroundLanes)
                {
                    if (outside.IsOutside(lane) && outside.CountedOn(lane) == 0 && lane < network.Lanes.Count && IsDrawn(network.Lanes[lane].Kind))
                    {
                        s_Flow.Add(lane, outside.ShareOf(lane), 1f);
                    }
                }
            }

            return s_Flow.End();
        }

        /// <summary>
        /// The speed the vehicle could go on the lane: the limit (lowered by any
        /// water on it), capped by what the vehicle can do, times what the
        /// weather leaves road vehicles; as the simulation works it out, so
        /// rain alone does not paint the streets as jammed.
        /// </summary>
        static float FreeSpeed(TrafficSim sim, TrafficAgent agent, int trav)
        {
            float free = math.min(agent.Profile.MaxSpeed, sim.Network.SpeedLimitOf(trav, agent.Mode));
            if (agent.Mode == TravelMode.Car || agent.Mode == TravelMode.Bus || agent.Mode == TravelMode.Bike)
            {
                free *= sim.WeatherSpeedFactor;
            }

            return math.max(0.5f, free);
        }

        /// <summary>One ribbon per drawn lane, in pieces of at most <see cref="Piece"/> metres; on the ground unless the lane is up on a viaduct.</summary>
        void LayRibbons(TrafficNetwork network)
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            m_Ribbons = new (int, int)[network.Lanes.Count];
            for (int lane = 0; lane < network.Lanes.Count; lane++)
            {
                Lane l = network.Lanes[lane];
                if (!IsDrawn(l.Kind) || l.Path == null || l.Path.PointCount < 2)
                {
                    continue;
                }

                int first = m_Vertices.Count;
                Polyline path = l.Path;
                for (int p = 1; p < path.PointCount; p++)
                {
                    float3 a = path[p - 1], b = path[p];
                    float length = math.distance(a.xz, b.xz);
                    if (length < 0.01f)
                    {
                        continue;
                    }

                    float2 dir = (b.xz - a.xz) / length;
                    var right = new Vector3(dir.y, 0f, -dir.x) * HalfWidth;
                    int pieces = math.clamp((int)math.ceil(length / Piece), 1, 512);
                    for (int s = 0; s < pieces; s++)
                    {
                        Vector3 p0 = OnGround(math.lerp(a, b, s / (float)pieces));
                        Vector3 p1 = OnGround(math.lerp(a, b, (s + 1) / (float)pieces));
                        m_Vertices.Add(p0 - right);
                        m_Vertices.Add(p1 - right);
                        m_Vertices.Add(p1 + right);
                        m_Vertices.Add(p0 + right);
                        for (int k = 0; k < 4; k++)
                        {
                            m_Normals.Add(Vector3.up);
                        }
                    }
                }

                m_Ribbons[lane] = (first, (m_Vertices.Count - first) / 4);
            }

            m_Mesh.Clear();
            m_Mesh.indexFormat = m_Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetNormals(m_Normals);
            m_Mesh.subMeshCount = s_Colours.Length;
            m_Mesh.RecalculateBounds();
        }

        static Vector3 OnGround(float3 p)
        {
            float ground = MapSession.GroundHeight(p.x, p.z);
            float y = p.y - ground > RoadEngineering.ViaductFrom * 0.5f ? p.y : ground;
            return new Vector3(p.x, y + Lift, p.z);
        }

        /// <summary>Puts each lane's quads in the sub-mesh of its level.</summary>
        void Sort()
        {
            foreach (List<int> t in m_Triangles)
            {
                t.Clear();
            }

            int lanes = math.min(m_Ribbons.Length, s_Flow.Lanes);
            for (int lane = 0; lane < lanes; lane++)
            {
                (int first, int quads) = m_Ribbons[lane];
                List<int> t = m_Triangles[(int)s_Flow.LevelOf(lane)];
                for (int q = 0; q < quads; q++)
                {
                    int v = first + q * 4;
                    t.Add(v);
                    t.Add(v + 1);
                    t.Add(v + 2);
                    t.Add(v);
                    t.Add(v + 2);
                    t.Add(v + 3);
                }
            }

            for (int i = 0; i < m_Triangles.Length; i++)
            {
                m_Mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }
        }
    }
}
