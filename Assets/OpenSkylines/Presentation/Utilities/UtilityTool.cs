using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>
    /// Drawing the utilities: power lines, water mains, sewers and storm drains
    /// (click to click, chaining from the last end), facilities (click to
    /// place, R to turn), cables, mains, sewers and drains under roads (click
    /// or drag along roads), and removal.
    /// Shows the matching overlay while it is on. Every change goes through a
    /// command; the preview uses the same snapping and checks as the build.
    ///
    /// Keys: 9 power line, 0 water main (after the road and terrain tools' 1 to 8), Esc or right click to stop.
    /// </summary>
    public sealed class UtilityTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Line,
            Facility,
            RoadModule,
            Remove,
            Gallery,
            /// <summary>Drawing a solar plant's site corner by corner (issue #42).</summary>
            SolarSite,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary>Line or facility type id for <see cref="Mode.Line"/> and <see cref="Mode.Facility"/>.</summary>
        public string TypeId { get; private set; }

        public UtilityKind ModuleKind { get; private set; }
        public ushort ModuleRating { get; private set; }

        /// <summary>What the last command said, for the hint.</summary>
        public string LastMessage { get; private set; }

        bool m_HasStart;
        float3 m_Start;
        bool m_HasHover;
        float3 m_Hover;
        bool m_Valid;
        string m_Reason;
        float m_Yaw;
        Entity m_LastModuleSegment;
        Vector2 m_RightPress;
        ISimCommand m_Pending;
        long m_GalleryCost;

        /// <summary>Solar plant site: the corners drawn so far, and a point in the plant being redrawn (null for a new one).</summary>
        readonly System.Collections.Generic.List<float3> m_Corners = new System.Collections.Generic.List<float3>();
        float2? m_RedrawAt;

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        const int Buckets = 4, GreyBucket = 3;
        Material m_Ok, m_No, m_Snap, m_Grey;

        public bool IsActive => CurrentMode != Mode.None;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Utility tool preview" };
            m_Mesh.MarkDynamic();
            m_Ok = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_No = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_Snap = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_Grey = CityMaterials.Unlit(new Color(0.55f, 0.55f, 0.55f));
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this)
            {
                Leave();
            }
        }

        /// <summary>
        /// The state's lines and substations (issue #249) are asked of the
        /// state when the player's office may build the national grid
        /// (<c>state.grid</c>, god mode); otherwise they are refused as not the municipality's.
        /// </summary>
        static bool AsState => Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid);

        // ------------------------------------------------------------------ families ([ and ] pick within one)

        // 150, 220 and 400 kV (issue #249): the state's lines and substations, which need state.grid (god mode) where the ruleset gives them to the state.
        public static readonly string[] OverheadLines = { "power.lv_overhead", "power.mv_overhead", "power.hv_overhead", "power.vhv_150_overhead", "power.vhv_220_overhead", "power.vhv_400_overhead" };
        public static readonly string[] Cables = { "power.lv_cable", "power.mv_cable", "power.hv_cable", "power.vhv_150_cable", "power.vhv_220_cable" };
        public static readonly string[] Transformers = { "power.transformer", "power.substation", "power.substation_150", "power.substation_220", "power.substation_400",
            "power.substation_400_220", "power.substation_400_150" };
        public static readonly string[] Connections = { "power.grid_mv", "power.grid_hv", "power.grid_150", "power.grid_220", "power.grid_400" };
        public static readonly string[] Plants = { SolarFarm.FacilityTypeId, "power.waste_to_energy", "power.small_hydro",
            "power.gas_ccgt", "power.gas_peaker", "power.coal", "power.nuclear", "power.biomass", "power.oil", "power.large_hydro" };

        /// <summary>
        /// A wind farm's parts (issue #43), each its own button: turbines one by one
        /// (on land or offshore), the array cables between them, and the two substations.
        /// </summary>
        public static readonly string[] WindTurbines = { "power.wind_turbine", "power.wind_turbine_offshore" };
        public static readonly string[] WindArrayCables = { WindFarms.ArrayCableId };
        public static readonly string[] WindSubstations = { "power.wind_substation" };
        public static readonly string[] WindSubstationsMv = { "power.wind_substation_mv" };
        public static readonly string[] Mains = { "water.pipe_100", "water.pipe_150", "water.pipe_200", "water.pipe_300", "water.pipe_400", "water.pipe_600", "water.pipe_800" };
        public static readonly string[] WaterSources = { "water.bulk_connection", "water.river_works", "water.river_intake", "water.lake_intake", "water.reservoir_intake", "water.well", "water.wellfield", "water.desalination" };
        public static readonly string[] WaterTreatment = { "water.treatment_works" };
        public static readonly string[] Storage = { "water.reservoir", "water.tower" };
        public static readonly string[] Pumps = { "water.pump" };
        public static readonly string[] Demand = { "demand.homes", "demand.shops", "demand.industry" };
        public static readonly string[] Galleries = { "gallery.standard", "gallery.compact", "gallery.twin" };
        public static readonly ushort[] PowerModules = { 4, 150 };
        public static readonly ushort[] WaterModules = { 100, 150, 200, 300 };
        public static readonly string[] Sewers = { "sewage.pipe_200", "sewage.pipe_300", "sewage.pipe_400", "sewage.pipe_600", "sewage.pipe_800", "sewage.pipe_1000" };
        public static readonly string[] Treatment = { "sewage.treatment_small", "sewage.treatment_large", "sewage.connection" };
        public static readonly string[] LiftStations = { "sewage.lift" };
        public static readonly string[] RisingMains = { "sewage.rising_150", "sewage.rising_250", "sewage.rising_400" };
        public static readonly string[] StormDrains = { "storm.pipe_300", "storm.pipe_400", "storm.pipe_600", "storm.pipe_800", "storm.pipe_1000", "storm.pipe_1500" };
        public static readonly string[] StormOutlets = { "storm.outfall", "storm.basin", "storm.pump" };
        public static readonly string[] GasMains = { "gas.pipe_63", "gas.pipe_110", "gas.pipe_200", "gas.steel_300" };
        public static readonly string[] GasConnections = { "gas.city_gate" };
        public static readonly string[] GasRegulators = { GasPressure.RegulatorTypeId };   // between the pipeline and the mains (issue #254)
        public static readonly string[] GasWellheads = { GasWells.TypeId };   // gas from the map's own deposits (issue #256)
        public static readonly string[] GasLngTerminals = { Regasification.TypeId };   // LNG from the tankers (issue #428)
        public static readonly string[] FibreCables = { "fibre.cable_96", "fibre.cable_288" };
        public static readonly string[] FibreExchanges = { "fibre.exchange" };
        public static readonly string[] CopperCables = { "copper.cable_100", "copper.cable_600", "copper.overhead_20" };
        public static readonly string[] CopperExchanges = { "copper.exchange" };
        public static readonly string[] CoaxCables = { "coax.cable", "coax.trunk" };
        public static readonly string[] CoaxHeadends = { "coax.headend" };
        public static readonly string[] TvTransmitters = { "radio.tv_transmitter" };
        public static readonly string[] MobileMasts = { "radio.cell_mast", "radio.small_cell" };
        public static readonly string[] HeatPipes = { "heat.pipe_100", "heat.pipe_200", "heat.pipe_300", "heat.pipe_400" };
        public static readonly string[] HeatPlants = { "heat.boiler_plant", "heat.biomass_plant", WasteHeat.ExchangerTypeId };
        public static readonly ushort[] GasModules = { 110, 63, 200 };
        public static readonly ushort[] FibreModules = { 1, 288 };
        public static readonly ushort[] CopperModules = { 100, 600 };
        public static readonly ushort[] CoaxModules = { 500, 5_000 };
        public static readonly ushort[] HeatModules = { 200, 100 };
        public static readonly ushort[] SewerModules = { 300, 200, 400, 600 };
        public static readonly ushort[] StormModules = { 400, 300, 600, 800 };

        /// <summary>The sizes a utility can be laid under roads in, first the usual one.</summary>
        public static ushort[] ModuleSizes(UtilityKind kind) => kind switch
        {
            UtilityKind.Power => PowerModules,
            UtilityKind.Sewage => SewerModules,
            UtilityKind.Storm => StormModules,
            UtilityKind.Gas => GasModules,
            UtilityKind.Fibre => FibreModules,
            UtilityKind.Copper => CopperModules,
            UtilityKind.Coax => CoaxModules,
            UtilityKind.Heating => HeatModules,
            _ => WaterModules,
        };

        /// <summary>The map mode that goes with a utility.</summary>
        public static UtilityOverlay OverlayOf(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => UtilityOverlay.Water,
            UtilityKind.Sewage => UtilityOverlay.Sewage,
            UtilityKind.Storm => UtilityOverlay.Storm,
            UtilityKind.Gas => UtilityOverlay.Gas,
            UtilityKind.Fibre => UtilityOverlay.Fibre,
            UtilityKind.Copper or UtilityKind.Coax or UtilityKind.Radio => UtilityOverlay.Telecom,
            UtilityKind.Heating => UtilityOverlay.Heating,
            _ => UtilityOverlay.Power,
        };

        readonly System.Collections.Generic.Dictionary<object, int> m_Picked = new System.Collections.Generic.Dictionary<object, int>();
        object m_Family;

        /// <summary>Turns on a family of lines or facilities at the variant last used in it.</summary>
        public void SelectFamily(string[] family)
        {
            m_Picked.TryGetValue(family, out int i);
            string id = family[i];
            if (UtilityCatalog.Line(id) != null) SelectLine(id);
            else if (UtilityGalleries.Type(id) != null) SelectGallery(id);
            else SelectFacility(id);
            m_Family = family;
        }

        public void SelectModuleFamily(UtilityKind kind)
        {
            ushort[] family = ModuleSizes(kind);
            m_Picked.TryGetValue(family, out int i);
            SelectModule(kind, family[i]);
            m_Family = family;
        }

        public bool InFamily(object family) => CurrentMode != Mode.None && ReferenceEquals(m_Family, family);

        /// <summary>
        /// Picks the line or facility type of something standing in the city
        /// (the pick key, issue #694): its family at that variant, so [ and ]
        /// go on from it, and a facility's heading (radians).
        /// </summary>
        public void PickType(string id, float yaw = 0f)
        {
            foreach (string[] family in new[]
            {
                OverheadLines, Cables, Transformers, Connections, Plants, WindTurbines, WindArrayCables, WindSubstations, WindSubstationsMv,
                Mains, WaterSources, WaterTreatment, Storage, Pumps, Demand,
                Sewers, Treatment, LiftStations, RisingMains, StormDrains, StormOutlets, GasMains, GasConnections, GasRegulators, GasWellheads,
                GasLngTerminals, FibreCables, FibreExchanges, CopperCables, CopperExchanges, CoaxCables, CoaxHeadends, TvTransmitters, MobileMasts,
                HeatPipes, HeatPlants,
            })
            {
                int i = System.Array.IndexOf(family, id);
                if (i < 0) continue;
                m_Picked[family] = i;
                SelectFamily(family);
                m_Yaw = yaw;
                return;
            }

            // A type no menu family lists (a package's own).
            if (UtilityCatalog.Line(id) != null) SelectLine(id);
            else SelectFacility(id);
            m_Yaw = yaw;
        }

        void Cycle(int direction)
        {
            if (m_Family == null)
            {
                return;
            }

            m_Picked.TryGetValue(m_Family, out int i);
            int count = m_Family is string[] ids ? ids.Length : ((ushort[])m_Family).Length;
            m_Picked[m_Family] = (i + direction + count) % count;
            if (m_Family is string[] f) SelectFamily(f);
            else SelectModuleFamily(ModuleKind);
        }

        // ------------------------------------------------------------------ selection (HUD and keys)

        public void SelectLine(string id)
        {
            LineType type = UtilityCatalog.Line(id);
            if (type == null)
            {
                return;
            }

            Enter(Mode.Line, id, type.Kind);
        }

        public void SelectFacility(string id)
        {
            FacilityType type = UtilityCatalog.Facility(id);
            if (type != null && type.SolarSite)
            {
                Enter(Mode.SolarSite, id, UtilityKind.Power);   // drawn, not placed (issue #42)
            }
            else if (type != null)
            {
                Enter(Mode.Facility, id, type.Kind == UtilityKind.None ? UtilityKind.Power : type.Kind);
            }
        }

        /// <summary>Building utility galleries (walk-through tunnels for pipes and cables), click to click.</summary>
        public void SelectGallery(string id)
        {
            if (UtilityGalleries.Type(id) != null)
            {
                Enter(Mode.Gallery, id, UtilityKind.Power);
            }
        }

        public void SelectModule(UtilityKind kind, ushort rating)
        {
            ModuleKind = kind;
            ModuleRating = rating;
            Enter(Mode.RoadModule, null, kind);
        }

        public void SelectRemove() => Enter(Mode.Remove, null, UtilityView.Overlay switch
        {
            UtilityOverlay.Water => UtilityKind.Water,
            UtilityOverlay.Sewage => UtilityKind.Sewage,
            UtilityOverlay.Storm => UtilityKind.Storm,
            UtilityOverlay.Gas => UtilityKind.Gas,
            UtilityOverlay.Fibre => UtilityKind.Fibre,
            UtilityOverlay.Telecom => UtilityKind.Copper,
            UtilityOverlay.Heating => UtilityKind.Heating,
            _ => UtilityKind.Power,
        });

        public void Leave()
        {
            if (CurrentMode != Mode.None)
            {
                UtilityView.Overlay = UtilityOverlay.Off;
            }

            CurrentMode = Mode.None;
            TypeId = null;
            m_HasStart = false;
            m_Corners.Clear();
            m_RedrawAt = null;
        }

        /// <summary>Is this exact tool on? For the HUD's button states.</summary>
        public bool Is(Mode mode, string id = null) => CurrentMode == mode && (id == null || TypeId == id);

        public bool IsModule(UtilityKind kind, ushort rating) => CurrentMode == Mode.RoadModule && ModuleKind == kind && ModuleRating == rating;

        void Enter(Mode mode, string id, UtilityKind kind)
        {
            CurrentMode = mode;
            TypeId = id;
            m_Family = null;
            m_HasStart = false;
            m_Corners.Clear();
            m_RedrawAt = null;
            LastMessage = null;
            UtilityView.Overlay = OverlayOf(kind);
            ToolCoordinator.Activate(this);
        }

        // ------------------------------------------------------------------ input

        void Update()
        {
            CollectResult();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null)
            {
                return;
            }

            if (keyboard.digit9Key.wasPressedThisFrame) SelectFamily(OverheadLines);
            if (keyboard.digit0Key.wasPressedThisFrame) SelectFamily(Mains);
            if (CurrentMode == Mode.None)
            {
                m_HasHover = false;
                return;
            }

            if (keyboard.rKey.wasPressedThisFrame) m_Yaw += math.radians(15f);
            if (keyboard.leftBracketKey.wasPressedThisFrame) Cycle(-1);
            if (keyboard.rightBracketKey.wasPressedThisFrame) Cycle(1);

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (m_HasStart) m_HasStart = false;
                else if (m_Corners.Count > 0)
                {
                    m_Corners.Clear();   // start the site again
                    m_RedrawAt = null;
                }
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            m_HasHover = false;
            Vector2 pointer = mouse.position.ReadValue();
            if (world == null || !world.IsCreated || ToolCoordinator.IsOverPanel(pointer) || !TryGround(pointer, out float3 ground))
            {
                return;
            }

            EntityManager em = world.EntityManager;
            m_HasHover = true;
            m_Hover = ground;
            m_Reason = null;
            bool editor = GameSession.IsScenarioEditor;

            switch (CurrentMode)
            {
                case Mode.Line:
                {
                    LineType type = UtilityCatalog.Line(TypeId);
                    m_Hover = UtilityEditor.SnapLineEnd(em, ground, type.Kind, type.Rating, out _);
                    m_Reason = m_HasStart ? UtilityEditor.PreviewLine(em, type, m_Start, m_Hover, editor, AsState) : null;
                    m_Valid = m_Reason == null;
                    if (mouse.leftButton.wasPressedThisFrame)
                    {
                        if (!m_HasStart)
                        {
                            m_Start = m_Hover;
                            m_HasStart = true;
                        }
                        else if (m_Valid)
                        {
                            Send(new BuildUtilityLineCommand(TypeId, m_Start, m_Hover) { AsState = AsState });
                            m_Start = m_Hover;   // keep drawing from here
                        }
                    }

                    break;
                }

                case Mode.Facility:
                {
                    FacilityType type = UtilityCatalog.Facility(TypeId);
                    m_Reason = UtilityEditor.PreviewFacility(em, type, ground, editor, AsState);
                    m_Valid = m_Reason == null;
                    if (mouse.leftButton.wasPressedThisFrame && m_Valid)
                    {
                        Send(new PlaceUtilityFacilityCommand(TypeId, ground, m_Yaw) { AsState = AsState });
                    }

                    break;
                }

                case Mode.RoadModule:
                {
                    Entity segment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.HalfWidth + 4f, out _);
                    m_Reason = segment == Entity.Null ? Translations.Mark("No road here.")
                        : UtilityEditor.CheckRoadModule(em, ground, ModuleKind, ModuleRating, !keyboard.shiftKey.isPressed, editor, AsState);
                    m_Valid = m_Reason == null;
                    if (!mouse.leftButton.isPressed)
                    {
                        m_LastModuleSegment = Entity.Null;
                    }
                    else if (m_Valid && segment != m_LastModuleSegment)
                    {
                        // Dragging lays the cable or main along every road the cursor passes over.
                        Send(new LayRoadUtilityCommand(ground, ModuleKind, ModuleRating, !keyboard.shiftKey.isPressed) { AsState = AsState });
                        m_LastModuleSegment = segment;
                    }

                    break;
                }

                case Mode.Remove:
                {
                    bool utility = UtilityEditor.FindFacility(em, ground, 4f) != Entity.Null || UtilityEditor.FindLine(em, ground, 8f) != Entity.Null;
                    bool gallery = !utility && UtilityGalleryEditor.Find(em, ground, 6f) != Entity.Null;
                    // The state's lines and facilities are not the town's to take out (issue #818): said before the click.
                    m_Reason = utility ? UtilityEditor.CheckRemove(em, ground, 8f, editor, AsState) : null;
                    m_Valid = (utility || gallery) && m_Reason == null;
                    if (mouse.leftButton.wasPressedThisFrame && m_Valid)
                    {
                        Send(utility ? new RemoveUtilityCommand(ground) { AsState = AsState } : (ISimCommand)new RemoveUtilityGalleryCommand(ground));
                    }

                    break;
                }

                case Mode.Gallery:
                {
                    GalleryType type = UtilityGalleries.Type(TypeId);
                    m_Hover = UtilityGalleryEditor.SnapEnd(em, ground);
                    m_GalleryCost = 0;
                    m_Reason = m_HasStart ? UtilityGalleryEditor.Check(em, type, m_Start, m_Hover, editor, out m_GalleryCost) : null;
                    m_Valid = m_Reason == null;
                    if (mouse.leftButton.wasPressedThisFrame)
                    {
                        if (!m_HasStart)
                        {
                            m_Start = m_Hover;
                            m_HasStart = true;
                        }
                        else if (m_Valid)
                        {
                            Send(new BuildUtilityGalleryCommand(TypeId, m_Start, m_Hover));
                            m_Start = m_Hover;   // keep going from here
                        }
                    }

                    break;
                }

                case Mode.SolarSite:
                {
                    // Click the corners; the first corner again (or Enter) closes the site. A first click
                    // inside a standing plant redraws that plant's site and lays its panels out again.
                    bool closes = m_Corners.Count >= 3 && math.distance(ground.xz, m_Corners[0].xz) < 10f;
                    m_Reason = m_Corners.Count >= 2 ? SiteOutlineReason(closes ? null : (float3?)ground) : null;
                    m_Valid = m_Reason == null;
                    if (m_Corners.Count >= 3 && ((closes && mouse.leftButton.wasPressedThisFrame) || keyboard.enterKey.wasPressedThisFrame))
                    {
                        if (SiteOutlineReason(null) is string why)
                        {
                            LastMessage = Translations.T(why);
                        }
                        else
                        {
                            Send(new BuildSolarPlantCommand(SiteOutline(null), m_RedrawAt));
                            m_Corners.Clear();
                            m_RedrawAt = null;
                        }
                    }
                    else if (mouse.leftButton.wasPressedThisFrame)
                    {
                        if (m_Corners.Count == 0)
                        {
                            m_RedrawAt = SolarPlants.FindAt(em, ground.xz) != Entity.Null ? ground.xz : (float2?)null;
                        }

                        m_Corners.Add(ground);
                    }

                    break;
                }
            }
        }

        /// <summary>The site drawn so far, with the cursor as its next corner when given.</summary>
        float2[] SiteOutline(float3? next)
        {
            var outline = new float2[m_Corners.Count + (next.HasValue ? 1 : 0)];
            for (int i = 0; i < m_Corners.Count; i++)
            {
                outline[i] = m_Corners[i].xz;
            }

            if (next.HasValue)
            {
                outline[outline.Length - 1] = next.Value.xz;
            }

            return outline;
        }

        /// <summary>Why the site drawn so far (and the cursor) cannot close, from its outline alone; null when it can.</summary>
        string SiteOutlineReason(float3? next)
        {
            float2[] outline = SiteOutline(next);
            if (outline.Length < 3)
            {
                return null;
            }

            SiteArrays(outline, out double[] xs, out double[] zs);
            return SolarFarm.CheckOutline(xs, zs);
        }

        static void SiteArrays(float2[] outline, out double[] xs, out double[] zs)
        {
            xs = new double[outline.Length];
            zs = new double[outline.Length];
            for (int i = 0; i < outline.Length; i++)
            {
                xs[i] = outline[i].x;
                zs[i] = outline[i].y;
            }
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
        }

        /// <summary>Picks up what the last command said once the simulation applied it.</summary>
        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case BuildUtilityLineCommand line when line.Built != Entity.Null || line.Reason != null:
                    LastMessage = (line.Reason != null ? Translations.T(line.Reason) : null) ?? (line.CostCents > 0 ? DisplayUnits.Money(line.CostCents / 100.0) : null);
                    m_Pending = null;
                    break;
                case BuildUtilityGalleryCommand gallery when gallery.Built != Entity.Null || gallery.Reason != null:
                    LastMessage = (gallery.Reason != null ? Translations.T(gallery.Reason) : null) ?? (gallery.CostCents > 0 ? DisplayUnits.Money(gallery.CostCents / 100.0) : null);
                    m_Pending = null;
                    break;
                case RemoveUtilityGalleryCommand removeGallery when removeGallery.Removed || removeGallery.Reason != null:
                    LastMessage = removeGallery.Reason != null ? Translations.T(removeGallery.Reason) : null;
                    m_Pending = null;
                    break;
                case PlaceUtilityFacilityCommand place when place.Placed != Entity.Null || place.Reason != null:
                    LastMessage = (place.Reason != null ? Translations.T(place.Reason) : null) ?? (place.CostCents > 0 ? DisplayUnits.Money(place.CostCents / 100.0) : null);
                    m_Pending = null;
                    break;
                case BuildSolarPlantCommand solar when solar.Built != Entity.Null || solar.Reason != null:
                    LastMessage = solar.Reason != null ? Translations.T(solar.Reason)
                        : Translations.T("{0} panels, {1} MW at peak. Join its transformer to a 15 kV line.", DisplayUnits.Count(solar.Panels),
                            DisplayUnits.Number(solar.Panels * (double)SolarFarm.PanelWatts / 1_000_000.0, "0.0"))
                          + (solar.CostCents > 0 ? " " + DisplayUnits.Money(solar.CostCents / 100.0) : string.Empty);
                    m_Pending = null;
                    break;
            }
        }

        static bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null)
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (MapSession.HasMap)
            {
                if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
                {
                    return false;
                }

                point = new float3(hit.x, 0f, hit.z);
                return true;
            }

            if (math.abs(ray.direction.y) < 1e-4f)
            {
                return false;
            }

            float distance = -ray.origin.y / ray.direction.y;
            if (distance < 0f)
            {
                return false;
            }

            Vector3 p = ray.origin + ray.direction * distance;
            point = new float3(p.x, 0f, p.z);
            return true;
        }

        // ------------------------------------------------------------------ preview

        void LateUpdate()
        {
            if (!m_HasHover || CurrentMode == Mode.None)
            {
                return;
            }

            m_Builder.Clear();
            int bucket = m_Valid ? 0 : 1;
            switch (CurrentMode)
            {
                case Mode.Line:
                    if (m_HasStart)
                    {
                        LineType type = UtilityCatalog.Line(TypeId);
                        if (type.Overhead)
                        {
                            // The poles and the sagging wire just as the built line will stand and hang.
                            UtilityView.AddOverheadLine(m_Builder, bucket, m_Start, m_Hover, type.Rating, UtilityView.OverheadHeight(type.Rating),
                                bucket, 0.6f, true);
                        }
                        else
                        {
                            m_Builder.AddRibbon(bucket, m_Start, m_Hover, 1.5f, 0.8f);
                        }
                        m_Builder.AddDisc(2, m_Start, 4f, 0.9f);
                    }

                    m_Builder.AddDisc(2, m_Hover, 4f, 0.9f);
                    break;
                case Mode.Gallery:
                    if (m_HasStart)
                    {
                        GalleryType type = UtilityGalleries.Type(TypeId);
                        m_Builder.AddRibbon(bucket, m_Start, m_Hover, type?.OuterWidth ?? 3f, 0.8f);
                        m_Builder.AddDisc(2, m_Start, 4f, 0.9f);
                    }

                    m_Builder.AddDisc(2, m_Hover, 4f, 0.9f);
                    break;
                case Mode.Facility:
                {
                    FacilityType type = UtilityCatalog.Facility(TypeId);
                    // An offshore turbine over land is greyed (the hint says it needs open water) and stays the one chosen.
                    bool needsWater = WindFarms.IsOffshore(type) && MapSession.HasMap && !MapSession.Current.IsWater(m_Hover.xz);
                    m_Builder.AddBox(needsWater ? GreyBucket : bucket, m_Hover, m_Yaw,
                        new float3(type.Size, math.min(6f, UtilityView.FacilityHeight(type)), type.Size));
                    break;
                }
                case Mode.SolarSite:
                {
                    // The fence drawn so far, on to the cursor, and back to the first corner.
                    for (int i = 0; i + 1 < m_Corners.Count; i++)
                    {
                        m_Builder.AddRibbon(0, m_Corners[i], m_Corners[i + 1], 0.8f, 0.6f);
                    }

                    if (m_Corners.Count > 0)
                    {
                        m_Builder.AddRibbon(bucket, m_Corners[m_Corners.Count - 1], m_Hover, 0.8f, 0.6f);
                        if (m_Corners.Count >= 2)
                        {
                            m_Builder.AddRibbon(2, m_Hover, m_Corners[0], 0.5f, 0.6f);
                        }
                    }

                    foreach (float3 c in m_Corners)
                    {
                        m_Builder.AddDisc(2, c, 3f, 0.9f);
                    }

                    m_Builder.AddDisc(bucket, m_Hover, 3f, 0.9f);
                    break;
                }
                default:
                    m_Builder.AddDisc(bucket, m_Hover, 8f, 1f);
                    break;
            }

            m_Builder.ToMesh(m_Mesh);
            Material[] materials = { m_Ok, m_No, m_Snap, m_Grey };
            for (int i = 0; i < Buckets; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>A line type's name in the player's language.</summary>
        public static string LineName(LineType type) =>
            type == null ? string.Empty : type.NameArgument != 0 ? Translations.T(type.Name, type.NameArgument) : Translations.T(type.Name);

        /// <summary>
        /// The wind farms in a line (issue #43): the farm under the cursor, by
        /// its substation, or all of them together.
        /// </summary>
        string DescribeWindFarms()
        {
            WindFarmSummary farm = default;
            int farms = 0;
            World world = World.DefaultGameObjectInjectionWorld;
            Entity hovered = m_HasHover && world != null && world.IsCreated ? UtilityEditor.FindFacility(world.EntityManager, m_Hover, 30f) : Entity.Null;
            if (hovered != Entity.Null && UtilityStatus.WindFarms.TryGetValue(hovered, out WindFarmSummary one))
            {
                return Translations.T("This wind farm: {0} turbines, {1} now of {2}.", one.Turbines, Megawatts(one.OutputWatts), Megawatts(one.RatedWatts));
            }

            foreach (WindFarmSummary s in UtilityStatus.WindFarms.Values)
            {
                farms++;
                farm.Turbines += s.Turbines;
                farm.OutputWatts += s.OutputWatts;
                farm.RatedWatts += s.RatedWatts;
            }

            return Translations.T("Wind farms: {0}, with {1} turbines cabled to them, {2} now of {3}.", farms, farm.Turbines, Megawatts(farm.OutputWatts), Megawatts(farm.RatedWatts));
        }

        static string Megawatts(long watts) => $"{watts / 1_000_000.0:0.0} MW";

        /// <summary>What a wind farm needs before it gives any power, said with each of its parts.</summary>
        static string WindFarmNeeds() => Translations.T(
            "A wind farm needs its turbines joined by array cable to a wind farm substation, and the substation joined to the grid by a 60 kV line (30/60 kV) or a 15 kV line (30/15 kV).");

        /// <summary>One line for the HUD: what to do now, and why the cursor spot is refused.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Line:
                    what = (m_HasStart ? Translations.T("Click where the line goes next. Esc to stop.") : Translations.T("Click where the line starts."))
                           + " " + LineName(UtilityCatalog.Line(TypeId));
                    if (TypeId == WindFarms.ArrayCableId)
                    {
                        what += "\n" + WindFarmNeeds() + "\n" + DescribeWindFarms();
                    }

                    break;
                case Mode.Facility:
                    what = Translations.T("Click to place. R turns it.") + " " + (UtilityCatalog.Facility(TypeId) is FacilityType f ? Translations.T(f.Name) : string.Empty);
                    if (UtilityCatalog.Facility(TypeId) is FacilityType windPart && (WindFarms.IsTurbine(windPart) || WindFarms.IsSubstation(windPart)))
                    {
                        what += "\n" + WindFarmNeeds() + "\n" + DescribeWindFarms();
                    }

                    if (UtilityCatalog.Facility(TypeId) is FacilityType contested && !GameSession.IsScenarioEditor && !AsState &&
                        !GameSetup.Current.Has(Cheats.GodModeGovernment) && Core.Politics.ContestedProjects.Listed(Core.Politics.ContestedProjects.OfUtility(contested.Id)))
                    {
                        what += "\n" + Translations.T("A contested project: it goes to politics for consent before it is built.");   // issue #315
                    }

                    break;
                case Mode.RoadModule:
                    what = ModuleKind switch
                    {
                        UtilityKind.Power => Translations.T("Click or drag along roads to lay a cable under them (Shift takes it out)."),
                        UtilityKind.Sewage => Translations.T("Click or drag along roads to lay a sewer under them (Shift takes it out). Sewage runs downhill."),
                        UtilityKind.Storm => Translations.T("Click or drag along roads to lay a storm drain under them (Shift takes it out). Rain runs downhill."),
                        UtilityKind.Gas => Translations.T("Click or drag along roads to lay a gas main under them (Shift takes it out)."),
                        UtilityKind.Fibre => Translations.T("Click or drag along roads to lay fibre ducts under them (Shift takes them out)."),
                        UtilityKind.Copper => Translations.T("Click or drag along roads to lay telephone cables under them (Shift takes them out)."),
                        UtilityKind.Coax => Translations.T("Click or drag along roads to lay cable television cable under them (Shift takes it out)."),
                        UtilityKind.Heating => Translations.T("Click or drag along roads to lay district heating pipes under them (Shift takes them out)."),
                        _ => Translations.T("Click or drag along roads to lay a water main under them (Shift takes it out)."),
                    } + " " + (ModuleKind == UtilityKind.Power ? UtilityCatalog.Voltage(ModuleRating) : LineName(UtilityCatalog.ForModule(ModuleKind, ModuleRating)));
                    break;
                case Mode.Remove:
                    what = Translations.T("Click a utility facility, line or gallery to remove it.");
                    break;
                case Mode.Gallery:
                {
                    GalleryType type = UtilityGalleries.Type(TypeId);
                    what = (m_HasStart ? Translations.T("Click where the gallery goes next. Esc to stop.") : Translations.T("Click where the utility gallery starts."))
                           + " " + (type != null ? Translations.T(type.Name) : string.Empty);
                    if (type != null)
                    {
                        what += " " + Translations.T("Lines drawn along it are laid inside, for a third of a trench.");
                    }

                    if (m_HasStart && m_Valid && m_GalleryCost > 0)
                    {
                        what += " " + DisplayUnits.Money(m_GalleryCost / 100.0);
                    }

                    break;
                }
                case Mode.SolarSite:
                {
                    what = m_Corners.Count == 0
                        ? Translations.T("Click the corners of the solar plant's site, next to a road; start inside a plant to redraw its site.")
                        : Translations.T("Click the next corner; click the first corner again or press Enter to finish. Esc starts again.");
                    what += " " + (UtilityCatalog.Facility(TypeId) is FacilityType solar ? Translations.T(solar.Name) : string.Empty);
                    if (m_RedrawAt.HasValue)
                    {
                        what += " " + Translations.T("Redrawing this plant's site lays its panels out again.");
                    }

                    if (m_Corners.Count >= 2 && m_HasHover)
                    {
                        SiteArrays(SiteOutline(m_Hover), out double[] xs, out double[] zs);
                        what += " " + DisplayUnits.Area(SolarFarm.Area(xs, zs));
                    }

                    break;
                }
                default:
                    return null;
            }

            if (m_Family != null && !(m_Family is System.Array variants && variants.Length < 2))
            {
                what += " " + Translations.T("[ and ] change the size or type.");
            }

            string extra = m_HasHover && !m_Valid && m_Reason != null ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
