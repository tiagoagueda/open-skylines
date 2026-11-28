using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Air
{
    /// <summary>A point on a flight path, map metres: X east, Y up (above sea level), Z north.</summary>
    public readonly struct FlightPoint : IEquatable<FlightPoint>
    {
        public readonly double X, Y, Z;

        public FlightPoint(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double DistanceTo(FlightPoint o)
        {
            double dx = o.X - X, dy = o.Y - Y, dz = o.Z - Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>Distance on the ground plane, ignoring height.</summary>
        public double GroundDistanceTo(FlightPoint o)
        {
            double dx = o.X - X, dz = o.Z - Z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        public static FlightPoint Lerp(FlightPoint a, FlightPoint b, double t) =>
            new FlightPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        /// <summary>This point moved <paramref name="metres"/> along the ground direction (dx, dz), which need not be unit length.</summary>
        public FlightPoint Moved(double dx, double dz, double metres, double up = 0)
        {
            double l = Math.Sqrt(dx * dx + dz * dz);
            return l > 1e-9 ? new FlightPoint(X + dx / l * metres, Y + up, Z + dz / l * metres) : new FlightPoint(X, Y + up, Z);
        }

        public FlightPoint WithY(double y) => new FlightPoint(X, y, Z);

        public bool Equals(FlightPoint o) => X == o.X && Y == o.Y && Z == o.Z;

        public override bool Equals(object obj) => obj is FlightPoint o && Equals(o);

        public override int GetHashCode() => (X.GetHashCode() * 31 + Y.GetHashCode()) * 31 + Z.GetHashCode();

        public override string ToString() => $"({X:0.#}, {Y:0.#}, {Z:0.#})";
    }

    /// <summary>
    /// Where something on a <see cref="FlightPath"/> is and which way it points:
    /// <see cref="Yaw"/> in radians clockwise from north (+Z) towards east (+X),
    /// as <c>atan2(dx, dz)</c>; <see cref="Pitch"/> in radians, nose up positive.
    /// </summary>
    public readonly struct FlightPose
    {
        public readonly double X, Y, Z, Yaw, Pitch;

        public FlightPose(double x, double y, double z, double yaw, double pitch)
        {
            X = x;
            Y = y;
            Z = z;
            Yaw = yaw;
            Pitch = pitch;
        }

        public override string ToString() => $"({X:0.#}, {Y:0.#}, {Z:0.#}) yaw {Yaw * 180 / Math.PI:0}° pitch {Pitch * 180 / Math.PI:0.#}°";
    }

    /// <summary>
    /// A path through the air or on the ground, as straight pieces between
    /// points (issue #220): what planes, and later helicopters and balloons
    /// (#221, #222), fly and taxi along. Read a place on it by the distance
    /// from its start (<see cref="Sample"/>). Build smooth turns with
    /// <see cref="Rounded"/>. Immutable; plain C#, deterministic.
    /// </summary>
    public sealed class FlightPath
    {
        readonly FlightPoint[] m_Points;
        readonly double[] m_At;

        /// <summary>A path through <paramref name="points"/> in order (repeated points are dropped). At least one point.</summary>
        public FlightPath(IReadOnlyList<FlightPoint> points)
        {
            if (points == null || points.Count == 0) throw new ArgumentException("A flight path needs at least one point.", nameof(points));
            var kept = new List<FlightPoint>(points.Count) { points[0] };
            for (int i = 1; i < points.Count; i++)
            {
                if (points[i].DistanceTo(kept[kept.Count - 1]) > 1e-6) kept.Add(points[i]);
            }

            m_Points = kept.ToArray();
            m_At = new double[m_Points.Length];
            for (int i = 1; i < m_Points.Length; i++) m_At[i] = m_At[i - 1] + m_Points[i - 1].DistanceTo(m_Points[i]);
        }

        public int Count => m_Points.Length;

        public FlightPoint this[int i] => m_Points[i];

        /// <summary>Distance from the start to point <paramref name="i"/>, metres.</summary>
        public double DistanceAt(int i) => m_At[i];

        /// <summary>Length along the path, metres (in three dimensions).</summary>
        public double Length => m_At[m_At.Length - 1];

        public FlightPoint Start => m_Points[0];

        public FlightPoint End => m_Points[m_Points.Length - 1];

        /// <summary>The point <paramref name="distance"/> metres from the start (clamped to the path).</summary>
        public FlightPoint PointAt(double distance)
        {
            int i = PieceAt(distance, out double t);
            return i < 0 ? m_Points[0] : FlightPoint.Lerp(m_Points[i], m_Points[i + 1], t);
        }

        /// <summary>Where and which way along the path at <paramref name="distance"/> metres from the start (clamped).</summary>
        public FlightPose Sample(double distance)
        {
            int i = PieceAt(distance, out double t);
            if (i < 0) return new FlightPose(m_Points[0].X, m_Points[0].Y, m_Points[0].Z, 0, 0);
            FlightPoint a = m_Points[i], b = m_Points[i + 1];
            FlightPoint p = FlightPoint.Lerp(a, b, t);
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            double ground = Math.Sqrt(dx * dx + dz * dz);
            double yaw = ground > 1e-9 ? Math.Atan2(dx, dz) : YawBefore(i);
            return new FlightPose(p.X, p.Y, p.Z, yaw, Math.Atan2(dy, Math.Max(ground, 1e-9)));
        }

        /// <summary>The piece holding <paramref name="distance"/> and how far along it (0 to 1); -1 for a path of one point.</summary>
        int PieceAt(double distance, out double t)
        {
            t = 0;
            if (m_Points.Length < 2) return -1;
            if (!(distance > 0)) return 0;
            if (distance >= Length)
            {
                t = 1;
                return m_Points.Length - 2;
            }

            int low = 0, high = m_At.Length - 1;
            while (high - low > 1)
            {
                int mid = (low + high) >> 1;
                if (m_At[mid] <= distance) low = mid;
                else high = mid;
            }

            double span = m_At[low + 1] - m_At[low];
            t = span > 0 ? (distance - m_At[low]) / span : 0;
            return low;
        }

        /// <summary>The heading of the last piece before <paramref name="i"/> that moves on the ground (a vertical piece keeps it).</summary>
        double YawBefore(int i)
        {
            for (int k = i; k >= 0; k--)
            {
                double dx = m_Points[k + 1].X - m_Points[k].X, dz = m_Points[k + 1].Z - m_Points[k].Z;
                if (dx * dx + dz * dz > 1e-12) return Math.Atan2(dx, dz);
            }

            for (int k = i + 1; k < m_Points.Length - 1; k++)
            {
                double dx = m_Points[k + 1].X - m_Points[k].X, dz = m_Points[k + 1].Z - m_Points[k].Z;
                if (dx * dx + dz * dz > 1e-12) return Math.Atan2(dx, dz);
            }

            return 0;
        }

        /// <summary>
        /// A path through <paramref name="corners"/> with each inner corner
        /// rounded into a curve (a quadratic Bezier from <paramref name="radius"/>
        /// before the corner to as far after it, cut into pieces of at most
        /// <paramref name="pieceMetres"/>), so a plane turns instead of pivoting.
        /// The cut back is limited to half of each piece beside the corner, so
        /// short pieces stay. The first and last points are kept as they are.
        /// </summary>
        public static FlightPath Rounded(IReadOnlyList<FlightPoint> corners, double radius, double pieceMetres = 0)
        {
            if (corners == null || corners.Count == 0) throw new ArgumentException("A flight path needs at least one point.", nameof(corners));
            if (corners.Count < 3 || !(radius > 0)) return new FlightPath(corners);
            var points = new List<FlightPoint>(corners.Count * 4) { corners[0] };
            for (int i = 1; i < corners.Count - 1; i++)
            {
                FlightPoint before = corners[i - 1], c = corners[i], after = corners[i + 1];
                double din = before.DistanceTo(c), dout = c.DistanceTo(after);
                double r = Math.Min(radius, Math.Min(din, dout) * 0.5);
                if (!(r > 1e-3))
                {
                    points.Add(c);
                    continue;
                }

                FlightPoint p0 = FlightPoint.Lerp(c, before, r / din), p2 = FlightPoint.Lerp(c, after, r / dout);
                double approx = p0.DistanceTo(c) + c.DistanceTo(p2);
                int pieces = pieceMetres > 0 ? Math.Max(2, Math.Min(24, (int)Math.Ceiling(approx / pieceMetres))) : 8;
                for (int k = 0; k <= pieces; k++)
                {
                    double t = k / (double)pieces, u = 1 - t;
                    points.Add(new FlightPoint(u * u * p0.X + 2 * u * t * c.X + t * t * p2.X,
                        u * u * p0.Y + 2 * u * t * c.Y + t * t * p2.Y,
                        u * u * p0.Z + 2 * u * t * c.Z + t * t * p2.Z));
                }
            }

            points.Add(corners[corners.Count - 1]);
            return new FlightPath(points);
        }

        /// <summary>The ground heading from <paramref name="a"/> to <paramref name="b"/>, radians clockwise from north (0 when they are one above the other).</summary>
        public static double Heading(FlightPoint a, FlightPoint b)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z;
            return dx * dx + dz * dz > 1e-12 ? Math.Atan2(dx, dz) : 0;
        }
    }

    /// <summary>
    /// Something that moves along a <see cref="FlightPath"/> (issue #220): how
    /// far along it is and how fast it goes. Planes use it for every leg of a
    /// flight, on the ground and in the air; helicopters and balloons (#221,
    /// #222) can do the same. <see cref="Step"/> speeds it up towards a cruising
    /// speed and slows it in time to reach the end of the path at the speed
    /// asked for. A plain value: copy it, save its two numbers.
    /// </summary>
    public struct FlyingAgent
    {
        /// <summary>Metres from the start of the current path.</summary>
        public double Distance;

        /// <summary>Speed along the path, m/s.</summary>
        public double Speed;

        public FlyingAgent(double distance, double speed)
        {
            Distance = distance;
            Speed = speed;
        }

        /// <summary>
        /// Moves <paramref name="seconds"/> along <paramref name="path"/>:
        /// towards <paramref name="cruise"/> m/s at <paramref name="accel"/> m/s²,
        /// slowing at up to <paramref name="decel"/> m/s² so that it reaches the
        /// end at no more than <paramref name="endSpeed"/>. True when it is at
        /// the end (it stops there; carry the speed on to the next path).
        /// </summary>
        public bool Step(FlightPath path, double seconds, double cruise, double endSpeed, double accel, double decel)
        {
            if (path == null || !(seconds > 0)) return path != null && Distance >= path.Length;
            double remaining = Math.Max(0, path.Length - Distance);
            endSpeed = Math.Max(0, endSpeed);
            // The fastest it may go this step and still slow to endSpeed by the end after moving on at that speed:
            // v² + 2 a dt v = e² + 2 a r.
            double limit = decel > 0
                ? -decel * seconds + Math.Sqrt(decel * decel * seconds * seconds + endSpeed * endSpeed + 2 * decel * remaining)
                : cruise;
            double target = Math.Max(0, Math.Min(cruise, limit));
            // Never stall short of the end: creep the last metres.
            if (remaining > 0 && target < 0.5) target = 0.5;
            if (Speed < target) Speed = accel > 0 ? Math.Min(target, Speed + accel * seconds) : target;
            else Speed = decel > 0 ? Math.Max(target, Speed - decel * seconds) : target;
            Distance += Speed * seconds;
            if (Distance >= path.Length)
            {
                Distance = path.Length;
                return true;
            }

            return false;
        }

        /// <summary>Where it is on <paramref name="path"/> now.</summary>
        public FlightPose Pose(FlightPath path) => path.Sample(Distance);

        public override string ToString() => $"{Distance:0.#} m at {Speed:0.#} m/s";
    }
}
