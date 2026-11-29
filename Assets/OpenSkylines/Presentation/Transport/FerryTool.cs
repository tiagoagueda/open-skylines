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
    /// Opening ferry lines (issue #215): click the piers in order at the
    /// water's edge, Enter opens the line (the way over the water is found and
    /// shown as you go), right click takes the last pier back; and closing a
    /// line by clicking one of its piers or its way. Every change goes through
    /// a command; the preview uses the same route and checks.
    /// </summary>
    public sealed class FerryTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Build,
            Remove,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary><see cref="FerryType.Id"/> while building.</summary>
        public string TypeId { get; private set; } = FerryCatalog.Passenger;

        public string LastMessage { get; private set; }

        readonly List<float3> m_Piers = new List<float3>();
        bool m_HasHover;
        float3 m_Hover;
        Vector2 m_RightPress;
        ISimCommand m_Pending;

        // The preview's route, worked out again only when the piers or the cursor move.
        readonly List<float3> m_Planned = new List<float3>();
        FerryRoute m_Route;
        long m_Cost;
        string m_Reason;
        int m_RemoveLine;

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(3);
        Material m_Ok, m_No, m_Mark;

        public bool IsActive => CurrentMode != Mode.None;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Ferry tool preview" };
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
            if (FerryCatalog.Type(typeId) == null)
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
            m_Piers.Clear();
            m_Route = null;
        }

        void Enter(Mode mode)
        {
            CurrentMode = mode;
            m_Piers.Clear();
            m_Route = null;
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
                if (CurrentMode == Mode.Build && m_Piers.Count > 0) m_Piers.RemoveAt(m_Piers.Count - 1);
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            if (CurrentMode == Mode.Build && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) && m_Piers.Count >= 2)
            {
                Send(new AddFerryLineCommand(TypeId, m_Piers));
                m_Piers.Clear();
                m_Route = null;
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
                m_RemoveLine = FerryEditor.LineNear(em, ground, 40f);
                if (mouse.leftButton.wasPressedThisFrame && m_RemoveLine > 0)
                {
                    Send(new RemoveFerryLineCommand(m_RemoveLine));
                }

                return;
            }

            // The line as it would be with a pier at the cursor (planned again only when the cursor moves a few metres: the search is over the water's grid).
            var piers = new List<float3>(m_Piers) { ground };
            if (!SameAs(piers))
            {
                m_Planned.Clear();
                m_Planned.AddRange(piers);
                FerryType type = FerryCatalog.Type(TypeId);
                m_Reason = piers.Count >= 2 ? FerryEditor.Check(em, type, piers, GameSession.IsScenarioEditor, out m_Route) : FirstPierProblem(em, type, ground);
                m_Cost = piers.Count >= 2 ? FerryEditor.BuildCents(em, type, piers) : 0;
                if (piers.Count < 2)
                {
                    m_Route = null;
                }
            }

            if (mouse.leftButton.wasPressedThisFrame && m_Reason == null)
            {
                m_Piers.Add(ground);
            }
        }

        // The first pier on its own: at a port's berth, or at the water's edge.
        static string FirstPierProblem(EntityManager em, FerryType type, float3 at)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown ferry type.");
            }

            float3 pier = FerryEditor.AtPorts(em, type, new[] { at }, new List<long>())[0];
            return FerryRoute.PierProblem(type, (pier.x, pier.z), FerryEditor.Depth, null);
        }

        // Whether the preview is already of these piers (the cursor moved less than five metres).
        bool SameAs(List<float3> piers)
        {
            if (piers.Count != m_Planned.Count)
            {
                return false;
            }

            for (int i = 0; i < piers.Count; i++)
            {
                if (math.distancesq(piers[i].xz, m_Planned[i].xz) > 25f)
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
                case AddFerryLineCommand add when add.Line != Entity.Null || add.Reason != null:
                    LastMessage = add.Reason != null
                        ? Translations.T(add.Reason)
                        : Translations.T("Ferry line {0} is open.", add.Number) + (add.CostCents > 0 ? " " + DisplayUnits.Money(add.CostCents / 100.0) : "");
                    m_Pending = null;
                    break;
                case RemoveFerryLineCommand remove when remove.Removed:
                    LastMessage = Translations.T("Ferry line {0} was closed.", remove.Number);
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

        static float WaterY(float x, float z)
        {
            if (!MapSession.HasMap) return 0f;
            float surface = MapSession.Current.WaterSurfaceAt(new float2(x, z));
            return float.IsNaN(surface) ? MapSession.GroundHeight(x, z) : surface;
        }

        void LateUpdate()
        {
            if (CurrentMode == Mode.None)
            {
                return;
            }

            m_Builder.Clear();
            FerryType type = FerryCatalog.Type(TypeId);
            if (CurrentMode == Mode.Build && type != null)
            {
                int bucket = m_Reason == null ? 0 : 1;
                float radius = FerryEditor.PierFootprint(type).y * 0.5f;
                foreach (float3 p in m_Piers)
                {
                    m_Builder.AddDisc(2, p, radius, 1f);
                }

                if (m_HasHover)
                {
                    m_Builder.AddDisc(bucket, m_Hover, radius, 1.2f);
                }

                if (m_Route != null && m_Route.Points.Count > 1)
                {
                    for (int i = 1; i < m_Route.Points.Count; i++)
                    {
                        (float x, float z) a = m_Route.Points[i - 1], b = m_Route.Points[i];
                        m_Builder.AddSpan(bucket, new float3(a.x, WaterY(a.x, a.z) + 1f, a.z), new float3(b.x, WaterY(b.x, b.z) + 1f, b.z), 2.5f, false);
                    }
                }
                else if (m_HasHover && m_Piers.Count > 0)
                {
                    m_Builder.AddRibbon(bucket, m_Piers[m_Piers.Count - 1], m_Hover, 1f, 1f);
                }
            }
            else if (m_HasHover)
            {
                m_Builder.AddDisc(m_RemoveLine > 0 ? 0 : 1, m_Hover, 8f, 1f);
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

        /// <summary>One line for the HUD: what to do now, what the line would be and cost, and why it cannot be opened.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Build:
                {
                    FerryType type = FerryCatalog.Type(TypeId);
                    what = Translations.N(m_Piers.Count, "Click the piers in order at the water's edge ({0} so far); Enter opens the line. Right click takes a pier back.",
                        "Click the piers in order at the water's edge ({0} so far); Enter opens the line. Right click takes a pier back.", m_Piers.Count);
                    what += " " + Translations.T(type.Name) + " " + (type.CarriesCars
                        ? Translations.T("{0} people and {1} cars a crossing.", type.Passengers, type.Cars)
                        : Translations.T("{0} people a crossing.", type.Passengers));
                    if (m_Route != null && m_Route.Ok)
                    {
                        ServicePlan plan = FerryService.Plan(type, m_Route.SectionMetres);
                        int minutes = (int)math.ceil(plan.RunningSeconds / 2f / 60f);
                        int vessels = FerryService.Vessels(type, m_Route.SectionMetres, FerryService.DefaultTimetable(type));
                        what += "\n" + Translations.T("{0} over the water, {1} min end to end, {2} vessels, {3}.", DisplayUnits.Length(m_Route.Metres), minutes, vessels,
                            DisplayUnits.Money(m_Cost / 100.0));
                    }

                    break;
                }

                case Mode.Remove:
                    what = Translations.T("Click a ferry pier or line to close it.");
                    break;
                default:
                    return null;
            }

            string extra = m_HasHover && CurrentMode == Mode.Build && m_Reason != null ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
