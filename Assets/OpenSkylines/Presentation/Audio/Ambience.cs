using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// The looping background sounds, mixed by what the camera sees. Each has
    /// the sound id <c>ambience.&lt;name in lower case&gt;</c> and may have a
    /// <c>ambience.&lt;name&gt;.detail</c> sound played now and then on top (a
    /// gull, a bird, a horn). The numbers are not saved anywhere; new layers go
    /// at the end.
    /// </summary>
    public enum AmbienceLayer
    {
        Wind,
        Sea,
        /// <summary>Rivers and lakes.</summary>
        Water,
        /// <summary>Birds and leaves, by day.</summary>
        Birds,
        /// <summary>Crickets and frogs, at night.</summary>
        Insects,
        /// <summary>People in the streets.</summary>
        Crowd,
        Traffic,
        Industry,
        /// <summary>Rain and sleet; its detail sound is thunder, heard in storms.</summary>
        Rain,
    }

    /// <summary>What the city is doing at a place, for the ambience. Filled in by the systems that know.</summary>
    public interface ICityActivity
    {
        /// <summary>People outdoors near a place, 0 (nobody) to 1 (a busy shopping street).</summary>
        float People(float2 xz, in AmbienceContext context);

        /// <summary>Vehicles moving near a place, 0 to 1 (a jammed avenue).</summary>
        float Vehicles(float2 xz, in AmbienceContext context);
    }

    /// <summary>Adds what can be heard at a place to <c>levels</c> (indexed by <see cref="AmbienceLayer"/>, each 0 to 1).</summary>
    public interface IAmbienceSource
    {
        void Listen(float2 xz, in AmbienceContext context, float[] levels);
    }

    /// <summary>Things every ambience source may need while listening.</summary>
    public readonly struct AmbienceContext
    {
        public readonly TerrainMap Map;

        /// <summary>Hour of the day, 0 to 24, in game time.</summary>
        public readonly float Hour;

        /// <summary>Rain or sleet falling, mm per hour (0 when dry, or with no weather).</summary>
        public readonly float RainRate;

        /// <summary>Wind 10 m above the ground, m/s, or NaN when there is no weather (then a mild breeze is assumed).</summary>
        public readonly float WindSpeed;

        public AmbienceContext(TerrainMap map, float hour, float rainRate = 0f, float windSpeed = float.NaN)
        {
            Map = map;
            Hour = hour;
            RainRate = rainRate;
            WindSpeed = windSpeed;
        }

        /// <summary>0 when dry, 1 in a downpour (8 mm an hour or more).</summary>
        public float Raininess => math.saturate(math.sqrt(math.max(0f, RainRate) / 8f));

        /// <summary>1 in full daylight, 0 at night, with an hour of dawn and dusk.</summary>
        public float Daylight => math.saturate(math.min(Hour - 5.5f, 20.5f - Hour));

        /// <summary>
        /// How busy the roads are at this hour, 0.15 at night to 1 in the
        /// morning and evening rush, from typical urban traffic counts.
        /// </summary>
        public float TrafficByHour
        {
            get
            {
                float morning = math.exp(-math.square((Hour - 8f) / 1.5f));
                float evening = math.exp(-math.square((Hour - 18f) / 2f));
                float day = math.saturate(math.min(Hour - 6f, 22f - Hour) / 2f);
                return math.saturate(0.15f + 0.5f * day + 0.35f * math.max(morning, evening));
            }
        }
    }

    /// <summary>
    /// Where systems plug into the ambience. The built-in sources read the map
    /// (water, height), the land-use plan and the road network; until people and
    /// traffic exist, <see cref="Activity"/> estimates them from the plan and the
    /// roads (<see cref="PlannedActivity"/>). The people and traffic systems
    /// replace it with real counts.
    /// </summary>
    public static class AmbienceSources
    {
        static readonly List<IAmbienceSource> s_Extra = new List<IAmbienceSource>();

        /// <summary>People and vehicles at a place. Replace the stand-in when the real data exists.</summary>
        public static ICityActivity Activity { get; set; } = new PlannedActivity();

        /// <summary>Road density near places, kept up to date by the ambience player from the road network.</summary>
        public static RoadDensityGrid Roads { get; } = new RoadDensityGrid();

        /// <summary>Extra sources (a stadium, an airport) heard on top of the built-in ones.</summary>
        public static IReadOnlyList<IAmbienceSource> Extra => s_Extra;

        public static void Register(IAmbienceSource source)
        {
            if (!s_Extra.Contains(source)) s_Extra.Add(source);
        }

        public static void Unregister(IAmbienceSource source) => s_Extra.Remove(source);

        /// <summary>The built-in sources followed by the registered ones.</summary>
        public static IEnumerable<IAmbienceSource> All()
        {
            yield return TerrainAmbience.Instance;
            yield return LandUseAmbience.Instance;
            yield return ActivityAmbience.Instance;
            foreach (IAmbienceSource s in s_Extra) yield return s;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Extra.Clear();
            Activity = new PlannedActivity();
            Roads.Clear();
        }
    }

    /// <summary>Sea, rivers and lakes from the map's water.</summary>
    public sealed class TerrainAmbience : IAmbienceSource
    {
        public static readonly TerrainAmbience Instance = new TerrainAmbience();

        public void Listen(float2 xz, in AmbienceContext context, float[] levels)
        {
            TerrainMap map = context.Map;
            if (map == null || !map.Definition.Contains(xz))
            {
                return;
            }

            float surface = map.WaterSurfaceAt(xz);
            if (float.IsNaN(surface) || surface <= map.HeightAt(xz) + 0.05f)
            {
                return;
            }

            levels[map.Definition.IsTidal(surface) ? (int)AmbienceLayer.Sea : (int)AmbienceLayer.Water] += 1f;
        }
    }

    /// <summary>Nature and industry from the land-use plan.</summary>
    public sealed class LandUseAmbience : IAmbienceSource
    {
        public static readonly LandUseAmbience Instance = new LandUseAmbience();

        public void Listen(float2 xz, in AmbienceContext context, float[] levels)
        {
            TerrainMap map = context.Map;
            if (map == null || !map.Definition.Contains(xz) || levels[(int)AmbienceLayer.Sea] > 0f || levels[(int)AmbienceLayer.Water] > 0f)
            {
                return;
            }

            var use = (LandUse)map.LandUsePlan.At(xz);
            float nature = use switch
            {
                LandUse.Natural => 1f,
                LandUse.Protected => 1f,
                LandUse.Park => 0.7f,
                LandUse.Agricultural => 0.6f,
                LandUse.Unplanned => 0.8f,
                LandUse.Residential => 0.25f,
                _ => 0.05f,
            };

            // Roads scare the birds away.
            nature *= 1f - 0.7f * AmbienceSources.Roads.Density(xz);
            float day = context.Daylight;
            nature *= 1f - 0.8f * context.Raininess;
            levels[(int)AmbienceLayer.Birds] += nature * day;
            levels[(int)AmbienceLayer.Insects] += nature * (1f - day);

            levels[(int)AmbienceLayer.Industry] += use switch
            {
                LandUse.IndustrialHeavy => 1f,
                LandUse.IndustrialLight => 0.45f,
                LandUse.Transport => 0.25f,
                _ => 0f,
            };
        }
    }

    /// <summary>Crowds and traffic from <see cref="AmbienceSources.Activity"/>.</summary>
    public sealed class ActivityAmbience : IAmbienceSource
    {
        public static readonly ActivityAmbience Instance = new ActivityAmbience();

        public void Listen(float2 xz, in AmbienceContext context, float[] levels)
        {
            ICityActivity activity = AmbienceSources.Activity;
            if (activity == null || context.Map == null || !context.Map.Definition.Contains(xz))
            {
                return;
            }

            // People stay indoors in the rain.
            levels[(int)AmbienceLayer.Crowd] += math.saturate(activity.People(xz, context)) * (1f - 0.6f * context.Raininess);
            levels[(int)AmbienceLayer.Traffic] += math.saturate(activity.Vehicles(xz, context));
        }
    }

    /// <summary>
    /// Stand-in for people and traffic until those systems exist: vehicles
    /// wherever there are roads (busier by day), people where the plan allows
    /// homes and shops next to a road.
    /// </summary>
    public sealed class PlannedActivity : ICityActivity
    {
        public float People(float2 xz, in AmbienceContext context)
        {
            float roads = AmbienceSources.Roads.Density(xz);
            if (roads <= 0f || context.Map == null)
            {
                return 0f;
            }

            float planned = (LandUse)context.Map.LandUsePlan.At(xz) switch
            {
                LandUse.Commercial => 1f,
                LandUse.Residential => 0.45f,
                LandUse.Park => 0.35f,
                _ => 0.05f,
            };
            return planned * math.sqrt(roads) * (0.2f + 0.8f * context.Daylight);
        }

        public float Vehicles(float2 xz, in AmbienceContext context) =>
            AmbienceSources.Roads.Density(xz) * context.TrafficByHour;
    }

    /// <summary>
    /// Metres of road per square cell of the map, from the road network,
    /// spread to the neighbouring cells so a road is heard a little way off.
    /// </summary>
    public sealed class RoadDensityGrid
    {
        public const float CellSize = 48f;

        /// <summary>Road length in a cell (and around it) that counts as fully busy.</summary>
        public const float FullLength = 2.2f * CellSize;

        readonly Dictionary<long, float> m_Length = new Dictionary<long, float>();

        /// <summary>Road network version the grid was built from.</summary>
        public uint Version { get; private set; } = uint.MaxValue;

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        public void Clear()
        {
            m_Length.Clear();
            Version = uint.MaxValue;
        }

        /// <summary>Rebuilds from road centre lines given as point lists.</summary>
        public void Rebuild(IEnumerable<IReadOnlyList<float3>> polylines, uint version)
        {
            m_Length.Clear();
            Version = version;
            foreach (IReadOnlyList<float3> line in polylines)
            {
                for (int i = 1; i < line.Count; i++)
                {
                    float2 a = line[i - 1].xz, b = line[i].xz;
                    float length = math.distance(a, b);
                    float2 mid = (a + b) * 0.5f;
                    int cx = (int)math.floor(mid.x / CellSize), cz = (int)math.floor(mid.y / CellSize);
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            float share = dx == 0 && dz == 0 ? 1f : 0.35f;
                            long key = Key(cx + dx, cz + dz);
                            m_Length.TryGetValue(key, out float l);
                            m_Length[key] = l + length * share;
                        }
                    }
                }
            }
        }

        /// <summary>0 (no road near) to 1 (a dense street grid).</summary>
        public float Density(float2 xz)
        {
            if (m_Length.Count == 0)
            {
                return 0f;
            }

            m_Length.TryGetValue(Key((int)math.floor(xz.x / CellSize), (int)math.floor(xz.y / CellSize)), out float length);
            return math.saturate(length / FullLength);
        }
    }

    /// <summary>
    /// Listens around the camera: samples a grid of places on the ground,
    /// weighted towards the point the camera looks at, asks every source what
    /// is heard there, and turns the sums into a volume and a stereo position
    /// per layer, depending on how high the camera is.
    /// </summary>
    public sealed class AmbienceListener
    {
        public const int Layers = 9;

        /// <summary>Places sampled along each side of the listening square.</summary>
        public int GridSize = 9;

        public readonly float[] Volume = new float[Layers];

        /// <summary>Stereo position per layer, -1 (left) to 1 (right).</summary>
        public readonly float[] Pan = new float[Layers];

        readonly float[] m_Point = new float[Layers];
        readonly float[] m_Sum = new float[Layers];
        readonly float[] m_PanSum = new float[Layers];

        /// <summary>
        /// Listens at <paramref name="focus"/> (the point on the ground the
        /// camera looks at) with the camera <paramref name="height"/> metres
        /// above it and turned <paramref name="yawDegrees"/> (0 looks north,
        /// along +z). Fills <see cref="Volume"/> and <see cref="Pan"/>.
        /// </summary>
        public void Listen(IEnumerable<IAmbienceSource> sources, in AmbienceContext context, float3 focus, float yawDegrees, float height)
        {
            Array.Clear(m_Sum, 0, Layers);
            Array.Clear(m_PanSum, 0, Layers);
            if (context.Map == null)
            {
                Array.Clear(Volume, 0, Layers);
                Array.Clear(Pan, 0, Layers);
                return;
            }

            var list = sources as IReadOnlyList<IAmbienceSource> ?? new List<IAmbienceSource>(sources);
            float radius = ListeningRadius(height);
            float yaw = math.radians(yawDegrees);
            float2 right = new float2(math.cos(yaw), -math.sin(yaw));
            float2 forward = new float2(math.sin(yaw), math.cos(yaw));
            float totalWeight = 0f;
            int n = math.max(2, GridSize);
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    float2 local = new float2(i, j) / (n - 1) * 2f - 1f; // -1..1 across, back to front
                    float weight = math.exp(-2f * math.lengthsq(local));
                    float2 xz = focus.xz + (right * local.x + forward * local.y) * radius;
                    Array.Clear(m_Point, 0, Layers);
                    for (int s = 0; s < list.Count; s++)
                    {
                        list[s].Listen(xz, context, m_Point);
                    }

                    for (int l = 0; l < Layers; l++)
                    {
                        float v = math.saturate(m_Point[l]) * weight;
                        m_Sum[l] += v;
                        m_PanSum[l] += v * local.x;
                    }

                    totalWeight += weight;
                }
            }

            float near = NearFactor(height);
            float altitude = math.max(0f, focus.y - context.Map.Definition.SeaLevel);
            for (int l = 0; l < Layers; l++)
            {
                float share = totalWeight > 0f ? m_Sum[l] / totalWeight : 0f;
                Pan[l] = m_Sum[l] > 1e-4f ? math.clamp(m_PanSum[l] / m_Sum[l] * 1.4f, -0.8f, 0.8f) : 0f;
                Volume[l] = Shape((AmbienceLayer)l, share, near);
            }

            // Wind: always a breath of it, more high up, on hills and over open sea.
            float wind = 0.12f + 0.6f * (1f - near) + 0.25f * math.saturate(altitude / 800f)
                + 0.15f * math.saturate(m_Sum[(int)AmbienceLayer.Sea] / math.max(totalWeight, 1e-4f));
            if (!float.IsNaN(context.WindSpeed))
            {
                // A light breeze (4 m/s) is the level assumed without weather; calm is quieter; a gale (20 m/s) is loud everywhere.
                wind = wind * (0.4f + 0.15f * math.min(context.WindSpeed, 6f)) + 0.6f * math.smoothstep(6f, 20f, context.WindSpeed);
            }

            Volume[(int)AmbienceLayer.Wind] = math.saturate(wind);
            Pan[(int)AmbienceLayer.Wind] = 0f;

            // Rain falls everywhere in view: louder close to the ground, where the drops are heard on roofs and leaves.
            Volume[(int)AmbienceLayer.Rain] = math.saturate(context.Raininess * (0.45f + 0.55f * near));
            Pan[(int)AmbienceLayer.Rain] = 0f;
        }

        /// <summary>How far around the focus the ambience listens, in metres.</summary>
        public static float ListeningRadius(float height) => math.clamp(height * 0.6f, 40f, 2500f);

        /// <summary>1 close to the ground, falling towards 0.2 as the camera rises to 2.5 km.</summary>
        public static float NearFactor(float height) => 1f - 0.8f * math.smoothstep(60f, 2500f, height);

        /// <summary>A layer's volume from the share of places where it is heard.</summary>
        static float Shape(AmbienceLayer layer, float share, float near)
        {
            // A little of a sound is already clearly heard: square root, then a layer's own scale.
            float v = math.sqrt(math.saturate(share));
            switch (layer)
            {
                case AmbienceLayer.Sea:
                    return math.saturate(v * (0.55f + 0.45f * near));
                case AmbienceLayer.Water:
                    return math.saturate(v * 0.8f * near);
                case AmbienceLayer.Birds:
                case AmbienceLayer.Insects:
                    return math.saturate(v * 0.8f * near * near);
                case AmbienceLayer.Crowd:
                    return math.saturate(v * near * near);
                case AmbienceLayer.Traffic:
                case AmbienceLayer.Industry:
                    // A far city is still a hum.
                    return math.saturate(v * (0.3f + 0.7f * near));
                default:
                    return v;
            }
        }
    }
}
