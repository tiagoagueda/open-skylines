using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Utilities;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Utilities;

namespace OpenSquare.UI
{
    /// <summary>
    /// The utility menus on the toolbar, and their map modes (with
    /// groundwater). Each menu button opens the families of its utility, listed
    /// from the catalogue (<see cref="UtilityFamilies"/>, issue #604), so a
    /// package's types appear; the family in hand shows its variants as a row
    /// of named buttons with their price (issue #601), which [ and ] also walk.
    /// </summary>
    public static class UtilityHud
    {
        static UtilityTool s_Tool;
        static int s_Version = -1;
        static readonly List<string> s_ToolIds = new List<string>();
        static readonly List<string> s_OptionIds = new List<string>();

        /// <summary>True when the utility types in play are not those the menus were listed from.</summary>
        public static bool Stale => s_Tool != null && s_Version != UtilityCatalog.Version;

        /// <summary>Lists the menus again from the catalogue in play (<see cref="Stale"/>).</summary>
        public static void Relist() => ListMenus(s_Tool);

        /// <summary>The families' pictograms; a package's own family takes its utility's.</summary>
        static IconKind FamilyIcon(string family, UtilityKind kind) => family switch
        {
            UtilityFamilies.OverheadLines => IconKind.PowerLine,
            UtilityFamilies.Cables or UtilityFamilies.WindArrayCables => IconKind.Cable,
            UtilityFamilies.Transformers or UtilityFamilies.WindSubstations or UtilityFamilies.WindSubstationsMv or UtilityFamilies.GasRegulators => IconKind.Transformer,
            UtilityFamilies.GridConnections or UtilityFamilies.GasConnections or UtilityFamilies.GasLngTerminals or UtilityFamilies.FibreExchanges
                or UtilityFamilies.CopperExchanges => IconKind.Connection,
            UtilityFamilies.PowerPlants => IconKind.Sun,
            UtilityFamilies.PowerStorage => IconKind.Battery,
            UtilityFamilies.WindTurbines => IconKind.Wind,
            UtilityFamilies.WaterSources => IconKind.WaterSource,
            UtilityFamilies.WaterTreatment or UtilityFamilies.SewageTreatment => IconKind.Treatment,
            UtilityFamilies.WaterStorage => IconKind.Tank,
            UtilityFamilies.Pumps or UtilityFamilies.LiftStations or UtilityFamilies.GasWells => IconKind.Pump,
            UtilityFamilies.StormOutlets => IconKind.Outfall,
            UtilityFamilies.CopperCables => IconKind.Phone,
            UtilityFamilies.CoaxCables => IconKind.Television,
            UtilityFamilies.CoaxHeadends => IconKind.SatelliteDish,
            UtilityFamilies.TvTransmitters or UtilityFamilies.MobileMasts => IconKind.RadioTower,
            UtilityFamilies.HeatPlants => IconKind.Factory,
            UtilityFamilies.Demand => IconKind.Home,
            UtilityTool.GalleryFamily => IconKind.Underground,
            _ => KindIcon(kind),
        };

        static IconKind KindIcon(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => IconKind.Water,
            UtilityKind.Sewage => IconKind.Sewage,
            UtilityKind.Storm => IconKind.StormDrain,
            UtilityKind.Gas => IconKind.Gas,
            UtilityKind.Fibre => IconKind.Fibre,
            UtilityKind.Copper => IconKind.Phone,
            UtilityKind.Coax => IconKind.Television,
            UtilityKind.Radio => IconKind.RadioTower,
            UtilityKind.Heating => IconKind.DistrictHeat,
            _ => IconKind.Utilities,
        };

        /// <summary>What a type costs to build, as the catalogue gives it: a facility each (a solar plant's service building; its panels are on top), a line or gallery a kilometre.</summary>
        public static HudPrice PriceOf(string typeId)
        {
            if (UtilityCatalog.Line(typeId) is LineType line) return HudPrice.PerKm(line.CostCentsPerKm);
            if (UtilityCatalog.Facility(typeId) is FacilityType facility) return HudPrice.Each(facility.CostCents);
            Core.Underground.GalleryType gallery = Core.Underground.UtilityGalleries.Type(typeId);
            return gallery == null ? HudPrice.None : HudPrice.PerKm(gallery.CostCentsPerMetre * 1000L);
        }

