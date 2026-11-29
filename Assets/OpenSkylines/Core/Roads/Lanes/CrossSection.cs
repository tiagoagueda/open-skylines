using System;
using System.Collections.Generic;
using System.Text;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Transport;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>Wires strung over a road. Part of the save format: append only.</summary>
    [Flags]
    public enum OverheadWires : byte
    {
        None = 0,
        /// <summary>Twin trolley wires over the outer lanes, for trolleybuses (usually 600-750 V DC).</summary>
        Trolleybus = 1 << 0,
        /// <summary>A single contact wire over each tram track (usually 750 V DC).</summary>
        TramCatenary = 1 << 1,
        /// <summary>Railway catenary over each track: a contact wire hung from a messenger (25 kV AC, 15 kV, 3 kV or 1.5 kV DC).</summary>
        RailCatenary = 1 << 2,
        /// <summary>A conductor rail beside each railway track (750 V DC): no wires, but fenced and no level crossings.</summary>
        ThirdRail = 1 << 3,
    }

    /// <summary>
    /// Noise walls along a road or railway (issue #111): which edges carry one,
    /// left and right looking from the segment's Start to its End. Part of the
    /// save format: append only.
    /// </summary>
    [Flags]
    public enum NoiseWallSides : byte
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
        Both = Left | Right,
    }

    /// <summary>
    /// Which network a segment belongs to, from its cross-section: a road
    /// (anything with traffic lanes, tram track in the street included), tram
    /// track of its own (only tram track), or a railway (only railway track).
    /// They share junctions where they meet: trams run on from their own
    /// track onto street track, and railways and tram track cross roads at
    /// level crossings.
    /// </summary>
    public enum TrackNetwork : byte
    {
        Road,
        Tram,
        Rail,
    }

    /// <summary>
    /// One strip across a road: a lane, a sidewalk, parking, a median. Widths are
    /// real metres. Part of the save format.
    /// </summary>
    [Serializable]
    public struct LaneSpec : IEquatable<LaneSpec>
    {
        public LaneType Type;
        public LaneDirection Direction;
        public float Width;
        public Surface Surface;

        /// <summary>Movements marked on the lane at the junction it leads into; None for no marking.</summary>
        public TurnMask Turns;

        /// <summary>Lane changes it forbids, sides as its drivers see them (OSM's change:lanes, issue #566); None for none.</summary>
        public LaneChangeBan Change;

        public LaneSpec(LaneType type, LaneDirection direction, float width = 0f, Surface? surface = null, TurnMask turns = TurnMask.None)
        {
            Type = type;
            Direction = direction;
            Width = width > 0f ? width : type.DefaultWidth();
            Surface = surface ?? type.DefaultSurface();
            Turns = turns;
            Change = LaneChangeBan.None;
        }

        public bool Equals(LaneSpec other) =>
            Type == other.Type && Direction == other.Direction && Width.Equals(other.Width) &&
            Surface == other.Surface && Turns == other.Turns && Change == other.Change;

        public override bool Equals(object obj) => obj is LaneSpec other && Equals(other);

        public override int GetHashCode() => HashCode.Combine((int)Type, (int)Direction, Width, (int)Surface, (int)Turns, (int)Change);

        public override string ToString() => $"{Type} {Direction} {Width:0.##} m {Surface}";
    }

    /// <summary>
    /// A road's cross-section: every strip from the left edge to the right edge,
    /// looking from the segment's Start towards its End, as in osm2streets'
    /// lane_specs_ltr. The segment's centre line is the middle of the total width.
    /// Presets are cross-sections; editing a road changes its cross-section in
    /// place. Built for right-hand traffic and mirrored for left-hand traffic.
    /// </summary>
    [Serializable]
    public sealed class CrossSection
    {
        /// <summary>Preset id this was made from, such as "core.local-street". Kept after edits so the UI can show its origin.</summary>
        public string Id;

        /// <summary>Name shown in tooltips (translated through Translations.T by the UI).</summary>
        public string Name;

        public RoadClass Class;

        /// <summary>Speed limit in metres per second. Rulesets may override per class.</summary>
        public float SpeedLimit;

        public readonly List<LaneSpec> Lanes = new List<LaneSpec>();

        /// <summary>
        /// Utility lines laid under the road (water mains, power cables, sewers), with
        /// offsets on the same axis as the lanes. Shared with the utility networks,
        /// which read them from each segment's SegmentUndergroundModule buffer.
        /// </summary>
        public readonly List<UndergroundModule> Modules = new List<UndergroundModule>();

        /// <summary>Wires over the road for trolleybuses or trams.</summary>
        public OverheadWires Overhead;

        /// <summary>How the bays of every parking strip are laid out and reserved.</summary>
        public KerbParking Kerb;

        /// <summary>Gauge of its tram track in millimetres; 0 for standard gauge (1435 mm).</summary>
        public int TrackGaugeMm;

        /// <summary>A preset's own say on bus stops over its class's rule (<see cref="BusStopRules"/>). Not saved per road: read from the road's preset.</summary>
        public BusStoppingRule BusStops;

        /// <summary>Noise walls along its edges (issue #111), standing just outside the outermost strips.</summary>
        public NoiseWallSides NoiseWalls;

        /// <summary>Height of its noise walls above the road, metres (<see cref="DefaultNoiseWallHeight"/> when 0).</summary>
        public float NoiseWallHeight;

        /// <summary>The usual noise wall height, metres, and the range allowed.</summary>
        public const float DefaultNoiseWallHeight = 3f, MinNoiseWallHeight = 1f, MaxNoiseWallHeight = 8f;

        /// <summary>Height of its noise walls, metres: <see cref="NoiseWallHeight"/>, or the default; 0 without walls.</summary>
        public float NoiseWallHeightOrDefault =>
            NoiseWalls == NoiseWallSides.None ? 0f : NoiseWallHeight > 0f ? NoiseWallHeight : DefaultNoiseWallHeight;

        public CrossSection()
        {
        }

        public CrossSection(string id, string name, RoadClass roadClass, float speedLimit, IEnumerable<LaneSpec> lanes)
        {
            Id = id;
            Name = name;
            Class = roadClass;
            SpeedLimit = speedLimit;
            Lanes.AddRange(lanes);
        }

        public CrossSection Clone()
        {
            var copy = new CrossSection(Id, Name, Class, SpeedLimit, Lanes)
            {
                Overhead = Overhead, Kerb = Kerb, TrackGaugeMm = TrackGaugeMm, NoiseWalls = NoiseWalls, NoiseWallHeight = NoiseWallHeight,
                BusStops = BusStops,
            };
            copy.Modules.AddRange(Modules);
            return copy;
        }

        /// <summary>Kerb to kerb including sidewalks, in metres.</summary>
        public float TotalWidth
        {
            get
            {
                float w = 0f;
                foreach (LaneSpec lane in Lanes)
                {
                    w += lane.Width;
                }

                return w;
            }
        }

        public float HalfWidth => TotalWidth * 0.5f;

        /// <summary>
        /// The network this belongs to: a railway when it has railway track,
        /// tram track of its own when its only moving lanes are tram tracks,
        /// otherwise a road. A street with tram track in it is a road that
        /// trams share with everything else on it, junctions and signals
        /// included.
        /// </summary>
        public TrackNetwork Network
        {
            get
            {
                bool tram = false;
                foreach (LaneSpec lane in Lanes)
                {
                    if (lane.Type == LaneType.Rail) return TrackNetwork.Rail;
                    if (lane.Type == LaneType.LightRail) tram = true;
                    else if (lane.Type.IsForMovingVehicles() || lane.Type.IsWalkable() || lane.Type == LaneType.Parking) return TrackNetwork.Road;
                }

                return tram ? TrackNetwork.Tram : TrackNetwork.Road;
            }
        }

        /// <summary>
        /// Distance of a lane's middle from the segment's centre line, positive to the
        /// right looking from Start to End (the side <see cref="Bezier3.Offset"/> moves to).
        /// </summary>
        public float LaneOffset(int index)
        {
            float left = -HalfWidth;
            for (int i = 0; i < index; i++)
            {
                left += Lanes[i].Width;
            }

            return left + Lanes[index].Width * 0.5f;
        }

        /// <summary>Left and right edges of a lane, as offsets from the centre line.</summary>
        public float2 LaneEdges(int index)
        {
            float middle = LaneOffset(index);
            float half = Lanes[index].Width * 0.5f;
            return new float2(middle - half, middle + half);
        }

        /// <summary>
        /// The carriageway: from the left edge of the first lane vehicles use to the right
        /// edge of the last one, as offsets from the centre line. Parking and bike lanes
        /// inside the kerbs count. Zero width when there are none.
        /// </summary>
        public float2 CarriagewayEdges()
        {
            int first = -1, last = -1;
            for (int i = 0; i < Lanes.Count; i++)
            {
                if (IsCarriageway(Lanes[i].Type))
                {
                    if (first < 0)
                    {
                        first = i;
                    }

                    last = i;
                }
            }

            return first < 0 ? float2.zero : new float2(LaneEdges(first).x, LaneEdges(last).y);
        }

        static bool IsCarriageway(LaneType type) =>
            type == LaneType.Driving || type == LaneType.Bus || type == LaneType.Biking || type == LaneType.Parking ||
            type == LaneType.SharedLeftTurn || type == LaneType.LightRail || type == LaneType.Construction ||
            type == LaneType.Shoulder || type == LaneType.Rail;

        /// <summary>Number of lanes of a type going one way.</summary>
        public int Count(LaneType type, LaneDirection direction)
        {
            int n = 0;
            foreach (LaneSpec lane in Lanes)
            {
                if (lane.Type == type && lane.Direction == direction)
                {
                    n++;
                }
            }

            return n;
        }

        public bool Has(LaneType type)
        {
            foreach (LaneSpec lane in Lanes)
            {
                if (lane.Type == type)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether general traffic can only go one way.</summary>
        public bool IsOneWay => Count(LaneType.Driving, LaneDirection.Forward) == 0 ^ Count(LaneType.Driving, LaneDirection.Backward) == 0;

        /// <summary>
        /// The same road for the other traffic side: the strips in reverse order, so
        /// traffic going forward ends up on the left. Directions stay the same.
        /// </summary>
        public CrossSection Mirrored()
        {
            CrossSection copy = Clone();
            copy.Lanes.Reverse();
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                LaneSpec lane = copy.Lanes[i];
                lane.Turns = MirrorTurns(lane.Turns);
                lane.Change = MirrorChange(lane.Change);
                copy.Lanes[i] = lane;
            }

            NegateModuleOffsets(copy);
            copy.NoiseWalls = SwapSides(copy.NoiseWalls);
            return copy;
        }

        /// <summary>Left walls become right ones and back (the strips were reversed).</summary>
        static NoiseWallSides SwapSides(NoiseWallSides sides) =>
            ((sides & NoiseWallSides.Left) != 0 ? NoiseWallSides.Right : NoiseWallSides.None) |
            ((sides & NoiseWallSides.Right) != 0 ? NoiseWallSides.Left : NoiseWallSides.None);

        static TurnMask MirrorTurns(TurnMask turns)
        {
            TurnMask result = turns & (TurnMask.Straight | TurnMask.UTurn);
            if ((turns & TurnMask.Left) != 0) result |= TurnMask.Right;
            if ((turns & TurnMask.Right) != 0) result |= TurnMask.Left;
            if ((turns & TurnMask.SlightLeft) != 0) result |= TurnMask.SlightRight;
            if ((turns & TurnMask.SlightRight) != 0) result |= TurnMask.SlightLeft;
            return result;
        }

        /// <summary>A lane-change ban for the other traffic side: its neighbours change sides, as its turns do.</summary>
        static LaneChangeBan MirrorChange(LaneChangeBan ban) =>
            ((ban & LaneChangeBan.Left) != 0 ? LaneChangeBan.Right : LaneChangeBan.None) |
            ((ban & LaneChangeBan.Right) != 0 ? LaneChangeBan.Left : LaneChangeBan.None);

        /// <summary>The same road seen from its End: strips reversed and directions swapped.</summary>
        public CrossSection Reversed()
        {
            CrossSection copy = Clone();
            copy.Lanes.Reverse();
            for (int i = 0; i < copy.Lanes.Count; i++)
            {
                LaneSpec lane = copy.Lanes[i];
                lane.Direction = lane.Direction switch
                {
                    LaneDirection.Forward => LaneDirection.Backward,
                    LaneDirection.Backward => LaneDirection.Forward,
                    _ => lane.Direction,
                };
                copy.Lanes[i] = lane;
            }

            NegateModuleOffsets(copy);
            copy.NoiseWalls = SwapSides(copy.NoiseWalls);
            return copy;
        }

        static void NegateModuleOffsets(CrossSection section)
        {
            for (int i = 0; i < section.Modules.Count; i++)
            {
                UndergroundModule module = section.Modules[i];
                module.Offset = -module.Offset;
                section.Modules[i] = module;
            }
        }

        /// <summary>Problems that make the cross-section unusable; empty when it is fine.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            if (Lanes.Count == 0)
            {
                problems.Add("a road needs at least one lane");
            }

            for (int i = 0; i < Lanes.Count; i++)
            {
                LaneSpec lane = Lanes[i];
                if (lane.Width < lane.Type.MinWidth() - 1e-4f)
                {
                    problems.Add($"lane {i} ({lane.Type}) is {lane.Width:0.##} m wide, under the {lane.Type.MinWidth():0.##} m minimum");
                }

                bool directed = lane.Type.IsForMovingVehicles() || lane.Type == LaneType.Parking;
                // A railway track may be worked both ways (a single or reversible track).
                if (directed && lane.Direction == LaneDirection.Both && lane.Type != LaneType.Rail)
                {
                    problems.Add($"lane {i} ({lane.Type}) needs a direction");
                }
            }

            foreach (UndergroundModule module in Modules)
            {
                if (math.abs(module.Offset) > HalfWidth + 1e-3f)
                {
                    problems.Add($"the {module.Kind} line at {module.Offset:0.##} m is outside the road");
                }

                if (module.Depth <= 0f)
                {
                    problems.Add($"the {module.Kind} line must be underground");
                }
            }

            if (SpeedLimit <= 0f)
            {
                problems.Add("the speed limit must be above zero");
            }

            if ((Overhead & OverheadWires.TramCatenary) != 0 && !Has(LaneType.LightRail))
            {
                problems.Add("tram wires need tram track");
            }

            if ((Overhead & (OverheadWires.RailCatenary | OverheadWires.ThirdRail)) != 0 && !Has(LaneType.Rail))
            {
                problems.Add("railway electrification needs railway track");
            }

            if ((Overhead & OverheadWires.Trolleybus) != 0 && !Has(LaneType.Driving) && !Has(LaneType.Bus))
            {
                problems.Add("trolleybus wires need a lane buses can use");
            }

            if (NoiseWalls != NoiseWallSides.None && NoiseWallHeight != 0f &&
                !(NoiseWallHeight >= MinNoiseWallHeight && NoiseWallHeight <= MaxNoiseWallHeight))
            {
                problems.Add($"noise walls must be {MinNoiseWallHeight:0} to {MaxNoiseWallHeight:0} m high");
            }

            return problems;
        }

        /// <summary>A short text form, such as "S2.5 D3.5< D3.5> S2.5", for logs and tests.</summary>
        public override string ToString()
        {
            var text = new StringBuilder();
            foreach (LaneSpec lane in Lanes)
            {
                if (text.Length > 0)
                {
                    text.Append(' ');
                }

                text.Append(lane.Type switch
                {
                    LaneType.Driving => "D",
                    LaneType.Parking => "P",
                    LaneType.Sidewalk => "S",
                    LaneType.Shoulder => "H",
                    LaneType.Biking => "B",
                    LaneType.Bus => "U",
                    LaneType.SharedLeftTurn => "T",
                    LaneType.Construction => "C",
                    LaneType.Buffer => "|",
                    LaneType.Median => "M",
                    LaneType.LightRail => "R",
                    LaneType.Planting => "G",
                    LaneType.Rail => "Y",
                    _ => "?",
                });
                text.Append(lane.Width.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                text.Append(lane.Direction switch
                {
                    LaneDirection.Forward => ">",
                    LaneDirection.Backward => "<",
                    _ => "",
                });
            }

            if (Overhead != OverheadWires.None)
            {
                text.Append(" ^").Append(Overhead);
            }

            if (TrackGaugeMm != 0)
            {
                text.Append(" gauge ").Append(TrackGaugeMm).Append(" mm");
            }

            if (!Kerb.Equals(default(KerbParking)) && Has(LaneType.Parking))
            {
                text.Append(" P:").Append(Kerb);
            }

            if (NoiseWalls != NoiseWallSides.None)
            {
                text.Append(" walls ").Append(NoiseWalls).Append(' ')
                    .Append(NoiseWallHeightOrDefault.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)).Append(" m");
            }

            return text.ToString();
        }
    }
}
