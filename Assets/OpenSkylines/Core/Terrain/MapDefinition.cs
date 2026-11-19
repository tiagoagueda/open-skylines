using System;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// Size and resolution of a map. Maps are rectangles of any ratio (a 50 km by
    /// 3 km valley is as valid as a 200 km square), centred on the world origin:
    /// X runs from -Width/2 to Width/2 and Z from -Length/2 to Length/2.
    ///
    /// Heights are sampled on a regular grid every <see cref="CellSize"/> metres.
    /// Part of the save format.
    /// </summary>
    [Serializable]
    public struct MapDefinition
    {
        /// <summary>Largest side the game supports, in metres.</summary>
        public const float MaxSide = 200_000f;

        /// <summary>Extent along X, in metres. A multiple of CellSize.</summary>
        public float Width;

        /// <summary>Extent along Z, in metres. A multiple of CellSize.</summary>
        public float Length;

        /// <summary>Distance between height samples, in metres.</summary>
        public float CellSize;

        /// <summary>Height of the sea surface, in metres. Land below it is under water.</summary>
        public float SeaLevel;

        /// <summary>Geographic centre of the map for maps made from real data; NaN for invented maps.</summary>
        public double CentreLatitude;
        public double CentreLongitude;

        /// <summary>The tide around the mean sea level.</summary>
        public Tide Tide;

        /// <summary>Stored heights are HeightOffset + raw * HeightStep, raw being a 16-bit value.</summary>
        public float HeightOffset;
        public float HeightStep;

        public static MapDefinition Create(float width, float length, float cellSize = 8f, float seaLevel = 0f)
        {
            if (cellSize <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(cellSize));
            }

            width = math.clamp(width, cellSize * 2f, MaxSide);
            length = math.clamp(length, cellSize * 2f, MaxSide);
            return new MapDefinition
            {
                // Round to whole cells so samples land exactly on both edges.
                Width = math.round(width / cellSize) * cellSize,
                Length = math.round(length / cellSize) * cellSize,
                CellSize = cellSize,
                SeaLevel = seaLevel,
                CentreLatitude = double.NaN,
                CentreLongitude = double.NaN,
                Tide = Tide.None,
                // 0.1 m steps from -500 m to about 6050 m covers almost every place people build.
                HeightOffset = -500f,
                HeightStep = 0.1f,
            };
        }

        public readonly float HalfWidth => Width * 0.5f;
        public readonly float HalfLength => Length * 0.5f;

        /// <summary>Corner with the smallest X and Z.</summary>
        public readonly float2 Min => new float2(-HalfWidth, -HalfLength);
        public readonly float2 Max => new float2(HalfWidth, HalfLength);

        /// <summary>Height samples along X and Z at full resolution (level 0).</summary>
        public readonly int SamplesX => (int)math.round(Width / CellSize) + 1;
        public readonly int SamplesZ => (int)math.round(Length / CellSize) + 1;

        public readonly bool IsGeographic => !double.IsNaN(CentreLatitude) && !double.IsNaN(CentreLongitude);

        public readonly bool Contains(float2 xz) => math.all(xz >= Min) && math.all(xz <= Max);

        public readonly float2 Clamp(float2 xz) => math.clamp(xz, Min, Max);

        /// <summary>
        /// Whether a water surface height is the open sea (stored at mean sea
        /// level, moving with the tide) rather than a river or lake with its own level.
        /// </summary>
        public readonly bool IsTidal(float surface) => !float.IsNaN(surface) && math.abs(surface - SeaLevel) < HeightStep * 0.6f;

        public readonly ushort Encode(float height) =>
            (ushort)math.clamp(math.round((height - HeightOffset) / HeightStep), 0f, 65535f);

        public readonly float Decode(ushort raw) => HeightOffset + raw * HeightStep;
    }
}
