using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>The map modes of the utilities.</summary>
    public enum UtilityOverlay
    {
        Off,
        /// <summary>Lines by load, buildings by whether they have power.</summary>
        Power,
        /// <summary>Mains by pressure, buildings by water service.</summary>
        Water,
        /// <summary>Sewers by how full they run (red where they cannot fall), buildings by where their sewage goes.</summary>
        Sewage,
        /// <summary>Storm drains by how full they run, flooded streets and buildings.</summary>
        Storm,
        /// <summary>The water table where play lowered it or polluted it, and the wells.</summary>
        Groundwater,
        /// <summary>Gas mains by load, buildings by whether they get gas.</summary>
        Gas,
        /// <summary>Fibre cables by load, buildings by whether they have a fibre line.</summary>
        Fibre,
        /// <summary>District heating pipes by load, buildings by whether their heat arrives.</summary>
        Heating,
        /// <summary>Telephone lines by load, buildings by whether their internet is as fast as people expect this year.</summary>
        Telecom,
        /// <summary>
        /// Buildings never connected to the electricity grid, water mains or
        /// sewers the city has (<see cref="UnconnectedBuildingSystem"/>), large and
        /// red; the others small: green when on them all, grey while new.
        /// </summary>
        Unconnected,
    }

    /// <summary>
    /// Draws the utilities: facilities as their models (boxes in the map modes
    /// and where no package has one) and overhead lines on their poles and
    /// pylons (<see cref="SupportOf"/>), always; buried cables, mains, road modules and consumers' service
    /// only in the overlay, coloured by load (power) or pressure (water). The
    /// view only reads the world and <see cref="UtilityStatus"/>.
    /// </summary>
    public sealed class UtilityView : MonoBehaviour
    {
        public static UtilityOverlay Overlay;

        const int Wire = 0, Main = 1, Good = 2, Warn = 3, Bad = 4, Dim = 5, PowerPlant = 6, WaterPlant = 7, Stand = 8, Pole = 9,
            SewagePlant = 10, StormPlant = 11, Buckets = 12;

        static readonly Color[] s_Colours =
        {
            new Color(0.18f, 0.18f, 0.2f),   // wire
            new Color(0.2f, 0.45f, 0.85f),   // main
            new Color(0.25f, 0.8f, 0.35f),   // good
            new Color(0.98f, 0.72f, 0.15f),  // warning
            new Color(0.92f, 0.22f, 0.18f),  // bad
            new Color(0.45f, 0.45f, 0.48f),  // dim
            new Color(0.95f, 0.85f, 0.35f),  // power facility
            new Color(0.55f, 0.78f, 0.95f),  // water facility
            new Color(0.85f, 0.8f, 0.7f),    // demand stand-in
            new Color(0.35f, 0.3f, 0.25f),   // pole
            new Color(0.62f, 0.5f, 0.36f),   // sewage facility
            new Color(0.4f, 0.7f, 0.68f),    // storm facility
        };

        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        Mesh m_Mesh;
        Material[] m_Lit;
        Material[] m_Unlit;
        (uint, uint, uint, UtilityOverlay, int) m_Built = (uint.MaxValue, 0, 0, UtilityOverlay.Off, -1);

        /// <summary>Facilities and line supports drawn as their models: model, where, turned how far (degrees).</summary>
        readonly List<(uint key, Vector3 position, float yaw)> m_Models = new List<(uint, Vector3, float)>();

        /// <summary>Some line supports are boxes while their models load: rebuild when models finish loading (<see cref="AssetModels.Version"/>).</summary>
        bool m_WaitingForModels;
        int m_BuiltModels = -1;

        /// <summary>The package whose models stand in for the facility boxes (Tools/assets/europe_utilities.py).</summary>
        public const string ModelPackage = "core.europe-utilities";

        void Awake()
        {
            m_Mesh = new Mesh { name = "Utilities" };
            m_Mesh.MarkDynamic();
            m_Lit = new Material[Buckets];
            m_Unlit = new Material[Buckets];
            for (int i = 0; i < Buckets; i++)
            {
                m_Lit[i] = CityMaterials.Lit(s_Colours[i]);
                m_Unlit[i] = CityMaterials.Unlit(s_Colours[i]);
            }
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
            uint version = UtilityEditor.GetNetworks(em).Version;
            var key = (UtilityStatus.Revision, version, RoadNetworkEditor.GetVersion(em), Overlay, AssetCatalog.Generation);
            int downed = DownedStamp();
            if (key != m_Built || downed != m_BuiltDowned || (m_WaitingForModels && AssetModels.Version != m_BuiltModels))
            {
                m_Built = key;
                m_BuiltDowned = downed;
                m_BuiltModels = AssetModels.Version;
                Rebuild(em);
            }

            if (Overlay == UtilityOverlay.Groundwater)
            {
                ShowGroundwaterLayer();
            }
            else if (TerrainRenderer.Overlay != null && TerrainRenderer.Overlay.Name == GroundwaterLayer.LayerName)
            {
                TerrainRenderer.Overlay = null;
            }

            foreach ((uint model, Vector3 position, float yaw) in m_Models)
            {
                AssetModels.Draw(model, position, yaw);
            }

            Material[] materials = Overlay == UtilityOverlay.Off ? m_Lit : m_Unlit;
            for (int i = 0; i < Buckets; i++)
            {
                if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    bool facility = i == PowerPlant || i == WaterPlant || i == Stand || i == Pole || i == SewagePlant || i == StormPlant;
                    Graphics.RenderMesh(new RenderParams(facility ? m_Lit[i] : materials[i]), m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>
        /// The model of a facility type, or null: the asset its package data names (<see cref="FacilityType.Model"/>,
        /// issue #78), else by its id in core.europe-utilities (power.grid_hv is core.europe-utilities/power-grid-hv).
        /// </summary>
        public static CatalogAsset ModelOf(FacilityType type) =>
            (string.IsNullOrEmpty(type.Model) ? null : AssetCatalog.Current.Find(type.Model))
            ?? AssetCatalog.Current.Find(ModelPackage + "/" + type.Id.Replace('.', '-').Replace('_', '-'));

        /// <summary>Height of an overhead line's supports, by voltage (taller pylons at 150, 220 and 400 kV, issue #249).</summary>
        public static float OverheadHeight(ushort rating) => OverheadSpans.SupportHeight(rating);

        public static float FacilityHeight(FacilityType type) => type.Id switch
        {
            "power.grid_hv" => 12f,
            "power.substation" => 8f,
            "power.grid_150" or "power.substation_150" => 16f,     // the gantries of a 150 kV yard (issue #249)
            "power.grid_220" or "power.substation_220" => 20f,
            "power.grid_400" or "power.substation_400" or "power.substation_400_220" or "power.substation_400_150" => 26f,
            "power.transformer" => 2.6f,
            "power.solar" => 2.5f,
            "power.waste_to_energy" => 30f,
            "power.small_hydro" => 10f,
            "power.gas_ccgt" => 30f,
            "power.gas_peaker" => 12f,
            "power.coal" => 45f,
            "power.nuclear" => 40f,
            "power.biomass" => 25f,
            "power.large_hydro" => 20f,
            "power.wind_substation" => 8f,
            "power.wind_substation_mv" => 6f,
            "water.tower" => 35f,
            "water.reservoir" => 6f,
            "water.desalination" => 14f,
            "water.river_works" => 10f,
            "water.treatment_works" => 9f,
            "water.river_intake" => 4f,
            "water.lake_intake" => 8f,
            "water.reservoir_intake" => 14f,
            "water.pump" => 5f,
            "water.wellfield" => 4f,
            "sewage.treatment_small" => 8f,
            "sewage.treatment_large" => 12f,
            "sewage.lift" => 3f,
            "storm.outfall" => 1.5f,
            "storm.basin" => 0.5f,
            "storm.pump" => 6f,
            _ => type.Role == FacilityRole.Consumer ? 3f * math.max(1, type.Floors) : type.HubHeightM > 0f ? type.HubHeightM : 4f,
        };

        void Rebuild(EntityManager em)
        {
            m_Builder.Clear();
            m_Models.Clear();
            m_WaitingForModels = false;
            bool overlay = Overlay != UtilityOverlay.Off;
            UtilityKind overlayKind = Overlay switch
            {
                UtilityOverlay.Power => UtilityKind.Power,
                UtilityOverlay.Water => UtilityKind.Water,
                UtilityOverlay.Sewage => UtilityKind.Sewage,
                UtilityOverlay.Storm => UtilityKind.Storm,
                UtilityOverlay.Gas => UtilityKind.Gas,
                UtilityOverlay.Fibre => UtilityKind.Fibre,
                UtilityOverlay.Telecom => UtilityKind.Copper,
                UtilityOverlay.Heating => UtilityKind.Heating,
                _ => UtilityKind.None,
            };

            // The telecom map mode shows the telephone lines and the cable television network.
            bool Shows(UtilityKind kind) => kind == overlayKind || (Overlay == UtilityOverlay.Telecom && kind == UtilityKind.Coax);

            // Facilities.
            using (var query = em.CreateEntityQuery(typeof(UtilityFacility)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                for (int i = 0; i < facilities.Length; i++)
                {
                    UtilityFacility f = facilities[i];
                    FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                    if (type == null)
                    {
                        continue;
                    }

                    int bucket = type.Role == FacilityRole.Consumer ? Stand : type.Kind switch
                    {
                        UtilityKind.Power => PowerPlant,
                        UtilityKind.Sewage => SewagePlant,
                        UtilityKind.Storm => StormPlant,
                        _ => WaterPlant,
                    };
                    if (overlay && UtilityStatus.Facilities.TryGetValue(entities[i], out FacilityStatus st))
                    {
                        if (st.Tripped || !st.Powered || (st.IsWell && (st.Well == WellState.Closed || st.Well == WellState.Dry)))
                        {
                            bucket = Bad;
                        }
                        else if (st.Overflow > 0 || (st.IsWell && st.Well != WellState.Ok))
                        {
                            bucket = Warn;
                        }
                    }

                    // Out of the map modes, a facility is drawn as its model, where the package has one.
                    if (!overlay && type.Role != FacilityRole.Consumer && ModelOf(type) is CatalogAsset model)
                    {
                        float3 at = f.Position;
                        float baseY = MapSession.GroundHeight(at.x, at.z);
                        // An offshore turbine's model starts at the sea's surface, its foundation below it (issue #43).
                        if (WindFarms.IsOffshore(type) && MapSession.HasMap && MapSession.Current.IsWater(at.xz))
                        {
                            baseY = math.max(baseY, MapSession.Current.WaterSurfaceAt(at.xz));
                        }

                        m_Models.Add((model.Key, new Vector3(at.x, baseY, at.z), math.degrees(f.Yaw)));
                        continue;
                    }

                    float side = type.Role == FacilityRole.Consumer ? type.Size * 0.8f : WindFarms.IsTurbine(type) ? 6f : type.Size;   // a turbine: its tower, not its rotor's sweep
                    m_Builder.AddBox(bucket, f.Position, f.Yaw, new float3(side, FacilityHeight(type), side));

                    if (overlay && Overlay != UtilityOverlay.Groundwater && Overlay != UtilityOverlay.Unconnected && em.HasComponent<UtilityService>(entities[i]))
                    {
                        UtilityService s = em.GetComponentData<UtilityService>(entities[i]);
                        m_Builder.AddDisc(ServiceBucket(s), f.Position, type.Size * 0.6f, 0.5f);
                    }
                }
            }

            // Buildings that are not stand-ins (zoning will add them): their service, in the overlay.
            if (overlay && Overlay != UtilityOverlay.Groundwater)
            {
                using var query = em.CreateEntityQuery(typeof(UtilityConsumer), typeof(UtilityService));
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<UtilityConsumer> consumers = query.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
                using NativeArray<UtilityService> services = query.ToComponentDataArray<UtilityService>(Allocator.Temp);
                for (int i = 0; i < consumers.Length; i++)
                {
                    if (em.HasComponent<UtilityFacility>(entities[i]))
                    {
                        continue;
                    }

                    if (Overlay == UtilityOverlay.Unconnected)
                    {
                        AddHookup(em, entities[i], consumers[i].Position);
                    }
                    else
                    {
                        m_Builder.AddDisc(ServiceBucket(services[i]), consumers[i].Position, 6f, 0.6f);
                    }
                }
            }

            // Drawn lines.
            using (var query = em.CreateEntityQuery(typeof(UtilityLine)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp))
            {
                Dictionary<Entity, LineJoint> joints = OverheadJoints(em, lines);
                for (int i = 0; i < lines.Length; i++)
                {
                    LineType type = UtilityCatalog.Line(lines[i].Type.ToString());
                    if (type == null || !em.Exists(lines[i].A) || !em.Exists(lines[i].B))
                    {
                        continue;
                    }

                    float3 a = em.GetComponentData<UtilityPoint>(lines[i].A).Position;
                    float3 b = em.GetComponentData<UtilityPoint>(lines[i].B).Position;
                    UtilityStatus.Lines.TryGetValue(entities[i], out LineStatus st);
                    // A line a storm brought down (#580): its poles lying across the line, the wire on the ground, until it is mended.
                    if (type.Overhead && em.HasComponent<Core.Saving.PersistentId>(entities[i])
                        && OpenSkylines.Simulation.Disasters.StormSession.IsLineDown(em.GetComponentData<Core.Saving.PersistentId>(entities[i]).Value))
                    {
                        AddDownedLine(a, b, i);
                        continue;
                    }

                    if (type.Overhead)
                    {
                        float h = OverheadHeight(type.Rating);
                        bool shown = overlay && Overlay == UtilityOverlay.Power;
                        LineJoint atA = joints.TryGetValue(lines[i].A, out LineJoint ja) ? ja : new LineJoint { Owner = i, Yaw = float.NaN };
                        LineJoint atB = joints.TryGetValue(lines[i].B, out LineJoint jb) ? jb : new LineJoint { Owner = i, Yaw = float.NaN };
                        m_WaitingForModels |= AddOverheadLine(m_Builder, Pole, a, b, type.Rating, h, shown ? LoadBucket(st) : Wire, shown ? 1.5f : 0.15f, !shown,
                            m_Models, !shown, atA.Yaw, atB.Yaw, atA.Owner == i, atB.Owner == i);
                    }
                    else if (overlay && Shows(type.Kind))
                    {
                        int bucket = BucketOf(type.Kind, st);
                        float halfWidth = type.Kind == UtilityKind.Power ? 1.2f : 1.2f + type.Rating / 400f;
                        m_Builder.AddRibbon(bucket, a, b, halfWidth, 0.7f);

                        // Joined to a road's lines at a junction: draw the joint, as the underground view does.
                        foreach (Entity end in new[] { lines[i].A, lines[i].B })
                        {
                            UtilityPoint point = em.GetComponentData<UtilityPoint>(end);
                            if (point.RoadNode != Entity.Null &&
                                Simulation.Underground.UndergroundIndex.RoadModuleEnd(em, point.RoadNode, type.Kind, type.Rating, point.Position.xz, out float3 joint, out _))
                            {
                                m_Builder.AddRibbon(bucket, point.Position, joint, halfWidth, 0.75f);
                            }
                        }
                    }
                }
            }

            // Modules under roads, in the overlay.
            if (overlay && overlayKind != UtilityKind.None)
            {
                using var query = em.CreateEntityQuery(typeof(RoadSegment), typeof(SegmentUndergroundModule));
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
                for (int i = 0; i < segments.Length; i++)
                {
                    DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(entities[i], true);
                    foreach (SegmentUndergroundModule m in modules)
                    {
                        UtilityKind wanted = m.Module.Kind;
                        if (!Shows(wanted))
                        {
                            continue;
                        }

                        ushort rating = wanted == UtilityKind.Power ? m.Module.Rating : (ushort)0;
                        UtilityStatus.Modules.TryGetValue((entities[i], wanted, rating), out LineStatus st);
                        int bucket = BucketOf(wanted, st);
                        Bezier3 curve = segments[i].Curve.Offset(m.Module.Offset);
                        const int steps = 8;
                        for (int s = 0; s < steps; s++)
                        {
                            m_Builder.AddRibbon(bucket, curve.Position(s / (float)steps), curve.Position((s + 1) / (float)steps), 1.1f, 0.8f);
                        }
                    }
                }
            }

            // Streets the rain floods, in the storm drain map mode.
            if (Overlay == UtilityOverlay.Storm && UtilityStatus.FloodedSegments.Count > 0)
            {
                foreach (Entity segment in UtilityStatus.FloodedSegments)
                {
                    if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment))
                    {
                        continue;
                    }

                    Bezier3 curve = em.GetComponentData<RoadSegment>(segment).Curve;
                    const int steps = 8;
                    for (int s = 0; s < steps; s++)
                    {
                        m_Builder.AddRibbon(Bad, curve.Position(s / (float)steps), curve.Position((s + 1) / (float)steps), 4f, 0.3f);
                    }
                }
            }

            // Irrigation canals in the groundwater map mode (issue #583): wider where more seeps back into the ground, dim when dry.
            if (Overlay == UtilityOverlay.Groundwater) AddIrrigationRecharge();

            m_Builder.ToMesh(m_Mesh);
        }

        /// <summary>Each irrigation canal as a ribbon over the ground, its width by the water it gives back to the table a kilometre (<see cref="OpenSkylines.Core.Farming.Irrigation.Recharge"/>).</summary>
        void AddIrrigationRecharge()
        {
            if (!MapSession.HasMap) return;
            foreach (OpenSkylines.Core.Farming.IrrigationScheme s in OpenSkylines.Simulation.Zoning.IrrigationSession.Current.Schemes)
            {
                if (s.Xs == null || s.Xs.Length < 2) continue;
                double total = 0;
                foreach ((float x, float z, double m3s) part in OpenSkylines.Core.Farming.Irrigation.Recharge(s)) total += part.m3s;
                double km = math.max(0.001, s.LengthM / 1000.0);
                float litresPerKm = (float)(total * 1000.0 / km);
                float halfWidth = 1.5f + math.min(6f, litresPerKm / 20f);
                int bucket = total > 0 ? Good : Dim;
                for (int k = 1; k < s.Xs.Length; k++)
                {
                    var a = new float3(s.Xs[k - 1], MapSession.GroundHeight(s.Xs[k - 1], s.Zs[k - 1]), s.Zs[k - 1]);
                    var b = new float3(s.Xs[k], MapSession.GroundHeight(s.Xs[k], s.Zs[k]), s.Zs[k]);
                    m_Builder.AddRibbon(bucket, a, b, halfWidth, 0.6f);
                }
            }
        }

        int m_BuiltDowned;

        /// <summary>A stamp of the lines storms have down now (#580), so the view is drawn again as they come down and are mended.</summary>
        static int DownedStamp()
        {
            var lines = OpenSkylines.Simulation.Disasters.StormSession.Lines;
            if (lines == null || lines.Count == 0) return 0;
            int stamp = 17;
            foreach (Core.Disasters.DownedLine d in lines.Down) stamp = stamp * 31 + d.Line.GetHashCode();
            return stamp;
        }

        /// <summary>How far apart a downed line's fallen poles lie, metres.</summary>
        const float DownedPoleSpacing = 45f;

        /// <summary>A downed line: the conductor lying along the ground, and its poles fallen beside it at a slant, each a little differently.</summary>
        void AddDownedLine(float3 a, float3 b, int index)
        {
            m_Builder.AddRibbon(Wire, a, b, 0.12f, 0.05f);
            float length = math.distance(a.xz, b.xz);
            if (length < 1f) return;
            float yaw = math.atan2(b.x - a.x, b.z - a.z);
            int count = math.max(1, (int)math.round(length / DownedPoleSpacing));
            for (int k = 0; k <= count; k++)
            {
                float3 at = math.lerp(a, b, k / (float)count);
                // Fallen across the line, one way or the other, at a slant.
                float lean = (((index * 7 + k * 13) % 5) - 2) * 0.35f;
                float fall = yaw + math.PI * 0.5f + lean;
                float3 middle = at + new float3(math.sin(fall), 0f, math.cos(fall)) * 4f;
                m_Builder.AddBox(Pole, middle, fall, new float3(0.3f, 0.3f, 8f));
            }
        }

        static CategoryLayer s_GroundwaterNatural;
        static CategoryLayer s_GroundwaterLayer;
        static GroundwaterField s_GroundwaterField;
        static TerrainMap s_GroundwaterMap;
        static uint s_GroundwaterGeology;
        static uint s_GroundwaterRevision;
        static float s_GroundwaterBuiltAt;

        /// <summary>Seconds between redraws of the groundwater layer while the water moves.</summary>
        const float GroundwaterRedrawSeconds = 2f;

        /// <summary>
        /// The groundwater map mode: the terrain coloured by the 64 m
        /// groundwater layer (<see cref="GroundwaterLayer"/>): the depth to the
        /// water table in blues, amber where pumping lowered it, olive and red
        /// where sewage polluted it. The natural layer is built once per field
        /// and geology; the shown one is rebuilt from the field's changed tiles
        /// at most every <see cref="GroundwaterRedrawSeconds"/> while it changes.
        /// </summary>
        static void ShowGroundwaterLayer()
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            GroundwaterField field = GroundwaterSession.Field;
            bool rebuild = s_GroundwaterLayer == null;
            if (s_GroundwaterNatural == null || s_GroundwaterField != field || s_GroundwaterMap != map || s_GroundwaterGeology != map.Geology.Revision)
            {
                s_GroundwaterNatural?.Dispose();
                s_GroundwaterNatural = GroundwaterLayer.NaturalFor(map.Definition, field);
                s_GroundwaterField = field;
                s_GroundwaterMap = map;
                s_GroundwaterGeology = map.Geology.Revision;
                rebuild = true;
            }

            if (rebuild || (field.Revision != s_GroundwaterRevision && Time.unscaledTime - s_GroundwaterBuiltAt >= GroundwaterRedrawSeconds))
            {
                s_GroundwaterLayer?.Dispose();
                s_GroundwaterLayer = GroundwaterLayer.For(map.Definition, field, s_GroundwaterNatural, GroundwaterWorksSession.Works);
                s_GroundwaterRevision = field.Revision;
                s_GroundwaterBuiltAt = Time.unscaledTime;
            }

            if (TerrainRenderer.Overlay != s_GroundwaterLayer)
            {
                TerrainRenderer.Overlay = s_GroundwaterLayer;
                TerrainRenderer.OverlayColours = v => GroundwaterLayer.Colour((GroundwaterClass)v);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetGroundwaterLayer()
        {
            s_GroundwaterNatural = null;
            s_GroundwaterLayer = null;
            s_GroundwaterField = null;
            s_GroundwaterMap = null;
        }

        /// <summary>
        /// A building in the "Never connected" map mode: a wide red disc when a
        /// network the city has never reached it, amber when it lacks only the
        /// sewers, small green when on every one, small grey while it is new.
        /// </summary>
        void AddHookup(EntityManager em, Entity building, float3 at)
        {
            if (!em.HasComponent<UtilityHookup>(building))
            {
                m_Builder.AddDisc(Dim, at, 4f, 0.6f);
                return;
            }

            UtilityHookup h = em.GetComponentData<UtilityHookup>(building);
            if (h.Missing == HookupNetworks.None)
            {
                HookupNetworks applicable = UnconnectedBuildingSystem.Applicable;
                bool onAll = (h.State.Ever & applicable) == applicable;
                m_Builder.AddDisc(onAll ? Good : Dim, at, 4f, 0.6f);
                return;
            }

            m_Builder.AddDisc(h.Missing == HookupNetworks.Sewage ? Warn : Bad, at, 10f, 0.8f);
        }

        static int BucketOf(UtilityKind kind, in LineStatus st) => kind switch
        {
            UtilityKind.Power or UtilityKind.Gas or UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax or UtilityKind.Heating => LoadBucket(st),
            UtilityKind.Water => PressureBucket(st),
            _ => DrainBucket(st),
        };

        /// <summary>Sewers and drains: red where they cannot fall or run full, amber when nearly full, green while flowing, grey when idle.</summary>
        static int DrainBucket(in LineStatus s)
        {
            if (s.NoFall || s.LoadPermille >= 1000)
            {
                return Bad;
            }

            if (!s.Live)
            {
                return Dim;
            }

            return s.LoadPermille >= 800 ? Warn : Good;
        }

        /// <summary>Pieces each span's wire is drawn in, so its sag shows as a curve.</summary>
        const int WirePieces = 8;

        /// <summary>
        /// A line's support model and where its conductors hang on it: across
        /// the line (model X; the line runs along the model's Z) and above the
        /// ground, metres. The layouts are symmetric, so the glTF X mirror
        /// does not matter. Keep them in step with the generators: the pin
        /// insulators' tops of core.europe-starter's distribution pole, and the
        /// bottoms of the 3 m insulators at the arms' ends of the lattice
        /// pylons (europe_starter.py pylon-132kv and pylon-400kv;
        /// europe_utilities.py PYLON_CONDUCTORS, printed by --list).
        /// </summary>
        public sealed class LineSupport
        {
            public readonly string Model;
            public readonly float2[] Conductors;
            public readonly float LowestConductor;

            public LineSupport(string model, params float2[] conductors)
            {
                Model = model;
                Conductors = conductors;
                LowestConductor = float.MaxValue;
                foreach (float2 c in conductors)
                {
                    LowestConductor = math.min(LowestConductor, c.y);
                }
            }
        }

        static float2[] DoubleCircuit(params float2[] side)
        {
            var all = new float2[side.Length * 2];
            for (int i = 0; i < side.Length; i++)
            {
                all[2 * i] = new float2(-side[i].x, side[i].y);
                all[2 * i + 1] = side[i];
            }

            return all;
        }

        static readonly LineSupport s_Pole = new LineSupport("core.europe-starter/distribution-pole",
            new float2(-0.95f, 9.7f), new float2(0f, 10.25f), new float2(0.95f, 9.7f));

        static readonly LineSupport s_Pylon132 = new LineSupport("core.europe-starter/pylon-132kv",
            DoubleCircuit(new float2(4.7f, 15f), new float2(5.7f, 20f)));

        static readonly LineSupport s_Pylon150 = new LineSupport(ModelPackage + "/pylon-150kv",
            DoubleCircuit(new float2(5.7f, 17f), new float2(7.2f, 21.5f), new float2(5.2f, 26f)));

        static readonly LineSupport s_Pylon220 = new LineSupport(ModelPackage + "/pylon-220kv",
            DoubleCircuit(new float2(8.2f, 22f), new float2(10.2f, 28f), new float2(7.2f, 33.5f)));

        static readonly LineSupport s_Pylon400 = new LineSupport("core.europe-starter/pylon-400kv",
            DoubleCircuit(new float2(10.7f, 27f), new float2(12.7f, 34f), new float2(9.7f, 41f)));

        /// <summary>
        /// What an overhead line of this rating stands on: timber distribution
        /// poles below 60 kV (low and medium voltage, overhead telephone
        /// lines), the 132 kV pylon for the 60 kV lines (the nearest the base
        /// packs have), and the 150, 220 and 400 kV pylons.
        /// </summary>
        public static LineSupport SupportOf(ushort rating) =>
            rating >= 4000 ? s_Pylon400 : rating >= 2200 ? s_Pylon220 : rating >= 1500 ? s_Pylon150 : OverheadSpans.OnPylons(rating) ? s_Pylon132 : s_Pole;

        /// <summary>Where a conductor (across, up) of a support standing at <paramref name="foot"/>, turned <paramref name="yaw"/> radians, hangs.</summary>
        static NVector3 ConductorAt(NVector3 foot, float yaw, float2 conductor)
        {
            math.sincos(yaw, out float s, out float c);
            // The model's +X turned by the yaw (clockwise from north, as Quaternion.Euler turns it).
            return new NVector3(foot.X + conductor.x * c, foot.Y + conductor.y, foot.Z - conductor.x * s);
        }

        /// <summary>
        /// An overhead line: poles (pylons for 60 kV and up) standing on the
        /// ground about evenly, with more where the wire would come too near
        /// the ground (<see cref="OverheadSpans"/>), and the wires hanging
        /// with their sag from support to support. Shared with the placement
        /// preview, so the line hangs there as it will once built.
        /// <para>With <paramref name="models"/>, each support is its model
        /// (<see cref="SupportOf"/>) turned to the line, queued there to be drawn;
        /// a box <paramref name="height"/> tall while the model loads, or when
        /// no package has it, and always without <paramref name="models"/>
        /// (the preview). <paramref name="everyConductor"/> hangs a wire from
        /// each of the support's conductors; otherwise one, along the middle at
        /// the lowest conductor's height (a map mode's coloured band). The ends
        /// stand turned to <paramref name="yawAtA"/> and <paramref name="yawAtB"/>
        /// (radians; NaN for the line's own heading), for the bisector where two
        /// lines meet, and are left out where <paramref name="supportAtA"/> or
        /// <paramref name="supportAtB"/> is false (another line stands one there).</para>
        /// Returns true when a support was drawn as a box because its model is still loading.
        /// </summary>
        public static bool AddOverheadLine(UtilityMeshBuilder builder, int poleBucket, float3 a, float3 b, ushort rating, float height,
            int wireBucket, float wireHalfWidth, bool crossed, List<(uint key, Vector3 position, float yaw)> models = null,
            bool everyConductor = false, float yawAtA = float.NaN, float yawAtB = float.NaN, bool supportAtA = true, bool supportAtB = true)
        {
            LineSupport support = SupportOf(rating);
            float spacing = OverheadSpans.SupportSpacing(rating);
            float width = OverheadSpans.SupportWidth(rating);
            float yaw = math.atan2(b.x - a.x, b.z - a.z);
            float tautness = OverheadSpans.PowerTautness(rating);
            float attach = support.LowestConductor;
            List<NVector3> poles = OverheadSpans.Poles(N(a), N(b), spacing, attach, OverheadSpans.PowerClearance(rating), tautness,
                xz => MapSession.GroundHeight(xz.X, xz.Y));

            uint key = 0;
            bool loading = false;
            if (models != null && AssetCatalog.Current?.Find(support.Model) is CatalogAsset asset)
            {
                key = asset.Key;
                loading = !AssetModels.TryGet(key, out _);
            }

            bool waiting = false;
            float previousYaw = yaw;
            for (int i = 0; i < poles.Count; i++)
            {
                float poleYaw = yaw;
                if (i == 0 && !float.IsNaN(yawAtA))
                {
                    poleYaw = yawAtA;
                }
                else if (i == poles.Count - 1 && !float.IsNaN(yawAtB))
                {
                    poleYaw = yawAtB;
                }

                // A support looks the same turned half round; hang this line's wires from it the way the line runs, so they do not cross.
                if (math.cos(poleYaw - yaw) < 0f)
                {
                    poleYaw += math.PI;
                }

                bool stands = (i > 0 || supportAtA) && (i < poles.Count - 1 || supportAtB);
                if (stands)
                {
                    if (key != 0 && !loading)
                    {
                        models.Add((key, new Vector3(poles[i].X, poles[i].Y, poles[i].Z), math.degrees(poleYaw)));
                    }
                    else
                    {
                        waiting |= loading;
                        builder.AddBox(poleBucket, F(poles[i]), poleYaw, new float3(width, height + 0.5f, width * (OverheadSpans.OnPylons(rating) ? 0.5f : 1f)));
                    }
                }

                if (i > 0)
                {
                    if (everyConductor)
                    {
                        foreach (float2 conductor in support.Conductors)
                        {
                            AddWire(builder, wireBucket, ConductorAt(poles[i - 1], previousYaw, conductor), ConductorAt(poles[i], poleYaw, conductor),
                                tautness, wireHalfWidth, crossed);
                        }
                    }
                    else
                    {
                        AddWire(builder, wireBucket, OverheadSpans.Attachment(poles[i - 1], attach), OverheadSpans.Attachment(poles[i], attach),
                            tautness, wireHalfWidth, crossed);
                    }
                }

                previousYaw = poleYaw;
            }

            return waiting;
        }

        /// <summary>One span of wire between two attachment points, with its sag.</summary>
        static void AddWire(UtilityMeshBuilder builder, int bucket, NVector3 from, NVector3 to, float tautness, float halfWidth, bool crossed)
        {
            float3 previous = F(from);
            for (int k = 1; k <= WirePieces; k++)
            {
                float3 next = F(OverheadSpans.WireAt(from, to, k / (float)WirePieces, tautness));
                builder.AddSpan(bucket, previous, next, halfWidth, crossed);
                previous = next;
            }
        }

        /// <summary>Where overhead lines meet: the line that stands the one support there, and how it is turned (radians; NaN for that line's heading).</summary>
        struct LineJoint
        {
            public int Owner;
            public float Yaw;
        }

        /// <summary>
        /// One support at each point where overhead lines meet, stood by the
        /// highest-voltage line there; where exactly two lines of that voltage
        /// meet it is turned to the bisector of their angle, so the run turns
        /// on it and the wires of both hang from the same arms.
        /// </summary>
        static Dictionary<Entity, LineJoint> OverheadJoints(EntityManager em, NativeArray<UtilityLine> lines)
        {
            var ends = new Dictionary<Entity, List<(int line, ushort rating, float2 away)>>();
            for (int i = 0; i < lines.Length; i++)
            {
                LineType type = UtilityCatalog.Line(lines[i].Type.ToString());
                if (type == null || !type.Overhead || !em.Exists(lines[i].A) || !em.Exists(lines[i].B))
                {
                    continue;
                }

                float2 a = em.GetComponentData<UtilityPoint>(lines[i].A).Position.xz;
                float2 b = em.GetComponentData<UtilityPoint>(lines[i].B).Position.xz;
                float2 along = math.normalizesafe(b - a);
                foreach ((Entity point, float2 away) in new[] { (lines[i].A, along), (lines[i].B, -along) })
                {
                    if (!ends.TryGetValue(point, out List<(int line, ushort rating, float2 away)> at))
                    {
                        ends[point] = at = new List<(int line, ushort rating, float2 away)>();
                    }

                    at.Add((i, type.Rating, away));
                }
            }

            var joints = new Dictionary<Entity, LineJoint>(ends.Count);
            foreach (KeyValuePair<Entity, List<(int line, ushort rating, float2 away)>> e in ends)
            {
                ushort top = 0;
                foreach (var (_, rating, _) in e.Value)
                {
                    if (rating > top)
                    {
                        top = rating;
                    }
                }

                int owner = -1, count = 0;
                float2 first = default, second = default;
                foreach ((int line, ushort rating, float2 away) in e.Value)
                {
                    if (rating != top)
                    {
                        continue;
                    }

                    if (count == 0)
                    {
                        owner = line;
                        first = away;
                    }
                    else if (count == 1)
                    {
                        second = away;
                    }

                    count++;
                }

                float yaw = float.NaN;
                float2 through = second - first;   // in along the first line, out along the second
                if (count == 2 && math.lengthsq(through) > 1e-6f)
                {
                    yaw = math.atan2(through.x, through.y);
                }

                joints[e.Key] = new LineJoint { Owner = owner, Yaw = yaw };
            }

            return joints;
        }

        static NVector3 N(float3 v) => new NVector3(v.x, v.y, v.z);

        static float3 F(NVector3 v) => new float3(v.X, v.Y, v.Z);

        static int LoadBucket(in LineStatus s)
        {
            if (s.Tripped)
            {
                return Bad;
            }

            if (!s.Live)
            {
                return Dim;
            }

            return s.LoadPermille >= 900 ? Bad : s.LoadPermille >= 700 ? Warn : Good;
        }

        static int PressureBucket(in LineStatus s)
        {
            if (!s.Live || s.PressureKpa <= 0)
            {
                return Dim;
            }

            if (s.LoadPermille >= 950)
            {
                return Bad;
            }

            return s.PressureKpa < 150 ? Warn : s.PressureKpa > 600 ? Warn : Main;
        }

        int ServiceBucket(in UtilityService s)
        {
            if (Overlay == UtilityOverlay.Sewage || Overlay == UtilityOverlay.Storm)
            {
                return (Overlay == UtilityOverlay.Sewage ? s.Sewage : s.Storm) switch
                {
                    DrainService.Ok => Good,
                    DrainService.NotConnected => Dim,
                    DrainService.NoOutlet => Warn,
                    _ => Bad,
                };
            }

            if (Overlay == UtilityOverlay.Telecom)
            {
                return s.Data == TelecomTechnology.None ? Bad : s.BroadbandShort ? Warn : Good;
            }

            if (Overlay == UtilityOverlay.Gas || Overlay == UtilityOverlay.Fibre || Overlay == UtilityOverlay.Heating)
            {
                PowerService got = Overlay == UtilityOverlay.Gas ? s.Gas : Overlay == UtilityOverlay.Fibre ? s.Fibre : s.Heat;
                return got switch
                {
                    PowerService.On => Good,
                    PowerService.NotConnected => Dim,
                    _ => Bad,
                };
            }

            if (Overlay == UtilityOverlay.Power)
            {
                return s.Power switch
                {
                    PowerService.On => Good,
                    PowerService.NotConnected => Dim,
                    _ => Bad,
                };
            }

            return s.Water switch
            {
                WaterService.Ok => Good,
                WaterService.NotConnected => Dim,
                WaterService.LowPressure => Warn,
                WaterService.HighPressure => Warn,
                _ => Bad,
            };
        }
    }
}
