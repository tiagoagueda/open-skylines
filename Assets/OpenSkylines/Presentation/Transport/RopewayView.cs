using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the cable cars (issue #196): stations, towers and cabins with
    /// the models their type names (<see cref="RopewayType.StationAsset"/>,
    /// <see cref="RopewayType.TowerAsset"/>, <see cref="RopewayType.CabinAsset"/>;
    /// core.europe-transit's), the two ropes as generated spans, and simple
    /// shapes for a type without models or while they load. The cabins go
    /// round on the movement clock while the line is open (they wait where
    /// they stopped overnight). Reads the simulation only.
    /// </summary>
    public sealed class RopewayView : MonoBehaviour
    {
        const int Batch = 1023;
        const int StationBucket = 0, TowerBucket = 1, RopeBucket = 2;

        // The models are built for their type's figures (Tools/assets/transit_lines.py):
        // a station's rope station_rope_height above its floor on its
        // station_length by station_width, a tower's rope tower_height above
        // the foot of its mast. Each is drawn with its rope at the line's,
        // a station on a plinth and a tower's mast carried on down where
        // the ground is lower (a lower tower stands into the ground).

        /// <summary>The square section of a tower model's mast, metres, to carry on down to the ground; 1.2 m for a model not listed.</summary>
        static readonly Dictionary<string, float> s_TowerMasts = new Dictionary<string, float>
        {
            ["core.europe-transit/ropeway-tower"] = 1.2f,
            ["core.europe-transit/tricable-tower"] = 2.4f,
        };

        static float MastOf(string towerAsset) => towerAsset != null && s_TowerMasts.TryGetValue(towerAsset, out float m) ? m : 1.2f;

        sealed class LineView
        {
            public RopewayType Type;
            public RopewayRun Run;
            public Color Colour;
            public double Seconds;
        }

        readonly List<LineView> m_Lines = new List<LineView>();
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(3);
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];
        readonly List<(uint key, Matrix4x4 world)> m_Models = new List<(uint, Matrix4x4)>();
        readonly LiveryModels m_Cabins = new LiveryModels();
        Mesh m_Mesh, m_Cube;
        Material[] m_Materials;
        uint m_Version = uint.MaxValue;
        World m_World;

        // A model was still loading when the shapes were built: build them again once it has.
        bool m_Waiting;
        int m_ModelsVersion = -1;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Cable cars" };
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.78f, 0.77f, 0.74f)),
                CityMaterials.Lit(new Color(0.45f, 0.48f, 0.52f), 0.4f),
                CityMaterials.Lit(new Color(0.12f, 0.12f, 0.13f)),
            };
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = RopewayEditor.Version(em);
            if (version != m_Version || world != m_World || (m_Waiting && AssetModels.Version != m_ModelsVersion))
            {
                m_Version = version;
                m_World = world;
                Rebuild(em);
            }

            if (m_Lines.Count == 0)
            {
                return;
            }

            for (int i = 0; i < m_Builder.Buckets; i++)
            {
                if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
                }
            }

            foreach ((uint key, Matrix4x4 at) in m_Models)
            {
                AssetModels.Draw(key, at);
            }

            DrawCabins(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Lines.Clear();
            m_Builder.Clear();
            m_Models.Clear();
            m_Waiting = false;
            m_ModelsVersion = AssetModels.Version;
            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                RopewayType type = RopewayCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                List<RopewaySupport> supports = RopewayEditor.Supports(em, e);
                AddLine(type, supports);
                int rgb = line.ColourRgb;
                m_Lines.Add(new LineView
                {
                    Type = type,
                    Run = new RopewayRun(type, supports),
                    Colour = new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f),
                });
            }

            m_Builder.ToMesh(m_Mesh);
        }

        static float Heading(RopewaySupport a, RopewaySupport b) => math.atan2(b.X - a.X, b.Z - a.Z);

        /// <summary>The key of a model by its full id, 0 when there is none.</summary>
        static uint KeyOf(string fullId) => string.IsNullOrEmpty(fullId) ? 0u : AssetCatalog.Current?.Find(fullId)?.Key ?? 0u;

        /// <summary>True when the model can be drawn now; notes one still loading, to build again when it is.</summary>
        bool Ready(uint key)
        {
            if (key == 0) return false;
            if (AssetModels.TryGet(key, out _)) return true;
            m_Waiting = true;
            return false;
        }

        static Matrix4x4 Place(float3 at, float y, float yaw) =>
            Matrix4x4.TRS(new Vector3(at.x, y, at.z), Quaternion.Euler(0f, math.degrees(yaw), 0f), Vector3.one);

        void AddLine(RopewayType type, List<RopewaySupport> s)
        {
            float half = type.RopeGauge * 0.5f;
            uint stationKey = KeyOf(type.StationAsset), towerKey = KeyOf(type.TowerAsset);
            for (int i = 0; i < s.Count; i++)
            {
                RopewaySupport before = s[math.max(0, i - 1)], after = s[math.min(s.Count - 1, i + 1)];
                float yaw = Heading(before, after);
                var at = new float3(s[i].X, s[i].Y, s[i].Z);
                float ground = MapSession.HasMap ? MapSession.GroundHeight(s[i].X, s[i].Z) : 0f;
                if (s[i].Station && Ready(stationKey))
                {
                    // The model, its rope at the line's; a terminus faces the line, its bullwheel (at the model's -Z end) away from it.
                    float floor = s[i].Y - type.StationRopeHeight;
                    float turn = i == s.Count - 1 && i > 0 ? yaw + math.PI : yaw;
                    m_Models.Add((stationKey, Place(at, floor, turn)));
                    if (ground < floor - 0.05f)
                    {
                        m_Builder.AddBoxAt(StationBucket, at, ground - 0.5f, turn, new float3(type.StationWidth, floor - ground + 0.55f, type.StationLength));
                    }
                }
                else if (s[i].Station)
                {
                    // A hall open at the ends, under a roof a little above the rope.
                    float floor = s[i].Y - type.StationRopeHeight;
                    m_Builder.AddBoxAt(StationBucket, at, floor - 1f, yaw, new float3(type.StationWidth, 1.4f, type.StationLength));
                    m_Builder.AddBoxAt(StationBucket, at, s[i].Y + 2.5f, yaw, new float3(type.StationWidth + 1f, 0.8f, type.StationLength + 1f));
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float3 across = new float3(math.cos(yaw), 0f, -math.sin(yaw)) * (type.StationWidth * 0.5f - 0.6f) * side;
                        m_Builder.AddBoxAt(StationBucket, at + across, floor, yaw, new float3(1.2f, type.StationRopeHeight + 2.5f, type.StationLength * 0.8f));
                    }
                }
                else if (Ready(towerKey))
                {
                    // The model, its sheaves under the rope; its mast carried on down to a footing on the ground.
                    float foot = s[i].Y - type.TowerHeight, mast = MastOf(type.TowerAsset);
                    m_Models.Add((towerKey, Place(at, foot, yaw)));
                    if (ground < foot)
                    {
                        m_Builder.AddBoxAt(TowerBucket, at, ground - 0.5f, yaw, new float3(mast, foot - ground + 0.55f, mast));
                    }

                    m_Builder.AddBoxAt(TowerBucket, at, ground - 0.5f, yaw, new float3(mast + 1.4f, 0.9f, mast + 1.4f));
                }
                else
                {
                    float width = math.clamp((s[i].Y - ground) * 0.05f, 1.2f, 4f);
                    m_Builder.AddBoxAt(TowerBucket, at, ground - 0.5f, yaw, new float3(width, s[i].Y - ground + 0.5f, width));
                    m_Builder.AddBoxAt(TowerBucket, at, s[i].Y - 0.4f, yaw, new float3(type.RopeGauge + 1.5f, 0.8f, 1.2f));
                }

                if (i == 0)
                {
                    continue;
                }

                // The two ropes, sagging between supports.
                RopewaySupport a = s[i - 1], b = s[i];
                float2 dir = math.normalizesafe(new float2(b.X - a.X, b.Z - a.Z));
                float3 right = new float3(dir.y, 0f, -dir.x) * half;
                float span = math.distance(new float2(a.X, a.Z), new float2(b.X, b.Z));
                float sag = type.SagRatio * span;
                const int pieces = 8;
                for (int side = -1; side <= 1; side += 2)
                {
                    float3 p0 = new float3(a.X, a.Y, a.Z) + right * side;
                    float3 p1 = new float3(b.X, b.Y, b.Z) + right * side;
                    float3 previous = p0;
                    for (int k = 1; k <= pieces; k++)
                    {
                        float t = k / (float)pieces;
                        float3 p = math.lerp(p0, p1, t) - new float3(0f, 4f * sag * t * (1f - t), 0f);
                        m_Builder.AddSpan(RopeBucket, previous, p, 0.12f, true);
                        previous = p;
                    }
                }
            }
        }

        void DrawCabins(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            long day = GameCalendar.DayNumber(clock.CalendarMs);
            int minute = (int)((clock.CalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            double now = clock.Tick / (double)SimConstants.TicksPerSecond;
            foreach (LineView line in m_Lines)
            {
                // The rope runs on the movement clock while the line is open, so cabins go at their true speed beside the traffic.
                // A lift stopped for the wind, or a ski lift shut without snow (#426), stands still.
                if (line.Type.HeadwayAt(minute) > 0 && (!line.Type.IsSkiLift && line.Type.WindHoldMs <= 0f
                        || RopewaySystem.StatusNow(em, line.Type) == RopewayStatus.Open))
                {
                    line.Seconds = now;
                }

                // The cabin model hangs from its grip on the rope, travelling along its +Z, its livery in the line's colour; drawn instanced.
                uint cabin = KeyOf(line.Type.CabinAsset);
                if (cabin != 0 && AssetModels.TryGet(cabin, out AssetModel cabinModel))
                {
                    Material livery = CityMaterials.Lit(line.Colour, 0.3f);
                    for (int c = 0; c < line.Run.Cabins; c++)
                    {
                        if (line.Run.CabinAt(c, line.Seconds, out float x, out float y, out float z, out float yaw))
                        {
                            m_Cabins.Add(cabinModel, Matrix4x4.TRS(new Vector3(x, y, z), Quaternion.Euler(0f, math.degrees(yaw), 0f), Vector3.one), livery);
                        }
                    }

                    continue;
                }

                // Until it has loaded, or for a type without one: a box in the line's colour.
                float scale = line.Type.CabinSeats > 12 ? 1.6f : 1f;
                var size = new Vector3(2.2f, 2.4f, 2.4f) * scale;
                int n = 0;
                for (int c = 0; c < line.Run.Cabins; c++)
                {
                    if (!line.Run.CabinAt(c, line.Seconds, out float x, out float y, out float z, out float yaw))
                    {
                        continue;
                    }

                    m_Buffer[n++] = Matrix4x4.TRS(new Vector3(x, y - 2.2f * scale - size.y * 0.5f, z), Quaternion.Euler(0f, math.degrees(yaw), 0f), size);
                    if (n == Batch)
                    {
                        GraphicsGuard.RenderMeshInstanced(new RenderParams(CityMaterials.Lit(line.Colour, 0.3f)), m_Cube, 0, m_Buffer, n);
                        n = 0;
                    }
                }

                if (n > 0)
                {
                    GraphicsGuard.RenderMeshInstanced(new RenderParams(CityMaterials.Lit(line.Colour, 0.3f)), m_Cube, 0, m_Buffer, n);
                }
            }

            m_Cabins.Flush();
        }
    }

    /// <summary>
    /// Draws instances of a cabin or car model with its livery (the material
    /// named <see cref="LiveryMaterial"/> in the model) in a line's colour,
    /// which <c>AssetModels.Draw</c> cannot: every part of the loaded model
    /// queued by mesh, submesh and material (the line's colour taking the
    /// livery's place) and drawn GPU-instanced in batches by
    /// <see cref="Flush"/>, once a frame. The models' parts do not move.
    /// </summary>
    public sealed class LiveryModels
    {
        public const string LiveryMaterial = "line_livery";
        const int Batch = 1023;

        readonly Dictionary<(Mesh mesh, int subMesh, Material material), List<Matrix4x4>> m_Queue = new Dictionary<(Mesh, int, Material), List<Matrix4x4>>();
        readonly Dictionary<Material, bool> m_IsLivery = new Dictionary<Material, bool>();

        bool IsLivery(Material material)
        {
            if (!m_IsLivery.TryGetValue(material, out bool livery))
            {
                livery = material.name.StartsWith(LiveryMaterial, System.StringComparison.Ordinal);
                m_IsLivery[material] = livery;
            }

            return livery;
        }

        /// <summary>Queues one instance of <paramref name="model"/> at <paramref name="world"/>, its livery drawn with <paramref name="livery"/>.</summary>
        public void Add(AssetModel model, in Matrix4x4 world, Material livery)
        {
            IReadOnlyList<AssetModel.Part> parts = model.Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                AssetModel.Part part = parts[i];
                if (part.Mesh == null || part.Material == null) continue;
                Material material = IsLivery(part.Material) ? livery : part.Material;
                var key = (part.Mesh, part.SubMesh, material);
                if (!m_Queue.TryGetValue(key, out List<Matrix4x4> list)) m_Queue[key] = list = new List<Matrix4x4>();
                list.Add(world * part.Local);
            }
        }

        /// <summary>Draws everything queued since the last call.</summary>
        public void Flush()
        {
            foreach (KeyValuePair<(Mesh mesh, int subMesh, Material material), List<Matrix4x4>> pair in m_Queue)
            {
                List<Matrix4x4> matrices = pair.Value;
                if (matrices.Count == 0) continue;
                var rp = new RenderParams(pair.Key.material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
                for (int start = 0; start < matrices.Count; start += Batch)
                {
                    int count = Mathf.Min(Batch, matrices.Count - start);
                    rp.worldBounds = InstanceBounds.Of(pair.Key.mesh, matrices, start, count);
                    GraphicsGuard.RenderMeshInstanced(rp, pair.Key.mesh, pair.Key.subMesh, matrices, count, start);
                }

                matrices.Clear();
            }
        }
    }
}
