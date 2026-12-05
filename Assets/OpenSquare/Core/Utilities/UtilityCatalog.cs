using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Utilities
{
    /// <summary>
    /// The layers a utility is split into, each with its own owner (see
    /// <see cref="UtilityRules"/>). Part of the save format.
    /// </summary>
    public enum UtilityLayer : byte
    {
        PowerGeneration,
        /// <summary>The national high-voltage grid (150 kV and up in Portugal).</summary>
        PowerTransmission,
        /// <summary>High-voltage distribution (60 kV in Portugal) and HV/MV substations.</summary>
        PowerHighVoltage,
        /// <summary>Medium-voltage distribution (10, 15, 30 kV).</summary>
        PowerMediumVoltage,
        /// <summary>Low-voltage distribution (400 V) to buildings, with the MV/LV transformers that feed it (public "postos de transformação" belong to the low-voltage concession in Portugal).</summary>
        PowerLowVoltage,
        /// <summary>Taking raw water from rivers, the ground or the sea, and treating it.</summary>
        WaterSources,
        /// <summary>Bulk supply: trunk mains of 400 mm and up ("alta" in Portugal).</summary>
        WaterBulk,
        /// <summary>Street mains to buildings, with their service reservoirs, towers and booster pumps ("baixa" in Portugal).</summary>
        WaterDistribution,
        /// <summary>Sewers from buildings to the treatment works, with their lift stations ("saneamento em baixa").</summary>
        SewageCollection,
        /// <summary>Interceptors and wastewater treatment works ("saneamento em alta" in Portugal).</summary>
        SewageTreatment,
        /// <summary>Storm drains, gullies, outfalls and retention basins ("águas pluviais").</summary>
        StormDrainage,
        /// <summary>The national high-pressure gas grid and the city gate stations where it reaches the map.</summary>
        GasTransmission,
        /// <summary>Gas mains in the streets to buildings.</summary>
        GasDistribution,
        /// <summary>The national telecom backbone and the fibre and telephone exchanges where it reaches the map.</summary>
        TelecomBackbone,
        /// <summary>Fibre and telephone cables in the streets to buildings.</summary>
        TelecomAccess,
        /// <summary>District heating plants.</summary>
        HeatingProduction,
        /// <summary>District heating pipes, flow and return, to buildings.</summary>
        HeatingDistribution,
        /// <summary>Television transmitters and mobile phone masts: the operators' and broadcasters' (telecommunications over the air).</summary>
        TelecomRadio,
    }

    /// <summary>What a placed utility facility does in the network.</summary>
    public enum FacilityRole : byte
    {
        /// <summary>Where a national or regional network reaches the map.</summary>
        OutsideConnection,
        /// <summary>A power plant or a water source with its treatment.</summary>
        Producer,
        /// <summary>Joins two voltage levels; for gas, a pressure regulating station joining the pipeline to the mains (<see cref="GasPressure"/>).</summary>
        Transformer,
        /// <summary>A water tank or service reservoir.</summary>
        Reservoir,
        /// <summary>A booster pumping station.</summary>
        Pump,
        /// <summary>A stand-in for buildings until zoning arrives: a block of homes or jobs.</summary>
        Consumer,
        /// <summary>Wastewater treatment works: treats what reaches it up to its capacity and spills the rest untreated.</summary>
        Treatment,
        /// <summary>Where a drain empties into a river, lake or the sea.</summary>
        Outfall,
        /// <summary>A stormwater retention basin: holds what the drains cannot carry away and lets it out slowly.</summary>
        Basin,
        /// <summary>A television transmitter or mobile phone mast: serves what is in its range over the air (see <see cref="Telecom"/>).</summary>
        Transmitter,
        /// <summary>
        /// Drinking water treatment works: raw water from intakes comes in at
        /// its inlet, treated water leaves its outlet, pumped into the network
        /// at its head, up to its capacity (see <see cref="UtilityGraph.AddTreatment"/>).
        /// </summary>
        WaterTreatment,
    }

    /// <summary>How a producer's output varies.</summary>
    public enum OutputProfile : byte
    {
        Constant,
        /// <summary>Follows the sun (see the sun and cloud).</summary>
        Solar,
        /// <summary>Follows the river's seasonal flow.</summary>
        RiverFlow,
        /// <summary>A lake's level: it stores the winter's water, so it swings far less than a river (see <see cref="UtilityCatalog.SeasonalPermille"/>).</summary>
        LakeLevel,
        /// <summary>A wind turbine: follows the wind at its hub, its site's exposure and the wakes of the turbines upwind (see <see cref="WindFarms"/>, issue #43).</summary>
        Wind,
        /// <summary>A fuel-burning plant the grid dispatches: merit order, ramp rates and fuel (see <see cref="PowerPlants"/>, issue #247).</summary>
        Dispatched,
        /// <summary>Large hydro at a dam: dispatched like a fuel-burning plant, within the water its reservoir gives (<see cref="PowerPlants.ReservoirWater"/>).</summary>
        Reservoir,
        /// <summary>A battery or pumped-storage plant: charges from cheap surplus, gives it back when power is dear or short (see <see cref="PowerStorage"/>, issue #248).</summary>
        Storage,
    }

    /// <summary>Where a facility may stand.</summary>
    public enum SiteRequirement : byte
    {
        Anywhere,
        /// <summary>Within reach of a river, lake or reservoir.</summary>
        FreshWater,
        /// <summary>Within reach of the sea.</summary>
        Sea,
        /// <summary>Within reach of a river, lake or the sea (treated effluent and outfalls).</summary>
        AnyWater,
        /// <summary>Within reach of a river (fresh water on a river's course).</summary>
        River,
        /// <summary>Within reach of a lake or reservoir (fresh, still water away from any river's course).</summary>
        Lake,
        /// <summary>Standing in the sea itself, on the sea bed no deeper than <see cref="FacilityType.MaxWaterDepthM"/> (offshore wind turbines).</summary>
        OpenSea,
        /// <summary>At a dam's reservoir: by its wall or on ground the reservoir covers when full (issue #397, <see cref="ReservoirIntakes"/>).</summary>
        Reservoir,
    }

    /// <summary>A kind of power line, cable or water pipe the player can lay.</summary>
    public sealed class LineType
    {
        public string Id;
        /// <summary>English, translated when shown; may hold {0} for <see cref="NameArgument"/>.</summary>
        public string Name;

        /// <summary>The number in the name (a pipe's diameter), or 0.</summary>
        public int NameArgument;

        /// <summary><see cref="NameArgument"/> is a size in millimetres, written in the player's units (#776); a package's own name writes its own.</summary>
        public bool NameInMillimetres;

        /// <summary>The name in the player's language, its number filled in.</summary>
        public string ShownName => NameArgument == 0 ? Translations.T(Name)
            : NameInMillimetres ? Translations.T(Name, Setup.DisplayUnits.Millimetres(NameArgument))
            : Translations.T(Name, NameArgument);

        /// <summary>The same in English, in metric units (the tool search also matches it).</summary>
        public string EnglishName => NameArgument == 0 ? Name
            : string.Format(Name, NameInMillimetres ? Setup.DisplayUnits.Millimetres(NameArgument, Setup.UnitSystem.Metric) : NameArgument.ToString());

        /// <summary>The name as a text a proposal keeps and saves, its size written in the reader's units.</summary>
        public Politics.LocalText TitleText => NameArgument == 0 ? new Politics.LocalText(Name ?? Id) // i18n-ignore
            : new Politics.LocalText(Name, NameInMillimetres ? (object)Politics.LocalText.Millimetres(NameArgument) : NameArgument); // i18n-ignore

        public UtilityKind Kind;
        public UtilityLayer Layer;

        /// <summary>Power: voltage in units of 100 V. Pipes and drains: inner diameter in millimetres. Same meaning as <see cref="UndergroundModule.Rating"/>.</summary>
        public ushort Rating;

        /// <summary>Watts, or millilitres per second. Sewers and storm drains: flowing full on a 1 % fall (see <see cref="UtilityCatalog.GravityCapacityMlPerS"/>).</summary>
        public long Capacity;

        /// <summary>
        /// Water: head lost per km at full capacity, in millimetres. Power:
        /// share of the power lost per km at full capacity, parts per million,
        /// by voltage (<see cref="Transmission.LossPpmPerKm"/>, issue #249).
        /// </summary>
        public long LossMmPerKmAtCapacity;

        public bool Overhead;

        /// <summary>Building cost per kilometre, in euro cents.</summary>
        public long CostCentsPerKm;

        /// <summary>Whether buildings may connect straight to it (not to trunk mains, interceptors or culverts).</summary>
        public bool ServiceConnections = true;

        /// <summary>Sewage: a rising main, a pressure pipe fed by a lift station, rather than a gravity sewer.</summary>
        public bool RisingMain;

        /// <summary>Telecom: the technology it needs; it can be built only while that is in service (see <see cref="TelecomEras"/>). None for any year.</summary>
        public TelecomTechnology Technology;

        /// <summary>The menu family it is a variant of (<see cref="UtilityFamilies"/>); null: from what it is. "retired": no menu offers it.</summary>
        public string Family;

        /// <summary>Its place among its family's variants, lowest first; equal ones keep the catalogue's order.</summary>
        public int Order = UtilityFamilies.DefaultOrder;
    }

    /// <summary>The figures a facility's name writes (<see cref="FacilityType.Figures"/>).</summary>
    public enum NameFigures : byte
    {
        None,
        /// <summary>{0}: its flow, from <see cref="FacilityType.Capacity"/> in millilitres a second.</summary>
        Flow,
        /// <summary>{0}: its flow; {1}: its head.</summary>
        FlowAndHead,
        /// <summary>{0}: what it holds.</summary>
        Storage,
    }

    /// <summary>A kind of utility facility the player or the map places.</summary>
    public sealed class FacilityType
    {
        public string Id;

        /// <summary>English, translated when shown; may hold {0} and {1} for the figures <see cref="Figures"/> names.</summary>
        public string Name;

        /// <summary>Which of the facility's own figures its name writes, in the player's units (#776).</summary>
        public NameFigures Figures;

        object[] FigureTexts(Setup.UnitSystem? system) => Figures switch
        {
            NameFigures.Flow => new object[] { Setup.DisplayUnits.SmallFlow(Capacity / 1000.0, "#,0", system) },
            NameFigures.FlowAndHead => new object[]
            {
                Setup.DisplayUnits.SmallFlow(Capacity / 1000.0, "#,0", system), Setup.DisplayUnits.Height(HeadAboveGroundMm / 1000.0, system),
            },
            NameFigures.Storage => new object[] { Setup.DisplayUnits.Volume(StorageLitres / 1000.0, system) },
            _ => null,
        };

        /// <summary>The name in the player's language, its figures filled in.</summary>
        public string ShownName => FigureTexts(null) is object[] values ? Translations.T(Name, values) : Translations.T(Name);

        /// <summary>The same in English, in metric units (the tool search also matches it).</summary>
        public string EnglishName => FigureTexts(Setup.UnitSystem.Metric) is object[] values ? string.Format(Name, values) : Name;

        /// <summary>The name as a text a proposal keeps and saves, its figures written in the reader's units.</summary>
        public Politics.LocalText TitleText
        {
            get
            {
                object[] figures = Figures switch
                {
                    NameFigures.Flow => new object[] { Politics.LocalText.SmallFlow(Capacity / 1000.0) },
                    NameFigures.FlowAndHead => new object[] { Politics.LocalText.SmallFlow(Capacity / 1000.0), Politics.LocalText.Height(HeadAboveGroundMm / 1000.0) },
                    NameFigures.Storage => new object[] { Politics.LocalText.Volume(StorageLitres / 1000.0) },
                    _ => new object[0],
                };
                return new Politics.LocalText(Name ?? Id, figures); // i18n-ignore
            }
        }

        public UtilityKind Kind;
        public UtilityLayer Layer;
        public FacilityRole Role;

        /// <summary>Power: voltage of the side lines connect to (for a transformer, the high side), units of 100 V.</summary>
        public ushort Rating;

        /// <summary>Transformer: voltage of the low side, units of 100 V.</summary>
        public ushort LowRating;

        /// <summary>Watts, or millilitres per second: output, throughput or rating.</summary>
        public long Capacity;

        public OutputProfile Output;

        /// <summary>Water: head at the outlet above the facility's ground, millimetres (pumps, plants, tanks).</summary>
        public long HeadAboveGroundMm;

        /// <summary>Reservoir: volume held, litres.</summary>
        public long StorageLitres;

        /// <summary>Electricity used per cubic metre of water handled, in watt-hours (pumping, treatment, desalination).</summary>
        public long WhPerM3;

        /// <summary>Electricity drawn all the time, watts (telecom exchanges, transmitters and masts): without it the site is down.</summary>
        public long PowerWatts;

        public SiteRequirement Site;

        /// <summary>
        /// Water producers: gives raw water, not fit to drink. It must pass
        /// through a <see cref="FacilityRole.WaterTreatment"/> works first;
        /// buildings on pipes it reaches without one get none (see <see cref="WaterService.Untreated"/>).
        /// </summary>
        public bool RawWater;

        /// <summary>Wells: depth of the borehole, metres. Their output follows the groundwater (see <see cref="GroundwaterField"/>).</summary>
        public int WellDepthM;

        /// <summary>Wells: boreholes in the field; the geology's yield is per borehole.</summary>
        public int Boreholes = 1;

        /// <summary>Basins: how fast the basin empties while it holds water, millilitres per second.</summary>
        public long DrainMlPerS;

        /// <summary>
        /// Thermal power plants: heat a heat exchanger nearby can recover for
        /// each watt generated, thousandths (0: none). See <see cref="WasteHeat"/> (issue #250).
        /// </summary>
        public int WasteHeatPermille;

        /// <summary>
        /// District heating: a heat exchanger that feeds the network with the
        /// waste heat of the plants and industry around it, not with fuel of its own (<see cref="WasteHeat"/>).
        /// </summary>
        public bool HeatRecovery;

        /// <summary>Side of the square footprint, metres.</summary>
        public float Size;

        public long CostCents;

        /// <summary>Consumer stand-in: what it represents.</summary>
        public ConsumerCategory Category;
        public int Units;
        public int Floors;

        /// <summary>Telecom: what it needs to be in service to be built; any one of them will do (empty for any year).</summary>
        public TelecomTechnology[] Technologies = Array.Empty<TelecomTechnology>();

        /// <summary>Transmitter: broadcasts television rather than serving mobile phones.</summary>
        public bool Television;

        /// <summary>Transmitter: a small cell (4G and 5G only, a few hundred metres) rather than a macro mast.</summary>
        public bool SmallCell;

        /// <summary>
        /// Solar power plant built by drawing its site (issue #42, <see cref="SolarFarm"/>):
        /// this is its service building with the transformer; its panels and
        /// output come from the drawn site's layout, not <see cref="Capacity"/>.
        /// </summary>
        public bool SolarSite;

        /// <summary>Wind turbines: height of the hub above its foundation (the ground, or the sea's surface offshore), metres.</summary>
        public float HubHeightM;

        /// <summary>Wind turbines: diameter of the rotor, metres; sets the spacing and the wakes (see <see cref="WindFarms"/>).</summary>
        public float RotorDiameterM;

        /// <summary>Offshore wind turbines: deepest water its foundation stands in, metres.</summary>
        public float MaxWaterDepthM;

        /// <summary>Dispatched power plants (issue #247, <see cref="PowerPlants"/>): what it burns or runs on.</summary>
        public PlantFuel Fuel;

        /// <summary>Dispatched power plants: electricity out for fuel in, thousandths.</summary>
        public int EfficiencyPermille;

        /// <summary>Dispatched power plants: least stable output, thousandths of its rating; a cold plant comes on at this at once.</summary>
        public int MinLoadPermille;

        /// <summary>Dispatched power plants: how fast it can raise its output, thousandths of its rating a minute.</summary>
        public int RampPermillePerMinute;

        /// <summary>Power storage (issue #248, <see cref="PowerStorage"/>): energy it holds when full, watt-hours (what it can give back). <see cref="Capacity"/> is its power rating, charging or discharging.</summary>
        public long EnergyWh;

        /// <summary>Power storage: energy given back for energy taken in, thousandths (the losses of a full cycle).</summary>
        public int RoundTripPermille;

        /// <summary>
        /// The asset drawn for it (<c>package/asset</c>), from package data (issue #78); null for the
        /// base game's, whose models are found by id in core.europe-utilities (see <c>UtilityView.ModelOf</c>).
        /// </summary>
        public string Model;

        /// <summary>What it needs around it to work (issue #609, <see cref="UtilityNeeds"/>): the content's <c>needs</c> table.</summary>
        public UtilityNeed[] Needs = Array.Empty<UtilityNeed>();

        /// <summary>The menu family it is a variant of (<see cref="UtilityFamilies"/>); null: from what it is. "retired": no menu offers it.</summary>
        public string Family;

        /// <summary>Its place among its family's variants, lowest first; equal ones keep the catalogue's order.</summary>
        public int Order = UtilityFamilies.DefaultOrder;
    }

    /// <summary>
    /// The line and facility types in play. They are package data (issue #78):
    /// <c>GameContent</c> reads every package's <c>utilities</c> files
    /// (<see cref="UtilityContentReader"/>; the base game's in
    /// <c>core.utilities</c>) and hands them to <see cref="Use"/>, so mods add
    /// types and retune the base ones. Until a game starts, and in tests, the
    /// built-in table below is in use: the base game's types at real sizes and
    /// ratings, typical of Portuguese and European practice. It is a copy of
    /// <c>core.utilities</c>, kept so code runs without packages;
    /// <c>UtilityContentTests</c> fails when the two differ, so change both.
    /// </summary>
    public static class UtilityCatalog
    {
        /// <summary>Design velocity for sizing water pipes, metres per second.</summary>
        public const double PipeDesignVelocity = 1.5;

        /// <summary>Hazen-Williams roughness coefficient for ductile iron or PE pipe.</summary>
        public const double HazenWilliamsC = 130;

        /// <summary>Manning roughness of concrete or PVC sewers.</summary>
        public const double ManningN = 0.013;

        /// <summary>Fall at which a gravity line's <see cref="LineType.Capacity"/> is given, parts per million (1 %).</summary>
        public const long ReferenceSlopePpm = 10_000;

        /// <summary>Usual sizes of sewers and storm drains under roads, millimetres.</summary>
        public static readonly ushort[] SewerSizes = { 200, 300, 400, 600, 800, 1000 };
        public static readonly ushort[] StormSizes = { 300, 400, 600, 800, 1000, 1500 };

        /// <summary>Sizes of sewage rising mains, millimetres.</summary>
        public static readonly ushort[] RisingMainSizes = { 150, 250, 400 };

        /// <summary>The usual sizes of each kind laid under roads, a rating for power and a diameter in mm for pipes, the usual one first (a copy of <c>module_sizes</c> in <c>core.utilities</c>).</summary>
        public static readonly IReadOnlyDictionary<UtilityKind, ushort[]> BuiltInModuleSizes = new Dictionary<UtilityKind, ushort[]>
        {
            { UtilityKind.Power, new ushort[] { 4, 150 } },
            { UtilityKind.Water, new ushort[] { 100, 150, 200, 300 } },
            { UtilityKind.Gas, new ushort[] { 110, 63, 200 } },
            { UtilityKind.Fibre, new ushort[] { 1, 288 } },
            { UtilityKind.Copper, new ushort[] { 100, 600 } },
            { UtilityKind.Coax, new ushort[] { 500, 5_000 } },
            { UtilityKind.Heating, new ushort[] { 200, 100 } },
            { UtilityKind.Sewage, new ushort[] { 300, 200, 400, 600 } },
            { UtilityKind.Storm, new ushort[] { 400, 300, 600, 800 } },
        };

        static Dictionary<UtilityKind, ushort[]> s_ModuleSizes;

        /// <summary>
        /// The sizes a utility can be laid under roads in, first the usual one:
        /// what packages give for the kind (<c>module_sizes</c>), else the
        /// built-in sizes; the water sizes for a kind with none.
        /// </summary>
        public static ushort[] ModuleSizes(UtilityKind kind)
        {
            if (s_ModuleSizes != null && s_ModuleSizes.TryGetValue(kind, out ushort[] given) && given.Length > 0) return given;
            return BuiltInModuleSizes.TryGetValue(kind, out ushort[] sizes) ? sizes : BuiltInModuleSizes[UtilityKind.Water];
        }

        /// <summary>The line types in play, in catalogue order (what the tools offer).</summary>
        public static IReadOnlyList<LineType> Lines => s_Lines;

        /// <summary>The facility types in play, in catalogue order.</summary>
        public static IReadOnlyList<FacilityType> Facilities => s_Facilities;

        /// <summary>The base game's types as built into the code (a copy of <c>core.utilities</c>).</summary>
        public static readonly IReadOnlyList<LineType> BuiltInLines;
        public static readonly IReadOnlyList<FacilityType> BuiltInFacilities;

        /// <summary>Whether the types in play came from packages rather than the built-in table.</summary>
        public static bool FromPackages { get; private set; }

        /// <summary>Goes up each time the types in play change, for caches built from them.</summary>
        public static int Version { get; private set; }

        static IReadOnlyList<LineType> s_Lines;
        static IReadOnlyList<FacilityType> s_Facilities;

        /// <summary>
        /// Puts the types packages define in play (GameContent, when a game
        /// starts). With none at all (no package has a <c>utilities</c> file,
        /// or every one failed) the built-in table stays, so a game always has
        /// utilities.
        /// </summary>
        public static void Use(UtilityTypeSet set)
        {
            s_ModuleSizes = set == null ? null : set.ModuleSizes.ToDictionary(e => e.Key, e => e.Value.ToArray());
            Core.Underground.UtilityGalleries.Use(set?.Galleries);
            if (set == null || set.IsEmpty)
            {
                UseBuiltIn();
                return;
            }

            s_Lines = set.Lines.ToArray();
            s_Facilities = set.Facilities.ToArray();
            FromPackages = true;
            Version++;
        }

        /// <summary>Back to the built-in table.</summary>
        public static void UseBuiltIn()
        {
            s_ModuleSizes = null;
            Core.Underground.UtilityGalleries.UseBuiltIn();
            s_Lines = BuiltInLines;
            s_Facilities = BuiltInFacilities;
            FromPackages = false;
            Version++;
        }

        static UtilityCatalog()
        {
            var lines = new List<LineType>
            {
                Power("power.lv_cable", Translations.Mark("Low-voltage cable, 400 V"), UtilityLayer.PowerLowVoltage, 4, 200_000, false, 6_000_000),
                Power("power.lv_overhead", Translations.Mark("Low-voltage overhead line, 400 V"), UtilityLayer.PowerLowVoltage, 4, 120_000, true, 2_500_000),
                Power("power.mv_cable", Translations.Mark("Medium-voltage cable, 15 kV"), UtilityLayer.PowerMediumVoltage, 150, 7_000_000, false, 15_000_000),
                Power("power.mv_overhead", Translations.Mark("Medium-voltage overhead line, 15 kV"), UtilityLayer.PowerMediumVoltage, 150, 8_000_000, true, 4_500_000),
                Power("power.hv_overhead", Translations.Mark("High-voltage overhead line, 60 kV"), UtilityLayer.PowerHighVoltage, 600, 60_000_000, true, 20_000_000),
                Power("power.hv_cable", Translations.Mark("High-voltage cable, 60 kV"), UtilityLayer.PowerHighVoltage, 600, 50_000_000, false, 90_000_000),
                // The national grid (issue #249): 150, 220 and 400 kV, the state's in every shipped ruleset. Single circuits on
                // lattice pylons (cables at 150 and 220 kV, under towns); nothing taps them on the way, only substations.
                VhvLine("power.vhv_150_overhead", Translations.Mark("Transmission line, 150 kV"), Transmission.Kv150, 200_000_000, true, 35_000_000),
                VhvLine("power.vhv_150_cable", Translations.Mark("Transmission cable, 150 kV"), Transmission.Kv150, 180_000_000, false, 200_000_000),
                VhvLine("power.vhv_220_overhead", Translations.Mark("Transmission line, 220 kV"), Transmission.Kv220, 400_000_000, true, 45_000_000),
                VhvLine("power.vhv_220_cable", Translations.Mark("Transmission cable, 220 kV"), Transmission.Kv220, 350_000_000, false, 300_000_000),
                VhvLine("power.vhv_400_overhead", Translations.Mark("Transmission line, 400 kV"), Transmission.Kv400, 1_500_000_000, true, 80_000_000),
                // A wind farm's array cable (issue #43): buried on land, laid on the sea bed offshore, joining the turbines to the farm's substation only.
                WindArray(),
            };

            foreach (int mm in new[] { 100, 150, 200, 300 })
            {
                lines.Add(Pipe(mm, UtilityLayer.WaterDistribution, true));
            }

            foreach (int mm in new[] { 400, 600, 800 })
            {
                lines.Add(Pipe(mm, UtilityLayer.WaterBulk, false));
            }

            foreach (ushort mm in SewerSizes)
            {
                lines.Add(Gravity(UtilityKind.Sewage, mm, mm <= 600 ? UtilityLayer.SewageCollection : UtilityLayer.SewageTreatment, mm <= 300));
            }

            foreach (ushort mm in RisingMainSizes)
            {
                lines.Add(RisingMain(mm));
            }

            foreach (ushort mm in StormSizes)
            {
                lines.Add(Gravity(UtilityKind.Storm, mm, UtilityLayer.StormDrainage, mm <= 600));
            }

            // Gas: polyethylene mains at 4 bar in the streets, steel at 20 bar from the city gate.
            // Capacity is the heat they carry, watts (natural gas at about 10.5 kWh/m³, 10 m/s).
            lines.Add(Flow(UtilityKind.Gas, "gas.pipe_63", Translations.Mark("Gas main, {0}"), 63, UtilityLayer.GasDistribution, 4_000_000, 9_000_000, true));
            lines.Add(Flow(UtilityKind.Gas, "gas.pipe_110", Translations.Mark("Gas main, {0}"), 110, UtilityLayer.GasDistribution, 12_000_000, 14_000_000, true));
            lines.Add(Flow(UtilityKind.Gas, "gas.pipe_200", Translations.Mark("Gas main, {0}"), 200, UtilityLayer.GasDistribution, 40_000_000, 25_000_000, true));
            lines.Add(Flow(UtilityKind.Gas, "gas.steel_300", Translations.Mark("High-pressure gas pipeline, {0}"), 300, UtilityLayer.GasTransmission, 400_000_000, 90_000_000, false));

            // Fibre: cables of 96 and 288 fibres in ducts; on a 1:32 split each fibre serves 32 premises.
            lines.Add(Flow(UtilityKind.Fibre, "fibre.cable_96", Translations.Mark("Fibre cable, {0} fibres"), 96, UtilityLayer.TelecomAccess, 96 * 32, 3_000_000, true, TelecomTechnology.Fibre));
            lines.Add(Flow(UtilityKind.Fibre, "fibre.cable_288", Translations.Mark("Fibre cable, {0} fibres"), 288, UtilityLayer.TelecomAccess, 288 * 32, 4_500_000, true, TelecomTechnology.Fibre));

            // Copper: telephone cables of 100 and 600 pairs in ducts, and 20 pairs on poles; one pair per premises.
            lines.Add(Flow(UtilityKind.Copper, "copper.cable_100", Translations.Mark("Telephone cable, {0} pairs"), 100, UtilityLayer.TelecomAccess, 100, 2_000_000, true, TelecomTechnology.Telephone));
            lines.Add(Flow(UtilityKind.Copper, "copper.cable_600", Translations.Mark("Telephone cable, {0} pairs"), 600, UtilityLayer.TelecomAccess, 600, 3_500_000, true, TelecomTechnology.Telephone));
            LineType poles = Flow(UtilityKind.Copper, "copper.overhead_20", Translations.Mark("Overhead telephone line, {0} pairs"), 20, UtilityLayer.TelecomAccess, 20, 800_000, true, TelecomTechnology.Telephone);
            poles.Overhead = true;
            lines.Add(poles);

            // Cable television: a coaxial trunk from the headend and the distribution cable in the streets, a tap per premises.
            lines.Add(Flow(UtilityKind.Coax, "coax.cable", Translations.Mark("Cable television cable, {0} taps"), 500, UtilityLayer.TelecomAccess, 500, 2_500_000, true, TelecomTechnology.CableTv));
            lines.Add(Flow(UtilityKind.Coax, "coax.trunk", Translations.Mark("Cable television trunk, {0} taps"), 5_000, UtilityLayer.TelecomAccess, 5_000, 4_000_000, true, TelecomTechnology.CableTv));

            // District heating: pre-insulated flow and return pairs, 40 K apart, 1.5 m/s; capacity in watts of heat.
            lines.Add(Flow(UtilityKind.Heating, "heat.pipe_100", Translations.Mark("District heating pipe, {0}"), 100, UtilityLayer.HeatingDistribution, 2_000_000, 120_000_000, true));
            lines.Add(Flow(UtilityKind.Heating, "heat.pipe_200", Translations.Mark("District heating pipe, {0}"), 200, UtilityLayer.HeatingDistribution, 8_000_000, 180_000_000, true));
            lines.Add(Flow(UtilityKind.Heating, "heat.pipe_300", Translations.Mark("District heating pipe, {0}"), 300, UtilityLayer.HeatingDistribution, 17_000_000, 260_000_000, false));
            lines.Add(Flow(UtilityKind.Heating, "heat.pipe_400", Translations.Mark("District heating pipe, {0}"), 400, UtilityLayer.HeatingDistribution, 31_000_000, 340_000_000, false));

            BuiltInLines = lines;

            BuiltInFacilities = new List<FacilityType>
            {
                new FacilityType { Id = "power.grid_hv", Name = Translations.Mark("National grid connection, 60 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.OutsideConnection, Rating = 600, Capacity = 60_000_000, Size = 60 },
                // Where the national grid's 150, 220 and 400 kV lines reach the map (issue #249): requested by the player like the
                // 60 kV one; the state's substations (below) step them down to 60 kV.
                new FacilityType { Id = "power.grid_150", Name = Translations.Mark("National grid connection, 150 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.OutsideConnection, Rating = Transmission.Kv150, Capacity = 200_000_000, Size = 70 },
                new FacilityType { Id = "power.grid_220", Name = Translations.Mark("National grid connection, 220 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.OutsideConnection, Rating = Transmission.Kv220, Capacity = 400_000_000, Size = 90 },
                new FacilityType { Id = "power.grid_400", Name = Translations.Mark("National grid connection, 400 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.OutsideConnection, Rating = Transmission.Kv400, Capacity = 1_500_000_000, Size = 120 },
                new FacilityType { Id = "power.substation_150", Name = Translations.Mark("Substation, 150/60 kV, 2 × 63 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.Transformer, Rating = Transmission.Kv150, LowRating = 600, Capacity = 126_000_000, Size = 70, CostCents = 900_000_000 },
                new FacilityType { Id = "power.substation_220", Name = Translations.Mark("Substation, 220/60 kV, 2 × 126 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.Transformer, Rating = Transmission.Kv220, LowRating = 600, Capacity = 252_000_000, Size = 90, CostCents = 1_400_000_000 },
                new FacilityType { Id = "power.substation_400", Name = Translations.Mark("Substation, 400/60 kV, 2 × 170 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.Transformer, Rating = Transmission.Kv400, LowRating = 600, Capacity = 340_000_000, Size = 110, CostCents = 2_500_000_000 },
                new FacilityType { Id = "power.substation_400_220", Name = Translations.Mark("Autotransformer substation, 400/220 kV, 450 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.Transformer, Rating = Transmission.Kv400, LowRating = Transmission.Kv220, Capacity = 450_000_000, Size = 120, CostCents = 3_000_000_000 },
                new FacilityType { Id = "power.substation_400_150", Name = Translations.Mark("Autotransformer substation, 400/150 kV, 450 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerTransmission,
                    Role = FacilityRole.Transformer, Rating = Transmission.Kv400, LowRating = Transmission.Kv150, Capacity = 450_000_000, Size = 120, CostCents = 2_800_000_000 },
                new FacilityType { Id = "power.grid_mv", Name = Translations.Mark("Distribution feeder connection, 15 kV"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerMediumVoltage,
                    Role = FacilityRole.OutsideConnection, Rating = 150, Capacity = 10_000_000, Size = 12 },
                new FacilityType { Id = "power.substation", Name = Translations.Mark("Substation, 60/15 kV, 2 × 20 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerHighVoltage,
                    Role = FacilityRole.Transformer, Rating = 600, LowRating = 150, Capacity = 40_000_000, Size = 50, CostCents = 400_000_000 },
                new FacilityType { Id = "power.transformer", Name = Translations.Mark("Transformer kiosk, 15 kV/400 V, 630 kVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerLowVoltage,
                    Role = FacilityRole.Transformer, Rating = 150, LowRating = 4, Capacity = 630_000, Size = 4, CostCents = 3_500_000 },
                // Smaller works drawn as the starter pack's models (#436): a single-transformer substation and a kiosk.
                new FacilityType { Id = "power.substation_compact", Name = Translations.Mark("Substation, 60/15 kV, 1 × 20 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerHighVoltage,
                    Role = FacilityRole.Transformer, Rating = 600, LowRating = 150, Capacity = 20_000_000, Size = 40, CostCents = 250_000_000, Model = "core.europe-starter/substation" },
                new FacilityType { Id = "power.transformer_compact", Name = Translations.Mark("Compact substation, 15 kV/400 V, 250 kVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerLowVoltage,
                    Role = FacilityRole.Transformer, Rating = 150, LowRating = 4, Capacity = 250_000, Size = 3, CostCents = 2_000_000, Model = "core.europe-starter/compact-substation" },
                new FacilityType { Id = "power.solar", Name = Translations.Mark("Solar farm, 5 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 5_000_000, Output = OutputProfile.Solar, Size = 320, CostCents = 400_000_000 },
                // Drawn solar plants (issue #42): the player draws the site, the game lays out the panels (SolarFarm).
                // This is the service building with the 15 kV transformer; the panels are paid for on top.
                new FacilityType { Id = SolarFarm.FacilityTypeId, Name = Translations.Mark("Solar power plant"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 0, Output = OutputProfile.Solar, Size = 16, CostCents = SolarFarm.ServiceCostCents, SolarSite = true },
                new FacilityType { Id = "power.waste_to_energy", Name = Translations.Mark("Waste-to-energy plant, 10 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 10_000_000, Size = 120, CostCents = 9_000_000_000,
                    WasteHeatPermille = 2_000 },   // about 22 % electric, two of heat for one of power as combined heat and power (issue #250)
                new FacilityType { Id = "power.small_hydro", Name = Translations.Mark("Small hydro plant, 2 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 2_000_000, Output = OutputProfile.RiverFlow, Site = SiteRequirement.FreshWater, Size = 30, CostCents = 600_000_000 },
                // Dispatched plants (issue #247, PowerPlants): merit order, ramp rates, fuel and emissions. Sized for a
                // town's 60 kV and 15 kV networks; coal and nuclear plants need cooling water, the others are air-cooled.
                new FacilityType { Id = "power.gas_ccgt", Name = Translations.Mark("Combined-cycle gas plant, 50 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 50_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Gas,
                    EfficiencyPermille = 520, MinLoadPermille = 400, RampPermillePerMinute = 40, WasteHeatPermille = 600, Size = 160, CostCents = 4_500_000_000 },
                new FacilityType { Id = "power.gas_peaker", Name = Translations.Mark("Gas turbine peaking plant, 20 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 20_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Gas,
                    EfficiencyPermille = 350, MinLoadPermille = 300, RampPermillePerMinute = 200, WasteHeatPermille = 1_200, Size = 60, CostCents = 1_200_000_000 },
                new FacilityType { Id = "power.coal", Name = Translations.Mark("Coal-fired power plant, 50 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 50_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Coal, Site = SiteRequirement.AnyWater,
                    EfficiencyPermille = 360, MinLoadPermille = 400, RampPermillePerMinute = 20, WasteHeatPermille = 1_400, Size = 220, CostCents = 10_000_000_000 },
                new FacilityType { Id = "power.nuclear", Name = Translations.Mark("Small modular reactor, 60 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 60_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Uranium, Site = SiteRequirement.AnyWater,
                    EfficiencyPermille = 330, MinLoadPermille = 500, RampPermillePerMinute = 10, Size = 200, CostCents = 48_000_000_000 },
                new FacilityType { Id = "power.biomass", Name = Translations.Mark("Biomass power plant, 10 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 10_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Biomass,
                    EfficiencyPermille = 280, MinLoadPermille = 400, RampPermillePerMinute = 30, WasteHeatPermille = 2_000, Size = 110, CostCents = 3_500_000_000 },
                // Fuel oil (issue #428): through an oil products pipeline from a tanker jetty's tank farm, else by road tanker.
                // A steam plant, drawn with the combined-cycle plant's model (the same turbine hall, boiler house and stack).
                new FacilityType { Id = "power.oil", Name = Translations.Mark("Oil-fired power plant, 40 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 40_000_000, Output = OutputProfile.Dispatched, Fuel = PlantFuel.Oil,
                    EfficiencyPermille = 380, MinLoadPermille = 300, RampPermillePerMinute = 50, WasteHeatPermille = 1_200, Size = 160, CostCents = 3_200_000_000,
                    Model = "core.europe-utilities/power-gas-ccgt" },
                // The powerhouse of a large hydro scheme; the dam and its reservoir come with issues #394 to #396.
                new FacilityType { Id = "power.large_hydro", Name = Translations.Mark("Hydroelectric power station, 40 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 40_000_000, Output = OutputProfile.Reservoir, Fuel = PlantFuel.Water, Site = SiteRequirement.FreshWater,
                    MinLoadPermille = 100, RampPermillePerMinute = 500, Size = 70, CostCents = 10_000_000_000 },
                // Storage (issue #248, PowerStorage): charges from cheap surplus, gives it back when power is dear or short.
                // Lithium-ion containers with their inverters and a 15 kV transformer: two hours at full power.
                new FacilityType { Id = PowerStorage.BatteryTypeId, Name = Translations.Mark("Battery storage, 20 MW / 40 MWh"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 150, Capacity = 20_000_000, Output = OutputProfile.Storage,
                    EnergyWh = 40_000_000, RoundTripPermille = 880, Size = 40, CostCents = 1_400_000_000 },
                // A reversible pump-turbine between two reservoirs, eight hours at full power; issue #396 gives it the reservoir behind a dam.
                new FacilityType { Id = PowerStorage.PumpedTypeId, Name = Translations.Mark("Pumped-storage hydro station, 40 MW / 320 MWh"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = 600, Capacity = 40_000_000, Output = OutputProfile.Storage, Fuel = PlantFuel.Water, Site = SiteRequirement.FreshWater,
                    EnergyWh = 320_000_000, RoundTripPermille = 780, Size = 70, CostCents = 9_000_000_000 },
                // Wind farms (issue #43): turbines placed one by one, joined by array cables to the farm's substation (see WindFarms).
                // Size is the rotor's span across, so the site keeps the blades clear of anything else.
                new FacilityType { Id = "power.wind_turbine", Name = Translations.Mark("Wind turbine, 3 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = WindFarms.ArrayRating, Capacity = 3_000_000, Output = OutputProfile.Wind,
                    HubHeightM = 80, RotorDiameterM = 100, Size = 86.8f, CostCents = 360_000_000 },
                new FacilityType { Id = "power.wind_turbine_offshore", Name = Translations.Mark("Offshore wind turbine, 8 MW"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Producer, Rating = WindFarms.ArrayRating, Capacity = 8_000_000, Output = OutputProfile.Wind, Site = SiteRequirement.OpenSea,
                    HubHeightM = 110, RotorDiameterM = 164, MaxWaterDepthM = 50, Size = 142.2f, CostCents = 2_400_000_000 },
                new FacilityType { Id = "power.wind_substation", Name = Translations.Mark("Wind farm substation, 30/60 kV, 60 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Transformer, Rating = 600, LowRating = WindFarms.ArrayRating, Capacity = 60_000_000, Size = 40, CostCents = 450_000_000 },
                new FacilityType { Id = "power.wind_substation_mv", Name = Translations.Mark("Wind farm substation, 30/15 kV, 20 MVA"), Kind = UtilityKind.Power, Layer = UtilityLayer.PowerGeneration,
                    Role = FacilityRole.Transformer, Rating = 150, LowRating = WindFarms.ArrayRating, Capacity = 20_000_000, Size = 25, CostCents = 180_000_000 },

                new FacilityType { Id = "water.bulk_connection", Name = Translations.Mark("Bulk water connection"), Kind = UtilityKind.Water, Layer = UtilityLayer.WaterBulk,
                    Role = FacilityRole.OutsideConnection, Capacity = 300_000, HeadAboveGroundMm = 50_000, Size = 10 },
                new FacilityType { Id = "water.river_works", Name = Translations.Mark("River intake and treatment works, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 200_000, Output = OutputProfile.RiverFlow, HeadAboveGroundMm = 60_000, WhPerM3 = 500,
                    Site = SiteRequirement.FreshWater, Size = 120, CostCents = 2_500_000_000 },
                new FacilityType { Id = "water.river_intake", Name = Translations.Mark("River intake, raw water, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 300_000, Output = OutputProfile.RiverFlow, HeadAboveGroundMm = 30_000, WhPerM3 = 120, RawWater = true,
                    Site = SiteRequirement.River, Size = 30, CostCents = 400_000_000 },
                new FacilityType { Id = "water.lake_intake", Name = Translations.Mark("Lake intake tower, raw water, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 200_000, Output = OutputProfile.LakeLevel, HeadAboveGroundMm = 30_000, WhPerM3 = 150, RawWater = true,
                    Site = SiteRequirement.Lake, Size = 20, CostCents = 350_000_000 },
                new FacilityType { Id = "water.reservoir_intake", Name = Translations.Mark("Reservoir intake tower, raw water, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 500_000, Output = OutputProfile.Constant, HeadAboveGroundMm = 10_000, WhPerM3 = 60, RawWater = true,
                    Site = SiteRequirement.Reservoir, Size = 20, CostCents = 600_000_000 },
                new FacilityType { Id = "water.treatment_works", Name = Translations.Mark("Water treatment works, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.WaterTreatment, Capacity = 300_000, HeadAboveGroundMm = 60_000, WhPerM3 = 400, Size = 130, CostCents = 2_200_000_000 },
                new FacilityType { Id = "water.well", Name = Translations.Mark("Borehole well, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 15_000, HeadAboveGroundMm = 50_000, WhPerM3 = 600, WellDepthM = 80, Size = 10, CostCents = 30_000_000 },
                new FacilityType { Id = "water.wellfield", Name = Translations.Mark("Well field, 4 boreholes, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 60_000, HeadAboveGroundMm = 50_000, WhPerM3 = 650, WellDepthM = 120, Boreholes = 4, Size = 90, CostCents = 160_000_000 },
                new FacilityType { Id = "water.desalination", Name = Translations.Mark("Desalination plant, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterSources,
                    Role = FacilityRole.Producer, Capacity = 100_000, HeadAboveGroundMm = 60_000, WhPerM3 = 3_500,
                    Site = SiteRequirement.Sea, Size = 100, CostCents = 4_000_000_000 },
                new FacilityType { Id = "water.reservoir", Name = Translations.Mark("Service reservoir, {0}"), Figures = NameFigures.Storage, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Reservoir, Capacity = 300_000, HeadAboveGroundMm = 5_000, StorageLitres = 5_000_000, Size = 40, CostCents = 250_000_000 },
                new FacilityType { Id = "water.tower", Name = Translations.Mark("Water tower, {0}"), Figures = NameFigures.Storage, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Reservoir, Capacity = 100_000, HeadAboveGroundMm = 30_000, StorageLitres = 1_000_000, Size = 16, CostCents = 150_000_000 },
                new FacilityType { Id = "water.pump", Name = Translations.Mark("Pumping station, {0}, {1}"), Figures = NameFigures.FlowAndHead, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Pump, Capacity = 150_000, HeadAboveGroundMm = 60_000, WhPerM3 = 235, Size = 12, CostCents = 80_000_000 },
                // A small booster pumping station, drawn as the starter pack's brick pump house (#436).
                new FacilityType { Id = "water.pump_small", Name = Translations.Mark("Pumping station, {0}, {1}"), Figures = NameFigures.FlowAndHead, Kind = UtilityKind.Water, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Pump, Capacity = 50_000, HeadAboveGroundMm = 40_000, WhPerM3 = 160, Size = 15, CostCents = 40_000_000, Model = "core.europe-starter/pumping-station" },

                new FacilityType { Id = "sewage.connection", Name = Translations.Mark("Connection to the regional interceptor, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Sewage, Layer = UtilityLayer.SewageTreatment,
                    Role = FacilityRole.OutsideConnection, Capacity = 300_000, Size = 10 },
                new FacilityType { Id = "sewage.treatment_small", Name = Translations.Mark("Wastewater treatment works, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Sewage, Layer = UtilityLayer.SewageTreatment,
                    Role = FacilityRole.Treatment, Capacity = 50_000, WhPerM3 = 450, Site = SiteRequirement.AnyWater, Size = 110, CostCents = 1_500_000_000 },
                new FacilityType { Id = "sewage.treatment_large", Name = Translations.Mark("Wastewater treatment works, {0}"), Figures = NameFigures.Flow, Kind = UtilityKind.Sewage, Layer = UtilityLayer.SewageTreatment,
                    Role = FacilityRole.Treatment, Capacity = 400_000, WhPerM3 = 350, Site = SiteRequirement.AnyWater, Size = 280, CostCents = 9_000_000_000 },
                new FacilityType { Id = "sewage.lift", Name = Translations.Mark("Sewage lift station, {0}, {1}"), Figures = NameFigures.FlowAndHead, Kind = UtilityKind.Sewage, Layer = UtilityLayer.SewageCollection,
                    Role = FacilityRole.Pump, Capacity = 100_000, HeadAboveGroundMm = 15_000, WhPerM3 = 80, Size = 8, CostCents = 60_000_000 },
                new FacilityType { Id = "storm.outfall", Name = Translations.Mark("Storm outfall"), Kind = UtilityKind.Storm, Layer = UtilityLayer.StormDrainage,
                    Role = FacilityRole.Outfall, Capacity = 0, Site = SiteRequirement.AnyWater, Size = 6, CostCents = 15_000_000 },
                new FacilityType { Id = "storm.basin", Name = Translations.Mark("Stormwater retention basin, {0}"), Figures = NameFigures.Storage, Kind = UtilityKind.Storm, Layer = UtilityLayer.StormDrainage,
                    Role = FacilityRole.Basin, Capacity = 2_000_000, StorageLitres = 20_000_000, DrainMlPerS = 150_000, Size = 90, CostCents = 400_000_000 },
                new FacilityType { Id = "storm.pump", Name = Translations.Mark("Stormwater pumping station, {0}, {1}"), Figures = NameFigures.FlowAndHead, Kind = UtilityKind.Storm, Layer = UtilityLayer.StormDrainage,
                    Role = FacilityRole.Pump, Capacity = 500_000, HeadAboveGroundMm = 8_000, WhPerM3 = 40, Size = 14, CostCents = 150_000_000 },

                new FacilityType { Id = "gas.city_gate", Name = Translations.Mark("Gas city gate station, 200 MW"), Kind = UtilityKind.Gas, Layer = UtilityLayer.GasTransmission,
                    Role = FacilityRole.OutsideConnection, Capacity = 200_000_000, Size = 30, CostCents = 150_000_000 },
                // Pressure tiers (issue #254, GasPressure): a district regulating station takes gas from the 20 bar pipeline
                // down to the 4 bar mains; nowhere else do they join. Filters, two regulator runs and a meter in a kiosk.
                new FacilityType { Id = GasPressure.RegulatorTypeId, Name = Translations.Mark("Gas pressure regulating station, 20/4 bar, 40 MW"), Kind = UtilityKind.Gas,
                    Layer = UtilityLayer.GasDistribution, Role = FacilityRole.Transformer, Capacity = 40_000_000, Size = 8, CostCents = 25_000_000 },
                // Gas from the map's own deposits (issue #256, GasWells): a wellhead and its processing, feeding the mains.
                new FacilityType { Id = GasWells.TypeId, Name = Translations.Mark("Natural gas well, 20 MW"), Kind = UtilityKind.Gas, Layer = UtilityLayer.GasDistribution,
                    Role = FacilityRole.Producer, Capacity = 20_000_000, Size = 30, CostCents = 800_000_000 },
                // LNG from the tankers (issue #428, Regasification): vaporisers beside an LNG jetty's tanks feeding the 20 bar pipeline.
                // Drawn as the ports pack's tank farm (its LNG tanks).
                new FacilityType { Id = Regasification.TypeId, Name = Translations.Mark("LNG regasification terminal, 300 MW"), Kind = UtilityKind.Gas, Layer = UtilityLayer.GasTransmission,
                    Role = FacilityRole.Producer, Capacity = 300_000_000, Size = 110, CostCents = 6_000_000_000, Model = "core.europe-ports/tank-farm" },
                new FacilityType { Id = "fibre.exchange", Name = Translations.Mark("Fibre exchange, 20 000 premises"), Kind = UtilityKind.Fibre, Layer = UtilityLayer.TelecomBackbone,
                    Role = FacilityRole.OutsideConnection, Capacity = 20_000, Size = 20, CostCents = 80_000_000, PowerWatts = 30_000, Technologies = new[] { TelecomTechnology.Fibre } },
                new FacilityType { Id = "copper.exchange", Name = Translations.Mark("Telephone exchange, 10 000 lines"), Kind = UtilityKind.Copper, Layer = UtilityLayer.TelecomBackbone,
                    Role = FacilityRole.OutsideConnection, Capacity = 10_000, Size = 20, CostCents = 60_000_000, PowerWatts = 40_000, Technologies = new[] { TelecomTechnology.Telephone } },
                new FacilityType { Id = "coax.headend", Name = Translations.Mark("Cable television headend, 20 000 homes"), Kind = UtilityKind.Coax, Layer = UtilityLayer.TelecomBackbone,
                    Role = FacilityRole.OutsideConnection, Capacity = 20_000, Size = 20, CostCents = 70_000_000, PowerWatts = 25_000, Technologies = new[] { TelecomTechnology.CableTv } },
                new FacilityType { Id = "radio.tv_transmitter", Name = Translations.Mark("Television transmitter"), Kind = UtilityKind.Radio, Layer = UtilityLayer.TelecomRadio,
                    Role = FacilityRole.Transmitter, Size = 20, CostCents = 150_000_000, PowerWatts = 60_000, Television = true,
                    Technologies = new[] { TelecomTechnology.AnalogTv, TelecomTechnology.DigitalTv } },
                new FacilityType { Id = "radio.cell_mast", Name = Translations.Mark("Mobile phone mast"), Kind = UtilityKind.Radio, Layer = UtilityLayer.TelecomRadio,
                    Role = FacilityRole.Transmitter, Size = 8, CostCents = 15_000_000, PowerWatts = 5_000,
                    Technologies = new[] { TelecomTechnology.Gsm, TelecomTechnology.Umts, TelecomTechnology.Lte, TelecomTechnology.Nr } },
                new FacilityType { Id = "radio.small_cell", Name = Translations.Mark("Small cell, 4G and 5G"), Kind = UtilityKind.Radio, Layer = UtilityLayer.TelecomRadio,
                    Role = FacilityRole.Transmitter, Size = 2, CostCents = 2_000_000, PowerWatts = 300, SmallCell = true,
                    Technologies = new[] { TelecomTechnology.Lte, TelecomTechnology.Nr } },
                new FacilityType { Id = "heat.boiler_plant", Name = Translations.Mark("District heating boiler plant, 30 MW"), Kind = UtilityKind.Heating, Layer = UtilityLayer.HeatingProduction,
                    // It burns gas from the gas network, 92 % efficient (issue #251, DistrictHeating).
                    Role = FacilityRole.Producer, Capacity = 30_000_000, Size = 40, CostCents = 600_000_000, Fuel = PlantFuel.Gas, EfficiencyPermille = 920 },
                new FacilityType { Id = "heat.biomass_plant", Name = Translations.Mark("Biomass heating plant, 10 MW"), Kind = UtilityKind.Heating, Layer = UtilityLayer.HeatingProduction,
                    Role = FacilityRole.Producer, Capacity = 10_000_000, Size = 50, CostCents = 1_200_000_000 },
                // Waste heat (issue #250): plate exchangers and pumps taking the heat of the plants and industry around it.
                new FacilityType { Id = WasteHeat.ExchangerTypeId, Name = Translations.Mark("Waste heat exchanger, 20 MW"), Kind = UtilityKind.Heating, Layer = UtilityLayer.HeatingProduction,
                    Role = FacilityRole.Producer, Capacity = 20_000_000, Size = 20, CostCents = 250_000_000, HeatRecovery = true },
                new FacilityType { Id = "demand.homes", Name = Translations.Mark("Homes (100 households, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Residential, Units = 100, Floors = 4, Size = 40 },
                new FacilityType { Id = "demand.shops", Name = Translations.Mark("Shops and offices (200 jobs, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Commercial, Units = 200, Floors = 3, Size = 40 },
                new FacilityType { Id = "demand.industry", Name = Translations.Mark("Industry (100 jobs, stand-in)"), Kind = UtilityKind.None, Layer = UtilityLayer.WaterDistribution,
                    Role = FacilityRole.Consumer, Category = ConsumerCategory.Industrial, Units = 100, Floors = 1, Size = 60 },
            };

            UtilityNeeds.ApplyBuiltIn(BuiltInFacilities);
            FileBuiltInTypes(BuiltInLines, BuiltInFacilities);
            s_Lines = BuiltInLines;
            s_Facilities = BuiltInFacilities;
        }

        /// <summary>
        /// The built-in types' families and places, as core.utilities writes
        /// them: what each is by <see cref="UtilityFamilies.DefaultFor(FacilityType)"/>,
        /// the old fixed solar farm retired for the drawn solar plant, and the
        /// order of the variants where the table's order is not it.
        /// </summary>
        static void FileBuiltInTypes(IReadOnlyList<LineType> lines, IReadOnlyList<FacilityType> facilities)
        {
            foreach (LineType l in lines)
            {
                l.Family = UtilityFamilies.DefaultFor(l);
            }

            foreach (FacilityType f in facilities)
            {
                f.Family = f.Id == "power.solar" ? UtilityFamilies.Retired : UtilityFamilies.DefaultFor(f);
            }

            foreach (string[] ordered in new[]
            {
                new[] { "power.transformer", "power.transformer_compact", "power.substation", "power.substation_compact",
                    "power.substation_150", "power.substation_220", "power.substation_400", "power.substation_400_220", "power.substation_400_150" },
                new[] { "power.grid_mv", "power.grid_hv", "power.grid_150", "power.grid_220", "power.grid_400" },
                new[] { "sewage.treatment_small", "sewage.treatment_large", "sewage.connection" },
            })
            {
                for (int i = 0; i < ordered.Length; i++)
                {
                    foreach (FacilityType f in facilities)
                    {
                        if (f.Id == ordered[i]) f.Order = (i + 1) * 10;
                    }
                }
            }
        }

        static LineType Power(string id, string name, UtilityLayer layer, ushort rating, long watts, bool overhead, long centsPerKm) =>
            new LineType
            {
                Id = id, Name = name, Kind = UtilityKind.Power, Layer = layer, Rating = rating, Capacity = watts, Overhead = overhead, CostCentsPerKm = centsPerKm,
                LossMmPerKmAtCapacity = Transmission.LossPpmPerKm(rating),
            };

        /// <summary>A line of the national grid (issue #249): on the transmission layer, and nothing taps it but a substation.</summary>
        static LineType VhvLine(string id, string name, ushort rating, long watts, bool overhead, long centsPerKm)
        {
            LineType l = Power(id, name, UtilityLayer.PowerTransmission, rating, watts, overhead, centsPerKm);
            l.ServiceConnections = false;
            return l;
        }

        /// <summary>The 30 kV array cable of a wind farm: about €300k/km in a trench (more on the sea bed, not modelled), nothing taps it on the way.</summary>
        static LineType WindArray()
        {
            LineType l = Power(WindFarms.ArrayCableId, Translations.Mark("Wind farm array cable, 30 kV"), UtilityLayer.PowerGeneration, WindFarms.ArrayRating, 40_000_000, false, 30_000_000);
            l.ServiceConnections = false;
            return l;
        }

        static LineType Pipe(int mm, UtilityLayer layer, bool service) => new LineType
        {
            Id = $"water.pipe_{mm}",
            Name = Translations.Mark("Water main, {0}"),
            NameArgument = mm,
            NameInMillimetres = true,
            Kind = UtilityKind.Water,
            Layer = layer,
            Rating = (ushort)mm,
            Capacity = PipeCapacityMlPerS(mm),
            LossMmPerKmAtCapacity = PipeLossMmPerKm(mm),
            CostCentsPerKm = 4_000_000 + mm * 110_000L,   // about €150k/km at 100 mm, €920k/km at 800 mm
            ServiceConnections = service,
        };

        /// <summary>A gas main, fibre cable or heating pipe: carries what its <paramref name="capacity"/> allows, like a power line.</summary>
        static LineType Flow(UtilityKind kind, string id, string name, ushort rating, UtilityLayer layer, long capacity, long centsPerKm, bool service,
            TelecomTechnology technology = TelecomTechnology.None) => new LineType
        {
            Id = id, Name = name, NameArgument = rating, NameInMillimetres = kind == UtilityKind.Gas || kind == UtilityKind.Heating, Kind = kind, Layer = layer, Rating = rating, Capacity = capacity,
            CostCentsPerKm = centsPerKm, ServiceConnections = service, Technology = technology,
        };

        /// <summary>Gas, fibre, telephone lines, cable television and district heating: routed like electricity, as far as capacities allow (<see cref="PowerSolver"/>).</summary>
        public static bool IsFlow(UtilityKind kind) =>
            kind == UtilityKind.Gas || kind == UtilityKind.Fibre || kind == UtilityKind.Copper || kind == UtilityKind.Coax || kind == UtilityKind.Heating;

        /// <summary>Whether a line can be built in a year: its telecom technology is in service then.</summary>
        public static bool Available(LineType type, int year, TelecomEras eras = null) =>
            type.Technology == TelecomTechnology.None || (eras ?? TelecomEras.Current).Available(type.Technology, year);

        /// <summary>Whether a facility can be built in a year: one of its telecom technologies is in service then.</summary>
        public static bool Available(FacilityType type, int year, TelecomEras eras = null)
        {
            if (type.Technologies == null || type.Technologies.Length == 0)
            {
                return true;
            }

            eras ??= TelecomEras.Current;
            foreach (TelecomTechnology t in type.Technologies)
            {
                if (eras.Available(t, year))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The telecommunications network: fibre, telephone lines, cable television and the airwaves.</summary>
        public static bool IsTelecom(UtilityKind kind) => kind == UtilityKind.Fibre || kind == UtilityKind.Copper || kind == UtilityKind.Coax || kind == UtilityKind.Radio;

        static LineType Gravity(UtilityKind kind, ushort mm, UtilityLayer layer, bool service) => new LineType
        {
            Id = kind == UtilityKind.Sewage ? $"sewage.pipe_{mm}" : $"storm.pipe_{mm}",
            Name = kind == UtilityKind.Sewage ? Translations.Mark("Sewer, {0}") : Translations.Mark("Storm drain, {0}"),
            NameArgument = mm,
            NameInMillimetres = true,
            Kind = kind,
            Layer = layer,
            Rating = mm,
            Capacity = GravityCapacityMlPerS(mm),
            // Deeper than water mains, with manholes every 50 m or so: about €480k/km at 200 mm, €1.2M/km at 1 m.
            CostCentsPerKm = (kind == UtilityKind.Sewage ? 34_000_000 : 28_000_000) + mm * 85_000L,
            ServiceConnections = service,
        };

        /// <summary>
        /// A sewage rising main: polyethylene or ductile iron under pressure, laid
        /// shallow like a water main, sized for the design velocity (about 26 L/s
        /// at 150 mm, 190 L/s at 400 mm). Nothing connects to it on the way.
        /// </summary>
        static LineType RisingMain(ushort mm) => new LineType
        {
            Id = $"sewage.rising_{mm}",
            Name = Translations.Mark("Rising main, {0}"),
            NameArgument = mm,
            NameInMillimetres = true,
            Kind = UtilityKind.Sewage,
            Layer = UtilityLayer.SewageCollection,
            Rating = mm,
            Capacity = PipeCapacityMlPerS(mm),
            CostCentsPerKm = 6_000_000 + mm * 120_000L,   // about €240k/km at 150 mm, €540k/km at 400 mm
            ServiceConnections = false,
            RisingMain = true,
        };

        /// <summary>
        /// What a round gravity pipe carries flowing full on a 1 % fall, millilitres
        /// per second (Manning: Q = A R^⅔ √S / n, R = D/4). Computed once, then integer.
        /// </summary>
        public static long GravityCapacityMlPerS(int diameterMm)
        {
            double d = diameterMm / 1000.0;
            double area = Math.PI * d * d / 4;
            double q = area * Math.Pow(d / 4, 2.0 / 3.0) * Math.Sqrt(ReferenceSlopePpm / 1_000_000.0) / ManningN;
            return (long)Math.Round(q * 1_000_000);
        }

        /// <summary>
        /// Least fall a gravity pipe is laid at so it scours itself clean, parts
        /// per million: the old "1 in D" rule (D in millimetres), at least 1 in 1000.
        /// </summary>
        public static long MinSlopePpm(int diameterMm) => Math.Max(1_000, 1_000_000L / Math.Max(1, diameterMm));

        /// <summary>Capacity of a pipe at the design velocity, millilitres per second.</summary>
        public static long PipeCapacityMlPerS(int diameterMm)
        {
            double d = diameterMm / 1000.0;
            return (long)Math.Round(Math.PI * d * d / 4 * PipeDesignVelocity * 1_000_000);
        }

        /// <summary>Friction head loss per kilometre at capacity (Hazen-Williams), millimetres. Computed once, then integer.</summary>
        public static long PipeLossMmPerKm(int diameterMm)
        {
            double d = diameterMm / 1000.0;
            double q = PipeCapacityMlPerS(diameterMm) / 1_000_000.0;
            double perMetre = 10.67 * Math.Pow(q, 1.852) / (Math.Pow(HazenWilliamsC, 1.852) * Math.Pow(d, 4.87));
            return (long)Math.Round(perMetre * 1000 * 1000);
        }

        /// <summary>Whether a kind flows by gravity (sewers and storm drains) rather than under pressure.</summary>
        public static bool IsGravity(UtilityKind kind) => kind == UtilityKind.Sewage || kind == UtilityKind.Storm;

        public static LineType Line(string id) => Lines.FirstOrDefault(l => l.Id == id);
        public static FacilityType Facility(string id) => Facilities.FirstOrDefault(f => f.Id == id);

        /// <summary>
        /// Share of its capacity a water source may take now, thousandths, from
        /// the rivers' flow (<see cref="StandInClimate.RiverFlowPermille"/>):
        /// river abstraction licences shrink in the dry season; a lake stores
        /// the winter's water and drops far less; anything else is constant.
        /// </summary>
        public static int SeasonalPermille(OutputProfile output, int riverPermille) => output switch
        {
            OutputProfile.RiverFlow => Math.Min(1000, Math.Max(0, riverPermille) * 2),
            OutputProfile.LakeLevel => Math.Min(1000, 700 + Math.Max(0, riverPermille) * 3 / 10),
            _ => 1000,
        };

        /// <summary>The smallest line of a kind and rating, for road modules that only give a rating.</summary>
        public static LineType ForModule(UtilityKind kind, ushort rating)
        {
            LineType best = null;
            foreach (LineType l in Lines)
            {
                if (l.Kind != kind || l.Overhead || l.RisingMain)
                {
                    continue;
                }

                if (kind == UtilityKind.Power ? l.Rating == rating : l.Rating >= rating)
                {
                    if (best == null || l.Rating < best.Rating)
                    {
                        best = l;
                    }
                }
            }

            return best;
        }

        /// <summary>Readable voltage of a power rating (units of 100 V).</summary>
        public static string Voltage(ushort rating) => rating >= 10 ? $"{rating / 10.0:0.#} kV" : $"{rating * 100} V";
    }
}
