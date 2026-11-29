using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Disasters;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// God mode's disaster trigger (issue #343): with a kind and a severity
    /// picked (the HUD's disaster panel), a click on the map sets that
    /// disaster off there (<see cref="TriggerDisasterCommand"/>); the ring
    /// shows how far it reaches. Right click or Escape stops. Acts only
    /// through commands; the command checks the cheat.
    /// </summary>
    public sealed class DisasterTool : MonoBehaviour
    {
        Mesh m_Cube;
        readonly List<Matrix4x4> m_Ring = new List<Matrix4x4>();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];

        /// <summary>The kind a click sets off, or null when the tool is off.</summary>
        public string KindId { get; private set; }

        /// <summary>0 to 1.</summary>
        public float Severity { get; set; } = 0.5f;

        public bool Armed => KindId != null;
        public bool HasHover { get; private set; }
        public float3 Hover { get; private set; }

        /// <summary>The last command sent, to read its result (the HUD shows a refusal).</summary>
        public TriggerDisasterCommand Last { get; private set; }

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            KindId = null;
        }

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) KindId = null;
        }

        /// <summary>Arms the tool with a kind (null stops it).</summary>
        public void Arm(string kindId)
        {
            KindId = kindId;
            if (kindId != null) ToolCoordinator.Activate(this);
        }

        /// <summary>Sets the armed kind off where the kind itself would happen (no point).</summary>
        public void TriggerWhereItWould()
        {
            if (KindId == null) return;
            Last = new TriggerDisasterCommand(KindId, Severity);
            CommandQueue.Enqueue(Last);
        }

        void Update()
        {
            HasHover = false;
            if (!Armed || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) { Arm(null); return; }
            if (mouse == null) return;
            if (mouse.rightButton.wasPressedThisFrame) { Arm(null); return; }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            HasHover = true;
            Hover = hit;
            if (mouse.leftButton.wasPressedThisFrame)
            {
                Last = new TriggerDisasterCommand(KindId, Severity, hit.xz);
                CommandQueue.Enqueue(Last);
            }
        }

        void LateUpdate()
        {
            if (!HasHover || !Armed) return;
            DisasterKind kind = DisasterRegistry.Default.Get(KindId);
            if (kind == null) return;
            // As a warned area is drawn: over hills and water alike (#820).
            m_Ring.Clear();
            AreaOutline.Add(m_Ring, Hover.x, Hover.z, math.max(20f, kind.RadiusM(Severity)));
            AreaOutline.Draw(m_Cube, m_Ring, m_Buffer, AreaOutline.Orange);
        }
    }
}
