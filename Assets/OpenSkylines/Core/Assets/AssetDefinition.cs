using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a building is for. Decides its capacity and where it may grow.</summary>
    public enum BuildingType
    {
        Residential,
        Commercial,
        Office,
        Industrial,
        Agricultural,
        /// <summary>Public services: schools, hospitals, police, fire, deathcare...</summary>
        Service,
        /// <summary>Stations, depots, terminals.</summary>
        Transport,
        /// <summary>Plants, pumping stations, substations, treatment works.</summary>
        Utility,
        /// <summary>Unique buildings placed by hand.</summary>
        Landmark,
        /// <summary>Street furniture and trees: lamps, benches, bins, bus shelters. Smaller than a building, with no storeys or capacity.</summary>
        Prop,
        /// <summary>Cars, buses, trains, boats, aircraft: things that move. Described by a [vehicle] table instead of capacity and underground.</summary>
        Vehicle,
    }

    /// <summary>What a vehicle moves on.</summary>
    public enum VehicleMode
    {
        Road,
        Rail,
        Water,
        Air,
    }

    /// <summary>Units a model file was made in. glTF says metres; some exporters forget.</summary>
    public enum ModelUnits
    {
        Metres,
        Centimetres,
        Millimetres,
        Inches,
        Feet,
    }

    /// <summary>
    /// One community asset: <c>assets/&lt;id&gt;/asset.toml</c> in a package,
    /// next to its glTF model. Written by the asset editor and read by the
    /// game with this same class, so both always agree. Lengths are metres,
    /// in the model's axes (glTF: +Y up, the front faces +Z; width is along
    /// X, depth along Z). Example:
    /// <code>
    /// id = "pombaline-corner"
    /// name = "Pombaline corner building"
    /// type = "residential"
    /// zones = ["residential", "mixed"]
    /// model = "model.glb"
    /// model_units = "m"
    /// width_m = 12.0
    /// depth_m = 18.0
    /// height_m = 21.5
    /// storeys = 5
    ///
    /// [capacity]
    /// households = 10
    /// jobs = 4
    ///
    /// [underground]
    /// basement_levels = 1
    /// depth_m = 4.0
    /// footprint = [[-6.0, -9.0], [6.0, -9.0], [6.0, 9.0], [-6.0, 9.0]]
    /// </code>
    /// </summary>
    public sealed class AssetDefinition
    {
        public const string FileName = "asset.toml";
        /// <summary>Folder of a package that holds one sub-folder per asset.</summary>
        public const string Folder = "assets";

        /// <summary>
        /// Land-use groups a building can fit, as the rulesets name them
        /// (<c>OpenSkylines.Scripting.LandUseGroup</c>; a test keeps the two in step).
        /// </summary>
        public static readonly string[] ZoneGroups = { "residential", "commercial", "industrial", "mixed", "agricultural", "natural", "protected" };

        /// <summary>Default depth of one basement level, floor to floor plus slab.</summary>
        public const double LevelDepthMetres = 3.5;
        /// <summary>Foundations alone, for a building with no basement.</summary>
        public const double FoundationMetres = 1.5;

        static readonly Regex s_IdPattern = new Regex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant);

        public string Id = string.Empty;
        public string Name = string.Empty;
        public string Description = string.Empty;
        public BuildingType Type = BuildingType.Residential;
        public List<string> Zones = new List<string>();
        /// <summary>The model file, relative to the asset's folder.</summary>
        public string Model = "model.glb";
        public ModelUnits Units = ModelUnits.Metres;
        public double WidthMetres;
        public double DepthMetres;
        public double HeightMetres;
        public int Storeys = 1;
        public int Households;
        public int Jobs;
        /// <summary>Visitors at once (shops, venues) or places (school pupils, hospital beds).</summary>
        public int Visitors;
        /// <summary>Levels below ground. Every building takes at least its foundations.</summary>
        public int BasementLevels = 1;
        /// <summary>How deep the building goes below ground, foundations included.</summary>
        public double UndergroundDepthMetres = LevelDepthMetres + FoundationMetres;
        /// <summary>Outline of what is underground, for clash checks with tunnels and pipes (x, z).</summary>
        public List<(double X, double Z)> UndergroundFootprint = new List<(double, double)>();

        /// <summary>Vehicles only: what it moves on.</summary>
        public VehicleMode Mode = VehicleMode.Road;
        /// <summary>Vehicles only: top speed in service, km/h.</summary>
        public double MaxSpeedKmh;
        /// <summary>Vehicles only: passengers it carries, seated and standing (crew and driver not counted).</summary>
        public int Passengers;
        /// <summary>Vehicles only: payload in tonnes.</summary>
        public double CargoTonnes;

        /// <summary>Car parks: bays for cars, all levels together ([transport] parking_spaces).</summary>
        public int ParkingSpaces;
        /// <summary>Car parks: levels the bays are on, decks above ground and basements below together.</summary>
        public int ParkingLevels;
        /// <summary>Bus depots: buses it holds overnight.</summary>
        public int BusBays;
        /// <summary>Bus stops: buses that can stop at once.</summary>
        public int StopBays;
        /// <summary>Tram depots: trams it holds overnight.</summary>
        public int TramBays;

        /// <summary>True when the asset has a [transport] table: a car park, a depot or a stop.</summary>
        public bool HasTransport => ParkingSpaces != 0 || ParkingLevels != 0 || BusBays != 0 || StopBays != 0 || TramBays != 0;

        /// <summary>
        /// Vehicles only: what the vehicle is for (<see cref="VehicleRoles"/>): traffic
        /// draws a "car" for a car trip, a "bus" for a bus. Guessed from the size, mode and
        /// load when a file does not say (<see cref="GuessRole"/>).
        /// </summary>
        public string Role = string.Empty;

        /// <summary>
        /// Vehicles only: performance, capacity detail, energy, emissions and
        /// costs (the rest of [vehicle] and the [vehicle_*] tables). Keys a file
        /// leaves out take the defaults for its role.
        /// </summary>
        public VehicleSpec Spec = new VehicleSpec();

        /// <summary>
        /// Optional pictogram for the game's menus: a Lucide icon name ("trees", "sofa").
        /// Empty: the game picks one from the type.
        /// </summary>
        public string Icon = string.Empty;

        /// <summary>
        /// The props menu offers it whatever its type (<c>props_menu = true</c>,
        /// issue #618): a building that no service, network or other menu puts
        /// up, such as a railway signal box or a high-street pharmacy.
        /// </summary>
        public bool PropsMenu;

        /// <summary>
        /// "left" or "right" for an asset made for one road traffic side (a bus
        /// with its doors on the kerb side, a roundabout sign); empty for both.
        /// Its counterpart is the same id with or without "-lh"
        /// (<see cref="AssetCatalog.ForSide"/>).
        /// </summary>
        public string TrafficSide = string.Empty;

        /// <summary>
        /// Where in a row of attached buildings a growable model goes, left and
        /// right as seen from the street: "middle" (party walls both sides),
        /// "end-left", "end-right" (the last of a row, its gable open on that
        /// side), "corner-left", "corner-right" (on a corner, a second street
        /// front on that side). Empty: anywhere, detached or attached.
        /// </summary>
        public string Placement = string.Empty;

        /// <summary>The values <see cref="Placement"/> may take.</summary>
        public static readonly string[] Placements = { "middle", "end-left", "end-right", "corner-left", "corner-right" };

        /// <summary>
        /// A seasonal look of another asset (<see cref="VariantOf"/>): "spring",
        /// "summer", "autumn" or "winter" (<see cref="SeasonalLooks"/>). Empty
        /// for an asset that is not one. A name the game does not know is kept
        /// and written back; the variant is then never shown.
        /// </summary>
        public string Season = string.Empty;

        /// <summary>
        /// The asset this one is a seasonal look of: its id in the same package
        /// ("tree-lime") or its full id ("core.europe-starter/tree-birch").
        /// Placed, the base asset shows this model in its <see cref="Season"/>;
        /// the variant itself is not offered in the menus. Empty when none.
        /// </summary>
        public string VariantOf = string.Empty;

        /// <summary>
        /// Landmarks: at most one on a map ([landmark] unique). A real building
        /// exists once; placing it again is refused (PlaceAssetsCommand).
        /// </summary>
        public bool Unique;

        /// <summary>Landmarks: the real thing's own name in its own language ("Torre de Telecomunicações de Monsanto"); empty when none.</summary>
        public string RealName = string.Empty;

        /// <summary>Where it stands in the real world ([location]); null when it stands for nothing real. Real maps place it there by themselves.</summary>
        public AssetLocation Location;

        /// <summary>TV, radio and mobile services it transmits ([broadcast]); null when none.</summary>
        public BroadcastSpec Broadcast;

        /// <summary>
        /// Its tourism role ([attraction], #418): visited on these terms, or
        /// explicitly not (<see cref="AssetAttraction.None"/>); null when it
        /// says nothing (a landmark then gets the size-based guess). Read the
        /// role with <see cref="AssetAttraction.Of"/>.
        /// </summary>
        public AssetAttraction Attraction;

        /// <summary>Its commercial role ([commerce], #418): business units inside it that the economy lets to firms; null when none.</summary>
        public AssetCommerce Commerce;

        /// <summary>Lamps and beacons that glow at night ([lights]), in model axes; empty when none.</summary>
        public List<AssetLight> Lights = new List<AssetLight>();

        /// <summary>A structure's real speed limits for the traffic across it ([structure]); null when it sets none.</summary>
        public StructureSpec Structure;

        /// <summary>A span that opens for boats ([movable], #39: Tower Bridge's bascules); null when it is fixed.</summary>
        public MovableSpec Movable;

        /// <summary>Living animations: effects at named points, moving parts and what drives them, damage states ([animation], [animation-points]); null when none.</summary>
        public AssetAnimation Animation;

        /// <summary>A port facility's berths, what it handles and the water it needs ([port], issue #213); null when it is none.</summary>
        public OpenSkylines.Core.Transport.PortSpec Port;

        /// <summary>A helipad on it ([helipad], issue #425: an office tower's roof); null when it has none.</summary>
        public HelipadSpec Helipad;

        /// <summary>A structure's solid parts and deck, what may stand under it and what passes over it ([clearance], issue #571); null: its whole footprint is solid.</summary>
        public ClearanceSpec Clearance;

        /// <summary>The decks a structure carries by itself ([deck-*], issue #591): roads, railways and paths placed into their networks with it; empty for none.</summary>
        public List<StructureDeck> Decks = new List<StructureDeck>();

        /// <summary>When the real thing first existed (a model's launch, a building's opening): <c>available</c>; null when not given.</summary>
        public AssetDate? Available;

        /// <summary>When the real thing stopped being made or built: <c>discontinued</c>; null when it still is or not given.</summary>
        public AssetDate? Discontinued;

        /// <summary>What a vehicle can be for. Traffic uses car, van, lorry, bus and bicycle so far.</summary>
        public static readonly string[] VehicleRoles =
        {
            "car", "taxi", "police", "van", "lorry", "bus", "trolleybus", "coach", "fire", "ambulance", "refuse",
            "bicycle", "motorcycle", "tram", "metro", "train", "locomotive", "wagon", "ship", "aircraft", "other",
        };

        /// <summary>The role of a vehicle whose file names none, from its mode, size and load.</summary>
        public static string GuessRole(AssetDefinition a)
        {
            switch (a.Mode)
            {
                case VehicleMode.Rail: return a.Passengers > 0 ? "train" : "wagon";
                case VehicleMode.Water: return "ship";
                case VehicleMode.Air: return "aircraft";
            }

            if (a.DepthMetres < 2.6 && a.WidthMetres < 1.0) return a.MaxSpeedKmh > 45 ? "motorcycle" : "bicycle";
            if (a.Passengers > 20) return a.DepthMetres > 12.5 && a.CargoTonnes <= 0 && a.MaxSpeedKmh > 90 ? "coach" : "bus";
            if (a.CargoTonnes >= 3) return "lorry";
            if (a.CargoTonnes > 0.4) return "van";
            return a.DepthMetres <= 5.5 ? "car" : "other";
        }

        public static string ModeName(VehicleMode mode) => mode.ToString().ToLowerInvariant();

        public static bool IsValidId(string id) => id != null && s_IdPattern.IsMatch(id);

        /// <summary>The id the game uses: &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public static string FullId(string packageId, string assetId) => packageId + "/" + assetId;

        /// <summary>Path of an asset's definition inside its package.</summary>
        public static string PathInPackage(string assetId) => $"{Folder}/{assetId}/{FileName}";

        public static double UnitsToMetres(ModelUnits units) => units switch
        {
            ModelUnits.Centimetres => 0.01,
            ModelUnits.Millimetres => 0.001,
            ModelUnits.Inches => 0.0254,
            ModelUnits.Feet => 0.3048,
            _ => 1.0,
        };

        public static string UnitsName(ModelUnits units) => units switch
        {
            ModelUnits.Centimetres => "cm",
            ModelUnits.Millimetres => "mm",
            ModelUnits.Inches => "in",
            ModelUnits.Feet => "ft",
            _ => "m",
        };

        public static string TypeName(BuildingType type) => type.ToString().ToLowerInvariant();

        /// <summary>Whether buildings of this type grow on zoned land (and so need zones).</summary>
        public static bool IsGrowable(BuildingType type) =>
            type == BuildingType.Residential || type == BuildingType.Commercial || type == BuildingType.Office ||
            type == BuildingType.Industrial || type == BuildingType.Agricultural;

        /// <summary>The zones a new asset of this type fits until the author changes them.</summary>
        public static List<string> DefaultZones(BuildingType type) => type switch
        {
            BuildingType.Residential => new List<string> { "residential", "mixed" },
            BuildingType.Commercial => new List<string> { "commercial", "mixed" },
            BuildingType.Office => new List<string> { "commercial", "mixed" },
            BuildingType.Industrial => new List<string> { "industrial" },
            BuildingType.Agricultural => new List<string> { "agricultural" },
            _ => new List<string>(),
        };

        /// <summary>Depth for a number of basement levels, foundations included.</summary>
        public static double DepthFor(int basementLevels) => Math.Max(0, basementLevels) * LevelDepthMetres + FoundationMetres;

        /// <summary>Gross floor area above ground, in square metres.</summary>
        public double FloorArea => WidthMetres * DepthMetres * Math.Max(1, Storeys);

        /// <summary>Sets the size and a rectangular underground footprint from a measured model.</summary>
        public void FitTo(Bounds3 metres)
        {
            WidthMetres = Round(metres.Width);
            DepthMetres = Round(metres.Depth);
            HeightMetres = Round(HeightAboveGround(metres));
            UndergroundFootprint = new List<(double, double)>
            {
                (Round(metres.MinX), Round(metres.MinZ)),
                (Round(metres.MaxX), Round(metres.MinZ)),
                (Round(metres.MaxX), Round(metres.MaxZ)),
                (Round(metres.MinX), Round(metres.MaxZ)),
            };
        }

        /// <summary>Height from the ground (y = 0) to the top; modelled basements below ground do not count.</summary>
        public static double HeightAboveGround(Bounds3 metres) => metres.IsEmpty ? 0 : metres.MaxY - Math.Max(0, metres.MinY);

        /// <summary>Centimetre precision: the game stores lengths in centimetres.</summary>
        public static double Round(double metres) => Math.Round(metres * 100, MidpointRounding.ToEven) / 100;

        /// <summary>Area of the underground footprint (shoelace formula), in square metres.</summary>
        public double FootprintArea()
        {
            double sum = 0;
            for (int i = 0; i < UndergroundFootprint.Count; i++)
            {
                (double x1, double z1) = UndergroundFootprint[i];
                (double x2, double z2) = UndergroundFootprint[(i + 1) % UndergroundFootprint.Count];
                sum += x1 * z2 - x2 * z1;
            }

            return Math.Abs(sum) * 0.5;
        }

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("OpenSkylines asset. Lengths in metres, model axes (+Y up, front faces +Z). See docs/ASSETS.md.");
            w.Set("id", Id);
            w.Set("name", string.IsNullOrWhiteSpace(Name) ? Id : Name.Trim());
            if (!string.IsNullOrWhiteSpace(Description)) w.Set("description", Description.Trim());
            w.Set("type", TypeName(Type));
            w.Set("zones", Zones);
            w.Set("model", Model);
            w.Set("model_units", UnitsName(Units));
            w.Set("width_m", Round(WidthMetres));
            w.Set("depth_m", Round(DepthMetres));
            w.Set("height_m", Round(HeightMetres));
            w.Set("storeys", Storeys);
            if (!string.IsNullOrEmpty(Icon)) w.Set("icon", Icon);
            if (PropsMenu) w.Set("props_menu", true);
            if (!string.IsNullOrEmpty(Season)) w.Set("season", Season);
            if (!string.IsNullOrEmpty(VariantOf)) w.Set("variant_of", VariantOf);
            if (!string.IsNullOrEmpty(TrafficSide)) w.Set("traffic_side", TrafficSide);
            if (!string.IsNullOrEmpty(Placement)) w.Set("placement", Placement);
            if (Available.HasValue) w.Set("available", Available.Value.ToString());
            if (Discontinued.HasValue) w.Set("discontinued", Discontinued.Value.ToString());

            if (Type == BuildingType.Vehicle)
            {
                w.Table("vehicle");
                w.Set("mode", ModeName(Mode));
                w.Set("max_speed_kmh", Round(MaxSpeedKmh));
                w.Set("passengers", Passengers);
                w.Set("cargo_t", Round(CargoTonnes));
                if (!string.IsNullOrEmpty(Role)) w.Set("role", Role);
                Spec.Write(w);
                Animation?.Write(w);
                return w.ToString();
            }

            w.Table("capacity");
            w.Set("households", Households);
            w.Set("jobs", Jobs);
            w.Set("visitors", Visitors);

            w.Table("underground");
            w.Set("basement_levels", BasementLevels);
            w.Set("depth_m", Round(UndergroundDepthMetres));
            w.Set("footprint", UndergroundFootprint.Select(p => (Round(p.X), Round(p.Z))));
            if (HasTransport)
            {
                w.Table("transport");
                if (ParkingSpaces != 0) w.Set("parking_spaces", ParkingSpaces);
                if (ParkingLevels != 0) w.Set("parking_levels", ParkingLevels);
                if (BusBays != 0) w.Set("bus_bays", BusBays);
                if (TramBays != 0) w.Set("tram_bays", TramBays);
                if (StopBays != 0) w.Set("stop_bays", StopBays);
            }

            if (Unique || RealName.Length > 0)
            {
                w.Table("landmark");
                w.Set("unique", Unique);
                if (RealName.Length > 0) w.Set("real_name", RealName);
            }

            if (Location != null)
            {
                w.Table("location");
                w.Set("latitude", Location.Latitude);
                w.Set("longitude", Location.Longitude);
                if (!double.IsNaN(Location.HeadingDegrees)) w.Set("heading_deg", Location.HeadingDegrees);
                if (!double.IsNaN(Location.ElevationMetres)) w.Set("elevation_m", Round(Location.ElevationMetres));
                if (Location.Osm.Length > 0) w.Set("osm", Location.Osm);
            }

            if (Broadcast != null && Broadcast.IsSet)
            {
                BroadcastSpec b = Broadcast;
                w.Table("broadcast");
                w.Set("antenna_height_m", Round(b.AntennaHeightMetres));
                void Service(string prefix, string count, BroadcastService s)
                {
                    if (!s.IsSet) return;
                    w.Set(prefix + "_range_km", s.RangeKm);
                    if (s.ErpKw > 0) w.Set(prefix + "_erp_kw", s.ErpKw);
                    if (s.Channels > 0) w.Set(count, s.Channels);
                }

                Service("tv", "tv_channels", b.Tv);
                Service("radio", "radio_stations", b.Radio);
                Service("mobile", "mobile_operators", b.Mobile);
            }

            if (Structure != null && Structure.IsSet)
            {
                w.Table("structure");
                if (Structure.RoadSpeedKmh > 0) w.Set("road_speed_kmh", Structure.RoadSpeedKmh);
                if (Structure.RoadAdvisorySpeedKmh > 0) w.Set("road_advisory_speed_kmh", Structure.RoadAdvisorySpeedKmh);
                if (Structure.RailSpeedKmh > 0) w.Set("rail_speed_kmh", Structure.RailSpeedKmh);
                if (Structure.SeaDatum) w.Set("datum", StructureSpec.SeaDatumName);
            }

            if (Lights.Count > 0)
            {
                w.Table("lights");
                foreach ((AssetLightKind kind, string key) in new[] { (AssetLightKind.Warm, "warm"), (AssetLightKind.Beacon, "beacon") })
                {
                    List<AssetLight> of = Lights.FindAll(l => l.Kind == kind);
                    if (of.Count > 0) w.Set(key, of.Select(l => (Round(l.X), Round(l.Y), Round(l.Z))));
                }
            }

            Port?.Write(w);
            Helipad?.Write(w);
            Clearance?.Write(w);
            foreach (StructureDeck deck in Decks) deck.Write(w);
            Movable?.Write(w);
            Attraction?.Write(w);
            Commerce?.Write(w);
            Animation?.Write(w);

            return w.ToString();
        }

        /// <summary>Reads an asset definition. Throws <see cref="ModException"/> with the reason when it cannot.</summary>
        public static AssetDefinition Parse(string toml)
        {
            Dictionary<string, object> t;
            try
            {
                t = TomlLite.Parse(toml);
            }
            catch (TomlLite.ParseException e)
            {
                throw new ModException($"{FileName}: {e.Message}");
            }

            var a = new AssetDefinition { Id = Str(t, "id") ?? throw new ModException($"{FileName} needs an \"id\"") };
            if (!IsValidId(a.Id))
            {
                throw new ModException($"'{a.Id}' is not a valid asset id: lower-case letters, digits, '-' and '_'");
            }

            a.Name = Str(t, "name") ?? a.Id;
            a.Description = Str(t, "description") ?? string.Empty;
            string type = Str(t, "type") ?? "residential";
            if (!Enum.TryParse(type, true, out a.Type) || !Enum.IsDefined(typeof(BuildingType), a.Type) || type.Any(char.IsDigit))
            {
                throw new ModException($"{a.Id}: unknown type '{type}' (expected {string.Join(", ", Enum.GetValues(typeof(BuildingType)).Cast<BuildingType>().Select(TypeName))})");
            }

            a.Zones = Strings(a.Id, t, "zones");
            foreach (string z in a.Zones.Where(z => !ZoneGroups.Contains(z)))
            {
                throw new ModException($"{a.Id}: unknown zone '{z}' (expected {string.Join(", ", ZoneGroups)})");
            }

            a.Model = Str(t, "model") ?? throw new ModException($"{a.Id}: {FileName} needs a \"model\"");
            a.Model = ModPaths.Normalise(a.Model);
            string units = Str(t, "model_units") ?? "m";
            a.Units = Enum.GetValues(typeof(ModelUnits)).Cast<ModelUnits>().FirstOrDefault(u => UnitsName(u) == units);
            if (UnitsName(a.Units) != units)
            {
                throw new ModException($"{a.Id}: unknown model_units '{units}' (expected m, cm, mm, in or ft)");
            }

            a.WidthMetres = Num(a.Id, t, "width_m", 0);
            a.DepthMetres = Num(a.Id, t, "depth_m", 0);
            a.HeightMetres = Num(a.Id, t, "height_m", 0);
            a.Storeys = (int)Num(a.Id, t, "storeys", 1);
            a.Icon = Str(t, "icon") ?? string.Empty;
            if (a.Icon.Length > 0 && !Regex.IsMatch(a.Icon, "^[a-z0-9-]{1,40}$"))
            {
                throw new ModException($"{a.Id}: icon '{a.Icon}' must be a Lucide icon name such as \"trees\"");
            }

            if (t.TryGetValue("props_menu", out object inPropsMenu))
            {
                a.PropsMenu = inPropsMenu as bool? ?? throw new ModException($"{a.Id}: props_menu must be true or false");
            }

            a.Placement = Str(t, "placement") ?? string.Empty;
            if (a.Placement.Length > 0 && Array.IndexOf(Placements, a.Placement) < 0)
            {
                throw new ModException($"{a.Id}: placement '{a.Placement}' must be one of {string.Join(", ", Placements)}");
            }

            a.Season = Str(t, "season") ?? string.Empty;
            a.VariantOf = Str(t, "variant_of") ?? string.Empty;
            a.Available = Date(a.Id, t, "available");
            a.Discontinued = Date(a.Id, t, "discontinued");

            a.TrafficSide = Str(t, "traffic_side") ?? string.Empty;
            if (a.TrafficSide.Length > 0 && a.TrafficSide != "left" && a.TrafficSide != "right")
            {
                throw new ModException($"{a.Id}: traffic_side '{a.TrafficSide}' must be \"left\" or \"right\"");
            }

            Dictionary<string, object> capacity = Table(a.Id, t, "capacity");
            a.Households = (int)Num(a.Id, capacity, "households", 0);
            a.Jobs = (int)Num(a.Id, capacity, "jobs", 0);
            a.Visitors = (int)Num(a.Id, capacity, "visitors", 0);

            bool vehicle = a.Type == BuildingType.Vehicle;
            if (vehicle)
            {
                Dictionary<string, object> v = Table(a.Id, t, "vehicle");
                string mode = Str(v, "mode") ?? throw new ModException($"{a.Id}: a vehicle needs a [vehicle] mode (road, rail, water or air)");
                a.Mode = Enum.GetValues(typeof(VehicleMode)).Cast<VehicleMode>().FirstOrDefault(m => ModeName(m) == mode);
                if (ModeName(a.Mode) != mode)
                {
                    throw new ModException($"{a.Id}: unknown vehicle mode '{mode}' (expected road, rail, water or air)");
                }

                a.MaxSpeedKmh = Num(a.Id, v, "max_speed_kmh", 0);
                a.Passengers = (int)Num(a.Id, v, "passengers", 0);
                a.CargoTonnes = Num(a.Id, v, "cargo_t", 0);
                a.Role = Str(v, "role") ?? string.Empty;
                if (a.Role.Length > 0 && !VehicleRoles.Contains(a.Role))
                {
                    throw new ModException($"{a.Id}: unknown vehicle role '{a.Role}' (expected {string.Join(", ", VehicleRoles)})");
                }

                VehicleSpec defaults = VehicleSpec.Defaults(a.Role.Length > 0 ? a.Role : GuessRole(a), a.Mode, a.Passengers, a.CargoTonnes, a.DepthMetres);
                a.Spec = VehicleSpec.Read(a.Id, defaults, v, Table(a.Id, t, "vehicle_performance"), Table(a.Id, t, "vehicle_energy"),
                    Table(a.Id, t, "vehicle_emissions"), Table(a.Id, t, "vehicle_costs"), Num, Str);
                if (!v.ContainsKey("passengers"))
                {
                    a.Passengers = a.Spec.Passengers;
                }
            }

            Dictionary<string, object> transport = Table(a.Id, t, "transport");
            a.ParkingSpaces = (int)Num(a.Id, transport, "parking_spaces", 0);
            a.ParkingLevels = (int)Num(a.Id, transport, "parking_levels", a.ParkingSpaces > 0 ? 1 : 0);
            a.BusBays = (int)Num(a.Id, transport, "bus_bays", 0);
            a.StopBays = (int)Num(a.Id, transport, "stop_bays", 0);
            a.TramBays = (int)Num(a.Id, transport, "tram_bays", 0);

            Dictionary<string, object> landmark = Table(a.Id, t, "landmark");
            if (landmark.TryGetValue("unique", out object unique))
            {
                a.Unique = unique as bool? ?? throw new ModException($"{a.Id}: [landmark] unique must be true or false");
            }

            a.RealName = Str(landmark, "real_name") ?? string.Empty;

            if (t.ContainsKey("location"))
            {
                Dictionary<string, object> loc = Table(a.Id, t, "location");
                if (!loc.ContainsKey("latitude") || !loc.ContainsKey("longitude"))
                {
                    throw new ModException($"{a.Id}: [location] needs a latitude and a longitude");
                }

                a.Location = new AssetLocation
                {
                    Latitude = Num(a.Id, loc, "latitude", 0),
                    Longitude = Num(a.Id, loc, "longitude", 0),
                    HeadingDegrees = Num(a.Id, loc, "heading_deg", double.NaN),
                    ElevationMetres = Num(a.Id, loc, "elevation_m", double.NaN),
                    Osm = Str(loc, "osm") ?? string.Empty,
                };
            }

            if (t.ContainsKey("broadcast"))
            {
                Dictionary<string, object> b = Table(a.Id, t, "broadcast");
                BroadcastService Service(BroadcastKind kind, string prefix, string count) => new BroadcastService
                {
                    Kind = kind,
                    RangeKm = Num(a.Id, b, prefix + "_range_km", 0),
                    ErpKw = Num(a.Id, b, prefix + "_erp_kw", 0),
                    Channels = (int)Num(a.Id, b, count, 0),
                };

                a.Broadcast = new BroadcastSpec
                {
                    AntennaHeightMetres = Num(a.Id, b, "antenna_height_m", a.HeightMetres),
                    Tv = Service(BroadcastKind.Tv, "tv", "tv_channels"),
                    Radio = Service(BroadcastKind.Radio, "radio", "radio_stations"),
                    Mobile = Service(BroadcastKind.Mobile, "mobile", "mobile_operators"),
                };
            }

            if (t.ContainsKey("attraction"))
            {
                a.Attraction = AssetAttraction.Read(a.Id, Table(a.Id, t, "attraction"));
            }

            if (t.ContainsKey("commerce"))
            {
                a.Commerce = AssetCommerce.Read(a.Id, Table(a.Id, t, "commerce"));
            }

            if (t.ContainsKey("structure"))
            {
                Dictionary<string, object> st = Table(a.Id, t, "structure");
                string datum = Str(st, "datum") ?? StructureSpec.GroundDatumName;
                if (datum != StructureSpec.SeaDatumName && datum != StructureSpec.GroundDatumName)
                {
                    throw new ModException($"{a.Id}: [structure] datum is \"{StructureSpec.SeaDatumName}\" or \"{StructureSpec.GroundDatumName}\", not \"{datum}\"");
                }

                a.Structure = new StructureSpec
                {
                    RoadSpeedKmh = Num(a.Id, st, "road_speed_kmh", 0),
                    RoadAdvisorySpeedKmh = Num(a.Id, st, "road_advisory_speed_kmh", 0),
                    RailSpeedKmh = Num(a.Id, st, "rail_speed_kmh", 0),
                    SeaDatum = datum == StructureSpec.SeaDatumName,
                };
            }

            if (t.ContainsKey("lights"))
            {
                Dictionary<string, object> lights = Table(a.Id, t, "lights");
                foreach ((string key, AssetLightKind kind) in new[] { ("warm", AssetLightKind.Warm), ("beacon", AssetLightKind.Beacon) })
                {
                    if (!lights.TryGetValue(key, out object list)) continue;
                    if (!(list is List<object> points))
                    {
                        throw new ModException($"{a.Id}: [lights] {key} must be a list of [x, y, z] points");
                    }

                    foreach (object p in points)
                    {
                        if (!(p is List<object> xyz) || xyz.Count != 3 || !xyz.TrueForAll(IsNumber))
                        {
                            throw new ModException($"{a.Id}: [lights] {key} must be a list of [x, y, z] points");
                        }

                        a.Lights.Add(new AssetLight((float)Convert.ToDouble(xyz[0], CultureInfo.InvariantCulture),
                            (float)Convert.ToDouble(xyz[1], CultureInfo.InvariantCulture), (float)Convert.ToDouble(xyz[2], CultureInfo.InvariantCulture), kind));
                    }
                }
            }

            a.Animation = AssetAnimation.Read(a.Id, t);
            a.Movable = !vehicle && t.ContainsKey(MovableSpec.Table) ? MovableSpec.Read(a.Id, Table(a.Id, t, MovableSpec.Table)) : null;
            a.Port = vehicle ? null : OpenSkylines.Core.Transport.PortSpec.Read(a.Id, t, a.WidthMetres);
            a.Helipad = vehicle ? null : HelipadSpec.Read(a.Id, t);
            a.Clearance = vehicle ? null : ClearanceSpec.Read(a.Id, t);
            a.Decks = vehicle ? new List<StructureDeck>() : StructureDeck.ReadAll(a.Id, t);

            // Vehicles stand on the ground (or float, or fly): nothing of them is underground.
            Dictionary<string, object> under = Table(a.Id, t, "underground");
            a.BasementLevels = (int)Num(a.Id, under, "basement_levels", vehicle ? 0 : 1);
            a.UndergroundDepthMetres = Num(a.Id, under, "depth_m", vehicle ? 0 : DepthFor(a.BasementLevels));
            a.UndergroundFootprint = new List<(double, double)>();
            if (under.TryGetValue("footprint", out object fp))
            {
                if (!(fp is List<object> points))
                {
                    throw new ModException($"{a.Id}: underground footprint must be a list of [x, z] pairs");
                }

                foreach (object p in points)
                {
                    if (!(p is List<object> pair) || pair.Count != 2 || !IsNumber(pair[0]) || !IsNumber(pair[1]))
                    {
                        throw new ModException($"{a.Id}: underground footprint must be a list of [x, z] pairs");
                    }

                    a.UndergroundFootprint.Add((ToDouble(pair[0]), ToDouble(pair[1])));
                }
            }
            else
            {
                // No outline given: the building's own rectangle, centred.
                double hw = a.WidthMetres / 2, hd = a.DepthMetres / 2;
                a.UndergroundFootprint.AddRange(new[] { (-hw, -hd), (hw, -hd), (hw, hd), (-hw, hd) });
            }

            return a;
        }

        /// <summary>
        /// Every asset in a package, in id order. The game calls this when it
        /// loads a package; the asset editor when it opens one. Unreadable
        /// assets are skipped and reported in <paramref name="errors"/>.
        /// </summary>
        public static List<AssetDefinition> ReadAll(ModPackage package, List<string> errors = null)
        {
            var result = new List<AssetDefinition>();
            foreach (string path in package.ListFiles())
            {
                string[] parts = path.Split('/');
                if (parts.Length != 3 || parts[0] != Folder || parts[2] != FileName)
                {
                    continue;
                }

                try
                {
                    AssetDefinition a = Parse(package.ReadText(path));
                    if (a.Id != parts[1])
                    {
                        throw new ModException($"{path}: id '{a.Id}' must match its folder '{parts[1]}'");
                    }

                    result.Add(a);
                }
                catch (ModException e)
                {
                    errors?.Add($"{package.Id}: {e.Message}");
                }
            }

            return result.OrderBy(a => a.Id, StringComparer.Ordinal).ToList();
        }

        static bool IsNumber(object o) => o is long || o is double;
        static double ToDouble(object o) => o is long l ? l : (double)o;

        static string Str(Dictionary<string, object> t, string key)
        {
            if (!t.TryGetValue(key, out object v))
            {
                return null;
            }

            return v as string ?? throw new ModException($"{FileName}: \"{key}\" must be a string");
        }

        static double Num(string id, Dictionary<string, object> t, string key, double fallback)
        {
            if (!t.TryGetValue(key, out object v))
            {
                return fallback;
            }

            if (!IsNumber(v))
            {
                throw new ModException($"{id}: \"{key}\" must be a number");
            }

            double d = ToDouble(v);
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                throw new ModException($"{id}: \"{key}\" must be a finite number");
            }

            return d;
        }

        /// <summary>A date key: a string "1966", "1966-08" or "1966-08-06", or a bare year 1966.</summary>
        static AssetDate? Date(string id, Dictionary<string, object> t, string key)
        {
            if (!t.TryGetValue(key, out object v))
            {
                return null;
            }

            if (v is long year && year >= AssetDate.MinYear && year <= AssetDate.MaxYear)
            {
                return new AssetDate((int)year);
            }

            if (v is string s && AssetDate.TryParse(s, out AssetDate date))
            {
                return date;
            }

            throw new ModException($"{id}: \"{key}\" must be a year, a year and month or a date, such as \"1966\", \"1966-08\" or \"1966-08-06\"");
        }

        static List<string> Strings(string id, Dictionary<string, object> t, string key)
        {
            if (!t.TryGetValue(key, out object v))
            {
                return new List<string>();
            }

            if (v is string s)
            {
                return new List<string> { s };
            }

            if (v is List<object> list && list.All(o => o is string))
            {
                return list.Cast<string>().Distinct().ToList();
            }

            throw new ModException($"{id}: \"{key}\" must be a list of strings");
        }

        static Dictionary<string, object> Table(string id, Dictionary<string, object> t, string key)
        {
            if (!t.TryGetValue(key, out object v))
            {
                return new Dictionary<string, object>();
            }

            return v as Dictionary<string, object> ?? throw new ModException($"{id}: [{key}] must be a table");
        }

        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} ({1}, {2:0.##} x {3:0.##} x {4:0.##} m)", Id, TypeName(Type), WidthMetres, DepthMetres, HeightMetres);
    }
}
