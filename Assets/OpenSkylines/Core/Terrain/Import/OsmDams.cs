using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>What a real dam is for, from its OpenStreetMap tags (issue #400); kept in files and saves, so values never change.</summary>
    [Flags]
    public enum MapDamPurposes : byte
    {
        None = 0,

        /// <summary>A hydroelectric plant: <c>generator:source=hydro</c>, <c>plant:source=hydro</c>, or a hydro plant mapped near the wall.</summary>
        Power = 1,

        /// <summary>Drinking water: <c>reservoir_type=water_storage</c> or <c>drinking_water</c>, <c>drinking_water=yes</c>.</summary>
        Drinking = 2,

        /// <summary>Irrigation: <c>reservoir_type=irrigation</c> or <c>usage=irrigation</c>.</summary>
        Irrigation = 4,

        /// <summary>Flood control: <c>reservoir_type=flood_control</c> or <c>retention</c>.</summary>
        FloodControl = 8,
    }

    /// <summary>A dam, weir or dyke as mapped in OpenStreetMap, in map metres (issue #400).</summary>
    public sealed class OsmDam
    {
        public long Id;

        /// <summary><c>dam</c>, <c>weir</c> or <c>dyke</c>.</summary>
        public string Kind;

        public string Name;

        /// <summary>The wall's line, metres east and north; for a dam mapped as an area, its long axis.</summary>
        public float[] Xs, Zs;

        /// <summary>Mapped as an area (a closed way), not a line.</summary>
        public bool Area;

        /// <summary>The <c>height</c> tag, metres, or NaN.</summary>
        public float HeightM = float.NaN;

        /// <summary>The type from <c>dam:type</c> (or <c>dam</c>, <c>structure</c>), or null; a weir is always <see cref="DamType.Weir"/>.</summary>
        public DamType? Type;

        public MapDamPurposes Purposes;

        /// <summary>The electricity its plant makes, from <c>plant:output:electricity</c> (or a generator's), megawatts; NaN untagged (#582).</summary>
        public float PowerMW = float.NaN;
    }

    /// <summary>Still water mapped in OpenStreetMap that a dam can hold back (issue #400).</summary>
    public sealed class OsmReservoir
    {
        public long Id;
        public string Name;

        /// <summary>Tagged as a reservoir (<c>water=reservoir</c>, <c>landuse=reservoir</c>), not just a lake.</summary>
        public bool Tagged;

        /// <summary>Rings, x and z interleaved, filled even-odd (islands are holes).</summary>
        public readonly List<float[]> Rings = new List<float[]>();

        public float MinX = float.MaxValue, MinZ = float.MaxValue, MaxX = float.MinValue, MaxZ = float.MinValue;

        /// <summary>The surface level, as the water importer works it out (<see cref="OsmDams.ComputeLevels"/>), or NaN.</summary>
        public float Level = float.NaN;

        public MapDamPurposes Purposes;

        internal void AddRing(float[] ring)
        {
            Rings.Add(ring);
            for (int k = 0; k < ring.Length; k += 2)
            {
                MinX = Math.Min(MinX, ring[k]);
                MaxX = Math.Max(MaxX, ring[k]);
                MinZ = Math.Min(MinZ, ring[k + 1]);
                MaxZ = Math.Max(MaxZ, ring[k + 1]);
            }
        }

        /// <summary>Whether a point lies in the water (even-odd over every ring, as the water importer fills it).</summary>
        public bool Contains(float x, float z)
        {
            if (x < MinX || x > MaxX || z < MinZ || z > MaxZ) return false;
            bool inside = false;
            foreach (float[] ring in Rings)
            {
                int n = ring.Length / 2;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float ax = ring[2 * i], az = ring[2 * i + 1], cx = ring[2 * j], cz = ring[2 * j + 1];
                    if ((az > z) != (cz > z) && x < (cx - ax) * (z - az) / (cz - az) + ax) inside = !inside;
                }
            }

            return inside;
        }
    }

    /// <summary>A real map's dam in words (issue #582): its name and the parts its OpenStreetMap tags give it, for its info panel. Translated.</summary>
    public static class MapDamReadout
    {
        /// <summary>The parts a dam's purposes stand for, in a fixed order: powerhouse, drinking water intake tower, irrigation outlet, flood control.</summary>
        public static List<string> Parts(MapDamPurposes purposes)
        {
            var parts = new List<string>();
            if ((purposes & MapDamPurposes.Power) != 0) parts.Add(Translations.Mark("a powerhouse"));
            if ((purposes & MapDamPurposes.Drinking) != 0) parts.Add(Translations.Mark("a drinking water intake tower"));
            if ((purposes & MapDamPurposes.Irrigation) != 0) parts.Add(Translations.Mark("an irrigation outlet"));
            if ((purposes & MapDamPurposes.FloodControl) != 0) parts.Add(Translations.Mark("flood control"));
            return parts;
        }

        /// <summary>The working plant of a powerhouse and of a drinking water intake tower (issue #582): ids in the utility catalogue.</summary>
        public const string PowerhouseType = "power.large_hydro", IntakeTowerType = "water.reservoir_intake";

        /// <summary>How far below the wall a powerhouse stands, and above it in the lake an intake tower, metres (both within reach of the dam's links).</summary>
        public const float PowerhouseOffsetM = 60f, IntakeOffsetM = 60f;

        /// <summary>
        /// Where a real dam's working parts go (issue #582): for power, a hydro power station at the foot of the
        /// wall downstream (linked to the dam by the hydro model, within its reach); for drinking water, an intake
        /// tower in the reservoir upstream of the wall. Facing along the river. In a fixed order.
        /// </summary>
        public static List<(string type, float x, float z, float yaw)> PartSites(Dam dam, MapDamPurposes purposes, float powerMW = float.NaN)
        {
            var sites = new List<(string, float, float, float)>();
            if (dam == null) return sites;
            float yaw = (float)Math.Atan2(dam.UpX, dam.UpZ);
            if ((purposes & MapDamPurposes.Power) != 0)
            {
                sites.Add((PowerhouseFor(powerMW), dam.BedX - dam.UpX * PowerhouseOffsetM, dam.BedZ - dam.UpZ * PowerhouseOffsetM, yaw));
            }

            if ((purposes & MapDamPurposes.Drinking) != 0)
            {
                sites.Add((IntakeTowerType, dam.BedX + dam.UpX * IntakeOffsetM, dam.BedZ + dam.UpZ * IntakeOffsetM, yaw));
            }

            return sites;
        }

        /// <summary>How far a mapped irrigation dam's main canal runs down the valley from its outlet, metres; a point every <see cref="IrrigationCanalStepM"/>.</summary>
        public const float IrrigationCanalM = 3_000f, IrrigationCanalStepM = 250f;

        /// <summary>
        /// The main canal of a real irrigation dam's outlet (issue #582): from the foot of the wall down the valley's
        /// floor (<see cref="DamBreakPlanner.ValleyPath"/>) for <see cref="IrrigationCanalM"/>, so the farmland below
        /// is watered by gravity from the outlet partway up the wall. The points after the outlet itself, world X/Z;
        /// empty when the valley gives no room.
        /// </summary>
        public static List<(float x, float z)> IrrigationCanal(Dam dam, int samplesX, int samplesZ, float originX, float originZ, float cellSize,
            Func<int, int, float> ground)
        {
            List<(float x, float z)> path = DamBreakPlanner.ValleyPath(dam, IrrigationCanalM, IrrigationCanalStepM, samplesX, samplesZ, originX, originZ, cellSize, ground);
            if (path.Count < 2) return new List<(float x, float z)>();
            path.RemoveAt(0);   // just below the wall: the outlet is the canal's first point
            return path;
        }

        /// <summary>
        /// The hydro power station type for a mapped output (#582): the catalogue's hydro plant (not storage) whose
        /// capacity is nearest on a ratio scale (5 MW is nearer 2 than 40); <see cref="PowerhouseType"/> (40 MW) when
        /// untagged or nothing fits.
        /// </summary>
        public static string PowerhouseFor(float powerMW)
        {
            if (float.IsNaN(powerMW) || !(powerMW > 0)) return PowerhouseType;
            string best = PowerhouseType;
            double bestDistance = double.MaxValue;
            foreach (Utilities.FacilityType f in Utilities.UtilityCatalog.Facilities)
            {
                if (!Utilities.HydroPower.IsHydro(f) || Utilities.PowerStorage.IsStorage(f) || f.Capacity <= 0) continue;
                double distance = Math.Abs(Math.Log(f.Capacity / 1e6 / powerMW));
                if (distance < bestDistance || (distance == bestDistance && string.CompareOrdinal(f.Id, best) < 0))
                {
                    bestDistance = distance;
                    best = f.Id;
                }
            }

            return best;
        }

        public static string Describe(string name, MapDamPurposes purposes)
        {
            List<string> parts = Parts(purposes);
            var words = new List<string>(parts.Count);
            foreach (string p in parts) words.Add(Translations.T(p));
            string who = string.IsNullOrEmpty(name) ? Translations.T("A dam of the real map") : name;
            return words.Count == 0
                ? Translations.T("{0}, from OpenStreetMap: mapped with no purpose, it only holds water.", who)
                : Translations.T("{0}, from OpenStreetMap: mapped with {1}.", who, string.Join(", ", words));
        }
    }

    /// <summary>
    /// A real dam joined to the water it holds back (issue #400), as stored
    /// with an imported map (<see cref="OsmDams.FileName"/>): what the game
    /// needs to make a working dam of it with <see cref="OsmDams.Plan"/>.
    /// </summary>
    public sealed class MapDamSite
    {
        public long OsmId;
        public string Kind;
        public string Name;

        /// <summary>The wall's line, metres east and north.</summary>
        public float[] Xs, Zs;

        /// <summary>The water held back: its OpenStreetMap id and its mapped surface level (the reservoir's full level), metres.</summary>
        public long ReservoirId;
        public float FullLevel;

        /// <summary>The <c>height</c> tag, metres, or NaN: the wall is then as high as the ground below it says.</summary>
        public float HeightM = float.NaN;

        public DamType? Type;
        public MapDamPurposes Purposes;

        /// <summary>The way the river flows at the wall: from the reservoir across it (unit vector).</summary>
        public float FlowX, FlowZ;

        /// <summary>Its powerhouse's output as mapped, megawatts (the dam's tag, else the largest hydro plant mapped near it); NaN untagged. File version 2 (#582).</summary>
        public float PowerMW = float.NaN;
    }

    /// <summary>
    /// Real dams on imported maps (issue #400): reads <c>waterway=dam</c>
    /// (lines and areas), <c>waterway=weir</c> and <c>man_made=dyke</c> from
    /// the same Overpass answer as the water (<c>RealMapBuilder.OverpassWaterQuery</c>),
    /// joins each to the still water it holds back, keeps the joined ones with
    /// the map (<see cref="FileName"/>), and plans each as a working dam over
    /// the map's ground (<see cref="Plan"/>), its reservoir at the mapped
    /// level. Pure and deterministic; no network.
    /// </summary>
    public sealed class OsmDams
    {
        /// <summary>The map folder's file of joined dams.</summary>
        public const string FileName = "dams.bin";

        const uint Magic = 0x4D44534Fu; // "OSDM"
        /// <summary>2 (#582): each site's mapped powerhouse output, after its flow; version 1 files read as untagged.</summary>
        const int FileVersion = 2;

        /// <summary>A dam joins water this close to its line, metres.</summary>
        public const float JoinM = 50f;

        /// <summary>A hydro plant mapped this close to a wall makes it a power dam, metres.</summary>
        public const float PlantM = 1500f;

        public readonly List<OsmDam> Dams = new List<OsmDam>();
        public readonly List<OsmReservoir> Reservoirs = new List<OsmReservoir>();

        /// <summary>Hydroelectric plants and generators mapped nearby: their centres.</summary>
        public readonly List<(float x, float z)> HydroPlants = new List<(float x, float z)>();

        /// <summary>Each of <see cref="HydroPlants"/>' mapped output, megawatts (NaN untagged), in the same order (#582).</summary>
        public readonly List<float> HydroPlantMW = new List<float>();

        /// <summary>
        /// An output tag in megawatts (<c>plant:output:electricity</c>): "40 MW", "1.2 GW", "500 kW", "3000000 W";
        /// the first of several; NaN without a number and a unit ("yes").
        /// </summary>
        public static float ParsePowerMW(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return float.NaN;
            string t = text.Split(';')[0].Trim().Replace(',', '.');
            int k = 0;
            while (k < t.Length && (char.IsDigit(t[k]) || t[k] == '.')) k++;
            if (k == 0 || !double.TryParse(t.Substring(0, k), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return float.NaN;
            string unit = t.Substring(k).Trim().ToLowerInvariant();
            double scale = unit switch
            {
                "w" => 1e-6,
                "kw" => 1e-3,
                "mw" => 1,
                "gw" => 1e3,
                _ => double.NaN,
            };
            double mw = value * scale;
            return double.IsNaN(mw) || mw <= 0 || mw > 1e5 ? float.NaN : (float)mw;
        }

        /// <summary>The output a plant's or generator's tags give, megawatts, or NaN.</summary>
        static float OutputMW(Dictionary<string, string> tags)
        {
            float mw = ParsePowerMW(Tag(tags, "plant:output:electricity"));
            return float.IsNaN(mw) ? ParsePowerMW(Tag(tags, "generator:output:electricity")) : mw;
        }

        // ------------------------------------------------------------------ reading

        /// <summary>Reads an Overpass XML answer with geometry (<c>out geom</c>), projected about the map's centre.</summary>
        public static OsmDams Read(Stream xmlStream, double centreLatitude, double centreLongitude)
        {
            var result = new OsmDams();
            using XmlReader xml = XmlReader.Create(xmlStream, new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
            var tags = new Dictionary<string, string>();
            var current = new List<(double lon, double lat)>();
            var members = new List<List<(double lon, double lat)>>();
            string element = null;
            long id = 0;
            (double lon, double lat) node = default;

            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.Name)
                    {
                        case "node" when element == null:
                        case "way" when element == null:
                        case "relation" when element == null:
                            element = xml.Name;
                            id = long.TryParse(xml.GetAttribute("id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : 0;
                            tags.Clear();
                            current = new List<(double lon, double lat)>();
                            members.Clear();
                            if (element == "node")
                            {
                                node = (Number(xml.GetAttribute("lon")), Number(xml.GetAttribute("lat")));
                            }

                            if (xml.IsEmptyElement) element = null;
                            break;
                        case "member" when element == "relation":
                            current = new List<(double lon, double lat)>();
                            if (xml.GetAttribute("type") == "way") members.Add(current);
                            break;
                        case "nd" when element != null:
                            string lat = xml.GetAttribute("lat"), lon = xml.GetAttribute("lon");
                            if (lat != null && lon != null) current.Add((Number(lon), Number(lat)));
                            break;
                        case "tag" when element != null:
                            tags[xml.GetAttribute("k") ?? ""] = xml.GetAttribute("v") ?? "";
                            break;
                    }
                }
                else if (xml.NodeType == XmlNodeType.EndElement && xml.Name == element)
                {
                    if (element == "node") result.AddNode(tags, node, centreLatitude, centreLongitude);
                    else if (element == "way") result.AddWay(id, tags, current, centreLatitude, centreLongitude);
                    else result.AddRelation(id, tags, members, centreLatitude, centreLongitude);
                    element = null;
                }
            }

            return result;
        }

        static double Number(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;

        static (float x, float z) Project((double lon, double lat) p, double lat0, double lon0) =>
            ((float)((p.lon - lon0) * OsmBuildings.MetresPerDegree * Math.Cos(p.lat * Math.PI / 180.0)),
             (float)((p.lat - lat0) * OsmBuildings.MetresPerDegree));

        static float[] ProjectRing(List<(double lon, double lat)> nodes, double lat0, double lon0)
        {
            var ring = new float[nodes.Count * 2];
            for (int k = 0; k < nodes.Count; k++)
            {
                (float x, float z) = Project(nodes[k], lat0, lon0);
                ring[2 * k] = x;
                ring[2 * k + 1] = z;
            }

            return ring;
        }

        static string Tag(Dictionary<string, string> tags, string key) => tags.TryGetValue(key, out string v) ? v : null;

        static bool IsHydroPlant(Dictionary<string, string> tags) =>
            (Tag(tags, "power") == "plant" && Tag(tags, "plant:source") == "hydro") ||
            (Tag(tags, "power") == "generator" && Tag(tags, "generator:source") == "hydro");

        /// <summary>The kind of barrier the tags describe, or null.</summary>
        public static string BarrierKind(Dictionary<string, string> tags)
        {
            string waterway = Tag(tags, "waterway");
            if (waterway == "dam" || waterway == "weir") return waterway;
            return Tag(tags, "man_made") == "dyke" ? "dyke" : null;
        }

        /// <summary>Still water a dam may hold back: a lake or reservoir, not a river's area.</summary>
        static bool IsStillWater(Dictionary<string, string> tags, out bool tagged)
        {
            string water = Tag(tags, "water");
            tagged = water == "reservoir" || Tag(tags, "landuse") == "reservoir";
            if (tagged) return true;
            if (Tag(tags, "natural") != "water") return false;
            return water == null || water == "lake" || water == "pond" || water == "basin" || water == "lagoon" || water == "oxbow";
        }

        /// <summary>The <c>height</c> tag in metres ("40", "40 m", "131 ft"), or NaN.</summary>
        public static float ParseHeight(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return float.NaN;
            string t = text.Trim().ToLowerInvariant().Replace(',', '.');
            float scale = 1f;
            if (t.EndsWith("ft")) { scale = 0.3048f; t = t.Substring(0, t.Length - 2); }
            else if (t.EndsWith("'")) { scale = 0.3048f; t = t.Substring(0, t.Length - 1); }
            else if (t.EndsWith("m")) t = t.Substring(0, t.Length - 1);
            return float.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f && v < 400f ? v * scale : float.NaN;
        }

        /// <summary>The type from a dam's tags, or null when untagged or not understood.</summary>
        public static DamType? ParseType(Dictionary<string, string> tags)
        {
            if (BarrierKind(tags) == "weir") return DamType.Weir;
            foreach (string key in new[] { "dam:type", "dam", "structure" })
            {
                string v = Tag(tags, key)?.ToLowerInvariant();
                if (v == null) continue;
                if (v.Contains("arch")) return DamType.Arch;
                if (v.Contains("gravity") || v.Contains("buttress") || v.Contains("masonry") || v.Contains("concrete")) return DamType.Gravity;
                if (v.Contains("embankment") || v.Contains("earth") || v.Contains("rock")) return DamType.Embankment;
            }

            return null;
        }

        /// <summary>
        /// Operating rules for a real dam by what its tags say it is for (issue #582): a dam only for flood
        /// control keeps its flood space all year (<see cref="DamMode.FloodSpace"/>); a water supply reservoir
        /// without turbines or flood duty saves its water (<see cref="DamMode.Conserve"/>); everything else
        /// follows the rule curve. A dam with turbines and no drinking water puts power before irrigation when
        /// water is short. Nothing tagged: the default rules.
        /// </summary>
        public static void ApplyPurposes(DamRules rules, MapDamPurposes purposes)
        {
            if (rules == null || purposes == MapDamPurposes.None) return;
            bool power = (purposes & MapDamPurposes.Power) != 0, drinking = (purposes & MapDamPurposes.Drinking) != 0;
            bool irrigation = (purposes & MapDamPurposes.Irrigation) != 0, flood = (purposes & MapDamPurposes.FloodControl) != 0;
            if (flood && !power && !drinking && !irrigation) rules.Mode = DamMode.FloodSpace;
            else if (drinking && !power && !flood) rules.Mode = DamMode.Conserve;
            else rules.Mode = DamMode.Automatic;

            if (power && !drinking)
            {
                rules.SetOrder(new[] { DamPurpose.MinimumFlow, DamPurpose.Power, DamPurpose.Irrigation, DamPurpose.Drinking });
            }
        }

        /// <summary>The purposes the tags give (on the dam or the reservoir).</summary>
        public static MapDamPurposes ParsePurposes(Dictionary<string, string> tags)
        {
            var p = MapDamPurposes.None;
            if (Tag(tags, "generator:source") == "hydro" || Tag(tags, "plant:source") == "hydro" || Tag(tags, "power") == "plant") p |= MapDamPurposes.Power;
            if (Tag(tags, "drinking_water") == "yes") p |= MapDamPurposes.Drinking;
            foreach (string key in new[] { "reservoir_type", "usage", "dam:usage" })
            {
                string v = Tag(tags, key);
                if (v == null) continue;
                foreach (string part in v.Split(';'))
                {
                    switch (part.Trim().ToLowerInvariant())
                    {
                        case "water_storage":
                        case "drinking_water":
                        case "water_supply":
                            p |= MapDamPurposes.Drinking;
                            break;
                        case "irrigation":
                            p |= MapDamPurposes.Irrigation;
                            break;
                        case "hydro":
                        case "hydroelectric":
                        case "power":
                        case "hydropower":
                            p |= MapDamPurposes.Power;
                            break;
                        case "flood_control":
                        case "retention":
                        case "flood_protection":
                            p |= MapDamPurposes.FloodControl;
                            break;
                    }
                }
            }

            return p;
        }

        void AddNode(Dictionary<string, string> tags, (double lon, double lat) p, double lat0, double lon0)
        {
            if (!IsHydroPlant(tags) || double.IsNaN(p.lon) || double.IsNaN(p.lat)) return;
            HydroPlants.Add(Project(p, lat0, lon0));
            HydroPlantMW.Add(OutputMW(tags));
        }

        void AddWay(long id, Dictionary<string, string> tags, List<(double lon, double lat)> nodes, double lat0, double lon0)
        {
            if (nodes.Count < 2) return;
            bool closed = nodes.Count > 3 && nodes[0].Equals(nodes[nodes.Count - 1]);
            if (IsHydroPlant(tags))
            {
                AddPlant(ProjectRing(nodes, lat0, lon0), OutputMW(tags));
                return;
            }

            string kind = BarrierKind(tags);
            if (kind != null)
            {
                float[] line = ProjectRing(nodes, lat0, lon0);
                var dam = new OsmDam
                {
                    Id = id, Kind = kind, Name = Tag(tags, "name"), Area = closed && kind != "dyke",
                    HeightM = ParseHeight(Tag(tags, "height")), Type = ParseType(tags), Purposes = ParsePurposes(tags),
                    PowerMW = OutputMW(tags),
                };
                if (dam.Area) line = LongAxis(line);
                SplitLine(line, out dam.Xs, out dam.Zs);
                Dams.Add(dam);
                return;
            }

            if (closed && IsStillWater(tags, out bool tagged))
            {
                var r = new OsmReservoir { Id = id, Name = Tag(tags, "name"), Tagged = tagged, Purposes = ParsePurposes(tags) };
                r.AddRing(ProjectRing(nodes, lat0, lon0));
                Reservoirs.Add(r);
            }
        }

        void AddRelation(long id, Dictionary<string, string> tags, List<List<(double lon, double lat)>> members, double lat0, double lon0)
        {
            if (IsHydroPlant(tags))
            {
                var all = new List<float>();
                foreach (List<(double lon, double lat)> m in members) all.AddRange(ProjectRing(m, lat0, lon0));
                if (all.Count >= 2) AddPlant(all.ToArray(), OutputMW(tags));
                return;
            }

            if (!IsStillWater(tags, out bool tagged)) return;
            var r = new OsmReservoir { Id = id, Name = Tag(tags, "name"), Tagged = tagged, Purposes = ParsePurposes(tags) };
            foreach (List<(double lon, double lat)> ring in JoinRings(members))
            {
                r.AddRing(ProjectRing(ring, lat0, lon0));
            }

            if (r.Rings.Count > 0) Reservoirs.Add(r);
        }

        void AddPlant(float[] points, float mw = float.NaN)
        {
            HydroPlantMW.Add(mw);
            double x = 0, z = 0;
            int n = points.Length / 2;
            for (int k = 0; k < n; k++)
            {
                x += points[2 * k];
                z += points[2 * k + 1];
            }

            HydroPlants.Add(((float)(x / n), (float)(z / n)));
        }

        /// <summary>A dam mapped as an area: the line between its two vertices furthest apart.</summary>
        static float[] LongAxis(float[] ring)
        {
            int n = ring.Length / 2, a = 0, b = Math.Min(1, n - 1);
            double best = -1;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double d = Sq(ring[2 * i] - ring[2 * j]) + Sq(ring[2 * i + 1] - ring[2 * j + 1]);
                    if (d > best)
                    {
                        best = d;
                        a = i;
                        b = j;
                    }
                }
            }

            return new[] { ring[2 * a], ring[2 * a + 1], ring[2 * b], ring[2 * b + 1] };
        }

        static void SplitLine(float[] line, out float[] xs, out float[] zs)
        {
            int n = line.Length / 2;
            xs = new float[n];
            zs = new float[n];
            for (int k = 0; k < n; k++)
            {
                xs[k] = line[2 * k];
                zs[k] = line[2 * k + 1];
            }
        }

        /// <summary>Joins multipolygon member ways that share end points into rings.</summary>
        static List<List<(double lon, double lat)>> JoinRings(List<List<(double lon, double lat)>> ways)
        {
            var open = new List<List<(double lon, double lat)>>();
            foreach (List<(double lon, double lat)> way in ways)
            {
                if (way.Count >= 2) open.Add(new List<(double lon, double lat)>(way));
            }

            var rings = new List<List<(double lon, double lat)>>();
            while (open.Count > 0)
            {
                List<(double lon, double lat)> ring = open[open.Count - 1];
                open.RemoveAt(open.Count - 1);
                bool grew = true;
                while (!ring[0].Equals(ring[ring.Count - 1]) && grew)
                {
                    grew = false;
                    for (int i = 0; i < open.Count; i++)
                    {
                        List<(double lon, double lat)> next = open[i];
                        if (next[0].Equals(ring[ring.Count - 1])) ring.AddRange(next.GetRange(1, next.Count - 1));
                        else if (next[next.Count - 1].Equals(ring[ring.Count - 1]))
                        {
                            next.Reverse();
                            ring.AddRange(next.GetRange(1, next.Count - 1));
                        }
                        else continue;

                        open.RemoveAt(i);
                        grew = true;
                        break;
                    }
                }

                if (ring.Count >= 3) rings.Add(ring);
            }

            return rings;
        }

        // ------------------------------------------------------------------ levels and joining

        /// <summary>
        /// The reservoirs' surface levels from the elevation, as
        /// <c>WaterFeatures.ComputeLevels</c> works out a water area's
        /// (a low percentile of the ground inside it, never below the sea), so
        /// a dam's full level is the lake's mapped level.
        /// </summary>
        public void ComputeLevels(Func<float, float, float> heightAt, float cellSize, float seaLevel)
        {
            foreach (OsmReservoir r in Reservoirs)
            {
                float extent = Math.Max(r.MaxX - r.MinX, r.MaxZ - r.MinZ);
                float step = Math.Max(cellSize, extent / 80f);
                var values = new List<float>();
                for (float z = r.MinZ; z <= r.MaxZ; z += step)
                {
                    for (float x = r.MinX; x <= r.MaxX; x += step)
                    {
                        if (r.Contains(x, z)) values.Add(heightAt(x, z));
                    }
                }

                float level;
                if (values.Count == 0)
                {
                    level = heightAt(r.Rings[0][0], r.Rings[0][1]);
                }
                else
                {
                    values.Sort();
                    level = values[(int)((values.Count - 1) * 0.2f)];
                }

                r.Level = Math.Max(seaLevel, level);
            }
        }

        /// <summary>
        /// Joins each dam to the still water it holds back (within
        /// <see cref="JoinM"/> of its line; a water tagged as a reservoir
        /// first, then the nearest) and works out which way the river runs
        /// across it. Dams with no water, and water whose level is not known,
        /// are left out, each with a line in <paramref name="log"/>.
        /// </summary>
        public List<MapDamSite> Join(List<string> log = null)
        {
            var sites = new List<MapDamSite>();
            foreach (OsmDam dam in Dams)
            {
                OsmReservoir best = null;
                double bestD = double.MaxValue;
                foreach (OsmReservoir r in Reservoirs)
                {
                    if (!Near(dam, r, JoinM)) continue;
                    double d = Distance(dam, r);
                    if (d > JoinM) continue;
                    bool better = best == null || (r.Tagged && !best.Tagged) || (r.Tagged == best.Tagged && (d < bestD || (d == bestD && r.Id < best.Id)));
                    if (!better) continue;
                    best = r;
                    bestD = d;
                }

                string label = string.Format(CultureInfo.InvariantCulture, "{0} {1}{2}", dam.Kind, dam.Id, dam.Name != null ? " (" + dam.Name + ")" : "");
                if (best == null)
                {
                    log?.Add(label + ": no reservoir or lake behind it; left as it is");
                    continue;
                }

                if (float.IsNaN(best.Level))
                {
                    log?.Add(label + ": the level of its water is not known; left as it is");
                    continue;
                }

                if (!Upstream(dam, best, out float flowX, out float flowZ))
                {
                    log?.Add(label + ": cannot tell which side its water is on; left as it is");
                    continue;
                }

                MapDamPurposes purposes = dam.Purposes | best.Purposes;
                (float mx, float mz) = Middle(dam.Xs, dam.Zs);
                float powerMW = dam.PowerMW;
                bool tagged = !float.IsNaN(powerMW);
                for (int k = 0; k < HydroPlants.Count; k++)
                {
                    (float x, float z) = HydroPlants[k];
                    if (Sq(x - mx) + Sq(z - mz) > Sq(PlantM)) continue;
                    purposes |= MapDamPurposes.Power;
                    float plant = k < HydroPlantMW.Count ? HydroPlantMW[k] : float.NaN;
                    if (!tagged && !float.IsNaN(plant) && (float.IsNaN(powerMW) || plant > powerMW)) powerMW = plant;   // the largest plant near it
                }

                sites.Add(new MapDamSite
                {
                    OsmId = dam.Id, Kind = dam.Kind, Name = dam.Name ?? best.Name, Xs = (float[])dam.Xs.Clone(), Zs = (float[])dam.Zs.Clone(),
                    ReservoirId = best.Id, FullLevel = best.Level, HeightM = dam.HeightM, Type = dam.Type, Purposes = purposes,
                    FlowX = flowX, FlowZ = flowZ, PowerMW = powerMW,
                });
            }

            return sites;
        }

        static bool Near(OsmDam dam, OsmReservoir r, float margin)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int k = 0; k < dam.Xs.Length; k++)
            {
                minX = Math.Min(minX, dam.Xs[k]);
                maxX = Math.Max(maxX, dam.Xs[k]);
                minZ = Math.Min(minZ, dam.Zs[k]);
                maxZ = Math.Max(maxZ, dam.Zs[k]);
            }

            return minX - margin <= r.MaxX && maxX + margin >= r.MinX && minZ - margin <= r.MaxZ && maxZ + margin >= r.MinZ;
        }

        /// <summary>The least distance between a dam's line and a water's shore, metres (0 where the line enters the water).</summary>
        static double Distance(OsmDam dam, OsmReservoir r)
        {
            double best = double.MaxValue;
            for (int k = 0; k < dam.Xs.Length; k++)
            {
                if (r.Contains(dam.Xs[k], dam.Zs[k])) return 0;
            }

            foreach (float[] ring in r.Rings)
            {
                int n = ring.Length / 2;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    float ax = ring[2 * j], az = ring[2 * j + 1], bx = ring[2 * i], bz = ring[2 * i + 1];
                    for (int k = 0; k < dam.Xs.Length; k++)
                    {
                        best = Math.Min(best, ToSegment(dam.Xs[k], dam.Zs[k], ax, az, bx, bz, out _));
                        if (k > 0)
                        {
                            best = Math.Min(best, ToSegment(ax, az, dam.Xs[k - 1], dam.Zs[k - 1], dam.Xs[k], dam.Zs[k], out _));
                            if (Crosses(ax, az, bx, bz, dam.Xs[k - 1], dam.Zs[k - 1], dam.Xs[k], dam.Zs[k])) return 0;
                        }
                    }
                }
            }

            return best;
        }

        static bool Crosses(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz)
        {
            double Side(double px, double pz, double qx, double qz, double rx, double rz) => (qx - px) * (rz - pz) - (qz - pz) * (rx - px);
            double d1 = Side(ax, az, bx, bz, cx, cz), d2 = Side(ax, az, bx, bz, dx, dz);
            double d3 = Side(cx, cz, dx, dz, ax, az), d4 = Side(cx, cz, dx, dz, bx, bz);
            return ((d1 > 0) != (d2 > 0)) && ((d3 > 0) != (d4 > 0));
        }

        static double ToSegment(double px, double pz, double ax, double az, double bx, double bz, out double t)
        {
            double dx = bx - ax, dz = bz - az, len = dx * dx + dz * dz;
            t = len > 0 ? Math.Max(0, Math.Min(1, ((px - ax) * dx + (pz - az) * dz) / len)) : 0;
            double cx = ax + dx * t - px, cz = az + dz * t - pz;
            return Math.Sqrt(cx * cx + cz * cz);
        }

        /// <summary>The point halfway along a line.</summary>
        static (float x, float z) Middle(float[] xs, float[] zs)
        {
            double total = 0;
            for (int k = 1; k < xs.Length; k++) total += Math.Sqrt(Sq(xs[k] - xs[k - 1]) + Sq(zs[k] - zs[k - 1]));
            double half = total / 2, run = 0;
            for (int k = 1; k < xs.Length; k++)
            {
                double len = Math.Sqrt(Sq(xs[k] - xs[k - 1]) + Sq(zs[k] - zs[k - 1]));
                if (run + len >= half && len > 0)
                {
                    double t = (half - run) / len;
                    return ((float)(xs[k - 1] + (xs[k] - xs[k - 1]) * t), (float)(zs[k - 1] + (zs[k] - zs[k - 1]) * t));
                }

                run += len;
            }

            return (xs[0], zs[0]);
        }

        /// <summary>Which side of the wall the water is on: the river flows from it across the wall (<paramref name="flowX"/>, <paramref name="flowZ"/>, a unit vector).</summary>
        static bool Upstream(OsmDam dam, OsmReservoir r, out float flowX, out float flowZ)
        {
            flowX = flowZ = 0f;
            int n = dam.Xs.Length;
            double ax = dam.Xs[n - 1] - dam.Xs[0], az = dam.Zs[n - 1] - dam.Zs[0], len = Math.Sqrt(ax * ax + az * az);
            if (len < 1e-3) return false;
            double nx = -az / len, nz = ax / len;
            (float mx, float mz) = Middle(dam.Xs, dam.Zs);
            foreach (float d in new[] { 10f, 25f, 50f, 100f, 200f })
            {
                bool plus = r.Contains((float)(mx + nx * d), (float)(mz + nz * d));
                bool minus = r.Contains((float)(mx - nx * d), (float)(mz - nz * d));
                if (plus == minus) continue;
                double s = plus ? -1 : 1;   // the flow runs away from the water
                flowX = (float)(nx * s);
                flowZ = (float)(nz * s);
                return true;
            }

            // Neither side clearly in the water: the side the water's middle lies on.
            double cx = (r.MinX + r.MaxX) * 0.5 - mx, cz = (r.MinZ + r.MaxZ) * 0.5 - mz;
            double side = cx * nx + cz * nz;
            if (Math.Abs(side) < 1e-3) return false;
            flowX = (float)(side > 0 ? -nx : nx);
            flowZ = (float)(side > 0 ? -nz : nz);
            return true;
        }

        static double Sq(double v) => v * v;

        // ------------------------------------------------------------------ the map's file

        /// <summary>Writes the joined dams into a map folder (nothing when there are none).</summary>
        public static void Write(string mapFolder, IReadOnlyList<MapDamSite> sites)
        {
            string path = Path.Combine(mapFolder, FileName);
            if (sites == null || sites.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }

            using FileStream stream = File.Create(path);
            Write(stream, sites);
        }

        public static void Write(Stream stream, IReadOnlyList<MapDamSite> sites)
        {
            using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            w.Write(Magic);
            w.Write(FileVersion);
            w.Write(sites.Count);
            foreach (MapDamSite s in sites)
            {
                w.Write(s.OsmId);
                w.Write(s.Kind ?? "dam");
                w.Write(s.Name ?? "");
                w.Write(s.Xs.Length);
                for (int k = 0; k < s.Xs.Length; k++)
                {
                    w.Write(s.Xs[k]);
                    w.Write(s.Zs[k]);
                }

                w.Write(s.ReservoirId);
                w.Write(s.FullLevel);
                w.Write(s.HeightM);
                w.Write((byte)(s.Type ?? 0));
                w.Write((byte)s.Purposes);
                w.Write(s.FlowX);
                w.Write(s.FlowZ);
                w.Write(s.PowerMW);   // version 2
            }
        }

        /// <summary>The joined dams stored with a map, or an empty list when it has none.</summary>
        public static List<MapDamSite> Load(string mapFolder)
        {
            string path = mapFolder != null ? Path.Combine(mapFolder, FileName) : null;
            if (path == null || !File.Exists(path)) return new List<MapDamSite>();
            using FileStream stream = File.OpenRead(path);
            return Read(stream, path);
        }

        public static List<MapDamSite> Read(Stream stream, string name = FileName)
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (r.ReadUInt32() != Magic) throw new InvalidDataException($"{name} is not a dams file");
            int version = r.ReadInt32();
            if (version > FileVersion) throw new InvalidDataException($"{name} is from a newer game (version {version})");
            int count = r.ReadInt32();
            var sites = new List<MapDamSite>(count);
            for (int c = 0; c < count; c++)
            {
                var s = new MapDamSite { OsmId = r.ReadInt64(), Kind = r.ReadString(), Name = r.ReadString() };
                if (s.Name.Length == 0) s.Name = null;
                int n = r.ReadInt32();
                s.Xs = new float[n];
                s.Zs = new float[n];
                for (int k = 0; k < n; k++)
                {
                    s.Xs[k] = r.ReadSingle();
                    s.Zs[k] = r.ReadSingle();
                }

                s.ReservoirId = r.ReadInt64();
                s.FullLevel = r.ReadSingle();
                s.HeightM = r.ReadSingle();
                byte type = r.ReadByte();
                s.Type = type == 0 ? (DamType?)null : (DamType)type;
                s.Purposes = (MapDamPurposes)r.ReadByte();
                s.FlowX = r.ReadSingle();
                s.FlowZ = r.ReadSingle();
                if (version >= 2) s.PowerMW = r.ReadSingle();
                sites.Add(s);
            }

            return sites;
        }

        // ------------------------------------------------------------------ planning

        /// <summary>How far below the wall the valley's cross-section is read for the ground the wall stands on, metres (at least three samples).</summary>
        public const float FootOffsetM = 50f;

        /// <summary>
        /// Plans a real dam as a working one (issue #394's <see cref="DamPlanner.Plan"/>)
        /// over the map's ground: its reservoir's full level is the mapped
        /// level, the crest the freeboard above it (a weir's crest is its full
        /// level). Elevation data shows the wall itself, not the valley under
        /// it, so the ground the wall stands on is read from the valley's
        /// cross-section a little below it (<see cref="FootOffsetM"/>), deepened
        /// to the <c>height</c> tag when there is one. The tagged type is
        /// asked for; when the site does not allow it, the cheapest that fits
        /// (never a weir for a mapped dam, whose full level would be its crest).
        /// The plan's reason says why it could not be made.
        /// </summary>
        public static DamPlan Plan(MapDamSite site, int samplesX, int samplesZ, float originX, float originZ, float cellSize,
            Func<int, int, float> ground, IGroundModel geology, double meanInflowM3s = double.NaN)
        {
            bool weir = site.Kind == "weir" || site.Type == DamType.Weir;
            float full = site.FullLevel;
            int n = site.Xs.Length;
            int Clamp(int v, int max) => Math.Max(0, Math.Min(max, v));
            int CellX(float x) => Clamp((int)Math.Round((x - originX) / cellSize), samplesX - 1);
            int CellZ(float z) => Clamp((int)Math.Round((z - originZ) / cellSize), samplesZ - 1);

            // The samples under the mapped line, with the valley's cross-section below each.
            float offset = Math.Max(FootOffsetM, cellSize * 3f);
            float reach = cellSize * 0.75f;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            for (int k = 0; k < n; k++)
            {
                minX = Math.Min(minX, site.Xs[k]);
                maxX = Math.Max(maxX, site.Xs[k]);
                minZ = Math.Min(minZ, site.Zs[k]);
                maxZ = Math.Max(maxZ, site.Zs[k]);
            }

            var below = new Dictionary<long, float>();
            float lowest = float.MaxValue;
            for (int j = CellZ(minZ - reach); j <= CellZ(maxZ + reach); j++)
            {
                for (int i = CellX(minX - reach); i <= CellX(maxX + reach); i++)
                {
                    float x = originX + i * cellSize, z = originZ + j * cellSize;
                    double d = double.MaxValue;
                    for (int k = 1; k < n; k++) d = Math.Min(d, ToSegment(x, z, site.Xs[k - 1], site.Zs[k - 1], site.Xs[k], site.Zs[k], out _));
                    if (d > reach) continue;
                    float foot = ground(CellX(x + site.FlowX * offset), CellZ(z + site.FlowZ * offset));
                    below[((long)j << 32) | (uint)i] = foot;
                    lowest = Math.Min(lowest, foot);
                }
            }

            if (below.Count == 0)
            {
                return new DamPlan { Reason = Translations.Mark("Draw the wall from one bank to the other."), Xs = site.Xs, Zs = site.Zs };
            }

            // At least a metre of water against the wall.
            lowest = Math.Min(lowest, full - 1f);
            float height = !float.IsNaN(site.HeightM) && site.HeightM > 0 ? site.HeightM : full - lowest;
            float crest = weir ? full : full + DamDesign.FreeboardM(DamType.Embankment, height);
            float bed = !float.IsNaN(site.HeightM) && site.HeightM > 0 ? Math.Min(crest - site.HeightM, full - 1f) : lowest;

            // The cross-section, deepened so its lowest point is the bed.
            double stretch = crest - lowest > 1e-3 ? Math.Max(1.0, (crest - bed) / (crest - lowest)) : 1.0;
            float Ground(int i, int j)
            {
                float g = ground(i, j);
                if (!below.TryGetValue(((long)j << 32) | (uint)i, out float foot) || foot >= crest) return g;
                return Math.Min(g, (float)(crest - (crest - foot) * stretch));
            }

            var request = new DamRequest
            {
                Xs = (float[])site.Xs.Clone(), Zs = (float[])site.Zs.Clone(), CrestLevel = crest, Type = weir ? DamType.Weir : site.Type,
                MeanInflowM3s = meanInflowM3s, FlowX = site.FlowX, FlowZ = site.FlowZ,
            };
            DamPlan plan = DamPlanner.Plan(request, samplesX, samplesZ, originX, originZ, cellSize, Ground, geology);
            if (plan.Reason != null && request.Type != null && plan.WhyNot(request.Type.Value) != null)
            {
                // The tagged type does not fit the ground the game knows: the cheapest that does.
                request.Type = null;
                if (weir)
                {
                    crest = full + DamDesign.FreeboardM(DamType.Embankment, height);
                    request.CrestLevel = crest;
                }
                plan = DamPlanner.Plan(request, samplesX, samplesZ, originX, originZ, cellSize, Ground, geology);
            }

            if (plan.Reason == null && !weir && plan.Type == DamType.Weir)
            {
                DamType? best = null;
                foreach (DamType t in DamDesign.Types)
                {
                    if (t != DamType.Weir && plan.Allows(t) && (best == null || plan.CostOf(t) < plan.CostOf(best.Value))) best = t;
                }

                if (best != null)
                {
                    request.Type = best;
                    plan = DamPlanner.Plan(request, samplesX, samplesZ, originX, originZ, cellSize, Ground, geology);
                }
            }

            return plan;
        }
    }
}
