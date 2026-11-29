using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Puts the prop and tree tool on the toolbar: one button that opens a
    /// menu with place one, place a row and remove, a pictogram per prop of
    /// the loaded packages, and read-outs of the heading, grid and spacing
    /// with buttons to change them. T turns placing on and off.
    /// </summary>
    public sealed class PropsHud : MonoBehaviour
    {
        public const string Group = "Props";
        public const int Order = 27;

        PropTool m_Tool;
        int m_RegisteredFor = -1;

        /// <summary>The road traffic side the menu was listed for: only the props that fit it are offered.</summary>
        TrafficSide m_RegisteredSide;

        /// <summary>The assets the menu lists, and the day and rules it last checked them for: the calendar offers only what exists by then.</summary>
        string[] m_Offered = System.Array.Empty<string>();
        long m_CheckedDay = long.MinValue;
        int m_CheckedRules = -1;

        static TrafficSide RoadSide => GameSetup.Current?.TrafficSides.Road ?? TrafficSide.Right;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<PropsHud>() != null) return;
            new GameObject("Props UI").AddComponent<PropsHud>();
        }

        void Update()
        {
            if (m_Tool == null)
            {
                m_Tool = FindAnyObjectByType<PropTool>();
                if (m_Tool == null) return;
            }

            // The HUD clears its entries when a city closes; a new game brings new packages.
            if (!HudRegistry.Tools.Any(t => t.Group == Group) || m_RegisteredFor != AssetCatalog.Generation || m_RegisteredSide != RoadSide)
            {
                Register();
            }
            else if (CalendarMoved() && !Listed(RoadSide).SequenceEqual(m_Offered))
            {
                // A new day brought an asset (or discontinued one), or one was unlocked: list again.
                Register();
            }

            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null && keyboard.tKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                m_Tool.Toggle(PropTool.Mode.Single);
            }
        }

        /// <summary>True once a day (or when the date rules change), so the menu checks what the calendar offers.</summary>
        bool CalendarMoved()
        {
            long? now = AssetCalendar.Now();
            long day = now.HasValue ? Core.Calendar.GameCalendar.DayNumber(now.Value) : long.MinValue;
            if (day == m_CheckedDay && AssetAvailability.Version == m_CheckedRules) return false;
            m_CheckedDay = day;
            m_CheckedRules = AssetAvailability.Version;
            return true;
        }

        /// <summary>The props and landmarks the menu offers: those for the traffic side that the calendar offers today.</summary>
        static System.Collections.Generic.List<CatalogAsset> Offered(TrafficSide side) =>
            AssetCalendar.Offered(AssetCatalog.Current.Props.Concat(AssetCatalog.Current.Landmarks).Where(a => AssetCatalog.FitsSide(a, side)));

        /// <summary>Those only an achievement keeps back today: listed greyed, saying which (docs/ACHIEVEMENTS.md).</summary>
        static System.Collections.Generic.List<CatalogAsset> Locked(TrafficSide side)
        {
            long? now = AssetCalendar.Now();
            if (!now.HasValue) return new System.Collections.Generic.List<CatalogAsset>();
            Core.Calendar.CalendarDate today = Core.Calendar.GameCalendar.ToDate(now.Value);
            return AssetCatalog.Current.Props.Concat(AssetCatalog.Current.Landmarks)
                .Where(a => AssetCatalog.FitsSide(a, side) && Core.Achievements.AchievementAssetRule.HidesOnly(a, today)).ToList();
        }

        /// <summary>What the menu lists, to tell when to list again: the offered ids, then the locked ones marked.</summary>
        static System.Collections.Generic.IEnumerable<string> Listed(TrafficSide side) =>
            Offered(side).Select(a => a.FullId).Concat(Locked(side).Select(a => "!" + a.FullId));

        void Register()
        {
            PropTool tool = m_Tool;
            m_RegisteredFor = AssetCatalog.Generation;
            m_RegisteredSide = RoadSide;
            foreach (HudTool old in HudRegistry.Tools.Where(t => t.Group == Group).ToList()) HudRegistry.Unregister(old.Id);
            foreach (HudMenuOption old in HudRegistry.Options.Where(o => o.Group == Group).ToList()) HudRegistry.UnregisterOption(old.Id);

            HudRegistry.Register(new HudMenu { Group = Group, Name = "Props and trees", Icon = IconKind.Trees });
            void Mode(string id, [Localised] string name, IconKind icon, PropTool.Mode mode, string key = null) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = Group, Order = Order, Name = name, Icon = icon, Key = key,
                IsActive = () => tool != null && tool.IsOn(mode),
                Toggle = () => tool.Toggle(mode),
                Hint = () => tool.Hint(),
            });
            Mode("props.single", "Place one at a time", IconKind.Trees, PropTool.Mode.Single, "T");
            Mode("props.line", "Place a row at an exact spacing", IconKind.Ruler, PropTool.Mode.Line);
            Mode("props.remove", "Remove props and trees", IconKind.Bulldoze, PropTool.Mode.Remove);
            HudRegistry.Register(new HudTool
            {
                Id = "props.move", Group = Group, Order = Order, Name = "Move placed props and buildings", Icon = IconKind.Next, LucideIcon = "move-right",
                IsActive = () => tool != null && tool.IsOn(PropTool.Mode.Move),
                Toggle = () => tool.Toggle(PropTool.Mode.Move),
                Hint = () => tool.Hint(),
            });

            int order = 0;
            // Landmarks come after the street furniture; a unique one is refused once it stands on the map.
            // A prop made for one road traffic side (a roundabout sign and its -lh twin) is offered only where traffic keeps to that side.
            // The calendar offers only what is available and not yet discontinued today (docs/ASSETS.md "Dates").
            TrafficSide side = m_RegisteredSide;
            System.Collections.Generic.List<CatalogAsset> offered = Offered(side);
            m_Offered = Listed(side).ToArray();
            CalendarMoved();
            foreach (CatalogAsset asset in offered)
            {
                string fullId = asset.FullId;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "props.asset." + fullId, Group = Group, Row = "assets", Order = order++,
                    Name = asset.Definition.Name, LucideIcon = IconOf(asset.Definition),
                    IsSelected = () => tool.AssetId == fullId && (tool.CurrentMode == PropTool.Mode.Single || tool.CurrentMode == PropTool.Mode.Line),
                    Select = () => tool.Pick(fullId),
                });
            }

            // What an achievement still locks follows, greyed, saying what unlocks it.
            foreach (CatalogAsset asset in Locked(side))
            {
                string fullId = asset.FullId;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "props.asset." + fullId, Group = Group, Row = "assets", Order = order++,
                    Name = asset.Definition.Name, LucideIcon = IconOf(asset.Definition),
                    LockedWhy = () => GameAchievements.WhyAssetLocked(fullId),
                    Select = () => { },
                });
            }

            HudRegistry.Register(new HudMenuOption
            {
                Id = "props.turn", Group = Group, Row = "precision", Order = 100, Name = "Turn 15° (R; Shift+R turns 1°)",
                LucideIcon = "rotate-ccw", Value = () => tool.Yaw.ToString("0.#", CultureInfo.InvariantCulture) + "°",
                Select = () => tool.Turn(PropTool.CoarseTurn),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "props.grid", Group = Group, Row = "precision", Order = 101, Name = "Snap to a grid (G)",
                LucideIcon = "grid-3x3", Value = () => tool.Grid > 0f ? DisplayUnits.Length(tool.Grid) : "–",
                Select = () => tool.CycleGrid(),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "props.spacing.less", Group = Group, Row = "precision", Order = 102, Name = "Closer together ([)",
                LucideIcon = "minus", Select = () => tool.SetSpacing(tool.Spacing - 0.5f),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "props.spacing", Group = Group, Row = "precision", Order = 103, Name = "Spacing of a row",
                LucideIcon = "ruler", Value = () => DisplayUnits.Length(tool.Spacing),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "props.spacing.more", Group = Group, Row = "precision", Order = 104, Name = "Further apart (])",
                LucideIcon = "plus", Select = () => tool.SetSpacing(tool.Spacing + 0.5f),
            });
        }

        /// <summary>The pictogram of a prop: the one its file names when the game has it, else one for trees or a generic one.</summary>
        public static string IconOf(AssetDefinition d)
        {
            if (!string.IsNullOrEmpty(d.Icon) && LucideIcons.Shapes.ContainsKey(d.Icon)) return d.Icon;
            return d.Id.Contains("tree") ? "trees" : "box";
        }
    }

    /// <summary>Console commands for package assets and hand-placed props.</summary>
    public static class AssetConsole
    {
        /// <summary>Why the calendar refuses an asset today, for the player.</summary>
        public static string WhyNotOffered(string name, AssetDateBlock block) => block.Kind switch
        {
            AssetDateBlockKind.NotYet => Translations.T("{0} is not available until {1}.", name, block.Date.ToString()),
            AssetDateBlockKind.Discontinued => Translations.T("{0} was discontinued in {1}.", name, block.Date.ToString()),
            _ => Translations.T("{0} is not offered in this game.", name),
        };

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "assets", Usage = "[buildings|props|vehicles|errors]",
                Help = "Counts the assets of the loaded packages and the models loaded, or lists one kind.",
                Run = args =>
                {
                    AssetCatalog c = AssetCatalog.Current;
                    string kind = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
                    switch (kind)
                    {
                        case "buildings":
                            return string.Join("\n", c.Growables.Select(a => $"{a.FullId}: {Translations.T(a.Definition.Name)}, {AssetDefinition.TypeName(a.Definition.Type)}, " +
                                $"{DisplayUnits.Length((float)a.Definition.WidthMetres)} × {DisplayUnits.Length((float)a.Definition.DepthMetres)} × {DisplayUnits.Length((float)a.Definition.HeightMetres)}, {string.Join(" ", a.Definition.Zones)}"));
                        case "props":
                            return string.Join("\n", c.Props.Select(a => $"{a.FullId}: {Translations.T(a.Definition.Name)}"));
                        case "vehicles":
                            return string.Join("\n", c.Vehicles.Select(a => $"{a.FullId}: {Translations.T(a.Definition.Name)}, {AssetDefinition.ModeName(a.Definition.Mode)} {AssetCatalog.RoleOf(a.Definition)}, {DisplayUnits.Length((float)a.Definition.DepthMetres)}"));
                        case "errors":
                            string failed = string.Join("\n", AssetModels.Failures().Select(f => $"{f.fullId}: {f.error}"));
                            string all = string.Join("\n", GameContent.AssetErrors.Concat(failed.Length > 0 ? new[] { failed } : new string[0]));
                            return all.Length > 0 ? all : Translations.T("No asset problems.");
                        default:
                            return Translations.T("{0} assets: {1} buildings that grow on zoned land, {2} props and trees, {3} vehicles, {4} others. {5} models loaded, {6} loading. {7} problems (assets errors).",
                                c.All.Count, c.Growables.Count, c.Props.Count, c.Vehicles.Count, c.All.Count - c.Growables.Count - c.Props.Count - c.Vehicles.Count,
                                AssetModels.LoadedCount, AssetModels.LoadingCount, GameContent.AssetErrors.Count + AssetModels.Failures().Count());
                    }
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "prop", Usage = "<asset> <x> <z> [heading]",
                Help = "Places a prop or tree at a map point, its front turned to a heading in degrees clockwise from north. The asset is its full id or, when only one package has it, its own id.",
                Run = args =>
                {
                    if (args.Length < 3 || !TryFloat(args[1], out float x) || !TryFloat(args[2], out float z))
                        return Translations.T("Usage: prop <asset> <x> <z> [heading]");
                    float heading = args.Length > 3 && TryFloat(args[3], out float h) ? h : 0f;
                    CatalogAsset asset = AssetCatalog.Current.FindLoose(args[0]);
                    if (asset == null) return Translations.T("Unknown asset '{0}'. Type assets props for the list.", args[0]);
                    if (!PlaceAssetsCommand.CanPlace(asset.Definition)) return Translations.T("{0} cannot be placed by hand.", asset.FullId);
                    long? now = AssetCalendar.Now();
                    AssetDateBlock? block = now.HasValue ? AssetAvailability.WhyNot(asset, now.Value) : null;
                    if (block.HasValue)
                    {
                        string why = block.Value.Kind == AssetDateBlockKind.Rule ? GameAchievements.WhyAssetLocked(asset.FullId) : null;
                        return why != null ? Hud.LockedBecause(asset.FullId, why) : WhyNotOffered(asset.FullId, block.Value);
                    }
                    CommandQueue.Enqueue(new PlaceAssetsCommand(asset.FullId, new float2(x, z), heading));
                    return Translations.T("Placing {0} queued.", asset.FullId);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "props", Usage = "[clear|remove <x> <z> [radius]]",
                Help = "Counts the props and trees placed by hand; removes those near a map point, or all of them.",
                Run = args =>
                {
                    World world = World.DefaultGameObjectInjectionWorld;
                    if (world == null || !world.IsCreated) return Translations.T("No city is open.");
                    string sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
                    if (sub == "clear")
                    {
                        CommandQueue.Enqueue(new ClearPlacedAssetsCommand
                        {
                            AsState = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid),
                        });
                        return Translations.T("Removing every placed prop queued.");
                    }

                    if (sub == "remove")
                    {
                        if (args.Length < 3 || !TryFloat(args[1], out float x) || !TryFloat(args[2], out float z))
                            return Translations.T("Usage: props remove <x> <z> [radius]");
                        float radius = args.Length > 3 && TryFloat(args[3], out float r) ? r : 2f;
                        CommandQueue.Enqueue(new RemovePlacedAssetsCommand(new float2(x, z), radius)
                        {
                            AsState = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid),
                        });
                        return Translations.T("Removal queued.");
                    }

                    var all = PlacedAssets.All(world.EntityManager);
                    return Translations.T("{0} props and trees placed by hand, of {1} kinds.", all.Count, all.Select(a => a.AssetKey).Distinct().Count());
                },
            });
        }

        static bool TryFloat(string s, out float value) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
