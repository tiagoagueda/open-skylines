using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Setup;
using Unity.Mathematics;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// The roundabout designs (sizes and kinds) the road tool builds. Part of the save
    /// format through the ring's preset id. Append only.
    /// </summary>
    public enum RoundaboutSize : byte
    {
        /// <summary>A small urban roundabout: 26 m across, one ring lane, a truck apron round the island.</summary>
        Compact,

        /// <summary>The common single-lane roundabout: 36 m across.</summary>
        SingleLane,

        /// <summary>A two-lane roundabout for main roads: 50 m across, with spiral lane markings.</summary>
        TwoLane,

        /// <summary>
        /// A Dutch turbo roundabout: 46 m across, two lanes kept apart by a raised
        /// divider, so drivers pick their lane before entering and never weave on the ring.
        /// </summary>
        Turbo,

        /// <summary>A large two-lane roundabout with traffic lights at every entry and on the ring before it: 60 m across.</summary>
        Signalised,
    }

    /// <summary>How traffic keeps to the lanes of a ring with more than one.</summary>
    public enum RingLaneDiscipline : byte
    {
        /// <summary>Any lane to any lane, as on an unmarked ring.</summary>
        Free,

        /// <summary>
        /// Spiral markings: the outer lane leaves at the next exit, the inner lane keeps
        /// going and spirals out to the outer lane before the exit it wants (or leaves by a
        /// two-lane exit's inner lane); an entry's near-side lane joins the outer lane, its
        /// other lanes the inner ones.
        /// </summary>
        Spiral,

        /// <summary>As <see cref="Spiral"/>, but the lanes are kerbed apart (drawn with a divider, no line to spiral).</summary>
        Turbo,
    }

    /// <summary>Real dimensions of one roundabout size, in metres.</summary>
    public readonly struct RoundaboutSpec
    {
        public readonly RoundaboutSize Size;

        /// <summary>Inscribed circle diameter: across the ring from outer kerb to outer kerb.</summary>
        public readonly float InscribedDiameter;
        public readonly int RingLanes;
        public readonly float LaneWidth;

        /// <summary>Mountable apron (setts) round the central island for long vehicles; 0 for none.</summary>
        public readonly float ApronWidth;

        /// <summary>Footway round the outside of the ring.</summary>
        public readonly float SidewalkWidth;

        /// <summary>Speed limit on the ring, in m/s.</summary>
        public readonly float SpeedLimit;

        /// <summary>Raised kerb between the ring lanes of a turbo roundabout; 0 for none.</summary>
        public readonly float DividerWidth;

        public RoundaboutSpec(RoundaboutSize size, float inscribedDiameter, int ringLanes, float laneWidth, float apronWidth, float sidewalkWidth, float speedLimit,
            float dividerWidth = 0f)
        {
            DividerWidth = dividerWidth;
            Size = size;
            InscribedDiameter = inscribedDiameter;
            RingLanes = ringLanes;
            LaneWidth = laneWidth;
            ApronWidth = apronWidth;
            SidewalkWidth = sidewalkWidth;
            SpeedLimit = speedLimit;
        }

        /// <summary>Width of the circulating carriageway: the lanes and any divider between them.</summary>
        public float CarriagewayWidth => RingLanes * LaneWidth + (RingLanes > 1 ? DividerWidth * (RingLanes - 1) : 0f);

        /// <summary>Radius of the central island, inside the apron.</summary>
        public float IslandRadius => InscribedDiameter * 0.5f - CarriagewayWidth - ApronWidth;

        /// <summary>Radius of the outer edge, footway included.</summary>
        public float OuterRadius => InscribedDiameter * 0.5f + SidewalkWidth;

        /// <summary>Radius of the ring's centre line (the middle of its cross-section), where the roads join it.</summary>
        public float CentreRadius => (IslandRadius + OuterRadius) * 0.5f;
    }

    /// <summary>
    /// Roundabouts as the road graph sees them: a ring of one-way road segments
    /// round a central island, with a node wherever a road joins it, as OSM and
    /// osm2streets model them (<c>junction=roundabout</c> ways). The ring's
    /// segments carry a cross-section whose preset id starts with
    /// <see cref="PresetPrefix"/>; that is how the lane builder knows that
    /// entries give way to traffic on the ring. Dimensions follow common
    /// European design guidance (UK DMRB CD 116, Portuguese InIR practice):
    /// compact roundabouts of 26 to 36 m, single-lane of 30 to 40 m, two-lane
    /// from about 45 m.
    /// </summary>
    public static class RoundaboutDesign
    {
        /// <summary>Preset ids of ring segments start with this.</summary>
        public const string PresetPrefix = "core.roundabout-";

        const float Kmh = 1f / 3.6f;

        /// <summary>Largest arc one ring segment spans; longer arcs get bend nodes so the Bezier stays a true circle.</summary>
        public const float MaxArcRadians = math.PI * 0.5f;

        /// <summary>Room left along the ring between the kerbs of two roads that join it, in metres.</summary>
        public const float MinGapBetweenArms = 4f;

        public static readonly RoundaboutSize[] Sizes =
        {
            RoundaboutSize.Compact, RoundaboutSize.SingleLane, RoundaboutSize.TwoLane, RoundaboutSize.Turbo, RoundaboutSize.Signalised,
        };

        public static RoundaboutSpec Spec(RoundaboutSize size) => size switch
        {
            RoundaboutSize.SingleLane => new RoundaboutSpec(size, 36f, 1, 6f, 2f, 2.5f, 30f * Kmh),
            RoundaboutSize.TwoLane => new RoundaboutSpec(size, 50f, 2, 4.5f, 1f, 2.5f, 40f * Kmh),
            // CROW's basic turbo: lanes of about 5 m round an 11 to 12 m island, a 0.3 m mountable divider.
            RoundaboutSize.Turbo => new RoundaboutSpec(size, 46f, 2, 5f, 1f, 2.5f, 35f * Kmh, 0.3f),
            RoundaboutSize.Signalised => new RoundaboutSpec(size, 60f, 2, 4.5f, 1f, 2.5f, 40f * Kmh),
            _ => new RoundaboutSpec(RoundaboutSize.Compact, 26f, 1, 5.5f, 1.5f, 2.5f, 30f * Kmh),
        };

        public static string PresetId(RoundaboutSize size) => size switch
        {
            RoundaboutSize.SingleLane => PresetPrefix + "single-lane",
            RoundaboutSize.TwoLane => PresetPrefix + "two-lane",
            RoundaboutSize.Turbo => PresetPrefix + "turbo",
            RoundaboutSize.Signalised => PresetPrefix + "signalised",
            _ => PresetPrefix + "compact",
        };

        /// <summary>The design of a ring segment from its preset id; false for a segment that is not part of a ring.</summary>
        public static bool TryDesignOf(CrossSection section, out RoundaboutSize size)
        {
            size = RoundaboutSize.Compact;
            if (!IsRing(section))
            {
                return false;
            }

            foreach (RoundaboutSize s in Sizes)
            {
                if (section.Id == PresetId(s))
                {
                    size = s;
                    return true;
                }
            }

            return true; // a ring of a design this version does not know: drawn and driven as a compact one
        }

        /// <summary>Whether the ring is signalised: lights at every entry instead of giving way.</summary>
        public static bool IsSignalised(CrossSection section) =>
            TryDesignOf(section, out RoundaboutSize size) && size == RoundaboutSize.Signalised;

        /// <summary>How traffic keeps to the ring's lanes (single-lane rings are <see cref="RingLaneDiscipline.Free"/>).</summary>
        public static RingLaneDiscipline Discipline(CrossSection section)
        {
            if (!TryDesignOf(section, out RoundaboutSize size) || Spec(size).RingLanes < 2)
            {
                return RingLaneDiscipline.Free;
            }

            return size == RoundaboutSize.Turbo ? RingLaneDiscipline.Turbo : RingLaneDiscipline.Spiral;
        }

        /// <summary>English name, marked for translation.</summary>
        public static string Name(RoundaboutSize size) => size switch
        {
            RoundaboutSize.SingleLane => Translations.Mark("Single-lane roundabout"),
            RoundaboutSize.TwoLane => Translations.Mark("Two-lane roundabout"),
            RoundaboutSize.Turbo => Translations.Mark("Turbo roundabout"),
            RoundaboutSize.Signalised => Translations.Mark("Signalised roundabout"),
            _ => Translations.Mark("Compact roundabout"),
        };

        /// <summary>Parses "compact", "single", "single-lane", "two", "two-lane", "turbo", "signals", "signalised" (and 1 to 5).</summary>
        public static bool TryParse(string text, out RoundaboutSize size)
        {
            switch ((text ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "compact": case "small": case "1": size = RoundaboutSize.Compact; return true;
                case "single": case "single-lane": case "normal": case "2": size = RoundaboutSize.SingleLane; return true;
                case "two": case "two-lane": case "double": case "large": case "spiral": case "3": size = RoundaboutSize.TwoLane; return true;
                case "turbo": case "4": size = RoundaboutSize.Turbo; return true;
                case "signals": case "signalised": case "signalized": case "lights": case "5": size = RoundaboutSize.Signalised; return true;
                default: size = RoundaboutSize.Compact; return false;
            }
        }

        /// <summary>Whether a segment with this cross-section is part of a roundabout's ring.</summary>
        public static bool IsRing(CrossSection section) =>
            section != null && section.Id != null && section.Id.StartsWith(PresetPrefix, System.StringComparison.Ordinal);

        /// <summary>
        /// Traffic goes round anticlockwise seen from above where it drives on the
        /// right, clockwise where it drives on the left; either way the kerb-side
        /// (outside) is on the driver's near side.
        /// </summary>
        public static bool Anticlockwise(TrafficSide side) => side == TrafficSide.Right;

        /// <summary>
        /// The ring's cross-section, laid out for the traffic side: apron by the island,
        /// the ring lanes, the footway outside. Utility lines of the roads that join are
        /// carried round under the footway so the networks stay connected.
        /// </summary>
        public static CrossSection RingSection(RoundaboutSize size, TrafficSide side, RoadClass roadClass, IEnumerable<UndergroundModule> armModules = null)
        {
            RoundaboutSpec spec = Spec(size);
            var lanes = new List<LaneSpec>();
            if (spec.ApronWidth > 0f)
            {
                lanes.Add(new LaneSpec(LaneType.Buffer, LaneDirection.Both, spec.ApronWidth, Surface.Setts));
            }

            for (int i = 0; i < spec.RingLanes; i++)
            {
                if (i > 0 && spec.DividerWidth > 0f)
                {
                    // A turbo roundabout's lane divider: a low kerb, mountable by long vehicles.
                    lanes.Add(new LaneSpec(LaneType.Buffer, LaneDirection.Both, spec.DividerWidth, Surface.Concrete));
                }

                lanes.Add(new LaneSpec(LaneType.Driving, LaneDirection.Forward, spec.LaneWidth));
            }

            lanes.Add(new LaneSpec(LaneType.Sidewalk, LaneDirection.Both, spec.SidewalkWidth));

            // Right-hand traffic: anticlockwise, so the island is on the left of travel (the start of the list).
            var section = new CrossSection(PresetId(size), Name(size), roadClass, spec.SpeedLimit, lanes);
            float outside = section.HalfWidth - spec.SidewalkWidth * 0.5f;
            if (armModules != null)
            {
                // One line per kind, the largest rating of the roads that join, side by side under the footway.
                var byKind = new SortedDictionary<UtilityKind, UndergroundModule>();
                foreach (UndergroundModule m in armModules)
                {
                    if (!byKind.TryGetValue(m.Kind, out UndergroundModule have) || m.Rating > have.Rating)
                    {
                        byKind[m.Kind] = m;
                    }
                }

                int n = 0;
                foreach (UndergroundModule m in byKind.Values)
                {
                    float offset = math.min(outside - 0.6f + 0.4f * n, section.HalfWidth - 0.1f);
                    section.Modules.Add(new UndergroundModule(m.Kind, m.Rating, m.Kind == UtilityKind.Sewage ? 0f : offset,
                        UndergroundModuleDefaults.Depth(m.Kind)));
                    n++;
                }
            }

            return side == TrafficSide.Right ? section : section.Mirrored();
        }

        /// <summary>A point on a circle round <paramref name="centre"/> at an angle measured from +X towards +Z.</summary>
        public static float3 OnCircle(float3 centre, float radius, float angle) =>
            new float3(centre.x + radius * math.cos(angle), centre.y, centre.z + radius * math.sin(angle));

        /// <summary>Angle of a point round a centre, from +X towards +Z, in [0, 2π).</summary>
        public static float AngleOf(float3 centre, float3 p)
        {
            float a = math.atan2(p.z - centre.z, p.x - centre.x);
            return a < 0f ? a + 2f * math.PI : a;
        }

        /// <summary>
        /// A circular arc as a cubic Bezier, from angle <paramref name="from"/> to
        /// <paramref name="to"/> (radians, anticlockwise when to &gt; from). Exact to
        /// 0.03 % of the radius for arcs up to a quarter turn.
        /// </summary>
        public static Bezier3 Arc(float3 centre, float radius, float from, float to)
        {
            float sweep = to - from;
            float k = 4f / 3f * math.tan(sweep * 0.25f) * radius;
            float3 a = OnCircle(centre, radius, from);
            float3 d = OnCircle(centre, radius, to);
            float3 ta = new float3(-math.sin(from), 0f, math.cos(from));
            float3 td = new float3(-math.sin(to), 0f, math.cos(to));
            return new Bezier3(a, a + ta * k, d - td * k, d);
        }

        /// <summary>
        /// Angles of the ring's nodes, in travel order starting at the first arm: every
        /// arm's angle, plus bend nodes so no ring segment spans more than a quarter turn.
        /// The ring closes from the last back to the first; <see cref="Sweep"/> gives
        /// the signed angle from one node to the next.
        /// </summary>
        public static List<float> RingNodeAngles(IReadOnlyList<float> armAngles, bool anticlockwise)
        {
            var sorted = new List<float>(armAngles);
            sorted.Sort();
            if (!anticlockwise)
            {
                sorted.Reverse();
            }

            if (sorted.Count == 0)
            {
                sorted.Add(0f);
            }

            float dir = anticlockwise ? 1f : -1f;
            var result = new List<float>();
            for (int i = 0; i < sorted.Count; i++)
            {
                float a = sorted[i];
                float b = i + 1 < sorted.Count ? sorted[i + 1] : sorted[0];
                float sweep = (b - a) * dir;
                if (sweep <= 1e-4f)
                {
                    sweep += 2f * math.PI;
                }

                int pieces = math.max(1, (int)math.ceil(sweep / MaxArcRadians - 1e-3f));
                for (int p = 0; p < pieces; p++)
                {
                    result.Add(a + dir * sweep * p / pieces);
                }
            }

            return result;
        }

        /// <summary>Signed angle from one ring node to the next in the travel direction, never zero (a lone node goes all the way round).</summary>
        public static float Sweep(float from, float to, bool anticlockwise)
        {
            float dir = anticlockwise ? 1f : -1f;
            float s = ((to - from) * dir) % (2f * math.PI);
            if (s <= 1e-4f)
            {
                s += 2f * math.PI;
            }

            return s * dir;
        }
    }
}
