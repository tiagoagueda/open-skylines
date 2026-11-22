using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Networks.Parallel
{
    /// <summary>
    /// A point on the map plane, in metres: X east, Z north. Doubles, so
    /// offsets of a few centimetres stay exact on a 200 km map.
    /// </summary>
    public readonly struct PlanarPoint : IEquatable<PlanarPoint>
    {
        public readonly double X;
        public readonly double Z;

        public PlanarPoint(double x, double z)
        {
            X = x;
            Z = z;
        }

        public static PlanarPoint operator +(PlanarPoint a, PlanarPoint b) => new PlanarPoint(a.X + b.X, a.Z + b.Z);
        public static PlanarPoint operator -(PlanarPoint a, PlanarPoint b) => new PlanarPoint(a.X - b.X, a.Z - b.Z);
        public static PlanarPoint operator *(PlanarPoint a, double s) => new PlanarPoint(a.X * s, a.Z * s);
        public static PlanarPoint operator *(double s, PlanarPoint a) => new PlanarPoint(a.X * s, a.Z * s);

        public double Length => Math.Sqrt(X * X + Z * Z);

        public PlanarPoint Normalised(PlanarPoint fallback)
        {
            double l = Length;
            return l > 1e-12 ? new PlanarPoint(X / l, Z / l) : fallback;
        }

        /// <summary>The unit vector to the right of this direction, the same convention as the road code (x, z) → (z, −x).</summary>
        public PlanarPoint RightOf() => new PlanarPoint(Z, -X);

        public static double Dot(PlanarPoint a, PlanarPoint b) => a.X * b.X + a.Z * b.Z;

        /// <summary>Positive when b turns left (anticlockwise seen from above, with Z north) from a.</summary>
        public static double Cross(PlanarPoint a, PlanarPoint b) => a.X * b.Z - a.Z * b.X;

        public static double Distance(PlanarPoint a, PlanarPoint b) => (a - b).Length;

        public static PlanarPoint Lerp(PlanarPoint a, PlanarPoint b, double t) => a + (b - a) * t;

        public bool Equals(PlanarPoint o) => X.Equals(o.X) && Z.Equals(o.Z);
        public override bool Equals(object obj) => obj is PlanarPoint o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(X, Z);
        public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Z:0.###})");
    }

    /// <summary>
    /// A cubic Bezier curve on the map plane, in metres. The Unity-free twin of
    /// the road code's Bezier3 (which carries heights and floats); the parallel
    /// layout works on these so it can be tested in plain .NET and stays the
    /// same on every machine.
    /// </summary>
    public readonly struct PlanarCubic
    {
        public readonly PlanarPoint A;
        public readonly PlanarPoint B;
        public readonly PlanarPoint C;
        public readonly PlanarPoint D;

        public PlanarCubic(PlanarPoint a, PlanarPoint b, PlanarPoint c, PlanarPoint d)
        {
            A = a;
            B = b;
            C = c;
            D = d;
        }

        public static PlanarCubic Line(PlanarPoint a, PlanarPoint d) =>
            new PlanarCubic(a, PlanarPoint.Lerp(a, d, 1.0 / 3.0), PlanarPoint.Lerp(a, d, 2.0 / 3.0), d);

        /// <summary>The cubic equivalent of a quadratic curve from a bent towards control to d, as the curved road tool draws.</summary>
        public static PlanarCubic FromQuadratic(PlanarPoint a, PlanarPoint control, PlanarPoint d) =>
            new PlanarCubic(a, a + (control - a) * (2.0 / 3.0), d + (control - d) * (2.0 / 3.0), d);

        /// <summary>
        /// A circular arc of the given radius from <paramref name="start"/>, heading
        /// along <paramref name="direction"/>, turning right (positive angle) or left,
        /// for up to 90° per call; a test helper and a way to draw exact bends.
        /// </summary>
        public static PlanarCubic Arc(PlanarPoint start, PlanarPoint direction, double radius, double angleRadians)
        {
            PlanarPoint t0 = direction.Normalised(new PlanarPoint(0, 1));
            PlanarPoint right = t0.RightOf();
            double sign = Math.Sign(angleRadians);
            double a = Math.Abs(angleRadians);
            PlanarPoint centre = start + right * (radius * sign);
            // The tangent turns by the angle; the end point sits on the circle.
            double cos = Math.Cos(a), sin = Math.Sin(a);
            PlanarPoint fromCentre = start - centre;
            // Rotate fromCentre clockwise (turning right) or anticlockwise by a.
            double s = -sign * sin;
            PlanarPoint end = centre + new PlanarPoint(fromCentre.X * cos - fromCentre.Z * s, fromCentre.X * s + fromCentre.Z * cos);
            PlanarPoint t1 = new PlanarPoint(t0.X * cos - t0.Z * s, t0.X * s + t0.Z * cos);
            double k = 4.0 / 3.0 * Math.Tan(a / 4.0) * radius;
            return new PlanarCubic(start, start + t0 * k, end - t1 * k, end);
        }

        public PlanarPoint Position(double t)
        {
            double u = 1.0 - t;
            return A * (u * u * u) + B * (3.0 * u * u * t) + C * (3.0 * u * t * t) + D * (t * t * t);
        }

        public PlanarPoint Derivative(double t)
        {
            double u = 1.0 - t;
            return (B - A) * (3.0 * u * u) + (C - B) * (6.0 * u * t) + (D - C) * (3.0 * t * t);
        }

        public PlanarPoint SecondDerivative(double t) =>
            (C - B * 2.0 + A) * (6.0 * (1.0 - t)) + (D - C * 2.0 + B) * (6.0 * t);

        /// <summary>Unit direction of travel at t; the chord where the control points coincide with an end.</summary>
        public PlanarPoint Direction(double t)
        {
            PlanarPoint d = Derivative(t);
            if (d.Length < 1e-9)
            {
                // Degenerate handle: the direction is that of the next control point along.
                d = t < 0.5 ? (C - A) : (D - B);
                if (d.Length < 1e-9) d = D - A;
            }

            return d.Normalised(new PlanarPoint(0, 1));
        }

        public PlanarPoint Right(double t) => Direction(t).RightOf();

        /// <summary>
        /// Signed curvature at t, 1/metres: positive when the curve bends to the
        /// right (the right side is the inside), negative to the left, 0 straight.
        /// </summary>
        public double Curvature(double t)
        {
            PlanarPoint d1 = Derivative(t);
            double speed = d1.Length;
            if (speed < 1e-9) return 0.0;
            // Cross is positive for a left turn in the X-east, Z-north plane.
            return -PlanarPoint.Cross(d1, SecondDerivative(t)) / (speed * speed * speed);
        }

        /// <summary>Arc length by Gauss–Legendre quadrature over 8 sub-intervals; well under a millimetre on road-sized curves.</summary>
        public double Length() => Length(0.0, 1.0);

        /// <summary>Arc length between t0 and t1.</summary>
        public double Length(double t0, double t1)
        {
            const int parts = 8;
            double total = 0.0;
            double step = (t1 - t0) / parts;
            for (int p = 0; p < parts; p++)
            {
                double a = t0 + p * step;
                for (int i = 0; i < GaussX.Length; i++)
                {
                    double t = a + (GaussX[i] + 1.0) * 0.5 * step;
                    total += GaussW[i] * 0.5 * step * Derivative(t).Length;
                }
            }

            return Math.Abs(total);
        }

        static readonly double[] GaussX = { -0.9061798459386640, -0.5384693101056831, 0.0, 0.5384693101056831, 0.9061798459386640 };
        static readonly double[] GaussW = { 0.2369268850561891, 0.4786286704993665, 0.5688888888888889, 0.4786286704993665, 0.2369268850561891 };

        /// <summary>The parameter at a distance along the curve from its start (clamped to the ends).</summary>
        public double TAtDistance(double distance)
        {
            if (distance <= 0.0) return 0.0;
            double total = Length();
            if (distance >= total) return 1.0;
            double t = distance / total;
            // Newton steps on length(0, t) − distance, kept inside [0, 1].
            for (int i = 0; i < 12; i++)
            {
                double error = Length(0.0, t) - distance;
                if (Math.Abs(error) < 1e-6) break;
                double speed = Derivative(t).Length;
                if (speed < 1e-9) break;
                t = Math.Min(1.0, Math.Max(0.0, t - error / speed));
            }

            return t;
        }

        public PlanarCubic Reversed() => new PlanarCubic(D, C, B, A);

        public void Split(double t, out PlanarCubic left, out PlanarCubic right)
        {
            PlanarPoint ab = PlanarPoint.Lerp(A, B, t);
            PlanarPoint bc = PlanarPoint.Lerp(B, C, t);
            PlanarPoint cd = PlanarPoint.Lerp(C, D, t);
            PlanarPoint abc = PlanarPoint.Lerp(ab, bc, t);
            PlanarPoint bcd = PlanarPoint.Lerp(bc, cd, t);
            PlanarPoint p = PlanarPoint.Lerp(abc, bcd, t);
            left = new PlanarCubic(A, ab, abc, p);
            right = new PlanarCubic(p, bcd, cd, D);
        }

        /// <summary>The part of the curve between t0 and t1 (t0 &lt; t1).</summary>
        public PlanarCubic Sub(double t0, double t1)
        {
            if (t0 <= 0.0 && t1 >= 1.0) return this;
            Split(t1, out PlanarCubic head, out _);
            if (t0 <= 0.0 || t1 <= 0.0) return head;
            head.Split(t0 / t1, out _, out PlanarCubic middle);
            return middle;
        }

        /// <summary>Parameter of the point closest to p.</summary>
        public double ClosestT(PlanarPoint p, int steps = 48)
        {
            double bestT = 0.0, best = double.MaxValue;
            for (int i = 0; i <= steps; i++)
            {
                double t = i / (double)steps;
                double d = PlanarPoint.Distance(Position(t), p);
                if (d < best)
                {
                    best = d;
                    bestT = t;
                }
            }

            double step = 1.0 / steps;
            for (int i = 0; i < 30; i++)
            {
                step *= 0.5;
                foreach (double t in new[] { Math.Max(0.0, bestT - step), Math.Min(1.0, bestT + step) })
                {
                    double d = PlanarPoint.Distance(Position(t), p);
                    if (d < best)
                    {
                        best = d;
                        bestT = t;
                    }
                }
            }

            return bestT;
        }

        public double DistanceTo(PlanarPoint p) => PlanarPoint.Distance(Position(ClosestT(p)), p);

        public override string ToString() => $"{A} {B} {C} {D}";
    }

    /// <summary>A path of cubic pieces that join end to start, the shape a parallel strand follows.</summary>
    public static class PlanarPath
    {
        public static double Length(IReadOnlyList<PlanarCubic> path)
        {
            double total = 0.0;
            foreach (PlanarCubic c in path) total += c.Length();
            return total;
        }

        /// <summary>The tightest radius on the path, metres, on each side: inside a right-hand bend and inside a left-hand bend. Infinity where it never turns that way.</summary>
        public static (double right, double left) MinRadius(IReadOnlyList<PlanarCubic> path, int samplesPerPiece = 64)
        {
            double maxRight = 0.0, maxLeft = 0.0;
            foreach (PlanarCubic c in path)
            {
                for (int i = 0; i <= samplesPerPiece; i++)
                {
                    double k = c.Curvature(i / (double)samplesPerPiece);
                    if (k > maxRight) maxRight = k;
                    if (-k > maxLeft) maxLeft = -k;
                }
            }

            return (maxRight > 1e-12 ? 1.0 / maxRight : double.PositiveInfinity, maxLeft > 1e-12 ? 1.0 / maxLeft : double.PositiveInfinity);
        }

        public static List<PlanarCubic> Reversed(IReadOnlyList<PlanarCubic> path)
        {
            var result = new List<PlanarCubic>(path.Count);
            for (int i = path.Count - 1; i >= 0; i--) result.Add(path[i].Reversed());
            return result;
        }

        /// <summary>
        /// Points every <paramref name="spacing"/> metres measured along the path
        /// (not in a straight line), starting <paramref name="phase"/> metres in,
        /// with the unit direction of travel at each. The last point lands on the
        /// end when the length is a whole number of spacings.
        /// </summary>
        public static List<(PlanarPoint point, PlanarPoint direction)> PointsAlong(IReadOnlyList<PlanarCubic> path, double spacing, double phase = 0.0, int max = int.MaxValue)
        {
            var result = new List<(PlanarPoint, PlanarPoint)>();
            if (path.Count == 0 || spacing <= 0.0) return result;
            double next = Math.Max(0.0, phase);
            double before = 0.0;
            foreach (PlanarCubic c in path)
            {
                double length = c.Length();
                while (next <= before + length + 1e-4 && result.Count < max)
                {
                    double t = c.TAtDistance(next - before);
                    result.Add((c.Position(t), c.Direction(t)));
                    next += spacing;
                }

                before += length;
            }

            return result;
        }

        /// <summary>
        /// Straight chords that follow the path to within <paramref name="maxSagitta"/>
        /// metres and are at most <paramref name="maxChord"/> long: the spans of an
        /// overhead line or the lengths of a pipe laid along a bend.
        /// </summary>
        public static List<PlanarPoint> Chords(IReadOnlyList<PlanarCubic> path, double maxSagitta, double maxChord)
        {
            var points = new List<PlanarPoint>();
            if (path.Count == 0) return points;
            points.Add(path[0].A);
            foreach (PlanarCubic c in path)
            {
                double length = c.Length();
                int n = Math.Max(1, (int)Math.Ceiling(length / Math.Max(1.0, maxChord)));
                while (n < 4096 && !ChordsFit(c, n, maxSagitta)) n++;
                for (int i = 1; i <= n; i++) points.Add(c.Position(c.TAtDistance(length * i / n)));
            }

            return points;
        }

        static bool ChordsFit(PlanarCubic c, int n, double maxSagitta)
        {
            double length = c.Length();
            double t0 = 0.0;
            PlanarPoint p0 = c.A;
            for (int i = 1; i <= n; i++)
            {
                double t1 = c.TAtDistance(length * i / n);
                PlanarPoint p1 = c.Position(t1);
                PlanarPoint mid = c.Position((t0 + t1) * 0.5);
                if (DistanceToSegment(mid, p0, p1) > maxSagitta) return false;
                t0 = t1;
                p0 = p1;
            }

            return true;
        }

        public static double DistanceToSegment(PlanarPoint p, PlanarPoint a, PlanarPoint b)
        {
            PlanarPoint ab = b - a;
            double l2 = PlanarPoint.Dot(ab, ab);
            double t = l2 > 1e-12 ? Math.Max(0.0, Math.Min(1.0, PlanarPoint.Dot(p - a, ab) / l2)) : 0.0;
            return PlanarPoint.Distance(p, a + ab * t);
        }

        /// <summary>Shortest distance from p to the path.</summary>
        public static double DistanceTo(IReadOnlyList<PlanarCubic> path, PlanarPoint p)
        {
            double best = double.MaxValue;
            foreach (PlanarCubic c in path) best = Math.Min(best, c.DistanceTo(p));
            return best;
        }
    }
}