        static string VariantName(string typeId)
        {
            if (UtilityCatalog.Line(typeId) is LineType line) return UtilityTool.LineName(line);
            if (UtilityCatalog.Facility(typeId) is FacilityType facility) return facility.ShownName;
            Core.Underground.GalleryType gallery = Core.Underground.UtilityGalleries.Type(typeId);
            return gallery == null ? typeId : Translations.T(gallery.Name);
        }

        /// <summary>A variant's name in English, its number filled in: what the tool search also matches.</summary>
        static string EnglishName(string typeId)
        {
            if (UtilityCatalog.Line(typeId) is LineType line) return line.EnglishName;
            return UtilityCatalog.Facility(typeId)?.EnglishName ?? Core.Underground.UtilityGalleries.Type(typeId)?.Name ?? typeId;
        }

        /// <summary>A variant's refusal, asked at most twice a second (the HUD asks every frame).</summary>
        static Func<string> Refusing(Func<Unity.Entities.EntityManager, bool, bool, string> why)
        {
            float next = 0f;
            string last = null;
            return () =>
            {
                if (UnityEngine.Time.unscaledTime < next) return last;
                next = UnityEngine.Time.unscaledTime + 0.5f;
                Unity.Entities.World world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
                last = world == null || !world.IsCreated ? null
                    : why(world.EntityManager, Core.GameSession.IsScenarioEditor, Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid));
                return last;
            };
        }

        static Func<string> RefusalOf(string typeId) => Refusing((em, editor, asState) =>
            UtilityCatalog.Line(typeId) is LineType line ? UtilityEditor.TypeRefusal(em, line, editor, asState)
            : UtilityCatalog.Facility(typeId) is FacilityType facility ? UtilityEditor.TypeRefusal(em, facility, editor, asState)
            : null);

