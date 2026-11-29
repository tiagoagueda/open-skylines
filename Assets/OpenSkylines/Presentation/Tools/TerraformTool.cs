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
    /// The brush works at the resolution its size calls for (issue #130): a
    /// small one shapes the detail layer at 4, 2 or 1 m
    /// (<see cref="TerrainDetail.SpacingForBrush"/>), a large one layer 1 on
    /// the map's own cells. Restore clears both.
    ///
    /// Keys: 4 raise, 5 lower, 6 flatten (to the height where the stroke
    /// started), 7 smooth, 8 restore the original ground; [ and ] brush size;
    /// F9 switches between scenario editor and game pricing (a stand-in for the
    /// real editor and game modes).
    ///
    /// Two more from the toolbar's terraforming menu (issue #699): an even
    /// slope between two clicks (<see cref="TerraformSlopeCommand"/>; the brush
    /// size is the strip's half width) and the brush levelling to a typed
    /// height.
    /// </summary>
    public sealed class TerraformTool : MonoBehaviour
    {
        const float ApplicationsPerSecond = 10f;
        const float MinRadius = 16f;
        const float MaxRadius = 400f;

        /// <summary>How the ground is being shaped: painted with the brush, an even slope between two clicks, or the brush levelling to a typed height (issue #699).</summary>
        public enum GroundMode
        {
            Brush,
            Slope,
            Level,
        }

        bool m_Active;
        GroundMode m_Mode;
        TerraformOperation m_Operation = TerraformOperation.Raise;
        float? m_LevelHeight;
        float2? m_SlopeStart;
        float2 m_EstimatedEnd;
        float m_NextEstimate;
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
                Deactivate();
            }
        }

        public bool IsActive => m_Active;
        public float Radius => m_Radius;

        /// <summary>Volume and cost of one application of the brush where the pointer is.</summary>
        public TerraformResult Estimate => m_Estimate;

        public bool HasHover => m_HasHover;

        /// <summary>Metres between the samples the brush shapes: 4, 2 or 1 for detail, 0 for the map's own cells.</summary>
        public int DetailSpacing => MapSession.HasMap ? MapSession.Current.Detail.SpacingForBrush(m_Radius) : 0;
        public TerraformOperation Operation => m_Operation;

        public void Deactivate()
        {
            m_Active = false;
            m_SlopeStart = null;
        }

        public GroundMode Mode => m_Mode;

        /// <summary>The height the level tool takes the ground to, metres; null until one is typed.</summary>
        public float? LevelHeight
        {
            get => m_LevelHeight;
            set => m_LevelHeight = value;
        }

        /// <summary>The slope's first point once clicked.</summary>
        public float2? SlopeStart => m_SlopeStart;

        /// <summary>The ground under the pointer, while <see cref="HasHover"/>.</summary>
        public float3 Hover => m_Hover;

        /// <summary>Takes up the slope tool: click one end, then the other.</summary>
        public void SelectSlope() => Take(GroundMode.Slope);

        /// <summary>Takes up the brush that levels the ground to <see cref="LevelHeight"/>.</summary>
        public void SelectLevel() => Take(GroundMode.Level);

        void Take(GroundMode mode)
        {
            if (!IsUnlocked())
            {
                return;
            }

            m_Mode = mode;
            m_SlopeStart = null;
            m_Estimate = default;
            m_Active = true;
            ToolCoordinator.Activate(this);
        }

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

            m_Mode = GroundMode.Brush;
            m_SlopeStart = null;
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
            if (keyboard.escapeKey.wasPressedThisFrame) Deactivate();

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
            if (m_Mode == GroundMode.Slope)
            {
                UpdateSlope(map, mouse);
                return;
            }

            // Nothing moves until a height is typed.
            if (m_Mode == GroundMode.Level && m_LevelHeight == null)
            {
                m_Estimate = default;
                return;
            }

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

        /// <summary>The slope's two clicks. The right button forgets the first.</summary>
        void UpdateSlope(TerrainMap map, Mouse mouse)
        {
            if (mouse.rightButton.wasPressedThisFrame) m_SlopeStart = null;
            if (m_SlopeStart is not float2 start)
            {
                m_Estimate = default;
                if (mouse.leftButton.wasPressedThisFrame)
                {
                    m_SlopeStart = m_Hover.xz;
                    m_NextEstimate = 0f;
                }

                return;
            }

            float2 end = m_Hover.xz;
            float length = math.distance(start, end);
            bool valid = length >= SlopeRun.MinLength && length <= SlopeRun.MaxLength;
            if (!valid)
            {
                m_Estimate = default;
                return;
            }

            // A long strip is a lot of samples: priced a few times a second, not every frame.
            if (Time.unscaledTime >= m_NextEstimate && (m_NextEstimate == 0f || math.distance(end, m_EstimatedEnd) > 1f))
            {
                m_NextEstimate = Time.unscaledTime + 0.2f;
                m_EstimatedEnd = end;
                m_Estimate = Terraformer.GradeSlope(map, start, end, m_Radius, GameSession.TerraformContext, apply: false);
            }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                CommandQueue.Enqueue(new TerraformSlopeCommand(start, end, m_Radius, GameSession.TerraformContext));
                m_SlopeStart = null;
            }
        }

        TerraformBrush Brush()
        {
            bool level = m_Mode == GroundMode.Level;
            TerraformOperation operation = level ? TerraformOperation.Flatten : m_Operation;
            return new TerraformBrush
            {
                Centre = m_Hover.xz,
                Radius = m_Radius,
                Operation = operation,
                TargetHeight = level ? m_LevelHeight ?? m_Hover.y : m_FlattenTarget,
                DetailSpacing = DetailSpacing,
                // Metres per application for raise and lower; a fraction for the others.
                Strength = operation == TerraformOperation.Raise || operation == TerraformOperation.Lower
                    ? m_Strength * 0.5f
                    : 0.35f,
            };
        }

        void LateUpdate()
        {
            if (!m_HasHover)
            {
                return;
            }

            m_Builder.Clear();
            m_Builder.AddRing(m_Hover, m_Radius, math.max(1.5f, m_Radius * 0.03f), 0.6f);
            m_Builder.AddRing(m_Hover, m_Radius * 0.5f, math.max(0.8f, m_Radius * 0.015f), 0.6f);
            if (m_Mode == GroundMode.Slope && m_SlopeStart is float2 start)
            {
                // The strip: the first end's ring, and a mark every half width or so along the line.
                float length = math.distance(start, m_Hover.xz);
                m_Builder.AddRing(new float3(start.x, 0f, start.y), m_Radius, math.max(1.5f, m_Radius * 0.03f), 0.6f);
                int marks = math.min(200, (int)(length / math.max(m_Radius, 16f)));
                for (int k = 1; k <= marks; k++)
                {
                    float2 p = math.lerp(start, m_Hover.xz, k / (float)(marks + 1));
                    m_Builder.AddRing(new float3(p.x, 0f, p.y), math.max(2f, m_Radius * 0.12f), 1.5f, 0.6f);
                }
            }
            m_Builder.ToMesh(m_BrushMesh);
            var renderParams = new RenderParams(m_BrushMaterial) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
