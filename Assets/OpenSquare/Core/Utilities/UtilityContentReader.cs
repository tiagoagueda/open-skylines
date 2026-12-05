using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Underground;

namespace OpenSquare.Core.Utilities
{
    /// <summary>
    /// Line and facility types read from packages, in load order, for
    /// <see cref="UtilityCatalog.Use"/>. A type whose id is already there
    /// replaces it where it stands (a mod retuning a base type); a new id is
    /// added at the end.
    /// </summary>
    public sealed class UtilityTypeSet
    {
        readonly List<LineType> m_Lines = new List<LineType>();
        readonly List<FacilityType> m_Facilities = new List<FacilityType>();

        public IReadOnlyList<LineType> Lines => m_Lines;
        public IReadOnlyList<FacilityType> Facilities => m_Facilities;

        public bool IsEmpty => m_Lines.Count == 0 && m_Facilities.Count == 0;

        readonly List<GalleryType> m_Galleries = new List<GalleryType>();
        readonly Dictionary<UtilityKind, List<ushort>> m_ModuleSizes = new Dictionary<UtilityKind, List<ushort>>();

        /// <summary>The utility galleries (issue #829), in the order read.</summary>
        public IReadOnlyList<GalleryType> Galleries => m_Galleries;

        /// <summary>The sizes each kind of utility can be laid under roads in, the usual one first; a kind with none keeps the built-in sizes.</summary>
        public IReadOnlyDictionary<UtilityKind, List<ushort>> ModuleSizes => m_ModuleSizes;

        /// <summary>A gallery whose id is already there is replaced where it stands; a new one is added at the end.</summary>
        public void Add(GalleryType type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            int at = m_Galleries.FindIndex(g => g.Id == type.Id);
            if (at >= 0) m_Galleries[at] = type;
            else m_Galleries.Add(type);
        }

        /// <summary>Adds a size under roads for a kind, after those it has; a size it has already is left where it is.</summary>
        public void AddModuleSize(UtilityKind kind, ushort size)
        {
            if (!m_ModuleSizes.TryGetValue(kind, out List<ushort> sizes)) m_ModuleSizes[kind] = sizes = new List<ushort>();
            if (!sizes.Contains(size)) sizes.Add(size);
        }

        public void Add(LineType type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            int at = m_Lines.FindIndex(l => l.Id == type.Id);
            if (at >= 0) m_Lines[at] = type;
            else m_Lines.Add(type);
        }

        public void Add(FacilityType type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            int at = m_Facilities.FindIndex(f => f.Id == type.Id);
            // A type retuned keeps its needs; a "needs" table changes them (issue #609).
            if (at >= 0 && type.Needs.Length == 0) type.Needs = m_Facilities[at].Needs;
            if (at >= 0) m_Facilities[at] = type;
            else m_Facilities.Add(type);
        }
    }

