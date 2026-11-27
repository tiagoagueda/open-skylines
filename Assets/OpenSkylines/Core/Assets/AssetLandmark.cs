using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// Where an asset stands in the real world (<c>[location]</c> in asset.toml):
    /// a landmark, a real bridge, a real transmitter. When a map is made from a
    /// real place that holds the point, the game places the asset there by itself
    /// (<see cref="TryToMap"/>), at true 1:1 scale like everything else.
    /// <code>
    /// [location]
    /// latitude = 38.7272065    # WGS 84 degrees, north positive
    /// longitude = -9.1890835   # WGS 84 degrees, east positive
    /// heading_deg = 0.0        # optional: which way the model's front (+Z) faces, clockwise from north
    /// elevation_m = 187.0      # optional: ground height above sea level, for reference
    /// osm = "node/1165292664"  # optional: the OpenStreetMap object it stands for
    /// </code>
    /// </summary>
    public sealed class AssetLocation
    {
        /// <summary>Metres in a degree of latitude. The same number the map importer uses (GeoElevationSource.MetresPerDegree); a test keeps them equal.</summary>
        public const double MetresPerDegree = 111_320.0;

        public double Latitude;
        public double Longitude;
        /// <summary>Degrees clockwise from north that the model's front faces; NaN when the file does not say (placed facing north).</summary>
        public double HeadingDegrees = double.NaN;
        /// <summary>Ground height above sea level at the spot, metres; NaN when not given. For reference only: the asset stands on the map's own terrain.</summary>
        public double ElevationMetres = double.NaN;
        /// <summary>OpenStreetMap reference such as "node/1165292664" or "way/123"; empty when none.</summary>
        public string Osm = string.Empty;

        public bool IsValid => Latitude >= -90 && Latitude <= 90 && Longitude >= -180 && Longitude <= 180;

        /// <summary>The heading to place the asset with: the file's, or north.</summary>
        public double Heading => double.IsNaN(HeadingDegrees) ? 0 : HeadingDegrees;

        /// <summary>
        /// Map position (x east, z north, metres from the map's centre) of the
        /// point on a map centred on (<paramref name="centreLatitude"/>,
        /// <paramref name="centreLongitude"/>). The same projection the map
        /// importer gives water and land use (local equirectangular, x scaled by
        /// the cosine of the point's latitude), so a landmark lands on the
        /// terrain and OSM features that surround it in reality.
        /// </summary>
        public (double X, double Z) ToMap(double centreLatitude, double centreLongitude)
        {
            double z = (Latitude - centreLatitude) * MetresPerDegree;
            double x = (Longitude - centreLongitude) * MetresPerDegree * Math.Cos(Latitude * Math.PI / 180.0);
            return (x, z);
        }

        /// <summary>
        /// The map position when the point lies on a geographic map of the given
        /// size (centred on the origin) with <paramref name="margin"/> metres to
        /// spare at the edges; false when it is off the map or the map is not
        /// geographic (NaN centre).
        /// </summary>
        public bool TryToMap(double centreLatitude, double centreLongitude, double width, double length, double margin, out double x, out double z)
        {
            x = z = 0;
            if (!IsValid || double.IsNaN(centreLatitude) || double.IsNaN(centreLongitude))
            {
                return false;
            }

            (x, z) = ToMap(centreLatitude, centreLongitude);
            return Math.Abs(x) <= width / 2 - margin && Math.Abs(z) <= length / 2 - margin;
        }
    }

    /// <summary>What a broadcast service carries.</summary>
    public enum BroadcastKind
    {
        /// <summary>Digital terrestrial television (DVB-T/T2), UHF.</summary>
        Tv,
        /// <summary>FM radio (VHF band II) and DAB.</summary>
        Radio,
        /// <summary>Mobile phone and data (macro cells).</summary>
        Mobile,
    }

    /// <summary>One service a transmitter gives: how far it reaches and how much it carries.</summary>
    public struct BroadcastService
    {
        public BroadcastKind Kind;
        /// <summary>Designed service radius over open ground, km.</summary>
        public double RangeKm;
        /// <summary>Effective radiated power per channel, kW (0 when not given).</summary>
        public double ErpKw;
        /// <summary>TV multiplexes, radio stations or mobile operators carried.</summary>
        public int Channels;

        public bool IsSet => RangeKm > 0 || ErpKw > 0 || Channels > 0;
    }

    /// <summary>
    /// A transmitter's services (<c>[broadcast]</c> in asset.toml): TV, radio
    /// and mobile, each with a range. The simulation does not draw coverage yet;
    /// it is described now so towers, masts and landmarks carry real figures
    /// when it does (docs/ASSETS.md, "Landmarks and broadcasting").
    /// <code>
    /// [broadcast]
    /// antenna_height_m = 170.0   # highest transmitting antenna above the ground
    /// tv_range_km = 60.0
    /// tv_erp_kw = 50.0
    /// tv_channels = 1
    /// radio_range_km = 70.0
    /// radio_erp_kw = 20.0
    /// radio_stations = 10
    /// mobile_range_km = 6.0
    /// mobile_operators = 3
    /// </code>
    /// </summary>
    public sealed class BroadcastSpec
    {
        /// <summary>Height of a typical rooftop receiving aerial, metres.</summary>
        public const double ReceiverHeightMetres = 10;
        /// <summary>Height of a phone in the hand, metres.</summary>
        public const double HandsetHeightMetres = 1.5;
        /// <summary>Radio horizon constant with the usual 4/3 Earth radius for refraction, km per √m.</summary>
        public const double HorizonKmPerRootMetre = 4.12;

        public double AntennaHeightMetres;
        public BroadcastService Tv = new BroadcastService { Kind = BroadcastKind.Tv };
        public BroadcastService Radio = new BroadcastService { Kind = BroadcastKind.Radio };
        public BroadcastService Mobile = new BroadcastService { Kind = BroadcastKind.Mobile };

        public bool IsSet => AntennaHeightMetres > 0 || Tv.IsSet || Radio.IsSet || Mobile.IsSet;

        public IEnumerable<BroadcastService> Services
        {
            get
            {
                if (Tv.IsSet) yield return Tv;
                if (Radio.IsSet) yield return Radio;
                if (Mobile.IsSet) yield return Mobile;
            }
        }

        public BroadcastService this[BroadcastKind kind] => kind switch
        {
            BroadcastKind.Tv => Tv,
            BroadcastKind.Radio => Radio,
            _ => Mobile,
        };

        /// <summary>
        /// Line-of-sight radio horizon between an antenna and a receiver, km:
        /// 4.12 (√h1 + √h2) with heights in metres above the ground between them.
        /// </summary>
        public static double RadioHorizonKm(double antennaMetres, double receiverMetres) =>
            HorizonKmPerRootMetre * (Math.Sqrt(Math.Max(0, antennaMetres)) + Math.Sqrt(Math.Max(0, receiverMetres)));

        /// <summary>
        /// How far a service reaches from a tower standing <paramref name="siteAboveSurroundingsMetres"/>
        /// above the land around it (a hilltop): its designed range, cut to the radio horizon.
        /// </summary>
        public double EffectiveRangeKm(BroadcastKind kind, double siteAboveSurroundingsMetres = 0)
        {
            BroadcastService s = this[kind];
            if (s.RangeKm <= 0)
            {
                return 0;
            }

            double receiver = kind == BroadcastKind.Mobile ? HandsetHeightMetres : ReceiverHeightMetres;
            return Math.Min(s.RangeKm, RadioHorizonKm(AntennaHeightMetres + Math.Max(0, siteAboveSurroundingsMetres), receiver));
        }

        /// <summary>Whether a point <paramref name="distanceKm"/> from the tower gets the service.</summary>
        public bool Covers(BroadcastKind kind, double distanceKm, double siteAboveSurroundingsMetres = 0) =>
            distanceKm >= 0 && distanceKm <= EffectiveRangeKm(kind, siteAboveSurroundingsMetres);
    }
}

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a light on an asset is: a lamp that glows warm at night, or a red aviation beacon that flashes.</summary>
    public enum AssetLightKind : byte
    {
        Warm,
        Beacon,
    }

    /// <summary>
    /// A light on an asset ([lights] in asset.toml), in the model's axes:
    /// drawn as a glowing halo at night, so lamps and beacons show from afar.
    /// The lamp heads themselves glow through their material (named
    /// <c>light_*</c> or <c>beacon_*</c>).
    /// <code>
    /// [lights]
    /// warm = [[11.5, 92.0, -1100.0], ...]    # street lamps, floodlights
    /// beacon = [[12.2, 192.0, -506.4], ...]  # aviation obstruction lights
    /// </code>
    /// </summary>
    public readonly struct AssetLight
    {
        public readonly float X, Y, Z;
        public readonly AssetLightKind Kind;

        public AssetLight(float x, float y, float z, AssetLightKind kind)
        {
            X = x;
            Y = y;
            Z = z;
            Kind = kind;
        }
    }

    /// <summary>
    /// A structure that carries traffic ([structure] in asset.toml): its real
    /// speed limits, km/h; 0 where it sets none. The limit becomes that of the
    /// lanes across it when traffic runs over it (#34), and god mode may change
    /// it; the advisory speed is what drivers are asked to keep (a bridge in
    /// wind), below the limit. With <c>datum = "sea"</c> the model's heights are
    /// above sea level: it stands on the map's sea level, not on the ground under
    /// its origin, which for a bridge is a river bed and for a viaduct a slope
    /// (so a bridge and its approach viaduct, two assets, meet at one level).
    /// <code>
    /// [structure]
    /// road_speed_kmh = 70
    /// road_advisory_speed_kmh = 40
    /// rail_speed_kmh = 90
    /// datum = "sea"
    /// </code>
    /// </summary>
    public sealed class StructureSpec
    {
        public const string SeaDatumName = "sea";
        public const string GroundDatumName = "ground";

        public double RoadSpeedKmh;
        public double RoadAdvisorySpeedKmh;
        public double RailSpeedKmh;
        /// <summary>The model's heights are above sea level (<c>datum = "sea"</c>) rather than above the ground at its origin.</summary>
        public bool SeaDatum;

        public bool IsSet => RoadSpeedKmh > 0 || RoadAdvisorySpeedKmh > 0 || RailSpeedKmh > 0 || SeaDatum;

        /// <summary>
        /// The height a placed asset's origin stands at: the ground under it, or
        /// the map's sea level for a structure whose heights are above sea level.
        /// </summary>
        public static float BaseHeight(AssetDefinition asset, float ground, float seaLevel) =>
            asset != null && asset.Structure != null && asset.Structure.SeaDatum ? seaLevel : ground;
    }
}
