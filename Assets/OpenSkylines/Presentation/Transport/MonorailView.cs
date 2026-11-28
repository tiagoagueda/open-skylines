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
    /// Draws the monorails (issue #199): the two beams, the piers and the
    /// stations as simple generated shapes until there are models, and the
    /// trains in the line's colour on the movement clock while the line is
    /// open (they wait where they stopped overnight); astride the beam, or
    /// hanging under it for a suspended line. Reads the simulation only.
    /// </summary>
    public sealed class MonorailView : MonoBehaviour
    {
        const int Batch = 1023;
        const int StationBucket = 0, PierBucket = 1, BeamBucket = 2;

        /// <summary>Depth of a beam under its running surface, metres.</summary>
        const float BeamDepth = 1.5f;

        sealed class LineView
        {
            public MonorailType Type;
            public MonorailRun Run;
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
            m_Mesh = new Mesh { name = "Monorails" };
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.80f, 0.79f, 0.76f)),
                CityMaterials.Lit(new Color(0.66f, 0.66f, 0.64f)),
                CityMaterials.Lit(new Color(0.58f, 0.58f, 0.57f)),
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
            uint version = MonorailEditor.Version(em);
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

            DrawTrains(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Lines.Clear();
            m_Builder.Clear();
            foreach ((Entity e, MonorailLine line) in MonorailEditor.Lines(em))
            {
                MonorailType type = MonorailCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                List<MonorailSupport> supports = MonorailEditor.Supports(em, e);
                AddLine(type, supports);
                int rgb = line.ColourRgb;
                m_Lines.Add(new LineView
                {
                    Type = type,
                    Run = new MonorailRun(type, supports, line.Trains),
                    Colour = new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f),
                });
            }

            m_Builder.ToMesh(m_Mesh);
        }

        static float Heading(MonorailSupport a, MonorailSupport b) => math.atan2(b.X - a.X, b.Z - a.Z);

        void AddLine(MonorailType type, List<MonorailSupport> s)
        {
            float half = type.BeamGaugeM * 0.5f;
            for (int i = 0; i < s.Count; i++)
            {
                MonorailSupport before = s[math.max(0, i - 1)], after = s[math.min(s.Count - 1, i + 1)];
                float yaw = Heading(before, after);
                var at = new float3(s[i].X, s[i].Y, s[i].Z);
                float ground = MapSession.HasMap ? MapSession.GroundHeight(s[i].X, s[i].Z) : 0f;
                if (s[i].Station)
                {
                    // Platforms either side of the beams at the cars' floor, under a roof, on columns.
                    float floor = type.Suspended ? s[i].Y - 4.5f : s[i].Y - 0.6f;
                    float roof = type.Suspended ? s[i].Y + 1.5f : s[i].Y + 4.5f;
                    m_Builder.AddBoxAt(StationBucket, at, floor - 0.8f, yaw, new float3(type.StationWidth, 0.8f, type.StationLength));
                    m_Builder.AddBoxAt(StationBucket, at, roof, yaw, new float3(type.StationWidth + 1f, 0.6f, type.StationLength + 1f));
                    for (int end = -1; end <= 1; end += 2)
                    {
                        float3 along = new float3(math.sin(yaw), 0f, math.cos(yaw)) * (type.StationLength * 0.4f) * end;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float3 across = new float3(math.cos(yaw), 0f, -math.sin(yaw)) * (type.StationWidth * 0.5f - 0.8f) * side;
                            m_Builder.AddBoxAt(StationBucket, at + along + across, ground - 0.5f, yaw, new float3(1f, roof - ground + 0.5f, 1f));
                        }
                    }
                }
                else if (s[i].Pier)
                {
                    if (type.Suspended)
                    {
                        // A portal: two legs and a cross-girder above the beams they hang from.
                        float top = s[i].Y + 1.2f;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float3 across = new float3(math.cos(yaw), 0f, -math.sin(yaw)) * (half + 1.5f) * side;
                            m_Builder.AddBoxAt(PierBucket, at + across, ground - 0.5f, yaw, new float3(0.8f, top - ground + 0.5f, 0.8f));
                        }

                        m_Builder.AddBoxAt(PierBucket, at, s[i].Y + 0.2f, yaw, new float3(type.BeamGaugeM + 4f, 1f, 1f));
                    }
                    else
                    {
                        // A column and a cap carrying both beams.
                        float cap = s[i].Y - BeamDepth - 1f;
                        m_Builder.AddBoxAt(PierBucket, at, ground - 0.5f, yaw, new float3(1.6f, cap - ground + 0.5f, 1.6f));
                        m_Builder.AddBoxAt(PierBucket, at, cap, yaw, new float3(type.BeamGaugeM + 2f, 1f, 1.6f));
                    }
                }

                if (i == 0)
                {
                    continue;
                }

                // The two beams from the point before to this one.
                MonorailSupport a = s[i - 1], b = s[i];
                float2 dir = math.normalizesafe(new float2(b.X - a.X, b.Z - a.Z));
                float3 right = new float3(dir.y, 0f, -dir.x) * half;
                for (int side = -1; side <= 1; side += 2)
                {
                    float3 p0 = new float3(a.X, a.Y, a.Z) + right * side;
                    float3 p1 = new float3(b.X, b.Y, b.Z) + right * side;
                    var down = new float3(0f, BeamDepth * 0.5f, 0f);
                    m_Builder.AddSpan(BeamBucket, p0, p1, 0.45f, false);
                    m_Builder.AddSpan(BeamBucket, p0 - down, p1 - down, BeamDepth * 0.5f, true);
                }
            }
        }

        void DrawTrains(EntityManager em)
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
                // The trains run on the movement clock while the line is open, so they go at their true speed beside the traffic.
                if (line.Type.OpenAt(minute))
                {
                    line.Seconds = now;
                }

                var size = new Vector3(3f, 3.4f, line.Type.TrainLengthM);
                float lift = line.Type.Suspended ? -1.5f - size.y * 0.5f : -1.2f + size.y * 0.5f;
                var material = new RenderParams(CityMaterials.Lit(line.Colour, 0.3f));
                int n = 0;
                for (int t = 0; t < line.Run.Trains; t++)
                {
                    if (!line.Run.TrainAt(t, line.Seconds, out float x, out float y, out float z, out float yaw))
                    {
                        continue;
                    }

                    m_Buffer[n++] = Matrix4x4.TRS(new Vector3(x, y + lift, z), Quaternion.Euler(0f, math.degrees(yaw), 0f), size);
                    if (n == Batch)
                    {
                        GraphicsGuard.RenderMeshInstanced(material, m_Cube, 0, m_Buffer, n);
                        n = 0;
                    }
                }

                if (n > 0)
                {
                    GraphicsGuard.RenderMeshInstanced(material, m_Cube, 0, m_Buffer, n);
                }
            }
        }
    }
}