    /// <summary>
    /// Reads utility line and facility types (issue #78) from content data
    /// into a <see cref="UtilityTypeSet"/>. The data is a plain tree, as a Lua
    /// content file returns it (see <c>Scripting/UtilityContent.cs</c>):
    /// tables with string keys are dictionaries, lists are lists, numbers are
    /// double. A package lists its files in its manifest
    /// (<c>utilities = ["utilities/power.lua"]</c>); the base game's are in
    /// <c>core.utilities</c>. Money is in euros (or the game's currency), with
    /// cents; other amounts are in the unit their key names. Names are English,
    /// translated when shown. Enumerations are written in snake_case
    /// (<c>power_low_voltage</c>, <c>outside_connection</c>). Format:
    /// <code>
    /// return {
    ///   lines = {
    ///     { id = "power.mv_cable", name = "Medium-voltage cable, 15 kV",
    ///       kind = "power",                -- power, water, sewage, storm, gas, fibre, copper, coax, heating
    ///       layer = "power_medium_voltage",   -- a UtilityLayer: who owns it
    ///       rating = 150,                  -- power: units of 100 V; pipes: inner diameter, mm; cables: fibres, pairs or taps
    ///       capacity = 7000000,            -- watts, mL/s, premises...; water pipes, rising mains, sewers and drains: from the diameter if left out
    ///       loss = 0,                      -- optional: power, ppm lost per km at capacity (default by voltage); water, mm of head per km (default Hazen-Williams)
    ///       overhead = false, cost_per_km = 150000,
    ///       service_connections = true,    -- buildings may connect to it (false: trunk mains, interceptors, the national grid)
    ///       rising_main = false,           -- sewage: a pressure main fed by a lift station
    ///       technology = "fibre",          -- telecom: needs this technology in service (see TelecomEras)
    ///       name_argument = 150,           -- optional: the {0} in the name (default the rating when the name has one)
    ///       family = "power.cable",        -- optional: the menu button it is a variant of (UtilityFamilies; default by what it
    ///       order = 20 },                  -- is; a new key makes a button of its own, "retired" offers it nowhere) and its place there
    ///   },
    ///   facilities = {
    ///     { id = "power.substation", name = "Substation, 60/15 kV, 2 × 20 MVA",
    ///       kind = "power", layer = "power_high_voltage",
    ///       role = "transformer",          -- outside_connection, producer, transformer, reservoir, pump, consumer,
    ///                                      -- treatment, outfall, basin, transmitter, water_treatment
    ///       rating = 600, low_rating = 150, capacity = 40000000, size = 50, cost = 4000000,
    ///       -- optional, by what it is (see FacilityType): output (constant, solar, river_flow, lake_level, wind,
    ///       -- dispatched, reservoir, storage), site (anywhere, fresh_water, sea, any_water, river, lake, open_sea,
    ///       -- reservoir), head_mm, storage_litres, wh_per_m3, power_watts, raw_water, well_depth, boreholes,
    ///       -- drain_ml_per_s, waste_heat_permille, heat_recovery, category (residential, commercial, industrial,
    ///       -- public), units, floors, technologies = { "gsm", "lte" }, television, small_cell, solar_site,
    ///       -- hub_height, rotor_diameter, max_water_depth (metres), fuel (gas, coal, uranium, biomass, water),
    ///       -- efficiency_permille, min_load_permille, ramp_permille_per_minute, energy_wh, round_trip_permille,
    ///       -- model = "package/asset" (drawn as that asset; else by its id in core.europe-utilities, '-' for '.' and '_'),
    ///       -- family and order, as on a line
    ///     },
    ///   },
    ///   -- optional (issue #609): what each facility type needs to work, for the tool's checklist and the card. Of
    ///   -- types in this file or in a package loaded before: line, second_line, supply, electricity, gas_pipeline,
    ///   -- gas_mains, treatment, wind_substation, turbines, dam, lng_jetty; "supply:power.grid_hv" names the part.
    ///   needs = { ["power.substation"] = { "line", "second_line", "supply" } },
    ///   -- optional (issue #829): the sizes a kind of utility can be laid under roads in (the road module menu), the usual
    ///   -- one first: a rating for power (units of 100 V), a diameter in mm for pipes. A file after this adds to the list.
    ///   module_sizes = { power = { 4, 150 }, water = { 100, 150, 200, 300 } },
    ///   -- optional (issue #829): utility galleries, walk-through boxes under a street. A new id adds one, a known id retunes it.
    ///   galleries = {
    ///     { id = "gallery.standard", name = "Utility gallery", inner_width = 2.4, inner_height = 2.5, space = 14,
    ///       large_pipes = true, gas_cell = false, cost_per_metre = 5500, wall = 0.3, order = 10 },
    ///   },
    /// }
    /// </code>
    /// </summary>
    public static class UtilityContentReader
    {
        /// <summary>Longest id, in UTF-8 bytes: what a placed line or facility keeps of it (a FixedString64Bytes).</summary>
        public const int MaxIdBytes = 61;

        public sealed class ContentException : Exception
        {
            public ContentException(string message) : base(message)
            {
            }
        }

