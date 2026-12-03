using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// Where an asset stands in the real world (<c>[location]</c> in asset.toml):
    /// a landmark, a real bridge, a real transmitter. When a map is made from a
    /// real place that holds the point, the game places the asset there by itself
    /// (<see cref="TryToMap"/>), at true 1:1 scale like everything else.
    /// <code>
    /// [location]
    /// latitude = 38.7272065    # WGS 84 degrees, north positive
    /// longitude = -9.1890835   # WGS 84 degrees, east positive
    /// heading_deg = 0.0        # optional: which way the model's front (+Z) faces, clockwise from north
    /// elevation_m = 187.0      # optional: ground height above sea level, for reference
    /// osm = "node/1165292664"  # optional: the OpenStreetMap object it stands for
    /// </code>
    /// </summary>
    public sealed class AssetLocation
    {
        /// <summary>Metres in a degree of latitude. The same number the map importer uses (GeoElevationSource.MetresPerDegree); a test keeps them equal.</summary>
        public const double MetresPerDegree = 111_320.0;

        public double Latitude;
        public double Longitude;
        /// <summary>Degrees clockwise from north that the model's front faces; NaN when the file does not say (placed facing north).</summary>
        public double HeadingDegrees = double.NaN;
        /// <summary>Ground height above sea level at the spot, metres; NaN when not given. For reference only: the asset stands on the map's own terrain.</summary>
        public double ElevationMetres = double.NaN;
        /// <summary>OpenStreetMap reference such as "node/1165292664" or "way/123"; empty when none.</summary>
        public string Osm = string.Empty;

        public bool IsValid => Latitude >= -90 && Latitude <= 90 && Longitude >= -180 && Longitude <= 180;

        /// <summary>The heading to place the asset with: the file's, or north.</summary>
        public double Heading => double.IsNaN(HeadingDegrees) ? 0 : HeadingDegrees;

        /// <summary>
        /// Map position (x east, z north, metres from the map's centre) of the
        /// point on a map centred on (<paramref name="centreLatitude"/>,
        /// <paramref name="centreLongitude"/>). The same projection the map
        /// importer gives water and land use (local equirectangular, x scaled by
        /// the cosine of the point's latitude), so a landmark lands on the
        /// terrain and OSM features that surround it in reality.
        /// </summary>
        public (double X, double Z) ToMap(double centreLatitude, double centreLongitude)
        {
            double z = (Latitude - centreLatitude) * MetresPerDegree;
            double x = (Longitude - centreLongitude) * MetresPerDegree * Math.Cos(Latitude * Math.PI / 180.0);
            return (x, z);
        }

        /// <summary>
        /// The map position when the point lies on a geographic map of the given
        /// size (centred on the origin) with <paramref name="margin"/> metres to
        /// spare at the edges; false when it is off the map or the map is not
        /// geographic (NaN centre).
        /// </summary>
        public bool TryToMap(double centreLatitude, double centreLongitude, double width, double length, double margin, out double x, out double z)
        {
            x = z = 0;
            if (!IsValid || double.IsNaN(centreLatitude) || double.IsNaN(centreLongitude))
            {
                return false;
            }

            (x, z) = ToMap(centreLatitude, centreLongitude);
            return Math.Abs(x) <= width / 2 - margin && Math.Abs(z) <= length / 2 - margin;
        }
    }

    /// <summary>What a broadcast service carries.</summary>
    public enum BroadcastKind
    {
        /// <summary>Digital terrestrial television (DVB-T/T2), UHF.</summary>
        Tv,
        /// <summary>FM radio (VHF band II) and DAB.</summary>
        Radio,
        /// <summary>Mobile phone and data (macro cells).</summary>
        Mobile,
    }

    /// <summary>One service a transmitter gives: how far it reaches and how much it carries.</summary>
    public struct BroadcastService
    {
        public BroadcastKind Kind;
        /// <summary>Designed service radius over open ground, km.</summary>
        public double RangeKm;
        /// <summary>Effective radiated power per channel, kW (0 when not given).</summary>
        public double ErpKw;
        /// <summary>TV multiplexes, radio stations or mobile operators carried.</summary>
        public int Channels;

        public bool IsSet => RangeKm > 0 || ErpKw > 0 || Channels > 0;
    }

    /// <summary>
    /// A transmitter's services (<c>[broadcast]</c> in asset.toml): TV, radio
    /// and mobile, each with a range. The simulation does not draw coverage yet;
    /// it is described now so towers, masts and landmarks carry real figures
    /// when it does (docs/ASSETS.md, "Landmarks and broadcasting").
    /// <code>
    /// [broadcast]
    /// antenna_height_m = 170.0   # highest transmitting antenna above the ground
    /// tv_range_km = 60.0
    /// tv_erp_kw = 50.0
    /// tv_channels = 1
    /// radio_range_km = 70.0
    /// radio_erp_kw = 20.0
    /// radio_stations = 10
    /// mobile_range_km = 6.0
    /// mobile_operators = 3
    /// </code>
    /// </summary>
    public sealed class BroadcastSpec
    {
        /// <summary>Height of a typical rooftop receiving aerial, metres.</summary>
        public const double ReceiverHeightMetres = 10;
        /// <summary>Height of a phone in the hand, metres.</summary>
        public const double HandsetHeightMetres = 1.5;
        /// <summary>Radio horizon constant with the usual 4/3 Earth radius for refraction, km per √m.</summary>
        public const double HorizonKmPerRootMetre = 4.12;

        public double AntennaHeightMetres;
        public BroadcastService Tv = new BroadcastService { Kind = BroadcastKind.Tv };
        public BroadcastService Radio = new BroadcastService { Kind = BroadcastKind.Radio };
        public BroadcastService Mobile = new BroadcastService { Kind = BroadcastKind.Mobile };

        public bool IsSet => AntennaHeightMetres > 0 || Tv.IsSet || Radio.IsSet || Mobile.IsSet;

        public IEnumerable<BroadcastService> Services
        {
            get
            {
                if (Tv.IsSet) yield return Tv;
                if (Radio.IsSet) yield return Radio;
                if (Mobile.IsSet) yield return Mobile;
            }
        }

        public BroadcastService this[BroadcastKind kind] => kind switch
        {
            BroadcastKind.Tv => Tv,
            BroadcastKind.Radio => Radio,
            _ => Mobile,
        };

        /// <summary>
        /// Line-of-sight radio horizon between an antenna and a receiver, km:
        /// 4.12 (√h1 + √h2) with heights in metres above the ground between them.
        /// </summary>
        public static double RadioHorizonKm(double antennaMetres, double receiverMetres) =>
            HorizonKmPerRootMetre * (Math.Sqrt(Math.Max(0, antennaMetres)) + Math.Sqrt(Math.Max(0, receiverMetres)));

        /// <summary>
        /// How far a service reaches from a tower standing <paramref name="siteAboveSurroundingsMetres"/>
        /// above the land around it (a hilltop): its designed range, cut to the radio horizon.
        /// </summary>
        public double EffectiveRangeKm(BroadcastKind kind, double siteAboveSurroundingsMetres = 0)
        {
            BroadcastService s = this[kind];
            if (s.RangeKm <= 0)
            {
                return 0;
            }

            double receiver = kind == BroadcastKind.Mobile ? HandsetHeightMetres : ReceiverHeightMetres;
            return Math.Min(s.RangeKm, RadioHorizonKm(AntennaHeightMetres + Math.Max(0, siteAboveSurroundingsMetres), receiver));
        }

        /// <summary>Whether a point <paramref name="distanceKm"/> from the tower gets the service.</summary>
        public bool Covers(BroadcastKind kind, double distanceKm, double siteAboveSurroundingsMetres = 0) =>
            distanceKm >= 0 && distanceKm <= EffectiveRangeKm(kind, siteAboveSurroundingsMetres);
    }
}

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a light on an asset is: a lamp that glows warm at night, or a red aviation beacon that flashes.</summary>
    public enum AssetLightKind : byte
    {
        Warm,
        Beacon,
    }

    /// <summary>
    /// A light on an asset ([lights] in asset.toml), in the model's axes:
    /// drawn as a glowing halo at night, so lamps and beacons show from afar.
    /// The lamp heads themselves glow through their material (named
    /// <c>light_*</c> or <c>beacon_*</c>).
    /// <code>
    /// [lights]
    /// warm = [[11.5, 92.0, -1100.0], ...]    # street lamps, floodlights
    /// beacon = [[12.2, 192.0, -506.4], ...]  # aviation obstruction lights
    /// </code>
    /// </summary>
    public readonly struct AssetLight
    {
        public readonly float X, Y, Z;
        public readonly AssetLightKind Kind;

        public AssetLight(float x, float y, float z, AssetLightKind kind)
        {
            X = x;
            Y = y;
            Z = z;
            Kind = kind;
        }
    }

    /// <summary>
    /// A structure that carries traffic ([structure] in asset.toml): its real
    /// speed limits, km/h; 0 where it sets none. The limits are those of the
    /// decks it carries (<see cref="StructureDeck"/>, issue #591: road lanes the
    /// road speed, tracks the rail speed), and god mode may change them; the
    /// advisory speed is what drivers are asked to keep (a bridge in wind),
    /// below the limit: road traffic on its decks takes it as its target. With <c>datum = "sea"</c> the model's heights are
    /// above sea level: it stands on the map's sea level, not on the ground under
    /// its origin, which for a bridge is a river bed and for a viaduct a slope
    /// (so a bridge and its approach viaduct, two assets, meet at one level).
    /// <code>
    /// [structure]
    /// road_speed_kmh = 70
    /// road_advisory_speed_kmh = 40
    /// rail_speed_kmh = 90
    /// datum = "sea"
    /// </code>
    /// </summary>
    public sealed class StructureSpec
    {
        public const string SeaDatumName = "sea";
        public const string GroundDatumName = "ground";

        public double RoadSpeedKmh;
        public double RoadAdvisorySpeedKmh;
        public double RailSpeedKmh;
        /// <summary>The model's heights are above sea level (<c>datum = "sea"</c>) rather than above the ground at its origin.</summary>
        public bool SeaDatum;

        public bool IsSet => RoadSpeedKmh > 0 || RoadAdvisorySpeedKmh > 0 || RailSpeedKmh > 0 || SeaDatum;

        /// <summary>
        /// The height a placed asset's origin stands at: the ground under it, or
        /// the map's sea level for a structure whose heights are above sea level.
        /// </summary>
        public static float BaseHeight(AssetDefinition asset, float ground, float seaLevel) =>
            asset != null && asset.Structure != null && asset.Structure.SeaDatum ? seaLevel : ground;

        /// <summary>The limit on a deck of this network (km/h): the deck's own, or the structure's road or rail speed; 0 for the preset's.</summary>
        public static double SpeedOf(StructureSpec structure, StructureDeck deck)
        {
            if (deck.SpeedKmh > 0) return deck.SpeedKmh;
            if (structure == null) return 0;
            return deck.Network switch
            {
                DeckNetwork.Road => structure.RoadSpeedKmh,
                DeckNetwork.Rail => structure.RailSpeedKmh,
                _ => 0,
            };
        }

        /// <summary>What drivers are asked to keep on a road deck (km/h): the deck's own, or the structure's; 0 for none.</summary>
        public static double AdvisoryOf(StructureSpec structure, StructureDeck deck)
        {
            if (deck.Network != DeckNetwork.Road) return 0;
            if (deck.AdvisorySpeedKmh > 0) return deck.AdvisorySpeedKmh;
            return structure != null ? structure.RoadAdvisorySpeedKmh : 0;
        }
    }

    /// <summary>The network a structure's deck belongs to.</summary>
    public enum DeckNetwork : byte
    {
        /// <summary>Road lanes (a road preset), with their directions and limits.</summary>
        Road,
        /// <summary>Railway track, with its kind, tracks, gauge and electrification.</summary>
        Rail,
        /// <summary>A footway or cycle track (a road preset of footway class).</summary>
        Path,
        /// <summary>A pipe or cable bridge: one utility line of its own (its one <c>utilities</c> entry), joined at its ends to the utility network.</summary>
        Utility,
    }

    /// <summary>
    /// One deck a structure carries by itself (issue #591): asset.toml's
    /// <c>[deck-&lt;name&gt;]</c> tables, one per deck. Placing the asset puts
    /// the deck into its network at its own level, as segments the game does
    /// not draw (the model is the bridge), joined to what is built up to its
    /// ends; removing the asset removes them. Coordinates are the model's axes
    /// (glTF's, as <c>[lights]</c> and <c>[clearance]</c>: the game mirrors x),
    /// heights above the asset's base, at the running surface (the road, the
    /// top of the rails). The line runs from the deck's start to its end:
    /// "forward" lanes and tracks run that way.
    /// <code>
    /// [deck-motorway]
    /// network = "road"                    # road, rail or path
    /// preset = "core.motorway"            # road and path: the road preset (lanes, class, pavements)
    /// lanes = [3, 3]                      # optional, road: driving lanes forward and backward, replacing the preset's
    /// lane_width_m = 3.5                  # optional, road: their width
    /// speed_kmh = 70                      # optional: [structure]'s road or rail speed otherwise
    /// advisory_speed_kmh = 40             # optional, road: [structure]'s otherwise
    /// utilities = ["water:600", "power:150"]   # optional: kind:rating carried along it (as under a road)
    /// line = [[0.0, 72.0, -1198.0], [0.0, 81.3, 0.0], [0.0, 72.0, 1138.8]]
    /// join = "both"                       # both, start, end or none: which ends join what is built up to them
    ///
    /// [deck-railway]
    /// network = "rail"
    /// rail = "heavy"                      # light_rail, metro, commuter, heavy, high_speed...
    /// tracks = 2
    /// electrification = "overhead"        # none, overhead, third-rail
    /// power = "25kV 50Hz"                 # optional: the rules' system for the kind otherwise
    /// gauge_mm = 1668                     # optional: the kind's gauge otherwise
    /// line = [[0.0, 62.7, -1198.0], [0.0, 62.7, 1105.0]]
    /// </code>
    /// </summary>
    public sealed class StructureDeck
    {
        public const string TablePrefix = "deck-";

        /// <summary>Most decks an asset may carry, points a line may have, and utilities a deck may carry (an asset file is untrusted content).</summary>
        public const int MaxDecks = 16, MaxPoints = 256, MaxUtilities = 8;

        /// <summary>Closest two points of a line may be, metres across the ground.</summary>
        public const double MinPointSpacing = 1.0;

        /// <summary>The table's name after <see cref="TablePrefix"/>.</summary>
        public string Name = string.Empty;
        public DeckNetwork Network;

        /// <summary>Road and path decks: the road preset; rail: an explicit railway preset id, or empty to compose one.</summary>
        public string Preset = string.Empty;

        /// <summary>Inherit the road preset unless the deck explicitly permits or forbids stopping.</summary>
        public Transport.BusStoppingRule Stopping;

        /// <summary>Road: driving lanes forward and backward along the line; -1 to keep the preset's.</summary>
        public int LanesForward = -1, LanesBackward = -1;

        /// <summary>Road: the width of the driving lanes, metres; 0 for the preset's.</summary>
        public double LaneWidthM;

        /// <summary>Rail: the kind's key ("heavy"), number of tracks, electrification ("overhead"), power system ("" for the rules') and gauge (0 for the kind's).</summary>
        public string RailKind = "heavy";
        public int Tracks = 2;
        public string Electrification = "overhead";
        public string Power = string.Empty;
        public int GaugeMm;

        /// <summary>The deck's own limit and advisory speed, km/h; 0 for the structure's.</summary>
        public double SpeedKmh, AdvisorySpeedKmh;

        /// <summary>Utility lines along the deck: kind and rating (as <c>UndergroundModule.Rating</c>: water and sewer pipe mm, power in 100 V).</summary>
        public readonly List<(Networks.UtilityKind Kind, int Rating)> Utilities = new List<(Networks.UtilityKind, int)>();

        /// <summary>The centreline of the running surface, model axes, start to end.</summary>
        public readonly List<(double X, double Y, double Z)> Line = new List<(double, double, double)>();

        public bool JoinStart = true, JoinEnd = true;

        static readonly (string Name, Networks.UtilityKind Kind)[] s_Utilities =
        {
            ("water", Networks.UtilityKind.Water), ("power", Networks.UtilityKind.Power), ("sewage", Networks.UtilityKind.Sewage),
            ("heating", Networks.UtilityKind.Heating), ("fibre", Networks.UtilityKind.Fibre), ("gas", Networks.UtilityKind.Gas),
            ("storm", Networks.UtilityKind.Storm), ("copper", Networks.UtilityKind.Copper), ("coax", Networks.UtilityKind.Coax),
        };

        /// <summary>The name a utility kind has in <c>utilities</c>, or null.</summary>
        public static string UtilityName(Networks.UtilityKind kind)
        {
            foreach ((string name, Networks.UtilityKind k) in s_Utilities)
            {
                if (k == kind) return name;
            }

            return null;
        }

        /// <summary>Reads every <c>[deck-*]</c> table of an asset, in name order; empty when it has none. Throws <see cref="Modding.ModException"/> when one is wrong.</summary>
        public static List<StructureDeck> ReadAll(string id, Dictionary<string, object> asset)
        {
            var decks = new List<StructureDeck>();
            if (asset == null) return decks;
            var names = new List<string>();
            foreach (string key in asset.Keys)
            {
                if (key.StartsWith(TablePrefix, StringComparison.Ordinal)) names.Add(key);
            }

            names.Sort(StringComparer.Ordinal);
            if (names.Count > MaxDecks) throw new Modding.ModException($"{id}: more than {MaxDecks} [deck-*] tables");
            foreach (string table in names)
            {
                if (!(asset[table] is Dictionary<string, object> t)) throw new Modding.ModException($"{id}: [{table}] must be a table");
                decks.Add(Read(id, table, t));
            }

            return decks;
        }

        static StructureDeck Read(string id, string table, Dictionary<string, object> t)
        {
            var d = new StructureDeck { Name = table.Substring(TablePrefix.Length) };
            string where = $"{id}: [{table}]";
            if (d.Name.Length == 0) throw new Modding.ModException($"{where} needs a name after \"{TablePrefix}\"");
            bool lanesGiven = false;
            foreach (KeyValuePair<string, object> kv in t)
            {
                switch (kv.Key)
                {
                    case "network":
                        d.Network = Text(where, kv) switch
                        {
                            "road" => DeckNetwork.Road,
                            "rail" => DeckNetwork.Rail,
                            "path" => DeckNetwork.Path,
                            "utility" => DeckNetwork.Utility,
                            string other => throw new Modding.ModException($"{where} network is road, rail, path or utility, not \"{other}\""),
                        };
                        break;
                    case "stopping":
                        if (!(kv.Value is bool allowed)) throw new Modding.ModException($"{where} stopping must be true or false");
                        d.Stopping = allowed ? Transport.BusStoppingRule.Allowed : Transport.BusStoppingRule.Forbidden;
                        break;
                    case "preset": d.Preset = Text(where, kv); break;
                    case "lanes":
                        if (!(kv.Value is List<object> l) || l.Count != 2 || !(l[0] is long f) || !(l[1] is long b) || f < 0 || b < 0 || f > 8 || b > 8 || f + b == 0)
                        {
                            throw new Modding.ModException($"{where} lanes is [forward, backward]: whole numbers 0 to 8, not both 0");
                        }

                        d.LanesForward = (int)f;
                        d.LanesBackward = (int)b;
                        lanesGiven = true;
                        break;
                    case "lane_width_m": d.LaneWidthM = Number(where, kv, 2.5, 5.0); break;
                    case "rail":
                        d.RailKind = Text(where, kv);
                        if (!Rail.RailKindExtensions.TryParse(d.RailKind, out _)) throw new Modding.ModException($"{where} rail \"{d.RailKind}\" is not a kind of railway");
                        break;
                    case "tracks":
                        if (!(kv.Value is long n) || n < 1 || n > 4) throw new Modding.ModException($"{where} tracks is 1 to 4");
                        d.Tracks = (int)n;
                        break;
                    case "electrification":
                        d.Electrification = Text(where, kv);
                        if (!Rail.ElectrificationExtensions.TryParse(d.Electrification, out _)) throw new Modding.ModException($"{where} electrification is none, overhead or third-rail, not \"{d.Electrification}\"");
                        break;
                    case "power":
                        d.Power = Text(where, kv);
                        if (!Rail.PowerSystem.TryParse(d.Power, out _)) throw new Modding.ModException($"{where} power \"{d.Power}\" is not a power system (such as \"25kV 50Hz\" or \"1.5kV DC\")");
                        break;
                    case "gauge_mm":
                        if (!(kv.Value is long g) || g < 381 || g > 3000) throw new Modding.ModException($"{where} gauge_mm is a whole number of millimetres, 381 to 3000");
                        d.GaugeMm = (int)g;
                        break;
                    case "speed_kmh": d.SpeedKmh = Number(where, kv, 1, 1200); break;
                    case "advisory_speed_kmh": d.AdvisorySpeedKmh = Number(where, kv, 1, 300); break;
                    case "utilities":
                        if (!(kv.Value is List<object> us) || us.Count > MaxUtilities || !us.TrueForAll(u => u is string))
                        {
                            throw new Modding.ModException($"{where} utilities is a list of at most {MaxUtilities} \"kind:rating\" strings");
                        }

                        foreach (string u in us)
                        {
                            d.Utilities.Add(ParseUtility(where, u));
                        }

                        break;
                    case "line":
                        if (!(kv.Value is List<object> points) || points.Count < 2 || points.Count > MaxPoints)
                        {
                            throw new Modding.ModException($"{where} line is a list of 2 to {MaxPoints} [x, y, z] points");
                        }

                        foreach (object p in points)
                        {
                            if (!(p is List<object> xyz) || xyz.Count != 3 || !xyz.TrueForAll(v => v is long || v is double))
                            {
                                throw new Modding.ModException($"{where} line is a list of [x, y, z] points");
                            }

                            double x = Convert.ToDouble(xyz[0], System.Globalization.CultureInfo.InvariantCulture);
                            double y = Convert.ToDouble(xyz[1], System.Globalization.CultureInfo.InvariantCulture);
                            double z = Convert.ToDouble(xyz[2], System.Globalization.CultureInfo.InvariantCulture);
                            if (!Finite(x) || !Finite(y) || !Finite(z)) throw new Modding.ModException($"{where} line numbers must be finite and within 100 km");
                            if (d.Line.Count > 0)
                            {
                                (double px, _, double pz) = d.Line[d.Line.Count - 1];
                                if (Math.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz)) < MinPointSpacing)
                                {
                                    throw new Modding.ModException($"{where} line points must be at least {MinPointSpacing:0.#} m apart across the ground");
                                }
                            }

                            d.Line.Add((x, y, z));
                        }

                        break;
                    case "join":
                        switch (Text(where, kv))
                        {
                            case "both": d.JoinStart = d.JoinEnd = true; break;
                            case "start": d.JoinStart = true; d.JoinEnd = false; break;
                            case "end": d.JoinStart = false; d.JoinEnd = true; break;
                            case "none": d.JoinStart = d.JoinEnd = false; break;
                            default: throw new Modding.ModException($"{where} join is both, start, end or none");
                        }

                        break;
                    default:
                        throw new Modding.ModException($"{where} has no key '{kv.Key}' (network, preset, lanes, lane_width_m, rail, tracks, electrification, power, gauge_mm, speed_kmh, advisory_speed_kmh, utilities, line, join)");
                }
            }

            if (!t.ContainsKey("network")) throw new Modding.ModException($"{where} needs a network (road, rail, path or utility)");
            if (d.Line.Count < 2) throw new Modding.ModException($"{where} needs a line of two points or more");
            if (d.Network == DeckNetwork.Utility)
            {
                // A pipe or cable bridge: its one line, and nothing of a road.
                if (d.Utilities.Count != 1) throw new Modding.ModException($"{where} a utility deck carries one line: utilities = [\"kind:rating\"]");
                if (d.Preset.Length > 0 || d.SpeedKmh > 0) throw new Modding.ModException($"{where} a utility deck has no preset or speed");
            }
            else if (d.Network != DeckNetwork.Rail && d.Preset.Length == 0)
            {
                throw new Modding.ModException($"{where} needs the preset of its {(d.Network == DeckNetwork.Road ? "road" : "path")}");
            }
            if (d.Network != DeckNetwork.Road && (lanesGiven || d.Stopping != Transport.BusStoppingRule.ByClass || d.LaneWidthM > 0 || d.AdvisorySpeedKmh > 0))
            {
                throw new Modding.ModException($"{where} lanes, stopping, lane_width_m and advisory_speed_kmh are for road decks");
            }

            if (d.Network != DeckNetwork.Rail && (t.ContainsKey("rail") || t.ContainsKey("tracks") || t.ContainsKey("electrification") || t.ContainsKey("power") || t.ContainsKey("gauge_mm")))
            {
                throw new Modding.ModException($"{where} rail, tracks, electrification, power and gauge_mm are for rail decks");
            }

            if (d.AdvisorySpeedKmh > 0 && d.SpeedKmh > 0 && d.AdvisorySpeedKmh > d.SpeedKmh)
            {
                throw new Modding.ModException($"{where} advisory_speed_kmh is above its speed_kmh");
            }

            return d;
        }

        static (Networks.UtilityKind, int) ParseUtility(string where, string text)
        {
            int colon = text.IndexOf(':');
            string name = colon < 0 ? text : text.Substring(0, colon);
            foreach ((string n, Networks.UtilityKind kind) in s_Utilities)
            {
                if (n != name) continue;
                if (colon < 0 || !int.TryParse(text.Substring(colon + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int rating) || rating < 1 || rating > 65535)
                {
                    throw new Modding.ModException($"{where} utility \"{text}\" needs a rating, 1 to 65535: \"{name}:600\"");
                }

                return (kind, rating);
            }

            throw new Modding.ModException($"{where} utility \"{text}\" is not one of water, power, sewage, heating, fibre, gas, storm, copper, coax");
        }

        static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) <= 100_000;

        static string Text(string where, KeyValuePair<string, object> kv) =>
            kv.Value as string ?? throw new Modding.ModException($"{where} {kv.Key} must be a string");

        static double Number(string where, KeyValuePair<string, object> kv, double min, double max)
        {
            double v = kv.Value switch
            {
                long l => l,
                double x => x,
                _ => throw new Modding.ModException($"{where} {kv.Key} must be a number"),
            };
            if (!(v >= min && v <= max)) throw new Modding.ModException($"{where} {kv.Key} must be {min:0.##} to {max:0.##}");
            return v;
        }

        /// <summary>Writes the table back (the asset editor's <see cref="AssetDefinition.ToToml"/>).</summary>
        public void Write(Modding.TomlWriter w)
        {
            w.Table(TablePrefix + Name);
            w.Set("network", Network switch { DeckNetwork.Road => "road", DeckNetwork.Rail => "rail", DeckNetwork.Path => "path", _ => "utility" });
            if (Preset.Length > 0) w.Set("preset", Preset);
            if (LanesForward >= 0 && LanesBackward >= 0) w.Set("lanes", new long[] { LanesForward, LanesBackward });
            if (Stopping != Transport.BusStoppingRule.ByClass) w.Set("stopping", Stopping == Transport.BusStoppingRule.Allowed);
            if (LaneWidthM > 0) w.Set("lane_width_m", LaneWidthM);
            if (Network == DeckNetwork.Rail)
            {
                w.Set("rail", RailKind);
                w.Set("tracks", Tracks);
                w.Set("electrification", Electrification);
                if (Power.Length > 0) w.Set("power", Power);
                if (GaugeMm > 0) w.Set("gauge_mm", GaugeMm);
            }

            if (SpeedKmh > 0) w.Set("speed_kmh", SpeedKmh);
            if (AdvisorySpeedKmh > 0) w.Set("advisory_speed_kmh", AdvisorySpeedKmh);
            if (Utilities.Count > 0) w.Set("utilities", Utilities.ConvertAll(u => UtilityName(u.Kind) + ":" + u.Rating.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            w.Set("line", Line);
            if (!JoinStart || !JoinEnd) w.Set("join", JoinStart ? "start" : JoinEnd ? "end" : "none");
        }

        /// <summary>
        /// The line in world space for the asset placed at (x, z), its front
        /// turned <paramref name="yawDegrees"/> clockwise from north, its base at
        /// world Y <paramref name="baseY"/>; the model's x mirrored as the game
        /// draws glTF models (x negated), as <see cref="ClearanceSpec.Place"/>.
        /// </summary>
        public List<(double X, double Y, double Z)> Place(double x, double z, double yawDegrees, double baseY)
        {
            double a = yawDegrees * Math.PI / 180.0;
            double fx = Math.Sin(a), fz = Math.Cos(a);
            double rx = fz, rz = -fx; // the model's game-space +x (glTF -x)
            var world = new List<(double, double, double)>(Line.Count);
            foreach ((double mx, double my, double mz) in Line)
            {
                world.Add((x + rx * -mx + fx * mz, baseY + my, z + rz * -mx + fz * mz));
            }

            return world;
        }

        /// <summary>
        /// Cubic Bézier pieces through the points, one from each point to the
        /// next (control points a, b, c, d): tangents from the parabola through
        /// each point and its neighbours, the distance across the ground as the
        /// parameter, so a straight deck on a vertical curve (a parabola) is
        /// followed exactly and a curved one smoothly.
        /// </summary>
        public static List<((double, double, double) A, (double, double, double) B, (double, double, double) C, (double, double, double) D)> Pieces(
            List<(double X, double Y, double Z)> points)
        {
            int n = points.Count;
            var pieces = new List<((double, double, double), (double, double, double), (double, double, double), (double, double, double))>();
            if (n < 2) return pieces;
            var h = new double[n - 1];
            for (int i = 0; i < n - 1; i++)
            {
                h[i] = Math.Max(1e-6, Math.Sqrt(Sq(points[i + 1].X - points[i].X) + Sq(points[i + 1].Z - points[i].Z)));
            }

            var tangent = new (double X, double Y, double Z)[n];
            for (int i = 0; i < n; i++)
            {
                if (n == 2)
                {
                    tangent[i] = Scale(Sub(points[1], points[0]), 1.0 / h[0]);
                    continue;
                }

                // Three-point derivative of the parabola through the point and its neighbours (one-sided at the ends).
                int j = Math.Min(Math.Max(i - 1, 0), n - 3);
                (double, double, double) p0 = points[j], p1 = points[j + 1], p2 = points[j + 2];
                double a = h[j], b = h[j + 1];
                double c0, c1, c2;
                if (i == j)
                {
                    c0 = -(2 * a + b) / (a * (a + b));
                    c1 = (a + b) / (a * b);
                    c2 = -a / (b * (a + b));
                }
                else if (i == j + 1)
                {
                    c0 = -b / (a * (a + b));
                    c1 = (b - a) / (a * b);
                    c2 = a / (b * (a + b));
                }
                else
                {
                    c0 = b / (a * (a + b));
                    c1 = -(a + b) / (a * b);
                    c2 = (a + 2 * b) / (b * (a + b));
                }

                tangent[i] = Add(Add(Scale(p0, c0), Scale(p1, c1)), Scale(p2, c2));
            }

            for (int i = 0; i < n - 1; i++)
            {
                double third = h[i] / 3.0;
                pieces.Add((points[i], Add(points[i], Scale(tangent[i], third)), Sub(points[i + 1], Scale(tangent[i + 1], third)), points[i + 1]));
            }

            return pieces;
        }

        /// <summary>
        /// The placed line with each end that lies under the ground (by more than
        /// <paramref name="tolerance"/>) cut back to where its curve comes out of it
        /// (issue #591: the Ponte viaduct's railway runs into the hillside), so the
        /// deck ends at the ground where a railway or road built on can take it up.
        /// <paramref name="ground"/> gives the ground's height at (x, z). The line is
        /// left as it is when it never comes above the ground.
        /// </summary>
        public static List<(double X, double Y, double Z)> TrimToGround(List<(double X, double Y, double Z)> points, Func<double, double, double> ground,
            bool start = true, bool end = true, double tolerance = 0.5)
        {
            if (points == null || points.Count < 2 || ground == null) return points;
            List<(double X, double Y, double Z)> line = points;
            if (end) line = TrimEnd(line, ground, tolerance);
            if (start)
            {
                var reversed = new List<(double X, double Y, double Z)>(line);
                reversed.Reverse();
                reversed = TrimEnd(reversed, ground, tolerance);
                reversed.Reverse();
                line = reversed;
            }

            return line;
        }

        static List<(double X, double Y, double Z)> TrimEnd(List<(double X, double Y, double Z)> points, Func<double, double, double> ground, double tolerance)
        {
            (double X, double Y, double Z) last = points[points.Count - 1];
            if (last.Y >= ground(last.X, last.Z) - tolerance) return points;
            var pieces = Pieces(points);
            const int Steps = 64;
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                for (int k = Steps; k >= 0; k--)
                {
                    (double X, double Y, double Z) p = At(pieces[i], k / (double)Steps);
                    if (p.Y < ground(p.X, p.Z) - tolerance) continue;
                    // Out of the ground here: keep the points up to this piece's start and end at p.
                    var kept = points.GetRange(0, i + 1);
                    (double X, double Y, double Z) from = kept[kept.Count - 1];
                    if (Math.Sqrt(Sq(p.X - from.X) + Sq(p.Z - from.Z)) >= MinPointSpacing) kept.Add(p);
                    return kept.Count >= 2 ? kept : points;
                }
            }

            return points;
        }

        /// <summary>The point at <paramref name="t"/> (0 to 1) of a piece from <see cref="Pieces"/>.</summary>
        public static (double X, double Y, double Z) At(((double X, double Y, double Z) A, (double X, double Y, double Z) B, (double X, double Y, double Z) C, (double X, double Y, double Z) D) piece, double t)
        {
            double u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            return (a * piece.A.X + b * piece.B.X + c * piece.C.X + d * piece.D.X,
                a * piece.A.Y + b * piece.B.Y + c * piece.C.Y + d * piece.D.Y,
                a * piece.A.Z + b * piece.B.Z + c * piece.C.Z + d * piece.D.Z);
        }

        static double Sq(double v) => v * v;
        static (double, double, double) Add((double X, double Y, double Z) p, (double X, double Y, double Z) q) => (p.X + q.X, p.Y + q.Y, p.Z + q.Z);
        static (double, double, double) Sub((double X, double Y, double Z) p, (double X, double Y, double Z) q) => (p.X - q.X, p.Y - q.Y, p.Z - q.Z);
        static (double, double, double) Scale((double X, double Y, double Z) p, double s) => (p.X * s, p.Y * s, p.Z * s);
    }
}
