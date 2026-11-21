using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Audio;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The in-game interface: the top bar (menu, city, date and pace, game
    /// speed, money, population, timeline), the toolbar with the tools and
    /// overlays, the notification timeline and the pause menu.
    ///
    /// It only reads the simulation and issues commands; game speed is local
    /// to this machine (see <see cref="GameSpeed"/>). Installs itself in any
    /// scene with the city camera, next to the city views.
    /// </summary>
    public sealed class Hud : MonoBehaviour
    {
        VisualElement m_Root;
        Label m_CityName;
        Label m_Date;
        Label m_Time;
        VisualElement m_Weather;
        Icon m_WeatherIcon;
        Label m_WeatherTemperature;
        Button m_Pace;
        Button m_PauseButton;
        Icon m_PauseIcon;
        readonly Dictionary<int, Button> m_SpeedButtons = new Dictionary<int, Button>();
        Label m_Money;
        VisualElement m_MoneyTooltip;
        Label m_PaceLabel;
        Label m_Population;
        Label m_Hint;
        VisualElement m_Toolbar;
        readonly List<(HudTool tool, Button button)> m_ToolButtons = new List<(HudTool, Button)>();
        Button m_OverlayButton;
        VisualElement m_OverlayPopup;
        Timeline m_Timeline;
        PeoplePanel m_People;
        Button m_TimelineButton;
        Label m_Unread;
        VisualElement m_PauseMenu;
        VisualElement m_PanelLayer;
        bool m_PausedBeforeMenu;
        bool m_AnyToolWasActive;
        bool m_ToolbarDirty = true;
        bool m_DevOverlaysOpened;

        EntityQuery m_ClockQuery;
        World m_QueryWorld;
        long m_LastDay = long.MinValue;
        long m_LastMonth = long.MinValue;
        CalendarPace? m_LastPace;

        RoadTool m_RoadTool;
        TerraformTool m_TerraformTool;
        LandUseTool m_LandUseTool;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<Hud>() != null)
            {
                return;
            }

            new GameObject("Game UI").AddComponent<Hud>();
        }

        void Start()
        {
            // The city views and tools are added by CityBootstrap in the same frame.
            m_RoadTool = FindAnyObjectByType<RoadTool>();
            m_TerraformTool = FindAnyObjectByType<TerraformTool>();
            m_LandUseTool = FindAnyObjectByType<LandUseTool>();
            RegisterBuiltIns();

            m_Root = Ui.CreateDocument(gameObject);
            Build();
            ToolCoordinator.GameUiShowsToolbar = true;
            ToolCoordinator.PointerOverUi = screen => Ui.IsPointerOver(m_Root, screen);
            GameFlow.AskBeforeLeaving = AskToSave;
            HudRegistry.Changed += MarkToolbarDirty;
            Translations.Changed += Rebuild;

            // Follow, citizen cam, photo mode, screenshots and the camera's console commands.
            gameObject.AddComponent<CameraHud>();
        }

        void OnDestroy()
        {
            ToolCoordinator.GameUiShowsToolbar = false;
            ToolCoordinator.PointerOverUi = null;
            AudioSystem.CoveredByMenu = false;
            if (GameFlow.AskBeforeLeaving == (System.Action<System.Action>)AskToSave) GameFlow.AskBeforeLeaving = null;
            HudRegistry.Changed -= MarkToolbarDirty;
            Translations.Changed -= Rebuild;

            // The tools these entries drive belong to this city; a new city registers its own.
            HudRegistry.Clear();
        }

        void MarkToolbarDirty() => m_ToolbarDirty = true;

        void Rebuild()
        {
            if (m_Root == null)
            {
                return;
            }

            bool timelineOpen = m_Timeline != null && m_Timeline.IsOpen;
            Build();
            if (timelineOpen)
            {
                m_Timeline.SetOpen(true);
            }
        }

        // ---------- Built-in tools and overlays ----------

        void RegisterBuiltIns()
        {
            if (m_RoadTool != null)
            {
                RoadTool road = m_RoadTool;
                void Road(string id, [Localised] string name, IconKind icon, string key, RoadTool.Mode mode) => HudRegistry.Register(new HudTool
                {
                    Id = id, Group = "Roads", Order = 0, Name = name, Icon = icon, Key = key,
                    IsActive = () => road != null && road.CurrentMode == mode,
                    Toggle = () => road.SetMode(road.CurrentMode == mode ? RoadTool.Mode.None : mode),
                    Hint = () => road.Hint(),
                });
                Road("road.straight", "Road", IconKind.Road, "1", RoadTool.Mode.StraightRoad);
                Road("road.curved", "Curved road", IconKind.CurvedRoad, "2", RoadTool.Mode.CurvedRoad);
                Road("road.bulldoze", "Bulldoze", IconKind.Bulldoze, "3", RoadTool.Mode.Bulldoze);

                // How new roads meet the ground; G cycles them while drawing.
                void Slope(string id, [Localised] string name, IconKind icon, RoadVerticalMode vertical) => HudRegistry.Register(new HudTool
                {
                    Id = id, Group = "Roads", Order = 0, Name = name, Icon = icon, Key = "G",
                    IsActive = () => RoadTool.Vertical == vertical,
                    Toggle = () =>
                    {
                        RoadTool.SetVertical(vertical);
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                    Hint = () => road.Hint(),
                });
                Slope("road.slope.terrain", "Follow the terrain", IconKind.RoadFollowTerrain, RoadVerticalMode.FollowTerrain);
                Slope("road.slope.adapt", "Constant slope, adapt the terrain", IconKind.RoadAdaptTerrain, RoadVerticalMode.ConstantSlopeGraded);
                Slope("road.slope.elevated", "Constant slope, elevated where high", IconKind.RoadElevated, RoadVerticalMode.ConstantSlopeElevated);
            }

            if (m_TerraformTool != null)
            {
                TerraformTool terraform = m_TerraformTool;
                void Ground(string id, [Localised] string name, IconKind icon, string key, TerraformOperation operation) => HudRegistry.Register(new HudTool
                {
                    Id = id, Group = "Terrain", Order = 10, Name = name, Icon = icon, Key = key, Feature = Features.Terraform,
                    IsActive = () => terraform != null && terraform.IsActive && terraform.Operation == operation,
                    Toggle = () =>
                    {
                        if (terraform.IsActive && terraform.Operation == operation) terraform.Deactivate();
                        else terraform.Select(operation);
                    },
                    Hint = () =>
                    {
                        string how = GameSession.IsScenarioEditor
                            ? Translations.T("Hold the left button on the ground. [ and ] change the brush. Free in the scenario editor.")
                            : Translations.T("Hold the left button on the ground. [ and ] change the brush. Moving earth costs money in a game.");
                        if (!terraform.HasHover)
                        {
                            return how;
                        }

                        return how + "\n" + Translations.T("Brush {0}: each step moves {1} for {2}.",
                            DisplayUnits.Length(terraform.Radius), DisplayUnits.Volume(terraform.Estimate.Volume), DisplayUnits.Money(terraform.Estimate.Cost));
                    },
                });
                Ground("terrain.raise", "Raise the ground", IconKind.Raise, "4", TerraformOperation.Raise);
                Ground("terrain.lower", "Lower the ground", IconKind.Lower, "5", TerraformOperation.Lower);
                Ground("terrain.flatten", "Flatten to where the stroke starts", IconKind.Flatten, "6", TerraformOperation.Flatten);
                Ground("terrain.smooth", "Smooth", IconKind.Smooth, "7", TerraformOperation.Smooth);
                Ground("terrain.restore", "Restore the original ground", IconKind.Restore, "8", TerraformOperation.Restore);
            }

            if (m_LandUseTool != null)
            {
                LandUseTool landUse = m_LandUseTool;
                HudRegistry.Register(new HudTool
                {
                    Id = "planning.landuse", Group = "Planning", Order = 20, Name = "Land-use plan", Icon = IconKind.LandUse, Key = "L",
                    IsActive = () => landUse != null && landUse.Shown,
                    Toggle = () => landUse.Show(!landUse.Shown),
                    Hint = () => GameSession.IsScenarioEditor
                        ? Translations.T("Pick a class in the legend and paint. In a game the plan changes only through politics.")
                        : Translations.T("What may be built where. In a game the plan changes only through politics."),
                });
                HudRegistry.Register(new HudOverlay
                {
                    Id = "landuse", Name = "Land-use plan", Icon = IconKind.LandUse,
                    IsShown = () => landUse != null && landUse.Shown,
                    Show = shown => landUse.Show(shown),
                });
            }

            UtilityHud.Register(FindAnyObjectByType<Presentation.Utilities.UtilityTool>());

            // Map modes from the player experience design, listed with the milestone that brings each.
            void Coming(string id, [Localised] string name, IconKind icon, [Localised] string coming) =>
                HudRegistry.Register(new HudOverlay { Id = id, Name = name, Icon = icon, Coming = coming });
            Coming("traffic", "Traffic", IconKind.Traffic, "Arrives with cars on the roads (M1).");
            Coming("zoning", "Zoning", IconKind.Zoning, "Arrives with zoning and buildings (M2).");
            Coming("geology", "Geology", IconKind.Geology, "Arrives with the subsurface layers (M3).");
            Coming("landvalue", "Land value", IconKind.LandValue, "Arrives with the environment fields (M4).");
            Coming("pollution", "Pollution", IconKind.Pollution, "Arrives with the environment fields (M4).");
            Coming("noise", "Noise", IconKind.Sound, "Arrives with the environment fields (M4).");
            Coming("services", "Service coverage", IconKind.Health, "Arrives with city services (M4).");
            Coming("opinion", "Opinion", IconKind.Opinion, "Arrives with politics (M7).");
        }

        // ---------- Layout ----------

        void Build()
        {
            m_Root.Clear();
            m_ToolButtons.Clear();
            m_SpeedButtons.Clear();
            var hud = Ui.Box("os-hud", "os-fill");
            hud.pickingMode = PickingMode.Ignore;
            m_Root.Add(hud);

            hud.Add(BuildTopBar());
            hud.Add(BuildBottom());

            m_Timeline = new Timeline();
            m_Timeline.OpenChanged += _ => RefreshUnread();
            m_Timeline.FocusRequested += FocusOn;
            hud.Add(m_Timeline.Root);

            bool peopleOpen = m_People != null && m_People.IsOpen;
            m_People = new PeoplePanel();
            hud.Add(m_People.Root);
            m_People.SetOpen(peopleOpen);

            m_OverlayPopup = Ui.Box("os-panel", "os-popup", "os-hidden");
            hud.Add(m_OverlayPopup);
            // Follow the button when the screen is resized or the toolbar wraps differently.
            hud.RegisterCallback<GeometryChangedEvent>(_ => PlaceOverlayPopupIfShown());
            m_Toolbar.RegisterCallback<GeometryChangedEvent>(_ => PlaceOverlayPopupIfShown());
            m_PanelLayer = hud;
            AttachPanels();

            Tooltips.Enable(m_Root);
            m_ToolbarDirty = true;
            RefreshUnread();
        }

        VisualElement BuildTopBar()
        {
            var top = Ui.Box("os-hud-top");
            top.pickingMode = PickingMode.Ignore;
            var bar = Ui.Box("os-panel", "os-topbar");

            var menu = Ui.Box("os-topbar-section");
            menu.Add(Ui.IconButton(IconKind.Menu, "Menu (Esc)", () => SetPauseMenu(true)));
            m_CityName = Ui.Raw(MapSession.Name ?? Translations.T("City"), "os-city-name");
            m_CityName.style.marginLeft = 6;
            menu.Add(m_CityName);
            bar.Add(menu);

            var date = Ui.Box("os-topbar-section");
            date.Add(new Icon(IconKind.Calendar) { style = { marginRight = 6 } });
            var dateText = Ui.Box("os-col");
            m_Date = Ui.Raw("-", "os-date");
            m_Time = Ui.Raw("-", "os-tiny", "os-dim");
            m_Time.style.unityTextAlign = TextAnchor.MiddleCenter;
            dateText.Add(m_Date);
            dateText.Add(m_Time);
            date.Add(dateText);
            m_Pace = Ui.Button(string.Empty, CyclePace, "os-pace");
            m_Pace.Add(new Icon(IconKind.Pace) { style = { width = 14, height = 14, marginRight = 4 } });
            m_PaceLabel = Ui.Raw(string.Empty);
            m_PaceLabel.pickingMode = PickingMode.Ignore;
            m_Pace.Add(m_PaceLabel);
            m_Pace.style.flexDirection = FlexDirection.Row;
            m_Pace.style.alignItems = Align.Center;
            Ui.LocaliseTooltip(m_Pace, "Calendar pace: how much calendar time passes in an hour of play. Click to change (F6).");
            date.Add(m_Pace);
            bar.Add(date);

            // The weather: a pictogram and the temperature; details in the tooltip.
            m_Weather = Ui.Box("os-topbar-section");
            m_WeatherIcon = new Icon(IconKind.Sun) { style = { marginRight = 4 } };
            m_WeatherTemperature = Ui.Raw("-", "os-stat-value");
            m_Weather.Add(m_WeatherIcon);
            m_Weather.Add(m_WeatherTemperature);
            bar.Add(m_Weather);

            var speed = Ui.Box("os-topbar-section");
            m_PauseButton = new Button(GameSpeed.TogglePause);
            m_PauseButton.AddToClassList("os-icon-button");
            m_PauseIcon = new Icon(IconKind.Pause);
            m_PauseButton.Add(m_PauseIcon);
            Ui.LocaliseTooltip(m_PauseButton, "Pause (Space)");
            speed.Add(m_PauseButton);
            IconKind[] speedIcons = { IconKind.Speed1, IconKind.Speed2, IconKind.Speed3 };
            for (int i = 0; i < GameSpeed.Steps.Length; i++)
            {
                int s = GameSpeed.Steps[i];
                Button b = Ui.IconButton(speedIcons[Mathf.Min(i, speedIcons.Length - 1)], string.Empty,
                    () => { GameSpeed.Multiplier = s; GameSpeed.Paused = false; });
                b.tooltip = Translations.T("Speed {0}× (comma and period keys)", s);
                m_SpeedButtons[s] = b;
                speed.Add(b);
            }

            bar.Add(speed);

            var stats = Ui.Box("os-topbar-section");
            var money = Ui.Box("os-stat");
            m_Money = Ui.Raw("-", "os-stat-value");
            money.Add(new Icon(IconKind.Money));
            money.Add(m_Money);
            m_MoneyTooltip = money;
            stats.Add(money);
            var population = new Button(() => m_People?.Toggle());
            population.AddToClassList("os-stat");
            population.AddToClassList("os-stat-button");
            m_Population = Ui.Raw("0", "os-stat-value");
            population.Add(new Icon(IconKind.Residents));
            population.Add(m_Population);
            Ui.LocaliseTooltip(population, "Residents (H): who lives here");
            stats.Add(population);
            bar.Add(stats);

            bar.Add(MusicWidget.Build());

            var right = Ui.Box("os-topbar-section", "os-last");
            m_TimelineButton = Ui.IconButton(IconKind.Bell, "Notifications", () => m_Timeline.SetOpen(!m_Timeline.IsOpen));
            m_Unread = Ui.Raw(string.Empty, "os-unread");
            m_Unread.pickingMode = PickingMode.Ignore;
            m_TimelineButton.Add(m_Unread);
            right.Add(m_TimelineButton);
            bar.Add(right);

            top.Add(bar);
            return top;
        }

        VisualElement BuildBottom()
        {
            var bottom = Ui.Box("os-hud-bottom");
            bottom.pickingMode = PickingMode.Ignore;
            m_Hint = Ui.Raw(string.Empty, "os-hint");
            m_Hint.pickingMode = PickingMode.Ignore;
            bottom.Add(m_Hint);
            m_Toolbar = Ui.Box("os-panel", "os-toolbar");
            bottom.Add(m_Toolbar);
            return bottom;
        }

        /// <summary>Hosts the panels other systems registered (again after a rebuild).</summary>
        void AttachPanels()
        {
            if (m_PanelLayer == null)
            {
                return;
            }

            foreach (HudPanel panel in HudRegistry.Panels)
            {
                if (panel.Root != null && panel.Root.parent != m_PanelLayer)
                {
                    m_PanelLayer.Add(panel.Root);
                }
            }
        }

        void RebuildToolbar()
        {
            m_ToolbarDirty = false;
            AttachPanels();
            m_Toolbar.Clear();
            m_ToolButtons.Clear();
            VisualElement lastGroup = null;
            foreach (IGrouping<string, HudTool> group in HudRegistry.Tools.GroupBy(t => t.Group).OrderBy(g => g.Min(t => t.Order)))
            {
                var box = Ui.Box("os-tool-group");
                var buttons = Ui.Box("os-tool-group-buttons");
                foreach (HudTool tool in group)
                {
                    HudTool t = tool;
                    Button b = null;
                    b = new Button(() =>
                    {
                        if (!b.ClassListContains("os-locked")) t.Toggle();
                    });
                    b.AddToClassList("os-tool");
                    b.Add(new Icon(t.Icon));
                    if (!string.IsNullOrEmpty(t.Key))
                    {
                        var key = Ui.Raw(t.Key, "os-tool-key");
                        key.pickingMode = PickingMode.Ignore;
                        b.Add(key);
                    }

                    Ui.LocaliseTooltip(b, t.Name);
                    buttons.Add(b);
                    m_ToolButtons.Add((t, b));
                }

                box.Add(buttons);
                m_Toolbar.Add(box);
                lastGroup = box;
            }

            // Overlays (map modes).
            var overlays = Ui.Box("os-tool-group");
            m_OverlayButton = new Button(ToggleOverlayPopup);
            m_OverlayButton.AddToClassList("os-tool");
            m_OverlayButton.Add(new Icon(IconKind.Layers));
            Ui.LocaliseTooltip(m_OverlayButton, "Overlays");
            overlays.Add(Ui.Box("os-tool-group-buttons").With(m_OverlayButton));
            overlays.AddToClassList("os-last");
            m_Toolbar.Add(overlays);
        }

        void ToggleOverlayPopup()
        {
            bool show = m_OverlayPopup.ClassListContains("os-hidden");
            m_OverlayPopup.SetShown(show);
            if (!show)
            {
                return;
            }

            m_OverlayPopup.Clear();
            foreach (HudOverlay overlay in HudRegistry.Overlays)
            {
                HudOverlay o = overlay;
                var b = Ui.IconButton(o.Icon, o.Name, () =>
                {
                    if (!o.Available) return;
                    bool now = !o.IsShown();
                    foreach (HudOverlay other in HudRegistry.Overlays.Where(x => x != o && x.Available && x.IsShown()))
                    {
                        other.Show(false);
                    }

                    o.Show(now);
                    ToggleOverlayPopup();
                }, "os-tool");
                b.EnableInClassList("os-on", o.Available && o.IsShown());
                b.EnableInClassList("os-coming", !o.Available);
                // Disabled buttons get no hover, so a coming overlay stays enabled and does nothing.
                b.tooltip = o.Available ? Translations.T(o.Name) : Translations.T(o.Name) + " · " + Translations.T(o.Coming);

                m_OverlayPopup.Add(b);
            }

            PlaceOverlayPopup();
            m_OverlayPopup.schedule.Execute(PlaceOverlayPopup);
        }

        /// <summary>
        /// Keeps the overlay list above the toolbar, by the overlay button, and inside the screen. It is anchored by its
        /// bottom and right edges, so it grows upwards from the button whatever its height; measuring
        /// the height first went wrong on the first frame (it was still zero) and let the list hang
        /// below the screen.
        /// </summary>
        void PlaceOverlayPopupIfShown()
        {
            if (m_OverlayPopup != null && !m_OverlayPopup.ClassListContains("os-hidden")) PlaceOverlayPopup();
        }

        void PlaceOverlayPopup()
        {
            if (m_OverlayPopup == null || m_OverlayButton == null || m_OverlayPopup.parent == null) return;
            Rect area = m_OverlayPopup.parent.contentRect;
            Rect button = m_OverlayButton.worldBound;
            if (float.IsNaN(area.width) || area.width <= 0f || float.IsNaN(button.width)) return;

            const float margin = 8f;
            // Above the whole toolbar, not just the button: when the toolbar wraps, the button sits on
            // a lower row and the list would cover the row above it.
            float top = m_Toolbar != null && !float.IsNaN(m_Toolbar.worldBound.yMin)
                ? Mathf.Min(button.yMin, m_Toolbar.worldBound.yMin)
                : button.yMin;
            Vector2 anchor = m_OverlayPopup.parent.WorldToLocal(new Vector2(button.xMax, top));
            float right = Mathf.Clamp(area.width - anchor.x, margin, area.width - margin);
            float bottom = Mathf.Clamp(area.height - anchor.y + 10f, margin, area.height - margin);

            m_OverlayPopup.style.top = StyleKeyword.Auto;
            m_OverlayPopup.style.left = StyleKeyword.Auto;
            m_OverlayPopup.style.right = right;
            m_OverlayPopup.style.bottom = bottom;
            // Never taller or wider than the room left above and beside the button.
            m_OverlayPopup.style.maxHeight = Mathf.Max(0f, area.height - bottom - margin);
            m_OverlayPopup.style.maxWidth = Mathf.Min(300f, Mathf.Max(0f, area.width - right - margin));
        }

        // ---------- Pause menu ----------

        void SetPauseMenu(bool open)
        {
            if (open == (m_PauseMenu != null))
            {
                return;
            }

            AudioSystem.CoveredByMenu = open;
            UiSounds.Play(open ? "ui.open" : "ui.close");
            if (!open)
            {
                m_PauseMenu.RemoveFromHierarchy();
                m_PauseMenu = null;
                GameSpeed.Paused = m_PausedBeforeMenu;
                return;
            }

            m_PausedBeforeMenu = GameSpeed.Paused;
            GameSpeed.Paused = true;
            m_PauseMenu = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.style.width = 360;
            panel.Add(Ui.Text("Paused", "os-h2"));
            panel.Add(Ui.Button("Resume", () => SetPauseMenu(false), "os-menu-item", "os-primary"));
            panel.Add(Ui.Button("Settings", ShowSettings, "os-menu-item"));
            panel.Add(Ui.Button("Save", ShowSave, "os-menu-item"));
            panel.Add(Ui.Button("Load", ShowLoad, "os-menu-item"));
            panel.Add(Ui.Button("Quit to the main menu", GameFlow.AskThenReturnToMenu, "os-menu-item"));
            panel.Add(Ui.Button("Quit the game", GameFlow.AskThenQuit, "os-menu-item", "os-quiet"));
            m_PauseMenu.Add(panel);
            m_Root.Add(m_PauseMenu);
        }

        void ShowSettings()
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.Clear();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.style.width = 760;
            panel.style.height = Length.Percent(80);
            panel.Add(SettingsPage.Build(() =>
            {
                // The HUD rebuilds itself on the language change; reopen the menu on top.
                m_PauseMenu = null;
                SetPauseMenu(true);
                ShowSettings();
            }));
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", () =>
            {
                m_PauseMenu.RemoveFromHierarchy();
                m_PauseMenu = null;
                bool paused = m_PausedBeforeMenu;
                SetPauseMenu(true);
                m_PausedBeforeMenu = paused;
            }, "os-primary")));
            m_PauseMenu.Add(panel);
        }

        /// <summary>The pause menu's save page: a name (the map and date by default) and a Save button.</summary>
        void ShowSave() => ShowSave(null);

        /// <summary>The save page; once saved, <paramref name="then"/> runs (leaving the city) instead of resuming.</summary>
        void ShowSave(System.Action then)
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.Clear();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.style.width = 480;
            panel.Add(Ui.Text("Save", "os-h2"));
            var name = new TextField { value = SaveGames.DefaultTitle() };
            panel.Add(Ui.Field("Name", name));
            var error = Ui.Raw(string.Empty, "os-error");
            Button save = null;
            save = Ui.Button("Save", () =>
            {
                string title = string.IsNullOrWhiteSpace(name.value) ? SaveGames.DefaultTitle() : name.value.Trim();
                if (System.IO.File.Exists(SaveGames.PathFor(title)) && !save.ClassListContains("os-danger"))
                {
                    // Two presses to replace an existing save.
                    save.AddToClassList("os-danger");
                    Ui.Localise(save, "Replace it?");
                    return;
                }

                var errors = new List<string>();
                if (SaveGames.Save(title, errors) == null)
                {
                    error.text = string.Join(" ", errors);
                    return;
                }

                NotificationFeed.Post(CalendarNow(), NotificationArea.General, Importance.Info, Translations.T("Saved {0}", title));
                if (then != null)
                {
                    LeaveAfterPrompt(then);
                    return;
                }

                BackToPauseMenu();
                SetPauseMenu(false);
            }, "os-primary");
            name.RegisterValueChangedCallback(_ =>
            {
                save.RemoveFromClassList("os-danger");
                Ui.Localise(save, "Save");
            });
            panel.Add(error);
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", BackToPauseMenu), Ui.Box("os-grow"), save));
            m_PauseMenu.Add(panel);
        }

        /// <summary>
        /// Asks whether to save before leaving the city (to the main menu, the
        /// desktop or another save): save first (the save page, then leave),
        /// leave without saving, or stay. Set as <see cref="GameFlow.AskBeforeLeaving"/>.
        /// </summary>
        void AskToSave(System.Action leave)
        {
            if (m_Root == null)
            {
                leave();
                return;
            }

            bool fromMenu = m_PauseMenu != null;
            SetPauseMenu(true);
            m_PauseMenu.Clear();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.style.width = 360;
            panel.Add(Ui.Box("os-row").With(new Icon(IconKind.Save) { style = { marginRight = 10 } }, Ui.Text("Save first?", "os-h2")));
            panel.Add(ChoiceButton(IconKind.Save, "Save", () => ShowSave(leave), "os-primary"));
            panel.Add(ChoiceButton(IconKind.Ban, "Don't save", () => LeaveAfterPrompt(leave), "os-danger"));
            panel.Add(ChoiceButton(IconKind.Restore, "Cancel", () =>
            {
                if (fromMenu) BackToPauseMenu();
                else SetPauseMenu(false);
            }, "os-quiet"));
            m_PauseMenu.Add(panel);
        }

        void LeaveAfterPrompt(System.Action leave)
        {
            SetPauseMenu(false);
            leave();
        }

        /// <summary>A menu button with a pictogram before its (short) text.</summary>
        static Button ChoiceButton(IconKind icon, [Localised] string english, System.Action clicked, string extraClass)
        {
            var button = new Button(clicked);
            button.AddToClassList("os-menu-item");
            button.AddToClassList("os-choice");
            button.AddToClassList(extraClass);
            button.Add(new Icon(icon));
            button.Add(Ui.Text(english));
            return button;
        }

        /// <summary>The pause menu's load page: the same list as the start menu's.</summary>
        void ShowLoad()
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.Clear();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.style.width = 760;
            panel.style.height = Length.Percent(80);
            panel.Add(LoadPage.Build());
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", BackToPauseMenu, "os-primary")));
            m_PauseMenu.Add(panel);
        }

        void BackToPauseMenu()
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.RemoveFromHierarchy();
            m_PauseMenu = null;
            bool paused = m_PausedBeforeMenu;
            SetPauseMenu(true);
            m_PausedBeforeMenu = paused;
        }

        static long CalendarNow()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        // ---------- Every frame ----------

        void Update()
        {
            if (m_Root == null)
            {
                return;
            }

            Keyboard keyboard = GameConsole.OwnsKeyboard || ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.escapeKey.wasPressedThisFrame && (m_PauseMenu != null || !m_AnyToolWasActive))
                {
                    if (!m_OverlayPopup.ClassListContains("os-hidden")) m_OverlayPopup.SetShown(false);
                    else SetPauseMenu(m_PauseMenu == null);
                }

                if (keyboard.f10Key.wasPressedThisFrame)
                {
                    SetPauseMenu(m_PauseMenu == null);
                }

                if (keyboard.hKey.wasPressedThisFrame)
                {
                    m_People.Toggle();
                }
            }

            if (m_ToolbarDirty)
            {
                RebuildToolbar();
            }

            // -osuioverlays: open the overlay list once the city runs, for scripted screenshots.
            if (!m_DevOverlaysOpened && Time.realtimeSinceStartup > 2f &&
                Presentation.Debugging.DevCommandLine.Has("-osuioverlays"))
            {
                m_DevOverlaysOpened = true;
                if (m_OverlayPopup.ClassListContains("os-hidden")) ToggleOverlayPopup();
            }

            string hint = null;
            World world = World.DefaultGameObjectInjectionWorld;
            foreach ((HudTool tool, Button button) in m_ToolButtons)
            {
                bool unlocked = string.IsNullOrEmpty(tool.Feature) || world == null || !world.IsCreated ||
                                RulesStateAccess.IsUnlocked(world.EntityManager, tool.Feature);
                if (button.ClassListContains("os-locked") == unlocked)
                {
                    button.EnableInClassList("os-locked", !unlocked);
                    button.tooltip = unlocked
                        ? Translations.T(tool.Name)
                        : Translations.T("{0} (locked by the scenario)", Translations.T(tool.Name));
                }

                if (!unlocked && tool.IsActive())
                {
                    tool.Toggle();
                }

                bool active = tool.IsActive();
                button.EnableInClassList("os-on", active);
                if (active && hint == null)
                {
                    hint = tool.Hint();
                }
            }

            m_Hint.text = hint ?? string.Empty;
            m_Hint.SetShown(!string.IsNullOrEmpty(hint));
            m_OverlayButton?.EnableInClassList("os-on", HudRegistry.Overlays.Any(o => o.Available && o.IsShown()));

            m_PauseIcon.Kind = GameSpeed.Paused ? IconKind.Play : IconKind.Pause;
            m_PauseButton.EnableInClassList("os-on", GameSpeed.Paused);
            foreach (KeyValuePair<int, Button> pair in m_SpeedButtons)
            {
                pair.Value.EnableInClassList("os-on", !GameSpeed.Paused && GameSpeed.Multiplier == pair.Key);
            }

            m_CityName.text = MapSession.Name ?? Translations.T("City");
            int residents = m_People.ResidentsNow();
            m_Population.text = residents < 0 ? "0" : DisplayUnits.Count(residents);
            m_People.Update();
            UpdateClock();
            UpdateWeather();

            GameSetup setup = GameSetup.Current;
            if (setup.Has(Cheats.UnlimitedMoney))
            {
                m_Money.text = "∞";
                m_MoneyTooltip.tooltip = Translations.T("Unlimited money (cheat)");
            }
            else if (Core.Economy.EconomySession.Current is Core.Economy.EconomyWorld economy)
            {
                long cents = economy.Budget.BalanceCents;
                m_Money.text = DisplayUnits.Money(cents / 100.0);
                m_Money.EnableInClassList("os-econ-bad", cents < 0);
                m_MoneyTooltip.tooltip = Translations.T("Municipal balance. The budget panel shows taxes, spending and loans.");
            }
            else
            {
                m_Money.text = DisplayUnits.Money(GameSession.TerraformSpent);
                m_MoneyTooltip.tooltip = Translations.T("Money spent this game.");
            }
        }

        void LateUpdate()
        {
            m_AnyToolWasActive = m_ToolButtons.Any(t => t.tool.Group != "Planning" && t.tool.IsActive());
        }

        void UpdateClock()
        {
            if (!TryGetClock(out SimClock clock))
            {
                m_Date.text = "-";
                return;
            }

            m_Date.text = GameDates.Day(clock.CalendarMs);
            m_Time.text = GameDates.Time(clock.CalendarMs);
            m_PaceLabel.text = clock.Pace switch
            {
                CalendarPace.WeekPerHour => Translations.T("1 wk/h"),
                CalendarPace.MonthPerHour => Translations.T("1 mo/h"),
                _ => Translations.T("1 d/h"),
            };

            long day = clock.DayNumber;
            long month = GameCalendar.MonthNumber(clock.CalendarMs);
            if (m_LastMonth != long.MinValue && month != m_LastMonth)
            {
                CalendarDate d = clock.Date;
                bool newYear = d.Month == 1;
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, newYear ? Importance.Notable : Importance.Info,
                    newYear ? Translations.T("Happy new year: {0}", d.Year) : Translations.T("{0} {1} begins", GameDates.MonthName(d.Month), d.Year));
            }

            if (m_LastPace.HasValue && m_LastPace.Value != clock.Pace)
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Time now runs at {0}.", GameFlow.PaceName(clock.Pace)));
            }

            m_LastDay = day;
            m_LastMonth = month;
            m_LastPace = clock.Pace;
            RefreshUnread();
        }

        long m_WeatherHourShown = long.MinValue;
        WeatherCondition m_WeatherConditionShown;

        void UpdateWeather()
        {
            if (!WeatherReport.HasWeather || !TryGetClock(out SimClock clock))
            {
                m_Weather.SetShown(false);
                return;
            }

            m_Weather.SetShown(true);
            WeatherState w = WeatherReport.Current;
            bool night = SkySession.SkyAt(clock.CalendarMs).IsNight;
            m_WeatherIcon.Kind = WeatherIcon(w.Condition, night, w.WindSpeed);
            // Refresh once an hour, or when forced weather changes the current hour.
            long key = w.HourNumber * 64 + (long)w.Override * 4 + (long)w.Condition % 4;
            if (key == m_WeatherHourShown && w.Condition == m_WeatherConditionShown)
            {
                return;
            }

            m_WeatherHourShown = key;
            m_WeatherConditionShown = w.Condition;
            m_WeatherTemperature.text = DisplayUnits.Temperature(w.Temperature);
            m_Weather.tooltip = SkyConsoleCommands.DescribeWeather(w);
        }

        /// <summary>The pictogram for a weather condition.</summary>
        public static IconKind WeatherIcon(WeatherCondition condition, bool night, float windSpeed) => condition switch
        {
            WeatherCondition.Clear => windSpeed > 12f ? IconKind.Wind : night ? IconKind.Moon : IconKind.Sun,
            WeatherCondition.PartlyCloudy => night ? IconKind.CloudMoon : IconKind.CloudSun,
            WeatherCondition.Overcast => IconKind.Cloud,
            WeatherCondition.Fog => IconKind.Fog,
            WeatherCondition.Drizzle => IconKind.Drizzle,
            WeatherCondition.Rain or WeatherCondition.HeavyRain => IconKind.Rain,
            WeatherCondition.Sleet => IconKind.Sleet,
            WeatherCondition.Snow => IconKind.Snow,
            WeatherCondition.Thunderstorm => IconKind.Storm,
            _ => IconKind.Sun,
        };

        void RefreshUnread()
        {
            if (m_Unread == null || m_Timeline == null)
            {
                return;
            }

            int unread = m_Timeline.Unread;
            m_Unread.text = unread > 99 ? "99+" : unread.ToString();
            m_Unread.SetShown(unread > 0);
        }

        void CyclePace()
        {
            if (!TryGetClock(out SimClock clock))
            {
                return;
            }

            CalendarPace next = clock.Pace switch
            {
                CalendarPace.DayPerHour => CalendarPace.WeekPerHour,
                CalendarPace.WeekPerHour => CalendarPace.MonthPerHour,
                _ => CalendarPace.DayPerHour,
            };
            CommandQueue.Enqueue(new SetCalendarPaceCommand(next));
        }

        void FocusOn(Notification n)
        {
            if (!n.HasLocation)
            {
                return;
            }

            FindAnyObjectByType<RtsCameraController>()?.JumpTo(n.Location);
        }

        bool TryGetClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            if (m_QueryWorld != world)
            {
                m_ClockQuery = world.EntityManager.CreateEntityQuery(typeof(SimClock));
                m_QueryWorld = world;
            }

            return m_ClockQuery.TryGetSingleton(out clock);
        }
    }
}