        /// <summary>Adds the lines, then the facilities, of one content file to <paramref name="set"/>.</summary>
        public static void Read(UtilityTypeSet set, IDictionary<string, object> root, string where)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            if (root == null) throw new ContentException($"{where}: a utilities file returns a table");
            foreach (string key in root.Keys)
            {
                if (key != "lines" && key != "facilities" && key != "needs" && key != "module_sizes" && key != "galleries")
                    throw new ContentException($"{where}: '{key}' is not known here (lines, facilities, needs, module_sizes, galleries)");
            }

            // Read the whole file first, so a broken one adds nothing.
            List<LineType> lines = List(root, "lines", where).Select(l => ReadLine(l, where)).ToList();
            List<FacilityType> facilities = List(root, "facilities", where).Select(f => ReadFacility(f, where)).ToList();
            List<(string type, UtilityNeed[] needs)> needs = ReadNeeds(root, set, facilities, where);
            List<(UtilityKind kind, ushort size)> sizes = ReadModuleSizes(root, where);
            List<GalleryType> galleries = List(root, "galleries", where).Select(g => ReadGallery(g, where)).ToList();
            foreach (LineType l in lines) set.Add(l);
            foreach (FacilityType f in facilities) set.Add(f);
            foreach ((UtilityKind kind, ushort size) in sizes) set.AddModuleSize(kind, size);
            foreach (GalleryType g in galleries) set.Add(g);
            foreach ((string type, UtilityNeed[] of) in needs) set.Facilities.First(f => f.Id == type).Needs = of;
        }

        /// <summary>The <c>module_sizes</c> table (issue #829): for each kind, the sizes it is laid under roads in.</summary>
        static List<(UtilityKind, ushort)> ReadModuleSizes(IDictionary<string, object> root, string where)
        {
            var result = new List<(UtilityKind, ushort)>();
            if (!Has(root, "module_sizes")) return result;
            if (!(root["module_sizes"] is IDictionary<string, object> table))
                throw new ContentException($"{where}: 'module_sizes' must be a table of kinds, each with a list of sizes");
            foreach (KeyValuePair<string, object> entry in table.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                string at = $"{where}: module_sizes of '{entry.Key}'";
                if (!TryEnum(entry.Key, out UtilityKind kind) || kind == UtilityKind.None || kind == UtilityKind.Radio)
                    throw new ContentException($"{at}: not a kind of line ({Names<UtilityKind>()})");
                if (entry.Value is IDictionary<string, object> empty && empty.Count == 0) continue;
                if (!(entry.Value is IList<object> list)) throw new ContentException($"{at}: must be a list of sizes");
                foreach (object item in list)
                {
                    if (!(item is double d) || double.IsNaN(d) || d < 1 || d > ushort.MaxValue || d != Math.Floor(d))
                        throw new ContentException($"{at}: '{item}' is not a size (a whole number from 1 to {ushort.MaxValue})");
                    result.Add((kind, (ushort)d));
                }
            }

            return result;
        }

