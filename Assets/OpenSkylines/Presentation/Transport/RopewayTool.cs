using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Building cable cars (issue #196): click the stations in order, Enter
    /// builds the line (the towers go where the ground needs them, shown as
    /// you go), right click takes the last station back; and taking a line
    /// down by clicking one of its stations or towers. Every change goes
    /// through a command; the preview uses the same layout and checks.
    /// </summary>
    public sealed class RopewayTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Build,
            Remove,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary><see cref="RopewayType.Id"/> while building.</summary>
        public string TypeId { get; private set; } = RopewayCatalog.Gondola;

        public string LastMessage { get; private set; }

        readonly List<float3> m_Stations = new List<float3>();
        bool m_HasHover;
        float3 m_Hover;
        Vector2 m_RightPress;
        ISimCommand m_Pending;

        // The preview's layout, worked out again only when the stations or the cursor move.
        readonly List<float3> m_Planned = new List<float3>();
        RopewayLayout m_Layout;
        string m_Reason;
        int m_RemoveLine;

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(3);
        Material m_Ok, m_No, m_Mark;

        public bool IsActive => CurrentMode != Mode.None;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Cable car tool preview" };
            m_Mesh.MarkDynamic();
            m_Ok = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_No = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_Mark = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this)
            {
                Leave();
            }
        }

        public void SelectBuild(string typeId)
        {
            if (RopewayCatalog.Type(typeId) == null)
            {
                return;
            }

            Enter(Mode.Build);
            TypeId = typeId;
        }

        public void SelectRemove() => Enter(Mode.Remove);

        public bool Is(Mode mode, string typeId = null) => CurrentMode == mode && (typeId == null || TypeId == typeId);

        public void Leave()
        {
            CurrentMode = Mode.None;
            m_Stations.Clear();
            m_Layout = null;
        }

        void Enter(Mode mode)
        {
            CurrentMode = mode;
            m_Stations.Clear();
            m_Layout = null;
            m_Planned.Clear();
            LastMessage = null;
            ToolCoordinator.Activate(this);
        }

        void Update()
        {
            CollectResult();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null || CurrentMode == Mode.None)
            {
                m_HasHover = false;
                return;
            }

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (CurrentMode == Mode.Build && m_Stations.Count > 0) m_Stations.RemoveAt(m_Stations.Count - 1);
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            if (CurrentMode == Mode.Build && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) && m_Stations.Count >= 2)
            {
                Send(new AddCableCarLineCommand(TypeId, m_Stations));
                m_Stations.Clear();
                m_Layout = null;
            }

            m_HasHover = false;
            Vector2 pointer = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(pointer) || !TryGround(pointer, out float3 ground))
            {
                return;
            }

            m_HasHover = true;
            m_Hover = ground;
            if (CurrentMode == Mode.Remove)
            {
                m_RemoveLine = RopewayEditor.LineNear(em, ground, 30f);
                if (mouse.leftButton.wasPressedThisFrame && m_RemoveLine > 0)
                {
                    Send(new RemoveCableCarLineCommand(m_RemoveLine));
                }

                return;
            }

            // The line as it would be with a station at the cursor.
            var stations = new List<float3>(m_Stations) { ground };
            if (!SameAs(stations))
            {
                m_Planned.Clear();
                m_Planned.AddRange(stations);
                RopewayType type = RopewayCatalog.Type(TypeId);
                m_Reason = stations.Count >= 2 ? RopewayEditor.Check(em, type, stations, GameSession.IsScenarioEditor, out m_Layout) : null;
                if (stations.Count < 2)
                {
                    m_Layout = null;
                }
            }

            if (mouse.leftButton.wasPressedThisFrame && (m_Stations.Count == 0 || m_Reason == null))
            {
                m_Stations.Add(ground);
            }
        }

        // Whether the preview is already of these stations (the cursor moved less than a couple of metres).
        bool SameAs(List<float3> stations)
        {
            if (stations.Count != m_Planned.Count)
            {
                return false;
            }

            for (int i = 0; i < stations.Count; i++)
            {
                if (math.distancesq(stations[i].xz, m_Planned[i].xz) > 4f)
                {
                    return false;
                }
            }

            return true;
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
        }

        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case AddCableCarLineCommand add when add.Line != Entity.Null || add.Reason != null:
                    LastMessage = add.Reason != null
                        ? Translations.T(add.Reason)
                        : Translations.T("Cable car {0} is open.", add.Number) + (add.CostCents > 0 ? " " + DisplayUnits.Money(add.CostCents / 100.0) : "");
                    m_Pending = null;
                    break;
                case RemoveCableCarLineCommand remove when remove.Removed:
                    LastMessage = Translations.T("Cable car {0} was taken down.", remove.Number);
                    m_Pending = null;
                    break;
            }
        }

        static bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null)
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (MapSession.HasMap)
            {
                if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
                {
                    return false;
                }

                point = new float3(hit.x, 0f, hit.z);
                return true;
            }

            if (math.abs(ray.direction.y) < 1e-4f)
            {
                return false;
            }

            float distance = -ray.origin.y / ray.direction.y;
            if (distance < 0f)
            {
                return false;
            }

            Vector3 p = ray.origin + ray.direction * distance;
            point = new float3(p.x, 0f, p.z);
            return true;
        }

        void LateUpdate()
        {
            if (CurrentMode == Mode.None)
            {
                return;
            }

            m_Builder.Clear();
            RopewayType type = RopewayCatalog.Type(TypeId);
            if (CurrentMode == Mode.Build && type != null)
            {
                int bucket = m_Reason == null ? 0 : 1;
                foreach (float3 s in m_Stations)
                {
                    m_Builder.AddDisc(2, s, type.StationLength * 0.5f, 1f);
                }

                if (m_HasHover)
                {
                    m_Builder.AddDisc(bucket, m_Hover, type.StationLength * 0.5f, 1.2f);
                }

                if (m_Layout != null)
                {
                    List<RopewaySupport> s = m_Layout.Supports;
                    for (int i = 0; i < s.Count; i++)
                    {
                        var at = new float3(s[i].X, s[i].Y, s[i].Z);
                        if (!s[i].Station)
                        {
                            float ground = MapSession.HasMap ? MapSession.GroundHeight(s[i].X, s[i].Z) : 0f;
                            m_Builder.AddBoxAt(bucket, at, ground, 0f, new float3(1.5f, s[i].Y - ground, 1.5f));
                        }

                        if (i > 0)
                        {
                            m_Builder.AddSpan(bucket, new float3(s[i - 1].X, s[i - 1].Y, s[i - 1].Z), at, 0.6f, true);
                        }
                    }
                }
                else if (m_HasHover && m_Stations.Count > 0)
                {
                    m_Builder.AddRibbon(bucket, m_Stations[m_Stations.Count - 1], m_Hover, 1f, 1f);
                }
            }
            else if (m_HasHover)
            {
                m_Builder.AddDisc(m_RemoveLine > 0 ? 0 : 1, m_Hover, 6f, 1f);
            }

            m_Builder.ToMesh(m_Mesh);
            Material[] materials = { m_Ok, m_No, m_Mark };
            for (int i = 0; i < 3; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>One line for the HUD: what to do now, what the line would be and cost, and why it cannot be built.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Build:
                {
                    RopewayType type = RopewayCatalog.Type(TypeId);
                    what = Translations.N(m_Stations.Count, "Click the stations in order ({0} so far); Enter builds the line. Right click takes a station back.",
                        "Click the stations in order ({0} so far); Enter builds the line. Right click takes a station back.", m_Stations.Count);
                    what += " " + Translations.T(type.Name) + " " + Translations.T("{0} people an hour each way.", type.CapacityPerHour);
                    if (m_Layout != null && m_Layout.Ok)
                    {
                        float metres = m_Layout.RopeMetres;
                        int minutes = (int)math.ceil((metres / type.LineSpeed + (m_Layout.Stations - 1) * type.StationSeconds) / 60f);
                        what += "\n" + Translations.T("{0}, {1} towers, {2} min end to end, {3}.", DisplayUnits.Length(metres), m_Layout.Towers, minutes,
                            DisplayUnits.Money(m_Layout.BuildCents(type) / 100.0));
                    }

                    break;
                }

                case Mode.Remove:
                    what = Translations.T("Click a cable car station or tower to take the line down.");
                    break;
                default:
                    return null;
            }

            string extra = m_HasHover && CurrentMode == Mode.Build && m_Reason != null ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
