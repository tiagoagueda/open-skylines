using OpenSkylines.Commands;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Places underground shopping malls (issue #572). With a type picked
    /// (the HUD's mall panel), the footprint follows the pointer: its outline
    /// and its stair pavilions (<see cref="UndergroundMalls.Entrances"/>),
    /// green where it can go, red where it cannot, with the reason and the
    /// price (<see cref="Preview"/>). R or the mouse wheel turns it by 15°;
    /// a click builds it (<see cref="PlaceUndergroundMallCommand"/>, with the
    /// levels and the mitigation chosen). Right click or Escape stops. Acts
    /// only through commands; the command checks the money and the office.
    /// </summary>
    public sealed class MallTool : MonoBehaviour
    {
        const int Buckets = 2, Ok = 0, Refused = 1;

        Mesh m_Mesh;
        Material[] m_Materials;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        string m_Asked;
        float2 m_AskedAt;
        float m_AskedTime;

        /// <summary>The type a click builds, or null when the tool is off.</summary>
        public string TypeId { get; private set; }

        /// <summary>Shopping levels (0: the type's default).</summary>
        public int Levels { get; set; }

        /// <summary>How it is kept dry below the water table.</summary>
        public GroundMitigation Mitigation { get; set; } = GroundMitigation.Auto;

        /// <summary>Heading of the main entrance, radians.</summary>
        public float Yaw { get; private set; }

        public bool Armed => TypeId != null;
        public bool HasHover { get; private set; }
        public float3 Hover { get; private set; }

        /// <summary>Why the mall cannot go where the pointer is (English, translate to show), or null.</summary>
        public string Preview { get; private set; }

        /// <summary>What it would cost there, cents (the mall, its mitigation and moving the lines in its way).</summary>
        public long PreviewCents { get; private set; }

        /// <summary>How far its raft would go below the water table there, millimetres (0: dry).</summary>
        public long PreviewWetMm { get; private set; }

        /// <summary>The last command sent, to read its result (the HUD shows a refusal).</summary>
        public PlaceUndergroundMallCommand Last { get; private set; }

        void Awake()
        {
            m_Mesh = new Mesh { name = "Mall preview" };
            m_Materials = new[]
            {
                CityMaterials.Unlit(new Color(0.3f, 0.85f, 0.45f)),
                CityMaterials.Unlit(new Color(0.95f, 0.3f, 0.25f)),
            };
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            TypeId = null;
        }

        void OnDestroy() => Destroy(m_Mesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) TypeId = null;
        }

        /// <summary>Arms the tool with a mall type (null stops it).</summary>
        public void Arm(string typeId)
        {
            TypeId = UndergroundMalls.Type(typeId) != null ? typeId : null;
            if (TypeId != null) ToolCoordinator.Activate(this);
        }

        static EntityManager? Em
        {
            get
            {
                World world = World.DefaultGameObjectInjectionWorld;
                return world != null && world.IsCreated ? world.EntityManager : (EntityManager?)null;
            }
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

            if (keyboard != null && keyboard.rKey.wasPressedThisFrame) Turn(keyboard.shiftKey.isPressed ? -1 : 1);
            float scroll = mouse.scroll.ReadValue().y;
            if (scroll != 0f && keyboard != null && keyboard.ctrlKey.isPressed) Turn(scroll > 0f ? 1 : -1);

            UnityEngine.Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            HasHover = true;
            Hover = hit;

            EntityManager? em = Em;
            MallType type = UndergroundMalls.Type(TypeId);
            if (em == null || type == null) return;

            // The check asks the underground index: only again when the pointer has moved a metre or the choice changed.
            string asked = TypeId + "|" + Levels + "|" + (int)Mitigation + "|" + Yaw;
            bool clicked = mouse.leftButton.wasPressedThisFrame;
            if (clicked || asked != m_Asked || math.distancesq(hit.xz, m_AskedAt) > 1f || Time.unscaledTime > m_AskedTime + 1f)
            {
                m_Asked = asked;
                m_AskedAt = hit.xz;
                m_AskedTime = Time.unscaledTime;
                Preview = UndergroundMallEditor.Check(em.Value, type, hit, Yaw, Levels, out long relocate);
                PreviewCents = UndergroundMallEditor.CostCents(type, hit, Levels, Mitigation) + relocate;
                UndergroundMallEditor.WetDig(type, hit, Levels, out long wet, out _);
                PreviewWetMm = wet;
            }

            if (clicked && Preview == null)
            {
                Last = new PlaceUndergroundMallCommand(TypeId, hit, Yaw, Levels, Mitigation);
                CommandQueue.Enqueue(Last);
            }
        }

        void Turn(int steps) => Yaw = math.radians(math.round(math.degrees(Yaw) / 15f) * 15f + 15f * steps) % (2f * math.PI);

        void LateUpdate()
        {
            if (!HasHover || !Armed) return;
            MallType type = UndergroundMalls.Type(TypeId);
            if (type == null) return;

            int bucket = Preview == null ? Ok : Refused;
            var forward = new float2(math.sin(Yaw), math.cos(Yaw));
            var right = new float2(forward.y, -forward.x);
            float2 c = Hover.xz;
            float2 f = forward * (type.Depth * 0.5f), r = right * (type.Width * 0.5f);
            float2[] corners = { c + f + r, c + f - r, c - f - r, c - f + r };
            m_Builder.Clear();
            for (int i = 0; i < 4; i++)
            {
                float2 a = corners[i], b = corners[(i + 1) % 4];
                m_Builder.AddRibbon(bucket, new float3(a.x, 0f, a.y), new float3(b.x, 0f, b.y), 0.6f, 0.4f);
            }

            var entrances = UndergroundMalls.Entrances(type, c.x, c.y, new Vector2(forward.x, forward.y));
            for (int i = 0; i < entrances.Count; i++)
            {
                // The front pair along the mall, the side pair across it.
                float yaw = i < 2 ? Yaw : Yaw + math.PI * 0.5f;
                m_Builder.AddBox(bucket, new float3(entrances[i].X, 0f, entrances[i].Y), yaw,
                    new float3(UndergroundMalls.EntranceWidth, UndergroundMalls.EntranceHeight, UndergroundMalls.EntranceDepth));
            }

            m_Builder.ToMesh(m_Mesh);
            for (int i = 0; i < Buckets; i++)
            {
                Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
            }
        }
    }
}
