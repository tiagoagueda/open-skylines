using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Reshapes the ground by painting layer 1. Hold the left button to keep
    /// applying the brush. Free in the scenario editor; in a game every stroke
    /// is priced per cubic metre and the running total is shown.
    ///
    /// Keys: 4 raise, 5 lower, 6 flatten (to the height where the stroke
    /// started), 7 smooth, 8 restore the original ground; [ and ] brush size;
    /// F9 switches between scenario editor and game pricing (a stand-in for the
    /// real editor and game modes).
    /// </summary>
    public sealed class TerraformTool : MonoBehaviour
    {
        const float ApplicationsPerSecond = 10f;
        const float MinRadius = 16f;
        const float MaxRadius = 400f;

        bool m_Active;
        TerraformOperation m_Operation = TerraformOperation.Raise;
        float m_Radius = 48f;
        float m_Strength = 1f;

        bool m_HasHover;
        float3 m_Hover;
        float m_FlattenTarget;
        float m_NextApplication;
        TerraformResult m_Estimate;

        Mesh m_BrushMesh;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        Material m_BrushMaterial;
        Rect m_Panel;

        void Awake()
        {
            m_BrushMesh = new Mesh { name = "Terraform Brush" };
            m_BrushMesh.MarkDynamic();
            m_BrushMaterial = CityMaterials.Unlit(new Color(1f, 0.82f, 0.25f));
            // Only switches the editor on: the start menu's Scenario editor, or a loaded save, may already have.
            if (DevCommandLineHas("-oseditor")) GameSession.IsScenarioEditor = true;
        }

        static bool DevCommandLineHas(string flag) => Debugging.DevCommandLine.Has(flag);

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;
        void OnDestroy() => Destroy(m_BrushMesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this)
            {
                m_Active = false;
            }
        }

        public bool IsActive => m_Active;
        public float Radius => m_Radius;

        /// <summary>Volume and cost of one application of the brush where the pointer is.</summary>
        public TerraformResult Estimate => m_Estimate;

        public bool HasHover => m_HasHover;
        public TerraformOperation Operation => m_Operation;

        public void Deactivate() => m_Active = false;

        /// <summary>One step bigger or smaller brush, as the ] and [ keys (the toolbar's terraforming menu uses it too).</summary>
        public void ResizeBrush(bool larger) =>
            m_Radius = larger ? math.min(MaxRadius, m_Radius * 1.25f) : math.max(MinRadius, m_Radius / 1.25f);

        /// <summary>False when a scenario keeps terraforming locked (see Core.Rules.Features.Terraform).</summary>
        public static bool IsUnlocked()
        {
            Unity.Entities.World world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
            return world == null || !world.IsCreated ||
                   OpenSkylines.Core.Rules.RulesStateAccess.IsUnlocked(world.EntityManager, OpenSkylines.Core.Rules.Features.Terraform);
        }

        public void Select(TerraformOperation operation)
        {
            if (!IsUnlocked())
            {
                return;
            }

            m_Operation = operation;
            m_Active = true;
            ToolCoordinator.Activate(this);
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null)
            {
                return;
            }

            bool plain = ToolCoordinator.PlainKeys(keyboard);
            if (plain && keyboard.digit4Key.wasPressedThisFrame) Select(TerraformOperation.Raise);
            if (plain && keyboard.digit5Key.wasPressedThisFrame) Select(TerraformOperation.Lower);
            if (plain && keyboard.digit6Key.wasPressedThisFrame) Select(TerraformOperation.Flatten);
            if (plain && keyboard.digit7Key.wasPressedThisFrame) Select(TerraformOperation.Smooth);
            if (plain && keyboard.digit8Key.wasPressedThisFrame) Select(TerraformOperation.Restore);
            if (keyboard.f9Key.wasPressedThisFrame) GameSession.IsScenarioEditor = !GameSession.IsScenarioEditor;
            if (keyboard.escapeKey.wasPressedThisFrame) m_Active = false;

            m_HasHover = false;
            if (!m_Active || !MapSession.HasMap)
            {
                return;
            }

            if (keyboard.leftBracketKey.wasPressedThisFrame) ResizeBrush(false);
            if (keyboard.rightBracketKey.wasPressedThisFrame) ResizeBrush(true);

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer))
            {
                return;
            }

            Ray ray = camera.ScreenPointToRay(pointer);
            TerrainMap map = MapSession.Current;
            if (!map.Raycast(ray.origin, ray.direction, camera.farClipPlane, out m_Hover))
            {
                return;
            }

            m_HasHover = true;
            TerraformBrush brush = Brush();
            m_Estimate = Terraformer.Estimate(map, brush, GameSession.TerraformContext);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                m_FlattenTarget = m_Hover.y;
                m_NextApplication = 0f;
            }

            if (mouse.leftButton.isPressed && Time.unscaledTime >= m_NextApplication)
            {
                m_NextApplication = Time.unscaledTime + 1f / ApplicationsPerSecond;
                CommandQueue.Enqueue(new TerraformCommand(Brush(), GameSession.TerraformContext));
            }
        }

        TerraformBrush Brush() => new TerraformBrush
        {
            Centre = m_Hover.xz,
            Radius = m_Radius,
            Operation = m_Operation,
            TargetHeight = m_FlattenTarget,
            // Metres per application for raise and lower; a fraction for the others.
            Strength = m_Operation == TerraformOperation.Raise || m_Operation == TerraformOperation.Lower
                ? m_Strength * 0.5f
                : 0.35f,
        };

        void LateUpdate()
        {
            if (!m_HasHover)
            {
                return;
            }

            m_Builder.Clear();
            m_Builder.AddRing(m_Hover, m_Radius, math.max(1.5f, m_Radius * 0.03f), 0.6f);
            m_Builder.AddRing(m_Hover, m_Radius * 0.5f, math.max(0.8f, m_Radius * 0.015f), 0.6f);
            m_Builder.ToMesh(m_BrushMesh);
            var renderParams = new RenderParams(m_BrushMaterial) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }

        void OnGUI()
        {
            if (ToolCoordinator.GameUiShowsToolbar)
            {
                return;
            }

            const float width = 480f;
            const float height = 84f;
            m_Panel = new Rect(10f, Screen.height - 64f - 20f - height, width, height);
            ToolCoordinator.SetPanel(this, m_Panel);

            GUILayout.BeginArea(m_Panel, GUI.skin.box);
            GUILayout.BeginHorizontal();
            OperationButton("4 Raise", TerraformOperation.Raise);
            OperationButton("5 Lower", TerraformOperation.Lower);
            OperationButton("6 Flatten", TerraformOperation.Flatten);
            OperationButton("7 Smooth", TerraformOperation.Smooth);
            OperationButton("8 Restore", TerraformOperation.Restore);
            GUILayout.EndHorizontal();

            string mode = GameSession.IsScenarioEditor ? "Scenario editor: terraforming is free" : $"Game: {Terraformer.GameCostPerCubicMetre:0} per m³";
            GUILayout.Label($"{mode} (F9 to switch). Spent {GameSession.TerraformSpent:N0}.");
            GUILayout.Label(m_Active && m_HasHover
                ? $"Brush {m_Radius:0} m ([ ]). Each step moves {m_Estimate.Volume:N0} m³ for {m_Estimate.Cost:N0}."
                : "Pick an operation, then hold the left button on the ground.");
            GUILayout.EndArea();
        }

        void OperationButton(string label, TerraformOperation operation)
        {
            bool on = GUILayout.Toggle(m_Active && m_Operation == operation, label, GUI.skin.button);
            if (on && !(m_Active && m_Operation == operation)) Select(operation);
            else if (!on && m_Active && m_Operation == operation) m_Active = false;
        }
    }
}
