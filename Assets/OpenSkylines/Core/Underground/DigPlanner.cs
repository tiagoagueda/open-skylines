using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>How underground works are dug.</summary>
    public enum DigMethod : byte
    {
        /// <summary>Dig a trench from the surface, build the box, cover it again. Cheap when shallow, but closes the surface above while it lasts.</summary>
        CutAndCover,

        /// <summary>A tunnel boring machine. Dear to bring in and set up, then fast in soil and soft rock; needs cover above it.</summary>
        TunnelBoring,

        /// <summary>Drill, blast, muck out, support, repeat. For rock only.</summary>
        DrillAndBlast,

        /// <summary>
        /// Concrete box elements cast in a dry dock, floated out and sunk into a
        /// trench dredged in a river or sea bed, then covered. Only under open
        /// water; its approaches on land are dug from the surface.
        /// </summary>
        ImmersedTube,
    }

    /// <summary>
    /// Prices and speeds of the dig methods, in euro cents and metres a day. The
    /// defaults follow European figures of the 2020s (a 10 m bored tunnel in
    /// soft ground near 70 000 € a metre before stations and fit-out); a
    /// ruleset may replace them.
    /// </summary>
    public sealed class DigRates
    {
        public static DigRates Default { get; } = new DigRates();

        /// <summary>How many dig methods there are.</summary>
        public const int Methods = 4;

        /// <summary>The rates in force. Never null.</summary>
        public static DigRates Current { get; set; } = Default;

        // Cut and cover.
        public float CutAndCoverMaxDepth = 25f;
        public long[] CutAndCoverExcavationPerCubicMetreCents = { 6_000, 12_000, 25_000 };     // soil, soft rock, hard rock
        public long CutAndCoverSlabPerSquareMetreCents = 300_000;                             // floor and roof slab, per m² of plan
        public long CutAndCoverWallPerSquareMetreCents = 150_000;                             // diaphragm walls, per m² of wall
        public float[] CutAndCoverMetresPerDay = { 3f, 1.5f, 0.75f };
        public float CutAndCoverWallThickness = 1f;

        // Tunnel boring machine.
        public long TunnelBoringSetupCents = 1_200_000_000;                                  // machine, launch and reception shafts
        public int TunnelBoringSetupDays = 120;
        public long[] TunnelBoringPerCubicMetreCents = { 90_000, 80_000, 150_000 };
        public float[] TunnelBoringMetresPerDay = { 12f, 15f, 6f };
        public float TunnelBoringMinCoverDiameters = 1f;

        // Drill and blast.
        public long DrillAndBlastSetupCents = 100_000_000;
        public int DrillAndBlastSetupDays = 20;
        public long[] DrillAndBlastPerCubicMetreCents = { 0, 70_000, 55_000 };               // no blasting in soil
        public float[] DrillAndBlastMetresPerDay = { 0f, 4f, 5f };
        public float DrillAndBlastMinCoverDiameters = 0.5f;

        // Immersed tube (Øresund, Fehmarnbelt and the Dutch river crossings: about 1 000 € per m³ of element envelope).
        public long ImmersedSetupCents = 6_000_000_000;                                     // casting basin, its dredged channel and the first elements
        public int ImmersedSetupDays = 300;
        public long ImmersedElementPerCubicMetreCents = 90_000;                             // per m³ of the element's outside envelope
        public long ImmersedDredgePerCubicMetreCents = 3_000;
        public long ImmersedArmourPerSquareMetreCents = 40_000;                             // backfill and rock armour over the trench
        public float ImmersedMetresPerDay = 6f;                                             // a 120 m element every three weeks
        public float ImmersedTrenchSlope = 3f;                                              // trench side slope, horizontal per vertical
        public float ImmersedBedding = 1f;                                                  // gravel bed under the elements
        public float ImmersedMaxTrenchDepth = 30f;                                          // floor of the elements below the bed

        /// <summary>Boring under open water: face pressure, slurry handling and the risk of the bed; basis points of the price.</summary>
        public int UnderWaterBoringPremiumBp = 2_500;

        /// <summary>Extra price below the water table (dewatering, sealing, grouting), basis points of the dry price, per method.</summary>
        public int[] BelowWaterTablePremiumBp = { 3_000, 1_000, 4_000, 0 };

        /// <summary>Speed below the water table, basis points of the dry speed, per method.</summary>
        public int[] BelowWaterTableSpeedBp = { 8_000, 9_500, 7_000, 10_000 };
    }

    /// <summary>
    /// The outside size of what one dig method builds: its width and height,
    /// how many such bores lie side by side, and how far its centre lies above
    /// the route given to the planner.
    /// </summary>
    public struct DigShape
    {
        public float Width;
        public float Height;
        public int Bores;
        public float Rise;

        public DigShape(float width, float height, int bores = 1, float rise = 0f)
        {
            Width = width;
            Height = height;
            Bores = Math.Max(1, bores);
            Rise = rise;
        }

        /// <summary>The same works for every method, one bore, centred on the route.</summary>
        public static DigShape[] Same(float width, float height)
        {
            var shapes = new DigShape[DigRates.Methods];
            for (int m = 0; m < shapes.Length; m++) shapes[m] = new DigShape(width, height);
            return shapes;
        }
    }

    /// <summary>What one dig method would mean for a route.</summary>
    public struct DigEstimate
    {
        public DigMethod Method;
        public bool Feasible;

        /// <summary>Why it cannot be used here, in English (translated when shown), or null.</summary>
        public string Reason;

        public long CostCents;
        public int Days;

        /// <summary>Surface closed while the works last, m² (cut and cover only).</summary>
        public float SurfaceClosedArea;

        /// <summary>Ground dug out, m³.</summary>
        public float ExcavatedVolume;
    }

    /// <summary>A route below ground and how each method would dig it.</summary>
    public sealed class DigPlan
    {
        public float Length;
        public float[] LengthIn = new float[3];

        /// <summary>Metres of route under open water (a river, lake or the sea), and the deepest water over it.</summary>
        public float LengthUnderWater;
        public float MaxWaterDepth;

        /// <summary>Least ground over the works' top where it runs under open water (NaN when it never does).</summary>
        public float MinCoverUnderWater = float.NaN;

        /// <summary>Metres of route whose floor is below the water table.</summary>
        public float LengthBelowWaterTable;

        /// <summary>Least and most cover above the works' top along the route, metres.</summary>
        public float MinCover;
        public float MaxCover;

        /// <summary>Deepest floor below the surface along the route, metres.</summary>
        public float MaxDepth;

        public DigEstimate[] Estimates = new DigEstimate[DigRates.Methods];

        /// <summary>The cheapest feasible method (the quicker one on a tie), or null when none can dig it.</summary>
        public DigMethod? Recommended;

        public DigEstimate Estimate(DigMethod m) => Estimates[(int)m];

        /// <summary>The method the player chose, or the recommended one when that is null.</summary>
        public DigEstimate Chosen(DigMethod? choice) =>
            choice.HasValue ? Estimates[(int)choice.Value] : Recommended.HasValue ? Estimates[(int)Recommended.Value] : default;

        /// <summary>The ground most of the route runs through.</summary>
        public DigClass MainGround
        {
            get
            {
                int best = 0;
                for (int i = 1; i < 3; i++) if (LengthIn[i] > LengthIn[best]) best = i;
                return (DigClass)best;
            }
        }
    }

    /// <summary>
    /// Prices a route below ground with each dig method, reading the ground from
    /// an <see cref="IGroundModel"/>, and recommends one. The route is the
    /// centre line of the works (absolute elevations), with the outside width
    /// and height of what is built.
    /// </summary>
    public static class DigPlanner
    {
        /// <summary>The route is read every this many metres.</summary>
        public const float SampleSpacing = 5f;

        /// <summary>
        /// A bored or blasted tunnel may have this share of its length with too
        /// little ground above (its approaches), dug from the surface as a box.
        /// </summary>
        public const float MaxShallowShare = 0.5f;

        public static DigPlan Plan(IReadOnlyList<Vector3> route, float width, float height, IGroundModel ground,
            Func<float, float, float> surface, DigRates rates = null) =>
            Plan(route, DigShape.Same(width, height), ground, surface, null, rates);

        /// <summary>
        /// As the shorter overload, with the size of the works for each method
        /// (<paramref name="shapes"/>, indexed by <see cref="DigMethod"/>: a box
        /// for cut and cover and immersed tubes, round bores for a boring
        /// machine, a horseshoe for blasting) and the height of open water over
        /// the ground from <paramref name="water"/> (NaN or at the ground where
        /// dry; null for a dry map). Under open water the ground height is the
        /// river or sea bed: nothing is dug from the surface there, a boring
        /// machine pays for the water's pressure, blasting needs
        /// <see cref="TunnelRules.SubseaRockCover"/> of rock, and an immersed
        /// tube becomes possible.
        /// </summary>
        public static DigPlan Plan(IReadOnlyList<Vector3> route, DigShape[] shapes, IGroundModel ground,
            Func<float, float, float> surface, Func<float, float, float> water, DigRates rates = null, TunnelRules tunnelRules = null)
        {
            rates ??= DigRates.Current;
            ground ??= GroundModel.Current;
            tunnelRules ??= TunnelRules.Current;
            const int M = DigRates.Methods;
            var plan = new DigPlan { MinCover = float.PositiveInfinity, MaxCover = float.NegativeInfinity };
            for (int m = 0; m < M; m++)
            {
                plan.Estimates[m] = new DigEstimate { Method = (DigMethod)m, Feasible = true };
            }

            if (route == null || route.Count < 2 || shapes == null || shapes.Length < M)
            {
                for (int m = 0; m < M; m++) Fail(ref plan.Estimates[m], Translations.Mark("No route."));
                plan.MinCover = plan.MaxCover = 0f;
                return plan;
            }

            DigShape box = shapes[0], bore = shapes[1], horseshoe = shapes[2], tube = shapes[3];
            float diameter = Math.Max(bore.Width, bore.Height);
            float boreArea = (float)(Math.PI * diameter * diameter * 0.25);
            float boxWidth = box.Width + 2f * rates.CutAndCoverWallThickness;
            float tubeWidth = tube.Width + 2f * rates.CutAndCoverWallThickness;
            float tallest = 0f;
            for (int m = 0; m < M; m++) tallest = Math.Max(tallest, shapes[m].Height);

            // Running totals per method, kept as doubles of cents and days.
            var cost = new double[M];
            var days = new double[M];
            var volume = new double[M];
            var minCrown = new float[M];
            var maxFloor = new float[M];
            for (int m = 0; m < M; m++) minCrown[m] = float.PositiveInfinity;
            float minRockCoverUnderWater = float.PositiveInfinity;
            float maxDryFloorTube = 0f, maxWetFloorTube = 0f, minWetCrownTube = float.PositiveInfinity;
            var shallow = new float[M];
            var shallowUnderWater = new bool[M];
            bool soilToBlast = false;

            for (int i = 0; i + 1 < route.Count; i++)
            {
                Vector3 a = route[i], b = route[i + 1];
                float length = new Vector2(b.X - a.X, b.Z - a.Z).Length();
                int n = Math.Max(1, (int)Math.Ceiling(length / SampleSpacing));
                float piece = length / n;
                for (int s = 0; s < n; s++)
                {
                    Vector3 p = Vector3.Lerp(a, b, (s + 0.5f) / n);
                    float top = surface != null ? surface(p.X, p.Z) : 0f;
                    float Crown(DigShape d) => top - (p.Y + d.Rise + d.Height * 0.5f);
                    float Floor(DigShape d) => top - (p.Y + d.Rise - d.Height * 0.5f);
                    float mid = Math.Max(0f, top - p.Y);
                    var cls = ground.DigClassAt(p.X, p.Z, mid);
                    float waterTop = water != null ? water(p.X, p.Z) : float.NaN;
                    float waterDepth = float.IsNaN(waterTop) ? 0f : waterTop - top;
                    bool underWater = waterDepth > 0.5f;
                    int c = (int)cls;

                    // The plan's own figures, for the tallest of the works.
                    float crownAll = top - (p.Y + tallest * 0.5f), floorAll = top - (p.Y - tallest * 0.5f);
                    for (int m = 0; m < M; m++)
                    {
                        crownAll = Math.Min(crownAll, Crown(shapes[m]));
                        floorAll = Math.Max(floorAll, Floor(shapes[m]));
                        minCrown[m] = Math.Min(minCrown[m], Crown(shapes[m]));
                        maxFloor[m] = Math.Max(maxFloor[m], Floor(shapes[m]));
                    }

                    bool wet = underWater || floorAll > ground.WaterTableDepth(p.X, p.Z);
                    plan.Length += piece;
                    plan.LengthIn[c] += piece;
                    if (wet) plan.LengthBelowWaterTable += piece;
                    plan.MinCover = Math.Min(plan.MinCover, crownAll);
                    plan.MaxCover = Math.Max(plan.MaxCover, crownAll);
                    plan.MaxDepth = Math.Max(plan.MaxDepth, floorAll);
                    if (underWater)
                    {
                        plan.LengthUnderWater += piece;
                        plan.MaxWaterDepth = Math.Max(plan.MaxWaterDepth, waterDepth);
                        plan.MinCoverUnderWater = float.IsNaN(plan.MinCoverUnderWater) ? crownAll : Math.Min(plan.MinCoverUnderWater, crownAll);
                        minRockCoverUnderWater = cls == DigClass.Soil ? float.NegativeInfinity : Math.Min(minRockCoverUnderWater, Crown(horseshoe));
                        maxWetFloorTube = Math.Max(maxWetFloorTube, Floor(tube));
                        minWetCrownTube = Math.Min(minWetCrownTube, Crown(tube));
                    }
                    else
                    {
                        maxDryFloorTube = Math.Max(maxDryFloorTube, Floor(tube));
                    }

                    // Cut and cover: dig from the surface to the floor. An immersed tube's approaches on land are dug the same way.
                    void CutAndCover(int m, float w, float floor)
                    {
                        float depth = Math.Max(0f, floor);
                        double v = w * depth * piece;
                        double price = v * rates.CutAndCoverExcavationPerCubicMetreCents[c]
                            + w * piece * rates.CutAndCoverSlabPerSquareMetreCents
                            + 2.0 * depth * piece * rates.CutAndCoverWallPerSquareMetreCents;
                        Add(m, price, piece / rates.CutAndCoverMetresPerDay[c], v, wet);
                    }

                    CutAndCover(0, boxWidth, Floor(box));
                    if (!underWater)
                    {
                        CutAndCover(3, tubeWidth, Floor(tube));
                    }

                    // Where there is too little ground over a machine or a blasted bore (the
                    // approaches to the portals), that stretch is dug from the surface as a box.
                    bool shallowBore = Crown(bore) < rates.TunnelBoringMinCoverDiameters * diameter;
                    bool shallowBlast = Crown(horseshoe) < rates.DrillAndBlastMinCoverDiameters * Math.Max(horseshoe.Width, horseshoe.Height);

                    // Tunnel boring machine, one per bore.
                    if (shallowBore)
                    {
                        shallow[1] += piece;
                        if (underWater) shallowUnderWater[1] = true;
                        CutAndCover(1, boxWidth, Floor(box));
                    }
                    else
                    {
                        double v = boreArea * piece * bore.Bores;
                        double price = v * rates.TunnelBoringPerCubicMetreCents[c];
                        if (underWater) price *= (10_000 + rates.UnderWaterBoringPremiumBp) / 10_000.0;
                        Add(1, price, piece / rates.TunnelBoringMetresPerDay[c], v, wet);
                    }

                    // Drill and blast, one face after the other.
                    if (shallowBlast)
                    {
                        shallow[2] += piece;
                        if (underWater) shallowUnderWater[2] = true;
                        CutAndCover(2, boxWidth, Floor(box));
                    }
                    else
                    {
                        if (cls == DigClass.Soil) soilToBlast = true;
                        double v = horseshoe.Width * horseshoe.Height * piece * horseshoe.Bores;
                        float speed = rates.DrillAndBlastMetresPerDay[c];
                        Add(2, v * rates.DrillAndBlastPerCubicMetreCents[c], speed > 0f ? piece * horseshoe.Bores / speed : 0.0, v, wet);
                    }

                    // Immersed tube under the water: dredge a trench to below the elements, sink them, cover them.
                    if (underWater)
                    {
                        float trenchDepth = Math.Max(0f, Floor(tube) + rates.ImmersedBedding);
                        double trench = (tubeWidth + rates.ImmersedTrenchSlope * trenchDepth) * trenchDepth * piece;
                        double element = tubeWidth * (tube.Height + 2f * rates.CutAndCoverWallThickness) * piece;
                        double price = trench * rates.ImmersedDredgePerCubicMetreCents
                            + element * rates.ImmersedElementPerCubicMetreCents
                            + (tubeWidth + 2f * rates.ImmersedTrenchSlope * Math.Max(0f, Crown(tube))) * piece * rates.ImmersedArmourPerSquareMetreCents;
                        Add(3, price, piece / rates.ImmersedMetresPerDay, trench, false);
                    }
                }
            }

            void Add(int m, double price, double d, double v, bool wet)
            {
                if (wet)
                {
                    price *= (10_000 + rates.BelowWaterTablePremiumBp[m]) / 10_000.0;
                    d *= 10_000.0 / rates.BelowWaterTableSpeedBp[m];
                }

                cost[m] += price;
                days[m] += d;
                volume[m] += v;
            }

            // Feasibility.
            if (plan.LengthUnderWater > 0f)
            {
                Fail(ref plan.Estimates[0], Translations.Mark("Cannot dig from the surface under open water."));
            }

            if (maxFloor[0] > rates.CutAndCoverMaxDepth)
            {
                Fail(ref plan.Estimates[0], Translations.Mark("Too deep to dig from the surface."));
            }

            // The approaches dug as boxes must be a short part of the route and on land, and not too deep to dig.
            if (shallow[1] > plan.Length * MaxShallowShare)
            {
                Fail(ref plan.Estimates[1], Translations.Mark("Too little ground above for a boring machine."));
            }
            else if (shallowUnderWater[1])
            {
                Fail(ref plan.Estimates[1], Translations.Mark("Too little ground under the water for a boring machine."));
            }

            if (soilToBlast)
            {
                Fail(ref plan.Estimates[2], Translations.Mark("Blasting needs rock all the way; this route runs through soil."));
            }
            else if (shallow[2] > plan.Length * MaxShallowShare || shallowUnderWater[2])
            {
                Fail(ref plan.Estimates[2], Translations.Mark("Too little rock above to blast safely."));
            }
            else if (plan.LengthUnderWater > 0f && minRockCoverUnderWater < tunnelRules.SubseaRockCover)
            {
                Fail(ref plan.Estimates[2], Translations.Mark("Too little rock between the tunnel and the water to blast safely."));
            }

            if (plan.LengthUnderWater <= 0f)
            {
                Fail(ref plan.Estimates[3], Translations.Mark("An immersed tube is sunk into open water; there is none on this route."));
            }
            else if (maxDryFloorTube > rates.CutAndCoverMaxDepth)
            {
                Fail(ref plan.Estimates[3], Translations.Mark("The approaches are too deep to dig from the surface."));
            }
            else if (minWetCrownTube < tunnelRules.ImmersedTubeCover - 0.05f)
            {
                Fail(ref plan.Estimates[3], Translations.Mark("An immersed tube needs to lie deeper, under a layer of backfill on the bed."));
            }
            else if (maxWetFloorTube > rates.ImmersedMaxTrenchDepth)
            {
                Fail(ref plan.Estimates[3], Translations.Mark("Too deep under the bed to dredge a trench for an immersed tube."));
            }

            if (plan.MinCover < 0f)
            {
                for (int m = 0; m < M; m++)
                {
                    Fail(ref plan.Estimates[m], Translations.Mark("Part of the route is above the ground."));
                }
            }

            // One machine per bore, driven at the same time.
            cost[1] += rates.TunnelBoringSetupCents * (double)bore.Bores;
            days[1] += rates.TunnelBoringSetupDays;
            cost[2] += rates.DrillAndBlastSetupCents;
            days[2] += rates.DrillAndBlastSetupDays;
            cost[3] += rates.ImmersedSetupCents;
            days[3] += rates.ImmersedSetupDays;

            for (int m = 0; m < M; m++)
            {
                ref DigEstimate e = ref plan.Estimates[m];
                e.CostCents = (long)Math.Round(cost[m]);
                e.Days = (int)Math.Ceiling(days[m] - 1e-3);
                e.ExcavatedVolume = (float)volume[m];
                if (m == 0)
                {
                    e.SurfaceClosedArea = boxWidth * plan.Length;
                }
            }

            for (int m = 0; m < M; m++)
            {
                DigEstimate e = plan.Estimates[m];
                if (!e.Feasible)
                {
                    continue;
                }

                if (plan.Recommended == null)
                {
                    plan.Recommended = (DigMethod)m;
                    continue;
                }

                DigEstimate best = plan.Estimates[(int)plan.Recommended.Value];
                if (e.CostCents < best.CostCents || (e.CostCents == best.CostCents && e.Days < best.Days))
                {
                    plan.Recommended = (DigMethod)m;
                }
            }

            if (float.IsPositiveInfinity(plan.MinCover))
            {
                plan.MinCover = plan.MaxCover = 0f;
            }

            return plan;
        }

        static void Fail(ref DigEstimate e, string reason)
        {
            if (e.Feasible)
            {
                e.Feasible = false;
                e.Reason = reason;
            }
        }

        /// <summary>Name of a method, in English (translated when shown).</summary>
        public static string Name(DigMethod m) => m switch
        {
            DigMethod.CutAndCover => Translations.Mark("Cut and cover"),
            DigMethod.TunnelBoring => Translations.Mark("Tunnel boring machine"),
            DigMethod.ImmersedTube => Translations.Mark("Immersed tube"),
            _ => Translations.Mark("Drill and blast"),
        };
    }
}
