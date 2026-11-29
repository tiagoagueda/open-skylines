using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Draws a protected view on the map (issues #119, #573): a click on the
    /// viewpoint, a click on the landmark, and the view is declared
    /// (<see cref="ProtectViewCommand"/>), its landmark seen from
    /// <see cref="TargetHeight"/> above its ground up, its corridor
    /// <see cref="TargetHalfWidth"/> wide each side at the landmark. The line
    /// from the viewpoint to the pointer shows the sight line. Right click or
    /// Escape steps back, then stops. Acts only through commands.
    /// </summary>
    public sealed class ProtectedViewTool : MonoBehaviour
    {
        Mesh m_LineMesh;
        Material m_LineMaterial;
        readonly RoadMeshBuilder m_Line = new RoadMeshBuilder();
        int m_Drawn;

        public bool Armed { get; private set; }

        /// <summary>Whether the viewpoint has been clicked and the landmark is next.</summary>
        public bool HasEye { get; private set; }

        public float3 Eye { get; private set; }

        /// <summary>From how high above its ground the landmark must stay in sight, metres.</summary>
        public float TargetHeight { get; set; } = 30f;

        /// <summary>Half the corridor's width at the landmark, metres.</summary>
        public float TargetHalfWidth { get; set; } = 30f;

        /// <summary>The last command sent, to read its result (the HUD shows a refusal).</summary>
        public ProtectViewCommand Last { get; private set; }

        bool m_HasHover;
        float3 m_Hover;

        void Awake()
        {
            m_LineMesh = new Mesh { name = "Protected view" };
            m_LineMaterial = CityMaterials.Unlit(new Color(0.85f, 0.25f, 0.2f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Arm(false);
        }

        void OnDestroy() => Destroy(m_LineMesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) Arm(false);
        }

        /// <summary>Starts (from the viewpoint) or stops the tool.</summary>
        public void Arm(bool on)
        {
            Armed = on;
            HasEye = false;
            if (on) ToolCoordinator.Activate(this);
        }

        /// <summary>The hint for the toolbar (translated).</summary>
        public string Hint() => !Armed ? Translations.T("Draw a protected view: click the viewpoint, then the landmark.")
            : HasEye ? Translations.T("Click the landmark the view must keep in sight. Right click to pick the viewpoint again.")
            : Translations.T("Click the viewpoint. Right click to stop.");

        void Update()
        {
            m_HasHover = false;
            if (!Armed || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            bool back = (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) || (mouse != null && mouse.rightButton.wasPressedThisFrame);
            if (back)
            {
                if (HasEye) HasEye = false;
                else Arm(false);
                return;
            }

            if (mouse == null) return;
            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            m_HasHover = true;
            m_Hover = hit;
            if (!mouse.leftButton.wasPressedThisFrame) return;
            if (!HasEye)
            {
                Eye = hit;
                HasEye = true;
                return;
            }

            m_Drawn++;
            Last = new ProtectViewCommand(Translations.T("Protected view {0}", MapSession.Current.HeightLimits.Views.Count + m_Drawn),
                Eye.xz, hit.xz, TargetHeight, TargetHalfWidth);
            CommandQueue.Enqueue(Last);
            HasEye = false;
        }

        void LateUpdate()
        {
            if (!Armed || !HasEye || !m_HasHover) return;
            // The sight line, from the viewer's eyes to the part of the landmark that must stay in sight.
            float3 from = Eye + new float3(0f, HeightLimits.EyeHeight, 0f);
            float3 to = m_Hover + new float3(0f, TargetHeight, 0f);
            m_Line.Clear();
            m_Line.AddRing(Eye, HeightLimits.DefaultEyeHalfWidth, 1f, 0.6f);
            m_Line.AddRing(m_Hover, TargetHalfWidth, 1.5f, 0.6f);
            for (int s = 0; s < 32; s++)
            {
                float3 p = math.lerp(from, to, (s + 0.5f) / 32f);
                m_Line.AddAloftRing(p, 1.2f, 0.8f);   // along the line itself, not on the ground under it (#820)
            }

            m_Line.ToMesh(m_LineMesh);
            Graphics.RenderMesh(new RenderParams(m_LineMaterial), m_LineMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
