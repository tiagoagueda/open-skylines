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
    /// The electricity, water, sewage and storm drain menus on the toolbar, and
    /// their map modes (with groundwater). Each menu button opens the families
    /// of its utility; [ and ] pick the voltage, pipe size or plant type within
    /// a family, named in the hint.
    /// </summary>
    public static class UtilityHud
    {
        public static void Register(UtilityTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // A scenario can lock a utility; its buttons then stay greyed.
            string FeatureOf(string[] family) =>
                family == UtilityTool.Demand ? string.Empty
                : UtilityEditor.FeatureOf(UtilityCatalog.Line(family[0])?.Kind ?? UtilityCatalog.Facility(family[0])?.Kind ?? UtilityKind.Power);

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
                Feature = UtilityEditor.FeatureOf(kind),
                IsActive = () => tool != null && tool.InFamily(UtilityTool.ModuleSizes(kind)),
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

            string sewage = Translations.Mark("Sewage"), storm = Translations.Mark("Storm drains");
            Family("sewage.pipe", sewage, 32, Translations.Mark("Sewer"), IconKind.Sewage, null, UtilityTool.Sewers);
            Modules("sewage.road", sewage, 32, Translations.Mark("Sewer under roads"), UtilityKind.Sewage);
            Family("sewage.treatment", sewage, 32, Translations.Mark("Treatment works or interceptor connection"), IconKind.Treatment, null, UtilityTool.Treatment);
            Family("sewage.lift", sewage, 32, Translations.Mark("Sewage lift station"), IconKind.Pump, null, UtilityTool.LiftStations);

            Family("storm.pipe", storm, 33, Translations.Mark("Storm drain"), IconKind.StormDrain, null, UtilityTool.StormDrains);
            Modules("storm.road", storm, 33, Translations.Mark("Storm drain under roads"), UtilityKind.Storm);
            Family("storm.outlet", storm, 33, Translations.Mark("Outfall, retention basin or storm pump"), IconKind.Outfall, null, UtilityTool.StormOutlets);

            // Remove sits in every utility menu, so it is never more than one click away.
            foreach ((string group, int order, UtilityKind kind) in new[] { (power, 30, UtilityKind.Power), (water, 31, UtilityKind.Water), (sewage, 32, UtilityKind.Sewage), (storm, 33, UtilityKind.Storm) })
            {
                HudRegistry.Register(new HudTool
                {
                    Id = "utility.remove." + kind.ToString().ToLowerInvariant(), Group = group, Order = order, Name = "Remove a utility", Icon = IconKind.Remove,
                    Feature = UtilityEditor.FeatureOf(kind),
                    IsActive = () => tool != null && tool.CurrentMode == UtilityTool.Mode.Remove,
                    Toggle = () =>
                    {
                        if (tool.CurrentMode == UtilityTool.Mode.Remove) tool.Leave();
                        else tool.SelectRemove();
                    },
                    Hint = () => tool.Hint(),
                });
            }

            // Each family is one toolbar button; its tools are in the submenu, 9 and 0 still pick them directly.
            HudRegistry.Register(new HudMenu { Group = power, Name = "Electricity", Icon = IconKind.Utilities });
            HudRegistry.Register(new HudMenu { Group = water, Name = "Water", Icon = IconKind.Water });
            HudRegistry.Register(new HudMenu { Group = sewage, Name = "Sewage", Icon = IconKind.Sewage });
            HudRegistry.Register(new HudMenu { Group = storm, Name = "Storm drains", Icon = IconKind.StormDrain });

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
            HudRegistry.Register(new HudOverlay
            {
                Id = "sewage", Name = "Sewage", Icon = IconKind.Sewage,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Sewage,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Sewage : UtilityOverlay.Off,
            });
            HudRegistry.Register(new HudOverlay
            {
                Id = "storm", Name = "Storm drains", Icon = IconKind.StormDrain,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Storm,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Storm : UtilityOverlay.Off,
            });
            HudRegistry.Register(new HudOverlay
            {
                Id = "groundwater", Name = "Groundwater", Icon = IconKind.Groundwater,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Groundwater,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Groundwater : UtilityOverlay.Off,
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

        public static string SewageSummary()
        {
            UtilityTotals s = UtilityStatus.Sewage;
            return Translations.T("Sewage: {0} collected of {1} let out; {2} treated, {3} spilled untreated (works capacity {4}); {5} of {6} buildings fine, {7} backing up, {8} on sewers leading nowhere, {9} not connected; {10} soaking into the ground.",
                LitresPerSecond(s.Served), LitresPerSecond(s.Demand), LitresPerSecond(UtilityStatus.SewageTreated), LitresPerSecond(UtilityStatus.SewageOverflow),
                LitresPerSecond(s.Capacity), s.Ok, s.Consumers, UtilityStatus.SewageBackedUp, UtilityStatus.SewageNoOutlet, s.NotConnected, LitresPerSecond(UtilityStatus.SewageLeaking));
        }

        public static string StormSummary()
        {
            UtilityTotals s = UtilityStatus.Storm;
            return Translations.T("Storm drains: rain {0}; {1} running off, {2} not drained; {3} streets with water on them ({4} closed to cars) and {5} buildings flooded; {6} buildings drained, {7} not connected.",
                UtilityStatus.Weather.RainDeciMmPerHour > 0 ? $"{UtilityStatus.Weather.RainMmPerHour:0.0} mm/h" : "0",
                LitresPerSecond(UtilityStatus.StormRunoff), LitresPerSecond(UtilityStatus.StormBackedUp),
                UtilityStatus.FloodedSegments.Count, UtilityStatus.ClosedSegments, UtilityStatus.FloodedBuildings, s.Ok, s.NotConnected);
        }

        /// <summary>Water standing on a street: "12 cm" or "4.7 in".</summary>
        public static string WaterDepth(int mm) =>
            DisplayUnits.System == UnitSystem.Imperial ? $"{mm / 25.4:0.#} in" : $"{mm / 10.0:0.#} cm";

        public static string Watts(long w) =>
            w >= 1_000_000 ? $"{w / 1_000_000.0:0.0} MW" : w >= 1000 ? $"{w / 1000.0:0} kW" : $"{w} W";

        public static string LitresPerSecond(long mlPerS) =>
            DisplayUnits.System == UnitSystem.Imperial ? $"{mlPerS / 1000.0 * 15.850323:0.#} gpm" : $"{mlPerS / 1000.0:0.#} L/s";
    }
}
