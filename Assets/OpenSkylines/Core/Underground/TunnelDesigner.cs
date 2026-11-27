using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>What digging and equipping one tunnel comes to.</summary>
    public struct TunnelDesign
    {
        /// <summary>How each method would dig it (by <see cref="DigMethod"/>).</summary>
        public DigPlan Dig;

        /// <summary>The method used: the one asked for, or the recommended one (null when none can).</summary>
        public DigMethod? Method;

        /// <summary>The bores for <see cref="Method"/> (or the boring machine's when none).</summary>
        public TunnelSection Section;

        public TunnelEquipment Equipment;

        /// <summary>Digging plus equipment, cents.</summary>
        public long CostCents;

        /// <summary>Days of works: digging, then a quarter of that again (at least 60 days) for the fit-out (<see cref="TunnelConstruction"/>).</summary>
        public int Days;

        /// <summary>Why it cannot be built, in English (translated when shown), or null.</summary>
        public string Problem;
    }

    /// <summary>
    /// Designs a tunnel along a route: sizes its bores for each dig method,
    /// prices the digging (<see cref="DigPlanner"/>), picks the method, and
    /// equips it (<see cref="TunnelSafety"/>). Roads and railways share it.
    /// </summary>
    public static class TunnelDesigner
    {
        /// <summary>The section each method would build, indexed by <see cref="DigMethod"/>.</summary>
        public delegate TunnelSection SectionFor(TunnelShape shape, DigClass ground);

        /// <summary>The dig shapes of the sections, indexed by <see cref="DigMethod"/>.</summary>
        public static DigShape[] Shapes(TunnelSection[] sections)
        {
            var shapes = new DigShape[DigRates.Methods];
            for (int m = 0; m < shapes.Length; m++)
            {
                TunnelSection s = sections[m];
                shapes[m] = s.Shape == TunnelShape.Box
                    ? new DigShape(s.TotalWidth, s.OuterHeight, 1, s.CentreAbove)   // one box with a cell per bore
                    : new DigShape(s.OuterWidth, s.OuterHeight, s.Bores, s.CentreAbove);
            }

            return shapes;
        }

        /// <summary>
        /// Designs a tunnel. <paramref name="route"/> runs along the road
        /// surface or the rails (absolute heights); <paramref name="surface"/>
        /// is the ground (the bed under water) and <paramref name="water"/> the
        /// open water's surface (NaN where dry, or null).
        /// </summary>
        public static TunnelDesign Design(IReadOnlyList<Vector3> route, SectionFor sections, DigMethod? method, bool rail, bool twoWayBore,
            bool hardShoulder, IGroundModel ground, Func<float, float, float> surface, Func<float, float, float> water,
            DigRates rates = null, TunnelRules rules = null)
        {
            rules ??= TunnelRules.Current;
            ground ??= GroundModel.Current;
            var design = new TunnelDesign();

            // The ground most of it runs through decides the pillar between twin bores.
            DigClass main = MainGround(route, ground, surface);
            var all = new TunnelSection[DigRates.Methods];
            for (int m = 0; m < all.Length; m++)
            {
                all[m] = sections(TunnelProfiles.ShapeOf((DigMethod)m), main);
            }

            design.Dig = DigPlanner.Plan(route, Shapes(all), ground, surface, water, rates, rules);
            design.Method = method ?? design.Dig.Recommended;
            design.Section = all[(int)(design.Method ?? DigMethod.TunnelBoring)];

            // Length, depth and grade, as the equipment rules read them.
            var brief = new TunnelBrief
            {
                Length = design.Dig.Length,
                UnderWater = design.Dig.LengthUnderWater,
                Section = design.Section,
                Rail = rail,
                TwoWayBore = twoWayBore && design.Section.Bores < 2,
                HardShoulder = hardShoulder,
                Grade = SteepestGrade(route),
            };
            Depths(route, surface, water, out brief.MeanDepth, out brief.MaxDepth);
            design.Equipment = TunnelSafety.Equip(brief, rules);

            if (design.Method == null)
            {
                design.Problem = Translations.Mark("No dig method can build this tunnel here.");
                return design;
            }

            DigEstimate e = design.Dig.Estimate(design.Method.Value);
            design.CostCents = e.CostCents + design.Equipment.CostCents;
            design.Days = TunnelConstruction.TotalDays(e.Days);
            design.Problem = !e.Feasible ? e.Reason : design.Equipment.Problem;
            return design;
        }

        static DigClass MainGround(IReadOnlyList<Vector3> route, IGroundModel ground, Func<float, float, float> surface)
        {
            var count = new int[3];
            foreach (Vector3 p in route)
            {
                float top = surface != null ? surface(p.X, p.Z) : 0f;
                count[(int)ground.DigClassAt(p.X, p.Z, Math.Max(0f, top - p.Y))]++;
            }

            int best = 0;
            for (int i = 1; i < 3; i++) if (count[i] > count[best]) best = i;
            return (DigClass)best;
        }

        public static float SteepestGrade(IReadOnlyList<Vector3> route)
        {
            float steepest = 0f;
            for (int i = 1; i < route.Count; i++)
            {
                float run = new Vector2(route[i].X - route[i - 1].X, route[i].Z - route[i - 1].Z).Length();
                if (run > 1e-3f)
                {
                    steepest = Math.Max(steepest, Math.Abs(route[i].Y - route[i - 1].Y) / run);
                }
            }

            return steepest;
        }

        /// <summary>Mean and greatest depth of the route below the surface where it is not under open water.</summary>
        static void Depths(IReadOnlyList<Vector3> route, Func<float, float, float> surface, Func<float, float, float> water, out float mean, out float max)
        {
            mean = max = 0f;
            int n = 0;
            foreach (Vector3 p in route)
            {
                float top = surface != null ? surface(p.X, p.Z) : 0f;
                float w = water != null ? water(p.X, p.Z) : float.NaN;
                if (!float.IsNaN(w) && w - top > 0.5f)
                {
                    continue;
                }

                float d = Math.Max(0f, top - p.Y);
                mean += d;
                max = Math.Max(max, d);
                n++;
            }

            mean = n > 0 ? mean / n : 0f;
        }
    }
}