        static void ListMenus(UtilityTool tool)
        {
            foreach (string id in s_ToolIds) HudRegistry.Unregister(id);
            foreach (string id in s_OptionIds) HudRegistry.UnregisterOption(id);
            s_ToolIds.Clear();
            s_OptionIds.Clear();
            s_Tool = tool;
            s_Version = UtilityCatalog.Version;

            void Add(HudTool entry)
            {
                s_ToolIds.Add(entry.Id);
                HudRegistry.Register(entry);
            }

            void Row(string group, string family, IReadOnlyList<HudMenuOption> variants)
            {
                // One variant is no choice: its family button already names it.
                if (variants.Count < 2) return;
                foreach (HudMenuOption option in variants) s_OptionIds.Add(option.Id);
                HudFamilyRow.Register(group, family, () => tool != null && tool.InFamily(family), variants);
            }

            void Family(string family, string id, string group, int order)
            {
                UtilityKind kind = family == UtilityTool.GalleryFamily ? UtilityKind.None : UtilityFamilies.KindOf(family);
                // The game's own names are translated by the HUD; a package's family takes its first type's name, as shown.
                string name = family == UtilityTool.GalleryFamily ? Translations.Mark("Utility gallery")
                    : UtilityFamilies.IsKnown(family) ? UtilityFamilies.NameOf(family)
                    : VariantName(UtilityFamilies.Members(family)[0]);
                // A scenario can lock a utility; its buttons then stay greyed. The stand-ins and galleries are never locked.
                string feature = kind == UtilityKind.None ? string.Empty : UtilityEditor.FeatureOf(kind);
                IconKind icon = FamilyIcon(family, kind);
                Add(new HudTool
                {
                    Id = id, Group = group, Order = order, Name = name, Icon = icon,
                    Key = family == UtilityFamilies.OverheadLines ? "9" : family == UtilityFamilies.Mains ? "0" : null,
                    Feature = feature, Family = family, Price = () => PriceOf(tool.PickedIn(family)),
                    IsActive = () => tool != null && tool.InFamily(family),
                    Toggle = () =>
                    {
                        if (tool.InFamily(family)) tool.Leave();
                        else tool.SelectFamily(family);
                    },
                    Hint = () => tool.Hint(),
                });

                var variants = new List<HudMenuOption>();
                foreach (string variant in UtilityTool.VariantsOf(family))
                {
                    string typeId = variant;
                    variants.Add(new HudMenuOption
                    {
                        // The stand-ins need no permission, like their family; the galleries sit in two menus, so the menu is in the id.
                        Id = (family == UtilityFamilies.Demand ? "utility.demand." : "utility.variant." + group.ToLowerInvariant().Replace(' ', '-') + ".") + typeId,
                        Icon = icon, Feature = feature, Label = () => VariantName(typeId), Name = EnglishName(typeId),
                        Price = () => PriceOf(typeId), Refusal = RefusalOf(typeId),
                        IsSelected = () => tool.InFamily(family) && tool.TypeId == typeId,
                        Select = () => tool.SelectVariant(typeId),
                        // The state's grid is greyed, and still taken up to draw what to ask the state for (#608).
                        AsksState = () => UtilityCatalog.Line(typeId) is LineType line ? UtilityTool.Asks(line)
                            : UtilityTool.Asks(UtilityCatalog.Facility(typeId)),
                    });
                }

                Row(group, family, variants);
            }

            void Modules(string id, string group, int order, string name, UtilityKind kind)
            {
                string family = UtilityTool.ModuleFamily(kind);
                string feature = UtilityEditor.FeatureOf(kind);
                Add(new HudTool
                {
                    Id = id, Group = group, Order = order, Name = name, Icon = IconKind.RoadModule, Feature = feature, Family = family,
                    IsActive = () => tool != null && tool.InFamily(family),
                    Toggle = () =>
                    {
                        if (tool.CurrentMode == UtilityTool.Mode.RoadModule && tool.ModuleKind == kind) tool.Leave();
                        else tool.SelectModuleFamily(kind);
                    },
                    Hint = () => tool.Hint(),
                });

                // No price here: laying under a road is priced by the road's length and the road cost rules.
                var variants = new List<HudMenuOption>();
                foreach (ushort each in UtilityTool.ModuleSizes(kind))
                {
                    ushort size = each;
                    Func<string> label = () => kind == UtilityKind.Power ? UtilityCatalog.Voltage(size)
                        : UtilityTool.LineName(UtilityCatalog.ForModule(kind, size));
                    variants.Add(new HudMenuOption
                    {
                        Id = "utility.size." + id + "." + size, Icon = IconKind.RoadModule, Feature = feature, Label = label,
                        Name = kind == UtilityKind.Power ? UtilityCatalog.Voltage(size) : EnglishName(UtilityCatalog.ForModule(kind, size)?.Id),
                        Refusal = Refusing((em, editor, asState) => UtilityCatalog.ForModule(kind, size) is LineType type
                            ? UtilityEditor.ModuleTypeRefusal(em, type, editor, asState) : null),
                        IsSelected = () => tool.IsModule(kind, size),
                        Select = () => tool.SelectModuleSize(kind, size),
                    });
                }

                Row(group, family, variants);
            }

            string power = Translations.Mark("Electricity"), water = Translations.Mark("Water");
            string sewage = Translations.Mark("Sewage"), storm = Translations.Mark("Storm drains");
            string gas = Translations.Mark("Gas"), telecom = Translations.Mark("Telecommunications"), heating = Translations.Mark("District heating");

            string GroupOf(UtilityKind kind) => kind switch
            {
                UtilityKind.Power => power,
                UtilityKind.Water => water,
                UtilityKind.Sewage => sewage,
                UtilityKind.Storm => storm,
                UtilityKind.Gas => gas,
                UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax or UtilityKind.Radio => telecom,
                UtilityKind.Heating => heating,
                _ => null,
            };

            // Laying under roads sits after the family of lines it goes with.
            void ModulesAfter(string family, string group, int order)
            {
                switch (family)
                {
                    case UtilityFamilies.Cables: Modules("power.road", group, order, Translations.Mark("Power cable under roads"), UtilityKind.Power); break;
                    case UtilityFamilies.Mains: Modules("water.road", group, order, Translations.Mark("Water main under roads"), UtilityKind.Water); break;
                    case UtilityFamilies.Sewers: Modules("sewage.road", group, order, Translations.Mark("Sewer under roads"), UtilityKind.Sewage); break;
                    case UtilityFamilies.StormDrains: Modules("storm.road", group, order, Translations.Mark("Storm drain under roads"), UtilityKind.Storm); break;
                    case UtilityFamilies.GasMains: Modules("gas.road", group, order, Translations.Mark("Gas main under roads"), UtilityKind.Gas); break;
                    case UtilityFamilies.FibreCables: Modules("fibre.road", group, order, Translations.Mark("Fibre ducts under roads"), UtilityKind.Fibre); break;
                    case UtilityFamilies.CopperCables: Modules("copper.road", group, order, Translations.Mark("Telephone cables under roads"), UtilityKind.Copper); break;
                    case UtilityFamilies.CoaxCables: Modules("coax.road", group, order, Translations.Mark("Cable television under roads"), UtilityKind.Coax); break;
                    case UtilityFamilies.HeatPipes: Modules("heat.road", group, order, Translations.Mark("District heating under roads"), UtilityKind.Heating); break;
                }
            }

            foreach ((string group, int order, UtilityKind remove) in new[]
            {
                (power, 30, UtilityKind.Power), (water, 31, UtilityKind.Water), (sewage, 32, UtilityKind.Sewage), (storm, 33, UtilityKind.Storm),
                (gas, 34, UtilityKind.Gas), (telecom, 35, UtilityKind.Fibre), (heating, 36, UtilityKind.Heating),
            })
            {
                foreach (string family in UtilityFamilies.Keys)
                {
                    if (family == UtilityFamilies.Demand || GroupOf(UtilityFamilies.KindOf(family)) != group) continue;
                    // The game's family keys are the buttons' ids (tutorials name them); a package's go under "utility.".
                    Family(family, UtilityFamilies.IsKnown(family) ? family : "utility.family." + family, group, order);
                    ModulesAfter(family, group, order);
                }

                if (group == power) Family(UtilityTool.GalleryFamily, "power.gallery", group, order);
                if (group == water) Family(UtilityTool.GalleryFamily, "water.gallery", group, order);

                // Remove sits in every utility menu, so it is never more than one click away.
                Add(new HudTool
                {
                    Id = "utility.remove." + remove.ToString().ToLowerInvariant(), Group = group, Order = order, Name = "Remove a utility", Icon = IconKind.Remove,
                    Feature = UtilityEditor.FeatureOf(remove),
                    IsActive = () => tool != null && tool.CurrentMode == UtilityTool.Mode.Remove,
                    Toggle = () =>
                    {
                        if (tool.CurrentMode == UtilityTool.Mode.Remove) tool.Leave();
                        else tool.SelectRemove();
                    },
                    Hint = () => tool.Hint(),
                });
            }

            // Each utility is one toolbar button; its tools are in the submenu, 9 and 0 still pick them directly.
            HudRegistry.Register(new HudMenu { Group = power, Name = "Electricity", Icon = IconKind.Utilities });
            HudRegistry.Register(new HudMenu { Group = water, Name = "Water", Icon = IconKind.Water });
            HudRegistry.Register(new HudMenu { Group = sewage, Name = "Sewage", Icon = IconKind.Sewage });
            HudRegistry.Register(new HudMenu { Group = storm, Name = "Storm drains", Icon = IconKind.StormDrain });
            HudRegistry.Register(new HudMenu { Group = gas, Name = "Gas", Icon = IconKind.Gas });
            HudRegistry.Register(new HudMenu { Group = telecom, Name = "Telecommunications", Icon = IconKind.Fibre });
            HudRegistry.Register(new HudMenu { Group = heating, Name = "District heating", Icon = IconKind.DistrictHeat });

            // Until zoning grows buildings, blocks of demand stand in for them.
            if (UtilityFamilies.Members(UtilityFamilies.Demand).Count > 0)
            {
                Family(UtilityFamilies.Demand, UtilityFamilies.Demand, Translations.Mark("Planning"), 20);
            }
        }

