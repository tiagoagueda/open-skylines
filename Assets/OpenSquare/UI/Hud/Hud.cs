using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Sky;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Presentation.Audio;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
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
        Label m_PlayerRole;
        Label m_CheatsBadge;
        Cheats m_CheatsShown;
        Label m_Date;
        Label m_Time;
        int m_TimeOffset = int.MinValue;
        string m_TimeZoneId;
        VisualElement m_Weather;
        Icon m_WeatherIcon;
        Label m_WeatherTemperature;
        Button m_Pace;
        Button m_SpeedButton;
        Icon m_SpeedIcon;
        int? m_SpeedShown;
        int? m_BehindShown;
        Label m_SpeedLabel;
        Button m_RunUntilButton;
        (bool running, Importance target)? m_RunUntilShown;
        Button m_PausedBanner;
        (bool mayResume, string reason)? m_BannerShown;
        bool m_RunStopped;
        CalendarPace? m_PaceTooltipShown;
        ConstructionSpeed m_PaceTooltipConstruction;
        Label m_Money;
        VisualElement m_MoneyTooltip;
        Label m_PaceLabel;
        Label m_Population;
        Label m_Hint;
        VisualElement m_Toolbar;
        readonly List<(HudTool tool, Button button)> m_ToolButtons = new List<(HudTool, Button)>();
        readonly List<(HudMenu menu, Button button, Icon icon)> m_MenuButtons = new List<(HudMenu, Button, Icon)>();
        readonly List<(HudMenuOption option, VisualElement element, Label value)> m_OptionElements = new List<(HudMenuOption, VisualElement, Label)>();

        /// <summary>What an option's tooltip was last written for, by <see cref="HudBlock"/> (a refusal is its own key).</summary>
        static readonly string[] BlockKeys = { "", "locked", "refused", "state", "office" };
        HashSet<string> m_ActiveGroups = new HashSet<string>();

        // Kept between frames so Update allocates nothing in the usual case (issue #558).
        HashSet<string> m_ActiveGroupsNow = new HashSet<string>();
        readonly List<HudTool> m_ToolsScratch = new List<HudTool>();
        readonly Dictionary<string, List<HudTool>> m_ToolsByGroup = new Dictionary<string, List<HudTool>>();
        int m_ResidentsShown = int.MinValue;
        long m_MoneyShown = long.MinValue;
        int m_MoneyKindShown = -1;
        string m_LanguageShown;
        VisualElement m_Submenu;
        ScrollView m_SubmenuRows; // the submenu's option rows, under its tools (#875)
        float m_SubmenuRowsMax = -1f;
        string m_OpenMenu;
        Button m_OverlayButton;
        VisualElement m_OverlayPopup;
        Timeline m_Timeline;
        NewsTickerStrip m_Ticker;
        PeoplePanel m_People;
        Button m_TimelineButton;
        Label m_Unread;
        VisualElement m_PauseMenu;
        VisualElement m_PanelLayer;
        bool m_PausedBeforeMenu;
        bool m_AnyToolWasActive;
        bool m_ToolbarDirty = true;
        bool m_DevOverlaysOpened;
        bool m_PlayOnSent;

        // Co-op roles (issue #375): who holds which office when the toolbar was last built, checked a few times a second.
        string m_RoleSignature = string.Empty;
        Core.Politics.GovernanceState m_RoleState;
        float m_NextRoleCheck;

        EntityQuery m_ClockQuery;
        World m_QueryWorld;
        long m_LastDay = long.MinValue;
        long m_LastMonth = long.MinValue;
        CalendarPace? m_LastPace;

        RoadTool m_RoadTool;
        TerraformTool m_TerraformTool;
        LandUseTool m_LandUseTool;
        GeologyTool m_GeologyTool;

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
            m_GeologyTool = FindAnyObjectByType<GeologyTool>();
            RegisterBuiltIns();

            m_Root = Ui.CreateDocument(gameObject);
            Build();
            ToolCoordinator.GameUiShowsToolbar = true;
            ToolCoordinator.PointerOverUi = screen => Ui.IsPointerOver(m_Root, screen) || HudLayout.IsPointerOverModal(screen);
            GameFlow.AskBeforeLeaving = AskToSave;
            HudRegistry.Changed += MarkToolbarDirty;
            Translations.Changed += Rebuild;

            // "Run until something needs me" (#635) does not stop for advisors the player muted, and shows what stopped it.
            // Nor for alerts snoozed on the timeline (#679).
            RunUntil.Wanted = n => !NotificationFeed.IsSnoozed(n)
                && !(Core.Advisors.AdvisorBoard.IsAdvisorSource(n.Source, out NotificationArea advisor) && UserSettings.Current.IsAdvisorMuted(advisor));
            RunUntil.Stopped += OnRunStopped;
            RunUntil.Preferred = () => UserSettings.Current.RunUntilMinimum; // the button and the / key (#710)

            // The auto-pause rules chosen in the settings (#709).
            AutoPause.Choices = () => UserSettings.Current.PauseChoices;
            AutoPause.Attach();

            // Follow, citizen cam, photo mode, screenshots and the camera's console commands.
            gameObject.AddComponent<CameraHud>();

            // Developer switch: -osuitool road.straight turns that toolbar tool on (to see its submenu in a screenshot).
            string startTool = Presentation.Debugging.DevCommandLine.Value("-osuitool");
            if (startTool != null)
            {
                m_Root.schedule.Execute(() => HudRegistry.Tools.FirstOrDefault(t => t.Id == startTool)?.Toggle()).ExecuteLater(500);
            }

            // Developer switch: -osuipanel people|notifications|pause opens a panel that has no toolbar tool (for screenshots).
            string startPanel = Presentation.Debugging.DevCommandLine.Value("-osuipanel");
            if (startPanel != null)
            {
                m_Root.schedule.Execute(() =>
                {
                    switch (startPanel)
                    {
                        case "people": m_People?.SetOpen(true); break;
                        case "notifications": m_Timeline?.SetOpen(true); break;
                        case "pause": SetPauseMenu(true); break;
                    }
                }).ExecuteLater(500);
            }
        }

        void OnDestroy()
        {
            ToolCoordinator.GameUiShowsToolbar = false;
            ToolCoordinator.PointerOverUi = null;
            ToolCoordinator.ToolInHand = false;
            AudioSystem.CoveredByMenu = false;
            if (GameFlow.AskBeforeLeaving == (System.Action<System.Action>)AskToSave) GameFlow.AskBeforeLeaving = null;
            HudRegistry.Changed -= MarkToolbarDirty;
            Translations.Changed -= Rebuild;
            RunUntil.Stopped -= OnRunStopped;
            RunUntil.Wanted = null;
            RunUntil.Preferred = null;
            RunUntil.Abandon();
            AutoPause.Detach();
            AutoPause.Choices = null;

            // The tools these entries drive belong to this city; a new city registers its own.
            HudRegistry.Clear();
        }

        // Raised in the middle of whatever posted the notification: the timeline opens at the next refresh.
        void OnRunStopped(Notification n)
        {
            m_RunStopped = true;
            AutoPause.Explain(n);
        }

        void MarkToolbarDirty()
        {
            m_ToolbarDirty = true;
            m_ToolsByGroup.Clear();
        }

        /// <summary>The registered tools of <paramref name="group"/>, in their order; kept until the registry changes.</summary>
        List<HudTool> ToolsOf(string group)
        {
            group ??= string.Empty;
            if (!m_ToolsByGroup.TryGetValue(group, out List<HudTool> list))
            {
                list = new List<HudTool>();
                IReadOnlyList<HudTool> tools = HudRegistry.Tools;
                for (int i = 0; i < tools.Count; i++)
                {
                    if ((tools[i].Group ?? string.Empty) == group) list.Add(tools[i]);
                }

                m_ToolsByGroup[group] = list;
            }

            return list;
        }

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

        /// <summary>A road's or track's building price a kilometre on open ground (#600); earthworks, bridges and tunnels come on top.</summary>
        internal static HudPrice RoadPrice(CrossSection section) =>
            section == null ? HudPrice.None : HudPrice.PerKm(RoadCosts.Build(section, 1000.0).Total);

        /// <summary>
        /// Whether a row of the roads submenu applies to the road tool in hand (#875): the chosen road's rows
        /// for drawing, upgrading, the grid and a second deck; slopes, bridges, height and tunnels for drawing
        /// as the slope mode uses them (as the tool's hint names them); each tool's own row with it. With no
        /// tool, the presets only. A row it does not know is always shown.
        /// </summary>
        public static bool RoadRowShown(string row, RoadTool.Mode mode, RoadVerticalMode vertical, bool deckInHand)
        {
            bool drawing = mode is RoadTool.Mode.StraightRoad or RoadTool.Mode.CurvedRoad;
            bool section = drawing || mode is RoadTool.Mode.Upgrade or RoadTool.Mode.Grid || deckInHand;
            return row switch
            {
                "presets" => section || mode == RoadTool.Mode.None,
                "vertical" => drawing,
                "bridge" => drawing && vertical.Elevates(),
                "height" => drawing && vertical != RoadVerticalMode.FollowTerrain,
                "dig" or "bores" or "tunnel-services" => drawing && vertical.Tunnels(),
                "roundabout" => mode == RoadTool.Mode.Roundabout,
                "grid" => mode == RoadTool.Mode.Grid,
                "speedzone" => mode == RoadTool.Mode.SpeedZone,
                "underground" or "street" or "speed" or "parking" or "chargers" or "tram-gauge" => section,
                _ => true,
            };
        }

        /// <summary>The road the tool builds: a pictogram per road preset, the name in the tooltip (tram track of its own is in the Tracks menu).</summary>
        public static void RegisterRoadPresets(RoadTool road)
        {
            for (int i = 0; i < RoadPresets.Ids.Count; i++)
            {
                string presetId = RoadPresets.Ids[i];
                CrossSection preset = RoadPresets.Get(presetId);
                if (preset.Network != TrackNetwork.Road)
                {
                    continue;
                }

                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.preset." + presetId, Group = "Roads", Row = "presets", Order = 100 + i,
                    Name = preset.Name ?? presetId, LucideIcon = RoadPresetIcon(preset),
                    IsSelected = () => RoadTool.Section.Id == presetId,
                    Price = () => RoadPrice(preset),
                    // Trunk roads and motorways are the state's: greyed unless the player holds the state's office (god mode).
                    Permission = () => RoadCosts.PermissionFor(preset, null),
                    AsksState = () => RoadTool.AsksTheState(preset), // greyed, and still drawn to ask for (#608)
                    Select = () =>
                    {
                        CrossSection chosen = RoadPresets.Get(presetId, GameSetup.Current.TrafficSides.Road);
                        if (chosen == null) return;
                        RoadTool.Section = RoadTool.WithStarterLines(chosen); // a town street's water and power (#638)
                        if (road.CurrentMode is RoadTool.Mode.None or RoadTool.Mode.Bulldoze) road.SetMode(RoadTool.Mode.StraightRoad);
                    },
                });
            }
        }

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
                    Price = mode is RoadTool.Mode.StraightRoad or RoadTool.Mode.CurvedRoad
                        ? (System.Func<HudPrice>)(() => RoadPrice(RoadTool.Section)) : null,
                });
                Road("road.straight", "Road", IconKind.Road, "1", RoadTool.Mode.StraightRoad);
                Road("road.curved", "Curved road", IconKind.CurvedRoad, "2", RoadTool.Mode.CurvedRoad);
                Road("road.bulldoze", "Bulldoze", IconKind.Bulldoze, "3", RoadTool.Mode.Bulldoze);
                Road("road.upgrade", "Upgrade a road to the chosen road", IconKind.RoadUpgrade, "U", RoadTool.Mode.Upgrade);
                Road("road.junction", "Junctions: lights, priority, crossings, tolls", IconKind.Junction, "J", RoadTool.Mode.Junction);
                Road("road.roundabout", "Roundabout", IconKind.Roundabout, "O", RoadTool.Mode.Roundabout);
                GridHud.Register(road); // a rectangle of streets (#686)
                AreaBulldozeHud.Register(FindAnyObjectByType<AreaBulldozeTool>()); // rectangle demolition with filters (#689)
                HudRegistry.Register(new HudMenu { Group = "Roads", Name = "Roads", Icon = IconKind.Road });

                RegisterRoadPresets(road);

                StarterStreetsHud.Register(); // the switch for bare streets (#638)
                SpeedZoneHud.Register(road); // painting a speed limit over an area (#734)

                RegisterTracks(road);

                // Roundabout sizes, the real width beside the pictogram, in the player's units (#776).
                void RoundaboutOption(string id, [Localised] string name, string icon, RoundaboutSize size, int acrossM, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "roundabout", Order = order, Name = name, LucideIcon = icon,
                    Value = () => DisplayUnits.Height(acrossM),
                    IsSelected = () => RoadTool.RoundaboutSize == size,
                    Select = () =>
                    {
                        RoadTool.RoundaboutSize = size;
                        if (road.CurrentMode != RoadTool.Mode.Roundabout) road.SetMode(RoadTool.Mode.Roundabout);
                    },
                });
                RoundaboutOption("road.roundabout.compact", "Compact roundabout, one lane", "circle-dot", RoundaboutSize.Compact, 26, 310);
                RoundaboutOption("road.roundabout.single", "Single-lane roundabout", "circle", RoundaboutSize.SingleLane, 36, 311);
                RoundaboutOption("road.roundabout.two-lane", "Two-lane roundabout", "target", RoundaboutSize.TwoLane, 50, 312);
                RoundaboutOption("road.roundabout.turbo", "Turbo roundabout, two lanes kept apart: pick your lane before entering",
                    "refresh-ccw", RoundaboutSize.Turbo, 46, 313);
                RoundaboutOption("road.roundabout.signalised", "Signalised roundabout, two lanes, traffic lights at every entry",
                    "ellipsis-vertical", RoundaboutSize.Signalised, 60, 314);

                // How new roads meet the ground: a choice, not a tool, so it is a submenu row. G cycles it while drawing.
                void Slope(string id, [Localised] string name, IconKind icon, RoadVerticalMode vertical, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "vertical", Order = order, Name = name, Icon = icon,
                    IsSelected = () => RoadTool.Vertical == vertical,
                    Select = () =>
                    {
                        RoadTool.SetVertical(vertical);
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                });
                Slope("road.slope.terrain", "Follow the terrain (G)", IconKind.RoadFollowTerrain, RoadVerticalMode.FollowTerrain, 200);
                Slope("road.slope.adapt", "Constant slope, adapt the terrain (G)", IconKind.RoadAdaptTerrain, RoadVerticalMode.ConstantSlopeGraded, 201);
                Slope("road.slope.elevated", "Constant slope, elevated where high (G)", IconKind.RoadElevated, RoadVerticalMode.ConstantSlopeElevated, 202);
                Slope("road.slope.tunnel", "Constant slope, elevated where high, tunnel where deep (G)", IconKind.RoadTunnel, RoadVerticalMode.ConstantSlopeTunnel, 203);

                // Cuttings and embankments on retaining walls instead of slopes (#571): a switch beside the slopes.
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.slope.walls", Group = "Roads", Row = "vertical", Order = 204, LucideIcon = "brick-wall",
                    Name = "Retaining walls instead of slopes: the road takes only its own width, at the walls' price",
                    IsSelected = () => RoadTool.Walls,
                    Select = () => RoadTool.Walls = !RoadTool.Walls,
                });

                // Bridges of elevated roads: a pictogram per type. B cycles it while drawing.
                void Bridge(string id, [Localised] string name, string icon, Core.Roads.Bridges.BridgeStyle style, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "bridge", Order = order, Name = name, LucideIcon = icon,
                    IsSelected = () => RoadTool.Bridge == style,
                    Select = () =>
                    {
                        RoadTool.Bridge = style;
                        if (!RoadTool.Vertical.Elevates()) RoadTool.SetVertical(RoadVerticalMode.ConstantSlopeElevated);
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                });
                Bridge("road.bridge.auto", "Bridge type chosen by span (B)", GameIcons.BridgeAuto, Core.Roads.Bridges.BridgeStyle.Auto, 250);
                Bridge("road.bridge.viaduct", "Viaduct (B)", GameIcons.BridgeViaduct, Core.Roads.Bridges.BridgeStyle.Viaduct, 251);
                Bridge("road.bridge.girder", "Girder bridge (B)", GameIcons.BridgeGirder, Core.Roads.Bridges.BridgeStyle.Girder, 252);
                Bridge("road.bridge.arch", "Arch bridge (B)", GameIcons.BridgeArch, Core.Roads.Bridges.BridgeStyle.Arch, 253);
                Bridge("road.bridge.cable", "Cable-stayed bridge (B)", GameIcons.BridgeCableStayed, Core.Roads.Bridges.BridgeStyle.CableStayed, 254);
                Bridge("road.bridge.suspension", "Suspension bridge (B)", GameIcons.BridgeSuspension, Core.Roads.Bridges.BridgeStyle.Suspension, 255);
                // Movable bridges, opening for boats (#39).
                Bridge("road.bridge.bascule", "Bascule bridge, opens for boats (B)", "chevrons-up", Core.Roads.Bridges.BridgeStyle.Bascule, 256);
                Bridge("road.bridge.swing", "Swing bridge, opens for boats (B)", "rotate-ccw", Core.Roads.Bridges.BridgeStyle.Swing, 257);
                Bridge("road.bridge.lift", "Vertical lift bridge, opens for boats (B)", "arrow-up-from-line", Core.Roads.Bridges.BridgeStyle.VerticalLift, 258);

                // Height of new road ends above the ground (constant slopes): [ and ] while drawing.
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.height.lower", Group = "Roads", Row = "height", Order = 260,
                    Name = "Lower new road ends ([)", LucideIcon = "arrow-down-to-line", Select = () => RoadTool.Elevation -= 1f,
                });
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.height.value", Group = "Roads", Row = "height", Order = 261,
                    Name = "Height of new road ends above the ground (below it, negative, in tunnel mode)", LucideIcon = GameIcons.RoadHeight, Value = () => DisplayUnits.Length(RoadTool.Elevation),
                });
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.height.raise", Group = "Roads", Row = "height", Order = 262,
                    Name = "Raise new road ends (])", LucideIcon = "arrow-up-from-line", Select = () => RoadTool.Elevation += 1f,
                });

                // The chosen road's speed limit, its class default and the heavy-vehicle limit.
                RoadSpeedOptions.Register();

                // The lane editor's button (#159): single lanes of the chosen road, with pictograms.
                LaneEditorHud.RegisterOptions(road);

                // How tunnels are dug: shown with the tunnel slope only. M cycles it while drawing.
                void DigOption(string id, [Localised] string name, string lucide, Core.Underground.DigMethod? dig, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "dig", Order = order, Name = name, LucideIcon = lucide,
                    IsSelected = () => RoadTool.Vertical == RoadVerticalMode.ConstantSlopeTunnel && RoadTool.Dig == dig,
                    Select = () =>
                    {
                        RoadTool.SetVertical(RoadVerticalMode.ConstantSlopeTunnel);
                        RoadTool.Dig = dig;
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                });
                DigOption("road.dig.auto", "Tunnels: the method the ground suggests (M)", "gem", null, 300);
                DigOption("road.dig.cut", "Tunnels: cut and cover, cheap when shallow, closes the surface while it lasts (M)", "shovel", Core.Underground.DigMethod.CutAndCover, 301);
                DigOption("road.dig.tbm", "Tunnels: tunnel boring machine, dear to set up, fast in soft ground (M)", "cog", Core.Underground.DigMethod.TunnelBoring, 302);
                DigOption("road.dig.blast", "Tunnels: drill and blast, for rock (M)", "pickaxe", Core.Underground.DigMethod.DrillAndBlast, 303);
                DigOption("road.dig.immersed", "Tunnels: immersed tube, sunk into a trench in the river or sea bed (M)", "waves", Core.Underground.DigMethod.ImmersedTube, 304);

                // How a tunnel's bores are laid out (#617): a row beside the dig method's. Shift+M cycles it while drawing.
                void BoreOption(string id, [Localised] string name, string lucide, string count, Core.Underground.TunnelLayout layout, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "bores", Order = order, Name = name, LucideIcon = lucide, Value = count == null ? null : () => count,
                    IsSelected = () => RoadTool.Vertical == RoadVerticalMode.ConstantSlopeTunnel && RoadTool.Layout == layout,
                    Select = () =>
                    {
                        RoadTool.SetVertical(RoadVerticalMode.ConstantSlopeTunnel);
                        RoadTool.Layout = layout;
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                });
                BoreOption("road.bores.auto", "Tunnel bores: as the tunnel rules suggest (Shift+M)", "sparkles", null, Core.Underground.TunnelLayout.Auto, 305);
                BoreOption("road.bores.one", "Tunnel bores: one bore (Shift+M)", "circle", "1", Core.Underground.TunnelLayout.SingleBore, 306);
                BoreOption("road.bores.twin", "Tunnel bores: twin bores, one per direction (Shift+M)", "circle", "2", Core.Underground.TunnelLayout.TwinBore, 307);

                // What tunnels carry besides traffic: utility lines through the bore.
                void ServicesOption(string id, [Localised] string name, TunnelServices services, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = id, Group = "Roads", Row = "tunnel-services", Order = order, Name = name, LucideIcon = TunnelServicePresets.Icon(services),
                    IsSelected = () => RoadTool.Vertical == RoadVerticalMode.ConstantSlopeTunnel && RoadTool.Services == services,
                    Select = () =>
                    {
                        RoadTool.SetVertical(RoadVerticalMode.ConstantSlopeTunnel);
                        RoadTool.Services = services;
                        if (road.CurrentMode != RoadTool.Mode.StraightRoad && road.CurrentMode != RoadTool.Mode.CurvedRoad)
                        {
                            road.SetMode(RoadTool.Mode.StraightRoad);
                        }
                    },
                });
                ServicesOption("road.tunnel.services.road", "Tunnels carry only the road's own lines", TunnelServices.AsTheRoad, 310);
                ServicesOption("road.tunnel.services.own", "Tunnels carry their own supply: low voltage and fibre", TunnelServices.Own, 311);
                ServicesOption("road.tunnel.services.utilities", "Tunnels carry utilities: medium and low voltage, fibre, water main", TunnelServices.Utilities, 312);
                ServicesOption("road.tunnel.services.energy", "Tunnels carry energy: 60 kV and medium voltage, fibre, gas, district heating", TunnelServices.Energy, 313);
                ServicesOption("road.tunnel.services.all", "Tunnels carry everything: 60 kV and medium voltage, fibre, water, gas, district heating", TunnelServices.All, 314);

                // Supplements of the chosen road: what goes under it, then what is on it. Each a toggle.
                void Supplement(RoadSupplement supplement, string row, int order) => HudRegistry.Register(new HudMenuOption
                {
                    Id = "road.supplement." + supplement, Group = "Roads", Row = row, Order = order,
                    Name = RoadSupplements.Name(supplement), LucideIcon = RoadSupplements.Icon(supplement),
                    IsSelected = () => RoadSupplements.Has(RoadTool.Section, supplement),
                    Select = () =>
                    {
                        CrossSection next = RoadSupplements.Toggle(RoadTool.Section, supplement);
                        if (next.Validate().Count == 0) RoadTool.Section = next;
                        if (road.CurrentMode is RoadTool.Mode.None or RoadTool.Mode.Bulldoze or RoadTool.Mode.Junction) road.SetMode(RoadTool.Mode.StraightRoad);
                    },
                });
                for (int i = 0; i < RoadSupplements.Utilities.Length; i++)
                {
                    Supplement(RoadSupplements.Utilities[i], "underground", 300 + i);
                }

                for (int i = 0; i < RoadSupplements.Street.Length; i++)
                {
                    Supplement(RoadSupplements.Street[i], "street", 400 + i);
                }

                // Kerbside parking: layout of the bays, bays reserved for special uses, chargers.
                void Parking(string id, string row, int order, string name, string icon, System.Func<bool> selected, System.Func<CrossSection, CrossSection> apply, System.Func<string> value = null) =>
                    HudRegistry.Register(new HudMenuOption
                    {
                        Id = id, Group = "Roads", Row = row, Order = order, Name = name, LucideIcon = icon, IsSelected = selected, Value = value,
                        Select = () =>
                        {
                            CrossSection next = apply(RoadTool.Section);
                            if (next.Validate().Count == 0) RoadTool.Section = next;
                            if (road.CurrentMode is RoadTool.Mode.None or RoadTool.Mode.Bulldoze or RoadTool.Mode.Junction) road.SetMode(RoadTool.Mode.StraightRoad);
                        },
                    });
                bool HasParking() => RoadTool.Section.Has(LaneType.Parking);
                for (int i = 0; i < KerbParkingChoices.Layouts.Length; i++)
                {
                    ParkingLayout layout = KerbParkingChoices.Layouts[i];
                    Parking("road.parking." + layout, "parking", 500 + i, KerbParkingChoices.LayoutName(layout), KerbParkingChoices.LayoutIcon(layout),
                        () => HasParking() && RoadTool.Section.Kerb.Layout == layout, s => KerbParkingChoices.SetLayout(s, layout));
                }

                for (int i = 0; i < KerbParkingChoices.Uses.Length; i++)
                {
                    BayUse use = KerbParkingChoices.Uses[i];
                    Parking("road.bays." + use, "parking", 510 + i, KerbParkingChoices.UseName(use), KerbParkingChoices.UseIcon(use),
                        () => HasParking() && RoadTool.Section.Kerb.PerHundred(use) > 0, s => KerbParkingChoices.ToggleReserved(s, use),
                        () => HasParking() && RoadTool.Section.Kerb.PerHundred(use) > 0 ? DisplayUnits.PerHundredLength(RoadTool.Section.Kerb.PerHundred(use)) : null);
                }

                for (int i = 0; i < Chargers.All.Length; i++)
                {
                    ChargerKind charger = Chargers.All[i];
                    Parking("road.charger." + charger, "chargers", 530 + i, KerbParkingChoices.ChargerName(charger), Chargers.Icon(charger),
                        () => HasParking() && RoadTool.Section.Kerb.EvCharging > 0 && RoadTool.Section.Kerb.Charger == charger,
                        s => KerbParkingChoices.SetCharger(s, charger));
                }

                // Each row only with the mode it applies to, so the submenu leaves the map clear (#875).
                // Their keys (G, B, M, [ and ]) work whether the row is shown or not.
                PathTool paths = FindAnyObjectByType<PathTool>();
                bool DeckInHand() => paths != null && paths.Spec?.Id != null && paths.Spec.Id.StartsWith("road.deck.", System.StringComparison.Ordinal);

                // The gauge of the tram lines of the chosen street, the choices of the Tracks menu's tram row (#612, #829); only with tram lines in it.
                System.Collections.Generic.List<int> tramGauges = Core.Rail.RailPicker.TramGauges(Core.Rail.RailRules.Current);
                for (int i = 0; i < tramGauges.Count; i++)
                {
                    int gauge = tramGauges[i];
                    HudRegistry.Register(new HudMenuOption
                    {
                        Id = "road.tram-gauge." + gauge, Group = "Roads", Row = "tram-gauge", Order = 600 + i,
                        Name = Translations.Mark("Tram track gauge: a tram only runs on track of its own gauge"), LucideIcon = "ruler",
                        Label = () => DisplayUnits.Millimetres(gauge),
                        Shown = () => RoadSupplements.HasTramLines(RoadTool.Section) && RoadRowShown("tram-gauge", road.CurrentMode, RoadTool.Vertical, DeckInHand()),
                        IsSelected = () => RoadSupplements.HasTramLines(RoadTool.Section) && RoadSupplements.TramGaugeMm(RoadTool.Section) == gauge,
                        Select = () => RoadTool.Section = RoadSupplements.WithTramGauge(RoadTool.Section, gauge),
                    });
                }

                foreach (HudMenuOption option in HudRegistry.Options)
                {
                    if (option.Group != "Roads" || option.Shown != null) continue;
                    string row = option.Row;
                    option.Shown = () => RoadRowShown(row, road.CurrentMode, RoadTool.Vertical, DeckInHand());
                }
            }

            if (m_TerraformTool != null)
            {
                TerraformTool terraform = m_TerraformTool;
                void Ground(string id, [Localised] string name, IconKind icon, string key, TerraformOperation operation) => HudRegistry.Register(new HudTool
                {
                    Id = id, Group = "Terrain", Order = 10, Name = name, Icon = icon, Key = key, Feature = Features.Terraform,
                    IsActive = () => terraform != null && terraform.IsActive && terraform.Mode == TerraformTool.GroundMode.Brush && terraform.Operation == operation,
                    Toggle = () =>
                    {
                        if (terraform.IsActive && terraform.Mode == TerraformTool.GroundMode.Brush && terraform.Operation == operation) terraform.Deactivate();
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

                        string step = Translations.T("Brush {0}: each step moves {1} for {2}.",
                            DisplayUnits.Length(terraform.Radius), DisplayUnits.Volume(terraform.Estimate.Volume), DisplayUnits.Money(terraform.Estimate.Cost));
                        int spacing = terraform.DetailSpacing;
                        return how + "\n" + (spacing > 0 ? step + " " + Translations.T("Fine detail: every {0}.", DisplayUnits.Height(spacing)) : step);
                    },
                });
                Ground("terrain.raise", "Raise the ground", IconKind.Raise, "4", TerraformOperation.Raise);
                Ground("terrain.lower", "Lower the ground", IconKind.Lower, "5", TerraformOperation.Lower);
                Ground("terrain.flatten", "Flatten to where the stroke starts", IconKind.Flatten, "6", TerraformOperation.Flatten);
                Ground("terrain.smooth", "Smooth", IconKind.Smooth, "7", TerraformOperation.Smooth);
                Ground("terrain.restore", "Restore the original ground", IconKind.Restore, "8", TerraformOperation.Restore);
                GroundHud.Register(terraform); // an even slope between two clicks, levelling to a typed height (#699)
                HudRegistry.Register(new HudMenu { Group = "Terrain", Name = "Terraforming", Icon = IconKind.Mountain });
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "terrain.brush.smaller", Group = "Terrain", Row = "brush", Order = 100, Feature = Features.Terraform,
                    Name = "Smaller brush ([)", Icon = IconKind.Minus, Select = () => terraform.ResizeBrush(false),
                });
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "terrain.brush.size", Group = "Terrain", Row = "brush", Order = 101, Feature = Features.Terraform,
                    Name = "Brush size", LucideIcon = "circle-dot", Value = () => DisplayUnits.Length(terraform.Radius),
                });
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "terrain.brush.larger", Group = "Terrain", Row = "brush", Order = 102, Feature = Features.Terraform,
                    Name = "Larger brush (])", Icon = IconKind.Plus, Select = () => terraform.ResizeBrush(true),
                });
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
                        ? Translations.T("Pick a class in the legend and paint. Ctrl+Z undoes the last stroke.")
                        : Translations.T("What may be built where. Pick a class in the legend and paint a change: politics decides it as the ruleset says. Ctrl+Z undoes the last stroke."),
                });
                HudRegistry.Register(new HudOverlay
                {
                    Id = "landuse", Name = "Land-use plan", Icon = IconKind.LandUse,
                    IsShown = () => landUse != null && landUse.Shown,
                    Show = shown => landUse.Show(shown),
                });
            }

            // The geology units under the map (details: the geology console command);
            // with its legend, and in the scenario editor its brush (GeologyTool).
            if (m_GeologyTool != null)
            {
                GeologyTool geology = m_GeologyTool;
                HudRegistry.Register(new HudTool
                {
                    Id = "terrain.geology", Group = "Terrain", Order = 10, Name = "Geology", Icon = IconKind.Geology,
                    IsActive = () => geology != null && geology.Shown,
                    Toggle = () => geology.Show(!geology.Shown),
                    Hint = () => geology.Hint(),
                });
            }

            HudRegistry.Register(new HudOverlay
            {
                Id = "geology", Name = "Geology", Icon = IconKind.Geology,
                IsShown = () => MapSession.HasMap && TerrainRenderer.Overlay == MapSession.Current.Geology,
                Show = shown =>
                {
                    if (!MapSession.HasMap) return;
                    if (m_GeologyTool != null)
                    {
                        m_GeologyTool.Show(shown);
                        return;
                    }

                    if (shown)
                    {
                        TerrainRenderer.Overlay = MapSession.Current.Geology;
                        TerrainRenderer.OverlayColours = v => GeologyLayer.Colour((OpenSquare.Core.Geology.GeologyUnit)v);
                    }
                    else if (TerrainRenderer.Overlay == MapSession.Current.Geology)
                    {
                        TerrainRenderer.Overlay = null;
                    }
                },
            });

            // The most valuable deposit under each place (details: the geology console command).
            HudRegistry.Register(new HudOverlay
            {
                Id = "resources", Name = "Natural resources", Icon = IconKind.Resources,
                IsShown = () => MapSession.HasMap && TerrainRenderer.Overlay != null && TerrainRenderer.Overlay.Name == GeologyLayer.ResourcesLayerName,
                Show = shown =>
                {
                    if (!MapSession.HasMap) return;
                    if (shown)
                    {
                        TerrainRenderer.Overlay = MapSession.Current.Resources;
                        TerrainRenderer.OverlayColours = v => GeologyLayer.Colour((OpenSquare.Core.Geology.ResourceKind)v);
                    }
                    else if (TerrainRenderer.Overlay != null && TerrainRenderer.Overlay.Name == GeologyLayer.ResourcesLayerName)
                    {
                        TerrainRenderer.Overlay = null;
                    }
                },
            });

            // The governed municipality and its neighbours (details: the territory console command).
            HudRegistry.Register(new HudOverlay
            {
                Id = "territory", Name = "Municipality", Icon = IconKind.DrawArea,
                IsShown = () => MapSession.HasMap && TerrainRenderer.Overlay == MapSession.Current.TerritoryCells,
                Show = shown =>
                {
                    if (!MapSession.HasMap) return;
                    if (shown)
                    {
                        TerrainRenderer.Overlay = MapSession.Current.TerritoryCells;
                        TerrainRenderer.OverlayColours = TerritoryLayer.Colour;
                    }
                    else if (TerrainRenderer.Overlay == MapSession.Current.TerritoryCells)
                    {
                        TerrainRenderer.Overlay = null;
                    }
                },
            });

            // Protected areas: heritage, nature reserves, flood plains (details: the protected console command).
            HudRegistry.Register(new HudOverlay
            {
                Id = "protected", Name = "Protected areas", Icon = IconKind.Environment,
                IsShown = () => MapSession.HasMap && TerrainRenderer.Overlay == MapSession.Current.ProtectedCells,
                Show = shown =>
                {
                    if (!MapSession.HasMap) return;
                    if (shown)
                    {
                        TerrainRenderer.Overlay = MapSession.Current.ProtectedCells;
                        TerrainRenderer.OverlayColours = ProtectedAreas.CellColour;
                    }
                    else if (TerrainRenderer.Overlay == MapSession.Current.ProtectedCells)
                    {
                        TerrainRenderer.Overlay = null;
                    }
                },
            });

            DistrictsHud.Register(FindAnyObjectByType<DistrictTool>());
            ConnectionLabels.Register(); // where a new town meets the outside world (#637)
            StreetLabels.Register(); // street names along the streets (#627)
            DisasterHud.Register(FindAnyObjectByType<DisasterTool>()); // god mode's disaster trigger (#343)
            CityOptionsHud.Register(); // which disasters happen (#765) and clearing ruins (#690)
            WarningLabelsHud.Register(); // the countdowns over warned areas (#766)
            MallHud.Register(FindAnyObjectByType<MallTool>()); // underground malls (#572)
            PluginToolsHud.Register(FindAnyObjectByType<ScriptedTool>()); // Lua plugins' tools (#366)
            PluginPanelsHud.Register(); // Lua plugins' panels (#367)
            UtilityHud.Register(FindAnyObjectByType<Presentation.Utilities.UtilityTool>());
            DamHud.Register(FindAnyObjectByType<Presentation.Utilities.DamTool>()); // dams (#394)
            RegisterTransport();
            UndergroundHud.Register();

            // Map modes from the player experience design, listed with the milestone that brings each.
            void Coming(string id, [Localised] string name, IconKind icon, [Localised] string coming) =>
                HudRegistry.Register(new HudOverlay { Id = id, Name = name, Icon = icon, Coming = coming });
            TrafficHud.Register();
            AccidentOverlay.Register(); // where crashes and flood stalls happen (#683)
            Coming("zoning", "Zoning", IconKind.Zoning, "Arrives with zoning and buildings (M2).");
            LandValueOverlay.Register(); // land value per plot (#109)
            AirPollutionOverlay.Register();
            NoiseOverlay.Register();
            ServiceCoverageOverlay.Register();
            ResponseTimeOverlay.Register(); // emergency response times by district (#741)
            OpinionOverlay.Register();
            AccessibilityOverlay.Register(); // jobs within 30 minutes by mode, and walkability (#117)
            ContaminationOverlay.Register();
            HeightLimitOverlay.Register(); // airport cones and protected views (#119)
            Presentation.Tools.ProtectedViewTool views = FindAnyObjectByType<Presentation.Tools.ProtectedViewTool>();
            if (views != null)
            {
                // Drawing protected views on the map (#573), which the console alone could do before.
                HudRegistry.Register(new HudTool
                {
                    Id = "planning.protected-views", Group = "Planning", Order = 22, Name = "Protected views", Icon = IconKind.Eye,
                    IsActive = () => views.Armed,
                    Toggle = () => views.Arm(!views.Armed),
                    Hint = () => views.Last?.Reason is string refused && !views.HasEye ? Translations.T(refused) + " " + views.Hint() : views.Hint(),
                });
            }
            MeasureTool measure = FindAnyObjectByType<MeasureTool>();
            if (measure != null)
            {
                // Distances, height differences and areas (#705); looking only, so it needs no permission.
                HudRegistry.Register(new HudTool
                {
                    Id = "planning.measure", Group = "Planning", Order = 23, Name = "Measure distance, height and area", Icon = IconKind.Ruler,
                    IsActive = () => measure.Armed,
                    Toggle = () => measure.Arm(!measure.Armed),
                    Hint = () => measure.Hint(),
                });
            }
            Presentation.Tools.AnnexTool annex = FindAnyObjectByType<Presentation.Tools.AnnexTool>();
            if (annex != null)
            {
                // Annexing a neighbour's land from the map (#576), which the console alone could do before.
                HudRegistry.Register(new HudTool
                {
                    Id = "planning.annex", Group = "Planning", Order = 24, Name = "Annex land", Icon = IconKind.Eye,
                    IsActive = () => annex.Armed,
                    Toggle = () => annex.Arm(!annex.Armed),
                    Hint = () => annex.Hint(),
                });
            }
            SoilFertilityOverlay.Register(); // how well the ground grows crops, worn by farming (#120)
            LandslideRiskOverlay.Register(); // slopes that could slide, from slope and geology (#124)
            ResourceAmountsOverlay.Register(); // what is left of each natural resource (#121)
            WaterPollutionOverlay.Register();
            FloodDepthOverlay.Register(); // flood water on the ground: river, coastal, rain, dam breaks (#123)
            RiverFlowOverlay.Register();  // rivers by their flow now, and the dams (#581)
            GreenCoverOverlay.Register();
            HeatIslandOverlay.Register(); // degrees warmer than the country (#116)
            FireRiskOverlay.Register(); // fire spread risk and wildfires (#125, #347)
            CrimeOverlay.Register(); // crime index from its causes, held down by police (#287)
            WellbeingOverlay.Register(); // the other layers and households' satisfaction blended into one index (#126)
            ParkingOverlay.Register(); // parking taken, and the walk from car to door (#732)
            AffordabilityOverlay.Register(); // rents against incomes, and the households displaced (#754)
            CityProblemsPanel.Register(); // the five worst problems, each with Go to and its map mode (#665)
            TourismPanel.Register(); // visitors, cruise ships, hotels, attractions and seasons (#752)
            EvacuationHud.Register(FindAnyObjectByType<EvacuationTool>()); // drawing, ordering and lifting evacuations (#615)
            RepairsHud.Register(); // what is left to repair and what goes first (#767)
        }

        /// <summary>The public transport tools and, among them, those listed from the transport catalogues (#610).</summary>
        void RegisterTransport()
        {
            TransportHud.Unlist();
            TransportHud.Register(FindAnyObjectByType<Presentation.Transport.TransportTool>());
            RopewayHud.Register(FindAnyObjectByType<Presentation.Transport.RopewayTool>()); // cable cars (#196)
            FerryHud.Register(FindAnyObjectByType<Presentation.Transport.FerryTool>()); // ferry lines (#215)
            AirTourHud.Register(FindAnyObjectByType<Presentation.Transport.AirTourTool>()); // balloons and airships (#222)
            PathToolsHud.Register(FindAnyObjectByType<PathTool>()); // monorails, street lifts, airports, pipelines, walls, canals, irrigation (#569)
            TransportHud.ListAll();
        }

        /// <summary>
        /// The Tracks menu: tram track of its own and railways, drawn with the
        /// road tool as their own networks. Tram track joins street track at
        /// junctions; railways cross roads at level crossings.
        /// </summary>
        public static void RegisterTracks(RoadTool road)
        {
            const string group = "Tracks";
            bool OnTrack() => RoadTool.Section != null && RoadTool.Section.Network != TrackNetwork.Road;
            void Pick(string presetId)
            {
                // Each network keeps its own side: a railway its kind's, tram track the trams'.
                CrossSection chosen = RoadPresets.Get(presetId, GameSetup.Current.TrafficSides);
                if (chosen == null) return;
                RoadTool.Section = chosen;
                if (road.CurrentMode is RoadTool.Mode.None or RoadTool.Mode.Bulldoze) road.SetMode(RoadTool.Mode.StraightRoad);
            }

            void Tool(string id, [Localised] string name, IconKind icon, RoadTool.Mode mode) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = group, Order = 1, Name = name, Icon = icon,
                IsActive = () => road != null && road.CurrentMode == mode && OnTrack(),
                Price = () => OnTrack() ? RoadPrice(RoadTool.Section) : HudPrice.None,
                Toggle = () =>
                {
                    if (road.CurrentMode == mode && OnTrack()) { road.SetMode(RoadTool.Mode.None); return; }
                    if (!OnTrack()) Pick(RoadPresets.TramTrack);
                    road.SetMode(mode);
                },
                Hint = () => road.Hint(),
            });
            Tool("track.straight", "Track", IconKind.Road, RoadTool.Mode.StraightRoad);
            Tool("track.curved", "Curved track", IconKind.CurvedRoad, RoadTool.Mode.CurvedRoad);
            HudRegistry.Register(new HudMenu { Group = group, Name = "Rail and tram track", Icon = IconKind.Train });

            var presets = new List<(string id, string icon)> { (RoadPresets.TramTrack, "sprout"), (RoadPresets.TramTrackBallast, "circle-dot") };
            Core.Rail.RailRules rules = Core.Rail.RailRules.Current;
            foreach ((Core.Rail.RailKind kind, string icon) in new[]
            {
                (Core.Rail.RailKind.LightRail, "tram-front"), (Core.Rail.RailKind.Metro, "zap"), (Core.Rail.RailKind.Commuter, "train-front"),
                (Core.Rail.RailKind.Heavy, "milestone"), (Core.Rail.RailKind.HighSpeed, "gauge"),
                // Rack sections for steep mountain lines (#427); future rail (#420): a maglev guideway and a vacuum tube.
                (Core.Rail.RailKind.Rack, "cog"), (Core.Rail.RailKind.Maglev, "wind"), (Core.Rail.RailKind.VacuumTube, "cylinder"),
            })
            {
                Core.Rail.Electrification power = Core.Rail.RailPresets.Allowed(kind, Core.Rail.Electrification.Overhead, rules)
                    ? Core.Rail.Electrification.Overhead : Core.Rail.Electrification.None;
                presets.Add((Core.Rail.RailPresets.DefaultId(kind, 2, power, rules), icon));
            }

            // The other rack systems (#427): Strub, Riggenbach's ladder, Locher's 48 % (Abt is the rack preset above).
            for (int rack = 1; rack < rules.RackSystems.Count; rack++)
            {
                presets.Add((Core.Rail.RailPresets.IdOf(Core.Rail.RailKind.Rack, 2, Core.Rail.Electrification.Overhead,
                    rules.PowerOf(Core.Rail.RailKind.Rack, Core.Rail.Electrification.Overhead), rules.GaugeName(rules.Kind(Core.Rail.RailKind.Rack).GaugeMm),
                    rules.RackSystems[rack].Key), "cog"));
            }

            // A short gauge changer, for variable-gauge trains between lines of two gauges.
            presets.Add((RailSections.GaugeChangerId, "arrow-left-right"));

            // Tram track of its own that packages add among their road presets (#603).
            foreach (string id in RoadPresets.Ids)
            {
                if (id != RoadPresets.TramTrack && id != RoadPresets.TramTrackBallast && RoadPresets.Get(id).Network != TrackNetwork.Road)
                {
                    presets.Add((id, "tram-front"));
                }
            }

            for (int i = 0; i < presets.Count; i++)
            {
                (string presetId, string icon) = presets[i];
                CrossSection preset = RoadPresets.Get(presetId);
                if (preset == null) continue;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "track.preset." + presetId, Group = group, Row = "presets", Order = 100 + i,
                    Name = preset.Name ?? presetId, LucideIcon = icon,
                    IsSelected = () => RoadTool.Section != null && RoadTool.Section.Id == presetId,
                    Price = () => RoadPrice(preset),
                    // Main lines are the state's in most rulesets: greyed unless the player holds the state's office (state.rail);
                    // and track not yet built anywhere in the game's year (rack 1871, maglev 2004, vacuum tube 2045) is greyed too.
                    Permission = () => RoadCosts.PermissionFor(preset, null),
                    AsksState = () => TrackEraReason(presetId) == null && RoadTool.AsksTheState(preset), // #608
                    Refusal = () => TrackEraReason(presetId),
                    Select = () => Pick(presetId),
                });
            }

            // Tracks, electrification, power system, gauge, the tram track's gauge and the packages' presets (#612).
            RailPickerOptions.Register(presetId =>
            {
                bool walls = OnTrack() && RoadSupplements.Has(RoadTool.Section, RoadSupplement.NoiseWalls);
                Pick(presetId);
                if (walls && !RoadSupplements.Has(RoadTool.Section, RoadSupplement.NoiseWalls))
                {
                    CrossSection walled = RoadSupplements.Toggle(RoadTool.Section, RoadSupplement.NoiseWalls);
                    if (walled.Validate().Count == 0) RoadTool.Section = walled; // the walls stay on through a change of track
                }
            }, TrackEraReason);

            // Noise walls along the track (issue #111): the same toggle as the roads' supplement.
            HudRegistry.Register(new HudMenuOption
            {
                Id = "track.supplement.noise-walls", Group = group, Row = "extras", Order = 200,
                Name = RoadSupplements.Name(RoadSupplement.NoiseWalls), LucideIcon = RoadSupplements.Icon(RoadSupplement.NoiseWalls),
                IsSelected = () => OnTrack() && RoadSupplements.Has(RoadTool.Section, RoadSupplement.NoiseWalls),
                Select = () =>
                {
                    if (!OnTrack()) Pick(RoadPresets.TramTrack);
                    CrossSection next = RoadSupplements.Toggle(RoadTool.Section, RoadSupplement.NoiseWalls);
                    if (next.Validate().Count == 0) RoadTool.Section = next;
                    if (road.CurrentMode is RoadTool.Mode.None or RoadTool.Mode.Bulldoze or RoadTool.Mode.Junction) road.SetMode(RoadTool.Mode.StraightRoad);
                },
            });
        }

        /// <summary>Why a railway preset is not offered yet in the game's year (its rail rules' <c>AvailableYear</c>), or null; the scenario editor offers everything.</summary>
        static string TrackEraReason(string presetId)
        {
            Core.Rail.RailCrossSection rail = Core.Rail.RailPresets.Get(presetId);
            int year = rail == null ? 0 : Core.Rail.RailRules.Current.AvailableYear(rail);
            World world = World.DefaultGameObjectInjectionWorld;
            if (year <= 0 || GameSession.IsScenarioEditor || world == null || !world.IsCreated)
            {
                return null;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) && GameCalendar.ToDate(clock.CalendarMs).Year < year
                ? Translations.Mark("Not built anywhere yet in this year.")
                : null;
        }

        /// <summary>Pictogram of a road preset: by its id for the built-in ones, by its class for the rest.</summary>
        public static string RoadPresetIcon(CrossSection preset)
        {
            switch (preset.Id)
            {
                case RoadPresets.LocalStreet: return "house";
                case RoadPresets.LocalStreetParking: return "square-parking";
                case RoadPresets.OneWayStreet: return "move-right";
                case RoadPresets.Collector: return "merge";
                case RoadPresets.Avenue: return "trees";
                case RoadPresets.RuralRoad: return "wheat";
                case RoadPresets.CountryLane: return "fence";
                case RoadPresets.Motorway: return "car";
                case RoadPresets.PedestrianStreet: return "footprints";
                case RoadPresets.NarrowStreet: return "brick-wall";
                case RoadPresets.ServicedStreet: return "plug-zap";
                case RoadPresets.WideStreet: return "unfold-horizontal";
                case RoadPresets.TramStreet: return "tram-front";
                case RoadPresets.TramTrack: return "sprout";
                case RoadPresets.TramTrackBallast: return "circle-dot";
                case RoadPresets.TrolleybusAvenue: return "cable-car";
                case RoadPresets.BusRapidTransitAvenue: return "bus-front"; // its own, not the avenues' trees (#421)
                case RoadPresets.TrunkRoad: return "route";
                case RoadPresets.Expressway: return "gauge";
                case RoadPresets.GravelRoad: return "mountain";
                case RoadPresets.DirtTrack: return "tractor";
                case RoadPresets.CycleTrack: return "bike";
                case RoadPresets.Footpath: return "signpost";
            }

            return preset.Class switch
            {
                RoadClass.Local => "house",
                RoadClass.Collector => "merge",
                RoadClass.Arterial => "trees",
                RoadClass.Rural => "wheat",
                RoadClass.Motorway => "car",
                RoadClass.Footway => "footprints",
                RoadClass.Trunk => "route",
                _ => "route",
            };
        }

        // ---------- Layout ----------

        void Build()
        {
            m_Root.Clear();
            m_ToolButtons.Clear();
            var hud = Ui.Box("os-hud", "os-fill");
            hud.pickingMode = PickingMode.Ignore;
            m_Root.Add(hud);

            hud.Add(BuildTopBar());
            hud.Add(BuildBottom());

            m_Timeline = new Timeline();
            m_Timeline.Now = () => TryGetClock(out SimClock clock) ? clock.CalendarMs : (long?)null; // snoozes run on the city's calendar (#679)
            m_Timeline.OpenChanged += _ => RefreshUnread();
            m_Timeline.FocusRequested += FocusOn;
            hud.Add(m_Timeline.Root);

            bool peopleOpen = m_People != null && m_People.IsOpen;
            m_People = new PeoplePanel();
            hud.Add(m_People.Root);
            m_People.SetOpen(peopleOpen);

            if (m_LandUseTool != null)
            {
                hud.Add(LandUseLegend.Build(m_LandUseTool));
            }

            if (m_GeologyTool != null)
            {
                hud.Add(GeologyLegend.Build(m_GeologyTool));
            }

            m_OpenMenu = null;
            m_ActiveGroups.Clear();
            m_OverlayPopup = Ui.Box("os-panel", "os-popup", "os-hidden");
            hud.Add(m_OverlayPopup);
            // The tool search (#693), with the panels that have no toolbar button.
            m_Search?.Close();
            m_Search = new ToolSearchBox(SetOpenMenu, new[]
            {
                new ToolSearchBox.Window("people", "Residents", IconKind.Residents, () => m_People.SetOpen(true)),
                new ToolSearchBox.Window("notifications", "Notifications", IconKind.Bell, () => m_Timeline.SetOpen(true)),
                new ToolSearchBox.Window("pause", "Pause menu", IconKind.Menu, () => SetPauseMenu(true)),
            });
            hud.Add(m_Search.Root);
            // Follow the button when the screen is resized or the toolbar wraps differently.
            hud.RegisterCallback<GeometryChangedEvent>(_ => PlaceOverlayPopupIfShown());
            m_Toolbar.RegisterCallback<GeometryChangedEvent>(_ => PlaceOverlayPopupIfShown());
            m_PanelLayer = hud;
            AttachPanels();

            Tooltips.Enable(m_Root);
            m_ToolbarDirty = true;
            RefreshUnread();
        }

        /// <summary>The player's role beside the city's name (<see cref="PlayerRole"/>); hidden when they hold no office.</summary>
        void RefreshPlayerRole()
        {
            string role = PlayerRole.Describe(out bool god);
            m_PlayerRole.text = role ?? string.Empty;
            m_PlayerRole.SetShown(!string.IsNullOrEmpty(role));
            m_PlayerRole.EnableInClassList("os-god", god);
            RefreshCheatsBadge();
        }

        /// <summary>"Cheats" on the status bar while the game runs with any (issue #616), naming them in its tooltip.</summary>
        void RefreshCheatsBadge()
        {
            if (m_CheatsBadge == null) return;
            Cheats cheats = GameSetup.Current.Cheats; // a loaded save brings its own
            if (cheats != m_CheatsShown)
            {
                m_CheatsShown = cheats;
                m_CheatsBadge.tooltip = Translations.T("This game's cheats: {0}", GameFlow.CheatList(cheats));
            }

            m_CheatsBadge.SetShown(cheats != Cheats.None);
        }

        VisualElement BuildTopBar()
        {
            var top = Ui.Box("os-hud-top");
            top.pickingMode = PickingMode.Ignore;
            var bar = Ui.Box("os-panel", "os-topbar");

            var menu = Ui.Box("os-topbar-section");
            menu.Add(Ui.IconButton(IconKind.Menu, "Menu (Esc)", () => SetPauseMenu(true)));
            m_CityName = Ui.Raw(GameSetup.Current.CityNameOr(MapSession.Name) ?? Translations.T("City"), "os-city-name");
            m_CityName.tooltip = Translations.T("The city's name: click to rename it");
            m_CityName.RegisterCallback<ClickEvent>(_ => CityRenameDialog.Open(m_CityName.text));
            menu.Add(m_CityName);
            m_PlayerRole = Ui.Raw(string.Empty, "os-player-role");
            m_PlayerRole.tooltip = Translations.T("Your role: click for the team");
            // The role opens the team panel (TeamHud), like its toolbar button.
            m_PlayerRole.RegisterCallback<ClickEvent>(_ => HudRegistry.Tools.FirstOrDefault(t => t.Id == TeamHud.ToolId)?.Toggle());
            menu.Add(m_PlayerRole);
            m_CheatsBadge = Ui.Text("Cheats", "os-cheats-badge");
            m_CheatsShown = Cheats.None;
            menu.Add(m_CheatsBadge);
            RefreshPlayerRole();
            bar.Add(menu);

            var date = Ui.Box("os-topbar-section");
            date.Add(new Icon(IconKind.Calendar).Classes("os-lead"));
            var dateText = Ui.Box("os-col");
            m_Date = Ui.Raw("-", "os-date");
            m_Time = Ui.Raw("-", "os-tiny", "os-dim");
            m_Time.AddToClassList("os-center");
            dateText.Add(m_Date);
            dateText.Add(m_Time);
            date.Add(dateText);
            m_Pace = Ui.Button(string.Empty, CyclePace, "os-pace");
            m_Pace.Add(new Icon(IconKind.Pace).Classes("os-icon-sm", "os-lead-sm"));
            m_PaceLabel = Ui.Raw(string.Empty);
            m_PaceLabel.pickingMode = PickingMode.Ignore;
            m_Pace.Add(m_PaceLabel);
            m_PaceTooltipShown = null; // what the pace means in play terms, set with the clock (#713)
            date.Add(m_Pace);
            bar.Add(date);

            // The weather: a pictogram and the temperature; details in the tooltip.
            m_Weather = Ui.Box("os-topbar-section");
            m_WeatherIcon = new Icon(IconKind.Sun).Classes("os-lead-sm");
            m_WeatherTemperature = Ui.Raw("-", "os-stat-value");
            m_Weather.Add(m_WeatherIcon);
            m_Weather.Add(m_WeatherTemperature);
            bar.Add(m_Weather);

            // One button for pause and speed: it shows the current state; a click goes to the
            // next (pause, 1x, 2x, 4x, 8x, 16x, pause...), a right-click to the one before.
            var speed = Ui.Box("os-topbar-section");
            m_SpeedButton = new Button(() => GameSpeed.Cycle(+1));
            m_SpeedButton.AddToClassList("os-icon-button");
            m_SpeedButton.AddToClassList("os-speed-cycle");
            m_SpeedIcon = new Icon(IconKind.Speed1);
            m_SpeedButton.Add(m_SpeedIcon);
            m_SpeedButton.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button == 1) GameSpeed.Cycle(-1);
            });
            // Past 4x the three arrows say no more, so the figure is written on the button.
            m_SpeedLabel = Ui.Raw(string.Empty, "os-speed-figure");
            m_SpeedLabel.pickingMode = PickingMode.Ignore;
            m_SpeedButton.Add(m_SpeedLabel);
            m_SpeedShown = null;
            speed.Add(m_SpeedButton);
            m_RunUntilButton = Ui.IconButton(IconKind.RunUntil, string.Empty, () => RunUntil.Toggle());
            m_RunUntilButton.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button == 1) NextRunTarget();
            });
            m_RunUntilShown = null;
            speed.Add(m_RunUntilButton);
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

            // A stopped city says so (#639), with what stopped it; a click is Space.
            m_PausedBanner = Ui.Button(string.Empty, () =>
            {
                if (AutoPause.MayPause) GameSpeed.TogglePause();
            }, "os-paused-banner", "os-hidden");
            m_BannerShown = null;
            top.Add(m_PausedBanner);
            return top;
        }

        VisualElement BuildBottom()
        {
            var bottom = Ui.Box("os-hud-bottom");
            bottom.pickingMode = PickingMode.Ignore;
            // The news ticker (#668), on top of the bottom column so nothing under it moves much.
            m_Ticker = new NewsTickerStrip();
            m_Ticker.FocusRequested += FocusOn;
            m_Ticker.TimelineRequested += () => m_Timeline?.SetOpen(true);
            bottom.Add(m_Ticker.Root);
            m_Hint = Ui.Raw(string.Empty, "os-hint");
            m_Hint.pickingMode = PickingMode.Ignore;
            bottom.Add(m_Hint);
            bottom.Add(StateAskHud.Build()); // "Ask the state to build this", for what a tool has drawn (#608)
            m_LevelHeight = m_TerraformTool != null ? new LevelHeightBox(m_TerraformTool) : null;
            if (m_LevelHeight != null) bottom.Add(m_LevelHeight.Root);
            // The tools and options the player pinned (#695).
            m_Favourites = Ui.Box("os-panel", "os-favourites", "os-hidden");
            bottom.Add(m_Favourites);
            // A group's submenu sits in the column above the toolbar, so it never leaves the screen.
            m_Submenu = Ui.Box("os-panel", "os-submenu", "os-hidden");
            m_Submenu.RegisterCallback<GeometryChangedEvent>(_ => PlaceSubmenu());
            bottom.Add(m_Submenu);
            m_Toolbar = Ui.Box("os-panel", "os-toolbar");
            m_Toolbar.RegisterCallback<GeometryChangedEvent>(_ => PlaceSubmenu());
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
            m_MenuButtons.Clear();
            // Co-op roles (issue #375): another role's groups come after the player's own and everyone's, marked off.
            bool otherRolesStarted = false;
            foreach (IGrouping<string, HudTool> group in HudRegistry.Tools.GroupBy(t => t.Group)
                         .OrderBy(g => GroupStanding(g) == Core.Politics.RoleStanding.Others ? 1 : 0)
                         .ThenBy(g => g.Min(t => t.Order)))
            {
                var box = Ui.Box("os-tool-group");
                if (!otherRolesStarted && GroupStanding(group) == Core.Politics.RoleStanding.Others)
                {
                    otherRolesStarted = true;
                    box.AddToClassList("os-other-roles");
                }

                var buttons = Ui.Box("os-tool-group-buttons");
                HudMenu menu = HudRegistry.MenuOf(group.Key);
                if (menu != null)
                {
                    // One button for the whole group; its tools and options are in the submenu.
                    HudMenu m = menu;
                    Button b = null;
                    b = new Button(() =>
                    {
                        if (!b.ClassListContains("os-locked")) SetOpenMenu(m_OpenMenu == m.Group ? null : m.Group);
                    });
                    b.name = "menu." + m.Group; // for scripted runs (-osuiscript)
                    b.AddToClassList("os-tool");
                    b.AddToClassList("os-menu-button");
                    var icon = new Icon(m.Icon);
                    b.Add(icon);
                    var caret = Ui.Box("os-menu-caret");
                    caret.pickingMode = PickingMode.Ignore;
                    b.Add(caret);
                    Ui.LocaliseTooltip(b, m.Name);
                    buttons.Add(b);
                    m_MenuButtons.Add((m, b, icon));
                }
                else
                {
                    foreach (HudTool tool in group)
                    {
                        buttons.Add(ToolButton(tool));
                    }
                }

                box.Add(buttons);
                m_Toolbar.Add(box);
            }

            // The tool search (#693).
            var search = new Button(OpenToolSearch);
            search.AddToClassList("os-tool");
            search.Add(new Icon(IconKind.Search));
            Ui.LocaliseTooltip(search, "Find a tool or panel (Ctrl+F)");
            var searchGroup = Ui.Box("os-tool-group");
            searchGroup.Add(Ui.Box("os-tool-group-buttons").With(search));
            m_Toolbar.Add(searchGroup);

            // Overlays (map modes).
            var overlays = Ui.Box("os-tool-group");
            m_OverlayButton = new Button(ToggleOverlayPopup) { name = "overlays" };
            m_OverlayButton.AddToClassList("os-tool");
            m_OverlayButton.Add(new Icon(IconKind.Layers));
            Ui.LocaliseTooltip(m_OverlayButton, "Overlays");
            overlays.Add(Ui.Box("os-tool-group-buttons").With(m_OverlayButton));
            overlays.AddToClassList("os-last");
            m_Toolbar.Add(overlays);

            if (m_OpenMenu != null && HudRegistry.MenuOf(m_OpenMenu) == null) m_OpenMenu = null;
            BuildSubmenu();
        }

        Button ToolButton(HudTool tool)
        {
            HudTool t = tool;
            Button b = null;
            b = new Button(() =>
            {
                if (!b.ClassListContains("os-locked")) t.Toggle();
            });
            b.AddToClassList("os-tool");
            b.name = t.Id; // for scripted runs (-osuiscript)
            b.Add(string.IsNullOrEmpty(t.LucideIcon) ? new Icon(t.Icon) : new Icon(t.LucideIcon));
            if (!string.IsNullOrEmpty(t.Key))
            {
                var key = Ui.Raw(t.Key, "os-tool-key");
                key.pickingMode = PickingMode.Ignore;
                b.Add(key);
            }

            // The key is always in the tooltip; beside the pictogram only with the setting on.
            // (The HUD rebuilds when the language changes, so no LocaliseTooltip here.)
            b.tooltip = Ui.WithKey(Translations.T(t.Name), t.Key);

            // Co-op roles: a panel of another role's (the budget for the transport manager) still opens, to look, but is marked as theirs.
            if (Core.Politics.ToolPermissions.For(t.Id) == null && StandingOf(t) == Core.Politics.RoleStanding.Others)
            {
                b.AddToClassList("os-other-role");
                b.tooltip = Ui.WithKey(NotYours(Translations.T(t.Name), new[] { t.Id }), t.Key);
            }

            Pinnable(b, t.Id);
            m_ToolButtons.Add((t, b));
            return b;
        }

        // ---------- Favourites (#695) ----------

        VisualElement m_Favourites;
        LevelHeightBox m_LevelHeight; // the level tool's typed height (#699)

        /// <summary>A right click pins the tool or option to the favourites bar, or unpins it.</summary>
        void Pinnable(VisualElement element, string id) => element.RegisterCallback<PointerUpEvent>(e =>
        {
            if (e.button != 1) return;
            e.StopPropagation();
            UserSettings settings = UserSettings.Current;
            if (!HudFavourites.Toggle(ref settings.Favourites, id))
            {
                CursorRefusalHud.Say(Translations.T("The favourites bar is full: right-click one on it to take it off."));
                return;
            }

            settings.Save();
            m_ToolbarDirty = true; // rebuilt at the next frame, not under this event
        });

        /// <summary>The pinned tools and options that exist in this city, in the order pinned.</summary>
        void BuildFavourites()
        {
            if (m_Favourites == null) return;
            m_Favourites.Clear();
            foreach (string id in UserSettings.Current.Favourites)
            {
                HudTool tool = HudRegistry.Tools.FirstOrDefault(t => t.Id == id);
                if (tool != null)
                {
                    m_Favourites.Add(ToolButton(tool));
                    continue;
                }

                HudMenuOption option = HudRegistry.Options.FirstOrDefault(o => o.Id == id && o.Select != null);
                if (option != null) m_Favourites.Add(OptionElement(option));
            }

            m_Favourites.SetShown(m_Favourites.childCount > 0);
        }

        /// <summary>
        /// A greyed entry of the state's that is still chosen, to draw what to ask the state for (#608): never one a
        /// lock holds (its element's reason says which).
        /// </summary>
        static bool TakenUpToAsk(VisualElement element, HudMenuOption option) =>
            (element.userData as string) != BlockKeys[(int)HudBlock.Locked] && option.AsksState != null && option.AsksState();

        /// <summary>A submenu option's button or read-out, followed each frame like the rest.</summary>
        VisualElement OptionElement(HudMenuOption o)
        {
            VisualElement element;
            if (o.Select != null)
            {
                Button b = null;
                b = new Button(() =>
                {
                    if (!b.ClassListContains("os-locked") || TakenUpToAsk(b, o)) o.Select();
                });
                b.AddToClassList("os-tool");
                b.name = o.Id; // for scripted runs (-osuiscript)
                b.AddToClassList("os-option");
                Pinnable(b, o.Id);
                element = b;
            }
            else
            {
                element = Ui.Box("os-option", "os-option-readout");
            }

            element.Add(string.IsNullOrEmpty(o.LucideIcon) ? new Icon(o.Icon) : new Icon(o.LucideIcon));
            Label value = null;
            if (o.Value != null)
            {
                value = Ui.Raw(o.Value() ?? string.Empty, "os-option-value");
                value.pickingMode = PickingMode.Ignore;
                element.Add(value);
            }

            if (o.Label == null)
            {
                Ui.LocaliseTooltip(element, o.Name);
            }
            else
            {
                // A named button (#601): what it is, and under it what it costs. The HUD rebuilds on a language change.
                element.AddToClassList("os-variant");
                var text = Ui.Box("os-col");
                text.pickingMode = PickingMode.Ignore;
                Label name = Ui.Raw(o.Label(), "os-variant-name");
                name.pickingMode = PickingMode.Ignore;
                text.Add(name);
                if (o.Price?.Invoke().Text() is string price)
                {
                    Label cost = Ui.Raw(price, "os-variant-price");
                    cost.pickingMode = PickingMode.Ignore;
                    text.Add(cost);
                }

                element.Add(text);
                element.tooltip = OptionTooltip(o);
            }

            m_OptionElements.Add((o, element, value));
            return element;
        }

        /// <summary>An option's name as shown, with its price when it has one.</summary>
        static string OptionTooltip(HudMenuOption o) =>
            o.Price?.Invoke().Text() is string price ? Translations.T("{0}, {1}", o.Title(), price) : o.Title();

        // Which options of the open submenu are shown (the variant row of the family in hand, #601), as built.
        int m_ShownOptions;

        int ShownOptions()
        {
            int signature = 17;
            if (m_OpenMenu == null) return signature;
            IReadOnlyList<HudMenuOption> options = HudRegistry.Options;
            for (int i = 0; i < options.Count; i++)
            {
                HudMenuOption o = options[i];
                if (o.Shown != null && o.Group == m_OpenMenu && o.Shown()) signature = signature * 31 + i + 1;
            }

            return signature;
        }

        // ---------- Co-op roles (issue #375) ----------

        static Core.Politics.RoleStanding StandingOf(HudTool tool) =>
            Core.Politics.CoopRoles.StandingOfTool(Core.Politics.GovernanceSession.Local, Core.Politics.GovernanceSession.LocalPlayer,
                tool.Id, Core.Politics.ToolPermissions.For(tool.Id));

        static Core.Politics.RoleStanding GroupStanding(IEnumerable<HudTool> tools) =>
            Core.Politics.CoopRoles.StandingOfGroup(tools.Select(StandingOf));

        /// <summary>"Budget (not your office's: Player 2 (Treasurer))": the tooltip of another role's tool, panel or group, naming who holds it.</summary>
        static string NotYours(string translatedName, IEnumerable<string> toolIds)
        {
            List<string> grants = toolIds.SelectMany(id => Core.Politics.CoopRoles.GrantsOfTool(id, Core.Politics.ToolPermissions.For(id)))
                .Distinct().ToList();
            Core.Politics.GovernanceState state = Core.Politics.GovernanceSession.Local;
            int local = Core.Politics.GovernanceSession.LocalPlayer;
            string holders = Core.Politics.CoopRoles.IsCoop(state, local) ? Core.Politics.CoopRoles.Holders(state, local, grants) : null;
            return holders == null
                ? Translations.T("{0} (not your office's)", translatedName)
                : Translations.T("{0} (not your office's: {1})", translatedName, holders);
        }

        internal static string NotYoursTool(string translatedName, string toolId) => NotYours(translatedName, new[] { toolId });

        /// <summary>"Metro line (locked: achievement: …)": a locked thing says what unlocks it (docs/ACHIEVEMENTS.md).</summary>
        internal static string LockedBecause(string translatedName, string translatedWhy) => string.IsNullOrEmpty(translatedWhy)
            ? Translations.T("{0} (locked)", translatedName)
            : Translations.T("{0} (locked: {1})", translatedName, translatedWhy);

        /// <summary>Rebuilds the toolbar when offices change hands (appointments, elections, AI cover), checked a few times a second.</summary>
        void FollowRoles()
        {
            if (Time.unscaledTime < m_NextRoleCheck)
            {
                return;
            }

            m_NextRoleCheck = Time.unscaledTime + 0.25f;
            RefreshPlayerRole(); // a few times a second, not every frame (issue #558)
            Core.Politics.GovernanceState state = Core.Politics.GovernanceSession.Local;
            string signature = Core.Politics.CoopRoles.Signature(state, Core.Politics.GovernanceSession.LocalPlayer);
            if (!ReferenceEquals(state, m_RoleState) || signature != m_RoleSignature)
            {
                m_RoleState = state;
                m_RoleSignature = signature;
                m_ToolbarDirty = true;
            }
        }

        // ---------- Tool search (#693) ----------

        ToolSearchBox m_Search;

        void OpenToolSearch()
        {
            if (m_Search == null) return;
            m_OverlayPopup?.SetShown(false);
            m_Search.Toggle();
        }

        // ---------- Group submenus ----------

        /// <summary>Opens a group's submenu (null closes it). Only one is open at a time, and never with the overlay list.</summary>
        void SetOpenMenu(string group)
        {
            m_OpenMenu = group;
            if (group != null && m_OverlayPopup != null) m_OverlayPopup.SetShown(false);
            BuildSubmenu();
        }

        void BuildSubmenu()
        {
            if (m_Submenu == null)
            {
                return;
            }

            m_ToolButtons.RemoveAll(x => x.button.parent != null && (x.button.parent == m_Favourites || x.button.parent.parent == m_Submenu));
            m_OptionElements.Clear();
            BuildFavourites();
            m_ShownOptions = ShownOptions();
            m_Submenu.Clear();
            m_Submenu.SetShown(m_OpenMenu != null);
            if (m_OpenMenu == null)
            {
                return;
            }

            var tools = Ui.Box("os-submenu-row");
            foreach (HudTool tool in HudRegistry.Tools.Where(t => t.Group == m_OpenMenu))
            {
                tools.Add(ToolButton(tool));
            }

            if (tools.childCount > 0) m_Submenu.Add(tools);

            // The option rows scroll under the tools' row rather than reach the screen's middle (#875, PlaceSubmenu).
            m_SubmenuRows = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            m_SubmenuRows.style.flexGrow = 0f;
            m_SubmenuRows.style.alignSelf = Align.Stretch;
            m_SubmenuRowsMax = -1f;
            foreach (IGrouping<string, HudMenuOption> row in HudRegistry.Options.Where(o => o.Group == m_OpenMenu && (o.Shown == null || o.Shown()))
                         .GroupBy(o => o.Row ?? string.Empty).OrderBy(g => g.Min(o => o.Order)))
            {
                var box = Ui.Box("os-submenu-row");
                if (m_Submenu.childCount > 0 || m_SubmenuRows.contentContainer.childCount > 0) box.AddToClassList("os-submenu-more");
                foreach (HudMenuOption option in row.OrderBy(o => o.Order))
                {
                    box.Add(OptionElement(option));
                }

                m_SubmenuRows.Add(box);
            }

            if (m_SubmenuRows.contentContainer.childCount > 0) m_Submenu.Add(m_SubmenuRows);
            PlaceSubmenu();
        }

        /// <summary>Lines the submenu up with its group's button, kept inside the screen.</summary>
        void PlaceSubmenu()
        {
            if (m_Submenu == null || m_OpenMenu == null || m_Submenu.parent == null)
            {
                return;
            }

            Button button = m_MenuButtons.FirstOrDefault(x => x.menu.Group == m_OpenMenu).button;
            float width = m_Submenu.layout.width;
            float room = m_Submenu.parent.layout.width;
            if (button == null || float.IsNaN(width) || width <= 0f || float.IsNaN(room) || room <= 0f)
            {
                return;
            }

            Rect bounds = button.worldBound;
            float centre = m_Submenu.parent.WorldToLocal(bounds.center).x;
            float left = Mathf.Clamp(centre - width * 0.5f, 8f, Mathf.Max(8f, room - width - 8f));
            if (Mathf.Abs(m_Submenu.resolvedStyle.marginLeft - left) > 0.5f)
            {
                m_Submenu.style.alignSelf = Align.FlexStart;
                m_Submenu.style.marginLeft = left;
            }

            // Never up past the screen's middle, where the camera looks and a road starts (#875): the option rows
            // get the height left between it and the toolbar, and scroll beyond. The submenu's bottom stays put.
            if (m_SubmenuRows == null || m_SubmenuRows.parent != m_Submenu || m_Submenu.panel == null) return;
            float middle = m_Submenu.panel.visualTree.layout.height * 0.5f;
            float above = m_SubmenuRows.worldBound.yMin - m_Submenu.worldBound.yMin; // the tools' row and the padding
            float most = Mathf.Max(SubmenuRowsMin, m_Submenu.worldBound.yMax - middle - above - 16f);
            if (float.IsNaN(most) || Mathf.Abs(most - m_SubmenuRowsMax) <= 0.5f) return;
            m_SubmenuRowsMax = most;
            m_SubmenuRows.style.maxHeight = most;
        }

        /// <summary>The least height of the submenu's option rows, on a small screen (about two rows).</summary>
        const float SubmenuRowsMin = 96f;

        void ToggleOverlayPopup()
        {
            bool show = m_OverlayPopup.ClassListContains("os-hidden");
            m_OverlayPopup.SetShown(show);
            if (!show)
            {
                return;
            }

            if (m_OpenMenu != null) SetOpenMenu(null);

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
                b.name = "overlay." + o.Id;
                b.EnableInClassList("os-on", o.Available && o.IsShown());
                b.EnableInClassList("os-coming", !o.Available);
                // Disabled buttons get no hover, so a coming overlay stays enabled and does nothing.
                // An available map mode's tooltip ends with how to improve what it shows (issue #685).
                string help = LensHelp.For(o.Id);
                b.tooltip = !o.Available ? Translations.T(o.Name) + " · " + Translations.T(o.Coming)
                    : help != null ? Translations.T(o.Name) + "\n" + Translations.T(help) : Translations.T(o.Name);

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
            panel.AddToClassList("os-modal-narrow");
            panel.Add(Ui.Text("Paused", "os-h2"));
            panel.Add(Ui.Button("Resume", () => SetPauseMenu(false), "os-menu-item", "os-primary"));
            panel.Add(Ui.Button("Settings", ShowSettings, "os-menu-item"));
            panel.Add(Ui.Button("Save", ShowSave, "os-menu-item"));
            panel.Add(Ui.Button("Load", ShowLoad, "os-menu-item"));
            if (GameSession.IsScenarioEditor)
            {
                panel.Add(Ui.Button("Export scenario", ShowExportScenario, "os-menu-item"));
            }

            AddConstructionSpeed(panel);
            panel.Add(Ui.Button("Quit to the main menu", GameFlow.AskThenReturnToMenu, "os-menu-item"));
            panel.Add(Ui.Button("Quit the game", GameFlow.AskThenQuit, "os-menu-item", "os-quiet"));
            m_PauseMenu.Add(panel);
            HudLayout.ModalRoot().Add(m_PauseMenu);   // over every window's document (#454)
        }

        // The construction speed asked for from the pause menu, until a tick has applied it
        // (nothing ticks while the menu pauses a single player's game).
        ConstructionSpeed? m_AskedConstructionSpeed;
        ulong m_AskedConstructionTick;

        /// <summary>The pause menu's construction speed (#714): sent as a command; the host's office only in a shared game.</summary>
        void AddConstructionSpeed(VisualElement panel)
        {
            panel.Add(Ui.Text("Construction speed", "os-h3"));
            VisualElement choice = Ui.Segmented(new List<(ConstructionSpeed, string)>
                {
                    (ConstructionSpeed.Realistic, "Realistic"),
                    (ConstructionSpeed.Brisk, "Brisk"),
                    (ConstructionSpeed.Fast, "Fast"),
                },
                () =>
                {
                    if (m_AskedConstructionSpeed.HasValue && CurrentTick() != m_AskedConstructionTick)
                    {
                        m_AskedConstructionSpeed = null;
                    }

                    return m_AskedConstructionSpeed ?? GameSetup.Current.ConstructionSpeed;
                },
                speed =>
                {
                    m_AskedConstructionSpeed = speed;
                    m_AskedConstructionTick = CurrentTick();
                    CommandQueue.Enqueue(new SetConstructionSpeedCommand(speed));
                });
            choice.SetEnabled(Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.GamePace));
            panel.Add(choice);
            panel.Add(Ui.Text("What is being built changes too: the share done stays, and the rest takes the new speed.", "os-note"));
        }

        ulong CurrentTick() => TryGetClock(out SimClock clock) ? clock.Tick : 0;

        void ShowSettings()
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.Clear();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-wide");
            panel.Add(SettingsPage.Build(() =>
            {
                // The HUD rebuilds itself on the language change; reopen the menu on top
                // (the modal layer is not rebuilt, so the old menu is taken out here).
                m_PauseMenu?.RemoveFromHierarchy();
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
            panel.AddToClassList("os-modal-medium");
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
            panel.AddToClassList("os-modal-narrow");
            panel.Add(Ui.Box("os-row").With(new Icon(IconKind.Save).Classes("os-lead-lg"), Ui.Text("Save first?", "os-h2")));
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

        // ---------- The end of a scenario ----------

        /// <summary>
        /// Once the scenario is won or lost and the player has not chosen yet
        /// (<see cref="ScenarioEnd.ShouldAsk"/>), asks whether to keep playing
        /// or stop. Waits while another menu is open, and asks again if the
        /// question is closed without an answer.
        /// </summary>
        void CheckScenarioEnd(World world)
        {
            if (world == null || !world.IsCreated || !RulesStateAccess.TryGet(world.EntityManager, out _))
            {
                m_PlayOnSent = false;
                return;
            }

            RulesState state = RulesStateAccess.State(world.EntityManager);
            if (!ScenarioEnd.ShouldAsk(state.Outcome, state.PlayingOn))
            {
                m_PlayOnSent = false; // the choice has been applied (or a new game runs)
                return;
            }

            if (!m_PlayOnSent && m_PauseMenu == null)
            {
                AskScenarioEnd(state);
            }
        }

        /// <summary>The scenario-end question, styled like <see cref="AskToSave"/>: keep playing, or go back to the main menu.</summary>
        void AskScenarioEnd(RulesState state)
        {
            SetPauseMenu(true);
            m_PauseMenu.Clear();
            bool won = state.Outcome == ScenarioOutcome.Won;
            string name = OpenSquare.Scripting.Scenarios.Current?.Name;
            ScenarioContinuation continuation = OpenSquare.Scripting.Scenarios.Current?.ContinueWith ?? ScenarioContinuation.ScenarioRules;
            bool toSandbox = ScenarioEnd.ModeAfterPlayingOn(state.Outcome, continuation, state.Mode) == UnlockMode.AllUnlocked
                             && state.Mode != UnlockMode.AllUnlocked;

            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-narrow");
            panel.Add(Ui.Box("os-row").With(new Icon(won ? IconKind.Trophy : IconKind.Warning).Classes("os-lead-lg"),
                Ui.Text(won ? "Scenario complete" : "Scenario lost", "os-h2")));
            string summary = won
                ? (name != null ? Translations.T("You met the objectives of {0}.", name) : Translations.T("You met the scenario's objectives."))
                : (name != null ? Translations.T("An objective of {0} was missed.", name) : Translations.T("An objective of the scenario was missed."));
            string next = toSandbox
                ? Translations.T("If you keep playing, the city becomes a sandbox: everything is unlocked.")
                : Translations.T("If you keep playing, the scenario's rules stay: locked features still unlock as the city grows.");
            panel.Add(Ui.Raw(summary, "os-wrap"));
            panel.Add(Ui.Raw(next, "os-note"));
            panel.Add(ChoiceButton(IconKind.Play, "Keep playing", () =>
            {
                m_PlayOnSent = true;
                GameFlow.PlayOnAfterScenario(state.Outcome, state.Mode);
                SetPauseMenu(false);
            }, "os-primary"));
            // What went well, what failed and the key moments (#661); Back returns to this question.
            panel.Add(ChoiceButton(IconKind.Statistics, "Debrief", () => ShowScenarioDebrief(state), "os-quiet"));
            panel.Add(ChoiceButton(IconKind.Home, "Main menu", GameFlow.StopAfterScenario, "os-quiet"));
            m_PauseMenu.Add(panel);
        }

        void ShowScenarioDebrief(RulesState state)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (m_PauseMenu == null || world == null || !world.IsCreated) return;
            m_PauseMenu.Clear();
            m_PauseMenu.Add(ScenarioDebriefPage.Build(world.EntityManager, () => AskScenarioEnd(state)));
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
            panel.AddToClassList("os-modal-wide");
            panel.Add(LoadPage.Build());
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", BackToPauseMenu, "os-primary")));
            m_PauseMenu.Add(panel);
        }

        /// <summary>The pause menu's scenario export page, in the scenario editor (issue #73).</summary>
        void ShowExportScenario()
        {
            if (m_PauseMenu == null)
            {
                return;
            }

            m_PauseMenu.Clear();
            m_PauseMenu.Add(ScenarioExportPage.Build(BackToPauseMenu));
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

            m_Ticker?.Update(Time.unscaledDeltaTime);

            Keyboard keyboard = GameConsole.OwnsKeyboard || ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null)
            {
                if (m_PauseMenu == null && keyboard.ctrlKey.isPressed && keyboard.fKey.wasPressedThisFrame)
                {
                    OpenToolSearch(); // the tool search (#693)
                }

                if (keyboard.escapeKey.wasPressedThisFrame && m_Search != null && m_Search.IsOpen)
                {
                    m_Search.Close();
                }
                else if (keyboard.escapeKey.wasPressedThisFrame && !(m_Search?.JustClosed ?? false) && (m_PauseMenu != null || !m_AnyToolWasActive))
                {
                    if (!m_OverlayPopup.ClassListContains("os-hidden")) m_OverlayPopup.SetShown(false);
                    else if (m_OpenMenu != null && m_PauseMenu == null) SetOpenMenu(null);
                    else if (m_PauseMenu != null || !HudLayout.CloseNewest()) SetPauseMenu(m_PauseMenu == null);   // a frame in a slot closes first (#455)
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

            // Another game's packages brought other transport types: list them again (#610).
            if (TransportHud.Stale)
            {
                RegisterTransport();
            }

            // The same for the utility types, whose menus are listed from their catalogue (#604).
            if (UtilityHud.Stale)
            {
                UtilityHud.Relist();
            }

            FollowRoles();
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
            bool Unlocked(string feature) => string.IsNullOrEmpty(feature) || world == null || !world.IsCreated ||
                                             RulesStateAccess.IsUnlocked(world.EntityManager, feature);

            // Co-op roles: a tool outside the local player's offices stays visible, greyed.
            bool Allowed(string toolId) => Core.Politics.GovernanceSession.LocalMay(Core.Politics.ToolPermissions.For(toolId));
            string LockedTooltip(string name, string feature, string toolId) =>
                !Unlocked(feature) ? LockedBecause(Translations.T(name), Scripting.GameAchievements.WhyLocked(world.EntityManager, feature))
                : !Allowed(toolId) ? NotYoursTool(Translations.T(name), toolId)
                : Translations.T(name);

            // Every registered tool, whether its button is on the toolbar, in a closed submenu or nowhere.
            // (A copy: turning a tool off may change the registry.)
            string newlyActiveGroup = null;
            HashSet<string> activeGroups = m_ActiveGroupsNow;
            activeGroups.Clear();
            HudTool firstActive = null;
            m_ToolsScratch.Clear();
            m_ToolsScratch.AddRange(HudRegistry.Tools);
            foreach (HudTool tool in m_ToolsScratch)
            {
                if ((!Unlocked(tool.Feature) || !Allowed(tool.Id)) && tool.IsActive())
                {
                    tool.Toggle();
                }

                if (!tool.IsActive())
                {
                    continue;
                }

                firstActive ??= tool;
                if (activeGroups.Add(tool.Group) && !m_ActiveGroups.Contains(tool.Group) && HudRegistry.MenuOf(tool.Group) != null)
                {
                    newlyActiveGroup = tool.Group;
                }
            }

            m_ActiveGroupsNow = m_ActiveGroups;
            m_ActiveGroups = activeGroups;
            m_ToolsScratch.Clear();
            hint = firstActive?.Hint();
            if (!string.IsNullOrEmpty(hint) && PickTool.HintLine() is string pickKey) hint += "\n" + pickKey;   // #694

            // A tool turned on by its key opens its group's submenu, so its options are at hand.
            if (newlyActiveGroup != null && newlyActiveGroup != m_OpenMenu)
            {
                SetOpenMenu(newlyActiveGroup);
            }

            // Another family in hand, or none: the submenu shows its variant row (#601).
            if (ShownOptions() != m_ShownOptions)
            {
                BuildSubmenu();
            }

            foreach ((HudTool tool, Button button) in m_ToolButtons)
            {
                bool unlocked = Unlocked(tool.Feature) && Allowed(tool.Id);
                // A reason of its own greys it too, after a lock and who may (#602, HudAvailability).
                string refusal = unlocked ? tool.Refusal?.Invoke() : null;
                bool usable = unlocked && refusal == null;
                if (button.ClassListContains("os-locked") == usable || (button.userData as string) != refusal)
                {
                    button.userData = refusal;
                    button.EnableInClassList("os-locked", !usable);
                    string tip = refusal != null
                        ? Translations.T("{0} ({1})", Translations.T(tool.Name), Translations.T(refusal))
                        : LockedTooltip(tool.Name, tool.Feature, tool.Id);
                    button.tooltip = usable ? Ui.WithKey(tip, tool.Key) : tip;
                }

                button.EnableInClassList("os-on", tool.IsActive());
                button.EnableInClassList("os-highlight", HudRegistry.IsHighlighted(tool.Id));
            }

            foreach ((HudMenu menu, Button button, Icon icon) in m_MenuButtons)
            {
                // Plain loops over the group's kept list: no LINQ or closures each frame (issue #558).
                List<HudTool> groupTools = ToolsOf(menu.Group);
                bool lookForHighlight = m_OpenMenu != menu.Group && HudRegistry.Highlight != null;
                HudTool active = null;
                bool highlighted = false;
                bool unlocked = false;
                for (int i = 0; i < groupTools.Count; i++)
                {
                    HudTool t = groupTools[i];
                    if (active == null && t.IsActive()) active = t;
                    if (lookForHighlight && !highlighted && HudRegistry.IsHighlighted(t.Id)) highlighted = true;
                    if (!unlocked && Unlocked(t.Feature) && Allowed(t.Id)) unlocked = true;
                }

                IconKind shown = active?.Icon ?? menu.Icon;
                if (icon.Kind != shown) icon.Kind = shown;
                button.EnableInClassList("os-on", active != null);
                button.EnableInClassList("os-open", m_OpenMenu == menu.Group);
                // A tutorial pointing at a tool in this menu lights the menu until it is open.
                button.EnableInClassList("os-highlight", highlighted);
                if (button.ClassListContains("os-locked") == unlocked)
                {
                    bool anyFeature = false;
                    for (int i = 0; i < groupTools.Count && !anyFeature; i++) anyFeature = Unlocked(groupTools[i].Feature);
                    button.EnableInClassList("os-locked", !unlocked);
                    button.tooltip = unlocked || anyFeature
                        ? (unlocked ? Translations.T(menu.Name) : NotYours(Translations.T(menu.Name), groupTools.Select(t => t.Id)))
                        : LockedBecause(Translations.T(menu.Name), groupTools.Count > 0 && world != null && world.IsCreated
                            ? Scripting.GameAchievements.WhyLocked(world.EntityManager, groupTools[0].Feature) : null);
                    if (!unlocked && m_OpenMenu == menu.Group) SetOpenMenu(null);
                }
            }

            foreach ((HudMenuOption option, VisualElement element, Label value) in m_OptionElements)
            {
                // Greyed, saying why (#602, HudAvailability).
                string needs = option.Permission?.Invoke() ?? Core.Politics.ToolPermissions.For(option.Id);
                string refusal = option.Refusal?.Invoke();
                HudBlock block = HudAvailability.Of(option.LockedWhy != null, Unlocked(option.Feature), refusal,
                    Core.Politics.GovernanceSession.LocalMay(needs), needs);
                // The tooltip is written again only when the reason changes; a new element has none written.
                string reason = block == HudBlock.None ? string.Empty : block == HudBlock.Refused ? refusal : BlockKeys[(int)block];
                if ((element.userData as string ?? string.Empty) != reason)
                {
                    element.userData = reason;
                    element.EnableInClassList("os-locked", block != HudBlock.None);
                    element.tooltip = block switch
                    {
                        HudBlock.None => OptionTooltip(option),
                        HudBlock.Locked => option.LockedWhy != null
                            ? LockedBecause(option.Title(), option.LockedWhy())
                            : LockedBecause(option.Title(), Scripting.GameAchievements.WhyLocked(world.EntityManager, option.Feature)),
                        HudBlock.Refused => Translations.T("{0} ({1})", option.Title(), Translations.T(refusal)),
                        HudBlock.States => Translations.T("{0} (the state's)", option.Title()),
                        _ => NotYoursTool(option.Title(), option.Id),
                    };
                    if (block != HudBlock.None && TakenUpToAsk(element, option))
                    {
                        element.tooltip += "\n" + Translations.T("Click to draw it and ask the state to build it.");
                    }
                }

                element.EnableInClassList("os-on", option.IsSelected != null && option.IsSelected());
                element.EnableInClassList("os-highlight", HudRegistry.IsHighlighted(option.Id));
                if (value != null) value.text = option.Value() ?? string.Empty;
            }

            m_Hint.text = hint ?? string.Empty;
            m_Hint.SetShown(!string.IsNullOrEmpty(hint));
            m_LevelHeight?.Refresh();
            bool overlayShown = false;
            IReadOnlyList<HudOverlay> overlays = HudRegistry.Overlays;
            for (int i = 0; i < overlays.Count && !overlayShown; i++) overlayShown = overlays[i].Available && overlays[i].IsShown();
            m_OverlayButton?.EnableInClassList("os-on", overlayShown);
            m_OverlayButton?.EnableInClassList("os-highlight", HudRegistry.IsHighlighted("overlays"));
            m_SpeedButton?.EnableInClassList("os-highlight", HudRegistry.IsHighlighted("speed"));

            RefreshSpeedButton();
            RefreshPausedBanner();

            // A player seated in a neighbour sees their own municipality's figures where the game has them (issue #442).
            bool neighbour = Core.Politics.LocalMunicipality.IsNeighbour;
            Core.Territory.NeighbourSet neighbours = neighbour ? Core.Territory.NeighbourSession.Current : null;
            m_CityName.text = neighbour
                ? Core.Politics.LocalMunicipality.NeighbourName(neighbours) ?? Translations.T("Neighbour {0}", Core.Politics.LocalMunicipality.Number - 1)
                : GameSetup.Current.CityNameOr(MapSession.Name) ?? Translations.T("City");
            // Texts are formatted again only when their figure or the language changes (issue #558).
            if (!ReferenceEquals(m_LanguageShown, Translations.Language))
            {
                m_LanguageShown = Translations.Language;
                m_ResidentsShown = int.MinValue;
                m_MoneyKindShown = -1;
            }

            int residents = neighbour ? Core.Politics.LocalMunicipality.NeighbourResidents(neighbours) : m_People.ResidentsNow();
            if (residents != m_ResidentsShown)
            {
                m_ResidentsShown = residents;
                m_Population.text = residents < 0 ? "0" : DisplayUnits.Count(residents);
            }

            m_People.Update();
            UpdateClock();
            UpdateWeather();
            CheckScenarioEnd(world);

            GameSetup setup = GameSetup.Current;
            Core.Economy.MunicipalBudget own = neighbour ? Core.Politics.GovernanceSession.BudgetOf(Core.Politics.LocalMunicipality.Number) : null;
            if (neighbour && own == null)
            {
                if (ShowMoney(1, 0))
                {
                    m_Money.text = "-";
                    m_Money.EnableInClassList("os-econ-bad", false);
                    m_MoneyTooltip.tooltip = Translations.T("Your municipality's budget starts with the economy.");
                }
            }
            else if (neighbour)
            {
                if (ShowMoney(5, own.BalanceCents))
                {
                    m_Money.text = DisplayUnits.Money(own.BalanceCents / 100.0);
                    m_Money.EnableInClassList("os-econ-bad", own.BalanceCents < 0);
                    m_MoneyTooltip.tooltip = Translations.T("Your municipality's balance: its residents' taxes and fees, less what you build and run.");
                }
            }
            else if (setup.Has(Cheats.UnlimitedMoney))
            {
                if (ShowMoney(2, 0))
                {
                    m_Money.text = "∞";
                    m_MoneyTooltip.tooltip = Translations.T("Unlimited money (cheat)");
                }
            }
            else if (Core.Economy.EconomySession.Current is Core.Economy.EconomyWorld economy)
            {
                long cents = economy.Budget.BalanceCents;
                if (ShowMoney(3, cents))
                {
                    m_Money.text = DisplayUnits.Money(cents / 100.0);
                    m_Money.EnableInClassList("os-econ-bad", cents < 0);
                    m_MoneyTooltip.tooltip = Translations.T("Municipal balance. The budget panel shows taxes, spending and loans.");
                }
            }
            else
            {
                double spent = GameSession.TerraformSpent;
                if (ShowMoney(4, System.BitConverter.DoubleToInt64Bits(spent)))
                {
                    m_Money.text = DisplayUnits.Money(spent);
                    m_MoneyTooltip.tooltip = Translations.T("Money spent this game.");
                }
            }
        }

        /// <summary>True when the money on the top bar is another kind or figure than the one shown, which it then becomes.</summary>
        bool ShowMoney(int kind, long figure)
        {
            if (kind == m_MoneyKindShown && figure == m_MoneyShown)
            {
                return false;
            }

            m_MoneyKindShown = kind;
            m_MoneyShown = figure;
            return true;
        }

        void LateUpdate()
        {
            bool any = false;
            IReadOnlyList<HudTool> tools = HudRegistry.Tools;
            // Planning tools leave Esc to the pause menu, all but the measure tool, which uses it.
            // Nor does the open problems list (#665) hold Esc, which closes it like any frame in a slot.
            for (int i = 0; i < tools.Count && !any; i++) any = (tools[i].Group != "Planning" || tools[i].Id == "planning.measure") && tools[i].Id != CityProblemsPanel.ToolId && tools[i].Id != TourismPanel.ToolId && tools[i].Id != RepairsHud.ToolId && tools[i].IsActive();
            m_AnyToolWasActive = any;

            // A tool in hand that works on the map: at night the view is lit for building (#596).
            bool inHand = false;
            for (int i = 0; i < tools.Count && !inHand; i++) inHand = WorksOnTheMap(tools[i]) && tools[i].IsActive();
            ToolCoordinator.ToolInHand = inHand;
        }

        /// <summary>
        /// Whether a tool works on the map, not a panel or a camera kept as a
        /// tool: the City, Camera and Politics menus hold panels, but for the
        /// disasters and the evacuation zones, drawn on the map.
        /// </summary>
        static bool WorksOnTheMap(HudTool tool) =>
            tool.Group is not ("City" or "Camera" or "Politics") || tool.Id is "god.disasters" or EvacuationHud.ToolId;

        void UpdateClock()
        {
            if (!TryGetClock(out SimClock clock))
            {
                m_Date.text = "-";
                return;
            }

            m_Date.text = GameDates.Day(clock.CalendarMs);
            m_Time.text = GameDates.Time(clock.CalendarMs);
            // The clock is the place's local time; the tooltip names its zone and today's offset (summer time included).
            int offset = TimeZones.OffsetMinutes(SkySession.Zone, clock.CalendarMs);
            string zoneId = SkySession.ZoneId;
            if (offset != m_TimeOffset || !ReferenceEquals(zoneId, m_TimeZoneId))
            {
                m_TimeOffset = offset;
                m_TimeZoneId = zoneId;
                m_Time.tooltip = Translations.T("Local time: {0} ({1})", zoneId, TimeZones.OffsetText(offset));
            }
            m_PaceLabel.text = clock.Pace switch
            {
                CalendarPace.WeekPerHour => Translations.T("1 wk/h"),
                CalendarPace.MonthPerHour => Translations.T("1 mo/h"),
                CalendarPace.QuarterPerHour => Translations.T("1 qtr/h"),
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
                    Translations.T("Time now runs at {0}.", GameFlow.PaceName(clock.Pace)),
                    GameFlow.PaceMeaning(clock.Pace) + "\n" + Translations.T("F6, or the clock button on the top bar, changes it again."));
            }

            if (m_PaceTooltipShown != clock.Pace || m_PaceTooltipConstruction != GameSetup.Current.ConstructionSpeed)
            {
                m_PaceTooltipShown = clock.Pace;
                m_PaceTooltipConstruction = GameSetup.Current.ConstructionSpeed; // it says how long a house takes (#714)
                m_Pace.tooltip = Translations.T("Calendar pace: {0}.", GameFlow.PaceName(clock.Pace)) + "\n" + GameFlow.PaceMeaning(clock.Pace) + "\n" +
                    Translations.T("Click or press F6 for {0}.", GameFlow.PaceName(GameCalendar.NextPace(clock.Pace)));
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

        /// <summary>The speed button's pictogram (pause, or one to three arrows) and tooltip, when the speed changes.</summary>
        void RefreshSpeedButton()
        {
            RefreshRunUntilButton();
            int? now = GameSpeed.Paused ? (int?)null : GameSpeed.Multiplier;
            // The speed reached when the city's ticks cannot keep up (#828).
            int? behind = now == null ? null : Core.Calendar.SpeedMeter.Behind(GameSpeed.Reached.Multiplier, now.Value);
            if (now == m_SpeedShown && behind == m_BehindShown && m_SpeedButton.tooltip != null && m_SpeedButton.tooltip.Length > 0)
            {
                return;
            }

            m_SpeedShown = now;
            m_BehindShown = behind;
            m_SpeedIcon.Kind = now == null ? IconKind.Pause : SpeedIcon(now.Value);
            m_SpeedButton.EnableInClassList("os-paused", now == null);
            bool figure = now > 4 || behind != null;
            m_SpeedLabel.text = behind != null ? "~" + SpeedName(behind) : figure ? SpeedName(now) : string.Empty;
            m_SpeedLabel.SetShown(figure);
            m_SpeedLabel.EnableInClassList("os-speed-behind", behind != null);
            string tooltip = Translations.T("{0}. Click for {1}, right-click for {2}. Space pauses; comma and period slow down and speed up.",
                now == null ? Translations.T("Paused") : Translations.T("Speed {0}×", now.Value),
                SpeedName(GameSpeed.CycleTarget(+1)), SpeedName(GameSpeed.CycleTarget(-1)));
            if (behind != null)
            {
                tooltip += "\n" + Translations.T("The city reaches about {0}×: its ticks take longer than this speed allows.", behind.Value);
            }

            m_SpeedButton.tooltip = tooltip;
        }

        static string SpeedName(int? speed) => speed == null ? Translations.T("pause") : speed.Value + "×";

        /// <summary>The "run until something needs me" button (#635), and the timeline opened on what ended a run.</summary>
        void RefreshRunUntilButton()
        {
            if (m_RunStopped)
            {
                m_RunStopped = false;
                m_Timeline?.SetOpen(true);
            }

            bool running = RunUntil.Active;
            (bool, Importance) shown = (running, UserSettings.Current.RunUntilMinimum);
            if (m_RunUntilShown == shown)
            {
                return;
            }

            m_RunUntilShown = shown;
            m_RunUntilButton.EnableInClassList("os-on", running);
            string target = SettingsPage.ImportanceName(UserSettings.Current.RunUntilMinimum);
            m_RunUntilButton.tooltip = (running
                ? Translations.T("Running to the next notification. Click or press / to stop.")
                : Translations.T("Run to the next notification: {0}× until one arrives, then pause (/).", GameSpeed.Fastest))
                + "\n" + Translations.T("Stops at: {0}. Right-click to change.", target);
        }

        /// <summary>A right-click on the run button: the next importance to run to (#710), also for a run that is on.</summary>
        void NextRunTarget()
        {
            UserSettings settings = UserSettings.Current;
            settings.RunUntilMinimum = RunTargets.Next(settings.RunUntilMinimum);
            settings.Save();
            if (RunUntil.Active) RunUntil.Start(settings.RunUntilMinimum);
        }

        /// <summary>The "paused" banner under the top bar (#639), and the auto-pause's end of frame work.</summary>
        void RefreshPausedBanner()
        {
            AutoPause.Flush();
            bool paused = GameSpeed.Paused;
            m_PausedBanner.SetShown(paused);
            if (!paused)
            {
                return;
            }

            (bool, string) shown = (AutoPause.MayPause, AutoPause.Reason);
            if (m_BannerShown != shown)
            {
                m_BannerShown = shown;
                m_PausedBanner.text = PauseBanner.Words(shown.Item1, shown.Item2);
            }
        }

        /// <summary>One, two or three arrows, by the speed's place among <see cref="GameSpeed.Steps"/> (a faster console speed shows three).</summary>
        static IconKind SpeedIcon(int multiplier)
        {
            IconKind[] icons = { IconKind.Speed1, IconKind.Speed2, IconKind.Speed3 };
            int index = 0;
            for (int i = 0; i < GameSpeed.Steps.Length; i++)
            {
                if (GameSpeed.Steps[i] <= multiplier) index = i;
            }

            return icons[Mathf.Min(index, icons.Length - 1)];
        }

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

            CommandQueue.Enqueue(new SetCalendarPaceCommand(GameCalendar.NextPace(clock.Pace)));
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