        static readonly HashSet<string> s_GalleryKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "inner_width", "inner_height", "wall", "space", "gas_cell", "large_pipes", "cost_per_metre", "order",
        };

        /// <summary>One utility gallery (issue #829); money is in euros, sizes in metres.</summary>
        public static GalleryType ReadGallery(IDictionary<string, object> t, string where)
        {
            string id = Id(t, where);
            string at = $"{where}: gallery '{id}'";
            Known(t, s_GalleryKeys, at);
            if (!Has(t, "inner_width") || !Has(t, "inner_height")) throw new ContentException($"{at}: 'inner_width' and 'inner_height' are needed (metres)");
            return new GalleryType
            {
                Id = id,
                Name = String(t, "name", at),
                InnerWidth = (float)Exact(t, "inner_width", at, 0, 0.5, 30),
                InnerHeight = (float)Exact(t, "inner_height", at, 0, 0.5, 30),
                Wall = (float)Exact(t, "wall", at, 0.3, 0.05, 5),
                Space = (int)Number(t, "space", at, 0, 1, 1000),
                GasCell = Bool(t, "gas_cell", at, false),
                LargePipes = Bool(t, "large_pipes", at, false),
                CostCentsPerMetre = Cents(t, "cost_per_metre", at),
                Order = (int)Number(t, "order", at, 1000, 0, 1_000_000),
            };
        }

        /// <summary>The <c>needs</c> table (issue #609): what each facility type, of this file or an earlier one, needs to work.</summary>
        static List<(string type, UtilityNeed[] needs)> ReadNeeds(IDictionary<string, object> root, UtilityTypeSet set, List<FacilityType> facilities, string where)
        {
            var result = new List<(string, UtilityNeed[])>();
            if (!Has(root, "needs")) return result;
            if (!(root["needs"] is IDictionary<string, object> table))
                throw new ContentException($"{where}: 'needs' must be a table of facility type ids, each with a list of needs");
            foreach (KeyValuePair<string, object> entry in table.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                string at = $"{where}: needs of '{entry.Key}'";
                if (facilities.All(f => f.Id != entry.Key) && set.Facilities.All(f => f.Id != entry.Key))
                    throw new ContentException($"{at}: there is no facility type with this id here or in a package loaded before");
                // An empty Lua table reads as a table with no names: no needs.
                if (entry.Value is IDictionary<string, object> empty && empty.Count == 0)
                {
                    result.Add((entry.Key, Array.Empty<UtilityNeed>()));
                    continue;
                }

                if (!(entry.Value is IList<object> list)) throw new ContentException($"{at}: must be a list of needs");
                result.Add((entry.Key, list.Select(w => w is string s && UtilityNeeds.ParseOne(s, out UtilityNeed need) ? need
                    : throw new ContentException($"{at}: '{w}' is not a need ({Names<FacilityNeed>()}, each may name its part as need:type_id)")).ToArray()));
            }

            return result;
        }

        static readonly HashSet<string> s_LineKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "name_argument", "name_millimetres", "kind", "layer", "rating", "capacity", "loss", "overhead", "cost_per_km",
            "service_connections", "rising_main", "technology", "family", "order",
        };

        public static LineType ReadLine(IDictionary<string, object> t, string where)
        {
            string id = Id(t, where);
            string at = $"{where}: line '{id}'";
            Known(t, s_LineKeys, at);
            var type = new LineType
            {
                Id = id,
                Name = String(t, "name", at),
                Kind = Choice(t,"kind", at, UtilityKind.None, required: true),
                Layer = Choice(t,"layer", at, UtilityLayer.PowerGeneration, required: true),
                Rating = (ushort)Number(t, "rating", at, 0, 0, ushort.MaxValue),
                Overhead = Bool(t, "overhead", at, false),
                CostCentsPerKm = Cents(t, "cost_per_km", at),
                ServiceConnections = Bool(t, "service_connections", at, true),
                RisingMain = Bool(t, "rising_main", at, false),
                Technology = Choice(t,"technology", at, TelecomTechnology.None),
                Family = Family(t, at),
                Order = (int)Number(t, "order", at, UtilityFamilies.DefaultOrder, 0, 1_000_000),
            };

            if (type.Kind == UtilityKind.None || type.Kind == UtilityKind.Radio) throw new ContentException($"{at}: a line's kind cannot be {Snake(type.Kind.ToString())}");
            if (type.RisingMain && type.Kind != UtilityKind.Sewage) throw new ContentException($"{at}: only a sewer can be a rising main");

            // A type that names no family goes where what it is puts it.
            type.Family ??= UtilityFamilies.DefaultFor(type);

            type.NameArgument = (int)Number(t, "name_argument", at, type.Name.Contains("{0}") ? type.Rating : 0, 0, int.MaxValue);
            type.NameInMillimetres = Bool(t, "name_millimetres", at, false);
            type.Capacity = Has(t, "capacity") ? (long)Number(t, "capacity", at, 0, 0, 1e13) : DefaultCapacity(type, at);
            type.LossMmPerKmAtCapacity = Has(t, "loss") ? (long)Number(t, "loss", at, 0, 0, 1e9) : DefaultLoss(type);
            return type;
        }

        /// <summary>What a pipe or drain carries when the file leaves it out: from its diameter.</summary>
        static long DefaultCapacity(LineType type, string at)
        {
            if (type.Rating > 0 && (type.Kind == UtilityKind.Water || (type.Kind == UtilityKind.Sewage && type.RisingMain)))
                return UtilityCatalog.PipeCapacityMlPerS(type.Rating);
            if (type.Rating > 0 && UtilityCatalog.IsGravity(type.Kind))
                return UtilityCatalog.GravityCapacityMlPerS(type.Rating);
            throw new ContentException($"{at}: 'capacity' is needed (only pipes and drains with a rating work it out)");
        }

        static long DefaultLoss(LineType type) => type.Kind switch
        {
            UtilityKind.Power => Transmission.LossPpmPerKm(type.Rating),
            UtilityKind.Water when type.Rating > 0 => UtilityCatalog.PipeLossMmPerKm(type.Rating),
            _ => 0,
        };

        static readonly HashSet<string> s_FacilityKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "name_figures", "kind", "layer", "role", "rating", "low_rating", "capacity", "output", "head_mm", "storage_litres",
            "wh_per_m3", "power_watts", "site", "raw_water", "well_depth", "boreholes", "drain_ml_per_s", "waste_heat_permille",
            "heat_recovery", "size", "cost", "category", "units", "floors", "technologies", "television", "small_cell",
            "solar_site", "hub_height", "rotor_diameter", "max_water_depth", "fuel", "efficiency_permille", "min_load_permille",
            "ramp_permille_per_minute", "energy_wh", "round_trip_permille", "model", "family", "order",
        };

        public static FacilityType ReadFacility(IDictionary<string, object> t, string where)
        {
            string id = Id(t, where);
            string at = $"{where}: facility '{id}'";
            Known(t, s_FacilityKeys, at);
            if (!Has(t, "size")) throw new ContentException($"{at}: 'size' is needed (side of its square site, metres)");
            var type = new FacilityType
            {
                Id = id,
                Name = String(t, "name", at),
                Figures = Choice(t, "name_figures", at, NameFigures.None),
                Kind = Choice(t,"kind", at, UtilityKind.None, required: true),
                Layer = Choice(t,"layer", at, UtilityLayer.PowerGeneration, required: true),
                Role =Choice(t,"role", at, FacilityRole.Producer, required: true),
                Rating = (ushort)Number(t, "rating", at, 0, 0, ushort.MaxValue),
                LowRating = (ushort)Number(t, "low_rating", at, 0, 0, ushort.MaxValue),
                Capacity = (long)Number(t, "capacity", at, 0, 0, 1e13),
                Output = Choice(t,"output", at, OutputProfile.Constant),
                HeadAboveGroundMm = (long)Number(t, "head_mm", at, 0, 0, 1e7),
                StorageLitres = (long)Number(t, "storage_litres", at, 0, 0, 1e13),
                WhPerM3 = (long)Number(t, "wh_per_m3", at, 0, 0, 1e6),
                PowerWatts = (long)Number(t, "power_watts", at, 0, 0, 1e10),
                Site = Choice(t,"site", at, SiteRequirement.Anywhere),
                RawWater = Bool(t, "raw_water", at, false),
                WellDepthM = (int)Number(t, "well_depth", at, 0, 0, 5000),
                Boreholes = (int)Number(t, "boreholes", at, 1, 1, 1000),
                DrainMlPerS = (long)Number(t, "drain_ml_per_s", at, 0, 0, 1e12),
                WasteHeatPermille = (int)Number(t, "waste_heat_permille", at, 0, 0, 100_000),
                HeatRecovery = Bool(t, "heat_recovery", at, false),
                Size = (float)Exact(t, "size", at, 0, 0.5, 5000),
                CostCents = Cents(t, "cost", at),
                Category = Choice(t,"category", at, ConsumerCategory.Residential),
                Units = (int)Number(t, "units", at, 0, 0, 1_000_000),
                Floors = (int)Number(t, "floors", at, 0, 0, 500),
                Technologies = Technologies(t, at),
                Television = Bool(t, "television", at, false),
                SmallCell = Bool(t, "small_cell", at, false),
                SolarSite = Bool(t, "solar_site", at, false),
                HubHeightM = (float)Exact(t, "hub_height", at, 0, 0, 1000),
                RotorDiameterM = (float)Exact(t, "rotor_diameter", at, 0, 0, 1000),
                MaxWaterDepthM = (float)Exact(t, "max_water_depth", at, 0, 0, 11_000),
                Fuel = Choice(t,"fuel", at, PlantFuel.None),
                EfficiencyPermille = (int)Number(t, "efficiency_permille", at, 0, 0, 10_000),
                MinLoadPermille = (int)Number(t, "min_load_permille", at, 0, 0, 1000),
                RampPermillePerMinute = (int)Number(t, "ramp_permille_per_minute", at, 0, 0, 1000),
                EnergyWh = (long)Number(t, "energy_wh", at, 0, 0, 1e15),
                RoundTripPermille = (int)Number(t, "round_trip_permille", at, 0, 0, 1000),
                Model = Has(t, "model") ? String(t, "model", at) : null,
                Family = Family(t, at),
                Order = (int)Number(t, "order", at, UtilityFamilies.DefaultOrder, 0, 1_000_000),
            };

            // A type that names no family goes where what it is puts it.
            type.Family ??= UtilityFamilies.DefaultFor(type);

            if (type.Model != null && type.Model.IndexOf('/') <= 0)
                throw new ContentException($"{at}: 'model' must be an asset id, \"package/asset\"");

            if (type.Role == FacilityRole.Transformer && type.Kind == UtilityKind.Power && type.LowRating == 0)
                throw new ContentException($"{at}: a transformer needs 'low_rating', the voltage of its low side");
            if (type.Role == FacilityRole.Consumer && type.Units == 0)
                throw new ContentException($"{at}: a consumer stand-in needs 'units'");
            return type;
        }

        static TelecomTechnology[] Technologies(IDictionary<string, object> t, string at)
        {
            if (!Has(t, "technologies")) return Array.Empty<TelecomTechnology>();
            if (!(t["technologies"] is IList<object> list) || list.Count == 0)
                throw new ContentException($"{at}: 'technologies' must be a list of telecom technologies");
            var result = new TelecomTechnology[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is string s) || !TryEnum(s, out result[i]) || result[i] == TelecomTechnology.None)
                    throw new ContentException($"{at}: '{list[i]}' is not a telecom technology ({Names<TelecomTechnology>()})");
            }

            return result;
        }

        // ---------------------------------------------------------------- values

        /// <summary>A "family" key, or null when the type gives none; written like an id.</summary>
        static string Family(IDictionary<string, object> t, string at)
        {
            if (!Has(t, "family")) return null;
            string family = String(t, "family", at);
            foreach (char c in family)
            {
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '.' && c != '_' && c != '-')
                    throw new ContentException($"{at}: family '{family}' may hold only a-z, 0-9, '.', '_' and '-'");
            }

            return family;
        }

        static string Id(IDictionary<string, object> t, string where)
        {
            string id = String(t, "id", where);
            if (Encoding.UTF8.GetByteCount(id) > MaxIdBytes) throw new ContentException($"{where}: id '{id}' is longer than {MaxIdBytes} bytes");
            foreach (char c in id)
            {
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9') && c != '.' && c != '_' && c != '-')
                    throw new ContentException($"{where}: id '{id}' may hold only a-z, 0-9, '.', '_' and '-'");
            }

            return id;
        }

        static void Known(IDictionary<string, object> t, HashSet<string> keys, string at)
        {
            foreach (string key in t.Keys)
            {
                if (!keys.Contains(key)) throw new ContentException($"{at}: '{key}' is not known here");
            }
        }

        static bool Has(IDictionary<string, object> t, string key) => t.TryGetValue(key, out object v) && v != null;

        static IEnumerable<IDictionary<string, object>> List(IDictionary<string, object> root, string key, string where)
        {
            if (!Has(root, key)) yield break;
            if (!(root[key] is IList<object> list)) throw new ContentException($"{where}: '{key}' must be a list of tables");
            foreach (object item in list)
            {
                if (!(item is IDictionary<string, object> t)) throw new ContentException($"{where}: '{key}' must be a list of tables");
                yield return t;
            }
        }

        static string String(IDictionary<string, object> t, string key, string where)
        {
            if (!t.TryGetValue(key, out object v) || !(v is string s) || s.Length == 0)
                throw new ContentException($"{where}: '{key}' must be a non-empty string");
            return s;
        }

        static bool Bool(IDictionary<string, object> t, string key, string where, bool fallback)
        {
            if (!Has(t, key)) return fallback;
            return t[key] is bool b ? b : throw new ContentException($"{where}: '{key}' must be true or false");
        }

        /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/> (rounded, half to even).</summary>
        static double Number(IDictionary<string, object> t, string key, string where, double fallback, double min, double max)
        {
            if (!Has(t, key)) return fallback;
            if (!(t[key] is double d) || double.IsNaN(d) || double.IsInfinity(d)) throw new ContentException($"{where}: '{key}' must be a number");
            d = Math.Round(d, MidpointRounding.ToEven);
            if (d < min || d > max) throw new ContentException($"{where}: '{key}' must be from {min} to {max}");
            return d;
        }

        /// <summary>A number to the centimetre, from <paramref name="min"/> to <paramref name="max"/>.</summary>
        static double Exact(IDictionary<string, object> t, string key, string where, double fallback, double min, double max)
        {
            if (!Has(t, key)) return fallback;
            if (!(t[key] is double d) || double.IsNaN(d) || double.IsInfinity(d)) throw new ContentException($"{where}: '{key}' must be a number");
            d = Math.Round(d, 2, MidpointRounding.ToEven);
            if (d < min || d > max) throw new ContentException($"{where}: '{key}' must be from {min} to {max}");
            return d;
        }

        static long Cents(IDictionary<string, object> t, string key, string where)
        {
            if (!Has(t, key)) return 0;
            if (!(t[key] is double d) || double.IsNaN(d) || d < 0 || d > 1e12) throw new ContentException($"{where}: '{key}' must be an amount from 0");
            return (long)Math.Round(d * 100, MidpointRounding.ToEven);
        }

        static T Choice<T>(IDictionary<string, object> t, string key, string where, T fallback, bool required = false) where T : struct, System.Enum
        {
            if (!Has(t, key))
            {
                if (required) throw new ContentException($"{where}: '{key}' is needed ({Names<T>()})");
                return fallback;
            }

            if (!(t[key] is string s) || !TryEnum(s, out T value))
                throw new ContentException($"{where}: '{key}' must be one of {Names<T>()}, not '{t[key]}'");
            return value;
        }

        static bool TryEnum<T>(string text, out T value) where T : struct, System.Enum
        {
            foreach (T v in System.Enum.GetValues(typeof(T)))
            {
                if (Snake(v.ToString()) == text)
                {
                    value = v;
                    return true;
                }
            }

            value = default;
            return false;
        }

        static string Names<T>() where T : struct, System.Enum =>
            string.Join(", ", System.Enum.GetNames(typeof(T)).Select(Snake));

        /// <summary>PowerLowVoltage to power_low_voltage, CableTv to cable_tv.</summary>
        public static string Snake(string pascal)
        {
            var b = new StringBuilder(pascal.Length + 4);
            for (int i = 0; i < pascal.Length; i++)
            {
                char c = pascal[i];
                if (char.IsUpper(c))
                {
                    if (i > 0) b.Append('_');
                    b.Append(char.ToLowerInvariant(c));
                }
                else
                {
                    b.Append(c);
                }
            }

            return b.ToString();
        }
    }
}
