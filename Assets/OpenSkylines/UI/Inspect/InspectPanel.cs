using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Cameras;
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
    /// The selected card an inspector fills (issue #458): a title with a
    /// pictogram or a picture, the line under it, rows of a pictogram and a
    /// value (the explanation as a tooltip) in sections, optionally in tabs,
    /// and the standard actions it offers (Follow, Go to, Lens, Edit). Every
    /// text given is already translated. Called afresh about once a second;
    /// what is not said again (an action, a tab) goes.
    /// </summary>
    public sealed class InspectView
    {
        readonly PanelFrame m_Frame;
        VisualElement m_Rows;
        bool m_PictureSet;

        internal VisualElement Head { get; private set; }
        internal readonly List<(string english, VisualElement page)> Pages = new List<(string, VisualElement)>();
        internal ICameraTarget FollowTarget { get; private set; }
        internal bool Following { get; private set; }
        internal float3? GoToPoint { get; private set; }
        internal string LensId { get; private set; }
        internal string EditToolId { get; private set; }
        internal string RoleToolId { get; private set; }
        internal string TitleText { get; private set; }
        internal IconKind TitleIcon { get; private set; } = IconKind.Info;

        internal InspectView(PanelFrame frame) => m_Frame = frame;

        /// <summary>Starts a fill: no rows, tabs or actions yet.</summary>
        internal void Begin()
        {
            Head = new VisualElement();
            m_Rows = Head;
            Pages.Clear();
            FollowTarget = null;
            Following = false;
            GoToPoint = null;
            LensId = EditToolId = RoleToolId = null;
            m_PictureSet = false;
        }

        internal void End()
        {
            if (!m_PictureSet) m_Frame.SetPicture(null);
        }

        public void Title(IconKind icon, string text, string subtitle = null)
        {
            TitleIcon = icon;
            TitleText = text;
            m_Frame.SetTitle(icon, text, subtitle);
        }

        /// <summary>A rendered picture of the thing (the thumbnail service's, issue #466) in place of the title's pictogram.</summary>
        public void Picture(Texture texture)
        {
            m_PictureSet = texture != null;
            m_Frame.SetPicture(texture);
        }

        /// <summary>
        /// Starts a tab (issue #458): the rows that follow go on a page of
        /// their own behind a tab of this name (English, translated when
        /// shown). Rows before the first tab stay above the tabs: the key
        /// figures. The tab the player opened stays open across refreshes.
        /// </summary>
        public void Tab([Localised] string english)
        {
            var page = new VisualElement();
            Pages.Add((english, page));
            m_Rows = page;
        }

        /// <summary>The camera can follow it (<see cref="RtsCameraController.Follow"/>); <paramref name="following"/>: it does now.</summary>
        public void Follow(ICameraTarget target, bool following = false)
        {
            FollowTarget = target;
            Following = following;
        }

        /// <summary>Where Go to moves the camera.</summary>
        public void GoTo(float3 point) => GoToPoint = point;

        /// <summary>The map mode (a <see cref="HudOverlay"/> id) that explains it; Lens turns it on.</summary>
        public void Lens(string overlayId) => LensId = overlayId;

        /// <summary>The build tool (a <see cref="HudTool"/> id) that edits it (#412); Edit takes it in hand.</summary>
        public void Edit(string toolId) => EditToolId = toolId;

        /// <summary>The tool whose office decides about it: in co-op, the card says when that is another role's (<see cref="PanelFrame.SetRoleNote"/>).</summary>
        public void Role(string toolId) => RoleToolId = toolId;

        /// <summary>A heading over the rows that follow.</summary>
        public void Section(IconKind icon, string text)
        {
            var row = Ui.Box("os-row", "os-inspect-section");
            row.Add(new Icon(icon).Classes("os-lead-sm"));
            row.Add(Ui.Raw(text, "os-stat-label"));
            m_Rows.Add(row);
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
            m_Rows.Add(row);
            return row;
        }

        /// <summary>A <see cref="Fact"/> as a row, translated.</summary>
        public VisualElement Row(IconKind icon, Fact fact, string tooltip = null) =>
            Row(icon, Translations.T(fact.English), tooltip, fact.Tone);

        /// <summary>A short explanation in a dimmer type.</summary>
        public void Note(string text) => m_Rows.Add(Ui.Raw(text, "os-note"));

        /// <summary>Any element (a chart, a row of buttons), where the rows go now.</summary>
        public void Add(VisualElement element)
        {
            if (element != null) m_Rows.Add(element);
        }
    }

    /// <summary>
    /// Click to inspect (design/PLAYER.md, "Inspect anything"): with no tool
    /// in hand, a left click on the city asks every <see cref="IInspector"/>
    /// what is under the cursor and opens the selected card on the nearest,
    /// refreshed live; a click on nothing closes it unless it is pinned.
    /// Clicks on panels, clicks while a tool is on, and clicks the transit
    /// lines overlay takes for a line are left alone.
    ///
    /// The card (issue #458) is a <see cref="PanelFrame"/> in the
    /// <see cref="HudSlot.Selected"/> slot. It keeps a history of what was
    /// looked at (<see cref="SelectionHistory{T}"/>): back and forward in the
    /// header, a trail under it (school &gt; pupil &gt; household), each
    /// entry a link; and a row of the standard actions the inspector offers.
    /// </summary>
    public sealed class InspectPanel : MonoBehaviour
    {
        /// <summary>
        /// Toolbar buttons that open a window rather than take clicks on the
        /// city: inspecting still works while one is open.
        /// </summary>
        public static readonly HashSet<string> Windows = new HashSet<string>
        {
            "statistics", "economy.budget", "economy.economy", "politics.panel", "politics.team", "transport.lines.panel", CityMarkers.ToolId, CityProblemsPanel.ToolId, TourismPanel.ToolId,
            "terrain.geology", // a map mode until a brush or a permit is in hand (ToolInHand asks the tool)
        };

        /// <summary>Entries of the trail shown under the header.</summary>
        const int TrailLength = 4;

        static readonly List<IInspector> s_Inspectors = new List<IInspector>();

        /// <summary>The inspectors asked on a click, in order; a later one wins a tie.</summary>
        public static IReadOnlyList<IInspector> Inspectors => s_Inspectors;

        /// <summary>Adds an inspector (once).</summary>
        public static void Register(IInspector inspector)
        {
            if (inspector != null && !s_Inspectors.Contains(inspector)) s_Inspectors.Add(inspector);
        }

        /// <summary>One entry of the history: what was looked at, and its title when last shown (for the trail).</summary>
        sealed class Selection
        {
            public IInspector Inspector;
            public InspectTarget Target;
            public string Title;
            public IconKind Icon;
        }

        readonly SelectionHistory<Selection> m_History =
            new SelectionHistory<Selection>((a, b) => a.Inspector == b.Inspector && a.Target.Same(b.Target));

        PanelFrame m_Frame;
        InspectView m_View;
        Button m_Back, m_Forward;
        VisualElement m_Head;
        VisualElement m_Actions;
        TabView m_Tabs;
        List<string> m_TabNames = new List<string>();
        readonly Dictionary<string, VisualElement> m_Pages = new Dictionary<string, VisualElement>();
        string m_OpenTab;
        IInspector m_Inspector;
        InspectTarget m_Target;
        float m_RefreshAt;

        public bool IsOpen => m_Inspector != null;

        /// <summary>The inspector filling the panel and what it shows (null and default while closed): views drawn over the city follow them.</summary>
        public IInspector Inspector => m_Inspector;
        public InspectTarget Target => m_Target;

        /// <summary>Whether there is an earlier or a later entry in the history.</summary>
        public bool CanGoBack => m_History.CanGoBack;
        public bool CanGoForward => m_History.CanGoForward;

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

            m_Frame = new PanelFrame("inspect", HudSlot.Selected, IconKind.Info);
            m_Frame.Root.AddToClassList("os-inspect");
            m_Back = Ui.IconButton(IconKind.Earlier, "Back", GoBack, "os-frame-button");
            m_Forward = Ui.IconButton(IconKind.Later, "Forward", GoForward, "os-frame-button");
            m_Frame.Tools.Add(m_Back);
            m_Frame.Tools.Add(m_Forward);
            m_Frame.Closed += OnFrameClosed;
            m_Head = new VisualElement();
            m_Frame.Body.Add(m_Head);
            m_Actions = Ui.Box("os-row", "os-frame-actions", "os-wrap-items");
            m_Frame.Root.Add(m_Actions);
            m_View = new InspectView(m_Frame);
            RefreshHistoryButtons();
            Register();
        }

        void OnDestroy() => m_Frame?.Dispose();

        void Register() => HudRegistry.Register(new HudPanel { Id = "inspect", Root = m_Frame.Root });

        /// <summary>Opens the card on a thing, as a click on it would: it goes into the history after what is shown.</summary>
        public void Show(IInspector inspector, in InspectTarget target)
        {
            if (inspector == null) return;
            m_History.Open(new Selection { Inspector = inspector, Target = target, Icon = IconKind.Info });
            Display();
        }

        /// <summary>Back to what was shown before.</summary>
        public void GoBack()
        {
            if (m_History.Back()) Display();
        }

        /// <summary>Forward again, after going back.</summary>
        public void GoForward()
        {
            if (m_History.Forward()) Display();
        }

        public void Close() => m_Frame?.Close();

        // The frame closed (its button, Esc, a click on nothing, another card): the history starts afresh.
        void OnFrameClosed()
        {
            m_Inspector = null;
            m_Target = default;
            m_History.Clear();
            ClearTabs();
        }

        void Display()
        {
            Selection now = m_History.Current;
            if (now == null)
            {
                Close();
                return;
            }

            if (now.Inspector != m_Inspector) ClearTabs();
            m_Inspector = now.Inspector;
            m_Target = now.Target;
            m_Frame.Open();
            if (m_Frame.Scroll != null) m_Frame.Scroll.scrollOffset = Vector2.zero;
            m_RefreshAt = 0f;
            RefreshHistoryButtons();
        }

        void Update()
        {
            if (m_Frame == null)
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
                // Gone (demolished, a trip ended): out of the history; the card shows what came before, or closes.
                m_History.RemoveAll(s => !s.Inspector.Exists(em, s.Target));
                if (m_History.HasCurrent) Display();
                else Close();
                return;
            }

            if (Time.unscaledTime >= m_RefreshAt)
            {
                m_RefreshAt = Time.unscaledTime + 1f;
                Refill(em);
            }
        }

        void Refill(EntityManager em)
        {
            ScrollView scroll = m_Frame.Scroll;
            Vector2 offset = scroll != null ? scroll.scrollOffset : Vector2.zero;
            m_View.Begin();
            m_Inspector.Fill(em, m_Target, m_View);
            m_View.End();

            Selection now = m_History.Current;
            if (now != null)
            {
                now.Title = m_View.TitleText;
                now.Icon = m_View.TitleIcon;
            }

            m_Head.Clear();
            m_Head.Add(m_View.Head);
            ShowTabs();
            m_Frame.SetRoleNote(m_View.RoleToolId);
            ShowActions();
            ShowTrail();
            if (scroll != null) scroll.schedule.Execute(() => scroll.scrollOffset = offset);
        }

        // ---------- Tabs ----------

        void ShowTabs()
        {
            var names = m_View.Pages.Select(p => p.english).ToList();
            m_Pages.Clear();
            foreach ((string english, VisualElement page) in m_View.Pages) m_Pages[english] = page;
            if (names.Count == 0)
            {
                ClearTabs();
                return;
            }

            if (m_Tabs != null && names.SequenceEqual(m_TabNames))
            {
                // The same tabs: only the open page is filled again.
                Tab open = m_Tabs.activeTab;
                if (open?.userData is string name && m_Pages.TryGetValue(name, out VisualElement page))
                {
                    open.Clear();
                    open.Add(page);
                }

                return;
            }

            ClearTabs();
            m_TabNames = names;
            string selected = m_OpenTab != null && names.Contains(m_OpenTab) ? m_OpenTab : names[0];
            var tabs = names.Select(n => (n, n)).ToList();
            m_Tabs = Ui.TabView<string>(tabs, selected, (name, tab) =>
            {
                if (m_Pages.TryGetValue(name, out VisualElement page)) tab.Add(page);
            }, name => m_OpenTab = name);
            m_Frame.Body.Add(m_Tabs);
        }

        void ClearTabs()
        {
            m_Tabs?.RemoveFromHierarchy();
            m_Tabs = null;
            m_TabNames = new List<string>();
        }

        // ---------- The standard actions ----------

        void ShowActions()
        {
            m_Actions.Clear();
            RtsCameraController camera = FindAnyObjectByType<RtsCameraController>();
            if (m_View.FollowTarget != null && camera != null)
            {
                ICameraTarget target = m_View.FollowTarget;
                m_Actions.Add(m_View.Following
                    ? CardAction(IconKind.Follow, "Stop following", camera.StopFollowing, true)
                    : CardAction(IconKind.Follow, "Follow", () => camera.Follow(target)));
            }

            if (m_View.GoToPoint is float3 point && camera != null)
            {
                m_Actions.Add(CardAction(IconKind.Focus, "Go to", () => camera.JumpTo(point)));
            }

            if (m_View.LensId != null && HudRegistry.Overlays.FirstOrDefault(o => o.Id == m_View.LensId) is HudOverlay lens && lens.Available)
            {
                bool shown = lens.IsShown();
                m_Actions.Add(CardAction(IconKind.Layers, "Lens", () => ShowLens(lens), shown));
            }

            if (m_View.EditToolId != null && HudRegistry.Tools.FirstOrDefault(t => t.Id == m_View.EditToolId) is HudTool tool)
            {
                bool may = Core.Politics.GovernanceSession.LocalMay(Core.Politics.ToolPermissions.For(tool.Id));
                Button edit = CardAction(IconKind.Construction, "Edit", () =>
                {
                    if (!tool.IsActive()) tool.Toggle();
                }, tool.IsActive());
                edit.SetEnabled(may);
                m_Actions.Add(edit);
            }

            m_Actions.SetShown(m_Actions.childCount > 0);
        }

        static Button CardAction(IconKind icon, [Localised] string english, System.Action clicked, bool on = false)
        {
            var button = new Button(clicked);
            button.AddToClassList("os-frame-action");
            button.EnableInClassList("os-on", on);
            button.Add(new Icon(icon).Classes("os-icon-md", "os-lead-sm"));
            Label label = Ui.Text(english);
            button.Add(label);
            return button;
        }

        /// <summary>Turns the map mode on (the others off), or off when it is on.</summary>
        internal static void ShowLens(HudOverlay lens)
        {
            bool now = !lens.IsShown();
            foreach (HudOverlay other in HudRegistry.Overlays.Where(o => o != lens && o.Available && o.IsShown()).ToList())
            {
                other.Show(false);
            }

            lens.Show(now);
        }

        // ---------- History ----------

        void RefreshHistoryButtons()
        {
            if (m_Back == null) return;
            m_Back.SetEnabled(m_History.CanGoBack);
            m_Forward.SetEnabled(m_History.CanGoForward);
            bool any = m_History.Count > 1;
            m_Back.SetShown(any);
            m_Forward.SetShown(any);
        }

        void ShowTrail()
        {
            VisualElement under = m_Frame.Under;
            under.Clear();
            List<int> trail = m_History.Trail(TrailLength);
            if (m_History.Count < 2 || trail.Count == 0)
            {
                under.SetShown(false);
                return;
            }

            if (trail[0] > 0) under.Add(Ui.Raw("…", "os-dim", "os-frame-trail-sep"));
            for (int k = 0; k < trail.Count; k++)
            {
                int index = trail[k];
                Selection entry = m_History[index];
                if (k > 0) under.Add(Ui.Raw("›", "os-dim", "os-frame-trail-sep"));
                string title = string.IsNullOrEmpty(entry.Title) ? Translations.T("Earlier") : entry.Title;
                if (index == m_History.Index)
                {
                    under.Add(Ui.Raw(title, "os-frame-trail-here"));
                }
                else
                {
                    var link = new Button(() =>
                    {
                        if (m_History.GoTo(index)) Display();
                    }) { text = title };
                    link.AddToClassList("os-frame-trail");
                    under.Add(link);
                }
            }

            // Beyond the place: what Forward goes to.
            if (m_History.CanGoForward) under.Add(Ui.Raw("›…", "os-dim", "os-frame-trail-sep"));
            under.SetShown(true);
        }

        // ---------- Clicks on the city ----------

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

            if (TryPickNearest(em, ray, groundDistance, out IInspector best, out InspectTarget bestTarget)) Show(best, bestTarget);
            else if (IsOpen) HudLayout.CloseUnpinned(HudSlot.Selected);
        }

        /// <summary>The nearest thing along the ray over every inspector, as a click takes it (the hover card asks too).</summary>
        public static bool TryPickNearest(EntityManager em, Ray ray, float groundDistance, out IInspector best, out InspectTarget bestTarget)
        {
            best = null;
            bestTarget = default;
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

            return best != null;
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

            GeologyTool geology = FindFirstObjectByType<GeologyTool>();
            if (geology != null && geology.TakesClicks)
            {
                return true;
            }

            DistrictTool districts = FindFirstObjectByType<DistrictTool>();
            if (districts != null && districts.Shown)
            {
                return true;
            }

            // The measure tool (issue #705) sits in the planning group, and its clicks place points.
            MeasureTool measure = FindFirstObjectByType<MeasureTool>();
            return measure != null && measure.Armed;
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
