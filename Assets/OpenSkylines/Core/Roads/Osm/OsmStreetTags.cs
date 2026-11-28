// The way OpenStreetMap tags become lanes follows osm2streets' lane_specs_ltr
// (https://github.com/a-b-street/osm2streets), Copyright the A/B Street
// contributors, licensed under the Apache License, Version 2.0 (see
// Assets/ThirdParty/ABStreet/LICENSE.txt). Changed: rewritten in C#, simplified,
// with surfaces, widths and left-hand traffic laid out for OpenSkylines. The
// rest of this file is MIT, as is OpenSkylines.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads.Osm
{
    /// <summary>One strip across an imported street, as <see cref="LaneSpec"/> but free of Unity.</summary>
    public struct OsmLane
    {
        public LaneType Type;
        public LaneDirection Direction;
        public float Width;
        public Surface Surface;
        public TurnMask Turns;

        /// <summary>Lane changes it forbids (<c>change:lanes</c>, issue #566), sides as its drivers see them.</summary>
        public LaneChangeBan Change;

        public OsmLane(LaneType type, LaneDirection direction, float width, Surface surface, TurnMask turns = TurnMask.None)
        {
            Type = type;
            Direction = direction;
            Width = width;
            Surface = surface;
            Turns = turns;
            Change = LaneChangeBan.None;
        }
    }

    /// <summary>
    /// What one OpenStreetMap way says about its street: its kind, speed
    /// limit, every strip from the left edge to the right edge looking along
    /// the way (as <see cref="CrossSection.Lanes"/>), and whether it is a
    /// bridge or a tunnel. Laid out for the game's traffic side already.
    /// </summary>
    public sealed class OsmStreetProfile
    {
        public string Highway;
        public RoadClass Class;

        /// <summary>Metres per second.</summary>
        public float SpeedLimit;

        public readonly List<OsmLane> Lanes = new List<OsmLane>();

        public bool Bridge;
        public bool Tunnel;

        /// <summary>
        /// A bridge that opens for boats (#39): <c>bridge=movable</c> with
        /// <c>bridge:movable=bascule|swing|lift</c> (a <c>movable</c> bridge of
        /// another or no kind is taken as a bascule, the commonest); None otherwise.
        /// </summary>
        public OpenSkylines.Core.Roads.Bridges.MovableKind Movable;

        /// <summary>OSM layer: above 0 over other ways, below 0 under them.</summary>
        public int Layer;

        public string Name;
        public bool LeftHandTraffic;

        /// <summary>
        /// Tram tracks in the street (issue #566): the way says so itself
        /// (<c>railway=tram</c>, <c>embedded_rails=tram</c>), or a tram way runs
        /// along it (<see cref="OsmStreetNetwork"/>). Built with the street's tram option.
        /// </summary>
        public bool Tram;

        /// <summary>
        /// Metres to the right (looking along the way) from the OSM line to the
        /// middle of the street (issue #566, <c>placement</c>): the line is drawn
        /// along one lane's edge or middle rather than the carriageway's middle.
        /// </summary>
        public float PlacementOffset;

        /// <summary>
        /// A railway rather than a street (issue #206): its formation from
        /// <see cref="OsmRail"/>, laid out for right-hand running (the importer
        /// mirrors it for the kind's side). <see cref="Lanes"/> is empty then.
        /// </summary>
        public RailCrossSection Rail;

        public float TotalWidth
        {
            get
            {
                float w = 0f;
                foreach (OsmLane lane in Lanes) w += lane.Width;
                return w;
            }
        }

        public int Count(LaneType type, LaneDirection direction)
        {
            int n = 0;
            foreach (OsmLane lane in Lanes)
            {
                if (lane.Type == type && lane.Direction == direction) n++;
            }

            return n;
        }

        /// <summary>
        /// Above (1 and up), on (0) or below (-1 and down) the ground, from
        /// bridge, tunnel and layer: a bridge is at least 1, a tunnel at most -1.
        /// </summary>
        public int Level => Bridge ? Math.Max(1, Layer) : Tunnel ? Math.Min(-1, Layer) : Layer;

        /// <summary>The same short text as <see cref="CrossSection.ToString"/>, with the class and limit: equal texts mean equal streets.</summary>
        public override string ToString()
        {
            var text = new StringBuilder();
            text.Append(Class).Append(' ').Append((SpeedLimit * 3.6f).ToString("0", CultureInfo.InvariantCulture)).Append(':');
            foreach (OsmLane lane in Lanes)
            {
                text.Append(' ');
                text.Append(lane.Type switch
                {
                    LaneType.Driving => "D",
                    LaneType.Parking => "P",
                    LaneType.Sidewalk => "S",
                    LaneType.Shoulder => "H",
                    LaneType.Biking => "B",
                    LaneType.Bus => "U",
                    LaneType.SharedLeftTurn => "T",
                    LaneType.Buffer => "|",
                    LaneType.Median => "M",
                    _ => "?",
                });
                text.Append(lane.Width.ToString("0.##", CultureInfo.InvariantCulture));
                text.Append(lane.Direction switch
                {
                    LaneDirection.Forward => ">",
                    LaneDirection.Backward => "<",
                    _ => "",
                });
                if (lane.Turns != TurnMask.None) text.Append('{').Append((int)lane.Turns).Append('}');
                if (lane.Change != LaneChangeBan.None) text.Append('!').Append((int)lane.Change);
                if (lane.Surface != lane.Type.DefaultSurface()) text.Append('/').Append(lane.Surface);
            }

            if (Tram) text.Append(" +tram");
            return text.ToString();
        }
    }

    /// <summary>Which ways become streets.</summary>
    public sealed class OsmStreetOptions
    {
        /// <summary>Service roads (alleys, access roads); parking aisles and driveways only with <see cref="Driveways"/>.</summary>
        public bool Service = true;
        public bool Driveways;

        /// <summary>Farm and forest tracks.</summary>
        public bool Tracks = true;

        /// <summary>
        /// Footways, paths, bridleways and cycleways of their own. Off by default:
        /// cities map thousands of them, and a sidewalk tagged "separate" then
        /// gets a sidewalk on the street instead.
        /// </summary>
        public bool Paths;

        /// <summary>
        /// Railways (main line, commuter, high speed, light rail, metro), laid
        /// with their gauge and power (issue #206), by these rules (null: the
        /// rules in force). Trams stay street track.
        /// </summary>
        public bool Railways = true;
        public RailRules RailRules;

        public static OsmStreetOptions Default => new OsmStreetOptions();
    }

    /// <summary>
    /// Reads an OpenStreetMap highway way's tags into a street profile:
    /// <c>highway</c>, <c>lanes</c>, <c>lanes:forward</c>/<c>backward</c>/<c>both_ways</c>,
    /// <c>turn:lanes</c> (and <c>:forward</c>/<c>:backward</c>), <c>oneway</c>, <c>junction</c>,
    /// <c>maxspeed</c> (numbers and zones such as <c>PT:urban</c>), <c>sidewalk</c>,
    /// <c>cycleway</c>, <c>busway</c>, <c>bus:lanes</c>/<c>psv:lanes</c>, <c>parking</c>
    /// (both schemes), <c>shoulder</c>, <c>width</c>, <c>surface</c>, <c>bridge</c>,
    /// <c>tunnel</c> and <c>layer</c>. Side tags (<c>:left</c>, <c>:right</c>) are
    /// sides of the way's drawn direction, whatever side traffic keeps to.
    /// </summary>
    public static class OsmStreetTags
    {
        const float Kmh = 1f / 3.6f;

        enum Side { Left, Right }

        enum Cycle { None, Lane, Track }

        /// <summary>The street a way is, or null when it is not one this game builds.</summary>
        public static OsmStreetProfile Read(IReadOnlyDictionary<string, string> tags, bool leftHandTraffic = false, OsmStreetOptions options = null)
        {
            options ??= OsmStreetOptions.Default;
            if (tags == null || !tags.TryGetValue("highway", out string highway) || string.IsNullOrEmpty(highway)) return null;
            if (Tag(tags, "area") == "yes") return null;

            bool link = highway.EndsWith("_link", StringComparison.Ordinal);
            string kind = link ? highway.Substring(0, highway.Length - 5) : highway;
            RoadClass roadClass;
            switch (kind)
            {
                case "motorway": roadClass = RoadClass.Motorway; break;
                case "trunk": roadClass = RoadClass.Trunk; break;
                case "primary":
                case "secondary": roadClass = RoadClass.Arterial; break;
                case "tertiary": roadClass = RoadClass.Collector; break;
                case "residential":
                case "unclassified":
                case "road":
                case "living_street":
                case "busway": roadClass = RoadClass.Local; break;
                case "service":
                    if (!options.Service) return null;
                    string service = Tag(tags, "service");
                    if (!options.Driveways && (service == "parking_aisle" || service == "driveway" || service == "drive-through")) return null;
                    roadClass = RoadClass.Local;
                    break;
                case "track":
                    if (!options.Tracks) return null;
                    roadClass = RoadClass.Rural;
                    break;
                case "pedestrian":
                    roadClass = RoadClass.Footway;
                    break;
                case "footway":
                case "path":
                case "bridleway":
                case "cycleway":
                    if (!options.Paths) return null;
                    roadClass = RoadClass.Footway;
                    break;
                default:
                    return null; // steps, construction, proposed, platforms, raceways...
            }

            var profile = new OsmStreetProfile
            {
                Highway = highway,
                Class = roadClass,
                LeftHandTraffic = leftHandTraffic,
                Name = Tag(tags, "name"),
                Bridge = IsSet(Tag(tags, "bridge")),
                Tunnel = IsSet(Tag(tags, "tunnel")) && Tag(tags, "tunnel") != "building_passage",
                Movable = MovableOf(Tag(tags, "bridge"), Tag(tags, "bridge:movable")),
            };
            if (int.TryParse(Tag(tags, "layer"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int layer))
            {
                profile.Layer = Math.Max(-5, Math.Min(5, layer));
            }

            Surface surface = SurfaceOf(Tag(tags, "surface"), kind == "track" ? Surface.Gravel : Surface.Asphalt);
            if (roadClass == RoadClass.Footway)
            {
                Paths(tags, profile, kind, surface);
                return profile;
            }

            profile.SpeedLimit = SpeedOf(tags, kind, link);
            Street(tags, profile, kind, link, surface);
            profile.Tram = Tag(tags, "railway") == "tram" || (Tag(tags, "embedded_rails") ?? string.Empty).Contains("tram") ||
                           Tag(tags, "railway:embedded") == "tram";
            profile.PlacementOffset = PlacementOffset(Tag(tags, "placement") ?? Tag(tags, "placement:forward"), profile);
            return profile;
        }

        // ---------------------------------------------------------------- paths

        static void Paths(IReadOnlyDictionary<string, string> tags, OsmStreetProfile profile, string kind, Surface surface)
        {
            Surface walk = SurfaceOf(Tag(tags, "surface"), LaneType.Sidewalk.DefaultSurface());
            if (kind == "cycleway")
            {
                profile.SpeedLimit = 30f * Kmh;
                float width = Metres(Tag(tags, "width")) ?? 0f;
                if (OneWay(tags, kind, false) != 0)
                {
                    profile.Lanes.Add(new OsmLane(LaneType.Biking, OneWay(tags, kind, false) > 0 ? LaneDirection.Forward : LaneDirection.Backward,
                        Clamp(LaneType.Biking, width > 0f ? width : 2f), surface));
                }
                else
                {
                    float half = Clamp(LaneType.Biking, width > 0f ? width * 0.5f : 1.5f);
                    LaneDirection left = profile.LeftHandTraffic ? LaneDirection.Forward : LaneDirection.Backward;
                    profile.Lanes.Add(new OsmLane(LaneType.Biking, left, half, surface));
                    profile.Lanes.Add(new OsmLane(LaneType.Biking, Opposite(left), half, surface));
                }

                return;
            }

            // Pedestrian streets and paths: walkable from kerb to kerb, in two halves as the presets have it.
            profile.SpeedLimit = (kind == "pedestrian" ? 10f : 6f) * Kmh;
            float total = Metres(Tag(tags, "width")) ?? (kind == "pedestrian" ? 6f : 2.4f);
            float side = Clamp(LaneType.Sidewalk, total * 0.5f);
            profile.Lanes.Add(new OsmLane(LaneType.Sidewalk, LaneDirection.Both, side, walk));
            profile.Lanes.Add(new OsmLane(LaneType.Sidewalk, LaneDirection.Both, side, walk));
        }

        // ---------------------------------------------------------------- streets

        static void Street(IReadOnlyDictionary<string, string> tags, OsmStreetProfile profile, string kind, bool link, Surface surface)
        {
            bool lht = profile.LeftHandTraffic;
            int oneWay = OneWay(tags, kind, link);
            RoadClass roadClass = profile.Class;

            // How many lanes each way, and a shared turn lane in the middle.
            int? lanes = Int(tags, "lanes"), forward = Int(tags, "lanes:forward"), backward = Int(tags, "lanes:backward");
            bool centre = oneWay == 0 && (Int(tags, "lanes:both_ways") >= 1 ||
                                          (Tag(tags, "turn:lanes:both_ways") ?? string.Empty).Contains("left"));
            int fwd, bwd;
            bool narrow = false;
            if (oneWay != 0)
            {
                int n = (oneWay > 0 ? forward : backward) ?? lanes ?? DefaultOneWayLanes(kind, link);
                fwd = oneWay > 0 ? n : 0;
                bwd = oneWay > 0 ? 0 : n;
            }
            else
            {
                int total = Math.Max(0, (lanes ?? 0) - (centre ? 1 : 0));
                if (forward.HasValue && backward.HasValue)
                {
                    fwd = forward.Value;
                    bwd = backward.Value;
                }
                else if (forward.HasValue)
                {
                    fwd = forward.Value;
                    bwd = lanes.HasValue ? Math.Max(1, total - fwd) : 1;
                }
                else if (backward.HasValue)
                {
                    bwd = backward.Value;
                    fwd = lanes.HasValue ? Math.Max(1, total - bwd) : 1;
                }
                else if (lanes.HasValue && total >= 2)
                {
                    fwd = (total + 1) / 2;
                    bwd = total / 2;
                }
                else
                {
                    // One lane both ways (lanes=1) is two narrow lanes here: a lane needs a direction.
                    narrow = lanes == 1 || kind == "track" || kind == "service";
                    fwd = bwd = kind == "motorway" ? 2 : 1;
                }

                fwd = Math.Max(1, fwd);
                bwd = Math.Max(1, bwd);
            }

            fwd = Math.Min(8, Math.Max(0, fwd));
            bwd = Math.Min(8, Math.Max(0, bwd));
            if (fwd + bwd == 0) fwd = 1;

            Surface road = surface;
            float laneWidth = narrow ? LaneType.Driving.MinWidth() : DefaultLaneWidth(kind, roadClass);
            LaneType motor = kind == "busway" ? LaneType.Bus : LaneType.Driving;
            if (motor == LaneType.Bus) laneWidth = Math.Max(laneWidth, LaneType.Bus.MinWidth());

            // Each direction in its drivers' order, left to right as they see it.
            var forwardLanes = new List<OsmLane>();
            var backwardLanes = new List<OsmLane>();
            for (int i = 0; i < fwd; i++) forwardLanes.Add(new OsmLane(motor, LaneDirection.Forward, laneWidth, road));
            for (int i = 0; i < bwd; i++) backwardLanes.Add(new OsmLane(motor, LaneDirection.Backward, laneWidth, road));

            // Per-lane tags run in the drivers' order: for a one-way street the plain key is its direction's.
            string fSuffix = oneWay > 0 ? "" : ":forward", bSuffix = oneWay < 0 ? "" : ":backward";
            bool laneWidths = false;
            if (fwd > 0)
            {
                PerLaneBus(tags, forwardLanes, fSuffix);
                PerLaneTurns(Tag(tags, "turn:lanes" + fSuffix), forwardLanes);
                laneWidths |= PerLaneWidths(Tag(tags, "width:lanes" + fSuffix), forwardLanes);
                PerLaneChange(Tag(tags, "change:lanes" + fSuffix), Tag(tags, "change" + fSuffix) ?? Tag(tags, "change"), forwardLanes);
            }

            if (bwd > 0)
            {
                PerLaneBus(tags, backwardLanes, bSuffix);
                PerLaneTurns(Tag(tags, "turn:lanes" + bSuffix), backwardLanes);
                laneWidths |= PerLaneWidths(Tag(tags, "width:lanes" + bSuffix), backwardLanes);
                PerLaneChange(Tag(tags, "change:lanes" + bSuffix), Tag(tags, "change" + bSuffix) ?? Tag(tags, "change"), backwardLanes);
            }

            // Left to right looking along the way: the forward drivers' order is ours, the backward drivers' reversed.
            backwardLanes.Reverse();
            var motorLanes = new List<OsmLane>();
            motorLanes.AddRange(lht ? forwardLanes : backwardLanes);
            if (centre) motorLanes.Add(new OsmLane(LaneType.SharedLeftTurn, LaneDirection.Both, LaneType.SharedLeftTurn.DefaultWidth(), road));
            else if (fwd > 0 && bwd > 0 && Divider(Tag(tags, "divider")) is OsmLane median) motorLanes.Add(median); // issue #566
            motorLanes.AddRange(lht ? backwardLanes : forwardLanes);

            // Bus lanes by side (busway=lane): the kerb lane on that side becomes one, or one is added.
            BusSide(tags, motorLanes, Side.Left, oneWay, lht, road);
            BusSide(tags, motorLanes, Side.Right, oneWay, lht, road);

            // Overall carriageway width (width=*) spreads over the motor lanes, unless they have widths of their own (width:lanes).
            if (!laneWidths && Metres(Tag(tags, "width")) is float width && width > 0f)
            {
                float fixedWidth = 0f, motorWidth = 0f;
                foreach (OsmLane lane in motorLanes)
                {
                    if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus) motorWidth += lane.Width;
                    else fixedWidth += lane.Width;
                }

                if (motorWidth > 0f)
                {
                    float scale = Math.Max(0.1f, (width - fixedWidth) / motorWidth);
                    for (int i = 0; i < motorLanes.Count; i++)
                    {
                        OsmLane lane = motorLanes[i];
                        if (lane.Type != LaneType.Driving && lane.Type != LaneType.Bus) continue;
                        lane.Width = Math.Max(lane.Type.MinWidth(), Math.Min(5f, lane.Width * scale));
                        motorLanes[i] = lane;
                    }
                }
            }

            // Kerbside strips, from the carriageway outwards.
            List<OsmLane> left = Kerbside(tags, profile, kind, link, Side.Left, oneWay, road);
            List<OsmLane> right = Kerbside(tags, profile, kind, link, Side.Right, oneWay, road);
            left.Reverse();
            profile.Lanes.AddRange(left);
            profile.Lanes.AddRange(motorLanes);
            profile.Lanes.AddRange(right);
        }

        /// <summary>The direction traffic on one side of a two-way street goes, from the way's drawn direction.</summary>
        static LaneDirection SideDirection(Side side, int oneWay, bool lht)
        {
            if (oneWay > 0) return LaneDirection.Forward;
            if (oneWay < 0) return LaneDirection.Backward;
            bool forwardOnLeft = lht;
            return (side == Side.Left) == forwardOnLeft ? LaneDirection.Forward : LaneDirection.Backward;
        }

        /// <summary>
        /// Whether a side of the way is the kerb side of a one-way street's traffic
        /// (the right in right-hand traffic, for a street one-way along the way);
        /// on a two-way street, the side its nearer traffic keeps to.
        /// </summary>
        static bool KerbSide(Side side, int oneWay, bool lht) => ((side == Side.Right) != lht) == (oneWay >= 0);

        static List<OsmLane> Kerbside(IReadOnlyDictionary<string, string> tags, OsmStreetProfile profile, string kind, bool link, Side side,
            int oneWay, Surface road)
        {
            var strips = new List<OsmLane>();
            string s = side == Side.Left ? "left" : "right";
            LaneDirection traffic = SideDirection(side, oneWay, profile.LeftHandTraffic);

            (Cycle cycle, LaneDirection? cycleDirection, bool twoWay) = CycleOn(tags, side, oneWay, profile.LeftHandTraffic, traffic);
            float? parking = ParkingOn(tags, s);
            float cycleWidth = Metres(Tag(tags, "cycleway:" + s + ":width") ?? Tag(tags, "cycleway:both:width") ?? Tag(tags, "cycleway:width"))
                               ?? (cycle == Cycle.Track ? 2f : 1.5f);
            Surface cycleSurface = SurfaceOf(Tag(tags, "cycleway:" + s + ":surface") ?? Tag(tags, "cycleway:surface"), road);

            void AddCycle()
            {
                if (cycle == Cycle.None) return;
                if (twoWay)
                {
                    float half = Clamp(LaneType.Biking, cycleWidth * 0.5f);
                    // Inner strip runs with the street's nearer traffic.
                    strips.Add(new OsmLane(LaneType.Biking, traffic, half, cycleSurface));
                    strips.Add(new OsmLane(LaneType.Biking, Opposite(traffic), half, cycleSurface));
                }
                else
                {
                    strips.Add(new OsmLane(LaneType.Biking, cycleDirection ?? traffic, Clamp(LaneType.Biking, cycleWidth), cycleSurface));
                }
            }

            if (cycle == Cycle.Lane) AddCycle();
            if (parking is float bay) strips.Add(new OsmLane(LaneType.Parking, traffic, bay, road));
            if (cycle == Cycle.Track)
            {
                strips.Add(new OsmLane(LaneType.Buffer, LaneDirection.Both, 0.5f, LaneType.Buffer.DefaultSurface()));
                AddCycle();
            }

            if (ShoulderOn(tags, profile.Class, kind, link, side, oneWay, profile.LeftHandTraffic, out float shoulder))
            {
                strips.Add(new OsmLane(LaneType.Shoulder, LaneDirection.Both, Clamp(LaneType.Shoulder, shoulder), road));
            }

            if (SidewalkOn(tags, profile.Class, kind, link, s))
            {
                float width = Metres(Tag(tags, "sidewalk:" + s + ":width") ?? Tag(tags, "sidewalk:both:width") ?? Tag(tags, "sidewalk:width"))
                              ?? (profile.Class == RoadClass.Arterial ? 3f : kind == "living_street" ? 1.5f : 2f);
                Surface walk = SurfaceOf(Tag(tags, "sidewalk:" + s + ":surface") ?? Tag(tags, "sidewalk:both:surface") ?? Tag(tags, "sidewalk:surface"),
                    LaneType.Sidewalk.DefaultSurface());
                strips.Add(new OsmLane(LaneType.Sidewalk, LaneDirection.Both, Clamp(LaneType.Sidewalk, width), walk));
            }

            return strips;
        }

        static bool SidewalkOn(IReadOnlyDictionary<string, string> tags, RoadClass roadClass, string kind, bool link, string side)
        {
            string v = Tag(tags, "sidewalk:" + side) ?? Tag(tags, "sidewalk:both");
            if (v != null) return v == "yes" || v == "separate";
            switch (Tag(tags, "sidewalk"))
            {
                // "separate": drawn as a footway of its own. Footways are not imported by default, so the street keeps one.
                case "both": case "yes": case "separate": return true;
                case "left": return side == "left";
                case "right": return side == "right";
                case "no": case "none": case "false": return false;
            }

            if (link) return false;
            return roadClass switch
            {
                RoadClass.Motorway or RoadClass.Trunk or RoadClass.Rural => false,
                _ => kind != "service" && kind != "busway" && kind != "track",
            };
        }

        static bool ShoulderOn(IReadOnlyDictionary<string, string> tags, RoadClass roadClass, string kind, bool link, Side side, int oneWay, bool lht,
            out float width)
        {
            string s = side == Side.Left ? "left" : "right";
            float? tagged = Metres(Tag(tags, "shoulder:" + s + ":width") ?? Tag(tags, "shoulder:both:width") ?? Tag(tags, "shoulder:width"));
            string v = Tag(tags, "shoulder:" + s) ?? Tag(tags, "shoulder:both");
            bool? on = v != null ? v == "yes" : null;
            switch (Tag(tags, "shoulder"))
            {
                case "both": case "yes": on ??= true; break;
                case "left": on ??= side == Side.Left; break;
                case "right": on ??= side == Side.Right; break;
                case "no": on ??= false; break;
            }

            // Motorways and trunk roads: a hard shoulder on the kerb side, a narrow one by the central reserve.
            bool kerbSide = oneWay == 0 || KerbSide(side, oneWay, lht);
            if (on == null && (roadClass == RoadClass.Motorway || roadClass == RoadClass.Trunk))
            {
                on = !link || kerbSide;
                width = tagged ?? (roadClass == RoadClass.Motorway && !link ? (kerbSide ? 3f : 1f) : kerbSide ? 1.5f : 0.75f);
                return on.Value;
            }

            width = tagged ?? 1f;
            return on == true;
        }

        static (Cycle kind, LaneDirection? direction, bool twoWay) CycleOn(IReadOnlyDictionary<string, string> tags, Side side, int oneWay, bool lht,
            LaneDirection traffic)
        {
            string s = side == Side.Left ? "left" : "right";
            string v = Tag(tags, "cycleway:" + s) ?? Tag(tags, "cycleway:both");
            bool opposite = false;
            if (v == null && Tag(tags, "cycleway") is string plain)
            {
                // Untagged sides: cycleway=lane is on both sides of a two-way street, and on the
                // kerb side of a one-way one; opposite_* runs against a one-way street on the other side.
                bool kerb = KerbSide(side, oneWay, lht);
                if (plain.StartsWith("opposite", StringComparison.Ordinal))
                {
                    if (oneWay == 0 || kerb) return (Cycle.None, null, false);
                    opposite = true;
                    v = plain == "opposite" ? "lane" : plain.Substring("opposite_".Length);
                }
                else if (oneWay == 0 || kerb)
                {
                    v = plain;
                }
            }
            else if (v != null && v.StartsWith("opposite", StringComparison.Ordinal))
            {
                opposite = true;
                v = v == "opposite" ? "lane" : v.Substring("opposite_".Length);
            }

            Cycle kind = v switch
            {
                "lane" or "exclusive_lane" or "advisory_lane" => Cycle.Lane,
                "track" => Cycle.Track,
                _ => Cycle.None,
            };
            if (kind == Cycle.None) return (kind, null, false);

            string own = Tag(tags, "cycleway:" + s + ":oneway") ?? Tag(tags, "cycleway:both:oneway");
            if (own == "no") return (kind, null, true);
            LaneDirection direction = opposite ? Opposite(traffic) : traffic;
            if (own == "-1") direction = Opposite(direction);
            return (kind, direction, false);
        }

        /// <summary>Kerbside parking on a side and its strip's width, or null for none (both OSM schemes).</summary>
        static float? ParkingOn(IReadOnlyDictionary<string, string> tags, string side)
        {
            string orientation = Tag(tags, "parking:" + side + ":orientation") ?? Tag(tags, "parking:both:orientation");
            string v = Tag(tags, "parking:" + side) ?? Tag(tags, "parking:both");
            if (v != null)
            {
                if (v != "lane" && v != "street_side" && v != "on_kerb" && v != "half_on_kerb" && v != "shoulder" && v != "yes") return null;
            }
            else
            {
                string old = Tag(tags, "parking:lane:" + side) ?? Tag(tags, "parking:lane:both");
                if (old == null) return null;
                if (old != "parallel" && old != "diagonal" && old != "perpendicular" && old != "marked" && old != "yes") return null;
                orientation ??= old;
            }

            return orientation switch
            {
                "diagonal" => 4.5f,
                "perpendicular" => 5f,
                _ => LaneType.Parking.DefaultWidth(),
            };
        }

        /// <summary>busway=lane and busway:left/right/both: the kerb lane on that side is for buses, or one is added beside it.</summary>
        static void BusSide(IReadOnlyDictionary<string, string> tags, List<OsmLane> motorLanes, Side side, int oneWay, bool lht, Surface road)
        {
            string s = side == Side.Left ? "left" : "right";
            string v = Tag(tags, "busway:" + s) ?? Tag(tags, "busway:both");
            bool kerb = KerbSide(side, oneWay, lht);
            if (v == null && Tag(tags, "busway") is string plain)
            {
                if (plain == "lane" && (oneWay == 0 || kerb)) v = "lane";
                else if (plain == "opposite_lane" && oneWay != 0 && !kerb) v = "opposite_lane";
            }

            if (v != "lane" && v != "opposite_lane" || motorLanes.Count == 0) return;
            int index = side == Side.Left ? 0 : motorLanes.Count - 1;
            OsmLane outer = motorLanes[index];
            LaneDirection direction = SideDirection(side, oneWay, lht);
            if (v == "opposite_lane") direction = Opposite(direction);
            if (outer.Type == LaneType.Bus && outer.Direction == direction) return;

            int sameWay = 0;
            foreach (OsmLane lane in motorLanes)
            {
                if (lane.Type == LaneType.Driving && lane.Direction == direction) sameWay++;
            }

            var bus = new OsmLane(LaneType.Bus, direction, Math.Max(LaneType.Bus.MinWidth(), outer.Width), road, outer.Turns);
            if (outer.Type == LaneType.Driving && outer.Direction == direction && sameWay > 1)
            {
                bus.Change = outer.Change;
                motorLanes[index] = bus;
            }
            else
            {
                bus.Turns = TurnMask.None;
                motorLanes.Insert(side == Side.Left ? 0 : motorLanes.Count, bus);
            }
        }

        /// <summary>
        /// width:lanes (issue #566), in the drivers' order: each lane's own
        /// width, kept to its type's least and 5 m; ignored when it does not
        /// count the same lanes. Whether any width was taken.
        /// </summary>
        static bool PerLaneWidths(string value, List<OsmLane> lanes)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string[] parts = value.Split('|');
            if (parts.Length != lanes.Count) return false;
            bool any = false;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!(Metres(parts[i]) is float w)) continue;
                OsmLane lane = lanes[i];
                lane.Width = Math.Max(lane.Type.MinWidth(), Math.Min(5f, w));
                lanes[i] = lane;
                any = true;
            }

            return any;
        }

        /// <summary>
        /// What divides the two directions (divider=*, issue #566): a barrier
        /// or a kerb is a narrow median, grass a planted one; painted lines
        /// and none leave the lanes side by side. Null for no median.
        /// </summary>
        public static OsmLane? Divider(string value) => value switch
        {
            "barrier" or "guard_rail" or "jersey_barrier" => new OsmLane(LaneType.Median, LaneDirection.Both, 0.8f, Surface.Concrete),
            "kerb" or "curb" => new OsmLane(LaneType.Median, LaneDirection.Both, 1.2f, Surface.Concrete),
            "grass" or "vegetation" => new OsmLane(LaneType.Median, LaneDirection.Both, LaneType.Median.DefaultWidth(), Surface.Grass),
            _ => null,
        };

        /// <summary>bus:lanes / psv:lanes: lanes marked designated are bus lanes.</summary>
        static void PerLaneBus(IReadOnlyDictionary<string, string> tags, List<OsmLane> lanes, string suffix)
        {
            string v = Tag(tags, "bus:lanes" + suffix) ?? Tag(tags, "psv:lanes" + suffix);
            if (v == null) return;
            string[] parts = v.Split('|');
            if (parts.Length != lanes.Count) return;
            int driving = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Trim() != "designated") driving++;
            }

            if (driving == 0 && lanes.Count == 1) return; // a street of only a bus lane stays a street
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Trim() != "designated") continue;
                OsmLane lane = lanes[i];
                lane.Type = LaneType.Bus;
                lane.Width = Math.Max(LaneType.Bus.MinWidth(), lane.Width);
                lanes[i] = lane;
            }
        }

        /// <summary>turn:lanes, in the drivers' order; ignored when it does not count the same lanes.</summary>
        static void PerLaneTurns(string value, List<OsmLane> lanes)
        {
            if (string.IsNullOrEmpty(value)) return;
            string[] parts = value.Split('|');
            if (parts.Length != lanes.Count) return;
            for (int i = 0; i < parts.Length; i++)
            {
                OsmLane lane = lanes[i];
                lane.Turns = Turns(parts[i]);
                lanes[i] = lane;
            }
        }

        /// <summary>
        /// change:lanes (issue #566), in the drivers' order; ignored when it does
        /// not count the same lanes. <paramref name="all"/> (<c>change=*</c>) is
        /// for every lane that way, when there is no per-lane list.
        /// </summary>
        static void PerLaneChange(string value, string all, List<OsmLane> lanes)
        {
            string[] parts = string.IsNullOrEmpty(value) ? null : value.Split('|');
            if (parts != null && parts.Length != lanes.Count) parts = null;
            if (parts == null && string.IsNullOrEmpty(all)) return;
            for (int i = 0; i < lanes.Count; i++)
            {
                OsmLane lane = lanes[i];
                lane.Change = Change(parts != null ? parts[i] : all);
                lanes[i] = lane;
            }
        }

        /// <summary>One lane's change:lanes value: yes, no, not_left, not_right (only_left and only_right ban the other side).</summary>
        public static LaneChangeBan Change(string value) => (value ?? string.Empty).Trim() switch
        {
            "no" => LaneChangeBan.Both,
            "not_left" or "only_right" => LaneChangeBan.Left,
            "not_right" or "only_left" => LaneChangeBan.Right,
            _ => LaneChangeBan.None, // yes, or anything else: as the road allows
        };

        /// <summary>One lane's turn:lanes value, such as "left;through".</summary>
        public static TurnMask Turns(string value)
        {
            TurnMask mask = TurnMask.None;
            foreach (string raw in (value ?? string.Empty).Split(';'))
            {
                mask |= raw.Trim() switch
                {
                    "left" or "sharp_left" => TurnMask.Left,
                    "slight_left" => TurnMask.SlightLeft,
                    "through" => TurnMask.Straight,
                    "right" or "sharp_right" => TurnMask.Right,
                    "slight_right" => TurnMask.SlightRight,
                    "reverse" => TurnMask.UTurn,
                    _ => TurnMask.None, // none, merge_to_*: no marking
                };
            }

            return mask;
        }

        // ---------------------------------------------------------------- values

        /// <summary>1 one way along the way, -1 against it, 0 both ways; motorways and roundabouts are one-way unless tagged otherwise.</summary>
        /// <summary>
        /// placement=* (issue #566): <c>left_of:N</c>, <c>middle_of:N</c>,
        /// <c>right_of:N</c> say the OSM line runs along that edge or the middle
        /// of the Nth carriageway lane from the left; <c>transition</c> and none
        /// mean the middle. Returns metres to the right from the line to the
        /// middle of the street; 0 when the lane is not there.
        /// </summary>
        public static float PlacementOffset(string value, OsmStreetProfile profile)
        {
            if (string.IsNullOrEmpty(value) || profile == null) return 0f;
            int colon = value.IndexOf(':');
            if (colon <= 0) return 0f;
            string where = value.Substring(0, colon);
            if (!int.TryParse(value.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1) return 0f;
            float x = 0f;
            int motor = 0;
            foreach (OsmLane lane in profile.Lanes)
            {
                bool carriageway = lane.Type == LaneType.Driving || lane.Type == LaneType.Bus || lane.Type == LaneType.SharedLeftTurn;
                if (carriageway && ++motor == n)
                {
                    float at = where switch
                    {
                        "left_of" => x,
                        "middle_of" => x + lane.Width * 0.5f,
                        "right_of" => x + lane.Width,
                        _ => float.NaN,
                    };
                    return float.IsNaN(at) ? 0f : profile.TotalWidth * 0.5f - at;
                }

                x += lane.Width;
            }

            return 0f;
        }

        static int OneWay(IReadOnlyDictionary<string, string> tags, string kind, bool link)
        {
            switch (Tag(tags, "oneway"))
            {
                case "yes": case "true": case "1": return 1;
                case "-1": case "reverse": return -1;
                case "no": case "false": case "0": case "reversible": case "alternating": return 0;
            }

            string junction = Tag(tags, "junction");
            return kind == "motorway" || junction == "roundabout" || junction == "circular" ? 1 : 0;
        }

        static int DefaultOneWayLanes(string kind, bool link) =>
            !link && (kind == "motorway" || kind == "trunk") ? 2 : 1;

        static float DefaultLaneWidth(string kind, RoadClass roadClass) => kind switch
        {
            "service" or "track" or "living_street" => LaneType.Driving.MinWidth(),
            _ => roadClass switch
            {
                RoadClass.Motorway => 3.75f,
                RoadClass.Trunk => 3.5f,
                RoadClass.Arterial or RoadClass.Collector => 3.25f,
                _ => 3f,
            },
        };

        /// <summary>The speed limit, from maxspeed (a number or a zone such as PT:urban) or the kind of road.</summary>
        static float SpeedOf(IReadOnlyDictionary<string, string> tags, string kind, bool link)
        {
            foreach (string key in new[] { "maxspeed", "maxspeed:type", "source:maxspeed", "zone:maxspeed" })
            {
                string v = Tag(tags, key);
                if (v == null) continue;
                if (OsmRail.TryMaxSpeed(v, out float speed)) return Math.Min(speed, 130f * Kmh);
                if (ZoneSpeed(v) is float zone) return zone;
            }

            float kmh = kind switch
            {
                "motorway" => link ? 60f : 120f,
                "trunk" => link ? 60f : 90f,
                "living_street" => 20f,
                "service" => 20f,
                "track" => 30f,
                _ => 50f,
            };
            return kmh * Kmh;
        }

        static float? ZoneSpeed(string value)
        {
            string v = value.Trim();
            if (v == "walk") return 6f * Kmh;
            if (v == "none") return 130f * Kmh;
            int colon = v.IndexOf(':');
            string zone = colon >= 0 ? v.Substring(colon + 1) : v;
            switch (zone)
            {
                case "urban": return 50f * Kmh;
                case "rural": return 90f * Kmh;
                case "trunk": return 100f * Kmh;
                case "motorway": return 120f * Kmh;
                case "living_street": return 20f * Kmh;
                case "bicycle_road": return 30f * Kmh;
            }

            // zone30, zone:30
            string digits = zone.StartsWith("zone", StringComparison.Ordinal) ? zone.Substring(4).TrimStart(':') : null;
            if (digits != null && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int z) && z > 0 && z <= 130)
            {
                return z * Kmh;
            }

            return null;
        }

        public static Surface SurfaceOf(string value, Surface fallback)
        {
            switch (value)
            {
                case "asphalt": case "paved": case "chipseal": return Surface.Asphalt;
                case "concrete": case "concrete:plates": case "concrete:lanes": return Surface.Concrete;
                case "sett": case "cobblestone": case "unhewn_cobblestone": case "cobblestone:flattened": return Surface.Setts;
                case "paving_stones": case "bricks": case "paving_stones:30": return Surface.Pavers;
                case "gravel": case "fine_gravel": case "compacted": case "pebblestone": case "unpaved": return Surface.Gravel;
                case "dirt": case "ground": case "earth": case "mud": case "sand": case "grass": case "grass_paver": return Surface.Dirt;
                default: return fallback;
            }
        }

        /// <summary>A length in metres ("7", "7.5 m", "24'"); null when it does not read as one.</summary>
        public static float? Metres(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string v = value.Split(';')[0].Trim();
            float factor = 1f;
            if (v.EndsWith("m", StringComparison.Ordinal)) v = v.Substring(0, v.Length - 1).Trim();
            else if (v.EndsWith("'", StringComparison.Ordinal) || v.EndsWith("ft", StringComparison.Ordinal))
            {
                factor = 0.3048f;
                v = v.TrimEnd('\'', 'f', 't').Trim();
            }

            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float metres) || metres <= 0f || metres > 200f) return null;
            return metres * factor;
        }

        static float Clamp(LaneType type, float width) => Math.Max(type.MinWidth(), Math.Min(12f, width));

        static LaneDirection Opposite(LaneDirection d) =>
            d == LaneDirection.Forward ? LaneDirection.Backward : d == LaneDirection.Backward ? LaneDirection.Forward : d;

        static bool IsSet(string value) => value != null && value != "no" && value != "false";

        /// <summary>The kind of a movable bridge from its OSM tags (#39): None for a fixed one.</summary>
        public static OpenSkylines.Core.Roads.Bridges.MovableKind MovableOf(string bridge, string movable)
        {
            if (bridge != "movable" && movable == null) return OpenSkylines.Core.Roads.Bridges.MovableKind.None;
            return movable switch
            {
                "swing" => OpenSkylines.Core.Roads.Bridges.MovableKind.Swing,
                "lift" or "vertical_lift" => OpenSkylines.Core.Roads.Bridges.MovableKind.VerticalLift,
                "no" => OpenSkylines.Core.Roads.Bridges.MovableKind.None,
                _ => OpenSkylines.Core.Roads.Bridges.MovableKind.Bascule,
            };
        }

        static string Tag(IReadOnlyDictionary<string, string> tags, string key) =>
            tags.TryGetValue(key, out string v) && v != null ? v.Trim() : null;

        static int? Int(IReadOnlyDictionary<string, string> tags, string key) =>
            int.TryParse(Tag(tags, key)?.Split(';')[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
    }
}
