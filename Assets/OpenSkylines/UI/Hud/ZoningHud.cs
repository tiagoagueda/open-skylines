using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Puts zoning on the toolbar: one pictogram per zone type of the ruleset
    /// in force, then remove zoning, start a building and demolish, plus the
    /// zoning map mode. Registers itself without editing the HUD, and again
    /// whenever the HUD or the ruleset changes.
    /// </summary>
    public sealed class ZoningHud : MonoBehaviour
    {
        public const string Group = "Zoning";
        public const int Order = 25;

        ZoningTool m_Tool;
        object m_RegisteredZones;
        string m_LastZone;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<ZoningHud>() != null)
            {
                return;
            }

            new GameObject("Zoning UI").AddComponent<ZoningHud>();
        }

        void Update()
        {
            if (m_Tool == null)
            {
                m_Tool = FindAnyObjectByType<ZoningTool>();
                if (m_Tool == null) return;
            }

            // The HUD clears its entries when a city closes and lists zoning as "coming" until we are here.
            HudOverlay overlay = HudRegistry.Overlays.FirstOrDefault(o => o.Id == "zoning");
            bool missing = !HudRegistry.Tools.Any(t => t.Group == Group) || overlay == null || !overlay.Available;
            if (missing || !ReferenceEquals(m_RegisteredZones, ZoneCatalog.Zones))
            {
                Register();
            }

            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (ToolCoordinator.PlainKeys(keyboard) && keyboard.zKey.wasPressedThisFrame)
            {
                // Ctrl+Z is undo (the land-use plan tool), not zoning.
                string zone = m_LastZone ?? ZoneCatalog.Zones.FirstOrDefault(z => z.AllowsBuildings)?.Id;
                if (zone != null) m_Tool.Toggle(ZoningTool.Mode.Paint, zone);
            }

            if (m_Tool.CurrentMode == ZoningTool.Mode.Paint) m_LastZone = m_Tool.ZoneId;
        }

        void Register()
        {
            ZoningTool tool = m_Tool;
            m_RegisteredZones = ZoneCatalog.Zones;
            foreach (HudTool old in HudRegistry.Tools.Where(t => t.Group == Group).ToList())
            {
                HudRegistry.Unregister(old.Id);
            }

            foreach (ZoneRules zone in ZoneCatalog.Zones)
            {
                if (!zone.AllowsBuildings) continue;
                string id = zone.Id;
                HudRegistry.Register(new HudTool
                {
                    Id = "zoning.zone." + id, Group = Group, Order = Order, Name = zone.Name, Icon = IconFor(zone),
                    Feature = Core.Rules.Features.ZonePrefix + id,
                    Key = id == m_LastZone ? "Z" : null,
                    IsActive = () => tool != null && tool.IsOn(ZoningTool.Mode.Paint, id),
                    Toggle = () => tool.Toggle(ZoningTool.Mode.Paint, id),
                    Hint = () => tool.Hint(),
                });
            }

            void Action(string id, [Localised] string name, IconKind icon, ZoningTool.Mode mode) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = Group, Order = Order, Name = name, Icon = icon,
                IsActive = () => tool != null && tool.CurrentMode == mode,
                Toggle = () => tool.Toggle(mode),
                Hint = () => tool.Hint(),
            });
            Action("zoning.erase", "Remove zoning", IconKind.Bulldoze, ZoningTool.Mode.Erase);
            Action("zoning.build", "Start a building", IconKind.Construction, ZoningTool.Mode.Place);
            Action("zoning.demolish", "Demolish a building", IconKind.Demolish, ZoningTool.Mode.Demolish);

            HudRegistry.Register(new HudOverlay
            {
                Id = "zoning", Name = "Zoning", Icon = IconKind.Zoning,
                IsShown = () => tool != null && tool.ZoningShown,
                Show = shown => tool.ShowZoning(shown),
            });
        }

        /// <summary>The pictogram the ruleset names for a zone, or one that fits its main use.</summary>
        public static IconKind IconFor(ZoneRules zone)
        {
            if (!string.IsNullOrEmpty(zone.Icon))
            {
                foreach (KeyValuePair<IconKind, string> pair in Icon.Lucide)
                {
                    if (pair.Value == zone.Icon) return pair.Key;
                }
            }

            return zone.MainUse switch
            {
                BuildingUse.Housing => IconKind.Home,
                BuildingUse.Shops => IconKind.Shop,
                BuildingUse.Offices => IconKind.Building,
                BuildingUse.Industry => IconKind.Factory,
                BuildingUse.Farming => IconKind.Farm,
                _ => IconKind.Zoning,
            };
        }
    }

    /// <summary>Console commands for zoning and buildings.</summary>
    public static class ZoningConsole
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "zones", Help = "Lists the zone types of the ruleset in force and their rules.",
                Run = _ =>
                {
                    if (ZoneCatalog.Zones.Count == 0) return Translations.T("No ruleset is in force.");
                    return string.Join("\n", ZoneCatalog.Zones.Select(z => z.AllowsBuildings
                        ? $"{z.Id}: {Translations.T(z.Name)}, {DisplayUnits.Length(z.MaxHeight)}, FAR {z.MaxFloorAreaRatio.ToString("0.##", CultureInfo.InvariantCulture)}, " +
                          $"{(z.MaxSiteCoverage * 100f).ToString("0", CultureInfo.InvariantCulture)} %, " +
                          string.Join(" ", z.Uses.Select(u => $"{u.Use.ToString().ToLowerInvariant()} {u.MinMilli / 10}-{u.MaxMilli / 10} %"))
                        : $"{z.Id}: {Translations.T(z.Name)}, {Translations.T("no building")}"));
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "zone", Usage = "<zone|none> <x> <z> [radius]",
                Help = "Paints a zone (or removes zoning) around a map point, where the land-use plan allows.",
                Run = args =>
                {
                    if (args.Length < 3 || !TryFloat(args[1], out float x) || !TryFloat(args[2], out float z))
                        return Translations.T("Usage: zone <zone|none> <x> <z> [radius]");
                    float radius = args.Length > 3 && TryFloat(args[3], out float r) ? r : 50f;
                    string id = args[0].ToLowerInvariant() == "none" ? null : args[0];
                    if (id != null && ZoneCatalog.Find(id) == null) return Translations.T("Unknown zone '{0}'. Type zones for the list.", id);
                    CommandQueue.Enqueue(new PaintZoneCommand(new float2(x, z), radius, id));
                    return Translations.T("Zoning queued.");
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "build", Usage = "<x> <z>", Help = "Starts a building on the free plot at a map point.",
                Run = args =>
                {
                    if (args.Length < 2 || !TryFloat(args[0], out float x) || !TryFloat(args[1], out float z))
                        return Translations.T("Usage: build <x> <z>");
                    CommandQueue.Enqueue(new PlaceBuildingCommand(new float2(x, z)));
                    return Translations.T("Building queued.");
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "growth", Usage = "[on|off]", Help = "Turns developers building on zoned plots on or off on this computer (a stand-in until demand exists).",
                Run = args =>
                {
                    if (args.Length > 0) DevelopmentSystem.Enabled = args[0].ToLowerInvariant() != "off";
                    return DevelopmentSystem.Enabled ? Translations.T("Developers are building.") : Translations.T("Developers are not building.");
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "buildings", Help = "Counts buildings, building sites, homes, jobs and plots.",
                Run = _ =>
                {
                    World world = World.DefaultGameObjectInjectionWorld;
                    if (world == null || !world.IsCreated) return Translations.T("No city is open.");
                    EntityManager em = world.EntityManager;
                    using EntityQuery query = em.CreateEntityQuery(typeof(Building));
                    using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                    using NativeArray<Building> all = query.ToComponentDataArray<Building>(Allocator.Temp);
                    int sites = 0, homes = 0, jobs = 0, demolitions = 0;
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (em.HasComponent<UnderConstruction>(entities[i])) sites++;
                        else if (em.HasComponent<UnderDemolition>(entities[i])) demolitions++;
                        else { homes += all[i].Homes; jobs += all[i].Jobs; }
                    }

                    PlotLayout layout = MapSession.HasMap ? PlotService.Get(em, MapSession.Current) : null;
                    int plots = layout?.Plots.Count ?? 0;
                    return Translations.T("{0} buildings, {1} of them building sites and {5} coming down; {2} homes and {3} jobs finished; {4} free plots.",
                        all.Length, sites, homes, jobs, plots - PlotService.OccupiedCount, demolitions);
                },
            });
        }

        static bool TryFloat(string s, out float value) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