        public static void Register(UtilityTool tool)
        {
            if (tool == null)
            {
                return;
            }

            InspectPanel.Register(SolarPlantInspector.Instance);   // a click on a drawn solar plant's site (issue #42)
            InspectPanel.Register(WindFarmInspector.Instance);     // a click on a wind turbine or a farm substation (issue #246)
            ListMenus(tool);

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
            foreach ((string id, string name, IconKind icon, UtilityOverlay overlay) in new[]
            {
                ("gas", "Gas", IconKind.Gas, UtilityOverlay.Gas),
                ("fibre", "Fibre", IconKind.Fibre, UtilityOverlay.Fibre),
                ("telecom", "Internet and television", IconKind.Display, UtilityOverlay.Telecom),
                ("heating", "District heating", IconKind.DistrictHeat, UtilityOverlay.Heating),
            })
            {
                HudRegistry.Register(new HudOverlay
                {
                    Id = id, Name = name, Icon = icon,
                    IsShown = () => UtilityView.Overlay == overlay,
                    Show = shown => UtilityView.Overlay = shown ? overlay : UtilityOverlay.Off,
                });
            }

            PhoneCoverageOverlay.Register(); // mobile coverage and capacity along the streets and tracks (#578)

            HudRegistry.Register(new HudOverlay
            {
                Id = "groundwater", Name = "Groundwater", Icon = IconKind.Groundwater,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Groundwater,
                // The terrain takes the 64 m groundwater layer while shown (UtilityView keeps it current and takes it off after).
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Groundwater : UtilityOverlay.Off,
            });

            // Buildings no electricity, water or sewer has ever reached (the "Buildings never connected" warning points here).
            HudRegistry.Register(new HudOverlay
            {
                Id = "unconnected", Name = "Never connected", Icon = IconKind.Warning,
                IsShown = () => UtilityView.Overlay == UtilityOverlay.Unconnected,
                Show = shown => UtilityView.Overlay = shown ? UtilityOverlay.Unconnected : UtilityOverlay.Off,
            });

            // Each utility map mode has its key: a title and the line on how to improve it (issue #685).
            Key(new MapLegend(IconKind.Utilities, "Electricity", () => Off(UtilityOverlay.Power), lens: "power"), UtilityOverlay.Power);
            Key(new MapLegend(IconKind.Water, "Water", () => Off(UtilityOverlay.Water), lens: "water"), UtilityOverlay.Water);
            Key(new MapLegend(IconKind.Sewage, "Sewage", () => Off(UtilityOverlay.Sewage), lens: "sewage"), UtilityOverlay.Sewage);
            Key(new MapLegend(IconKind.StormDrain, "Storm drains", () => Off(UtilityOverlay.Storm), lens: "storm"), UtilityOverlay.Storm);
            Key(new MapLegend(IconKind.Groundwater, "Groundwater", () => Off(UtilityOverlay.Groundwater), lens: "groundwater"), UtilityOverlay.Groundwater);
            Key(new MapLegend(IconKind.Gas, "Gas", () => Off(UtilityOverlay.Gas), lens: "gas"), UtilityOverlay.Gas);
            Key(new MapLegend(IconKind.Fibre, "Fibre", () => Off(UtilityOverlay.Fibre), lens: "fibre"), UtilityOverlay.Fibre);
            Key(new MapLegend(IconKind.Display, "Internet and television", () => Off(UtilityOverlay.Telecom), lens: "telecom"), UtilityOverlay.Telecom);
            Key(new MapLegend(IconKind.DistrictHeat, "District heating", () => Off(UtilityOverlay.Heating), lens: "heating"), UtilityOverlay.Heating);
            Key(new MapLegend(IconKind.Warning, "Never connected", () => Off(UtilityOverlay.Unconnected), lens: "unconnected"), UtilityOverlay.Unconnected);
        }

