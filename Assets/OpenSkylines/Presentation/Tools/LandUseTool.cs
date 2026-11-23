using System;
using OpenSkylines.Core;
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
    /// Shows the land-use plan over the terrain (L); the HUD shows its legend
    /// (<c>LandUseLegend</c>). In the scenario editor (F9) a class can be picked
    /// from the legend and painted;
    /// in a game the plan only changes through politics, which does not exist
    /// yet, so painting is refused there.
    /// </summary>
    public sealed class LandUseTool : MonoBehaviour
    {
        bool m_Shown;
        LandUse? m_Brush;
        float m_Radius = 60f;
        bool m_HasHover;
        float3 m_Hover;
        Mesh m_BrushMesh;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        Material m_BrushMaterial;
        static readonly LandUse[] s_Classes = (LandUse[])Enum.GetValues(typeof(LandUse));

        void Awake()
        {
            m_BrushMesh = new Mesh { name = "Land use brush" };
            m_BrushMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void Start()
        {
            if (Debugging.DevCommandLine.Has("-oslanduse"))
            {
                Show(true);
            }
        }

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Show(false);
        }

        void OnDestroy() => Destroy(m_BrushMesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) m_Brush = null;
        }

        public bool Shown => m_Shown;

        /// <summary>The class being painted (scenario editor), or null.</summary>
        public LandUse? Brush => m_Brush;

        /// <summary>Picks a class to paint, or none; picking makes this the active tool.</summary>
        public void Pick(LandUse? use)
        {
            m_Brush = use;
            if (use != null) ToolCoordinator.Activate(this);
        }

        public void Show(bool shown)
        {
            m_Shown = shown;
            TerrainRenderer.Overlay = shown && MapSession.HasMap ? MapSession.Current.LandUsePlan : null;
            TerrainRenderer.OverlayColours = v => LandUsePlan.Colour((LandUse)v);
            if (!shown) m_Brush = null;
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null) return;

            if (keyboard.lKey.wasPressedThisFrame) Show(!m_Shown);
            if (m_Shown && MapSession.HasMap && TerrainRenderer.Overlay != MapSession.Current.LandUsePlan) Show(true);

            m_HasHover = false;
            if (!m_Shown || m_Brush == null || !MapSession.HasMap) return;
            if (keyboard.escapeKey.wasPressedThisFrame) { m_Brush = null; return; }
            if (keyboard.leftBracketKey.wasPressedThisFrame) m_Radius = math.max(16f, m_Radius / 1.25f);
            if (keyboard.rightBracketKey.wasPressedThisFrame) m_Radius = math.min(1000f, m_Radius * 1.25f);

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out m_Hover)) return;
            m_HasHover = true;

            if (mouse.leftButton.isPressed && GameSession.IsScenarioEditor)
            {
                // The plan belongs to the scenario, not to the simulation state, so
                // the editor paints it directly rather than through a command.
                MapSession.Current.LandUsePlan.Paint(m_Hover.xz, m_Radius, (byte)m_Brush.Value);
            }
        }

        void LateUpdate()
        {
            if (!m_HasHover) return;
            m_Builder.Clear();
            m_Builder.AddRing(m_Hover, m_Radius, math.max(1.5f, m_Radius * 0.03f), 0.6f);
            m_Builder.ToMesh(m_BrushMesh);
            Graphics.RenderMesh(new RenderParams(m_BrushMaterial), m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }

        /// <summary>A bare legend for scenes without the game's HUD; the HUD draws its own (UI/Hud/LandUseLegend.cs).</summary>
        void OnGUI()
        {
            if (!m_Shown || ToolCoordinator.GameUiShowsToolbar)
            {
                return;
            }

            const float width = 220f;
            float height = 100f + s_Classes.Length * 24f;
            var panel = new Rect(Screen.width - width - 10f, 10f, width, height);
            ToolCoordinator.SetPanel(this, panel);
            GUILayout.BeginArea(panel, GUI.skin.box);
            GUILayout.Label("Land-use plan (L to hide)");
            foreach (LandUse use in s_Classes)
            {
                GUILayout.BeginHorizontal();
                Color old = GUI.color;
                GUI.color = LandUsePlan.Colour(use);
                GUILayout.Box(GUIContent.none, GUILayout.Width(16f), GUILayout.Height(16f));
                GUI.color = old;
                bool on = GUILayout.Toggle(m_Brush == use, LandUsePlan.Label(use), GUI.skin.button);
                if (on && m_Brush != use) { m_Brush = use; ToolCoordinator.Activate(this); }
                else if (!on && m_Brush == use) m_Brush = null;
                GUILayout.EndHorizontal();
            }

            GUILayout.Label(GameSession.IsScenarioEditor
                ? "Pick a class and paint; [ ] brush size."
                : "In a game the plan changes only through politics (F9: scenario editor).");
            GUILayout.EndArea();
        }
    }
}
