using System;

namespace OpenSkylines.Core.Air
{
    /// <summary>
    /// A runway on the map (issue #219): its middle, its heading, length and
    /// width, and the height of each end on its straight grade. Map metres, X
    /// east, Z north, Y up; headings in degrees clockwise from north (+Z).
    /// End A is where a take-off on <see cref="HeadingDeg"/> starts; end B
    /// the other (its take-offs run the reciprocal heading). An aircraft
    /// landing on runway end A's designator touches down at end A and rolls
    /// towards B. Part of the save format through <see cref="AirportBook"/>.
    /// The flights' own runway (<see cref="Runway"/>, issue #220) comes from
    /// it (<see cref="ToFlightRunway"/>).
    /// </summary>
    public readonly struct AirportRunway : IEquatable<AirportRunway>
    {
        public readonly float CentreX, CentreZ;

        /// <summary>From end A towards end B, degrees in [0, 360).</summary>
        public readonly float HeadingDeg;

        public readonly float LengthM, WidthM;

        /// <summary>Height (world Y) of the runway at end A and at end B; it is graded straight between them.</summary>
        public readonly float ElevationA, ElevationB;

        public AirportRunway(float centreX, float centreZ, float headingDeg, float lengthM, float widthM, float elevationA, float elevationB)
        {
            CentreX = centreX;
            CentreZ = centreZ;
            HeadingDeg = NormaliseDegrees(headingDeg);
            LengthM = Math.Max(0f, lengthM);
            WidthM = Math.Max(0f, widthM);
            ElevationA = elevationA;
            ElevationB = elevationB;
        }

        /// <summary>An angle in degrees brought into [0, 360).</summary>
        public static float NormaliseDegrees(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return 0f;
            float d = degrees % 360f;
            if (d < 0f) d += 360f;
            return d >= 360f ? 0f : d;
        }

        /// <summary>The unit direction from end A to end B (east, north).</summary>
        public float DirX => (float)Math.Sin(HeadingDeg * Math.PI / 180.0);
        public float DirZ => (float)Math.Cos(HeadingDeg * Math.PI / 180.0);

        /// <summary>The unit direction to the right of <see cref="HeadingDeg"/> (as <c>Rect2.Right</c>).</summary>
        public float RightX => DirZ;
        public float RightZ => -DirX;

        /// <summary>The aerodrome's elevation: the higher end (ICAO: the highest point of the landing area).</summary>
        public float Elevation => Math.Max(ElevationA, ElevationB);

        /// <summary>Rise from end A to end B over the length, percent.</summary>
        public float GradientPct => LengthM > 0f ? (ElevationB - ElevationA) * 100f / LengthM : 0f;

        /// <summary>A point given as <paramref name="along"/> metres from the middle towards end B and <paramref name="right"/> metres to the right.</summary>
        public void ToWorld(float along, float right, out float x, out float z)
        {
            x = CentreX + DirX * along + RightX * right;
            z = CentreZ + DirZ * along + RightZ * right;
        }

        /// <summary>A map point as metres from the middle towards end B and to the right (the inverse of <see cref="ToWorld"/>).</summary>
        public void ToLocal(float x, float z, out float along, out float right)
        {
            float dx = x - CentreX, dz = z - CentreZ;
            along = dx * DirX + dz * DirZ;
            right = dx * RightX + dz * RightZ;
        }

        /// <summary>An end of the runway on its centre line: 0 for end A, 1 for end B. <paramref name="y"/> is its height.</summary>
        public void End(int end, out float x, out float z, out float y)
        {
            ToWorld(end == 0 ? -LengthM * 0.5f : LengthM * 0.5f, 0f, out x, out z);
            y = end == 0 ? ElevationA : ElevationB;
        }

        /// <summary>The heading of a take-off or landing from an end: from end A <see cref="HeadingDeg"/>, from end B its reciprocal.</summary>
        public float HeadingFrom(int end) => end == 0 ? HeadingDeg : NormaliseDegrees(HeadingDeg + 180f);

        /// <summary>The height of the runway <paramref name="along"/> metres from the middle towards end B.</summary>
        public float HeightAt(float along)
        {
            if (!(LengthM > 0f)) return ElevationA;
            float t = Math.Max(0f, Math.Min(1f, along / LengthM + 0.5f));
            return ElevationA + (ElevationB - ElevationA) * t;
        }

        /// <summary>Whether a map point is on the runway itself (with <paramref name="margin"/> metres more all round).</summary>
        public bool Contains(float x, float z, float margin = 0f)
        {
            ToLocal(x, z, out float along, out float right);
            return Math.Abs(along) <= LengthM * 0.5f + margin && Math.Abs(right) <= WidthM * 0.5f + margin;
        }

        /// <summary>Shortest distance from a map point to the runway's centre line, metres.</summary>
        public float DistanceToCentreLine(float x, float z)
        {
            ToLocal(x, z, out float along, out float right);
            float beyond = Math.Max(0f, Math.Abs(along) - LengthM * 0.5f);
            return (float)Math.Sqrt(beyond * beyond + right * right);
        }

        /// <summary>
        /// A runway end's designator: its heading in tens of degrees, two
        /// digits, 01 to 36 (a heading of 87° is runway 09; 4° is 36). True
        /// headings stand in for magnetic ones.
        /// </summary>
        public static string Designator(float headingDeg)
        {
            int n = (int)Math.Round(NormaliseDegrees(headingDeg) / 10.0, MidpointRounding.AwayFromZero);
            if (n <= 0) n = 36;
            if (n > 36) n -= 36;
            return n.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Both ends' designators: "09/27".</summary>
        public string Name => Designator(HeadingDeg) + "/" + Designator(HeadingDeg + 180f);

        /// <summary>The runway as the flights see it (issue #220): end A to end B on the centre line, at the aerodrome's elevation.</summary>
        public Runway ToFlightRunway()
        {
            End(0, out float x0, out float z0, out float _);
            End(1, out float x1, out float z1, out float _);
            return new Runway(x0, z0, x1, z1, Elevation, WidthM);
        }

        public bool Equals(AirportRunway o) =>
            CentreX == o.CentreX && CentreZ == o.CentreZ && HeadingDeg == o.HeadingDeg && LengthM == o.LengthM &&
            WidthM == o.WidthM && ElevationA == o.ElevationA && ElevationB == o.ElevationB;

        public override bool Equals(object obj) => obj is AirportRunway o && Equals(o);

        public override int GetHashCode() => ((CentreX.GetHashCode() * 31 + CentreZ.GetHashCode()) * 31 + HeadingDeg.GetHashCode()) * 31 + LengthM.GetHashCode();

        public override string ToString() => $"runway {Name} at ({CentreX:0}, {CentreZ:0}), {LengthM:0} m";
    }
}
