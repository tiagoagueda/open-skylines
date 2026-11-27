using System;
using System.Collections.Generic;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// The size of a tunnel's bore(s), worked out from what runs inside: the
    /// carriageway or tracks, their clearance, walkways, equipment and, for
    /// fast trains, the air they push. Metres; heights are above the road
    /// surface or the top of the rails.
    /// </summary>
    public struct TunnelSection
    {
        public TunnelShape Shape;

        /// <summary>Number of bores side by side (1 or 2).</summary>
        public int Bores;

        /// <summary>Inside width and height of one bore (both the inner diameter for a round bore).</summary>
        public float InnerWidth;
        public float InnerHeight;

        /// <summary>Lining or wall thickness.</summary>
        public float Lining;

        /// <summary>Outside width and height of one bore (the diameter dug, for a round bore).</summary>
        public float OuterWidth;
        public float OuterHeight;

        /// <summary>Height of a bore's centre above the road surface or the rails.</summary>
        public float CentreAbove;

        /// <summary>Distance between the centres of twin bores (0 for one bore).</summary>
        public float BoreSpacing;

        /// <summary>Free area of one bore above the road or rails, m².</summary>
        public float FreeArea;

        /// <summary>Lanes or tracks in each bore.</summary>
        public int PerBore;

        /// <summary>Width of everything dug, side to side.</summary>
        public float TotalWidth => Bores <= 1 ? OuterWidth : BoreSpacing * (Bores - 1) + OuterWidth;

        /// <summary>Lateral offset of each bore's centre from the road's centre line.</summary>
        public float BoreOffset(int bore) => Bores <= 1 ? 0f : (bore - (Bores - 1) * 0.5f) * BoreSpacing;

        /// <summary>The bore diameter a boring machine cuts (outer width of a round bore), 0 for other shapes.</summary>
        public float BoreDiameter => Shape == TunnelShape.Circular ? OuterWidth : 0f;
    }

    /// <summary>What runs in a road tunnel.</summary>
    public struct RoadTunnelNeeds
    {
        /// <summary>Lanes in total, and how many run each way (equal to <see cref="Lanes"/> on a one-way road).</summary>
        public int Lanes;
        public bool OneWay;
        public float LaneWidth;

        /// <summary>Clear height over the carriageway.</summary>
        public float Clearance;

        /// <summary>Jet fans hang in the crown.</summary>
        public bool JetFans;

        public int LanesEachWay => OneWay ? Lanes : Math.Max(1, (Lanes + 1) / 2);
    }

    /// <summary>
    /// Sizes of road and rail tunnel bores. A round bore is the smallest circle
    /// around the traffic envelope, the walkways and the deck, lined with
    /// segments; boxes and horseshoes are the envelope with walls. Figures land
    /// where real ones do: a two-lane road bore near 10-11 m inside, a metro
    /// single track near 5.5-6 m, a double-track main line near 9-10 m, a
    /// 300 km/h single track near 8.5-9 m.
    /// </summary>
    public static class TunnelProfiles
    {
        /// <summary>Segment lining of a round bore: this share of the inner diameter, and the grouted gap behind it.</summary>
        public const float LiningShare = 0.04f;
        public const float MinLining = 0.25f;
        public const float AnnulusGap = 0.15f;

        /// <summary>Walls, roof and floor of a box or horseshoe.</summary>
        public const float BoxWall = 1.0f;
        public const float HorseshoeLining = 0.4f;

        /// <summary>Central gallery between the cells of an immersed tube or a twin box (escape and services).</summary>
        public const float BoxGallery = 1.5f;
        public const float BoxInnerWall = 0.6f;

        /// <summary>
        /// Overhead wires in a road tunnel (issue #34), metres above the road:
        /// trolleybus wires and tram contact wire hang lower than in the street
        /// (5.8 and 6 m there), as in underpasses, and the hangers, insulators
        /// and fixings to the roof take <see cref="WireSuspension"/> above them.
        /// </summary>
        public const float TrolleyWireInTunnel = 4.7f, TramWireInTunnel = 4.5f, WireSuspension = 0.4f;

        /// <summary>
        /// Clear height a road tunnel needs over the carriageway for its wires:
        /// the road's own <paramref name="clearance"/>, or the wire's height and
        /// its suspension when that is more.
        /// </summary>
        public static float WiredClearance(float clearance, bool trolleybus, bool tram)
        {
            float wire = Math.Max(trolleybus ? TrolleyWireInTunnel : 0f, tram ? TramWireInTunnel : 0f);
            return wire > 0f ? Math.Max(clearance, wire + WireSuspension) : clearance;
        }

        /// <summary>Kinematic envelope width of a train for a gauge: about the gauge plus 1.7 m (3.15 m for standard gauge).</summary>
        public static float TrainWidth(int gaugeMm) => (gaugeMm > 0 ? gaugeMm : RailRules.StandardGaugeMm) / 1000f + 1.715f;

        /// <summary>Whether a road gets twin bores when the layout is left to the game.</summary>
        public static bool RoadTwinBores(RoadTunnelNeeds road, float length, TunnelRules rules)
        {
            rules ??= TunnelRules.Current;
            if (road.OneWay)
            {
                return false;
            }

            return road.LanesEachWay > rules.SingleBoreMaxLanesEachWay || length > rules.SingleBoreTwoWayMaxLength;
        }

        /// <summary>The bores of a road tunnel dug with a method's shape.</summary>
        public static TunnelSection Road(RoadTunnelNeeds road, TunnelShape shape, TunnelLayout layout, float length, DigClass ground, TunnelRules rules = null)
        {
            rules ??= TunnelRules.Current;
            bool twin = layout == TunnelLayout.TwinBore || (layout == TunnelLayout.Auto && RoadTwinBores(road, length, rules));
            if (road.OneWay || road.Lanes < 2)
            {
                twin = false;
            }

            int perBore = twin ? road.LanesEachWay : Math.Max(1, road.Lanes);
            float lane = road.LaneWidth > 0f ? road.LaneWidth : 3.5f;
            float carriageway = perBore * lane + 2f * rules.RoadEdgeStrip;
            float height = road.Clearance + rules.EquipmentSpace + (road.JetFans ? rules.JetFanSpace : 0f);
            float half = carriageway * 0.5f;
            float walk = half + rules.WalkwayWidth;
            var points = new List<(float x, float y)>
            {
                (half, height),
                (half, -rules.RoadDeck),
                (walk, rules.WalkwayHeadroom + 0.2f),
                (walk, -rules.RoadDeck),
            };

            TunnelSection s = Build(shape, points, 0f, rules);
            s.PerBore = perBore;
            return Twin(s, twin ? 2 : 1, ground, rules);
        }

        /// <summary>
        /// The bores of a rail tunnel for a kind of line, its tracks (1 or 2),
        /// electrification and gauge, dug with a method's shape. Twin bores
        /// carry one track each.
        /// </summary>
        public static TunnelSection Rail(RailKind kind, int tracks, Electrification electrification, int gaugeMm, TunnelShape shape, TunnelLayout layout,
            float length, DigClass ground, RailRules railRules = null, TunnelRules rules = null)
        {
            rules ??= TunnelRules.Current;
            railRules ??= RailRules.Current;
            RailKindRules k = railRules.Kind(kind);
            tracks = Math.Max(1, Math.Min(2, tracks));
            bool twin = tracks == 2 && (layout == TunnelLayout.TwinBore || (layout == TunnelLayout.Auto && length > rules.RailTwinBoreFrom));
            int perBore = twin ? 1 : tracks;

            float width = TrainWidth(gaugeMm > 0 ? gaugeMm : k.GaugeMm);
            float height = electrification == Electrification.Overhead
                ? Math.Max(k.Clearance, k.OverheadClearance - rules.OverheadReductionInTunnel)
                : k.Clearance;
            float spacing = perBore == 2 ? k.TrackSpacing : 0f;
            float half = spacing * 0.5f + width * 0.5f;
            float shoulder = half;
            float walk = half + 0.3f + rules.WalkwayWidth;   // walkway clear of the envelope
            var points = new List<(float x, float y)>
            {
                (spacing * 0.5f + width * 0.3f, height),   // pantograph or roof, narrower at the top
                (shoulder, height * 0.65f),
                (shoulder, -rules.RailTrackBed),
                (walk, rules.WalkwayHeadroom),
                (walk, 0f),
            };

            float area = rules.FreeAreaFor(k.DesignSpeed * 3.6f, perBore);
            TunnelSection s = Build(shape, points, area, rules);
            s.PerBore = perBore;
            return Twin(s, twin ? 2 : 1, ground, rules);
        }

        /// <summary>
        /// The bores of a railway's tunnel: its kind, tracks, electrification
        /// and gauge (the wider one of dual-gauge track), dug with a method's
        /// shape. Bores hold one or two tracks; wider railways are sized as
        /// two.
        /// </summary>
        public static TunnelSection Rail(RailCrossSection rail, TunnelShape shape, TunnelLayout layout, float length, DigClass ground,
            RailRules railRules = null, TunnelRules rules = null) =>
            Rail(rail.Kind, rail.TrackCount, rail.Electrification, Math.Max(rail.GaugeMm, rail.SecondGaugeMm), shape, layout, length, ground, railRules, rules);

        static TunnelSection Twin(TunnelSection s, int bores, DigClass ground, TunnelRules rules)
        {
            s.Bores = bores;
            if (bores > 1)
            {
                s.BoreSpacing = s.Shape == TunnelShape.Box
                    ? s.OuterWidth - s.Lining + BoxGallery + BoxInnerWall   // cells side by side, sharing walls around the gallery
                    : s.OuterWidth * (1f + rules.PillarFor(ground));
            }

            return s;
        }

        /// <summary>Sizes one bore of a shape around symmetric points (x ≥ 0 half-widths, y above the running surface), with a least free area for a round bore.</summary>
        static TunnelSection Build(TunnelShape shape, List<(float x, float y)> points, float freeArea, TunnelRules rules)
        {
            var s = new TunnelSection { Shape = shape, Bores = 1 };
            float maxX = 0f, maxY = float.NegativeInfinity, minY = float.PositiveInfinity;
            foreach ((float x, float y) in points)
            {
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
                minY = Math.Min(minY, y);
            }

            switch (shape)
            {
                case TunnelShape.Circular:
                {
                    (float c, float r) = SmallestCircle(points);
                    r = GrowForArea(c, r, freeArea);
                    float inner = Round(2f * r);
                    r = inner * 0.5f;
                    s.InnerWidth = s.InnerHeight = inner;
                    s.Lining = Math.Max(MinLining, Round(LiningShare * inner)) + AnnulusGap;
                    s.OuterWidth = s.OuterHeight = inner + 2f * s.Lining;
                    s.CentreAbove = c;
                    s.FreeArea = AreaAbove(c, r);
                    break;
                }

                case TunnelShape.Horseshoe:
                {
                    // Vertical walls to the springing, a half-circle roof; the floor at the deck's bottom.
                    float halfWidth = maxX;
                    float wallTop = 0f;
                    foreach ((float x, float y) in points)
                    {
                        // The arch (radius halfWidth from the springing) must clear every point.
                        float rise = (float)Math.Sqrt(Math.Max(0f, halfWidth * halfWidth - x * x));
                        wallTop = Math.Max(wallTop, y - rise);
                    }

                    float innerHeight = wallTop + halfWidth - minY;
                    float areaAbove = 2f * halfWidth * Math.Max(0f, wallTop) + (float)(Math.PI * halfWidth * halfWidth * 0.5);
                    if (freeArea > areaAbove && halfWidth > 0f)
                    {
                        float extra = (freeArea - areaAbove) / (2f * halfWidth);
                        innerHeight += extra;
                        areaAbove = freeArea;
                    }

                    s.InnerWidth = Round(2f * halfWidth);
                    s.InnerHeight = Round(innerHeight);
                    s.Lining = HorseshoeLining;
                    s.OuterWidth = s.InnerWidth + 2f * s.Lining;
                    s.OuterHeight = s.InnerHeight + 2f * s.Lining;
                    s.CentreAbove = minY + s.InnerHeight * 0.5f;
                    s.FreeArea = areaAbove;
                    break;
                }

                default:
                {
                    float top = maxY;
                    if (freeArea > 0f && maxX > 0f)
                    {
                        top = Math.Max(top, freeArea / (2f * maxX));
                    }

                    s.InnerWidth = Round(2f * maxX);
                    s.InnerHeight = Round(top - minY);
                    s.Lining = BoxWall;
                    s.OuterWidth = s.InnerWidth + 2f * BoxWall;
                    s.OuterHeight = s.InnerHeight + 2f * BoxWall;
                    s.CentreAbove = minY + s.InnerHeight * 0.5f;
                    s.FreeArea = s.InnerWidth * top;
                    break;
                }
            }

            return s;
        }

        /// <summary>Rounds a size up to the next 5 cm, as a designer would.</summary>
        static float Round(float metres) => (float)Math.Ceiling(metres * 20f - 1e-3f) / 20f;

        /// <summary>The smallest circle centred on the vertical axis holding every point and its mirror: (centre height, radius).</summary>
        public static (float centre, float radius) SmallestCircle(IReadOnlyList<(float x, float y)> points)
        {
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            foreach ((float _, float y) in points)
            {
                lo = Math.Min(lo, y);
                hi = Math.Max(hi, y);
            }

            float Radius(float c)
            {
                float r = 0f;
                foreach ((float x, float y) in points)
                {
                    r = Math.Max(r, x * x + (y - c) * (y - c));
                }

                return (float)Math.Sqrt(r);
            }

            // The radius is convex in the centre height: a fixed number of
            // golden-section steps, so every machine lands on the same answer.
            for (int i = 0; i < 80; i++)
            {
                float a = lo + (hi - lo) * 0.382f, b = lo + (hi - lo) * 0.618f;
                if (Radius(a) <= Radius(b)) hi = b;
                else lo = a;
            }

            float centre = (lo + hi) * 0.5f;
            return (centre, Radius(centre));
        }

        /// <summary>Area of a circle of radius r centred c above a level line, above that line.</summary>
        public static float AreaAbove(float c, float r)
        {
            float d = Math.Max(-r, Math.Min(r, c));
            // Segment below the line (the chord is d below the centre).
            double below = r * r * Math.Acos(d / r) - d * Math.Sqrt(Math.Max(0.0, r * (double)r - d * d));
            return (float)(Math.PI * r * r - below);
        }

        /// <summary>Grows a circle about its centre until the area above the running surface reaches <paramref name="area"/>.</summary>
        static float GrowForArea(float c, float r, float area)
        {
            if (area <= 0f || AreaAbove(c, r) >= area)
            {
                return r;
            }

            float lo = r, hi = r * 3f + 10f;
            for (int i = 0; i < 60; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (AreaAbove(c, mid) >= area) hi = mid;
                else lo = mid;
            }

            return hi;
        }

        /// <summary>The shape a dig method gives.</summary>
        public static TunnelShape ShapeOf(DigMethod method) => method switch
        {
            DigMethod.TunnelBoring => TunnelShape.Circular,
            DigMethod.DrillAndBlast => TunnelShape.Horseshoe,
            _ => TunnelShape.Box,
        };
    }
}