        static void Off(UtilityOverlay overlay)
        {
            if (UtilityView.Overlay == overlay) UtilityView.Overlay = UtilityOverlay.Off;
        }

        /// <summary>Puts a utility map mode's key up while the mode is on (it has no rows: the title and the line on how to improve it).</summary>
        static void Key(MapLegend legend, UtilityOverlay overlay)
        {
            legend.Root.SetShown(false);
            HudRegistry.Register(new HudPanel { Id = "utility-key-" + overlay, Root = legend.Root });
            legend.Root.schedule.Execute(() => legend.Root.SetShown(UtilityView.Overlay == overlay)).Every(250);
        }

        /// <summary>Buildings never connected to a network the city has, in a line (<see cref="UnconnectedBuildingSystem"/>).</summary>
        public static string UnconnectedSummary() =>
            Translations.T("Never connected: {0} buildings; {1} to electricity, {2} to water, {3} to the sewers.",
                UnconnectedBuildingSystem.Count, UnconnectedBuildingSystem.NoPower, UnconnectedBuildingSystem.NoWater, UnconnectedBuildingSystem.NoSewer);

        /// <summary>Power totals in a line: what is used, what can be supplied, who is dark.</summary>
        public static string PowerSummary()
        {
            UtilityTotals p = UtilityStatus.Power;
            string line = Translations.T("Electricity: {0} used of {1} available; {2} of {3} buildings powered, {4} tripped, {5} shed, {6} not connected.",
                Watts(p.Served), Watts(p.Capacity), p.Ok, p.Consumers, UtilityStatus.Tripped, UtilityStatus.Shed, p.NotConnected);
            RooftopSolarTotals r = UtilityStatus.Rooftop;
            if (r.Homes > 0)
            {
                // Rooftop solar (issue #36).
                line += "\n" + Translations.T("Rooftop solar: {0} homes in {1} buildings, {2} of panels making {3} now, {4} of it fed back into the grid.",
                    r.Homes, r.Buildings, Watts(r.PeakWatts), Watts(r.OutputWatts), Watts(r.ExportWatts));
            }

            return line;
        }

