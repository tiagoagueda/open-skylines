using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Transport
{
    /// <summary>The types of one catalogue, in catalogue order (what the tools offer), found by id.</summary>
    public sealed class TransportTypeList<T> where T : class
    {
        readonly List<T> m_All = new List<T>();
        readonly Dictionary<string, int> m_Index = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Func<T, string> m_Key;

        public TransportTypeList(Func<T, string> key)
        {
            m_Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        public IReadOnlyList<T> All => m_All;

        public int Count => m_All.Count;

        /// <summary>The type with this id, or null.</summary>
        public T Find(string id) => id != null && m_Index.TryGetValue(id, out int i) ? m_All[i] : null;

        /// <summary>Adds a type at the end, or replaces the one with its id where it stands.</summary>
        public void Add(T type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            string id = m_Key(type);
            if (m_Index.TryGetValue(id, out int at))
            {
                m_All[at] = type;
                return;
            }

            m_Index[id] = m_All.Count;
            m_All.Add(type);
        }

        /// <summary>Puts the types in order (a stable sort).</summary>
        public void Sort(Func<T, int> rank)
        {
            List<T> sorted = m_All.OrderBy(rank).ToList();
            m_All.Clear();
            m_Index.Clear();
            foreach (T t in sorted)
            {
                Add(t);
            }
        }
    }

    /// <summary>
    /// The transport types in play (issue #79): car parks, depots, stops and
    /// stations (<see cref="TransportCatalog"/>), ferries, monorails, cable
    /// cars, balloon fields and airship masts, street lifts, funiculars, airports and the
    /// airliners they plan for, and the figures tunnel bores are sized with
    /// (<see cref="TunnelProfiles"/>). They are package data, TOML files a
    /// package lists in its manifest (<c>transport = ["transport/facilities.toml"]</c>),
    /// each naming its catalogue (<see cref="Read"/> has the format). The base
    /// game's are the package <c>core.transport</c>.
    ///
    /// <see cref="Current"/> is what the game uses. Until a game starts (and
    /// in tests) it is the base game's, read from <c>core.transport</c> in the
    /// base packages folder; <c>GameContent.StartGame</c> puts every loaded
    /// package's in play (<see cref="Load"/>): the base game's first, then each
    /// package's in load order, a type with an id already there replacing it
    /// where it stands. Placed facilities and lines keep their type's id, so
    /// saves need nothing more; a type that is gone (its mod removed) is not
    /// found, as for any unknown id. See docs/MODDING.md "Transport types".
    /// </summary>
    public sealed class TransportContent
    {
        public const string BasePackage = "core.transport";
        public const string ManifestKey = "transport";

        public const string FacilitiesCatalog = "facilities";
        public const string FerriesCatalog = "ferries";
        public const string MonorailsCatalog = "monorails";
        public const string CableCarsCatalog = "cable-cars";
        public const string AirToursCatalog = "air-tours";
        public const string StreetLiftsCatalog = "street-lifts";
        public const string FunicularsCatalog = "funiculars";
        public const string AirportsCatalog = "airports";
        public const string AircraftCatalog = "aircraft";
        public const string TunnelProfilesCatalog = "tunnel-profiles";

        /// <summary>Ride-hailing apps, robotaxi fleets and car sharing schemes (issues #422 to #424).</summary>
        public const string MobilityCatalog = "mobility";

        /// <summary>Tankers and gas carriers, and their river barges (issue #428).</summary>
        public const string TankersCatalog = "tankers";

        /// <summary>Passenger helicopter shuttles and air taxis (issue #425).</summary>
        public const string HelicoptersCatalog = "helicopters";

        public readonly TransportTypeList<TransportFacilityType> Facilities = new TransportTypeList<TransportFacilityType>(t => t.Id);
        public readonly TransportTypeList<FerryType> Ferries = new TransportTypeList<FerryType>(t => t.Id);
        public readonly TransportTypeList<MonorailType> Monorails = new TransportTypeList<MonorailType>(t => t.Id);
        public readonly TransportTypeList<RopewayType> CableCars = new TransportTypeList<RopewayType>(t => t.Id);
        public readonly TransportTypeList<AirTourType> AirTours = new TransportTypeList<AirTourType>(t => t.Id);
        public readonly TransportTypeList<StreetLiftType> StreetLifts = new TransportTypeList<StreetLiftType>(t => t.Id);
        public readonly TransportTypeList<FunicularType> Funiculars = new TransportTypeList<FunicularType>(t => t.Id);
        public readonly TransportTypeList<AirportType> Airports = new TransportTypeList<AirportType>(t => t.Id);
        public readonly TransportTypeList<MobilityServiceType> Mobility = new TransportTypeList<MobilityServiceType>(t => t.Id);
        public readonly TransportTypeList<TankerType> Tankers = new TransportTypeList<TankerType>(t => t.Id);
        public readonly TransportTypeList<HelicopterServiceType> Helicopters = new TransportTypeList<HelicopterServiceType>(t => t.Id);

        /// <summary>The airliners, smallest first (by <see cref="AircraftCategory.Class"/>), one per class.</summary>
        public readonly TransportTypeList<AircraftCategory> Aircraft = new TransportTypeList<AircraftCategory>(a => KebabCase(a.Class.ToString()));

        /// <summary>The figures tunnel bores are sized with; each value is unset (0) until a file gives it.</summary>
        public readonly TunnelProfileFigures Tunnels = new TunnelProfileFigures();

        // ------------------------------------------------------------ in play

        static readonly object s_Lock = new object();
        static TransportContent s_Current;
        static readonly List<string> s_BaseErrors = new List<string>();

        /// <summary>
        /// The types the game uses. Never null: the base game's (read once from
        /// <c>core.transport</c>) until a game puts its packages' in play;
        /// setting null goes back to those.
        /// </summary>
        public static TransportContent Current
        {
            get
            {
                lock (s_Lock)
                {
                    if (s_Current == null)
                    {
                        s_BaseErrors.Clear();
                        s_Current = LoadBase(s_BaseErrors);
                    }

                    return s_Current;
                }
            }
            set
            {
                lock (s_Lock)
                {
                    s_Current = value;
                }
            }
        }

        /// <summary>What went wrong reading the base game's types for <see cref="Current"/> (empty when nothing did).</summary>
        public static IReadOnlyList<string> BaseErrors
        {
            get
            {
                lock (s_Lock)
                {
                    return s_BaseErrors.ToArray();
                }
            }
        }

        /// <summary>
        /// The types of a game's packages: the base game's first (from
        /// <c>core.transport</c> in <paramref name="loadOrder"/>, or from the
        /// base packages folder when the set leaves it out, so a game always
        /// has them), then each package's in load order. A broken file or type
        /// is left out and reported in <paramref name="errors"/>, not the package.
        /// </summary>
        public static TransportContent Load(IEnumerable<ModPackage> loadOrder, List<string> errors)
        {
            List<ModPackage> packages = (loadOrder ?? Enumerable.Empty<ModPackage>()).ToList();
            var content = new TransportContent();
            ModPackage core = packages.FirstOrDefault(p => p.Id == BasePackage);
            if (core != null)
            {
                content.AddPackage(core, errors);
            }
            else
            {
                content.AddBase(errors);
            }

            foreach (ModPackage package in packages)
            {
                if (package != core)
                {
                    content.AddPackage(package, errors);
                }
            }

            content.Finish(errors);
            return content;
        }

        /// <summary>The base game's types, read from <c>core.transport</c> (<see cref="BasePackageFolder"/>).</summary>
        public static TransportContent LoadBase(List<string> errors)
        {
            var content = new TransportContent();
            content.AddBase(errors);
            content.Finish(errors);
            return content;
        }

        void AddBase(List<string> errors)
        {
            string path = BasePackageFolder();
            if (path == null)
            {
                errors.Add($"{BasePackage}: the base game's transport types are not installed");
                return;
            }

            try
            {
                using ModPackage package = ModPackage.Open(path);
                AddPackage(package, errors);
            }
            catch (ModException e)
            {
                errors.Add($"{BasePackage}: {e.Message}");
            }
        }

        /// <summary>
        /// Where <c>core.transport</c> is: its folder or packed file in the
        /// base packages folder, or (running from a checkout of the sources,
        /// as the plain .NET tests do) in the nearest Assets/StreamingAssets/Packages
        /// above the working directory. Null when it is nowhere.
        /// </summary>
        public static string BasePackageFolder()
        {
            var folders = new List<string> { ModPaths.BasePackagesFolder };
            foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (string d = string.IsNullOrEmpty(start) ? null : Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    folders.Add(Path.Combine(d, "Assets", "StreamingAssets", "Packages"));
                }
            }

            foreach (string folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                string unpacked = Path.Combine(folder, BasePackage);
                if (File.Exists(Path.Combine(unpacked, ModManifest.FileName))) return unpacked;
                string packed = Directory.GetFiles(folder, BasePackage + "-*" + ModPaths.Extension).OrderBy(f => f, StringComparer.Ordinal).LastOrDefault();
                if (packed != null) return packed;
            }

            return null;
        }

        /// <summary>The files a package's manifest lists under <c>transport</c>.</summary>
        public static IReadOnlyList<string> Files(ModManifest manifest, List<string> errors)
        {
            if (manifest?.Raw == null || !manifest.Raw.TryGetValue(ManifestKey, out object v)) return Array.Empty<string>();
            if (v is List<object> list && list.All(x => x is string s && s.Length > 0)) return list.Cast<string>().ToArray();
            errors.Add($"{manifest.Id}: '{ManifestKey}' must be a list of file names");
            return Array.Empty<string>();
        }

        /// <summary>Adds the types of every file a package lists under <c>transport</c>; returns how many were added.</summary>
        public int AddPackage(ModPackage package, List<string> errors)
        {
            int count = 0;
            foreach (string path in Files(package.Manifest, errors))
            {
                string where = $"{package.Id}: {path}";
                string text;
                try
                {
                    if (!package.Exists(path))
                    {
                        errors.Add($"{where} is listed under {ManifestKey} but is not in the package");
                        continue;
                    }

                    text = package.ReadText(path);
                }
                catch (ModException e)
                {
                    errors.Add($"{where}: {e.Message}");
                    continue;
                }

                count += AddFile(where, text, errors);
            }

            return count;
        }

        /// <summary>Adds the types of one TOML file's text; returns how many were added.</summary>
        public int AddFile(string where, string text, List<string> errors)
        {
            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(text);
            }
            catch (TomlLite.ParseException e)
            {
                errors.Add($"{where}: {e.Message}");
                return 0;
            }

            return Read(where, root, errors);
        }

        /// <summary>
        /// Adds the types of one file, read into a tree (tables as
        /// dictionaries, numbers as long or double). Format:
        /// <code>
        /// catalog = "facilities"   # facilities, ferries, monorails, cable-cars, air-tours, street-lifts, funiculars, airports, aircraft, tunnel-profiles
        ///
        /// ["someone.bus.depot.small"]          # one table per type, named by its id (by its class for aircraft)
        /// name = "Small bus depot, 12 buses"   # English, translated through the package's languages
        /// kind = "bus-depot"
        /// asset_id = "someone.depots/small-bus-depot"
        /// cost_key = "bus_depot"               # its row in the ruleset's transport_facilities table
        /// width = 30.0                         # the type's fields, snake_case (BusBays: bus_bays)
        /// depth = 40.0
        /// bus_bays = 12
        /// jobs = 30
        /// </code>
        /// The keys are the type's fields (<see cref="TransportFacilityType"/>,
        /// <see cref="FerryType"/>, <see cref="MonorailType"/>, <see cref="RopewayType"/>,
        /// <see cref="AirTourType"/>, <see cref="StreetLiftType"/>, <see cref="FunicularType"/>,
        /// <see cref="AirportType"/>, <see cref="AircraftCategory"/>) in
        /// snake_case, in their units (money in cents, times of day in minutes
        /// after midnight); keys left out keep the field's default; choices
        /// (kinds, aircraft classes) in kebab-case. A type replaces one with
        /// its id whole. <c>tunnel-profiles</c> files set figures instead
        /// (<see cref="TunnelProfileFigures"/>), any of them, by table:
        /// <code>
        /// catalog = "tunnel-profiles"
        /// [circular]
        /// lining_share = 0.04
        /// </code>
        /// Returns how many types (or figures) were added.
        /// </summary>
        public int Read(string where, IDictionary<string, object> root, List<string> errors)
        {
            if (root == null || !root.TryGetValue("catalog", out object c) || !(c is string catalog))
            {
                errors.Add($"{where}: needs catalog = \"...\" ({string.Join(", ", s_Catalogs.Keys)}, {TunnelProfilesCatalog})");
                return 0;
            }

            if (catalog == TunnelProfilesCatalog)
            {
                return ReadTunnels(where, root, errors);
            }

            if (!s_Catalogs.TryGetValue(catalog, out Catalog spec))
            {
                errors.Add($"{where}: catalog '{catalog}' is unknown ({string.Join(", ", s_Catalogs.Keys)}, {TunnelProfilesCatalog})");
                return 0;
            }

            int count = 0;
            foreach (KeyValuePair<string, object> entry in root)
            {
                if (entry.Key == "catalog") continue;
                if (!(entry.Value is IDictionary<string, object> table))
                {
                    errors.Add($"{where}: '{entry.Key}' must be a [table] of a type");
                    continue;
                }

                var problems = new List<string>();
                object type = spec.Make(entry.Key, problems);
                if (type != null)
                {
                    Bind(type, table, spec, problems);
                    if (problems.Count == 0) spec.Check(type, table, problems);
                }

                if (problems.Count > 0)
                {
                    errors.Add($"{where}: {entry.Key}: {string.Join("; ", problems)}");
                    continue;
                }

                spec.Add(this, type);
                count++;
            }

            return count;
        }

        /// <summary>After every file: airliners smallest first, and any tunnel figure no file gave reported.</summary>
        void Finish(List<string> errors)
        {
            Aircraft.Sort(a => (int)a.Class);
            foreach (string missing in Tunnels.Missing())
            {
                errors.Add($"{BasePackage}: no {TunnelProfilesCatalog} file gives {missing}");
            }
        }

        int ReadTunnels(string where, IDictionary<string, object> root, List<string> errors)
        {
            int count = 0;
            foreach (KeyValuePair<string, object> entry in root)
            {
                if (entry.Key == "catalog") continue;
                if (!(entry.Value is IDictionary<string, object> table))
                {
                    errors.Add($"{where}: '{entry.Key}' must be a [table] ({string.Join(", ", TunnelProfileFigures.Tables)})");
                    continue;
                }

                foreach (KeyValuePair<string, object> figure in table)
                {
                    string at = $"{where}: [{entry.Key}] {figure.Key}";
                    if (!TryNumber(figure.Value, out double d) || !(d > 0) || d > 100)
                    {
                        errors.Add($"{at} must be a number above 0 (metres, or a share)");
                        continue;
                    }

                    if (!Tunnels.Set(entry.Key, figure.Key, (float)d))
                    {
                        errors.Add($"{at} is unknown ({TunnelProfileFigures.KeysOf(entry.Key)})");
                        continue;
                    }

                    count++;
                }
            }

            return count;
        }

        // ------------------------------------------------------------ catalogues

        sealed class Catalog
        {
            public Type Type;

            /// <summary>Keys the table must give.</summary>
            public string[] Required = Array.Empty<string>();

            /// <summary>A new type for a table name (its id), or null with the problem.</summary>
            public Func<string, List<string>, object> Make;

            public Action<object, IDictionary<string, object>, List<string>> Extra = (_, __, ___) => { };

            public Action<TransportContent, object> Add;

            public void Check(object type, IDictionary<string, object> table, List<string> problems)
            {
                foreach (string key in Required)
                {
                    if (!table.ContainsKey(key)) problems.Add($"'{key}' is needed");
                }

                if (problems.Count == 0) Extra(type, table, problems);
            }
        }

        static Catalog Of<T>(string[] required, Action<TransportContent, T> add, Action<T, List<string>> check = null) where T : class, new() => new Catalog
        {
            Type = typeof(T),
            Required = required,
            Make = (id, problems) =>
            {
                var t = new T();
                typeof(T).GetField("Id").SetValue(t, id);
                return t;
            },
            Extra = (o, _, problems) => check?.Invoke((T)o, problems),
            Add = (content, o) => add(content, (T)o),
        };

        static readonly Dictionary<string, Catalog> s_Catalogs = new Dictionary<string, Catalog>(StringComparer.Ordinal)
        {
            [FacilitiesCatalog] = Of<TransportFacilityType>(new[] { "name", "kind", "asset_id", "cost_key", "width", "depth" }, (c, t) => c.Facilities.Add(t), CheckFacility),
            [FerriesCatalog] = Of<FerryType>(new[] { "name", "asset_id", "passengers", "cruise_speed", "length_metres" }, (c, t) => c.Ferries.Add(t),
                (t, p) => Positive(p, ("cruise_speed", t.CruiseSpeed), ("length_metres", t.LengthMetres))),
            [MonorailsCatalog] = Of<MonorailType>(new[] { "name", "car_places", "cars_per_train", "car_length_m", "top_speed_ms", "acceleration_ms2", "max_span_m", "max_stations" },
                (c, t) => c.Monorails.Add(t), (t, p) =>
                {
                    Positive(p, ("car_places", t.CarPlaces), ("cars_per_train", t.CarsPerTrain), ("car_length_m", t.CarLengthM), ("top_speed_ms", t.TopSpeedMs),
                        ("acceleration_ms2", t.AccelerationMs2), ("max_span_m", t.MaxSpanM));
                    if (t.MaxStations < 2) p.Add("'max_stations' must be at least 2");
                    OpeningHours(p, t.OpenMinute, t.CloseMinute);
                }),
            [CableCarsCatalog] = Of<RopewayType>(new[] { "name", "cabin_seats", "line_speed", "cabin_interval_seconds", "max_span_metres", "max_stations" },
                (c, t) => c.CableCars.Add(t), (t, p) =>
                {
                    Positive(p, ("cabin_seats", t.CabinSeats), ("line_speed", t.LineSpeed), ("cabin_interval_seconds", t.CabinIntervalSeconds), ("max_span_metres", t.MaxSpanMetres));
                    if (t.MaxStations < 2) p.Add("'max_stations' must be at least 2");
                    OpeningHours(p, t.OpenMinute, t.CloseMinute);
                }),
            [AirToursCatalog] = Of<AirTourType>(new[] { "name", "kind", "craft", "seats", "flight_minutes", "launch_minutes" }, (c, t) => c.AirTours.Add(t), (t, p) =>
            {
                Positive(p, ("craft", t.Craft), ("seats", t.Seats), ("flight_minutes", t.FlightMinutes));
                for (int i = 0; i < t.LaunchMinutes.Length; i++)
                {
                    if (t.LaunchMinutes[i] >= 24 * 60 || (i > 0 && t.LaunchMinutes[i] <= t.LaunchMinutes[i - 1]))
                    {
                        p.Add("'launch_minutes' must be minutes after midnight (below 1440), in order");
                        break;
                    }
                }
            }),
            [StreetLiftsCatalog] = Of<StreetLiftType>(new[] { "name", "cabins", "cabin_capacity", "speed_ms", "max_rise", "width", "depth" }, (c, t) => c.StreetLifts.Add(t),
                (t, p) => Positive(p, ("cabins", t.Cabins), ("cabin_capacity", t.CabinCapacity), ("speed_ms", t.SpeedMs), ("max_rise", t.MaxRise), ("width", t.Width), ("depth", t.Depth))),
            [FunicularsCatalog] = Of<FunicularType>(new[] { "name", "gauge_mm", "car_places", "car_length_m", "speed_ms", "acceleration_ms2", "max_gradient_pct", "max_length_m" },
                (c, t) => c.Funiculars.Add(t), (t, p) =>
                {
                    Positive(p, ("gauge_mm", t.GaugeMm), ("car_places", t.CarPlaces), ("car_length_m", t.CarLengthM), ("speed_ms", t.SpeedMs), ("acceleration_ms2", t.AccelerationMs2));
                    if (!(t.MinGradientPct < t.MaxGradientPct)) p.Add("'min_gradient_pct' must be below 'max_gradient_pct'");
                    if (!(t.MinLengthM < t.MaxLengthM)) p.Add("'min_length_m' must be below 'max_length_m'");
                }),
            [AirportsCatalog] = Of<AirportType>(new[] { "name", "terminal_asset", "min_runway_m", "max_runway_m", "default_runway_m", "code_number" },
                (c, t) => c.Airports.Add(t), (t, p) =>
                {
                    if (!(t.MinRunwayM > 0 && t.MinRunwayM <= t.DefaultRunwayM && t.DefaultRunwayM <= t.MaxRunwayM))
                        p.Add("runway lengths must be 0 < min_runway_m <= default_runway_m <= max_runway_m");
                    if (t.CodeNumber < 1 || t.CodeNumber > 4) p.Add("'code_number' must be 1 to 4");
                }),
            [MobilityCatalog] = Of<MobilityServiceType>(new[] { "name", "kind" }, (c, t) => c.Mobility.Add(t), (t, p) =>
            {
                if (t.Kind == MobilityKind.RideHail && t.DriversPer10k <= 0) p.Add("a ride-hailing service needs 'drivers_per10k' above 0");
                if (t.Kind != MobilityKind.RideHail && t.StationAsset == null && t.FleetPer10k <= 0) p.Add("'fleet_per10k' must be above 0");
                if (t.Kind != MobilityKind.CarShare && t.StationAsset != null) p.Add("only car sharing has stations");
                if (t.StationAsset != null && t.StationBays < 1) p.Add("'station_bays' must be at least 1");
                if (t.MaxSurgeBp < 10_000) p.Add("'max_surge_bp' must be at least 10000 (no surge)");
                if (t.CommissionBp > 10_000 || t.DeadheadBp > 100_000) p.Add("'commission_bp' is at most 10000 and 'deadhead_bp' at most 100000");
                if (!(t.MaxWalkMetres > 0f)) p.Add("'max_walk_metres' must be above 0");
            }),
            [TankersCatalog] = Of<TankerType>(new[] { "name", "cargo", "asset_id", "cargo_tonnes", "draught_m", "length_m" }, (c, t) => c.Tankers.Add(t), (t, p) =>
            {
                Positive(p, ("cargo_tonnes", t.CargoTonnes), ("draught_m", t.DraughtM), ("length_m", t.LengthM), ("pump_tonnes_per_hour", t.PumpTonnesPerHour));
                if (t.Cargo != PortCargo.Liquid && t.Cargo != PortCargo.Gas) p.Add("'cargo' must be liquid or gas");
            }),
            [HelicoptersCatalog] = Of<HelicopterServiceType>(new[] { "name", "vehicle_asset", "seats", "cruise_speed_ms" }, (c, t) => c.Helicopters.Add(t), (t, p) =>
            {
                Positive(p, ("seats", t.Seats), ("cruise_speed_ms", t.CruiseSpeedMs), ("headway_minutes", t.HeadwayMinutes));
                OpeningHours(p, t.OpenMinute, t.CloseMinute);
            }),
            [AircraftCatalog] = new Catalog
            {
                Type = typeof(AircraftCategory),
                Required = new[] { "name", "asset_id", "seats", "take_off_run_m" },
                Make = (id, problems) =>
                {
                    if (TryEnum(typeof(AircraftClass), id, out object cls)) return new AircraftCategory { Class = (AircraftClass)cls };
                    problems.Add($"an aircraft table is named by its class ({Choices(typeof(AircraftClass))})");
                    return null;
                },
                Add = (content, o) => content.Aircraft.Add((AircraftCategory)o),
            },
        };

        static void CheckFacility(TransportFacilityType t, List<string> problems)
        {
            Positive(problems, ("width", t.Width), ("depth", t.Depth));
            if (!(t.MinLevels >= 1 && t.MinLevels <= t.DefaultLevels && t.DefaultLevels <= t.MaxLevels))
                problems.Add("levels must be 1 <= min_levels <= default_levels <= max_levels");
            if (t.IsUnderground && (t.MaxLevels > TransportCatalog.MaxUndergroundLevels || !(t.LevelHeight > 0f)))
                problems.Add($"an underground car park needs level_height above 0 and at most {TransportCatalog.MaxUndergroundLevels} levels");
            if (t.Kind == TransportFacilityKind.RailStation && !(t.PlatformMetres > 0f))
                problems.Add("a rail station needs platform_metres");
            if (t.IsUndergroundDepot && !(t.PlatformMetres > 0f))
                problems.Add("an underground depot needs platform_metres (the length of its stabling roads)");
            Transit.DepotYards.Check(t, problems);
            TransportNeeds.Check(t, problems);
        }

        static void Positive(List<string> problems, params (string key, double value)[] values)
        {
            foreach ((string key, double value) in values)
            {
                if (!(value > 0)) problems.Add($"'{key}' must be above 0");
            }
        }

        static void OpeningHours(List<string> problems, int open, int close)
        {
            if (!(open < close && close <= 24 * 60)) problems.Add("'open_minute' must come before 'close_minute' (minutes after midnight, at most 1440)");
        }

        // ------------------------------------------------------------ fields from keys

        /// <summary>Sets a type's fields from a table's keys (snake_case of the field names).</summary>
        static void Bind(object target, IDictionary<string, object> table, Catalog spec, List<string> problems)
        {
            foreach (KeyValuePair<string, object> pair in table)
            {
                string fieldName = PascalCase(pair.Key);
                FieldInfo field = fieldName == "Id" || (spec.Type == typeof(AircraftCategory) && fieldName == "Class")
                    ? null
                    : spec.Type.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance);
                if (field == null || field.IsInitOnly || pair.Key != SnakeCase(fieldName))
                {
                    problems.Add($"'{pair.Key}' is not a key of {spec.Type.Name}");
                    continue;
                }

                if (TryConvert(pair.Value, field.FieldType, out object value, out string expected))
                {
                    field.SetValue(target, value);
                }
                else
                {
                    problems.Add($"'{pair.Key}' must be {expected}");
                }
            }
        }

        static bool TryConvert(object raw, Type type, out object value, out string expected)
        {
            value = null;
            expected = "a number from 0";
            if (type == typeof(string))
            {
                expected = "text";
                if (raw is string s && s.Length > 0) value = s;
            }
            else if (type == typeof(bool))
            {
                expected = "true or false";
                if (raw is bool b) value = b;
            }
            else if (type.IsEnum)
            {
                expected = $"one of {Choices(type)}";
                if (raw is string s && TryEnum(type, s, out object e)) value = e;
            }
            else if (type == typeof(string[]))
            {
                expected = "a list of words";
                if (raw is IList<object> words && words.Count <= 64)
                {
                    var texts = new string[words.Count];
                    for (int i = 0; i < texts.Length; i++)
                    {
                        if (!(words[i] is string w) || w.Length == 0 || w.Length > 64) return false;
                        texts[i] = w;
                    }

                    value = texts;
                }
            }
            else if (type == typeof(int[]))
            {
                expected = "a list of whole numbers from 0";
                if (raw is IList<object> list)
                {
                    var ints = new int[list.Count];
                    for (int i = 0; i < ints.Length; i++)
                    {
                        if (!TryWhole(list[i], int.MaxValue, out long l)) return false;
                        ints[i] = (int)l;
                    }

                    value = ints;
                }
            }
            else if (type == typeof(int))
            {
                expected = "a whole number from 0";
                if (TryWhole(raw, int.MaxValue, out long l)) value = (int)l;
            }
            else if (type == typeof(long))
            {
                expected = "a whole number from 0";
                if (TryWhole(raw, long.MaxValue, out long l)) value = l;
            }
            else if (type == typeof(float))
            {
                if (TryNumber(raw, out double d) && d >= 0 && d <= float.MaxValue) value = (float)d;
            }
            else if (type == typeof(double))
            {
                if (TryNumber(raw, out double d) && d >= 0) value = d;
            }
            else
            {
                expected = "set in code, not in a file";
            }

            return value != null;
        }

        static bool TryNumber(object raw, out double d)
        {
            switch (raw)
            {
                case long l:
                    d = l;
                    return true;
                case double x when !double.IsNaN(x) && !double.IsInfinity(x):
                    d = x;
                    return true;
                default:
                    d = 0;
                    return false;
            }
        }

        static bool TryWhole(object raw, long max, out long l)
        {
            switch (raw)
            {
                case long v when v >= 0 && v <= max:
                    l = v;
                    return true;
                case double d when d >= 0 && d <= max && d == Math.Floor(d):
                    l = (long)d;
                    return true;
                default:
                    l = 0;
                    return false;
            }
        }

        static bool TryEnum(Type type, string text, out object value)
        {
            value = null;
            string name = PascalCase(text.Replace('-', '_'));
            if (text != KebabCase(name) || !Enum.IsDefined(type, name)) return false;
            value = Enum.Parse(type, name);
            return true;
        }

        static string Choices(Type enumType) => string.Join(", ", Enum.GetNames(enumType).Select(KebabCase));

        /// <summary>bus_bays to BusBays.</summary>
        public static string PascalCase(string snake)
        {
            var sb = new StringBuilder(snake.Length);
            foreach (string part in snake.Split('_'))
            {
                if (part.Length == 0) continue;
                sb.Append(char.ToUpperInvariant(part[0])).Append(part, 1, part.Length - 1);
            }

            return sb.ToString();
        }

        /// <summary>BusBays to bus_bays.</summary>
        public static string SnakeCase(string pascal) => KebabCase(pascal).Replace('-', '_');

        /// <summary>NarrowBody to narrow-body.</summary>
        public static string KebabCase(string pascal)
        {
            var sb = new StringBuilder(pascal.Length + 4);
            for (int i = 0; i < pascal.Length; i++)
            {
                char ch = pascal[i];
                if (char.IsUpper(ch) && i > 0) sb.Append('-');
                sb.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }
}
