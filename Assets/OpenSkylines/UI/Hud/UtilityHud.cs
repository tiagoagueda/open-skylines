using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The electricity and water menus on the toolbar, and their two map
    /// modes. Each menu button opens the families of its utility; [ and ] pick
    /// the voltage, pipe size or plant type within a family, named in the hint.
    /// </summary>
    public static class UtilityHud
    {
        public static void Register(UtilityTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // A scenario can lock electricity or water; their buttons then stay greyed.
            string FeatureOf(string[] family) =>
                family == UtilityTool.Demand ? string.Empty
                : UtilityCatalog.Line(family[0])?.Kind == UtilityKind.Water || UtilityCatalog.Facility(family[0])?.Kind == UtilityKind.Water
                    ? Features.Water : Features.Electricity;

            void Family(string id, string group, int order, string name, IconKind icon, string key, string[] family) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = group, Order = order, Name = name, Icon = icon, Key = key, Feature = FeatureOf(family),
                IsActive = () => tool != null && tool.InFamily(family),
                Toggle = () =>
                {
                    if (tool.InFamily(family)) tool.Leave();
                    else tool.SelectFamily(family);
                },
                Hint = () => tool.Hint(),
            });

            void Modules(string id, string group, int order, string name, UtilityKind kind) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = group, Order = order, Name = name, Icon = IconKind.RoadModule,
                Feature = kind == UtilityKind.Water ? Features.Water : Features.Electricity,
                IsActive = () => tool != null && tool.InFamily(kind == UtilityKind.Power ? UtilityTool.PowerModules : UtilityTool.WaterModules),
                Toggle = () =>
                {
                    if (tool.CurrentMode == UtilityTool.Mode.RoadModule && tool.ModuleKind == kind) tool.Leave();
                    else tool.SelectModuleFamily(kind);
                },
                Hint = () => tool.Hint(),
            });

            string power = Translations.Mark("Electricity"), water = Translations.Mark("Water");
            Family("power.overhead", power, 30, Translations.Mark("Overhead power line"), IconKind.PowerLine, "9", UtilityTool.OverheadLines);
            Family("power.cable", power, 30, Translations.Mark("Underground power cable"), IconKind.Cable, null, UtilityTool.Cables);
            Modules("power.road", power, 30, Translations.Mark("Power cable under roads"), UtilityKind.Power);
            Family("power.transformer", power, 30, Translations.Mark("Transformer or substation"), IconKind.Transformer, null, UtilityTool.Transformers);
            Family("power.connection", power, 30, Translations.Mark("Connection to the national grid"), IconKind.Connection, null, UtilityTool.Connections);
            Family("power.plant", power, 30, Translations.Mark("Municipal power plant"), IconKind.Sun, null, UtilityTool.Plants);

            Family("water.main", water, 31, Translations.Mark("Water main"), IconKind.Water, "0", UtilityTool.Mains);
            Modules("water.road", water, 31, Translations.Mark("Water main under roads"), UtilityKind.Water);
            Family("water.source", water, 31, Translations.Mark("Water source"), IconKind.WaterSource, null, UtilityTool.WaterSources);
            Family("water.storage", water, 31, Translations.Mark("Reservoir or water tower"), IconKind.Tank, null, UtilityTool.Storage);
            Family("water.pump", water, 31, Translations.Mark("Pumping station"), IconKind.Pump, null, UtilityTool.Pumps);

            HudRegistry.Register(new HudTool
            {
                Id = "utility.remove", Group = water, Order = 31, Name = "Remove a utility", Icon = IconKind.Remove,
                IsActive = () => tool != null && tool.CurrentMode == UtilityTool.Mode.Remove,
                Toggle = () =>
                {
                    if (tool.CurrentMode == UtilityTool.Mode.Remove) tool.Leave();
                    else tool.SelectRemove();
                },
                Hint = () => tool.Hint(),
            });

            // Each family is one toolbar button; its tools are in the submenu, 9 and 0 still pick them directly.
            HudRegistry.Register(new HudMenu { Group = power, Name = "Electricity", Icon = IconKind.Utilities });
            HudRegistry.Register(new HudMenu { Group = water, Name = "Water", Icon = IconKind.Water });

            // Until zoning grows buildings, blocks of demand stand in for them.
            Family("utility.demand", Translations.Mark("Planning"), 20, Translations.Mark("Homes and jobs (stand-in until zoning)"), IconKind.Home, null, UtilityTool.Demand);

            HudRegistry.Register(new HudOverlay
            {
                Id = "power", Name = "Electricity", Icon = IconKind.Utilities,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Power,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Power : UtilityOverlay.Off,
            });
            HudRegistry.Register(new HudOverlay
            {
                Id = "water", Name = "Water", Icon = IconKind.Water,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Water,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Water : UtilityOverlay.Off,
            });
        }

        /// <summary>Power totals in a line: what is used, what can be supplied, who is dark.</summary>
        public static string PowerSummary()
        {
            UtilityTotals p = UtilityStatus.Power;
            return Translations.T("Electricity: {0} used of {1} available; {2} of {3} buildings powered, {4} tripped, {5} shed, {6} not connected.",
                Watts(p.Served), Watts(p.Capacity), p.Ok, p.Consumers, UtilityStatus.Tripped, UtilityStatus.Shed, p.NotConnected);
        }

        public static string WaterSummary()
        {
            UtilityTotals w = UtilityStatus.Water;
            return Translations.T("Water: {0} delivered of {1} asked, sources {2}; {3} of {4} buildings fine, {5} dry, {6} short, {7} low pressure, {8} high pressure, {9} not connected.",
                LitresPerSecond(w.Served), LitresPerSecond(w.Demand), LitresPerSecond(w.Capacity), w.Ok, w.Consumers,
                UtilityStatus.Dry, UtilityStatus.Short, UtilityStatus.LowPressure, UtilityStatus.HighPressure, w.NotConnected);
        }

        public static string Watts(long w) =>
            w >= 1_000_000 ? $"{w / 1_000_000.0:0.0} MW" : w >= 1000 ? $"{w / 1000.0:0} kW" : $"{w} W";

        public static string LitresPerSecond(long mlPerS) =>
            DisplayUnits.System == UnitSystem.Imperial ? $"{mlPerS / 1000.0 * 15.850323:0.#} gpm" : $"{mlPerS / 1000.0:0.#} L/s";
    }
}
