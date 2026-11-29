using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>A family the game names: its key, its button's name (English, marked) and the kind whose menu it sits in.</summary>
    public readonly struct UtilityFamilyInfo
    {
        public readonly string Key;
        public readonly string Name;
        public readonly UtilityKind Kind;

        public UtilityFamilyInfo(string key, string name, UtilityKind kind)
        {
            Key = key;
            Name = name;
            Kind = kind;
        }
    }

    /// <summary>
    /// The families of utility types (issue #604): one HUD button each, its
    /// members the variants. A type names its family and its place in it
    /// (<see cref="LineType.Family"/>, <see cref="LineType.Order"/>; "family"
    /// and "order" in the content files), so the menus are built from the
    /// catalogue and a package's types appear. A type that names none gets one
    /// from what it is (<see cref="DefaultFor(LineType)"/>). Families the game
    /// does not know become buttons of their own, after the known ones.
    /// </summary>
    public static class UtilityFamilies
    {
        /// <summary>The family of a type no longer offered: old cities keep it, no menu lists it.</summary>
        public const string Retired = "retired";

        /// <summary>The place of a type that gives none; such types keep the catalogue's order, after those that give a lower one.</summary>
        public const int DefaultOrder = 1000;

        public const string OverheadLines = "power.overhead";
        public const string Cables = "power.cable";
        public const string Transformers = "power.transformer";
        public const string GridConnections = "power.connection";
        public const string PowerPlants = "power.plant";
        public const string PowerStorage = "power.storage";
        public const string WindTurbines = "power.wind";
        public const string WindArrayCables = "power.wind.cable";
        public const string WindSubstations = "power.wind.substation";
        public const string WindSubstationsMv = "power.wind.substation_mv";
        public const string Mains = "water.main";
        public const string WaterSources = "water.source";
        public const string WaterTreatment = "water.treatment";
        public const string WaterStorage = "water.storage";
        public const string Pumps = "water.pump";
        public const string Sewers = "sewage.pipe";
        public const string SewageTreatment = "sewage.treatment";
        public const string LiftStations = "sewage.lift";
        public const string RisingMains = "sewage.rising";
        public const string StormDrains = "storm.pipe";
        public const string StormOutlets = "storm.outlet";
        public const string GasMains = "gas.main";
        public const string GasConnections = "gas.connection";
        public const string GasRegulators = "gas.regulator";
        public const string GasWells = "gas.well";
        public const string GasLngTerminals = "gas.lng";
        public const string FibreCables = "fibre.cable";
        public const string FibreExchanges = "fibre.exchange";
        public const string CopperCables = "copper.cable";
        public const string CopperExchanges = "copper.exchange";
        public const string CoaxCables = "coax.cable";
        public const string CoaxHeadends = "coax.headend";
        public const string TvTransmitters = "radio.tv";
        public const string MobileMasts = "radio.mobile";
        public const string HeatPipes = "heat.pipe";
        public const string HeatPlants = "heat.plant";
        public const string Demand = "utility.demand";

        /// <summary>The game's own families, in the order their buttons take in a menu.</summary>
        public static readonly IReadOnlyList<UtilityFamilyInfo> Known = new[]
        {
            Family(OverheadLines, Translations.Mark("Overhead power line"), UtilityKind.Power),
            Family(Cables, Translations.Mark("Underground power cable"), UtilityKind.Power),
            Family(Transformers, Translations.Mark("Transformer or substation"), UtilityKind.Power),
            Family(GridConnections, Translations.Mark("Connection to the national grid"), UtilityKind.Power),
            Family(PowerPlants, Translations.Mark("Municipal power plant"), UtilityKind.Power),
            Family(PowerStorage, Translations.Mark("Battery or pumped storage"), UtilityKind.Power),
            Family(WindTurbines, Translations.Mark("Wind turbine, on land or offshore"), UtilityKind.Power),
            Family(WindArrayCables, Translations.Mark("Wind farm array cable, 30 kV"), UtilityKind.Power),
            Family(WindSubstations, Translations.Mark("Wind farm substation, 30/60 kV"), UtilityKind.Power),
            Family(WindSubstationsMv, Translations.Mark("Wind farm substation, 30/15 kV"), UtilityKind.Power),
            Family(Mains, Translations.Mark("Water main"), UtilityKind.Water),
            Family(WaterSources, Translations.Mark("Water source"), UtilityKind.Water),
            Family(WaterTreatment, Translations.Mark("Water treatment works"), UtilityKind.Water),
            Family(WaterStorage, Translations.Mark("Reservoir or water tower"), UtilityKind.Water),
            Family(Pumps, Translations.Mark("Pumping station"), UtilityKind.Water),
            Family(Sewers, Translations.Mark("Sewer"), UtilityKind.Sewage),
            Family(SewageTreatment, Translations.Mark("Treatment works or interceptor connection"), UtilityKind.Sewage),
            Family(LiftStations, Translations.Mark("Sewage lift station"), UtilityKind.Sewage),
            Family(RisingMains, Translations.Mark("Rising main from a lift station"), UtilityKind.Sewage),
            Family(StormDrains, Translations.Mark("Storm drain"), UtilityKind.Storm),
            Family(StormOutlets, Translations.Mark("Outfall, retention basin or storm pump"), UtilityKind.Storm),
            Family(GasMains, Translations.Mark("Gas main"), UtilityKind.Gas),
            Family(GasConnections, Translations.Mark("Gas city gate station"), UtilityKind.Gas),
            Family(GasRegulators, Translations.Mark("Pressure regulating station, from the pipeline to the mains"), UtilityKind.Gas),
            Family(GasWells, Translations.Mark("Natural gas well"), UtilityKind.Gas),
            Family(GasLngTerminals, Translations.Mark("LNG regasification terminal, by an LNG jetty"), UtilityKind.Gas),
            Family(FibreCables, Translations.Mark("Fibre cable"), UtilityKind.Fibre),
            Family(FibreExchanges, Translations.Mark("Fibre exchange"), UtilityKind.Fibre),
            Family(CopperCables, Translations.Mark("Telephone line"), UtilityKind.Copper),
            Family(CopperExchanges, Translations.Mark("Telephone exchange"), UtilityKind.Copper),
            Family(CoaxCables, Translations.Mark("Cable television cable"), UtilityKind.Coax),
            Family(CoaxHeadends, Translations.Mark("Cable television headend"), UtilityKind.Coax),
            Family(TvTransmitters, Translations.Mark("Television transmitter"), UtilityKind.Radio),
            Family(MobileMasts, Translations.Mark("Mobile phone mast or small cell"), UtilityKind.Radio),
            Family(HeatPipes, Translations.Mark("District heating pipe"), UtilityKind.Heating),
            Family(HeatPlants, Translations.Mark("District heating plant"), UtilityKind.Heating),
            Family(Demand, Translations.Mark("Homes and jobs (stand-in until zoning)"), UtilityKind.None),
        };

        static UtilityFamilyInfo Family(string key, string name, UtilityKind kind) => new UtilityFamilyInfo(key, name, kind);

        /// <summary>The family a line goes in when its content names none.</summary>
        public static string DefaultFor(LineType type)
        {
            switch (type.Kind)
            {
                case UtilityKind.Power:
                    if (type.Rating == WindFarms.ArrayRating && !type.ServiceConnections) return WindArrayCables;
                    return type.Overhead ? OverheadLines : Cables;
                case UtilityKind.Water: return Mains;
                case UtilityKind.Sewage: return type.RisingMain ? RisingMains : Sewers;
                case UtilityKind.Storm: return StormDrains;
                case UtilityKind.Gas: return GasMains;
                case UtilityKind.Fibre: return FibreCables;
                case UtilityKind.Copper: return CopperCables;
                case UtilityKind.Coax: return CoaxCables;
                case UtilityKind.Heating: return HeatPipes;
                default: return Retired; // no line has another kind (the reader refuses them)
            }
        }

        /// <summary>The family a facility goes in when its content names none.</summary>
        public static string DefaultFor(FacilityType type)
        {
            if (type.Role == FacilityRole.Consumer) return Demand;
            switch (type.Kind)
            {
                case UtilityKind.Power:
                    if (type.Role == FacilityRole.OutsideConnection) return GridConnections;
                    if (type.Role == FacilityRole.Transformer)
                    {
                        if (type.LowRating != WindFarms.ArrayRating) return Transformers;
                        return type.Rating >= Transmission.HighVoltage ? WindSubstations : WindSubstationsMv;
                    }

                    if (type.Output == OutputProfile.Wind) return WindTurbines;
                    return type.Output == OutputProfile.Storage ? PowerStorage : PowerPlants;
                case UtilityKind.Water:
                    if (type.Role == FacilityRole.WaterTreatment) return WaterTreatment;
                    if (type.Role == FacilityRole.Reservoir) return WaterStorage;
                    return type.Role == FacilityRole.Pump ? Pumps : WaterSources;
                case UtilityKind.Sewage: return type.Role == FacilityRole.Pump ? LiftStations : SewageTreatment;
                case UtilityKind.Storm: return StormOutlets;
                case UtilityKind.Gas:
                    if (type.Role == FacilityRole.OutsideConnection) return GasConnections;
                    if (type.Role == FacilityRole.Transformer) return GasRegulators;
                    return type.Layer == UtilityLayer.GasTransmission ? GasLngTerminals : GasWells;
                case UtilityKind.Fibre: return FibreExchanges;
                case UtilityKind.Copper: return CopperExchanges;
                case UtilityKind.Coax: return CoaxHeadends;
                case UtilityKind.Radio: return type.Television ? TvTransmitters : MobileMasts;
                case UtilityKind.Heating: return HeatPlants;
                default: return Demand;
            }
        }

        public static string Of(LineType type) => string.IsNullOrEmpty(type.Family) ? DefaultFor(type) : type.Family;

        public static string Of(FacilityType type) => string.IsNullOrEmpty(type.Family) ? DefaultFor(type) : type.Family;

        // ---------------------------------------------------------------- the catalogue in play

        static int s_Version = -1;
        static List<string> s_Keys;
        static Dictionary<string, string[]> s_Members;
        static Dictionary<string, string> s_FamilyOf;

        static void Refresh()
        {
            if (s_Version == UtilityCatalog.Version && s_Keys != null) return;

            var members = new Dictionary<string, List<(int order, int at, string id)>>(StringComparer.Ordinal);
            var familyOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var found = new List<string>();
            int at = 0;
            void Add(string family, int order, string id)
            {
                if (family == Retired) return;
                if (!members.TryGetValue(family, out List<(int, int, string)> list))
                {
                    members[family] = list = new List<(int, int, string)>();
                    found.Add(family);
                }

                list.Add((order, at++, id));
                familyOf[id] = family;
            }

            foreach (LineType l in UtilityCatalog.Lines) Add(Of(l), l.Order, l.Id);
            foreach (FacilityType f in UtilityCatalog.Facilities) Add(Of(f), f.Order, f.Id);

            s_Members = members.ToDictionary(m => m.Key, m => m.Value.OrderBy(v => v.order).ThenBy(v => v.at).Select(v => v.id).ToArray(), StringComparer.Ordinal);
            List<string> keys = Known.Select(k => k.Key).Where(s_Members.ContainsKey).ToList();
            keys.AddRange(found.Where(k => !keys.Contains(k)));
            s_Keys = keys;
            s_FamilyOf = familyOf;
            s_Version = UtilityCatalog.Version;
        }

        /// <summary>The families with members now: the game's in <see cref="Known"/>'s order, then the packages' own.</summary>
        public static IReadOnlyList<string> Keys
        {
            get
            {
                Refresh();
                return s_Keys;
            }
        }

        /// <summary>The type ids of a family, its variants in order; empty for an unknown one.</summary>
        public static IReadOnlyList<string> Members(string family)
        {
            Refresh();
            return family != null && s_Members.TryGetValue(family, out string[] ids) ? ids : Array.Empty<string>();
        }

        /// <summary>The family listing a type id, or null for an unknown or <see cref="Retired"/> type.</summary>
        public static string FamilyOfType(string typeId)
        {
            Refresh();
            return typeId != null && s_FamilyOf.TryGetValue(typeId, out string family) ? family : null;
        }

        static UtilityFamilyInfo? Info(string family)
        {
            foreach (UtilityFamilyInfo k in Known)
            {
                if (k.Key == family) return k;
            }

            return null;
        }

        /// <summary>Whether the game itself names the family.</summary>
        public static bool IsKnown(string family) => Info(family).HasValue;

        /// <summary>The kind whose menu the family sits in: the known family's, else its first member's.</summary>
        public static UtilityKind KindOf(string family)
        {
            if (Info(family) is UtilityFamilyInfo known) return known.Kind;
            IReadOnlyList<string> ids = Members(family);
            if (ids.Count == 0) return UtilityKind.None;
            return UtilityCatalog.Line(ids[0])?.Kind ?? UtilityCatalog.Facility(ids[0])?.Kind ?? UtilityKind.None;
        }

        /// <summary>
        /// The family's button name in English: the game's own (marked for
        /// translation); a family the game does not know is named after its
        /// first member, its figures filled in.
        /// </summary>
        public static string NameOf(string family)
        {
            if (Info(family) is UtilityFamilyInfo known) return known.Name;
            IReadOnlyList<string> ids = Members(family);
            if (ids.Count == 0) return family;
            return UtilityCatalog.Line(ids[0])?.EnglishName ?? UtilityCatalog.Facility(ids[0]).EnglishName;
        }
    }
}
