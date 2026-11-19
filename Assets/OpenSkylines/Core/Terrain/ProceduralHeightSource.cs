using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Where layer 0 (the original terrain) comes from.</summary>
    public interface IHeightSource : IDisposable
    {
        /// <summary>
        /// Fills a tile of the pyramid. Level L sample (i, j) of tile (tx, tz) is the
        /// height at level-0 sample ((tx * 256 + i) * 2^L, (tz * 256 + j) * 2^L),
        /// clamped to the map edge. Every level is a point sample of the same
        /// surface, so coarse and fine terrain agree where their samples meet.
        /// </summary>
        void FillTile(in MapDefinition map, TileKey key, float[] heights);
    }

    /// <summary>Knobs for invented maps. Part of the save format of custom maps.</summary>
    [Serializable]
    public struct ProceduralSettings
    {
        public uint Seed;

        /// <summary>Typical width of hills and valleys, in metres.</summary>
        public float FeatureSize;

        /// <summary>Height of ordinary hills above the plains, in metres.</summary>
        public float HillHeight;

        /// <summary>Height mountain ridges reach where there are mountains, in metres.</summary>
        public float MountainHeight;

        /// <summary>Roughly the share of the map under the sea, 0 to 1.</summary>
        public float SeaShare;

        public static ProceduralSettings Default(uint seed) => new ProceduralSettings
        {
            Seed = seed,
            FeatureSize = 6000f,
            HillHeight = 90f,
            MountainHeight = 700f,
            SeaShare = 0.25f,
        };
    }

    /// <summary>
    /// Layer 0 made from noise: rolling plains, hills, mountain ridges and a sea.
    /// Deterministic from the seed and works for any map size without storing
    /// anything, because every tile is generated on demand.
    /// </summary>
    public sealed class ProceduralHeightSource : IHeightSource
    {
        public readonly ProceduralSettings Settings;

        public ProceduralHeightSource(ProceduralSettings settings) => Settings = settings;

        public void FillTile(in MapDefinition map, TileKey key, float[] heights)
        {
            using var output = new NativeArray<float>(HeightTile.Size * HeightTile.Size, Allocator.TempJob,
                NativeArrayOptions.UninitializedMemory);
            new GenerateJob
            {
                Settings = Settings,
                Map = map,
                Key = key,
                Heights = output,
            }.Schedule(output.Length, 1024).Complete();
            output.CopyTo(heights);
        }

        /// <summary>Height of the noise surface at a world position, for tests and tools.</summary>
        public float HeightAt(in MapDefinition map, float2 xz) => Evaluate(Settings, map, xz);

        public void Dispose()
        {
        }

        [BurstCompile(FloatMode = FloatMode.Strict, CompileSynchronously = true)]
        struct GenerateJob : IJobParallelFor
        {
            public ProceduralSettings Settings;
            public MapDefinition Map;
            public TileKey Key;
            [WriteOnly] public NativeArray<float> Heights;

            public void Execute(int index)
            {
                int step = 1 << Key.Level;
                int i = ((Key.X << HeightTile.Shift) + (index & HeightTile.Mask)) * step;
                int j = ((Key.Z << HeightTile.Shift) + (index >> HeightTile.Shift)) * step;
                i = math.min(i, Map.SamplesX - 1);
                j = math.min(j, Map.SamplesZ - 1);
                float2 xz = Map.Min + new float2(i, j) * Map.CellSize;
                Heights[index] = Evaluate(Settings, Map, xz);
            }
        }

        static float Evaluate(in ProceduralSettings s, in MapDefinition map, float2 xz)
        {
            // Each seed lands somewhere else in the noise field.
            uint h = math.hash(new uint2(s.Seed, 0x7E44A1u));
            float2 offset = new float2(h & 0xFFFF, h >> 16) * 0.37f;

            float2 p = xz / math.max(s.FeatureSize, 1f) + offset;

            // Domain warp: bends coastlines and ridges so they do not look like noise.
            float2 warp = new float2(Fbm(p * 0.5f + 11.7f, 3), Fbm(p * 0.5f - 23.1f, 3)) * 0.7f;
            float2 q = p + warp;

            float continent = Fbm(q * 0.22f + 3.3f, 4);
            float seaBias = math.lerp(0.45f, -0.45f, math.saturate(s.SeaShare));
            float land = math.smoothstep(-0.08f, 0.12f, continent + seaBias);

            float plains = (Fbm(q * 0.8f, 4) * 0.5f + 0.5f) * s.HillHeight * 0.4f;
            float hills = math.max(0f, Fbm(q * 1.7f + 5.1f, 5)) * s.HillHeight;
            float mountainMask = math.smoothstep(0.15f, 0.55f, Fbm(q * 0.13f - 7.7f, 3) + (continent + seaBias) * 0.3f);
            float ridges = Ridged(q * 0.9f + 1.9f, 5) * s.MountainHeight * mountainMask;

            float coast = 2f + math.saturate((continent + seaBias) * 4f) * 8f;
            float landHeight = coast + plains + hills * (0.3f + mountainMask) + ridges;
            float seaFloor = -5f - math.saturate(-(continent + seaBias) * 3f) * 60f;

            return map.SeaLevel + math.lerp(seaFloor, landHeight, land);
        }

        static float Fbm(float2 p, int octaves)
        {
            float sum = 0f, amplitude = 0.5f, norm = 0f;
            for (int o = 0; o < octaves; o++)
            {
                sum += noise.snoise(p) * amplitude;
                norm += amplitude;
                p = p * 2.03f + 17.17f;
                amplitude *= 0.5f;
            }

            return sum / norm;
        }

        static float Ridged(float2 p, int octaves)
        {
            float sum = 0f, amplitude = 0.5f, norm = 0f, weight = 1f;
            for (int o = 0; o < octaves; o++)
            {
                float n = 1f - math.abs(noise.snoise(p));
                n *= n * weight;
                weight = math.saturate(n * 1.5f);
                sum += n * amplitude;
                norm += amplitude;
                p = p * 2.07f + 9.31f;
                amplitude *= 0.5f;
            }

            return sum / norm;
        }
    }

    /// <summary>Layer 0 that is the same height everywhere; for tests and the empty sandbox.</summary>
    public sealed class FlatHeightSource : IHeightSource
    {
        readonly float m_Height;

        public FlatHeightSource(float height = 0f) => m_Height = height;

        /// <summary>The height of the whole map, in metres.</summary>
        public float Height => m_Height;

        public void FillTile(in MapDefinition map, TileKey key, float[] heights)
        {
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = m_Height;
            }
        }

        public void Dispose()
        {
        }
    }
}
