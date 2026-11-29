using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Disasters;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>A shelter as shown while an evacuation zone is drawn (issue #615).</summary>
    public struct ShelterMark
    {
        public float X, Z;

        /// <summary>People it takes in, and places not yet taken.</summary>
        public int Places, Free;

        /// <summary>Out of the drawn circle and of every order in force: people are sent to it.</summary>
        public bool Usable;
    }

    /// <summary>
    /// Drawing an evacuation zone (issue #615): drag a circle from its centre,
    /// see who it would move (<see cref="EvacuationPreview"/>) and order it
    /// (the panel's button or Enter). While it is on, the shelters are marked
    /// (green: people are sent there; red: in danger) and the orders in force
    /// are outlined, to lift from the panel. Acts only through commands.
    /// </summary>
    public sealed class EvacuationTool : MonoBehaviour
    {
        /// <summary>The smallest circle taken for one, metres (a click is not a circle), and the largest an order takes.</summary>
        public const float MinRadiusM = 20f, MaxRadiusM = 50_000f;

        static readonly Color Safe = new(0.15f, 0.8f, 0.3f), Danger = new(0.9f, 0.15f, 0.1f);

        public bool Active { get; private set; }

        /// <summary>True while the circle is being dragged.</summary>
        public bool Dragging { get; private set; }

        /// <summary>The circle drawn (or being dragged), when there is one.</summary>
        public EvacuationCircle? Drawn { get; private set; }

        /// <summary>True while a circle waits to be ordered.</summary>
        public bool Waiting => Drawn.HasValue && !Dragging;

        /// <summary>What the waiting circle would move.</summary>
        public EvacuationPreview Preview { get; private set; }

        /// <summary>How long the order runs, hours; 0 until lifted.</summary>
        public int Hours { get; set; }

        /// <summary>The open shelters, read while the tool is on.</summary>
        public IReadOnlyList<ShelterMark> Shelters => m_Shelters;

        /// <summary>Raised when what the panel shows changes.</summary>
        public event System.Action Changed;

        readonly List<ShelterMark> m_Shelters = new List<ShelterMark>();
        readonly List<Matrix4x4> m_Zone = new(), m_Safe = new(), m_Ordered = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];
        float2 m_From;
        float m_NextLook;
        Mesh m_Cube;

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && Active) SetActive(false);
        }

        public void SetActive(bool active)
        {
            if (Active == active) return;
            Active = active;
            m_Shelters.Clear();
            Clear();
            if (!active) return;
            ToolCoordinator.Activate(this);
            Look();
        }

        /// <summary>Forgets the circle.</summary>
        public void Clear()
        {
            Dragging = false;
            Drawn = null;
            Preview = default;
            m_NextLook = 0f;
            Changed?.Invoke();
        }

        /// <summary>Orders the waiting circle evacuated.</summary>
        public void Confirm()
        {
            if (!Waiting) return;
            EvacuationCircle c = Drawn.Value;
            CommandQueue.Enqueue(new OrderEvacuationCommand(c.X, c.Z, c.RadiusM, Hours));
            Clear();
        }

        // The shelters, and what the waiting circle would move: read again now and then, as the city goes on.
        void Look()
        {
            m_NextLook = Time.unscaledTime + (Dragging ? 0.25f : 1f); // while dragging, the shelters turn as the circle grows
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            EvacuationLedger ledger = EvacuationSystem.Of(world);
            List<ShelterPlace> shelters = EvacuationSystem.Shelters(em);
            m_Shelters.Clear();
            foreach (ShelterPlace s in shelters)
            {
                m_Shelters.Add(new ShelterMark
                {
                    X = s.X, Z = s.Z, Places = s.Places, Free = EvacuationPreview.Free(s, ledger), Usable = EvacuationPreview.Usable(s, ledger, Drawn),
                });
            }

            if (Waiting) Preview = EvacuationPreview.Of(EvacuationSystem.Homes(em), shelters, ledger, Drawn.Value);
            Changed?.Invoke();
        }

        public string Hint()
        {
            if (Dragging) return Translations.T("{0} from the centre. Let go to see who would leave.", DisplayUnits.Length(Drawn?.RadiusM ?? 0f));
            return Waiting
                ? Translations.T("Press Enter or use the panel to order the evacuation. Esc to draw again.")
                : Translations.T("Drag from the middle of the area to evacuate. The panel lifts the orders in force.");
        }

        void Update()
        {
            if (!Active || !MapSession.HasMap) return;
            if (Time.unscaledTime >= m_NextLook) Look();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (mouse == null) return;

            if (mouse.rightButton.wasPressedThisFrame || (keyboard != null && keyboard.escapeKey.wasPressedThisFrame))
            {
                if (Drawn.HasValue) Clear();
                else SetActive(false);
                return;
            }

            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
            {
                Confirm();
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            bool onMap = MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit);
            if (!Dragging)
            {
                if (!mouse.leftButton.wasPressedThisFrame || !onMap || ToolCoordinator.IsOverPanel(pointer)) return;
                Dragging = true;
                m_From = hit.xz;
                Drawn = new EvacuationCircle(m_From.x, m_From.y, 0f);
                Changed?.Invoke();
                return;
            }

            if (onMap) Drawn = new EvacuationCircle(m_From.x, m_From.y, math.min(MaxRadiusM, math.distance(m_From, hit.xz)));
            if (mouse.leftButton.isPressed) return;
            Dragging = false;
            if (Drawn.Value.RadiusM < MinRadiusM) Clear();
            else Look();
        }

        void LateUpdate()
        {
            if (!Active || !MapSession.HasMap) return;
            m_Zone.Clear();
            m_Safe.Clear();
            m_Ordered.Clear();
            if (Drawn.HasValue) AreaOutline.Add(m_Zone, Drawn.Value.X, Drawn.Value.Z, Drawn.Value.RadiusM);
            EvacuationLedger ledger = EvacuationSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (ledger != null)
            {
                foreach (EvacuationZone zone in ledger.Zones)
                {
                    if (!zone.InForce) continue;
                    foreach (EvacuationCircle c in zone.Circles) AreaOutline.Add(m_Ordered, c.X, c.Z, c.RadiusM);
                }
            }

            // Each shelter: a post over it and a ring round its foot.
            foreach (ShelterMark s in m_Shelters)
            {
                List<Matrix4x4> into = s.Usable ? m_Safe : m_Ordered;
                float ground = MapSession.GroundHeight(s.X, s.Z);
                into.Add(Matrix4x4.TRS(new Vector3(s.X, ground + 25f, s.Z), Quaternion.identity, new Vector3(4f, 50f, 4f)));
                AreaOutline.Add(into, s.X, s.Z, 25f);
            }

            AreaOutline.Draw(m_Cube, m_Zone, m_Buffer, AreaOutline.Orange);
            AreaOutline.Draw(m_Cube, m_Safe, m_Buffer, Safe);
            AreaOutline.Draw(m_Cube, m_Ordered, m_Buffer, Danger);
        }
    }
}
