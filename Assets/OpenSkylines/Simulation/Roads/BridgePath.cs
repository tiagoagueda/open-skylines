using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// A road's profile as a path for bridge design: points sampled evenly in
    /// the curve parameter (as <see cref="RoadGrading.CurveProfile"/> and
    /// <see cref="RoadGrading.ConstantProfile"/> do), with the distance along
    /// the road to each. Converts between metres along the road and the curve
    /// parameter, and gives the stations the designer reads.
    /// </summary>
    public sealed class BridgePath
    {
        public readonly float3[] Points;
        public readonly float[] Along;

        public BridgePath(float3[] points)
        {
            Points = points;
            Along = new float[points.Length];
            for (int k = 1; k < points.Length; k++)
            {
                Along[k] = Along[k - 1] + math.distance(points[k].xz, points[k - 1].xz);
            }
        }

        public float Length => Along.Length > 0 ? Along[Along.Length - 1] : 0f;

        /// <summary>Metres along the road at a curve parameter.</summary>
        public float AlongAt(float t)
        {
            if (Points.Length < 2) return 0f;
            float index = math.saturate(t) * (Points.Length - 1);
            int k = math.min((int)index, Points.Length - 2);
            return math.lerp(Along[k], Along[k + 1], index - k);
        }

        /// <summary>The curve parameter at a distance along the road.</summary>
        public float TAt(float along)
        {
            if (Points.Length < 2) return 0f;
            int k = Segment(along);
            float run = Along[k + 1] - Along[k];
            float f = run > 1e-5f ? math.saturate((along - Along[k]) / run) : 0f;
            return (k + f) / (Points.Length - 1);
        }

        /// <summary>The point of the road (with its height) at a distance along it.</summary>
        public float3 PositionAt(float along)
        {
            if (Points.Length < 2) return Points.Length == 1 ? Points[0] : float3.zero;
            int k = Segment(along);
            float run = Along[k + 1] - Along[k];
            float f = run > 1e-5f ? math.saturate((along - Along[k]) / run) : 0f;
            return math.lerp(Points[k], Points[k + 1], f);
        }

        /// <summary>The road's direction on the ground plane at a distance along it.</summary>
        public float3 DirectionAt(float along)
        {
            if (Points.Length < 2) return new float3(0f, 0f, 1f);
            int k = Segment(along);
            float3 d = Points[k + 1] - Points[k];
            return math.normalizesafe(new float3(d.x, 0f, d.z), new float3(0f, 0f, 1f));
        }

        int Segment(float along)
        {
            int lo = 0, hi = Along.Length - 1;
            if (along <= Along[0]) return 0;
            if (along >= Along[hi]) return hi - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (Along[mid] <= along) lo = mid;
                else hi = mid;
            }

            return lo;
        }

        /// <summary>
        /// Stations for the bridge designer: the road's height, the ground (the bed,
        /// under water) and the water surface, at its highest tide where the sea comes in.
        /// Where the road runs below the ground (in a cutting or a tunnel, under the
        /// bed where it passes under water) the water above it is not the bridge's.
        /// </summary>
        public BridgeStation[] Stations(TerrainMap map)
        {
            var stations = new BridgeStation[Points.Length];
            for (int k = 0; k < Points.Length; k++)
            {
                float2 xz = Points[k].xz;
                float ground = map != null ? map.HeightAt(xz) : 0f;
                float water = float.NaN;
                if (map != null && Points[k].y >= ground)
                {
                    water = map.WaterSurfaceAt(xz);
                    if (map.Definition.IsTidal(water))
                    {
                        water += map.Definition.Tide.MaxRise;
                    }
                }

                stations[k] = new BridgeStation(Along[k], Points[k].y, ground, water);
            }

            return stations;
        }
    }
}
