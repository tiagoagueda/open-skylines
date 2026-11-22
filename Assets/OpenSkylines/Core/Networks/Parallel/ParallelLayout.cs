using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Networks.Parallel
{
    /// <summary>How much room a strand takes across, in true metres.</summary>
    public struct StrandFootprint
    {
        /// <summary>Full width across: a road's kerb to kerb plus sidewalks, a railway's cess to cess, a tree's trunk and pit.</summary>
        public double Width;

        /// <summary>
        /// The part of each edge a neighbour of the same kind may share: a
        /// railway's cess, which merges with the next track's into the space
        /// between them. 0 for roads and props.
        /// </summary>
        public double SharedEdge;

        /// <summary>Underground (cables, pipes): never in the way of what is on the surface.</summary>
        public bool Underground;

        /// <summary>A readable name for read-outs: the preset's or asset's name.</summary>
        public string Name;

        public StrandFootprint(double width, string name, double sharedEdge = 0.0, bool underground = false)
        {
            Width = width;
            Name = name;
            SharedEdge = sharedEdge;
            Underground = underground;
        }
    }

    /// <summary>
    /// What the parallel layout needs to know about presets, which live in
    /// code that uses Unity: the simulation supplies it.
    /// </summary>
    public interface IStrandCatalog
    {
        /// <summary>The strand's footprint; false with the reason when its preset is unknown or cannot be built (no rail network yet, say).</summary>
        bool TryFootprint(ParallelStrand strand, out StrandFootprint footprint, out string problem);
    }

    /// <summary>One strand of a plan: where it runs and what to build there.</summary>
    public sealed class StrandPlan
    {
        public int Index;
        public ParallelStrand Strand;
        public StrandFootprint Footprint;

        /// <summary>The strand's centre line, in its direction of build (reversed strands run end to start).</summary>
        public List<PlanarCubic> Path = new List<PlanarCubic>();

        /// <summary>Prop rows: where each prop stands and its heading, degrees clockwise from north.</summary>
        public List<(PlanarPoint point, double heading)> Props = new List<(PlanarPoint, double)>();

        /// <summary>Utilities: the pole or joint positions, straight spans between them.</summary>
        public List<PlanarPoint> Joints = new List<PlanarPoint>();

        /// <summary>
        /// How close to its own ends this strand may join existing networks of its
        /// kind, metres: the usual snap radius, less where a sibling strand is
        /// near, so neighbours laid together never join each other at the ends.
        /// </summary>
        public double SnapRadius;

        public double Length;

        /// <summary>Why this strand cannot be built; null when it can.</summary>
        public string Problem;

        /// <summary>Clear space to the next strand on the right, edge to edge, metres; null for the rightmost.</summary>
        public double? GapRight;

        public bool Ok => Problem == null;
    }

    /// <summary>
    /// Lays the strands of a template along a drawn path: exact parallels at
    /// each strand's offset, props at their spacing measured along the curve,
    /// straight spans for lines, and checks that strands do not overlap and
    /// that no offset is tighter than a bend. Pure and deterministic: the
    /// tool's preview and the simulation's command compute the same plan.
    /// </summary>
    public static class ParallelLayout
    {
        public const int MaxStrands = 16;

        /// <summary>Furthest a strand may be from the drawn path, metres.</summary>
        public const double MaxOffset = 200.0;

        /// <summary>The snap radius of the road tool (RoadSpec.SnapRadius).</summary>
        public const double DefaultSnapRadius = 8.0;

        /// <summary>Most props one strand plants in one go (PlaceAssetsCommand.MaxCopies).</summary>
        public const int MaxProps = 500;

        /// <summary>Default longest span of a line laid along a curve, metres, and how far a span may cut a bend.</summary>
        public const double DefaultSpan = 50.0;
        public const double SpanSagitta = 0.25;

        /// <summary>
        /// Plans every strand. <paramref name="leftTraffic"/> mirrors the template
        /// when it asks to be. Problems that concern two strands (overlap) are
        /// reported on the second; the whole plan can be built only when every
        /// strand is <see cref="StrandPlan.Ok"/>.
        /// </summary>
        public static List<StrandPlan> Plan(IReadOnlyList<PlanarCubic> guide, ParallelTemplate template, IStrandCatalog catalog,
            bool leftTraffic = false, double snapRadius = DefaultSnapRadius, double tolerance = ParallelOffset.DefaultTolerance)
        {
            List<ParallelStrand> strands = template.StrandsFor(leftTraffic);
            var plans = new List<StrandPlan>(strands.Count);
            (double minRight, double minLeft) = PlanarPath.MinRadius(guide);
            for (int i = 0; i < strands.Count; i++)
            {
                ParallelStrand s = strands[i];
                var plan = new StrandPlan { Index = i, Strand = s, SnapRadius = snapRadius };
                plans.Add(plan);
                if (!catalog.TryFootprint(s, out plan.Footprint, out string problem))
                {
                    plan.Problem = problem ?? $"unknown preset '{s.Preset}'";
                    continue;
                }

                if (Math.Abs(s.Offset) > MaxOffset)
                {
                    plan.Problem = FormattableString.Invariant($"{Math.Abs(s.Offset):0.##} m from the path, beyond the {MaxOffset:0} m limit");
                    continue;
                }

                if (s.Kind == StrandKind.PropRow && s.Spacing < 0.5)
                {
                    plan.Problem = "a row of props needs a spacing of at least 0.5 m";
                    continue;
                }

                // The inner edge must stay outside the centre of the bend.
                double inner = Math.Abs(s.Offset) + plan.Footprint.Width * 0.5;
                double radius = s.Offset >= 0.0 ? minRight : minLeft;
                if (Math.Abs(s.Offset) > 1e-9 && inner >= radius)
                {
                    plan.Problem = FormattableString.Invariant($"the bend is too tight for this offset: radius {radius:0.#} m, the strand needs over {inner:0.#} m");
                    continue;
                }

                List<PlanarCubic> path = ParallelOffset.Offset(guide, s.Offset, tolerance);
                if (path == null)
                {
                    plan.Problem = "the bend is too tight for this offset";
                    continue;
                }

                plan.Length = PlanarPath.Length(path);
                plan.Path = s.Reversed ? PlanarPath.Reversed(path) : path;
                switch (s.Kind)
                {
                    case StrandKind.PropRow:
                        foreach ((PlanarPoint p, PlanarPoint dir) in PlanarPath.PointsAlong(plan.Path, s.Spacing, s.Phase, MaxProps))
                        {
                            plan.Props.Add((p, Heading(dir) + s.Turn));
                        }

                        break;
                    case StrandKind.Utility:
                        double span = s.Spacing > 0.0 ? s.Spacing : DefaultSpan;
                        plan.Joints = PlanarPath.Chords(plan.Path, SpanSagitta, span);
                        break;
                }
            }

            CheckNeighbours(plans, snapRadius);
            return plans;
        }

        /// <summary>Heading of a direction, degrees clockwise from north (Z), in [0, 360).</summary>
        public static double Heading(PlanarPoint direction)
        {
            double h = Math.Atan2(direction.X, direction.Z) * 180.0 / Math.PI;
            h %= 360.0;
            return h < 0.0 ? h + 360.0 : h;
        }

        /// <summary>Whether every strand of the plan can be built.</summary>
        public static bool AllOk(IReadOnlyList<StrandPlan> plans)
        {
            foreach (StrandPlan p in plans)
            {
                if (!p.Ok) return false;
            }

            return plans.Count > 0;
        }

        /// <summary>
        /// The clear gap between two strands, edge to edge, metres (negative:
        /// they overlap), and the overlap they may have: shared edges of the same
        /// kind; anything underground passes under the surface.
        /// </summary>
        public static (double gap, double allowed) Clearance(StrandPlan a, StrandPlan b)
        {
            double gap = Math.Abs(b.Strand.Offset - a.Strand.Offset) - (a.Footprint.Width + b.Footprint.Width) * 0.5;
            if (a.Footprint.Underground || b.Footprint.Underground)
            {
                return (gap, a.Footprint.Underground && b.Footprint.Underground ? 0.0 : double.PositiveInfinity);
            }

            double allowed = a.Strand.Kind == b.Strand.Kind ? a.Footprint.SharedEdge + b.Footprint.SharedEdge : 0.0;
            return (gap, allowed);
        }

        static void CheckNeighbours(List<StrandPlan> plans, double snapRadius)
        {
            var sorted = new List<StrandPlan>(plans);
            sorted.Sort((x, y) =>
            {
                int c = x.Strand.Offset.CompareTo(y.Strand.Offset);
                return c != 0 ? c : x.Index.CompareTo(y.Index);
            });

            // Read-out: the clear space to the next strand on the right that is on the surface.
            for (int i = 0; i < sorted.Count; i++)
            {
                StrandPlan a = sorted[i];
                if (a.Footprint.Underground) continue;
                for (int j = i + 1; j < sorted.Count; j++)
                {
                    if (sorted[j].Footprint.Underground) continue;
                    a.GapRight = Clearance(a, sorted[j]).gap;
                    break;
                }
            }

            for (int i = 0; i < plans.Count; i++)
            {
                StrandPlan a = plans[i];
                for (int j = i + 1; j < plans.Count; j++)
                {
                    StrandPlan b = plans[j];
                    if (a.Footprint.Width <= 0.0 || b.Footprint.Width <= 0.0) continue;
                    (double gap, double allowed) = Clearance(a, b);
                    if (gap < -allowed - 1e-6 && b.Problem == null)
                    {
                        b.Problem = FormattableString.Invariant($"overlaps strand {a.Index + 1} by {-gap - Math.Max(0.0, allowed):0.##} m");
                    }

                    // Same network: keep each other's ends out of reach.
                    if (SameNetwork(a, b))
                    {
                        double centres = Math.Abs(b.Strand.Offset - a.Strand.Offset);
                        double limit = Math.Max(0.0, centres * 0.45);
                        a.SnapRadius = Math.Min(a.SnapRadius, limit);
                        b.SnapRadius = Math.Min(b.SnapRadius, limit);
                    }
                }
            }
        }

        static bool SameNetwork(StrandPlan a, StrandPlan b) =>
            a.Strand.Kind == b.Strand.Kind && a.Strand.Kind != StrandKind.PropRow &&
            (a.Strand.Kind != StrandKind.Utility || a.Strand.Preset == b.Strand.Preset);

        /// <summary>
        /// Offsets that pack strands side by side from left to right, each
        /// <paramref name="gaps"/>[i] metres clear of the one before, centred
        /// on the drawn path: a quick way to lay out a new template.
        /// </summary>
        public static double[] Packed(IReadOnlyList<double> widths, IReadOnlyList<double> gaps)
        {
            var offsets = new double[widths.Count];
            double x = 0.0;
            for (int i = 0; i < widths.Count; i++)
            {
                if (i > 0) x += widths[i - 1] * 0.5 + (i - 1 < gaps.Count ? gaps[i - 1] : 0.0) + widths[i] * 0.5;
                offsets[i] = x;
            }

            double centre = widths.Count > 0 ? (offsets[0] - widths[0] * 0.5 + offsets[widths.Count - 1] + widths[widths.Count - 1] * 0.5) * 0.5 : 0.0;
            for (int i = 0; i < offsets.Length; i++) offsets[i] = Math.Round((offsets[i] - centre) * 1000.0) / 1000.0;
            return offsets;
        }
    }
}
