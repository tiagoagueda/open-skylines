using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Setup
{
    /// <summary>
    /// Web Mercator maths for the place picker: latitude and longitude to the
    /// pixel grid of standard 256-pixel map tiles (the "slippy map" scheme
    /// used by OpenStreetMap), and ground distances on the WGS84 ellipsoid
    /// near a point, to turn a rectangle drawn on the map into metres.
    /// </summary>
    public static class WebMercator
    {
        public const int TileSize = 256;
        public const double MaxLatitude = 85.05112878;

        /// <summary>Global pixel position of a point at a zoom level (x east, y south).</summary>
        public static double2 ToPixel(double latitude, double longitude, double zoom)
        {
            double scale = TileSize * math.pow(2.0, zoom);
            double lat = math.clamp(latitude, -MaxLatitude, MaxLatitude) * math.PI_DBL / 180.0;
            double x = (longitude + 180.0) / 360.0 * scale;
            double y = (1.0 - math.log(math.tan(lat) + 1.0 / math.cos(lat)) / math.PI_DBL) / 2.0 * scale;
            return new double2(x, y);
        }

        /// <summary>Latitude (x) and longitude (y, wrapped to [-180, 180), issue #531) of a global pixel position, which may lie a turn or more east or west.</summary>
        public static double2 ToLatLon(double2 pixel, double zoom)
        {
            double scale = TileSize * math.pow(2.0, zoom);
            double longitude = Core.Terrain.Import.Longitudes.Wrap(pixel.x / scale * 360.0 - 180.0);
            double n = math.PI_DBL - 2.0 * math.PI_DBL * pixel.y / scale;
            double latitude = 180.0 / math.PI_DBL * math.atan(0.5 * (math.exp(n) - math.exp(-n)));
            return new double2(latitude, longitude);
        }

        /// <summary>Metres per degree of latitude and of longitude at a latitude (WGS84).</summary>
        public static double2 MetresPerDegree(double latitude)
        {
            double phi = latitude * math.PI_DBL / 180.0;
            double perLat = 111132.92 - 559.82 * math.cos(2 * phi) + 1.175 * math.cos(4 * phi) - 0.0023 * math.cos(6 * phi);
            double perLon = 111412.84 * math.cos(phi) - 93.5 * math.cos(3 * phi) + 0.118 * math.cos(5 * phi);
            return new double2(perLat, math.max(perLon, 1.0));
        }

        /// <summary>Ground metres per screen pixel at a latitude and zoom.</summary>
        public static double MetresPerPixel(double latitude, double zoom) =>
            40_075_016.686 * math.cos(math.clamp(latitude, -MaxLatitude, MaxLatitude) * math.PI_DBL / 180.0) / (TileSize * math.pow(2.0, zoom));

        /// <summary>
        /// The rectangle with corners <paramref name="a"/> and <paramref name="b"/>
        /// (latitude, longitude) as a centre and a width and length in metres.
        /// </summary>
        /// <remarks>The rectangle is the narrower way round: corners at 179.9 and -179.9 make one across the antimeridian,
        /// and the centre longitude is wrapped to [-180, 180) (issue #531).</remarks>
        public static void RectangleToArea(double2 a, double2 b, out double centreLatitude, out double centreLongitude, out double width, out double length)
        {
            centreLatitude = (a.x + b.x) * 0.5;
            double span = Core.Terrain.Import.Longitudes.Difference(a.y, b.y);
            centreLongitude = Core.Terrain.Import.Longitudes.Wrap(a.y + span * 0.5);
            double2 perDegree = MetresPerDegree(centreLatitude);
            width = Math.Abs(span) * perDegree.y;
            length = Math.Abs(a.x - b.x) * perDegree.x;
        }

        /// <summary>Corners (south-west, north-east) of an area given by its centre and size in metres.</summary>
        public static void AreaToRectangle(double centreLatitude, double centreLongitude, double width, double length, out double2 southWest, out double2 northEast)
        {
            double2 perDegree = MetresPerDegree(centreLatitude);
            double halfLat = length * 0.5 / perDegree.x;
            double halfLon = width * 0.5 / perDegree.y;
            southWest = new double2(centreLatitude - halfLat, centreLongitude - halfLon);
            northEast = new double2(centreLatitude + halfLat, centreLongitude + halfLon);
        }
    }
}
