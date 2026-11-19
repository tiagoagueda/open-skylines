using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// Tide constants for coasts worldwide, shipped with the game
    /// (Resources/Data/tides_eot20.bytes): the five main constituents at ocean
    /// points next to land every 0.25 degrees, derived from EOT20 by
    /// Tools/tides/build_tide_table.py.
    ///
    /// EOT20: Hart-Davis, M., Piccioni, G., Dettmering, D., Schwatke, C.,
    /// Passaro, M., Seitz, F. (2021). EOT20 - A global Empirical Ocean Tide
    /// model from multi-mission satellite altimetry. SEANOE.
    /// https://doi.org/10.17882/79489 (CC BY 4.0).
    /// </summary>
    public sealed class TideTable
    {
        public const string Attribution =
            "Tides: EOT20, Hart-Davis et al. (2021), DGFI-TUM, doi:10.17882/79489, CC BY 4.0.";

        const string ResourcePath = "Data/tides_eot20";

        readonly short[] m_Lat;
        readonly short[] m_Lon;
        readonly ushort[] m_Values; // per point: 5 x (amplitude mm, phase centi-degrees)

        public int Count => m_Lat.Length;

        TideTable(short[] lat, short[] lon, ushort[] values)
        {
            m_Lat = lat;
            m_Lon = lon;
            m_Values = values;
        }

        static TideTable s_Shipped;

        /// <summary>The table that ships with the game, or null if it is missing.</summary>
        public static TideTable Shipped
        {
            get
            {
                if (s_Shipped == null)
                {
                    var asset = Resources.Load<TextAsset>(ResourcePath);
                    if (asset != null)
                    {
                        s_Shipped = Read(asset.bytes);
                    }
                }

                return s_Shipped;
            }
        }

        public static TideTable Read(byte[] compressed)
        {
            using var input = new MemoryStream(compressed);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            using var reader = new BinaryReader(inflate);
            if (reader.ReadUInt32() != 0x4454534F) // "OSTD"
            {
                throw new InvalidDataException("Not a tide table.");
            }

            reader.ReadUInt32(); // version
            int count = reader.ReadInt32();
            var lat = new short[count];
            var lon = new short[count];
            var values = new ushort[count * 10];
            for (int i = 0; i < count; i++)
            {
                lat[i] = reader.ReadInt16();
                lon[i] = reader.ReadInt16();
                for (int k = 0; k < 10; k++)
                {
                    values[i * 10 + k] = reader.ReadUInt16();
                }
            }

            return new TideTable(lat, lon, values);
        }

        /// <summary>
        /// The tide at the table point nearest to a place, if one is within
        /// maxKilometres (inland places further from the sea get no tide).
        /// </summary>
        public bool TryGet(double latitude, double longitude, double maxKilometres, out Tide tide, out double distanceKm)
        {
            tide = Tide.None;
            distanceKm = double.MaxValue;
            int best = -1;
            double cosLat = Math.Cos(latitude * Math.PI / 180.0);
            for (int i = 0; i < m_Lat.Length; i++)
            {
                double dLat = m_Lat[i] / 100.0 - latitude;
                double dLon = m_Lon[i] / 100.0 - longitude;
                if (dLon > 180) dLon -= 360;
                if (dLon < -180) dLon += 360;
                double km = 111.32 * Math.Sqrt(dLat * dLat + dLon * dLon * cosLat * cosLat);
                if (km < distanceKm)
                {
                    distanceKm = km;
                    best = i;
                }
            }

            if (best < 0 || distanceKm > maxKilometres)
            {
                return false;
            }

            float A(int k) => m_Values[best * 10 + 2 * k] / 1000f;
            float G(int k) => m_Values[best * 10 + 2 * k + 1] / 100f;
            tide = new Tide
            {
                NeapFraction = 0.5f,
                M2Amplitude = A(0), M2Phase = G(0),
                S2Amplitude = A(1), S2Phase = G(1),
                N2Amplitude = A(2), N2Phase = G(2),
                K1Amplitude = A(3), K1Phase = G(3),
                O1Amplitude = A(4), O1Phase = G(4),
            };
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Shipped = null;
    }
}