        /// <summary>What the utilities cost the city a month (<see cref="UtilityCosts"/>), as booked on the budget: at the game's upkeep (<see cref="Difficulty.Upkeep"/>).</summary>
        public static string CostsSummary()
        {
            UtilityMonthlyCosts c = UtilityCostSystem.Last;
            int regionalBp = UtilityRules.Current.RegionalCostShareBp;
            // The city's share of regional bodies' networks (issue #578), when the ruleset gives it one.
            string regional = regionalBp > 0
                ? "\n" + Translations.T("Of that, {0} is the city's {1} share of the regional networks' upkeep and running.",
                    Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.RegionalCents)), Core.Setup.DisplayUnits.Permille(regionalBp / 10))
                : string.Empty;
            return CostsLines(c) + regional;
        }

        static string CostsLines(UtilityMonthlyCosts c)
        {
            return Translations.T("Utilities a month: {0} upkeep, {1} staff, {2} energy, {3} fuel, {4} bought in; {5} in all. The city pays for {6} lines and works; {7} are another level's or a concessionaire's.",
                Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.UpkeepCents)), Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.StaffCents)), Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.EnergyCents)),
                Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.FuelCents)), Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.BoughtCents)), Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.TotalCents)), c.Paid, c.NotPaid) +
                "\n" + Translations.T("Bought in through outside connections: {0} kWh of electricity for {1}, {2} of water for {3}, {4} kWh of gas for {5}.",
                c.PowerBoughtKwh, Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.PowerBoughtCents)), Core.Setup.DisplayUnits.Volume(c.WaterBoughtM3), Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.WaterBoughtCents)),
                c.GasBoughtKwh, Core.Economy.MunicipalBudget.Money(Difficulty.Upkeep(c.GasBoughtCents)));
        }

        public static string GasSummary()
        {
            UtilityTotals g = UtilityStatus.Gas;
            return Translations.T("Gas: {0} burned of {1} available; {2} of {3} buildings supplied, {4} cut, {5} not connected.",
                Watts(g.Served), Watts(g.Capacity), g.Ok, g.Consumers, g.Problems, g.NotConnected);
        }

        public static string HeatSummary()
        {
            UtilityTotals h = UtilityStatus.Heat;
            return Translations.T("District heating: {0} delivered of {1} the plants make; {2} of {3} buildings heated, {4} cut, {5} not connected; {6} buildings cold for want of gas or heat.",
                Watts(h.Served), Watts(h.Capacity), h.Ok, h.Consumers, h.Problems, h.NotConnected, UtilityStatus.HeatCut);
        }

        public static string FibreSummary()
        {
            UtilityTotals f = UtilityStatus.Fibre;
            return Translations.T("Fibre: {0} premises lit of {1} the exchanges serve; {2} of {3} buildings on fibre, {4} over capacity, {5} not connected.",
                f.Served, f.Capacity, f.Ok, f.Consumers, f.Problems, f.NotConnected);
        }

        /// <summary>Telecommunications as a whole: fibre, telephone lines, cable, masts and dishes; speeds against what people expect this year; television.</summary>
        public static string TelecomSummary()
        {
            TelecomTotals t = UtilityStatus.Telecom;
            UtilityTotals c = UtilityStatus.Copper;
            return Translations.T("Telecommunications in {0}: people expect {1}; {2} of {3} buildings fall short. On fibre {4}, on a telephone line {5}, on cable {6}, on a mobile cell {7}, on a satellite dish {8}; average {9}. Telephone lines: {10} pairs in use of {11} the exchanges have, {12} over capacity. Television: {13} analogue, {14} digital, {15} over broadband, {16} on cable, {17} by satellite, {18} without.",
                t.Year, Speed(t.ExpectedKbps), t.Short, t.Buildings, t.OnFibre, t.OnCopper, t.OnCable, t.OnMobile, t.OnSatellite, Speed(t.AverageKbps),
                c.Served, c.Capacity, c.Problems, t.AnalogTv, t.DigitalTv, t.Iptv, t.CableTv, t.SatelliteTv, t.NoTelevision)
                + "\n" + MobileSummary(t);
        }

        /// <summary>Phones in the street at the busy hour, their signal and speed, and the mobile generations switched off (issue #253).</summary>
        static string MobileSummary(TelecomTotals t)
        {
            string line = Translations.T("Mobile phones in the street at the busy hour: {0}, {1} without a signal; average {2} each.",
                t.StreetPhones, t.StreetNoSignal, Speed(t.AverageStreetKbps));
            List<TelecomTechnology> off = Telecom.MobileSwitchedOff(t.Year);
            if (off.Count > 0)
            {
                var names = new List<string>();
                foreach (TelecomTechnology tech in off)
                {
                    names.Add(Translations.T(Telecom.SpecOf(tech).Name));
                }

                line += " " + Translations.T("Switched off: {0}.", string.Join(", ", names));
            }

            return line;
        }

        /// <summary>A data speed: kbit/s, Mbit/s or Gbit/s.</summary>
        public static string Speed(long kbps) =>
            kbps >= 1_000_000 ? Translations.T("{0} Gbit/s", (kbps / 100_000) / 10.0) :
            kbps >= 1_000 ? Translations.T("{0} Mbit/s", kbps / 1_000) :
            Translations.T("{0} kbit/s", kbps);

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
                UtilityStatus.Weather.RainDeciMmPerHour > 0 ? DisplayUnits.RainRate(UtilityStatus.Weather.RainMmPerHour) : "0",
                LitresPerSecond(UtilityStatus.StormRunoff), LitresPerSecond(UtilityStatus.StormBackedUp),
                UtilityStatus.FloodedSegments.Count, UtilityStatus.ClosedSegments, UtilityStatus.FloodedBuildings, s.Ok, s.NotConnected);
        }

        /// <summary>Water standing on a street: "12 cm" or "4.7 in".</summary>
        public static string WaterDepth(int mm) => DisplayUnits.Depth(mm);

        public static string Watts(long w) =>
            w >= 1_000_000 ? $"{w / 1_000_000.0:0.0} MW" : w >= 1000 ? $"{w / 1000.0:0} kW" : $"{w} W";

        public static string LitresPerSecond(long mlPerS) => DisplayUnits.SmallFlow(mlPerS / 1000.0);
    }
}
