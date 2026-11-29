using System.Collections.Generic;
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
                family == UtilityTool.Demand || family == UtilityTool.Galleries ? string.Empty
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
            InspectPanel.Register(SolarPlantInspector.Instance);   // a click on a drawn solar plant's site (issue #42)
            Family("power.wind", power, 30, Translations.Mark("Wind turbine, on land or offshore"), IconKind.Wind, null, UtilityTool.WindTurbines);
            Family("power.wind.cable", power, 30, Translations.Mark("Wind farm array cable, 30 kV"), IconKind.Cable, null, UtilityTool.WindArrayCables);
            Family("power.wind.substation", power, 30, Translations.Mark("Wind farm substation, 30/60 kV"), IconKind.Transformer, null, UtilityTool.WindSubstations);
            Family("power.wind.substation_mv", power, 30, Translations.Mark("Wind farm substation, 30/15 kV"), IconKind.Transformer, null, UtilityTool.WindSubstationsMv);
            InspectPanel.Register(WindFarmInspector.Instance);     // a click on a wind turbine or a farm substation (issue #246)
            Family("power.gallery", power, 30, Translations.Mark("Utility gallery"), IconKind.Underground, null, UtilityTool.Galleries);

            Family("water.main", water, 31, Translations.Mark("Water main"), IconKind.Water, "0", UtilityTool.Mains);
            Modules("water.road", water, 31, Translations.Mark("Water main under roads"), UtilityKind.Water);
            Family("water.source", water, 31, Translations.Mark("Water source"), IconKind.WaterSource, null, UtilityTool.WaterSources);
            Family("water.treatment", water, 31, Translations.Mark("Water treatment works"), IconKind.Treatment, null, UtilityTool.WaterTreatment);
            Family("water.storage", water, 31, Translations.Mark("Reservoir or water tower"), IconKind.Tank, null, UtilityTool.Storage);
            Family("water.pump", water, 31, Translations.Mark("Pumping station"), IconKind.Pump, null, UtilityTool.Pumps);
            Family("water.gallery", water, 31, Translations.Mark("Utility gallery"), IconKind.Underground, null, UtilityTool.Galleries);

            string sewage = Translations.Mark("Sewage"), storm = Translations.Mark("Storm drains");
            Family("sewage.pipe", sewage, 32, Translations.Mark("Sewer"), IconKind.Sewage, null, UtilityTool.Sewers);
            Modules("sewage.road", sewage, 32, Translations.Mark("Sewer under roads"), UtilityKind.Sewage);
            Family("sewage.treatment", sewage, 32, Translations.Mark("Treatment works or interceptor connection"), IconKind.Treatment, null, UtilityTool.Treatment);
            Family("sewage.lift", sewage, 32, Translations.Mark("Sewage lift station"), IconKind.Pump, null, UtilityTool.LiftStations);
            Family("sewage.rising", sewage, 32, Translations.Mark("Rising main from a lift station"), IconKind.Sewage, null, UtilityTool.RisingMains);

            Family("storm.pipe", storm, 33, Translations.Mark("Storm drain"), IconKind.StormDrain, null, UtilityTool.StormDrains);
            Modules("storm.road", storm, 33, Translations.Mark("Storm drain under roads"), UtilityKind.Storm);
            Family("storm.outlet", storm, 33, Translations.Mark("Outfall, retention basin or storm pump"), IconKind.Outfall, null, UtilityTool.StormOutlets);

            string gas = Translations.Mark("Gas"), telecom = Translations.Mark("Telecommunications"), heating = Translations.Mark("District heating");
            Family("gas.main", gas, 34, Translations.Mark("Gas main"), IconKind.Gas, null, UtilityTool.GasMains);
            Modules("gas.road", gas, 34, Translations.Mark("Gas main under roads"), UtilityKind.Gas);
            Family("gas.connection", gas, 34, Translations.Mark("Gas city gate station"), IconKind.Connection, null, UtilityTool.GasConnections);
            Family("gas.regulator", gas, 34, Translations.Mark("Pressure regulating station, from the pipeline to the mains"), IconKind.Transformer, null, UtilityTool.GasRegulators);
            Family("gas.well", gas, 34, Translations.Mark("Natural gas well"), IconKind.Pump, null, UtilityTool.GasWellheads);
            Family("gas.lng", gas, 34, Translations.Mark("LNG regasification terminal, by an LNG jetty"), IconKind.Connection, null, UtilityTool.GasLngTerminals);

            Family("fibre.cable", telecom, 35, Translations.Mark("Fibre cable"), IconKind.Fibre, null, UtilityTool.FibreCables);
            Modules("fibre.road", telecom, 35, Translations.Mark("Fibre ducts under roads"), UtilityKind.Fibre);
            Family("fibre.exchange", telecom, 35, Translations.Mark("Fibre exchange"), IconKind.Connection, null, UtilityTool.FibreExchanges);
            Family("copper.cable", telecom, 35, Translations.Mark("Telephone line"), IconKind.Phone, null, UtilityTool.CopperCables);
            Modules("copper.road", telecom, 35, Translations.Mark("Telephone cables under roads"), UtilityKind.Copper);
            Family("copper.exchange", telecom, 35, Translations.Mark("Telephone exchange"), IconKind.Connection, null, UtilityTool.CopperExchanges);
            Family("coax.cable", telecom, 35, Translations.Mark("Cable television cable"), IconKind.Television, null, UtilityTool.CoaxCables);
            Modules("coax.road", telecom, 35, Translations.Mark("Cable television under roads"), UtilityKind.Coax);
            Family("coax.headend", telecom, 35, Translations.Mark("Cable television headend"), IconKind.SatelliteDish, null, UtilityTool.CoaxHeadends);
            Family("radio.tv", telecom, 35, Translations.Mark("Television transmitter"), IconKind.RadioTower, null, UtilityTool.TvTransmitters);
            Family("radio.mobile", telecom, 35, Translations.Mark("Mobile phone mast or small cell"), IconKind.RadioTower, null, UtilityTool.MobileMasts);

            Family("heat.pipe", heating, 36, Translations.Mark("District heating pipe"), IconKind.DistrictHeat, null, UtilityTool.HeatPipes);
            Modules("heat.road", heating, 36, Translations.Mark("District heating under roads"), UtilityKind.Heating);
            Family("heat.plant", heating, 36, Translations.Mark("District heating plant"), IconKind.Factory, null, UtilityTool.HeatPlants);

            // Remove sits in every utility menu, so it is never more than one click away.
            foreach ((string group, int order, UtilityKind kind) in new[]
            {
                (power, 30, UtilityKind.Power), (water, 31, UtilityKind.Water), (sewage, 32, UtilityKind.Sewage), (storm, 33, UtilityKind.Storm),
                (gas, 34, UtilityKind.Gas), (telecom, 35, UtilityKind.Fibre), (heating, 36, UtilityKind.Heating),
            })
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
            HudRegistry.Register(new HudMenu { Group = gas, Name = "Gas", Icon = IconKind.Gas });
            HudRegistry.Register(new HudMenu { Group = telecom, Name = "Telecommunications", Icon = IconKind.Fibre });
            HudRegistry.Register(new HudMenu { Group = heating, Name = "District heating", Icon = IconKind.DistrictHeat });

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

        /// <summary>What the utilities cost the city a month (<see cref="UtilityCosts"/>), as booked on the budget.</summary>
        public static string CostsSummary()
        {
            UtilityMonthlyCosts c = UtilityCostSystem.Last;
            int regionalBp = UtilityRules.Current.RegionalCostShareBp;
            // The city's share of regional bodies' networks (issue #578), when the ruleset gives it one.
            string regional = regionalBp > 0
                ? "\n" + Translations.T("Of that, {0} is the city's {1} share of the regional networks' upkeep and running.",
                    Core.Economy.MunicipalBudget.Money(c.RegionalCents), Core.Setup.DisplayUnits.Permille(regionalBp / 10))
                : string.Empty;
            return CostsLines(c) + regional;
        }

        static string CostsLines(UtilityMonthlyCosts c)
        {
            return Translations.T("Utilities a month: {0} upkeep, {1} staff, {2} energy, {3} fuel, {4} bought in; {5} in all. The city pays for {6} lines and works; {7} are another level's or a concessionaire's.",
                Core.Economy.MunicipalBudget.Money(c.UpkeepCents), Core.Economy.MunicipalBudget.Money(c.StaffCents), Core.Economy.MunicipalBudget.Money(c.EnergyCents),
                Core.Economy.MunicipalBudget.Money(c.FuelCents), Core.Economy.MunicipalBudget.Money(c.BoughtCents), Core.Economy.MunicipalBudget.Money(c.TotalCents), c.Paid, c.NotPaid) +
                "\n" + Translations.T("Bought in through outside connections: {0} kWh of electricity for {1}, {2} m³ of water for {3}, {4} kWh of gas for {5}.",
                c.PowerBoughtKwh, Core.Economy.MunicipalBudget.Money(c.PowerBoughtCents), c.WaterBoughtM3, Core.Economy.MunicipalBudget.Money(c.WaterBoughtCents),
                c.GasBoughtKwh, Core.Economy.MunicipalBudget.Money(c.GasBoughtCents));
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
