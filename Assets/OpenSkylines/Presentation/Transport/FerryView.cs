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
    /// thin band in its colour, its piers (core.europe-ports' passenger ferry
    /// pier or car ferry berth, standing at the water's edge; a box while the
    /// model loads), and its vessels (the type's model) going pier to pier on
    /// the movement clock while the timetable runs (they wait where they are
    /// at night), berthing at the piers' faces. Until boats are agents (#214)
    /// the vessels' places follow from the clock alone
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

            /// <summary>For each pier, the middle of its berthing face as drawn, where the vessels berth.</summary>
            public List<(float x, float z)> Faces;
        }

        /// <summary>The passenger ferries' pier: a pontoon, gangway and shelter, its back (-Z) edge a landing on the shore.</summary>
        const string PierModel = "core.europe-ports/ferry-pier";

        /// <summary>How deep the pier's landing is, metres: it stands on the shore behind the water's edge (PIER_LANDING in Tools/assets/europe_ports.py).</summary>
        const float PierLandingMetres = 3f;

        /// <summary>The car ferries' berth: a linkspan on a lifting gantry, its back (-Z) edge the shore apron with the marshalling lanes.</summary>
        const string CarPierModel = "core.europe-ports/car-ferry-pier";

        /// <summary>How deep the car berth's apron is, metres, behind the water's edge (CAR_PIER_APRON in Tools/assets/europe_ports.py).</summary>
        const float CarPierApronMetres = 14f;

        readonly List<LineView> m_Lines = new List<LineView>();
        readonly List<(string model, float2 at, float yaw)> m_PierModels = new List<(string, float2, float)>();

        /// <summary>Whether every pier that has a model is drawn as it (none waits as a box for its model to load).</summary>
        bool m_PierReady;
        int m_Models = -1;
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
            // Until the pier's model has loaded the piers are boxes: build again as models arrive.
            if (version != m_Version || world != m_World || (!m_PierReady && AssetModels.Version != m_Models))
            {
                m_Version = version;
                m_World = world;
                m_Models = AssetModels.Version;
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

            foreach ((string model, float2 at, float yaw) in m_PierModels)
            {
                // Water-line models: the pontoon rises and falls with the tide. Packages reloaded: back to boxes until the model is there again.
                if (!AssetModels.Draw(model, new Vector3(at.x, WaterY(at.x, at.y), at.y), yaw)) m_PierReady = false;
            }

            DrawVessels(em);
        }

        void Rebuild(EntityManager em)
        {
            m_Lines.Clear();
            m_Builder.Clear();
            m_PierModels.Clear();
            m_PierReady = true;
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

                List<long> berths = FerryEditor.PierBerths(em, e);
                string pierId = type.CarriesCars ? CarPierModel : PierModel;
                float landing = type.CarriesCars ? CarPierApronMetres : PierLandingMetres;
                bool loaded = AssetModels.TryGet(pierId, out AssetModel pierModel);
                var faces = new List<(float x, float z)>(route.Piers);
                for (int p = 0; p < route.Piers; p++)
                {
                    int at = route.PierPoints[p];
                    (float x, float z) pier = route.Points[at];
                    (float x, float z) next = route.Points[at + 1 < route.Points.Count ? at + 1 : at - 1];
                    float yaw = math.atan2(next.x - pier.x, next.z - pier.z);
                    float2 forward = new float2(math.sin(yaw), math.cos(yaw));

                    // A pier at a port's berth is that port's terminal or linkspan, drawn as the placed asset it is; the vessel berths at the pier's point.
                    if (p < berths.Count && berths[p] != 0)
                    {
                        faces.Add(pier);
                        continue;
                    }

                    if (loaded)
                    {
                        // The pier faces the way out (+Z), its landing or apron on the shore just behind the water's edge; its front is the berthing face.
                        float depth = (float)pierModel.Asset.Definition.DepthMetres;
                        float2 edge = WaterEdge(new float2(pier.x, pier.z), forward);
                        float2 centre = edge + forward * (depth * 0.5f - landing);
                        float2 face = centre + forward * (depth * 0.5f);
                        m_PierModels.Add((pierId, centre, math.degrees(yaw)));
                        faces.Add((face.x, face.y));
                        continue;
                    }

                    // While the model loads (or without core.europe-ports): a box on the pier's point.
                    m_PierReady = false;
                    float2 size = FerryEditor.PierFootprint(type);
                    float ground = MapSession.HasMap ? math.max(MapSession.GroundHeight(pier.x, pier.z), WaterY(pier.x, pier.z)) : 0f;
                    m_Builder.AddBoxAt(PierBucket, new float3(pier.x, 0f, pier.z), ground - 1f, yaw, new float3(size.x, 2f, size.y));
                    float2 front = new float2(pier.x, pier.z) + forward * (size.y * 0.5f);
                    faces.Add((front.x, front.y));
                }

                Timetable timetable = FerryEditor.TimetableOf(em, e, type);
                m_Lines.Add(new LineView
                {
                    Type = type, Route = route, Timetable = timetable, Vessels = FerryService.Vessels(type, route.SectionMetres, timetable), Faces = faces,
                });
            }

            m_Builder.ToMesh(m_Mesh);
        }

        /// <summary>
        /// The water's edge on the line out from a pier, every 2 m within
        /// <see cref="FerryRoute.PierReachMetres"/>: out from a pier on land to
        /// the first water, back from one in the water to the last water before
        /// the land; the pier's own place when there is no edge in reach.
        /// </summary>
        static float2 WaterEdge(float2 at, float2 forward)
        {
            if (!MapSession.HasMap)
            {
                return at;
            }

            const float step = 2f;
            TerrainMap map = MapSession.Current;
            bool wet = Wet(map, at);
            for (int i = 1; i * step <= FerryRoute.PierReachMetres; i++)
            {
                float2 q = at + forward * (wet ? -i * step : i * step);
                if (Wet(map, q) != wet)
                {
                    return wet ? q + forward * step : q;
                }
            }

            return at;
        }

        static bool Wet(TerrainMap map, float2 p)
        {
            float surface = map.WaterSurfaceAt(p);
            return !float.IsNaN(surface) && surface > map.HeightAt(p) + 0.3f;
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
            ServiceDay serviceDay = Timetable.DayOf((int)day, Core.People.PublicHolidayCalendar.Current.IsHoliday((int)day));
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
                    if (!FerryService.VesselAt(line.Type, line.Route, line.Faces, v, line.Vessels, line.Seconds, out float x, out float z, out float yaw))
                    {
                        continue;
                    }

                    AssetModels.Draw(line.Type.AssetId, new Vector3(x, WaterY(x, z), z), math.degrees(yaw));
                }
            }
        }
    }
}
