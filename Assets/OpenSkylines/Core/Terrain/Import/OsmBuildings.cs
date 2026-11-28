using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>What an OpenStreetMap building is, from its <c>building</c> tag and the use tags on it.</summary>
    public enum OsmBuildingKind : byte
    {
        /// <summary><c>building=yes</c> and nothing else to go by: the land-use plan around it decides.</summary>
        Unknown = 0,
        House = 1,
        Apartments = 2,
        Residential = 3,
        Farmhouse = 4,
        /// <summary>Homes over a shop (<c>building:use</c> or tags naming both).</summary>
        MixedUse = 5,
        Retail = 6,
        Office = 7,
        Hotel = 8,
        Industrial = 9,
        Warehouse = 10,
        /// <summary>Barns, cowsheds, greenhouses, silos.</summary>
        FarmAuxiliary = 11,
        /// <summary>Schools, hospitals, churches, town halls, stations: drawn and kept, no homes, jobs or firm premises yet.</summary>
        Civic = 12,
        /// <summary>Garages, sheds, huts: drawn and kept, nothing in them.</summary>
        Outbuilding = 13,
    }

    public enum OsmRoofShape : byte
    {
        Unknown = 0,
        Flat = 1,
        /// <summary>Gabled, hipped and the other sloping shapes.</summary>
        Pitched = 2,
    }

    /// <summary>
    /// One OpenStreetMap building, projected onto a map: what the tags say
    /// about it, its ground area, and an oriented rectangle of the same area
    /// lined up with the polygon's smallest bounding rectangle. The polygon
    /// itself is kept in <see cref="Rings"/>; a game stands the building on
    /// it (<c>Core.Zoning.FootprintOutline</c>, issue #263).
    /// </summary>
    public sealed class OsmBuilding
    {
        /// <summary>The OSM way id, or minus the relation id for a multipolygon.</summary>
        public long Id;

        public OsmBuildingKind Kind;

        /// <summary><c>building:levels</c>, ground floor included; 0 when not tagged.</summary>
        public int Levels;

        /// <summary><c>building:levels:underground</c>; -1 when not tagged.</summary>
        public int UndergroundLevels = -1;

        /// <summary><c>roof:levels</c>, storeys inside the roof; 0 when not tagged.</summary>
        public int RoofLevels;

        /// <summary><c>height</c> in metres, ground to the top of the roof; NaN when not tagged.</summary>
        public float Height = float.NaN;

        /// <summary><c>roof:height</c> in metres; NaN when not tagged.</summary>
        public float RoofHeight = float.NaN;

        public OsmRoofShape Roof;

        /// <summary>The year it was built (<c>start_date</c>, <c>building:start_date</c>); 0 when not tagged.</summary>
        public int StartYear;

        /// <summary>Ground area of the polygon, holes taken out, in square metres.</summary>
        public float Area;

        /// <summary>The rectangle: its middle, the unit direction of its depth (the shorter side), half its width and half its depth.</summary>
        public float CentreX, CentreZ, ForwardX, ForwardZ, HalfWidth, HalfDepth;

        /// <summary>The outline in map metres, as x, z pairs; outer rings first, then holes.</summary>
        public List<float[]> Rings = new List<float[]>();

        /// <summary>How many of <see cref="Rings"/> are outer rings.</summary>
        public int OuterRings;

        /// <summary>A listed building (<c>heritage=*</c> or <c>listed_status=*</c>, issue #277, <see cref="OpenSkylines.Core.Zoning.HeritageListing.ListedByTags"/>): it stands listed in a new game.</summary>
        public bool Heritage;
    }

    /// <summary>The storeys a building gets: from its tags when they say, else typical for its kind.</summary>
    public struct OsmStoreys
    {
        public int Floors;
        public int BasementLevels;
        public float GroundFloorHeight;
        public float UpperFloorHeight;
        public float RoofHeight;
        public bool Gable;

        /// <summary>Ground to the top of the roof.</summary>
        public readonly float Height => GroundFloorHeight + (Floors - 1) * UpperFloorHeight + RoofHeight;
    }

    /// <summary>
    /// Real buildings from OpenStreetMap (issue #150): reads the building
    /// polygons of an Overpass XML file (<c>building=*</c> ways and
    /// multipolygon relations, with geometry), classifies them by their tags
    /// (<c>building</c>, <c>building:use</c>, <c>amenity</c>, <c>shop</c>,
    /// <c>office</c>, <c>tourism</c>, <c>craft</c>), reads their storeys
    /// (<c>building:levels</c>, <c>building:levels:underground</c>,
    /// <c>roof:levels</c>, <c>height</c>, <c>roof:height</c>, <c>roof:shape</c>),
    /// and stores them with the map (<see cref="FileName"/>). A new game on
    /// the map turns them into standing buildings. Unity-free.
    /// </summary>
    public static class OsmBuildings
    {
        public const string Attribution = "Buildings: (c) OpenStreetMap contributors, ODbL 1.0.";

        /// <summary>The file in a map's folder that holds its buildings.</summary>
        public const string FileName = "buildings.bin";

        /// <summary>Same as <c>GeoElevationSource.MetresPerDegree</c>, so buildings land where water and land use do.</summary>
        public const double MetresPerDegree = 111_320.0;

        /// <summary>Overpass is asked for buildings in squares of this many degrees, each cached on its own.</summary>
        public const double TileDegrees = 0.05;

        /// <summary>Smaller polygons (kiosks, transformer boxes, mapping slips) are left out.</summary>
        public const float MinArea = 10f;

        /// <summary>Narrower rectangles than this are left out.</summary>
        public const float MinSide = 2f;

        public const int MaxFloors = 200;
        public const int MaxBasementLevels = 10;

        // Storey heights, floor to floor, in metres: the same as BuildingGenerator's.
        public const float HousingFloorHeight = 3.0f;
        public const float OfficeFloorHeight = 3.6f;
        public const float ShopFloorHeight = 4.5f;
        public const float IndustryFloorHeight = 7.0f;
        public const float FarmFloorHeight = 4.0f;
        public const float GableRoofHeight = 2.8f;
        public const float ParapetHeight = 1.0f;
        public const float OutbuildingFloorHeight = 2.6f;

        // 2: whether each building is listed (issue #277); version 1 files have none listed.
        const int FileVersion = 2;
        const uint Magic = 0x4C42534Fu; // "OSBL"

        /// <summary>Use index for the floor area shares: the same order as <c>BuildingUse</c>.</summary>
        public const int Housing = 0, Shops = 1, Offices = 2, Industry = 3, Farming = 4, UseCount = 5;

        /// <summary>
        /// The kind of building an OSM element's tags describe, or null when it
        /// is not a standing building (no <c>building</c> tag, roofs and
        /// carports, ruins, things under construction or only proposed).
        /// </summary>
        public static OsmBuildingKind? Classify(IReadOnlyDictionary<string, string> tags)
        {
            string Tag(string k) => tags.TryGetValue(k, out string v) ? v : null;

            string building = Tag("building");
            if (string.IsNullOrEmpty(building)) return null;
            switch (building)
            {
                case "no": case "roof": case "carport": case "construction": case "proposed": case "ruins":
                case "demolished": case "collapsed": case "destroyed": case "abandoned": case "bridge":
                case "transformer_tower": case "tent": case "razed": case "disused":
                    return null;
            }

            if (Tag("disused:building") != null || Tag("abandoned:building") != null) return null;

            OsmBuildingKind? fromBuilding = building switch
            {
                "house" or "detached" or "semidetached_house" or "terrace" or "bungalow" or "cabin" or "static_caravan" or "houseboat" or "villa" => OsmBuildingKind.House,
                "apartments" or "dormitory" or "flats" => OsmBuildingKind.Apartments,
                "residential" => OsmBuildingKind.Residential,
                "farm" => OsmBuildingKind.Farmhouse,
                "retail" or "supermarket" or "kiosk" or "shop" or "mall" or "marketplace" => OsmBuildingKind.Retail,
                "commercial" or "office" or "offices" => OsmBuildingKind.Office,
                "hotel" => OsmBuildingKind.Hotel,
                "industrial" or "factory" or "manufacture" or "works" or "service" or "hangar" or "boathouse" => OsmBuildingKind.Industrial,
                "warehouse" or "storage_tank" or "depot" => OsmBuildingKind.Warehouse,
                "barn" or "cowshed" or "stable" or "sty" or "greenhouse" or "farm_auxiliary" or "silo" or "slurry_tank" or "glasshouse" => OsmBuildingKind.FarmAuxiliary,
                "school" or "university" or "college" or "kindergarten" or "hospital" or "church" or "chapel" or "cathedral"
                    or "mosque" or "temple" or "synagogue" or "shrine" or "monastery" or "convent" or "religious" or "public" or "civic" or "government"
                    or "townhall" or "fire_station" or "police" or "train_station" or "transportation" or "station" or "stadium" or "grandstand"
                    or "sports_hall" or "sports_centre" or "museum" or "library" or "castle" or "fort" or "palace" or "military"
                    or "barracks" or "prison" or "toilets" or "pavilion" or "riding_hall" => OsmBuildingKind.Civic,
                "garage" or "garages" or "shed" or "hut" or "allotment_house" or "parking" or "container" or "outbuilding" or "gatehouse" => OsmBuildingKind.Outbuilding,
                _ => null,
            };

            // building:use names the use outright; the other tags hint at it.
            OsmBuildingKind? fromUse = Tag("building:use") switch
            {
                "residential" or "apartments" or "house" => OsmBuildingKind.Residential,
                "commercial" or "office" => OsmBuildingKind.Office,
                "retail" or "shop" => OsmBuildingKind.Retail,
                "industrial" => OsmBuildingKind.Industrial,
                "residential;retail" or "retail;residential" or "residential;commercial" or "commercial;residential" or "mixed" => OsmBuildingKind.MixedUse,
                _ => null,
            };

            bool shop = Tag("shop") != null && Tag("shop") != "no";
            string amenity = Tag("amenity");
            bool retailAmenity = amenity is "restaurant" or "cafe" or "bar" or "pub" or "fast_food" or "bank" or "pharmacy"
                or "cinema" or "nightclub" or "ice_cream" or "marketplace" or "fuel" or "car_wash";
            bool civicAmenity = amenity is "school" or "university" or "college" or "kindergarten" or "hospital" or "clinic"
                or "place_of_worship" or "townhall" or "police" or "fire_station" or "library" or "community_centre"
                or "courthouse" or "prison" or "theatre" or "arts_centre" or "post_office" or "social_facility" or "bus_station";

            OsmBuildingKind? fromTags = null;
            if (civicAmenity) fromTags = OsmBuildingKind.Civic;
            else if (Tag("tourism") is "hotel" or "hostel" or "guest_house" or "motel") fromTags = OsmBuildingKind.Hotel;
            else if (shop || retailAmenity) fromTags = OsmBuildingKind.Retail;
            else if (Tag("office") != null && Tag("office") != "no") fromTags = OsmBuildingKind.Office;
            else if (Tag("craft") != null || Tag("industrial") != null || Tag("man_made") == "works") fromTags = OsmBuildingKind.Industrial;

            OsmBuildingKind kind = fromUse ?? fromBuilding ?? fromTags ?? OsmBuildingKind.Unknown;

            // Homes with a shop in them: the shop takes the ground floor.
            bool homes = kind == OsmBuildingKind.Apartments || kind == OsmBuildingKind.Residential;
            if (homes && (shop || retailAmenity)) kind = OsmBuildingKind.MixedUse;
            return kind;
        }

        /// <summary>Whether a kind holds nobody: no homes, no jobs, no firm premises (it is drawn and kept all the same).</summary>
        public static bool IsEmpty(OsmBuildingKind kind) => kind == OsmBuildingKind.Civic || kind == OsmBuildingKind.Outbuilding;

        /// <summary>The main use of a kind (an index of <see cref="Housing"/> and the rest).</summary>
        public static int MainUse(OsmBuildingKind kind) => kind switch
        {
            OsmBuildingKind.Retail or OsmBuildingKind.Hotel => Shops,
            OsmBuildingKind.Office or OsmBuildingKind.Civic => Offices,
            OsmBuildingKind.Industrial or OsmBuildingKind.Warehouse => Industry,
            OsmBuildingKind.FarmAuxiliary => Farming,
            _ => Housing,
        };

        /// <summary>Storeys above ground a building of this kind typically has when its tags say nothing.</summary>
        public static int TypicalFloors(OsmBuildingKind kind) => kind switch
        {
            OsmBuildingKind.Apartments => 5,
            OsmBuildingKind.Residential => 3,
            OsmBuildingKind.MixedUse => 4,
            OsmBuildingKind.Office => 4,
            OsmBuildingKind.Hotel => 5,
            OsmBuildingKind.Retail or OsmBuildingKind.Industrial or OsmBuildingKind.Warehouse or OsmBuildingKind.FarmAuxiliary or OsmBuildingKind.Outbuilding => 1,
            _ => 2,
        };

        /// <summary>
        /// The storeys of a building of a given kind (<see cref="OsmBuilding.Kind"/>,
        /// or what the land around decided for an unknown one): tagged levels
        /// first, else the tagged height divided into storeys, else typical for
        /// the kind. When both levels and height are tagged, the storey heights
        /// stretch to match the height.
        /// </summary>
        public static OsmStoreys Storeys(OsmBuilding b, OsmBuildingKind kind)
        {
            int main = MainUse(kind);
            float ground, upper;
            switch (kind)
            {
                case OsmBuildingKind.Outbuilding:
                    ground = upper = OutbuildingFloorHeight;
                    break;
                case OsmBuildingKind.Retail:
                case OsmBuildingKind.MixedUse:
                    ground = ShopFloorHeight;
                    upper = kind == OsmBuildingKind.Retail ? OfficeFloorHeight : HousingFloorHeight;
                    break;
                case OsmBuildingKind.Hotel:
                    ground = ShopFloorHeight;
                    upper = HousingFloorHeight;
                    break;
                case OsmBuildingKind.Civic:
                    ground = FarmFloorHeight;
                    upper = OfficeFloorHeight;
                    break;
                default:
                    ground = main == Industry ? IndustryFloorHeight : main == Farming ? FarmFloorHeight : main == Offices ? OfficeFloorHeight : HousingFloorHeight;
                    upper = main == Industry ? IndustryFloorHeight * 0.75f : ground;
                    break;
            }

            bool housingLike = main == Housing || main == Farming || kind == OsmBuildingKind.Outbuilding;
            bool height = !float.IsNaN(b.Height) && b.Height > 1f;
            int floors = b.Levels > 0 ? b.Levels : 0;

            // The roof: its tagged shape, else pitched on low houses and farm buildings, flat on the rest.
            bool gable = b.Roof == OsmRoofShape.Pitched ||
                         (b.Roof == OsmRoofShape.Unknown && housingLike && (floors > 0 ? floors : height ? (int)(b.Height / HousingFloorHeight) : TypicalFloors(kind)) <= 3);
            float roof = gable ? GableRoofHeight : ParapetHeight;
            if (b.RoofLevels > 0 && gable) roof = Math.Max(roof, b.RoofLevels * GableRoofHeight);
            if (!float.IsNaN(b.RoofHeight) && b.RoofHeight >= 0f) roof = Math.Min(b.RoofHeight, 30f);
            if (height) roof = Math.Min(roof, b.Height * 0.5f);

            if (floors == 0)
            {
                floors = height ? 1 + (int)Math.Floor((b.Height - roof - ground) / upper + 0.5f) : TypicalFloors(kind);
            }

            floors = Math.Max(1, Math.Min(MaxFloors, floors));
            if (height)
            {
                float walls = b.Height - roof;
                if (floors == 1) ground = Clamp(walls, 2.2f, 40f);
                else if (b.Levels > 0) upper = Clamp((walls - ground) / (floors - 1), 2.4f, 12f);
            }

            int basement = b.UndergroundLevels >= 0 ? Math.Min(MaxBasementLevels, b.UndergroundLevels) : kind == OsmBuildingKind.Outbuilding ? 0 : 1;
            return new OsmStoreys
            {
                Floors = floors,
                BasementLevels = basement,
                GroundFloorHeight = ground,
                UpperFloorHeight = upper,
                RoofHeight = roof,
                Gable = gable,
            };
        }

        /// <summary>
        /// Floor area above ground by use (indexed like <see cref="Housing"/>),
        /// gross: the ground area on every storey. Homes over a shop give the
        /// ground floor to the shop; outbuildings hold no floor area.
        /// </summary>
        public static float[] UseAreas(OsmBuildingKind kind, int floors, float groundArea)
        {
            var areas = new float[UseCount];
            if (kind == OsmBuildingKind.Outbuilding || floors < 1 || groundArea <= 0f) return areas;
            float total = groundArea * floors;
            if (kind == OsmBuildingKind.MixedUse)
            {
                areas[Shops] = floors == 1 ? total : groundArea;
                areas[Housing] = total - areas[Shops];
                return areas;
            }

            areas[MainUse(kind)] = total;
            return areas;
        }

        /// <summary>Plot keys of buildings from OSM carry this in their top bits; zoned plots' keys come from a road hash.</summary>
        const ulong KeyMarker = 0xA4UL << 56;
        const ulong KeyMarkerMask = 0xFEUL << 56;
        const ulong RelationBit = 1UL << 56;

        /// <summary>The plot key a building from OSM is saved with: it names the element, so its outline can be found again in the map's file.</summary>
        public static ulong PlotKeyOf(long id) =>
            KeyMarker | (id < 0 ? RelationBit : 0UL) | ((ulong)Math.Abs(id) & ((1UL << 56) - 1));

        /// <summary>The OSM element a plot key names (as <see cref="OsmBuilding.Id"/>), or false for a zoned building's key.</summary>
        public static bool TryIdOf(ulong plotKey, out long id)
        {
            id = 0;
            if ((plotKey & KeyMarkerMask) != KeyMarker) return false;
            long raw = (long)(plotKey & ((1UL << 56) - 1));
            id = (plotKey & RelationBit) != 0 ? -raw : raw;
            return true;
        }

        /// <summary>The Overpass query for every building inside a rectangle (west, south, east, north), with geometry.</summary>
        public static string OverpassQuery(double west, double south, double east, double north)
        {
            string box = string.Format(CultureInfo.InvariantCulture, "({0:0.#####},{1:0.#####},{2:0.#####},{3:0.#####})", south, west, north, east);
            return "[timeout:300][maxsize:1073741824];(" +
                   $"way[\"building\"]{box};relation[\"building\"][\"type\"=\"multipolygon\"]{box};" +
                   ");out geom;";
        }

        /// <summary>
        /// The squares (west, south, east, north) of the fixed <see cref="TileDegrees"/>
        /// grid that cover a rectangle, so each can be downloaded and cached on
        /// its own and shared by maps that overlap.
        /// </summary>
        public static List<(double west, double south, double east, double north)> Tiles(double west, double south, double east, double north)
        {
            var tiles = new List<(double, double, double, double)>();
            long x0 = (long)Math.Floor(west / TileDegrees), x1 = (long)Math.Floor(east / TileDegrees);
            long y0 = (long)Math.Floor(south / TileDegrees), y1 = (long)Math.Floor(north / TileDegrees);
            for (long y = y0; y <= y1; y++)
            {
                for (long x = x0; x <= x1; x++)
                {
                    tiles.Add((x * TileDegrees, y * TileDegrees, (x + 1) * TileDegrees, (y + 1) * TileDegrees));
                }
            }

            return tiles;
        }

        /// <summary>The cache file name of a tile from <see cref="Tiles"/>.</summary>
        public static string TileFileName((double west, double south, double east, double north) tile) =>
            string.Format(CultureInfo.InvariantCulture, "buildings1_{0:0.000}_{1:0.000}.osm", tile.south, tile.west);

        /// <summary>
        /// Reads Overpass XML files, keeps the buildings whose middle lies on
        /// the map (a rectangle around the centre, in metres), and writes them
        /// into the map's folder. A building in more than one file counts once.
        /// Returns how many were written.
        /// </summary>
        public static int Convert(IEnumerable<string> osmFiles, string mapFolder, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ)
        {
            var found = new Dictionary<long, OsmBuilding>();
            foreach (string file in osmFiles)
            {
                using FileStream stream = File.OpenRead(file);
                Read(stream, centreLatitude, centreLongitude, minX, minZ, maxX, maxZ, found);
            }

            var list = new List<OsmBuilding>(found.Values);
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            Write(Path.Combine(mapFolder, FileName), list);
            return list.Count;
        }

        /// <summary>Reads the buildings of one Overpass XML file into <paramref name="found"/>, by id.</summary>
        public static void Read(Stream xmlStream, double centreLatitude, double centreLongitude,
            float minX, float minZ, float maxX, float maxZ, Dictionary<long, OsmBuilding> found)
        {
            using XmlReader xml = XmlReader.Create(xmlStream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            var tags = new Dictionary<string, string>();
            var current = new List<(double lon, double lat)>();
            var members = new List<(string role, List<(double lon, double lat)> nodes)>();
            string element = null;
            long id = 0;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.Name)
                    {
                        case "way" when element == null:
                        case "relation" when element == null:
                            element = xml.Name;
                            id = long.Parse(xml.GetAttribute("id") ?? "0", CultureInfo.InvariantCulture);
                            if (element == "relation") id = -id;
                            tags.Clear();
                            current = new List<(double, double)>();
                            members.Clear();
                            if (xml.IsEmptyElement) element = null;
                            break;
                        case "member" when element == "relation":
                            current = new List<(double, double)>();
                            if (xml.GetAttribute("type") == "way") members.Add((xml.GetAttribute("role"), current));
                            break;
                        case "nd" when element != null:
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (lat != null && lon != null)
                                current.Add((double.Parse(lon, CultureInfo.InvariantCulture), double.Parse(lat, CultureInfo.InvariantCulture)));
                            break;
                        case "tag" when element != null:
                            tags[xml.GetAttribute("k")] = xml.GetAttribute("v");
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == element)
                {
                    if (!found.ContainsKey(id) && Classify(tags) is OsmBuildingKind kind)
                    {
                        var outer = new List<List<(double lon, double lat)>>();
                        var inner = new List<List<(double lon, double lat)>>();
                        if (element == "way")
                        {
                            if (current.Count > 3 && current[0].Equals(current[current.Count - 1])) outer.Add(current);
                        }
                        else
                        {
                            var outerWays = new List<List<(double, double)>>();
                            var innerWays = new List<List<(double, double)>>();
                            foreach (var m in members) (m.role == "inner" ? innerWays : outerWays).Add(m.nodes);
                            outer = JoinRings(outerWays);
                            inner = JoinRings(innerWays);
                        }

                        OsmBuilding b = Build(id, kind, tags, outer, inner, centreLatitude, centreLongitude);
                        if (b != null && b.CentreX >= minX && b.CentreX <= maxX && b.CentreZ >= minZ && b.CentreZ <= maxZ)
                        {
                            found[id] = b;
                        }
                    }

                    element = null;
                    current = new List<(double, double)>();
                }
            }
        }

        static OsmBuilding Build(long id, OsmBuildingKind kind, Dictionary<string, string> tags,
            List<List<(double lon, double lat)>> outer, List<List<(double lon, double lat)>> inner, double lat0, double lon0)
        {
            if (outer.Count == 0) return null;
            var b = new OsmBuilding { Id = id, Kind = kind };
            double area = 0;
            var points = new List<(double x, double z)>();
            foreach (var ring in outer)
            {
                float[] r = Project(ring, lat0, lon0);
                b.Rings.Add(r);
                area += Math.Abs(RingArea(r));
                for (int i = 0; i + 1 < r.Length; i += 2) points.Add((r[i], r[i + 1]));
            }

            b.OuterRings = b.Rings.Count;
            foreach (var ring in inner)
            {
                float[] r = Project(ring, lat0, lon0);
                b.Rings.Add(r);
                area -= Math.Abs(RingArea(r));
            }

            if (area < MinArea) return null;
            if (!MinAreaRectangle(points, out double cx, out double cz, out double fx, out double fz, out double halfWidth, out double halfDepth)) return null;

            // The same area as the polygon, so floor areas, homes and jobs come out right.
            double scale = Math.Sqrt(area / Math.Max(1e-6, 4 * halfWidth * halfDepth));
            if (scale < 1) { halfWidth *= scale; halfDepth *= scale; }
            if (halfDepth * 2 < MinSide) return null;

            b.Area = (float)area;
            b.CentreX = (float)cx;
            b.CentreZ = (float)cz;
            b.ForwardX = (float)fx;
            b.ForwardZ = (float)fz;
            b.HalfWidth = (float)halfWidth;
            b.HalfDepth = (float)halfDepth;

            string Tag(string k) => tags.TryGetValue(k, out string v) ? v : null;
            b.Levels = Count(Tag("building:levels"));
            b.RoofLevels = Count(Tag("roof:levels"));
            string under = Tag("building:levels:underground");
            b.UndergroundLevels = under != null && double.TryParse(under, NumberStyles.Float, CultureInfo.InvariantCulture, out double u) && u >= 0 ? (int)Math.Round(u) : -1;
            b.Height = Metres(Tag("height") ?? Tag("building:height"));
            b.RoofHeight = Metres(Tag("roof:height"));
            b.Roof = Tag("roof:shape") switch
            {
                null => OsmRoofShape.Unknown,
                "flat" => OsmRoofShape.Flat,
                _ => OsmRoofShape.Pitched,
            };
            b.StartYear = Year(Tag("start_date") ?? Tag("building:start_date") ?? Tag("construction_date"));
            b.Heritage = OpenSkylines.Core.Zoning.HeritageListing.ListedByTags(tags);
            return b;
        }

        /// <summary>
        /// The year in a date tag: "1755", "1890-05-01", "~1900", "1950s",
        /// "before 1920" (the first four digits); "C19" (a century, its middle
        /// year). 0 when there is none.
        /// </summary>
        public static int Year(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            string s = value.Trim();
            for (int i = 0; i + 4 <= s.Length; i++)
            {
                if (char.IsDigit(s[i]) && char.IsDigit(s[i + 1]) && char.IsDigit(s[i + 2]) && char.IsDigit(s[i + 3]) &&
                    (i + 4 == s.Length || !char.IsDigit(s[i + 4])) && (i == 0 || !char.IsDigit(s[i - 1])))
                {
                    return int.Parse(s.Substring(i, 4), CultureInfo.InvariantCulture);
                }
            }

            if (s.Length >= 2 && (s[0] == 'C' || s[0] == 'c') && int.TryParse(s.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out int century) && century >= 1 && century <= 21)
            {
                return (century - 1) * 100 + 50;
            }

            return 0;
        }

        /// <summary>A whole number of storeys from a tag ("3", "2.5" rounds up); 0 when missing or not a number.</summary>
        static int Count(string value)
        {
            if (value == null || !double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0 || v > MaxFloors) return 0;
            return (int)Math.Ceiling(v - 1e-6);
        }

        /// <summary>
        /// A length in metres from a tag: "12", "12.5 m", "40'" (feet) or
        /// "40 ft"; NaN when missing or not a length.
        /// </summary>
        public static float Metres(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return float.NaN;
            string s = value.Trim().Replace(',', '.');
            double factor = 1;
            if (s.EndsWith("ft", StringComparison.OrdinalIgnoreCase)) { factor = 0.3048; s = s.Substring(0, s.Length - 2); }
            else if (s.EndsWith("'", StringComparison.Ordinal)) { factor = 0.3048; s = s.Substring(0, s.Length - 1); }
            else if (s.EndsWith("m", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 1);
            if (!double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 0 || v > 1000) return float.NaN;
            return (float)(v * factor);
        }

        /// <summary>Longitude/latitude to map metres, the same local projection as water and land use.</summary>
        static float[] Project(List<(double lon, double lat)> ring, double lat0, double lon0)
        {
            var r = new float[ring.Count * 2];
            for (int i = 0; i < ring.Count; i++)
            {
                (double lon, double lat) = ring[i];
                r[2 * i] = (float)((lon - lon0) * MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
                r[2 * i + 1] = (float)((lat - lat0) * MetresPerDegree);
            }

            return r;
        }

        /// <summary>Signed area of a ring of x, z pairs (shoelace).</summary>
        public static double RingArea(float[] ring)
        {
            double sum = 0;
            int n = ring.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                sum += (double)ring[2 * j] * ring[2 * i + 1] - (double)ring[2 * i] * ring[2 * j + 1];
            }

            return sum * 0.5;
        }

        /// <summary>
        /// The smallest rectangle around some points (rotating over the convex
        /// hull's edges): its middle, the unit direction of its shorter side,
        /// and half its longer and shorter sides. False with fewer than three
        /// distinct points or no area.
        /// </summary>
        public static bool MinAreaRectangle(IReadOnlyList<(double x, double z)> points,
            out double centreX, out double centreZ, out double forwardX, out double forwardZ, out double halfWidth, out double halfDepth)
        {
            centreX = centreZ = forwardX = forwardZ = halfWidth = halfDepth = 0;
            List<(double x, double z)> hull = ConvexHull(points);
            if (hull.Count < 3) return false;
            double best = double.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                (double x0, double z0) = hull[i];
                (double x1, double z1) = hull[(i + 1) % hull.Count];
                double length = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
                if (length < 1e-9) continue;
                double ux = (x1 - x0) / length, uz = (z1 - z0) / length; // along the edge
                double vx = -uz, vz = ux; // across it
                double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
                foreach ((double x, double z) in hull)
                {
                    double pu = x * ux + z * uz, pv = x * vx + z * vz;
                    minU = Math.Min(minU, pu); maxU = Math.Max(maxU, pu);
                    minV = Math.Min(minV, pv); maxV = Math.Max(maxV, pv);
                }

                double area = (maxU - minU) * (maxV - minV);
                if (area >= best - 1e-9) continue;
                best = area;
                double mu = (minU + maxU) * 0.5, mv = (minV + maxV) * 0.5;
                centreX = mu * ux + mv * vx;
                centreZ = mu * uz + mv * vz;
                double su = (maxU - minU) * 0.5, sv = (maxV - minV) * 0.5;
                // Forward runs along the shorter side (the depth), the width along the longer one.
                if (sv <= su) { halfWidth = su; halfDepth = sv; forwardX = vx; forwardZ = vz; }
                else { halfWidth = sv; halfDepth = su; forwardX = ux; forwardZ = uz; }
            }

            if (best <= 1e-9 || best == double.MaxValue) return false;

            // One of the two opposite directions, the same every time: the one pointing more south, then more east.
            if (forwardZ > 1e-9 || (Math.Abs(forwardZ) <= 1e-9 && forwardX < 0)) { forwardX = -forwardX; forwardZ = -forwardZ; }
            return true;
        }

        /// <summary>The convex hull (Andrew's monotone chain), counter-clockwise, without repeating the first point.</summary>
        static List<(double x, double z)> ConvexHull(IReadOnlyList<(double x, double z)> points)
        {
            var sorted = new List<(double x, double z)>(points);
            sorted.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));
            var hull = new List<(double x, double z)>(sorted.Count + 1);
            static double Cross((double x, double z) o, (double x, double z) a, (double x, double z) b) =>
                (a.x - o.x) * (b.z - o.z) - (a.z - o.z) * (b.x - o.x);
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int k = 0; k < sorted.Count; k++)
                {
                    var p = sorted[pass == 0 ? k : sorted.Count - 1 - k];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                    hull.Add(p);
                }

                hull.RemoveAt(hull.Count - 1);
            }

            return hull;
        }

        /// <summary>Joins member ways end to end into closed rings; pieces that never close are dropped.</summary>
        static List<List<(double lon, double lat)>> JoinRings(List<List<(double lon, double lat)>> ways)
        {
            var rings = new List<List<(double, double)>>();
            var open = new List<List<(double lon, double lat)>>();
            foreach (var w in ways)
            {
                if (w.Count < 2) continue;
                if (w.Count > 3 && w[0].Equals(w[w.Count - 1])) rings.Add(w);
                else open.Add(new List<(double, double)>(w));
            }

            while (open.Count > 0)
            {
                var ring = open[0];
                open.RemoveAt(0);
                bool grew = true;
                while (!ring[0].Equals(ring[ring.Count - 1]) && grew)
                {
                    grew = false;
                    for (int i = 0; i < open.Count; i++)
                    {
                        var w = open[i];
                        var end = ring[ring.Count - 1];
                        if (w[0].Equals(end)) { ring.AddRange(w.GetRange(1, w.Count - 1)); }
                        else if (w[w.Count - 1].Equals(end)) { w.Reverse(); ring.AddRange(w.GetRange(1, w.Count - 1)); }
                        else continue;
                        open.RemoveAt(i);
                        grew = true;
                        break;
                    }
                }

                if (ring.Count > 3 && ring[0].Equals(ring[ring.Count - 1])) rings.Add(ring);
            }

            return rings;
        }

        /// <summary>Writes buildings to a file (deflated), in the order given.</summary>
        public static void Write(string path, IReadOnlyList<OsmBuilding> buildings)
        {
            using FileStream file = File.Create(path);
            using var deflate = new DeflateStream(file, CompressionLevel.Optimal);
            using var o = new BinaryWriter(deflate);
            o.Write(Magic);
            o.Write(FileVersion);
            o.Write(Attribution);
            o.Write(buildings.Count);
            foreach (OsmBuilding b in buildings)
            {
                o.Write(b.Id);
                o.Write((byte)b.Kind);
                o.Write((short)b.Levels);
                o.Write((short)b.UndergroundLevels);
                o.Write((short)b.RoofLevels);
                o.Write(b.Height);
                o.Write(b.RoofHeight);
                o.Write((byte)b.Roof);
                o.Write((short)b.StartYear);
                o.Write(b.Area);
                o.Write(b.CentreX);
                o.Write(b.CentreZ);
                o.Write(b.ForwardX);
                o.Write(b.ForwardZ);
                o.Write(b.HalfWidth);
                o.Write(b.HalfDepth);
                o.Write((short)b.Rings.Count);
                o.Write((short)b.OuterRings);
                foreach (float[] ring in b.Rings)
                {
                    o.Write(ring.Length / 2);
                    foreach (float v in ring) o.Write(v);
                }

                o.Write(b.Heritage);
            }
        }

        /// <summary>The buildings of a map folder, in id order; empty when the map has none (an invented map, or one made before buildings were imported).</summary>
        public static List<OsmBuilding> Load(string mapFolder)
        {
            var list = new List<OsmBuilding>();
            string path = string.IsNullOrEmpty(mapFolder) ? null : Path.Combine(mapFolder, FileName);
            if (path == null || !File.Exists(path)) return list;
            using FileStream file = File.OpenRead(path);
            using var deflate = new DeflateStream(file, CompressionMode.Decompress);
            using var r = new BinaryReader(deflate);
            if (r.ReadUInt32() != Magic) throw new InvalidDataException($"{path} is not a buildings file");
            int version = r.ReadInt32();
            if (version > FileVersion) throw new InvalidDataException($"{path} is from a newer game (version {version})");
            r.ReadString(); // attribution
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var b = new OsmBuilding
                {
                    Id = r.ReadInt64(),
                    Kind = (OsmBuildingKind)r.ReadByte(),
                    Levels = r.ReadInt16(),
                    UndergroundLevels = r.ReadInt16(),
                    RoofLevels = r.ReadInt16(),
                    Height = r.ReadSingle(),
                    RoofHeight = r.ReadSingle(),
                    Roof = (OsmRoofShape)r.ReadByte(),
                    StartYear = r.ReadInt16(),
                    Area = r.ReadSingle(),
                    CentreX = r.ReadSingle(),
                    CentreZ = r.ReadSingle(),
                    ForwardX = r.ReadSingle(),
                    ForwardZ = r.ReadSingle(),
                    HalfWidth = r.ReadSingle(),
                    HalfDepth = r.ReadSingle(),
                };
                int rings = r.ReadInt16();
                b.OuterRings = r.ReadInt16();
                for (int k = 0; k < rings; k++)
                {
                    var ring = new float[r.ReadInt32() * 2];
                    for (int j = 0; j < ring.Length; j++) ring[j] = r.ReadSingle();
                    b.Rings.Add(ring);
                }

                if (version >= 2) b.Heritage = r.ReadBoolean();
                list.Add(b);
            }

            return list;
        }

        static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
    }
}
