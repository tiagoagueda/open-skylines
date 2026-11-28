using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the cable cars (issue #196): stations, towers and the two ropes
    /// as simple generated shapes until there are models, and the cabins in
    /// the line's colour going round on the movement clock while the line is
    /// open (they wait where they stopped overnight). Reads the simulation only.
    /// </summary>
    public sealed class RopewayView : MonoBehaviour
    {
        const int Batch = 1023;
        const int StationBucket = 0, TowerBucket = 1, RopeBucket = 2;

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
        Mesh m_Mesh, m_Cube;
        Material[] m_Materials;
        uint m_Version = uint.MaxValue;
        World m_World;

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
            if (version != m_Version || world != m_World)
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

            DrawCabins(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Lines.Clear();
            m_Builder.Clear();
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

        void AddLine(RopewayType type, List<RopewaySupport> s)
        {
            float half = type.RopeGauge * 0.5f;
            for (int i = 0; i < s.Count; i++)
            {
                RopewaySupport before = s[math.max(0, i - 1)], after = s[math.min(s.Count - 1, i + 1)];
                float yaw = Heading(before, after);
                var at = new float3(s[i].X, s[i].Y, s[i].Z);
                if (s[i].Station)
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
                else
                {
                    float ground = MapSession.HasMap ? MapSession.GroundHeight(s[i].X, s[i].Z) : 0f;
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
                if (line.Type.HeadwayAt(minute) > 0)
                {
                    line.Seconds = now;
                }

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
        }
    }
}
