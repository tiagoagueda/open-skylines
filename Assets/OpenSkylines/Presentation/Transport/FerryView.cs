using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the ferry lines (issue #215): each line's way over the water as a
    /// thin band in its colour, its piers as pontoons, and its vessels (the
    /// type's model) going pier to pier on the movement clock while the
    /// timetable runs (they wait where they are at night). Until boats are
    /// agents (#214) the vessels' places follow from the clock alone
    /// (<see cref="FerryService.VesselAt"/>). Reads the simulation only.
    /// </summary>
    public sealed class FerryView : MonoBehaviour
    {
        const int PierBucket = 0, RouteBucket = 1;

        sealed class LineView
        {
            public FerryType Type;
            public FerryRoute Route;
            public Timetable Timetable;
            public int Vessels;
            public double Seconds;
        }

        readonly List<LineView> m_Lines = new List<LineView>();
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(2);
        Mesh m_Mesh;
        Material m_Pier, m_Route;
        uint m_Version = uint.MaxValue;
        World m_World;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Ferry lines" };
            m_Pier = CityMaterials.Lit(new Color(0.55f, 0.5f, 0.44f));
            m_Route = CityMaterials.Unlit(new Color(0.25f, 0.55f, 0.95f));
        }

        void OnDestroy() => Destroy(m_Mesh);

        static float WaterY(float x, float z)
        {
            if (!MapSession.HasMap)
            {
                return 0f;
            }

            TerrainMap map = MapSession.Current;
            float surface = map.WaterSurfaceAt(new float2(x, z));
            return float.IsNaN(surface) || map.Definition.IsTidal(surface) ? TideClock.SeaLevelNow(map.Definition) : surface;
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = FerryEditor.Version(em);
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

            if (m_Mesh.subMeshCount > PierBucket && m_Mesh.GetSubMesh(PierBucket).indexCount > 0)
            {
                Graphics.RenderMesh(new RenderParams(m_Pier), m_Mesh, PierBucket, Matrix4x4.identity);
            }

            if (m_Mesh.subMeshCount > RouteBucket && m_Mesh.GetSubMesh(RouteBucket).indexCount > 0)
            {
                var rp = new RenderParams(m_Route) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, RouteBucket, Matrix4x4.identity);
            }

            DrawVessels(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Lines.Clear();
            m_Builder.Clear();
            foreach ((Entity e, FerryLine line) in FerryEditor.Lines(em))
            {
                FerryType type = FerryCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                FerryRoute route = FerryEditor.Route(em, e);
                if (route.Piers < 2)
                {
                    continue;
                }

                for (int i = 1; i < route.Points.Count; i++)
                {
                    (float x, float z) a = route.Points[i - 1], b = route.Points[i];
                    m_Builder.AddSpan(RouteBucket, new float3(a.x, WaterY(a.x, a.z) + 0.4f, a.z), new float3(b.x, WaterY(b.x, b.z) + 0.4f, b.z), 1.5f, false);
                }

                for (int p = 0; p < route.Piers; p++)
                {
                    int at = route.PierPoints[p];
                    (float x, float z) pier = route.Points[at];
                    (float x, float z) next = route.Points[at + 1 < route.Points.Count ? at + 1 : at - 1];
                    float yaw = math.atan2(next.x - pier.x, next.z - pier.z);
                    float2 size = FerryEditor.PierFootprint(type);
                    float ground = MapSession.HasMap ? math.max(MapSession.GroundHeight(pier.x, pier.z), WaterY(pier.x, pier.z)) : 0f;
                    m_Builder.AddBoxAt(PierBucket, new float3(pier.x, 0f, pier.z), ground - 1f, yaw, new float3(size.x, 2f, size.y));
                }

                Timetable timetable = FerryEditor.TimetableOf(em, e, type);
                m_Lines.Add(new LineView
                {
                    Type = type, Route = route, Timetable = timetable, Vessels = FerryService.Vessels(type, route.SectionMetres, timetable),
                });
            }

            m_Builder.ToMesh(m_Mesh);
        }

        void DrawVessels(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            long day = GameCalendar.DayNumber(clock.CalendarMs);
            int minute = (int)((clock.CalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            ServiceDay serviceDay = Timetable.DayOf((int)day);
            double now = clock.Tick / (double)SimConstants.TicksPerSecond;
            foreach (LineView line in m_Lines)
            {
                // The vessels sail on the movement clock while the timetable runs, so they go at their true speed beside the traffic.
                if (line.Timetable.HeadwayAt(serviceDay, minute) > 0)
                {
                    line.Seconds = now;
                }

                for (int v = 0; v < line.Vessels; v++)
                {
                    if (!FerryService.VesselAt(line.Type, line.Route, v, line.Vessels, line.Seconds, out float x, out float z, out float yaw))
                    {
                        continue;
                    }

                    AssetModels.Draw(line.Type.AssetId, new Vector3(x, WaterY(x, z), z), math.degrees(yaw));
                }
            }
        }
    }
}
