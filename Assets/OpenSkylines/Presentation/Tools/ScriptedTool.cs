using System;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// What a tool defined outside the game's code (a Lua plugin's, #366)
    /// does with the pointer. The game handles the mouse, the preview and
    /// cancelling; the callbacks only hear what the player did. Built by the
    /// UI from the plugin's tool (<c>PluginToolsHud</c>), since this assembly
    /// does not see the scripting one.
    /// </summary>
    public sealed class ScriptedToolSpec
    {
        /// <summary>The toolbar id (<see cref="PluginToolRules.HudId"/>).</summary>
        public string Id;

        public PluginToolShape Shape;

        /// <summary>A ring drawn around the pointer, metres; 0 for a small marker.</summary>
        public float RadiusM;

        /// <summary>Point tools: a click on the map.</summary>
        public Action<float3, PluginToolKeys> Click;

        /// <summary>Line and area tools: where the drag started and where it was released.</summary>
        public Action<float3, float3, PluginToolKeys> Drag;

        /// <summary>A line about the point under the pointer, or null. Asked only when the pointer has moved (<see cref="PluginToolRules.HoverStepM"/>).</summary>
        public Func<float3, string> Hover;
    }

    /// <summary>
    /// The pointer half of plugin tools (#366): armed with a
    /// <see cref="ScriptedToolSpec"/>, it turns clicks and drags on the map
    /// into the spec's callbacks and draws where it acts: a ring or marker at
    /// the pointer, the dragged line, or the dragged rectangle. Right click
    /// or Escape cancels a drag, or turns the tool off. Acts only through
    /// what the callbacks do (commands, queued as the player's).
    /// </summary>
    public sealed class ScriptedTool : MonoBehaviour
    {
        Mesh m_Mesh;
        Material m_Material;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        float m_LastHoverTime = -1f;
        float3 m_LastHoverAt;

        /// <summary>The tool that is on, or null.</summary>
        public ScriptedToolSpec Armed { get; private set; }

        public bool HasHover { get; private set; }
        public float3 Hover { get; private set; }

        /// <summary>True between pressing and releasing the button, for line and area tools.</summary>
        public bool Dragging { get; private set; }

        public float3 DragStart { get; private set; }

        /// <summary>What the spec's Hover said last, or null.</summary>
        public string HoverText { get; private set; }

        void Awake()
        {
            m_Mesh = new Mesh { name = "Plugin tool" };
            m_Material = CityMaterials.Unlit(new Color(0.35f, 0.8f, 1f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Disarm();
        }

        void OnDestroy() => Destroy(m_Mesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) Disarm();
        }

        /// <summary>Turns a tool on (null turns it off).</summary>
        public void Arm(ScriptedToolSpec spec)
        {
            Disarm();
            Armed = spec;
            if (spec != null) ToolCoordinator.Activate(this);
        }

        void Disarm()
        {
            Armed = null;
            Dragging = false;
            HasHover = false;
            HoverText = null;
            m_LastHoverTime = -1f;
        }

        void Update()
        {
            HasHover = false;
            if (Armed == null || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) { Cancel(); return; }
            if (mouse == null) return;
            if (mouse.rightButton.wasPressedThisFrame) { Cancel(); return; }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null) return;
            bool overPanel = ToolCoordinator.IsOverPanel(pointer);
            Ray ray = camera.ScreenPointToRay(pointer);
            float3 at = default;
            bool hit = !overPanel && MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out at);
            if (!hit)
            {
                // A drag released over a panel or off the map is dropped.
                if (Dragging && mouse.leftButton.wasReleasedThisFrame) Dragging = false;
                return;
            }

            HasHover = true;
            Hover = at;
            AskHover(at);

            ScriptedToolSpec spec = Armed;
            PluginToolKeys keys = Keys(keyboard);
            if (spec.Shape == PluginToolShape.Point)
            {
                if (mouse.leftButton.wasPressedThisFrame) spec.Click?.Invoke(at, keys);
                return;
            }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                Dragging = true;
                DragStart = at;
            }
            else if (Dragging && mouse.leftButton.wasReleasedThisFrame)
            {
                Dragging = false;
                spec.Drag?.Invoke(DragStart, at, keys);
            }
            else if (Dragging && !mouse.leftButton.isPressed)
            {
                Dragging = false; // the release was missed (focus lost)
            }
        }

        void Cancel()
        {
            if (Dragging) Dragging = false;
            else Arm(null);
        }

        void AskHover(float3 at)
        {
            ScriptedToolSpec spec = Armed;
            if (spec.Hover == null) return;
            float now = Time.unscaledTime;
            bool first = m_LastHoverTime < 0f;
            if (!first && (now - m_LastHoverTime < PluginToolRules.HoverIntervalS ||
                           !PluginToolRules.HoverMoved(at.x, at.z, m_LastHoverAt.x, m_LastHoverAt.z)))
            {
                return;
            }

            m_LastHoverTime = now;
            m_LastHoverAt = at;
            HoverText = spec.Hover(at);
        }

        static PluginToolKeys Keys(Keyboard keyboard) => keyboard == null
            ? default
            : new PluginToolKeys(keyboard.shiftKey.isPressed, keyboard.ctrlKey.isPressed, keyboard.altKey.isPressed);

        void LateUpdate()
        {
            if (!HasHover || Armed == null) return;
            const float lift = 0.6f, width = 1.2f;
            m_Builder.Clear();
            float y = Hover.y;
            if (Armed.RadiusM > 0f)
            {
                m_Builder.AddRing(Hover, Armed.RadiusM, math.max(width, Armed.RadiusM * 0.02f), lift);
            }
            else
            {
                m_Builder.AddDisc(Hover, 1.5f, lift);
            }

            if (Dragging)
            {
                y = math.max(y, DragStart.y);
                m_Builder.AddDisc(DragStart, 1.5f, lift);
                if (Armed.Shape == PluginToolShape.Line)
                {
                    Strip(DragStart, Hover, lift, width);
                }
                else
                {
                    var a = new float3(DragStart.x, 0f, DragStart.z);
                    var b = new float3(Hover.x, 0f, DragStart.z);
                    var c = new float3(Hover.x, 0f, Hover.z);
                    var d = new float3(DragStart.x, 0f, Hover.z);
                    Strip(a, b, lift, width);
                    Strip(b, c, lift, width);
                    Strip(c, d, lift, width);
                    Strip(d, a, lift, width);
                }
            }

            m_Builder.ToMesh(m_Mesh);
            Graphics.RenderMesh(new RenderParams(m_Material), m_Mesh, RoadMeshBuilder.AsphaltSubMesh,
                Matrix4x4.Translate(new Vector3(0f, y, 0f)));
        }

        void Strip(float3 from, float3 to, float lift, float width)
        {
            float3 flatFrom = new float3(from.x, 0f, from.z), flatTo = new float3(to.x, 0f, to.z);
            float length = math.distance(flatFrom, flatTo);
            if (length < 0.5f) return;
            m_Builder.AddFlatStrip(Bezier3.Line(flatFrom, flatTo), length, lift, width * 0.5f);
        }
    }
}
