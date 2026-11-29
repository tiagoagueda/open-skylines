using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Zoning: paint zones inside what the land-use plan allows, remove
    /// zoning, start a building on a plot, demolish one. Zoning and removing
    /// work with a brush, a dragged rectangle, a strip along a road or a
    /// whole block (<see cref="ZoneShape"/>, issue #687). While it is on, the
    /// zoning is shown over the ground and the plots near the pointer are
    /// outlined. Acts only through commands.
    /// </summary>
    public sealed partial class ZoningTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Paint,
            Erase,
            Place,
            Demolish,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary>Zone painted in <see cref="Mode.Paint"/>.</summary>
        public string ZoneId { get; private set; }

        public float Radius { get; private set; } = 24f;
        public bool HasHover { get; private set; }
        public float3 Hover { get; private set; }

        /// <summary>The plot under the pointer, if any.</summary>
        public Plot? HoverPlot { get; private set; }

        const float OutlineRange = 250f;

        Mesh m_OutlineMesh;
        Mesh m_BrushMesh;
        Material m_OutlineMaterial;
        Material m_HoverMaterial;
        Material m_BrushMaterial;
        readonly RoadMeshBuilder m_Ring = new RoadMeshBuilder();
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<int> m_Lines = new List<int>();
        readonly List<int> m_Hovered = new List<int>();
        float2 m_LastPaint = new float2(float.NaN);

        void Awake()
        {
            m_OutlineMesh = new Mesh { name = "Plot outlines" };
            m_BrushMesh = new Mesh { name = "Zoning brush" };
            m_OutlineMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
            m_HoverMaterial = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_BrushMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;

        void OnDestroy()
        {
            Destroy(m_OutlineMesh);
            Destroy(m_BrushMesh);
            DestroyAreaMesh();
        }

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && CurrentMode != Mode.None) SetMode(Mode.None);
        }

        public bool IsOn(Mode mode, string zoneId = null) =>
            CurrentMode == mode && (mode != Mode.Paint || zoneId == null || zoneId == ZoneId);

        /// <summary>Turns a mode on (or the tool off with <see cref="Mode.None"/>).</summary>
        public void SetMode(Mode mode, string zoneId = null)
        {
            CurrentMode = mode;
            ZoneId = mode == Mode.Paint ? zoneId : null;
            m_LastPaint = new float2(float.NaN);
            ResetArea();
            if (mode != Mode.None)
            {
                ToolCoordinator.Activate(this);
                LandUseTool landUse = FindAnyObjectByType<LandUseTool>();
                if (landUse != null && landUse.Shown) landUse.Show(false);
                ShowZoning(true);
            }
            else
            {
                ShowZoning(false);
            }
        }

        /// <summary>Toggles a mode: on, or off when it is already on.</summary>
        public void Toggle(Mode mode, string zoneId = null) => SetMode(IsOn(mode, zoneId) ? Mode.None : mode, zoneId);

        public bool ZoningShown => MapSession.HasMap && TerrainRenderer.Overlay == MapSession.Current.Zoning;

        /// <summary>Shows or hides the zoning over the ground (also used by the zoning map mode).</summary>
        public void ShowZoning(bool shown)
        {
            if (shown && MapSession.HasMap)
            {
                TerrainRenderer.Overlay = MapSession.Current.Zoning;
                TerrainRenderer.OverlayColours = ZoneColour;
            }
            else if (ZoningShown)
            {
                TerrainRenderer.Overlay = null;
            }
        }

        public static Color32 ZoneColour(byte value)
        {
            ZoneRules zone = ZoneCatalog.FromValue(value);
            if (zone == null) return new Color32(0, 0, 0, 0);
            uint rgb = zone.Colour;
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        public string Hint()
        {
            switch (CurrentMode)
            {
                case Mode.Paint:
                    ZoneRules zone = ZoneCatalog.Find(ZoneId);
                    string name = zone != null ? Translations.T(zone.Name) : ZoneId;
                    string rules = zone == null || !zone.AllowsBuildings ? string.Empty
                        : "\n" + Translations.T("Up to {0} high, floor area {1}× the plot, {2} of the plot covered.",
                            DisplayUnits.Length(zone.MaxHeight), zone.MaxFloorAreaRatio.ToString("0.##"), (zone.MaxSiteCoverage * 100f).ToString("0") + " %");
                    return (Shape == ZoneShape.Brush
                        ? Translations.T("{0}: hold the left button to paint where the land-use plan allows. [ and ] change the brush.", name)
                        : name + ": " + AreaHint()) + rules;
                case Mode.Erase:
                    return Shape == ZoneShape.Brush
                        ? Translations.T("Hold the left button to remove zoning. Buildings stay.")
                        : Translations.T("Remove zoning (buildings stay).") + " " + AreaHint();
                case Mode.Place:
                    return HoverPlot.HasValue
                        ? Translations.T("Click to start a building on this plot ({0} by {1}).",
                            DisplayUnits.Length(HoverPlot.Value.Frontage), DisplayUnits.Length(HoverPlot.Value.Depth))
                        : Translations.T("Point at a free plot along a road in a zone.");
                case Mode.Demolish:
                    return Translations.T("Click a building or building site to demolish it.");
                default:
                    return null;
            }
        }

        void Update()
        {
            HasHover = false;
            HoverPlot = null;
            if (CurrentMode == Mode.None || !MapSession.HasMap) return;
            if (!ZoningShown) ShowZoning(true);

            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (mouse == null) return;
            if (keyboard != null)
            {
                if (keyboard.escapeKey.wasPressedThisFrame) { if (!CancelDrag()) SetMode(Mode.None); return; }
                if (Shape == ZoneShape.Strip)
                {
                    if (keyboard.leftBracketKey.wasPressedThisFrame) StepStripDepth(false);
                    if (keyboard.rightBracketKey.wasPressedThisFrame) StepStripDepth(true);
                }
                else
                {
                    if (keyboard.leftBracketKey.wasPressedThisFrame) Radius = math.max(8f, Radius / 1.25f);
                    if (keyboard.rightBracketKey.wasPressedThisFrame) Radius = math.min(PaintZoneCommand.MaxRadius, Radius * 1.25f);
                }
            }

            if (mouse.rightButton.wasPressedThisFrame) { if (!CancelDrag()) SetMode(Mode.None); return; }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            HasHover = true;
            Hover = hit;

            PlotLayout layout = Plots();
            if (layout != null)
            {
                int index = layout.PlotAt(hit.xz);
                if (index >= 0) HoverPlot = layout.Plots[index];
                bool free = index >= PlotService.OccupiedCount;
                if (CurrentMode == Mode.Place && !free) HoverPlot = null;
            }

            switch (CurrentMode)
            {
                case Mode.Paint:
                case Mode.Erase:
                    if (Shape != ZoneShape.Brush)
                    {
                        UpdateArea(mouse, hit.xz);
                        break;
                    }

                    if (mouse.leftButton.isPressed && (float.IsNaN(m_LastPaint.x) || math.distance(m_LastPaint, hit.xz) > Radius * 0.3f))
                    {
                        CommandQueue.Enqueue(new PaintZoneCommand(hit.xz, Radius, CurrentMode == Mode.Paint ? ZoneId : null));
                        m_LastPaint = hit.xz;
                    }

                    if (!mouse.leftButton.isPressed) m_LastPaint = new float2(float.NaN);
                    break;
                case Mode.Place:
                    if (mouse.leftButton.wasPressedThisFrame && HoverPlot.HasValue)
                        CommandQueue.Enqueue(new PlaceBuildingCommand(HoverPlot.Value.Area.Centre));
                    break;
                case Mode.Demolish:
                    if (mouse.leftButton.wasPressedThisFrame)
                        CommandQueue.Enqueue(new DemolishBuildingCommand(hit.xz));
                    break;
            }
        }

        static PlotLayout Plots()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world == null || !world.IsCreated ? null : PlotService.Get(world.EntityManager, MapSession.Current);
        }

        void LateUpdate()
        {
            if (!HasHover || CurrentMode == Mode.None) return;
            TerrainMap map = MapSession.Current;

            if ((CurrentMode == Mode.Paint || CurrentMode == Mode.Erase) && Shape != ZoneShape.Brush)
            {
                DrawArea(map);
            }
            else if (CurrentMode == Mode.Paint || CurrentMode == Mode.Erase)
            {
                m_Ring.Clear();
                m_Ring.AddRing(Hover, Radius, math.max(1f, Radius * 0.04f), 0.6f);
                m_Ring.ToMesh(m_BrushMesh);
                Graphics.RenderMesh(new RenderParams(m_BrushMaterial), m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
            }

            PlotLayout layout = Plots();
            if (layout == null) return;

            // Outline the plots near the pointer; the one under it in another colour.
            m_Vertices.Clear();
            m_Lines.Clear();
            m_Hovered.Clear();
            IReadOnlyList<Plot> plots = layout.Plots;
            for (int i = 0; i < plots.Count; i++)
            {
                Plot p = plots[i];
                if (math.distancesq(p.Area.Centre, Hover.xz) > OutlineRange * OutlineRange) continue;
                bool hovered = HoverPlot.HasValue && HoverPlot.Value.Key == p.Key;
                AddOutline(map, p.Area, hovered ? m_Hovered : m_Lines);
            }

            m_OutlineMesh.Clear();
            m_OutlineMesh.indexFormat = m_Vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m_OutlineMesh.SetVertices(m_Vertices);
            m_OutlineMesh.subMeshCount = 2;
            m_OutlineMesh.SetIndices(m_Lines, MeshTopology.Lines, 0, false);
            m_OutlineMesh.SetIndices(m_Hovered, MeshTopology.Lines, 1, false);
            m_OutlineMesh.RecalculateBounds();
            Graphics.RenderMesh(new RenderParams(m_OutlineMaterial), m_OutlineMesh, 0, Matrix4x4.identity);
            Graphics.RenderMesh(new RenderParams(m_HoverMaterial), m_OutlineMesh, 1, Matrix4x4.identity);
        }

        void AddOutline(TerrainMap map, in Rect2 area, List<int> lines)
        {
            System.Span<float2> corners = stackalloc float2[4];
            area.Corners(corners);
            int start = m_Vertices.Count;
            for (int k = 0; k < 4; k++)
            {
                float2 c = corners[k];
                m_Vertices.Add(new Vector3(c.x, map.HeightAt(c) + 0.5f, c.y));
            }

            for (int k = 0; k < 4; k++)
            {
                lines.Add(start + k);
                lines.Add(start + (k + 1) % 4);
            }
        }
    }
}
