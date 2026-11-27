using OpenSkylines.Commands;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Presentation.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Districts: shows the district map (each district in its colour over the
    /// ground; the HUD adds the names and the district panel) and paints a
    /// district, or takes land out of every district, with a round brush.
    /// Acts only through commands (<see cref="PaintDistrictCommand"/>).
    /// </summary>
    public sealed class DistrictTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Paint,
            Erase,
        }

        bool m_Shown;
        Mesh m_BrushMesh;
        Material m_BrushMaterial;
        readonly RoadMeshBuilder m_Ring = new RoadMeshBuilder();
        float2 m_LastPaint = new float2(float.NaN);

        public Mode CurrentMode { get; private set; }

        /// <summary>The district the panel shows and the brush paints, or 0.</summary>
        public byte Selected { get; private set; }

        public float Radius { get; private set; } = 40f;
        public bool HasHover { get; private set; }
        public float3 Hover { get; private set; }

        /// <summary>The district under the pointer while the map is shown, or 0.</summary>
        public byte HoverDistrict { get; private set; }

        public bool Shown => m_Shown;

        void Awake()
        {
            m_BrushMesh = new Mesh { name = "District brush" };
            m_BrushMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Show(false);
        }

        void OnDestroy() => Destroy(m_BrushMesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && CurrentMode != Mode.None) SetMode(Mode.None);
        }

        public bool MapShown => MapSession.HasMap && TerrainRenderer.Overlay == MapSession.Current.DistrictCells;

        /// <summary>Shows or hides the district map.</summary>
        public void Show(bool shown)
        {
            m_Shown = shown;
            if (shown && MapSession.HasMap)
            {
                // One map mode at a time: tools that keep their own map up (zoning, the land-use plan) let go.
                ToolCoordinator.Activate(this);
                LandUseTool landUse = FindAnyObjectByType<LandUseTool>();
                if (landUse != null && landUse.Shown) landUse.Show(false);
                TerrainMap map = MapSession.Current;
                TerrainRenderer.Overlay = map.DistrictCells;
                TerrainRenderer.OverlayColours = v => DistrictLayer.Colour(map.Districts, v);
            }
            else if (MapShown)
            {
                TerrainRenderer.Overlay = null;
            }

            if (!shown && CurrentMode != Mode.None) SetMode(Mode.None);
        }

        /// <summary>Picks the district the panel shows (0 for none); a brush that was painting moves to it.</summary>
        public void Select(byte district)
        {
            Selected = district;
            if (CurrentMode == Mode.Paint && district == DistrictSet.None) SetMode(Mode.None);
        }

        /// <summary>Paints <see cref="Selected"/>, takes land out of districts, or stops.</summary>
        public void SetMode(Mode mode)
        {
            if (mode == Mode.Paint && Selected == DistrictSet.None) mode = Mode.None;
            CurrentMode = mode;
            m_LastPaint = new float2(float.NaN);
            if (mode != Mode.None)
            {
                ToolCoordinator.Activate(this);
                if (!m_Shown || !MapShown) Show(true);
            }
        }

        public void Toggle(Mode mode) => SetMode(CurrentMode == mode ? Mode.None : mode);

        public void ResizeBrush(bool larger) =>
            Radius = larger ? math.min(PaintZoneCommand.MaxRadius, Radius * 1.25f) : math.max(16f, Radius / 1.25f);

        void Update()
        {
            HasHover = false;
            HoverDistrict = DistrictSet.None;
            if (!m_Shown || !MapSession.HasMap) return;

            // Another map mode took the ground: the district map is off.
            if (!MapShown)
            {
                m_Shown = false;
                if (CurrentMode != Mode.None) SetMode(Mode.None);
                return;
            }

            if (Selected != DistrictSet.None && !MapSession.Current.Districts.Contains(Selected)) Select(DistrictSet.None);

            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (mouse == null) return;
            if (keyboard != null && CurrentMode != Mode.None)
            {
                if (keyboard.escapeKey.wasPressedThisFrame) { SetMode(Mode.None); return; }
                if (keyboard.leftBracketKey.wasPressedThisFrame) ResizeBrush(false);
                if (keyboard.rightBracketKey.wasPressedThisFrame) ResizeBrush(true);
            }

            if (CurrentMode != Mode.None && mouse.rightButton.wasPressedThisFrame) { SetMode(Mode.None); return; }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            HasHover = true;
            Hover = hit;
            HoverDistrict = DistrictLayer.At(MapSession.Current, hit.xz);

            if (CurrentMode == Mode.None)
            {
                // With no brush, a click on the map picks the district there.
                if (mouse.leftButton.wasPressedThisFrame && HoverDistrict != DistrictSet.None) Select(HoverDistrict);
                return;
            }

            if (mouse.leftButton.isPressed && (float.IsNaN(m_LastPaint.x) || math.distance(m_LastPaint, hit.xz) > Radius * 0.3f))
            {
                CommandQueue.Enqueue(new PaintDistrictCommand(hit.xz, Radius, CurrentMode == Mode.Paint ? Selected : DistrictSet.None));
                m_LastPaint = hit.xz;
            }

            if (!mouse.leftButton.isPressed) m_LastPaint = new float2(float.NaN);
        }

        void LateUpdate()
        {
            if (!HasHover || CurrentMode == Mode.None) return;
            m_Ring.Clear();
            m_Ring.AddRing(Hover, Radius, math.max(1.5f, Radius * 0.03f), 0.6f);
            m_Ring.ToMesh(m_BrushMesh);
            Graphics.RenderMesh(new RenderParams(m_BrushMaterial), m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
