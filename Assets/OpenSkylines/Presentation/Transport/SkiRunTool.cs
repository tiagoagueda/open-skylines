using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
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
    /// Ski runs on the map (issue #426): the tool lays one by clicking from its
    /// top down to its foot (Enter lays it, right click takes a point back),
    /// with or without snowmaking, or removes one by clicking it; and it draws
    /// every run as a ribbon over the snow in its grade's colour (green, blue,
    /// red, black), with the snowmaking pump house at the foot of a run that
    /// has one. Every change goes through a command; the preview uses the same
    /// plan and checks (<see cref="SkiRunEditor.Check"/>).
    /// </summary>
    public sealed class SkiRunTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Build,
            Remove,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary>Whether the run being laid gets snowmaking.</summary>
        public bool Snowmaking { get; private set; }

        public string LastMessage { get; private set; }

        /// <summary>The pump house's model (Tools/assets/transit_ski.py).</summary>
        public const string PumpHouseAsset = "core.europe-transit/snowmaking-station";

        readonly List<float3> m_Points = new List<float3>();
        readonly List<float3> m_Planned = new List<float3>();
        bool m_HasHover;
        float3 m_Hover;
        Vector2 m_RightPress;
        ISimCommand m_Pending;
        SkiRuns.Plan m_Plan;
        string m_Reason;
        int m_RemoveRun;

        // The runs as built, and the preview.
        Mesh m_Runs, m_Preview;
        readonly UtilityMeshBuilder m_RunBuilder = new UtilityMeshBuilder(5);
        readonly UtilityMeshBuilder m_PreviewBuilder = new UtilityMeshBuilder(3);
        Material[] m_RunMaterials, m_PreviewMaterials;
        readonly List<Matrix4x4> m_PumpHouses = new List<Matrix4x4>();
        uint m_Version = uint.MaxValue;
        World m_World;

        public bool IsActive => CurrentMode != Mode.None;

        void Awake()
        {
            m_Runs = new Mesh { name = "Ski runs" };
            m_Preview = new Mesh { name = "Ski run tool preview" };
            m_Preview.MarkDynamic();
            // Green, blue, red, black runs; the pump houses while their model loads.
            m_RunMaterials = new[]
            {
                CityMaterials.Lit(new Color(0.55f, 0.85f, 0.55f)), CityMaterials.Lit(new Color(0.45f, 0.62f, 0.95f)),
                CityMaterials.Lit(new Color(0.92f, 0.42f, 0.40f)), CityMaterials.Lit(new Color(0.25f, 0.25f, 0.28f)),
                CityMaterials.Lit(new Color(0.55f, 0.45f, 0.35f)),
            };
            m_PreviewMaterials = new[]
            {
                CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f)), CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f)), CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f)),
            };
        }

        void OnDestroy()
        {
            Destroy(m_Runs);
            Destroy(m_Preview);
        }

        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this) Leave();
        }

        public void SelectBuild(bool snowmaking)
        {
            Enter(Mode.Build);
            Snowmaking = snowmaking;
        }

        public void SelectRemove() => Enter(Mode.Remove);

        public bool Is(Mode mode, bool? snowmaking = null) => CurrentMode == mode && (snowmaking == null || Snowmaking == snowmaking.Value);

        public void Leave()
        {
            CurrentMode = Mode.None;
            m_Points.Clear();
            m_Plan = null;
        }

        void Enter(Mode mode)
        {
            CurrentMode = mode;
            m_Points.Clear();
            m_Planned.Clear();
            m_Plan = null;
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
                if (CurrentMode == Mode.Build && m_Points.Count > 0) m_Points.RemoveAt(m_Points.Count - 1);
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            if (CurrentMode == Mode.Build && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) && m_Points.Count >= 2)
            {
                Send(new AddSkiRunCommand(m_Points, Snowmaking));
                m_Points.Clear();
                m_Plan = null;
            }

            m_HasHover = false;
            Vector2 pointer = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(pointer) || !TryGround(pointer, out float3 ground)) return;
            m_HasHover = true;
            m_Hover = ground;
            if (CurrentMode == Mode.Remove)
            {
                m_RemoveRun = SkiRunEditor.RunNear(em, ground, SkiRuns.RunWidth);
                if (mouse.leftButton.wasPressedThisFrame && m_RemoveRun > 0) Send(new RemoveSkiRunCommand(m_RemoveRun));
                return;
            }

            var points = new List<float3>(m_Points) { ground };
            if (!SameAs(points))
            {
                m_Planned.Clear();
                m_Planned.AddRange(points);
                m_Reason = points.Count >= 2 ? SkiRunEditor.Check(em, points, Snowmaking, GameSession.IsScenarioEditor, out m_Plan) : null;
                if (points.Count < 2) m_Plan = null;
            }

            // The first point is the top; each one after must keep the run possible, and the run may still be too short.
            bool tooShort = m_Plan != null && m_Plan.LengthMetres < SkiRuns.MinLength;
            if (mouse.leftButton.wasPressedThisFrame && m_Points.Count < SkiRuns.MaxPoints && (m_Points.Count == 0 || m_Reason == null || tooShort))
            {
                m_Points.Add(ground);
            }
        }

        bool SameAs(List<float3> points)
        {
            if (points.Count != m_Planned.Count) return false;
            for (int i = 0; i < points.Count; i++)
            {
                if (math.distancesq(points[i].xz, m_Planned[i].xz) > 4f) return false;
            }

            return true;
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command);
            m_Pending = command;
        }

        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case AddSkiRunCommand add when add.Run != Entity.Null || add.Reason != null:
                    LastMessage = add.Reason != null
                        ? Translations.T(add.Reason)
                        : Translations.T("Ski run {0} is open.", add.Number) + (add.CostCents > 0 ? " " + DisplayUnits.Money(add.CostCents / 100.0) : "");
                    m_Pending = null;
                    break;
                case RemoveSkiRunCommand remove when remove.Removed:
                    LastMessage = Translations.T("Ski run {0} was removed.", remove.Number);
                    m_Pending = null;
                    break;
            }
        }

        static bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null || !MapSession.HasMap) return false;
            Ray ray = camera.ScreenPointToRay(screen);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return false;
            point = new float3(hit.x, 0f, hit.z);
            return true;
        }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            uint version = SkiRunEditor.Version(em);
            if (version != m_Version || world != m_World)
            {
                m_Version = version;
                m_World = world;
                RebuildRuns(em);
            }

            for (int i = 0; i < m_RunBuilder.Buckets; i++)
            {
                if (m_Runs.subMeshCount > i && m_Runs.GetSubMesh(i).indexCount > 0)
                {
                    Graphics.RenderMesh(new RenderParams(m_RunMaterials[i]), m_Runs, i, Matrix4x4.identity);
                }
            }

            uint house = AssetCatalog.Current?.Find(PumpHouseAsset)?.Key ?? 0u;
            if (house != 0 && AssetModels.TryGet(house, out _))
            {
                foreach (Matrix4x4 at in m_PumpHouses) AssetModels.Draw(house, at);
            }

            DrawPreview();
        }

        void RebuildRuns(EntityManager em)
        {
            m_RunBuilder.Clear();
            m_PumpHouses.Clear();
            uint house = AssetCatalog.Current?.Find(PumpHouseAsset)?.Key ?? 0u;
            foreach ((Entity e, SkiRun run) in SkiRunEditor.Runs(em))
            {
                List<float3> points = SkiRunEditor.Points(em, e);
                int bucket = math.clamp(run.Grade, 0, 3);
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    m_RunBuilder.AddRibbon(bucket, points[i], points[i + 1], SkiRuns.RunWidth * 0.5f, 0.15f);
                }

                if (run.Snowmaking && points.Count > 0)
                {
                    Rect2Like(points[points.Count - 1], out float3 at);
                    float y = MapSession.HasMap ? MapSession.GroundHeight(at.x, at.z) : 0f;
                    m_PumpHouses.Add(Matrix4x4.TRS(new Vector3(at.x, y, at.z), Quaternion.identity, Vector3.one));
                    if (house == 0) m_RunBuilder.AddBoxAt(4, at, y, 0f, new float3(12f, 5f, 8f));
                }
            }

            m_RunBuilder.ToMesh(m_Runs);
        }

        // Where the pump house stands: its footprint's middle, beside the run's foot (SkiRunEditor.PumpHouse).
        static void Rect2Like(float3 foot, out float3 at) => at = new float3(foot.x, 0f, foot.z - 20f);

        void DrawPreview()
        {
            if (CurrentMode == Mode.None) return;
            m_PreviewBuilder.Clear();
            int bucket = m_Reason == null ? 0 : 1;
            if (CurrentMode == Mode.Build)
            {
                foreach (float3 p in m_Points) m_PreviewBuilder.AddDisc(2, p, 6f, 1f);
                if (m_HasHover) m_PreviewBuilder.AddDisc(bucket, m_Hover, 6f, 1.2f);
                var points = new List<float3>(m_Points);
                if (m_HasHover) points.Add(m_Hover);
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    m_PreviewBuilder.AddRibbon(bucket, points[i], points[i + 1], SkiRuns.RunWidth * 0.5f, 0.5f);
                }
            }
            else if (m_HasHover)
            {
                m_PreviewBuilder.AddDisc(m_RemoveRun > 0 ? 0 : 1, m_Hover, 8f, 1f);
            }

            m_PreviewBuilder.ToMesh(m_Preview);
            for (int i = 0; i < 3; i++)
            {
                if (m_Preview.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(m_PreviewMaterials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Preview, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>One line for the HUD: what to do, the run's grade, length, drop and price, and why it cannot be laid.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Build:
                    what = Translations.N(m_Points.Count, "Click from the top of the run down to its foot ({0} point so far); Enter lays it. Right click takes a point back.",
                        "Click from the top of the run down to its foot ({0} points so far); Enter lays it. Right click takes a point back.", m_Points.Count);
                    if (Snowmaking) what += " " + Translations.T("With snowmaking: snow guns along it and a pump house at its foot.");
                    if (m_Plan != null && m_Plan.LengthMetres > 0f)
                    {
                        what += "\n" + Translations.T("A {0}: {1} long, {2} drop, {3}.", Translations.T(SkiRuns.Name(m_Plan.Grade)), DisplayUnits.Length(m_Plan.LengthMetres),
                            DisplayUnits.Height(m_Plan.DropMetres), DisplayUnits.Money(m_Plan.BuildCents / 100.0));
                    }

                    break;
                case Mode.Remove:
                    what = Translations.T("Click a ski run to remove it.");
                    break;
                default:
                    return null;
            }

            string extra = m_HasHover && CurrentMode == Mode.Build && m_Reason != null ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
