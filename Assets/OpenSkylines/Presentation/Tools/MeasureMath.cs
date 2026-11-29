using System;
using System.Collections.Generic;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>What a measured path comes to (<see cref="MeasureMath.Of"/>): metres and square metres.</summary>
    public struct Measurement
    {
        /// <summary>Length on the map, point to point, as seen from above.</summary>
        public double PlanLength;

        /// <summary>Length along the ground under the same line, hills and all.</summary>
        public double GroundLength;

        /// <summary>The last point's height less the first's.</summary>
        public double HeightDifference;

        /// <summary>Straight through the air from the first point to the last.</summary>
        public double Direct;

        /// <summary>All the climbing and all the falling along the way (both positive).</summary>
        public double Climb, Fall;

        /// <summary>Lowest and highest ground along the way.</summary>
        public double Lowest, Highest;

        /// <summary>Area on the map inside the outline, closed back to the first point; 0 with fewer than three points or when it crosses itself.</summary>
        public double Area;

        /// <summary>The closed outline's length on the map; 0 with fewer than three points.</summary>
        public double Perimeter;

        /// <summary>The closed outline crosses itself, so it has no one area.</summary>
        public bool Crosses;

        /// <summary>The height difference over the map distance from the first point to the last, 0.065 for 6.5 %.</summary>
        public double Grade;
    }

    /// <summary>
    /// The measure tool's maths (issue #705), Unity-free so it can be tested.
    /// Points are on the map (x, z); heights come from the ground.
    /// </summary>
    public static class MeasureMath
    {
        /// <summary>How far apart the ground is sampled along a line, metres, and the most samples a line gets.</summary>
        public const double SampleMetres = 4.0;

        public const int MaxSamples = 4096;

        public static Measurement Of(IReadOnlyList<(double x, double z)> points, Func<double, double, double> height)
        {
            var m = new Measurement();
            if (points == null || points.Count == 0 || height == null) return m;
            (double x, double z) first = points[0], last = points[points.Count - 1];
            double start = height(first.x, first.z);
            double previous = start;
            m.Lowest = m.Highest = start;
            for (int i = 1; i < points.Count; i++)
            {
                (double x, double z) a = points[i - 1], b = points[i];
                double length = Distance(a, b);
                m.PlanLength += length;
                int steps = (int)Math.Max(1, Math.Min(MaxSamples, Math.Ceiling(length / SampleMetres)));
                for (int k = 1; k <= steps; k++)
                {
                    double t = k / (double)steps;
                    double h = height(a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t);
                    double rise = h - previous, run = length / steps;
                    m.GroundLength += Math.Sqrt(run * run + rise * rise);
                    if (rise > 0) m.Climb += rise;
                    else m.Fall -= rise;
                    m.Lowest = Math.Min(m.Lowest, h);
                    m.Highest = Math.Max(m.Highest, h);
                    previous = h;
                }
            }

            m.HeightDifference = previous - start;
            double across = Distance(first, last);
            m.Direct = Math.Sqrt(across * across + m.HeightDifference * m.HeightDifference);
            m.Grade = across > 0.01 ? m.HeightDifference / across : 0;
            if (points.Count >= 3)
            {
                m.Perimeter = m.PlanLength + across;
                m.Crosses = SelfIntersects(points);
                if (!m.Crosses) m.Area = PolygonArea(points);
            }

            return m;
        }

        public static double Distance((double x, double z) a, (double x, double z) b)
        {
            double dx = b.x - a.x, dz = b.z - a.z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>The area of a simple polygon, whichever way round it goes (the shoelace formula).</summary>
        public static double PolygonArea(IReadOnlyList<(double x, double z)> points)
        {
            if (points == null || points.Count < 3) return 0;
            double twice = 0;
            // About the first point, so that far-off map coordinates keep their precision.
            (double x, double z) o = points[0];
            for (int i = 0; i < points.Count; i++)
            {
                (double x, double z) a = points[i], b = points[(i + 1) % points.Count];
                twice += (a.x - o.x) * (b.z - o.z) - (b.x - o.x) * (a.z - o.z);
            }

            return Math.Abs(twice) * 0.5;
        }

        /// <summary>Whether two sides of the closed polygon that are not neighbours cross each other.</summary>
        public static bool SelfIntersects(IReadOnlyList<(double x, double z)> points)
        {
            int n = points?.Count ?? 0;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1) continue; // they share the first point
                    if (Cross(points[i], points[(i + 1) % n], points[j], points[(j + 1) % n])) return true;
                }
            }

            return false;
        }

        static bool Cross((double x, double z) a, (double x, double z) b, (double x, double z) c, (double x, double z) d)
        {
            double Side((double x, double z) p, (double x, double z) q, (double x, double z) r) =>
                (q.x - p.x) * (r.z - p.z) - (q.z - p.z) * (r.x - p.x);
            return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
        }
    }
}
