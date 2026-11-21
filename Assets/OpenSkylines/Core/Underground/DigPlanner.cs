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

        /// <summary>Extra price below the water table (dewatering, sealing, grouting), basis points of the dry price, per method.</summary>
        public int[] BelowWaterTablePremiumBp = { 3_000, 1_000, 4_000 };

        /// <summary>Speed below the water table, basis points of the dry speed, per method.</summary>
        public int[] BelowWaterTableSpeedBp = { 8_000, 9_500, 7_000 };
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

        /// <summary>Metres of route whose floor is below the water table.</summary>
        public float LengthBelowWaterTable;

        /// <summary>Least and most cover above the works' top along the route, metres.</summary>
        public float MinCover;
        public float MaxCover;

        /// <summary>Deepest floor below the surface along the route, metres.</summary>
        public float MaxDepth;

        public DigEstimate[] Estimates = new DigEstimate[3];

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

        public static DigPlan Plan(IReadOnlyList<Vector3> route, float width, float height, IGroundModel ground,
            Func<float, float, float> surface, DigRates rates = null)
        {
            rates ??= DigRates.Current;
            ground ??= GroundModel.Current;
            var plan = new DigPlan { MinCover = float.PositiveInfinity, MaxCover = float.NegativeInfinity };
            for (int m = 0; m < 3; m++)
            {
                plan.Estimates[m] = new DigEstimate { Method = (DigMethod)m, Feasible = true };
            }

            if (route == null || route.Count < 2)
            {
                for (int m = 0; m < 3; m++) Fail(ref plan.Estimates[m], Translations.Mark("No route."));
                plan.MinCover = plan.MaxCover = 0f;
                return plan;
            }

            float diameter = Math.Max(width, height);
            float boreArea = (float)(Math.PI * diameter * diameter * 0.25);
            float boxWidth = width + 2f * rates.CutAndCoverWallThickness;

            // Running totals per method, kept as doubles of cents and days.
            var cost = new double[3];
            var days = new double[3];
            var volume = new double[3];
            float minDiameterCover = float.PositiveInfinity;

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
                    float crown = top - (p.Y + height * 0.5f);     // cover above the works
                    float floor = top - (p.Y - height * 0.5f);     // depth of the floor below the surface
                    float mid = Math.Max(0f, top - p.Y);
                    var cls = ground.DigClassAt(p.X, p.Z, mid);
                    bool wet = floor > ground.WaterTableDepth(p.X, p.Z);
                    int c = (int)cls;

                    plan.Length += piece;
                    plan.LengthIn[c] += piece;
                    if (wet) plan.LengthBelowWaterTable += piece;
                    plan.MinCover = Math.Min(plan.MinCover, crown);
                    plan.MaxCover = Math.Max(plan.MaxCover, crown);
                    plan.MaxDepth = Math.Max(plan.MaxDepth, floor);
                    minDiameterCover = Math.Min(minDiameterCover, crown / Math.Max(0.1f, diameter));

                    // Cut and cover: dig from the surface to the floor.
                    {
                        float depth = Math.Max(0f, floor);
                        double v = boxWidth * depth * piece;
                        double price = v * rates.CutAndCoverExcavationPerCubicMetreCents[c]
                            + boxWidth * piece * rates.CutAndCoverSlabPerSquareMetreCents
                            + 2.0 * depth * piece * rates.CutAndCoverWallPerSquareMetreCents;
                        Add(0, price, piece / rates.CutAndCoverMetresPerDay[c], v, wet);
                    }

                    // Tunnel boring machine.
                    {
                        double v = boreArea * piece;
                        Add(1, v * rates.TunnelBoringPerCubicMetreCents[c], piece / rates.TunnelBoringMetresPerDay[c], v, wet);
                    }

                    // Drill and blast.
                    {
                        double v = width * height * piece;
                        float speed = rates.DrillAndBlastMetresPerDay[c];
                        Add(2, v * rates.DrillAndBlastPerCubicMetreCents[c], speed > 0f ? piece / speed : 0.0, v, wet);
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
            if (plan.MaxDepth > rates.CutAndCoverMaxDepth)
            {
                Fail(ref plan.Estimates[0], Translations.Mark("Too deep to dig from the surface."));
            }

            if (minDiameterCover < rates.TunnelBoringMinCoverDiameters)
            {
                Fail(ref plan.Estimates[1], Translations.Mark("Too little ground above for a boring machine."));
            }

            if (plan.LengthIn[(int)DigClass.Soil] > 0f)
            {
                Fail(ref plan.Estimates[2], Translations.Mark("Blasting needs rock all the way; this route runs through soil."));
            }
            else if (minDiameterCover < rates.DrillAndBlastMinCoverDiameters)
            {
                Fail(ref plan.Estimates[2], Translations.Mark("Too little rock above to blast safely."));
            }

            if (plan.MinCover < 0f)
            {
                for (int m = 0; m < 3; m++)
                {
                    Fail(ref plan.Estimates[m], Translations.Mark("Part of the route is above the ground."));
                }
            }

            cost[1] += rates.TunnelBoringSetupCents;
            days[1] += rates.TunnelBoringSetupDays;
            cost[2] += rates.DrillAndBlastSetupCents;
            days[2] += rates.DrillAndBlastSetupDays;

            for (int m = 0; m < 3; m++)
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

            for (int m = 0; m < 3; m++)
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
            _ => Translations.Mark("Drill and blast"),
        };
    }
}
