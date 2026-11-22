using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Networks.Parallel
{
    /// <summary>
    /// Curves parallel to a drawn path at an exact distance. The true parallel
    /// of a Bezier curve is not a Bezier curve, so each piece of the path is
    /// matched by cubic pieces that start and end exactly on the parallel, with
    /// the right direction and speed there, and the piece is split in two
    /// until every sample along it is within the tolerance (2 cm by default).
    /// A straight path gives one exact piece; a bend of a few hundred metres
    /// usually one or two.
    /// </summary>
    public static class ParallelOffset
    {
        /// <summary>How far a parallel piece may stray from the exact parallel, metres.</summary>
        public const double DefaultTolerance = 0.02;

        /// <summary>A piece is not split below this share of its parent, so a fold cannot recurse forever.</summary>
        const int MaxDepth = 10;

        /// <summary>
        /// The parallel <paramref name="offset"/> metres to the right of the path
        /// (negative: to the left). Returns null when the offset is beyond the
        /// radius of a bend on that side, where the parallel would fold back on itself.
        /// </summary>
        public static List<PlanarCubic> Offset(IReadOnlyList<PlanarCubic> path, double offset, double tolerance = DefaultTolerance)
        {
            var result = new List<PlanarCubic>();
            foreach (PlanarCubic piece in path)
            {
                if (!Offset(piece, offset, tolerance, result)) return null;
            }

            // Pieces of the path meet end to start; so do their parallels, exactly
            // where the path is smooth. Close the tiny gaps where it is not.
            for (int i = 1; i < result.Count; i++)
            {
                PlanarCubic prev = result[i - 1], next = result[i];
                if (PlanarPoint.Distance(prev.D, next.A) < 1e-6) continue;
                PlanarPoint mid = PlanarPoint.Lerp(prev.D, next.A, 0.5);
                result[i - 1] = new PlanarCubic(prev.A, prev.B, prev.C + (mid - prev.D), mid);
                result[i] = new PlanarCubic(mid, next.B + (mid - next.A), next.C, next.D);
            }

            return result;
        }

        /// <summary>Appends the parallel of one piece; false if the offset folds inside a bend.</summary>
        public static bool Offset(PlanarCubic piece, double offset, double tolerance, List<PlanarCubic> into)
        {
            if (Math.Abs(offset) < 1e-9)
            {
                into.Add(piece);
                return true;
            }

            // The parallel folds where the offset reaches the radius on its side.
            for (int i = 0; i <= 64; i++)
            {
                double k = piece.Curvature(i / 64.0);
                if (1.0 - offset * k <= 1e-3) return false;
            }

            Fit(piece, 0.0, 1.0, offset, tolerance, 0, into);
            return true;
        }

        /// <summary>The exact point offset metres to the right of the path at t.</summary>
        public static PlanarPoint Exact(PlanarCubic piece, double t, double offset) => piece.Position(t) + piece.Right(t) * offset;

        /// <summary>
        /// The derivative of the exact parallel at t: the path's derivative scaled
        /// by (1 − offset × curvature); the direction stays the same.
        /// </summary>
        static PlanarPoint ExactDerivative(PlanarCubic piece, double t, double offset)
        {
            PlanarPoint d = piece.Derivative(t);
            double speed = d.Length;
            PlanarPoint dir = piece.Direction(t);
            if (speed < 1e-9)
            {
                return dir * 1e-9;
            }

            return dir * (speed * (1.0 - offset * piece.Curvature(t)));
        }

        static void Fit(PlanarCubic piece, double t0, double t1, double offset, double tolerance, int depth, List<PlanarCubic> into)
        {
            PlanarPoint p0 = Exact(piece, t0, offset);
            PlanarPoint p3 = Exact(piece, t1, offset);
            double span = (t1 - t0) / 3.0;
            PlanarCubic fit = new PlanarCubic(p0, p0 + ExactDerivative(piece, t0, offset) * span, p3 - ExactDerivative(piece, t1, offset) * span, p3);

            if (depth < MaxDepth && Error(piece, t0, t1, offset, fit) > tolerance)
            {
                double mid = (t0 + t1) * 0.5;
                Fit(piece, t0, mid, offset, tolerance, depth + 1, into);
                Fit(piece, mid, t1, offset, tolerance, depth + 1, into);
                return;
            }

            into.Add(fit);
        }

        /// <summary>The largest distance from the fitted piece to the exact parallel, at nine samples.</summary>
        static double Error(PlanarCubic piece, double t0, double t1, double offset, PlanarCubic fit)
        {
            double worst = 0.0;
            for (int i = 1; i < 10; i++)
            {
                double s = i / 10.0;
                PlanarPoint q = fit.Position(s);
                // Distance to the exact parallel: how far q is from |offset| off the path, measured at the nearest path point.
                double t = t0 + (t1 - t0) * s;
                double tt = RefineClosest(piece, q, t, (t1 - t0) * 0.2);
                double off = PlanarPoint.Distance(Exact(piece, tt, offset), q);
                worst = Math.Max(worst, off);
            }

            return worst;
        }

        static double RefineClosest(PlanarCubic piece, PlanarPoint q, double t, double window)
        {
            double best = t, bestD = PlanarPoint.Distance(piece.Position(t), q);
            double step = window;
            for (int i = 0; i < 24; i++)
            {
                step *= 0.5;
                foreach (double c in new[] { Math.Max(0.0, best - step), Math.Min(1.0, best + step) })
                {
                    double d = PlanarPoint.Distance(piece.Position(c), q);
                    if (d < bestD)
                    {
                        bestD = d;
                        best = c;
                    }
                }
            }

            return best;
        }
    }
}
