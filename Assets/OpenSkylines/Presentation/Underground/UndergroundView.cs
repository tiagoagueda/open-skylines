using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Presentation.Traffic;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Underground
{
    /// <summary>
    /// The city below ground. U cycles the normal view, x-ray (everything below
    /// ground drawn through the ground) and a depth slice (the ground cut away
    /// down to a depth, what lies above it hidden); I and K move the slice up
    /// and down. Everything is drawn at true scale from <see cref="UndergroundIndex"/>,
    /// coloured by what it is; station boxes open, with their platforms
    /// inside, and the trains below ground as they run (#16). Display only:
    /// it never changes the city.
    /// </summary>
    public sealed class UndergroundView : MonoBehaviour
    {
        public static UndergroundViewMode Mode { get; private set; }

        /// <summary>Depth of the slice, metres below the surface.</summary>
        public static float SliceDepth { get; private set; } = 6f;

        /// <summary>Raised when the mode or the slice changes.</summary>
        public static event Action Changed;

        /// <summary>What is under the cursor, already translated, or null.</summary>
        public static string Hovered { get; private set; }

        /// <summary>How many volumes of each kind were drawn last time, for the hint and the console.</summary>
        public static readonly int[] Shown = new int[(int)UndergroundKind.Gallery + 1];

        public static void SetMode(UndergroundViewMode mode)
        {
            if (Mode == mode) return;
            Mode = mode;
            Changed?.Invoke();
        }

        /// <summary>Moves the slice a step down (direction &gt; 0) or up; turns the slice on.</summary>
        public static void StepSlice(int direction)
        {
            SliceDepth = UndergroundSlice.Step(SliceDepth, direction);
            Mode = UndergroundViewMode.Slice;
            Changed?.Invoke();
        }

        public static void SetSlice(float depth)
        {
            SliceDepth = Mathf.Clamp(depth, 0f, UndergroundSlice.Steps[UndergroundSlice.Steps.Length - 1]);
            Mode = UndergroundViewMode.Slice;
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Mode = UndergroundViewMode.Off;
            SliceDepth = 6f;
            Changed = null;
            Hovered = null;
            Array.Clear(Shown, 0, Shown.Length);
            TerrainRenderer.CutDepth = 0f;
            TerrainRenderer.CutMaterial = null;
        }

        // Colour buckets: utility kinds, then the other kinds of works.
        const int Water = 0, Power = 1, Sewage = 2, Heating = 3, Fibre = 4, Gas = 5, OtherLine = 6;
        const int Foundation = 7, CarPark = 8, Tunnel = 9, Station = 10, Gallery = 11, Platform = 12, Train = 13, Buckets = 14;

        static readonly Color[] s_Colours =
        {
            new Color(0.20f, 0.55f, 0.95f),   // water: blue
            new Color(0.98f, 0.80f, 0.15f),   // power: yellow
            new Color(0.55f, 0.38f, 0.20f),   // sewage: brown
            new Color(0.90f, 0.30f, 0.25f),   // district heating: red
            new Color(0.70f, 0.45f, 0.90f),   // fibre: violet
            new Color(0.98f, 0.55f, 0.10f),   // gas: orange
            new Color(0.75f, 0.75f, 0.75f),
            new Color(0.62f, 0.60f, 0.56f),   // foundations: concrete
            new Color(0.25f, 0.70f, 0.65f),   // car parks: teal
            new Color(0.85f, 0.85f, 0.80f),   // tunnels: pale
            new Color(0.95f, 0.45f, 0.65f),   // stations: pink
            new Color(0.45f, 0.80f, 0.35f),   // utility galleries: green
            new Color(0.92f, 0.88f, 0.70f),   // platforms: light stone
            new Color(0.15f, 0.70f, 0.95f),   // trains below ground: cyan
        };

        // Ground colours of the cut: soil, soft rock, hard rock.
        static readonly Color[] s_Ground =
        {
            new Color(0.47f, 0.35f, 0.24f),
            new Color(0.72f, 0.64f, 0.48f),
            new Color(0.50f, 0.50f, 0.52f),
        };

        Material[] m_Materials;
        Material m_Cut;
        Mesh m_Mesh;
        readonly List<UndergroundVolume> m_Volumes = new List<UndergroundVolume>();
        readonly List<UndergroundVolume> m_Platforms = new List<UndergroundVolume>();
        readonly List<Matrix4x4> m_TrainCars = new List<Matrix4x4>();
        Mesh m_Cube;
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = new List<int>[Buckets];
        float m_NextRebuild;
        bool m_Dirty = true;

        void Awake()
        {
            Shader shader = Resources.Load<Shader>("Shaders/Underground");
            m_Materials = new Material[Buckets];
            for (int i = 0; i < Buckets; i++)
            {
                m_Materials[i] = new Material(shader) { name = "Underground " + i };
                m_Materials[i].SetColor("_BaseColor", s_Colours[i]);
                m_Triangles[i] = new List<int>();
            }

            m_Cut = new Material(Resources.Load<Shader>("Shaders/GroundCut")) { name = "Ground cut" };
            m_Mesh = new Mesh { name = "Underground" };
            m_Mesh.MarkDynamic();
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        void OnEnable() => Changed += MarkDirty;

        void OnDisable()
        {
            Changed -= MarkDirty;
            TerrainRenderer.CutDepth = 0f;
            TerrainRenderer.CutMaterial = null;
        }

        void MarkDirty() => m_Dirty = true;

        void OnDestroy()
        {
            foreach (Material m in m_Materials) Destroy(m);
            Destroy(m_Cut);
            Destroy(m_Mesh);
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (ToolCoordinator.PlainKeys(keyboard))
            {
                if (keyboard.uKey.wasPressedThisFrame) SetMode(UndergroundSlice.Next(Mode));
                if (Mode != UndergroundViewMode.Off && keyboard.kKey.wasPressedThisFrame) StepSlice(1);
                if (Mode != UndergroundViewMode.Off && keyboard.iKey.wasPressedThisFrame) StepSlice(-1);
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (Mode == UndergroundViewMode.Off || world == null || !world.IsCreated || !MapSession.HasMap)
            {
                TerrainRenderer.CutDepth = 0f;
                TerrainRenderer.CutMaterial = null;
                Hovered = null;
                return;
            }

            bool slice = Mode == UndergroundViewMode.Slice && SliceDepth > 0f;
            TerrainRenderer.CutDepth = slice ? SliceDepth : 0f;
            TerrainRenderer.CutMaterial = slice ? m_Cut : null;
            if (slice)
            {
                UpdateCutColour();
            }

            // The city changes under the view; a few rebuilds a second are plenty.
            if (m_Dirty || Time.unscaledTime >= m_NextRebuild)
            {
                Rebuild(world.EntityManager);
                m_Dirty = false;
                m_NextRebuild = Time.unscaledTime + 0.5f;
            }

            UpdateHover();
            Draw();
            DrawTrains(world);
        }

        /// <summary>The cut takes the colour of the ground at the slice depth below the view's centre.</summary>
        void UpdateCutColour()
        {
            Camera camera = Camera.main;
            Vector3 at = camera != null ? camera.transform.position + camera.transform.forward * 200f : Vector3.zero;
            IGroundModel ground = GroundModel.Current;
            Color colour = s_Ground[(int)ground.DigClassAt(at.x, at.z, SliceDepth)];
            if (Core.Geology.MapGeology.Current != null)
            {
                // The map's geology: the colour of the layer the cut is in.
                Core.Geology.GroundColumn column = Core.Geology.MapGeology.Current.ColumnAt(at.x, at.z);
                int rgb = Core.Geology.GroundMaterials.Props(column.MaterialAtDepth(SliceDepth)).Rgb;
                if (rgb != 0)
                {
                    colour = new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
                }
            }

            m_Cut.SetColor("_BaseColor", colour);
            float surface = MapSession.GroundHeight(at.x, at.z);
            m_Cut.SetFloat("_WaterTable", surface - ground.WaterTableDepth(at.x, at.z));
        }

        void Rebuild(EntityManager em)
        {
            UndergroundIndex.Collect(em, m_Volumes);
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> t in m_Triangles) t.Clear();
            Array.Clear(Shown, 0, Shown.Length);

            foreach (UndergroundVolume v in m_Volumes)
            {
                Vector3 mid = (ToUnity(v.A) + ToUnity(v.B)) * 0.5f;
                float surface = MapSession.GroundHeight(mid.x, mid.z);
                if (!UndergroundSlice.Shown(v, Mode, SliceDepth, surface))
                {
                    continue;
                }

                Shown[(int)v.Kind]++;
                if (v.Kind == UndergroundKind.Station && v.Owner.Detail == UndergroundStations.BoxDetail)
                {
                    // A station box is drawn open, so its platforms and trains show inside it.
                    AddShell(Bucket(v), v);
                }
                else
                {
                    AddBox(Bucket(v), v);
                }
            }

            m_Platforms.Clear();
            UndergroundStationEditor.AddPlatformVolumes(em, m_Platforms);
            foreach (UndergroundVolume v in m_Platforms)
            {
                Vector3 mid = (ToUnity(v.A) + ToUnity(v.B)) * 0.5f;
                if (UndergroundSlice.Shown(v, Mode, SliceDepth, MapSession.GroundHeight(mid.x, mid.z)))
                {
                    AddBox(Platform, v);
                }
            }

            m_Mesh.Clear();
            m_Mesh.indexFormat = m_Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetNormals(m_Normals);
            m_Mesh.subMeshCount = Buckets;
            for (int i = 0; i < Buckets; i++)
            {
                m_Mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            m_Mesh.RecalculateBounds();
        }

        void Draw()
        {
            for (int i = 0; i < Buckets; i++)
            {
                if (m_Triangles[i].Count == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = gameObject.layer };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        static int Bucket(in UndergroundVolume v) => v.Kind switch
        {
            UndergroundKind.UtilityLine => (UtilityKind)(v.Owner.Detail - 1) switch
            {
                UtilityKind.Water => Water,
                UtilityKind.Power => Power,
                UtilityKind.Sewage => Sewage,
                UtilityKind.Heating => Heating,
                UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax => Fibre,
                UtilityKind.Gas => Gas,
                _ => OtherLine,
            },
            UndergroundKind.Foundation => Foundation,
            UndergroundKind.CarPark => CarPark,
            UndergroundKind.Tunnel => Tunnel,
            UndergroundKind.Gallery => Gallery,
            _ => Station,
        };

        static Vector3 ToUnity(System.Numerics.Vector3 v) => new Vector3(v.X, v.Y, v.Z);

        /// <summary>The axes of a volume: along its axis, across it and up, each scaled to its half size.</summary>
        static void Axes(in UndergroundVolume v, out Vector3 centre, out Vector3 along, out Vector3 across, out Vector3 up)
        {
            Vector3 a = ToUnity(v.A), b = ToUnity(v.B);
            centre = (a + b) * 0.5f;
            Vector3 flat = new Vector3(b.x - a.x, 0f, b.z - a.z);
            Vector3 dir = flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector3.forward;
            along = (b - a) * 0.5f;
            if (along.sqrMagnitude < 1e-6f) along = dir * 0.01f;
            across = new Vector3(dir.z, 0f, -dir.x) * v.HalfWidth;
            up = new Vector3(0f, v.HalfHeight, 0f);
        }

        void AddBox(int bucket, in UndergroundVolume v)
        {
            Axes(v, out Vector3 c, out Vector3 l, out Vector3 r, out Vector3 u);
            Vector3 n = Vector3.Cross(Vector3.up, r).normalized;     // along, level
            Face(bucket, c + u, r, l, Vector3.up);                    // top
            Face(bucket, c - u, l, r, Vector3.down);                  // bottom
            Face(bucket, c + r, l, u, r.normalized);                  // right side
            Face(bucket, c - r, u, l, -r.normalized);                 // left side
            Face(bucket, c + l, u, r, n);                             // far end
            Face(bucket, c - l, r, u, -n);                            // near end
        }

        /// <summary>A box without its roof, its walls seen from both sides: a station box with what is inside it showing.</summary>
        void AddShell(int bucket, in UndergroundVolume v)
        {
            Axes(v, out Vector3 c, out Vector3 l, out Vector3 r, out Vector3 u);
            Vector3 n = Vector3.Cross(Vector3.up, r).normalized;
            Face(bucket, c - u, l, r, Vector3.up);                    // floor, seen from above
            Face(bucket, c - u, l, r, Vector3.down);
            foreach (float sign in new[] { 1f, -1f })
            {
                Face(bucket, c + r * sign, l, u, r.normalized);
                Face(bucket, c + r * sign, l, u, -r.normalized);
                Face(bucket, c + l * sign, u, r, n);
                Face(bucket, c + l * sign, u, r, -n);
            }
        }

        /// <summary>Breadth and height of a train car drawn below ground, metres.</summary>
        const float CarWidth = 2.8f, CarHeight = 3.6f;

        /// <summary>
        /// The trains below ground, car by car, where they run and where they
        /// stand at a station: as boxes in the trains' colour, every frame (they move).
        /// </summary>
        void DrawTrains(World world)
        {
            m_TrainCars.Clear();
            TrafficSim sim = world.GetExistingSystemManaged<TrafficSystem>()?.Sim;
            if (sim == null || m_Cube == null)
            {
                return;
            }

            foreach (int id in sim.Active)
            {
                TrafficAgent agent = sim.Agents[id];
                if (agent.Finished || agent.Mode != TravelMode.Train || agent.Profile == null)
                {
                    continue;
                }

                int cars = Mathf.Max(1, agent.Profile.Cars);
                float car = agent.Profile.Length / cars;
                for (int k = 0; k < cars; k++)
                {
                    sim.GetPoseBehind(agent, k * car, out float3 at, out float3 dir);
                    AddCar(at, dir, car);
                }
            }

            BusService buses = world.GetExistingSystemManaged<TransportSystem>()?.Buses;
            if (buses != null)
            {
                IReadOnlyList<Lane> lanes = sim.Network.Lanes;
                foreach (BusService.Line line in buses.Lines)
                {
                    if (line.Travel != TravelMode.Train || line.Profile == null)
                    {
                        continue;
                    }

                    // Standing at a station (not an agent while it dwells), as the traffic presenter draws it.
                    foreach (BusService.Run run in line.Runs)
                    {
                        if (run.Agent >= 0 || (run.At < 0 && !run.ShortLeg) || run.Lane < 0 || run.Lane >= lanes.Count || sim.Tick >= run.ReadyTick || line.IsAway(run))
                        {
                            continue;
                        }

                        Polyline path = lanes[run.Lane].Path;
                        float d = Mathf.Clamp(run.Distance - buses.StandBack(line, run), 0f, path.Length);
                        int cars = Mathf.Max(1, line.Profile.Cars);
                        float car = line.Profile.Length / cars;
                        for (int k = 0; k < cars; k++)
                        {
                            float b = Mathf.Clamp(d - k * car, 0f, path.Length);
                            AddCar(path.PointAt(b), path.DirectionAt(b), car);
                        }
                    }
                }
            }

            Material material = m_Materials[Train];
            var rp = new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = gameObject.layer };
            foreach (Matrix4x4 m in m_TrainCars)
            {
                Graphics.RenderMesh(rp, m_Cube, 0, m);
            }
        }

        /// <summary>A car whose front is at <paramref name="front"/>, when it is below ground (and below the slice).</summary>
        void AddCar(float3 front, float3 direction, float length)
        {
            float surface = MapSession.GroundHeight(front.x, front.z);
            if (surface - front.y <= TrafficPresenter.BelowGroundFrom || (Mode == UndergroundViewMode.Slice && front.y >= surface - SliceDepth))
            {
                return;
            }

            var f = new Vector3(direction.x, 0f, direction.z);
            f = f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward;
            Vector3 centre = (Vector3)front - f * (length * 0.5f) + Vector3.up * (CarHeight * 0.5f);
            m_TrainCars.Add(Matrix4x4.TRS(centre, Quaternion.LookRotation(f), new Vector3(CarWidth, CarHeight, Mathf.Max(1f, length - 0.6f))));
        }

        /// <summary>A rectangle centred on c spanning ±a and ±b, facing <paramref name="normal"/>.</summary>
        void Face(int bucket, Vector3 c, Vector3 a, Vector3 b, Vector3 normal)
        {
            // Unity draws clockwise faces: (v1 - v0) x (v2 - v0) = 4 (b x a) must face the normal.
            if (Vector3.Dot(Vector3.Cross(a, b), normal) > 0f)
            {
                (a, b) = (b, a);
            }

            int i = m_Vertices.Count;
            m_Vertices.Add(c - a - b);
            m_Vertices.Add(c - a + b);
            m_Vertices.Add(c + a + b);
            m_Vertices.Add(c + a - b);
            for (int k = 0; k < 4; k++) m_Normals.Add(normal);
            List<int> t = m_Triangles[bucket];
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
            t.Add(i); t.Add(i + 2); t.Add(i + 3);
        }

        /// <summary>Names what is under the cursor: the nearest volume the pointer's ray goes through.</summary>
        void UpdateHover()
        {
            Hovered = null;
            Camera camera = Camera.main;
            Mouse mouse = Mouse.current;
            if (camera == null || mouse == null)
            {
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(pointer))
            {
                return;
            }

            Ray ray = camera.ScreenPointToRay(pointer);
            float best = float.MaxValue;
            UndergroundVolume? hit = null;
            foreach (UndergroundVolume v in m_Volumes)
            {
                Vector3 mid = (ToUnity(v.A) + ToUnity(v.B)) * 0.5f;
                if (!UndergroundSlice.Shown(v, Mode, SliceDepth, MapSession.GroundHeight(mid.x, mid.z)))
                {
                    continue;
                }

                if (RayHits(ray, v, out float distance) && distance < best)
                {
                    best = distance;
                    hit = v;
                }
            }

            if (hit.HasValue)
            {
                Hovered = Describe(hit.Value);
            }
        }

        /// <summary>Slab test of a ray against a volume's box.</summary>
        static bool RayHits(Ray ray, in UndergroundVolume v, out float distance)
        {
            Axes(v, out Vector3 c, out Vector3 l, out Vector3 r, out Vector3 u);
            distance = 0f;
            float near = 0f, far = float.MaxValue;
            Vector3 d = c - ray.origin;
            foreach (Vector3 axis in new[] { l, r, u })
            {
                float half = axis.magnitude;
                if (half < 1e-5f) continue;
                Vector3 n = axis / half;
                float e = Vector3.Dot(n, d), f = Vector3.Dot(n, ray.direction);
                if (Mathf.Abs(f) > 1e-6f)
                {
                    float t1 = (e + half) / f, t2 = (e - half) / f;
                    if (t1 > t2) (t1, t2) = (t2, t1);
                    near = Mathf.Max(near, t1);
                    far = Mathf.Min(far, t2);
                    if (near > far) return false;
                }
                else if (-e - half > 0f || -e + half < 0f)
                {
                    return false;
                }
            }

            distance = near;
            return true;
        }

        /// <summary>What a volume is and how deep it lies, translated.</summary>
        public static string Describe(in UndergroundVolume v)
        {
            Vector3 mid = (ToUnity(v.A) + ToUnity(v.B)) * 0.5f;
            float surface = MapSession.GroundHeight(mid.x, mid.z);
            string what = v.Kind switch
            {
                UndergroundKind.UtilityLine => (UtilityKind)(v.Owner.Detail - 1) switch
                {
                    UtilityKind.Water => Translations.T("Water main"),
                    UtilityKind.Power => Translations.T("Power cable"),
                    UtilityKind.Sewage => Translations.T("Sewer"),
                    UtilityKind.Heating => Translations.T("District heating pipe"),
                    UtilityKind.Fibre => Translations.T("Fibre duct"),
                    UtilityKind.Copper => Translations.T("Telephone cable"),
                    UtilityKind.Coax => Translations.T("Cable television cable"),
                    UtilityKind.Gas => Translations.T("Gas main"),
                    _ => Translations.T("Utility line"),
                },
                UndergroundKind.Foundation => Translations.T("Basement and foundations"),
                UndergroundKind.CarPark => Translations.T("Underground car park"),
                UndergroundKind.Tunnel => TunnelWorks.IsWork(v.Owner.Detail, out TunnelWorkKind work) ? Translations.T(TunnelWorks.Name(work)) : Translations.T("Road tunnel"),
                UndergroundKind.Gallery => Translations.T("Utility gallery"),
                _ => Translations.T("Station"),
            };

            float top = Mathf.Max(0f, surface - v.Top), bottom = Mathf.Max(0f, surface - v.Bottom);
            DigClass ground = GroundModel.Current.DigClassAt(mid.x, mid.z, (top + bottom) * 0.5f);
            return Translations.T("{0}, {1} to {2} below ground, in {3}.", what, DisplayUnits.Length(top), DisplayUnits.Length(bottom),
                Translations.T(GroundModel.Name(ground)).ToLowerInvariant());
        }

        /// <summary>One line for the HUD: the mode, the slice and the keys.</summary>
        public static string Hint()
        {
            string line = Mode == UndergroundViewMode.Slice
                ? Translations.T("Ground cut away to {0} below the surface. I and K move the cut, U changes the view.", DisplayUnits.Length(SliceDepth))
                : Translations.T("Seeing through the ground. K cuts it away, U changes the view.");
            return Hovered != null ? Hovered + "\n" + line : line;
        }
    }
}
