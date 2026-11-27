using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a spot inside a drawn solar site is, for the panel layout.</summary>
    public enum SolarGround : byte
    {
        /// <summary>Open ground: panels may stand here if the slope allows.</summary>
        Open,
        Water,
        /// <summary>A road, a building, another facility.</summary>
        Built,
        /// <summary>A protected area (issue #118): no plant may stand on it.</summary>
        Protected,
        OffMap,
    }

    /// <summary>
    /// One run of panel tables along a row: from <see cref="X0"/> to
    /// <see cref="X1"/> (east-west, metres) at depth <see cref="Z"/> (the
    /// middle of the row's footprint, metres north).
    /// </summary>
    public struct SolarRow
    {
        public double X0, X1, Z;
        public int Panels;
    }

    /// <summary>The panels of a solar site as <see cref="SolarFarm.Layout"/> lays them out.</summary>
    public sealed class SolarLayout
    {
        public readonly List<SolarRow> Rows = new List<SolarRow>();
        public int Panels;
        public long PeakWatts;

        /// <summary>Panel tilt from the horizontal, degrees.</summary>
        public double TiltDegrees;

        /// <summary>Which way the panels face, degrees clockwise from north (180 south, facing the equator in the north).</summary>
        public double AzimuthDegrees;

        /// <summary>From one row to the next, metres (north-south, on the level).</summary>
        public double PitchMetres;

        /// <summary>Panels' depth up the tilt, metres.</summary>
        public double CollectorMetres;

        /// <summary>The site's mean slope towards the equator, degrees (negative: facing away from the sun).</summary>
        public double SlopeTowardSunDegrees;

        public double AreaSquareMetres;

        /// <summary>Spots left without panels: too steep, facing away from the sun, built on or water, in a protected area.</summary>
        public int Steep, FacingAway, Blocked, Protected;
    }

    /// <summary>
    /// Solar power plants built by drawing their site (issue #42): the panel
    /// layout the game works out inside the polygon, the cost, and what the
    /// panels give in the sun and cloud of the moment. Pure maths, so the
    /// layout and output are the same on every machine.
    /// <para>Layout: rows run east-west, the panels facing the equator, tilted
    /// for the latitude (<see cref="OptimalTiltDegrees"/>), with the rows far
    /// enough apart that they do not shade each other at noon at the winter
    /// solstice (<see cref="RowPitch"/>), closer on ground that slopes towards
    /// the sun, further on ground that slopes away. Tables of 2 × 2 panels in
    /// portrait stand where the ground is open, no steeper than
    /// <see cref="MaxSlopeDegrees"/> and not tilted away from the sun more
    /// than <see cref="MaxFacingAwayDegrees"/>; a perimeter track runs inside
    /// the fence, access tracks cross the site every <see cref="BlockMetres"/>
    /// and every <see cref="RowsPerBlock"/> rows, and the service building
    /// with the transformer keeps <see cref="ServiceClearanceMetres"/> clear.</para>
    /// </summary>
    public static class SolarFarm
    {
        /// <summary>A module's rated output at 1000 W/m² and 25 °C, watts.</summary>
        public const int PanelWatts = 450;

        /// <summary>A module's long side (up the tilt in portrait) and short side, metres.</summary>
        public const double PanelLength = 2.1, PanelWidth = 1.05;

        /// <summary>Panels in a table: two up the tilt, two across.</summary>
        public const int PanelsHigh = 2, PanelsAcross = 2;

        public const double CollectorMetres = PanelLength * PanelsHigh;
        public const double TableWidthMetres = PanelWidth * PanelsAcross;

        /// <summary>Fence to the first panels: the perimeter track.</summary>
        public const double SetbackMetres = 6.0;

        /// <summary>Access tracks across the site, metres wide; one every <see cref="BlockMetres"/> along the rows.</summary>
        public const double TrackMetres = 5.0;
        public const double BlockMetres = 100.0;

        /// <summary>Rows between east-west access tracks.</summary>
        public const int RowsPerBlock = 12;

        public const double MaxSlopeDegrees = 15.0;
        public const double MaxFacingAwayDegrees = 8.0;

        /// <summary>Kept clear around the service building, metres.</summary>
        public const double ServiceClearanceMetres = 18.0;

        /// <summary>A drawn site this small or large is refused, m².</summary>
        public const double MinAreaSquareMetres = 2_500.0;
        public const double MaxAreaSquareMetres = 2_500_000.0;

        public const int MaxVertices = 64;

        /// <summary>The service building stands this close to a road, metres, at most.</summary>
        public const double RoadReachMetres = 40.0;

        /// <summary>Inverter, wiring, soiling and heat losses: DC at the panels to AC at the transformer.</summary>
        public const double PerformanceRatio = 0.82;

        /// <summary>Light the ground reflects onto the panels' backs and fronts.</summary>
        public const double GroundAlbedo = 0.2;

        /// <summary>A panel bought, mounted and wired, euro cents (about €0.40 a peak watt).</summary>
        public const long PanelCostCents = 18_000;

        /// <summary>The service building with the 15 kV transformer and switchgear, the fence and tracks.</summary>
        public const long ServiceCostCents = 120_000_000;

        /// <summary>The facility type of a drawn plant's service building.</summary>
        public const string FacilityTypeId = "power.solar_plant";

        /// <summary>What the plant costs to build with <paramref name="panels"/> panels, cents.</summary>
        public static long CostCents(int panels) => ServiceCostCents + Math.Max(0, panels) * PanelCostCents;

        /// <summary>
        /// The tilt that catches the most sun over a year at a latitude
        /// (the usual fit, 0.76 × |latitude| + 3.1°), between 5° (rain must
        /// run off) and 50°.
        /// </summary>
        public static double OptimalTiltDegrees(double latitude) => Clamp(0.76 * Math.Abs(latitude) + 3.1, 5.0, 50.0);

        /// <summary>Panels face the equator: south (180°) in the north, north (0°) in the south.</summary>
        public static double EquatorAzimuthDegrees(double latitude) => latitude >= 0.0 ? 180.0 : 0.0;

        /// <summary>The sun at noon at the winter solstice, degrees above the horizon (at least 10°: beyond the polar circles rows are spaced for that).</summary>
        public static double DesignSunElevationDegrees(double latitude) => Math.Max(10.0, 90.0 - Math.Abs(latitude) - 23.44);

        /// <summary>
        /// From one row to the next, metres on the level: the row's own
        /// footprint plus the shadow its top edge casts at the design sun. On
        /// ground rising away from the equator (<paramref name="slopeTowardSunDegrees"/>
        /// positive) the shadow falls short, on ground falling away it falls long.
        /// </summary>
        public static double RowPitch(double latitude, double tiltDegrees, double slopeTowardSunDegrees)
        {
            double tilt = Astronomy.Rad(tiltDegrees);
            double footprint = CollectorMetres * Math.Cos(tilt);
            double height = CollectorMetres * Math.Sin(tilt);
            double slope = Clamp(slopeTowardSunDegrees, -MaxFacingAwayDegrees, MaxSlopeDegrees);
            double drop = Math.Tan(Astronomy.Rad(DesignSunElevationDegrees(latitude))) + Math.Tan(Astronomy.Rad(slope));
            double shadow = height / Math.Max(0.05, drop);
            return Math.Min(footprint + shadow, footprint * 6.0);
        }

        // ------------------------------------------------------------ polygons

        /// <summary>Area of a polygon (any winding), m².</summary>
        public static double Area(IReadOnlyList<double> xs, IReadOnlyList<double> zs)
        {
            double sum = 0.0;
            int n = xs.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                sum += xs[j] * zs[i] - xs[i] * zs[j];
            }

            return Math.Abs(sum) * 0.5;
        }

        /// <summary>Whether a point is inside a polygon (even-odd rule).</summary>
        public static bool Contains(IReadOnlyList<double> xs, IReadOnlyList<double> zs, double x, double z)
        {
            bool inside = false;
            int n = xs.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if ((zs[i] > z) != (zs[j] > z) && x < (xs[j] - xs[i]) * (z - zs[i]) / (zs[j] - zs[i]) + xs[i])
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        /// <summary>Distance from a point to the polygon's outline, metres; the nearest point on it in <paramref name="nx"/>, <paramref name="nz"/>.</summary>
        public static double DistanceToOutline(IReadOnlyList<double> xs, IReadOnlyList<double> zs, double x, double z, out double nx, out double nz)
        {
            double best = double.MaxValue;
            nx = x;
            nz = z;
            int n = xs.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double ax = xs[j], az = zs[j], dx = xs[i] - ax, dz = zs[i] - az;
                double len2 = dx * dx + dz * dz;
                double t = len2 > 0.0 ? Clamp(((x - ax) * dx + (z - az) * dz) / len2, 0.0, 1.0) : 0.0;
                double px = ax + dx * t, pz = az + dz * t;
                double d = (x - px) * (x - px) + (z - pz) * (z - pz);
                if (d < best)
                {
                    best = d;
                    nx = px;
                    nz = pz;
                }
            }

            return Math.Sqrt(best);
        }

        /// <summary>Whether two edges of the polygon cross (it must not: a figure of eight has no inside).</summary>
        public static bool SelfIntersects(IReadOnlyList<double> xs, IReadOnlyList<double> zs)
        {
            int n = xs.Count;
            for (int i = 0; i < n; i++)
            {
                int i2 = (i + 1) % n;
                for (int j = i + 1; j < n; j++)
                {
                    int j2 = (j + 1) % n;
                    if (j == i2 || j2 == i)
                    {
                        continue;   // neighbours share a corner
                    }

                    if (SegmentsCross(xs[i], zs[i], xs[i2], zs[i2], xs[j], zs[j], xs[j2], zs[j2]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Whether two polygons overlap: an edge of one crosses the other's, or one holds a corner of the other.</summary>
        public static bool Overlap(IReadOnlyList<double> ax, IReadOnlyList<double> az, IReadOnlyList<double> bx, IReadOnlyList<double> bz)
        {
            for (int i = 0; i < ax.Count; i++)
            {
                int i2 = (i + 1) % ax.Count;
                for (int j = 0; j < bx.Count; j++)
                {
                    int j2 = (j + 1) % bx.Count;
                    if (SegmentsCross(ax[i], az[i], ax[i2], az[i2], bx[j], bz[j], bx[j2], bz[j2]))
                    {
                        return true;
                    }
                }
            }

            return (ax.Count > 0 && Contains(bx, bz, ax[0], az[0])) || (bx.Count > 0 && Contains(ax, az, bx[0], bz[0]));
        }

        static bool SegmentsCross(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz)
        {
            double d1 = Cross(cx, cz, dx, dz, ax, az), d2 = Cross(cx, cz, dx, dz, bx, bz);
            double d3 = Cross(ax, az, bx, bz, cx, cz), d4 = Cross(ax, az, bx, bz, dx, dz);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        static double Cross(double ax, double az, double bx, double bz, double px, double pz) => (bx - ax) * (pz - az) - (bz - az) * (px - ax);

        /// <summary>Why a drawn outline cannot be a site, or null if it can.</summary>
        public static string CheckOutline(IReadOnlyList<double> xs, IReadOnlyList<double> zs)
        {
            if (xs == null || zs == null || xs.Count != zs.Count || xs.Count < 3)
            {
                return Translations.Mark("Draw at least three corners.");
            }

            if (xs.Count > MaxVertices)
            {
                return Translations.Mark("Too many corners.");
            }

            if (SelfIntersects(xs, zs))
            {
                return Translations.Mark("The outline crosses itself.");
            }

            double area = Area(xs, zs);
            if (area < MinAreaSquareMetres)
            {
                return Translations.Mark("The site is too small for a solar plant.");
            }

            return area > MaxAreaSquareMetres ? Translations.Mark("The site is too large: draw it as several plants.") : null;
        }

        // ------------------------------------------------------------ layout

        /// <summary>
        /// Lays out the panels inside the outline (<paramref name="xs"/>,
        /// <paramref name="zs"/>, metres east and north). <paramref name="height"/>
        /// gives the ground's height at a point, <paramref name="ground"/>
        /// what stands there; (<paramref name="serviceX"/>, <paramref name="serviceZ"/>)
        /// is the service building, kept clear. The same inputs always give
        /// the same layout.
        /// </summary>
        public static SolarLayout Layout(IReadOnlyList<double> xs, IReadOnlyList<double> zs, double latitude,
            Func<double, double, double> height, Func<double, double, SolarGround> ground, double serviceX, double serviceZ)
        {
            var layout = new SolarLayout
            {
                TiltDegrees = OptimalTiltDegrees(latitude),
                AzimuthDegrees = EquatorAzimuthDegrees(latitude),
                CollectorMetres = CollectorMetres,
                AreaSquareMetres = Area(xs, zs),
            };

            if (xs.Count < 3)
            {
                return layout;
            }

            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            for (int i = 0; i < xs.Count; i++)
            {
                minX = Math.Min(minX, xs[i]);
                maxX = Math.Max(maxX, xs[i]);
                minZ = Math.Min(minZ, zs[i]);
                maxZ = Math.Max(maxZ, zs[i]);
            }

            // Towards the equator: -z (south) in the north.
            double towardSun = latitude >= 0.0 ? -1.0 : 1.0;
            layout.SlopeTowardSunDegrees = MeanSlopeTowardSun(xs, zs, minX, maxX, minZ, maxZ, towardSun, height, ground);
            layout.PitchMetres = RowPitch(latitude, layout.TiltDegrees, layout.SlopeTowardSunDegrees);

            double depth = CollectorMetres * Math.Cos(Astronomy.Rad(layout.TiltDegrees));
            double halfDepth = depth * 0.5, halfWidth = TableWidthMetres * 0.5;
            int rows = (int)Math.Floor((maxZ - minZ - 2.0 * SetbackMetres - depth) / layout.PitchMetres) + 1;
            int columns = (int)Math.Floor((maxX - minX - 2.0 * SetbackMetres) / TableWidthMetres);
            double clearance2 = ServiceClearanceMetres * ServiceClearanceMetres;

            for (int r = 0; r < rows; r++)
            {
                if (r % (RowsPerBlock + 1) == RowsPerBlock)
                {
                    continue;   // an east-west access track
                }

                double z = minZ + SetbackMetres + halfDepth + r * layout.PitchMetres;
                bool open = false;
                var run = new SolarRow { Z = z };
                for (int c = 0; c <= columns; c++)
                {
                    double x = minX + SetbackMetres + halfWidth + c * TableWidthMetres;
                    bool fits = c < columns && Table(xs, zs, x, z, halfWidth, halfDepth, towardSun, serviceX, serviceZ, clearance2, minX, height, ground, layout);
                    if (fits)
                    {
                        if (!open)
                        {
                            run = new SolarRow { Z = z, X0 = x - halfWidth };
                            open = true;
                        }

                        run.X1 = x + halfWidth;
                        run.Panels += PanelsHigh * PanelsAcross;
                    }
                    else if (open)
                    {
                        layout.Rows.Add(run);
                        layout.Panels += run.Panels;
                        open = false;
                    }
                }
            }

            layout.PeakWatts = (long)layout.Panels * PanelWatts;
            return layout;
        }

        /// <summary>Whether a table of panels centred at (x, z) fits; counts why not.</summary>
        static bool Table(IReadOnlyList<double> xs, IReadOnlyList<double> zs, double x, double z, double halfWidth, double halfDepth, double towardSun,
            double serviceX, double serviceZ, double clearance2, double minX,
            Func<double, double, double> height, Func<double, double, SolarGround> ground, SolarLayout layout)
        {
            // North-south access tracks every block along the rows.
            double along = x - (minX + SetbackMetres);
            if (along % (BlockMetres + TrackMetres) > BlockMetres)
            {
                return false;
            }

            if ((x - serviceX) * (x - serviceX) + (z - serviceZ) * (z - serviceZ) < clearance2)
            {
                return false;
            }

            // The whole table inside the fence, the perimeter track clear.
            for (int k = 0; k < 4; k++)
            {
                double cx = x + ((k & 1) == 0 ? -halfWidth : halfWidth), cz = z + ((k & 2) == 0 ? -halfDepth : halfDepth);
                if (!Contains(xs, zs, cx, cz) || DistanceToOutline(xs, zs, cx, cz, out _, out _) < SetbackMetres)
                {
                    return false;
                }
            }

            for (int k = 0; k < 5; k++)
            {
                double cx = k == 4 ? x : x + ((k & 1) == 0 ? -halfWidth : halfWidth);
                double cz = k == 4 ? z : z + ((k & 2) == 0 ? -halfDepth : halfDepth);
                SolarGround g = ground(cx, cz);
                if (g == SolarGround.Protected)
                {
                    layout.Protected++;
                    return false;
                }

                if (g != SolarGround.Open)
                {
                    layout.Blocked++;
                    return false;
                }
            }

            Slope(x, z, towardSun, height, out double slope, out double toward);
            if (slope > MaxSlopeDegrees)
            {
                layout.Steep++;
                return false;
            }

            if (toward < -MaxFacingAwayDegrees)
            {
                layout.FacingAway++;
                return false;
            }

            return true;
        }

        /// <summary>The ground's slope at a point and its part towards the sun (falling towards the equator), degrees.</summary>
        public static void Slope(double x, double z, double towardSun, Func<double, double, double> height, out double slopeDegrees, out double towardSunDegrees)
        {
            const double h = 2.0;
            double gx = (height(x + h, z) - height(x - h, z)) / (2.0 * h);
            double gz = (height(x, z + h) - height(x, z - h)) / (2.0 * h);
            slopeDegrees = Astronomy.Deg(Math.Atan(Math.Sqrt(gx * gx + gz * gz)));
            // Ground falling towards the equator faces the sun: the gradient points away from it.
            towardSunDegrees = Astronomy.Deg(Math.Atan(-gz * towardSun));
        }

        /// <summary>The site's mean slope towards the sun over its open ground, degrees, sampled on a 10 m grid.</summary>
        static double MeanSlopeTowardSun(IReadOnlyList<double> xs, IReadOnlyList<double> zs, double minX, double maxX, double minZ, double maxZ, double towardSun,
            Func<double, double, double> height, Func<double, double, SolarGround> ground)
        {
            double step = Math.Max(10.0, Math.Sqrt((maxX - minX) * (maxZ - minZ) / 4000.0));
            double sum = 0.0;
            int n = 0;
            for (double z = minZ + step * 0.5; z < maxZ; z += step)
            {
                for (double x = minX + step * 0.5; x < maxX; x += step)
                {
                    if (!Contains(xs, zs, x, z) || ground(x, z) != SolarGround.Open)
                    {
                        continue;
                    }

                    Slope(x, z, towardSun, height, out double slope, out double toward);
                    if (slope <= MaxSlopeDegrees && toward >= -MaxFacingAwayDegrees)
                    {
                        sum += toward;
                        n++;
                    }
                }
            }

            return n > 0 ? sum / n : 0.0;
        }

        // ------------------------------------------------------------ output

        /// <summary>
        /// What the panels give now, thousandths of their peak, as AC at the
        /// transformer: the sun's light on the tilted panels (the direct beam
        /// at its angle of incidence, the sky's diffuse light, the ground's
        /// reflection), the direct beam cut where the row in front shades the
        /// panels when the sun is low, times the <see cref="PerformanceRatio"/>.
        /// Global light on the level from <see cref="WeatherEffects.SolarIrradiance"/>;
        /// cloud turns direct light into diffuse. Zero at night.
        /// </summary>
        public static int OutputPermille(double sunAzimuthDegrees, double sunElevationDegrees, double cloudCover,
            double tiltDegrees, double panelAzimuthDegrees, double pitchMetres, double collectorMetres)
        {
            if (sunElevationDegrees <= 0.0)
            {
                return 0;
            }

            double cloud = Clamp(cloudCover, 0.0, 1.0);
            double global = WeatherEffects.SolarIrradiance(sunElevationDegrees, (float)cloud);
            if (global <= 0.0)
            {
                return 0;
            }

            double el = Astronomy.Rad(sunElevationDegrees), tilt = Astronomy.Rad(tiltDegrees);
            double relative = Astronomy.Rad(sunAzimuthDegrees - panelAzimuthDegrees);
            double diffuseShare = Clamp(0.15 + 0.8 * cloud, 0.0, 1.0);
            double beamLevel = global * (1.0 - diffuseShare);
            double beamNormal = beamLevel / Math.Max(0.05, Math.Sin(el));
            double incidence = Math.Sin(el) * Math.Cos(tilt) + Math.Cos(el) * Math.Sin(tilt) * Math.Cos(relative);
            double beam = beamNormal * Math.Max(0.0, incidence) * (1.0 - ShadedShare(el, relative, tilt, pitchMetres, collectorMetres));
            double diffuse = global * diffuseShare * (1.0 + Math.Cos(tilt)) * 0.5;
            double reflected = global * GroundAlbedo * (1.0 - Math.Cos(tilt)) * 0.5;
            double onPanel = beam + diffuse + reflected;
            return (int)Math.Round(Clamp(onPanel / 1000.0 * PerformanceRatio, 0.0, 1.0) * 1000.0);
        }

        /// <summary>
        /// Share of a row the row in front shades from the direct beam: none
        /// while the sun is high enough in the plane across the rows (its
        /// profile angle), all of it at sunrise and sunset.
        /// </summary>
        public static double ShadedShare(double elevationRad, double relativeAzimuthRad, double tiltRad, double pitchMetres, double collectorMetres)
        {
            double across = Math.Cos(relativeAzimuthRad);
            if (across <= 1e-6 || collectorMetres <= 0.0)
            {
                return 0.0;   // the sun is behind the panels: the rows in front cast nothing on them
            }

            double profile = Math.Atan(Math.Tan(elevationRad) / across);
            double share = 1.0 - pitchMetres / collectorMetres * Math.Sin(profile) / Math.Max(1e-6, Math.Sin(profile + tiltRad));
            return Clamp(share, 0.0, 1.0);
        }

        static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
