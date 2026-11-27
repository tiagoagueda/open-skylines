using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Presentation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// What an inspect panel shows: an entity (a building, a household, a
    /// vehicle) or a numbered thing that is not one (a firm), from the
    /// inspector that picked it.
    /// </summary>
    public readonly struct InspectTarget
    {
        public readonly Entity Entity;
        public readonly long Id;

        public InspectTarget(Entity entity, long id = 0)
        {
            Entity = entity;
            Id = id;
        }

        public bool Same(in InspectTarget other) => Entity == other.Entity && Id == other.Id;
    }

    /// <summary>
    /// One kind of thing the player can click to inspect. The inspect panel
    /// asks every registered inspector what the click meets and shows the
    /// nearest; the inspector then fills the panel while it stays open.
    /// Buildings now; households, vehicles and firms add theirs the same way.
    /// </summary>
    public interface IInspector
    {
        /// <summary>
        /// The nearest thing of this kind the ray meets before the ground (at
        /// <paramref name="groundDistance"/> along it, the ray's direction being
        /// unit), and how far along the ray it is.
        /// </summary>
        bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance);

        /// <summary>Whether the thing still exists (a demolished building does not).</summary>
        bool Exists(EntityManager em, in InspectTarget target);

        /// <summary>Fills the panel with the thing's live state; called when it opens and about once a second.</summary>
        void Fill(EntityManager em, in InspectTarget target, InspectView view);
    }

    /// <summary>
    /// The frame an inspector fills: a title with a pictogram, a line under
    /// it, and sections of rows (a pictogram and a value, the explanation as
    /// a tooltip). Every text given is already translated.
    /// </summary>
    public sealed class InspectView
    {
        readonly Icon m_TitleIcon;
        readonly Label m_Title;
        readonly Label m_Subtitle;
        readonly VisualElement m_Body;

        internal InspectView(Icon titleIcon, Label title, Label subtitle, VisualElement body)
        {
            m_TitleIcon = titleIcon;
            m_Title = title;
            m_Subtitle = subtitle;
            m_Body = body;
        }

        public void Title(IconKind icon, string text, string subtitle = null)
        {
            m_TitleIcon.Kind = icon;
            m_Title.text = text;
            m_Subtitle.text = subtitle ?? string.Empty;
            m_Subtitle.SetShown(!string.IsNullOrEmpty(subtitle));
        }

        /// <summary>A heading over the rows that follow.</summary>
        public void Section(IconKind icon, string text)
        {
            var row = Ui.Box("os-row", "os-inspect-section");
            row.Add(new Icon(icon).Classes("os-lead-sm"));
            row.Add(Ui.Raw(text, "os-stat-label"));
            m_Body.Add(row);
        }

        /// <summary>One line: a pictogram, a value, and what it means as a tooltip.</summary>
        public VisualElement Row(IconKind icon, string value, string tooltip = null, FactTone tone = FactTone.Normal)
        {
            var row = Ui.Box("os-row", "os-inspect-row");
            row.Add(new Icon(icon).Classes("os-lead-sm"));
            Label label = Ui.Raw(value, "os-inspect-value");
            label.EnableInClassList("os-econ-good", tone == FactTone.Good);
            label.EnableInClassList("os-lines-warn", tone == FactTone.Warning);
            label.EnableInClassList("os-econ-bad", tone == FactTone.Bad);
            row.Add(label);
            if (!string.IsNullOrEmpty(tooltip)) row.tooltip = tooltip;
            m_Body.Add(row);
            return row;
        }

        /// <summary>A <see cref="Fact"/> as a row, translated.</summary>
        public VisualElement Row(IconKind icon, Fact fact, string tooltip = null) =>
            Row(icon, Translations.T(fact.English), tooltip, fact.Tone);

        /// <summary>A short explanation in a dimmer type.</summary>
        public void Note(string text) => m_Body.Add(Ui.Raw(text, "os-note"));
    }

    /// <summary>
    /// Click to inspect (design/PLAYER.md, "Inspect anything"): with no tool
    /// in hand, a left click on the city asks every <see cref="IInspector"/>
    /// what is under the cursor and opens a panel on the nearest, refreshed
    /// live; a click on nothing closes it. Clicks on panels, clicks while a
    /// tool is on, and clicks the transit lines overlay takes for a line are
    /// left alone.
    /// </summary>
    public sealed class InspectPanel : MonoBehaviour
    {
        /// <summary>
        /// Toolbar buttons that open a window rather than take clicks on the
        /// city: inspecting still works while one is open.
        /// </summary>
        public static readonly HashSet<string> Windows = new HashSet<string>
        {
            "statistics", "economy.budget", "economy.economy", "politics.panel", "politics.team", "transport.lines.panel",
        };

        static readonly List<IInspector> s_Inspectors = new List<IInspector>();

        /// <summary>The inspectors asked on a click, in order; a later one wins a tie.</summary>
        public static IReadOnlyList<IInspector> Inspectors => s_Inspectors;

        /// <summary>Adds an inspector (once).</summary>
        public static void Register(IInspector inspector)
        {
            if (inspector != null && !s_Inspectors.Contains(inspector)) s_Inspectors.Add(inspector);
        }

        VisualElement m_Root;
        ScrollView m_Body;
        InspectView m_View;
        IInspector m_Inspector;
        InspectTarget m_Target;
        float m_RefreshAt;

        public bool IsOpen => m_Inspector != null;

        /// <summary>The inspector filling the panel and what it shows (null and default while closed): views drawn over the city follow them.</summary>
        public IInspector Inspector => m_Inspector;
        public InspectTarget Target => m_Target;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<InspectPanel>() != null)
            {
                return;
            }

            new GameObject("Inspect UI").AddComponent<InspectPanel>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Inspectors.Clear();

        void Start()
        {
            Register(BuildingInspector.Instance);
            Register(VehicleInspector.Instance);

            m_Root = Ui.Box("os-panel", "os-inspect", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-inspect-header");
            var titleIcon = new Icon(IconKind.Info).Classes("os-lead-lg");
            header.Add(titleIcon);
            var titles = Ui.Box("os-col", "os-grow");
            Label title = Ui.Raw(string.Empty, "os-inspect-title");
            Label subtitle = Ui.Raw(string.Empty, "os-note");
            titles.Add(title);
            titles.Add(subtitle);
            header.Add(titles);
            header.Add(Ui.IconButton(IconKind.Close, "Close", Close, "os-tool"));
            m_Root.Add(header);
            m_Body = new ScrollView(ScrollViewMode.Vertical);
            m_Body.AddToClassList("os-grow");
            m_Root.Add(m_Body);
            m_View = new InspectView(titleIcon, title, subtitle, m_Body.contentContainer);
            Register();
        }

        void Register() => HudRegistry.Register(new HudPanel { Id = "inspect", Root = m_Root });

        /// <summary>Opens the panel on a thing, as a click on it would.</summary>
        public void Show(IInspector inspector, in InspectTarget target)
        {
            m_Inspector = inspector;
            m_Target = target;
            m_Root.SetShown(true);
            m_Body.scrollOffset = Vector2.zero;
            m_RefreshAt = 0f;
        }

        public void Close()
        {
            m_Inspector = null;
            m_Target = default;
            m_Root?.SetShown(false);
        }

        void Update()
        {
            if (m_Root == null)
            {
                return;
            }

            if (!HudRegistry.Panels.Any(p => p.Id == "inspect"))
            {
                Register();
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                if (IsOpen) Close();
                return;
            }

            EntityManager em = world.EntityManager;
            HandleClick(em);

            if (!IsOpen)
            {
                return;
            }

            if (!m_Inspector.Exists(em, m_Target))
            {
                Close();
                return;
            }

            if (Time.unscaledTime >= m_RefreshAt)
            {
                m_RefreshAt = Time.unscaledTime + 1f;
                Vector2 scroll = m_Body.scrollOffset;
                m_Body.contentContainer.Clear();
                m_Inspector.Fill(em, m_Target, m_View);
                m_Body.schedule.Execute(() => m_Body.scrollOffset = scroll);
            }
        }

        void HandleClick(EntityManager em)
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame || s_Inspectors.Count == 0)
            {
                return;
            }

            Vector2 screen = mouse.position.ReadValue();
            if (!ClickIsFree(screen))
            {
                return;
            }

            Camera camera = Camera.main;
            if (camera == null)
            {
                return;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            float groundDistance = GroundDistance(ray, camera.farClipPlane, out float3 ground);

            // The transit lines overlay opens the line clicked; that click is not ours.
            if (LineMapView.Shown && groundDistance < camera.farClipPlane && LineMapView.Pick(ground) > 0)
            {
                return;
            }

            IInspector best = null;
            InspectTarget bestTarget = default;
            float bestDistance = float.MaxValue;
            foreach (IInspector inspector in s_Inspectors)
            {
                if (inspector.TryPick(em, ray, groundDistance, out InspectTarget target, out float distance) && distance <= bestDistance)
                {
                    best = inspector;
                    bestTarget = target;
                    bestDistance = distance;
                }
            }

            if (best != null) Show(best, bestTarget);
            else if (IsOpen) Close();
        }

        /// <summary>Whether a click at a screen position (origin bottom left) is free for inspecting: not on a panel, no tool in hand.</summary>
        public static bool ClickIsFree(Vector2 screen) =>
            !ToolCoordinator.IsOverPanel(screen) && !ToolInHand();

        /// <summary>
        /// Whether a tool that takes clicks on the city is on. Windows such as
        /// statistics do not count, nor does the land-use plan overlay while
        /// no brush is held; a land-use brush does, and so does the district
        /// map, where a click picks a district.
        /// </summary>
        public static bool ToolInHand()
        {
            if (HudRegistry.Tools.Any(t => t.Group != "Planning" && !Windows.Contains(t.Id) && t.IsActive()))
            {
                return true;
            }

            LandUseTool landUse = FindFirstObjectByType<LandUseTool>();
            if (landUse != null && landUse.Shown && landUse.Brush.HasValue)
            {
                return true;
            }

            DistrictTool districts = FindFirstObjectByType<DistrictTool>();
            return districts != null && districts.Shown;
        }

        /// <summary>How far along the ray (unit direction) it meets the ground, or <paramref name="far"/> when it does not.</summary>
        internal static float GroundDistance(Ray ray, float far, out float3 point)
        {
            if (Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Raycast(ray.origin, ray.direction, far, out float3 hit))
            {
                point = hit;
                return math.distance((float3)ray.origin, hit);
            }

            var plane = new Plane(Vector3.up, Vector3.zero);
            if (plane.Raycast(ray, out float distance) && distance <= far)
            {
                point = ray.GetPoint(distance);
                return distance;
            }

            point = ray.GetPoint(far);
            return far;
        }
    }
}
