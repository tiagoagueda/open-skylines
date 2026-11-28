using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The flood depth raster of the open map (issue #123, <see cref="FloodDepth"/>):
    /// the <c>flood-depth</c> number layer, 8 m cells, metres of flood water
    /// over the ground, worked out again whenever the flood water changes:
    /// every <see cref="WaterBodyKind.Flood"/> body in the play-time water
    /// (river floods #344, high waters and storm surges #38, dam breaks
    /// #401, and the coastal floods and tsunamis that stand as flood bodies),
    /// the rain left standing on the streets (<see cref="Rain"/>), and any
    /// other <see cref="IFloodDepthSource"/> registered here. Flood damage
    /// (buildings and streets) and traffic (lanes slowed and closed, through
    /// <see cref="StreetWater"/>) read it. Derived, never saved. Main thread.
    /// </summary>
    public static class FloodDepthSession
    {
        static TerrainMap s_Map;
        static NumberLayer s_Layer;
        static ulong s_Key;
        static bool s_Built;
        static readonly List<IFloodDepthSource> s_Sources = new List<IFloodDepthSource>();

        /// <summary>The rain left on the streets by the storm drains (#241's street water), as a source of the raster.</summary>
        public static readonly StreetRainSource Rain = new StreetRainSource();

        /// <summary>Goes up each time the raster is worked out again.</summary>
        public static uint Revision { get; private set; }

        /// <summary>Adds a source of flood water (a tsunami's run-up, #352); it is read at every rebuild, in the order added.</summary>
        public static void Register(IFloodDepthSource source)
        {
            if (source != null && !s_Sources.Contains(source))
            {
                s_Sources.Add(source);
                s_Built = false;
            }
        }

        public static void Unregister(IFloodDepthSource source)
        {
            if (s_Sources.Remove(source)) s_Built = false;
        }

        /// <summary>The raster of the open map, brought up to date; null without a map.</summary>
        public static NumberLayer Layer => Update();

        /// <summary>Works the raster out again if the flood water changed since; returns it (null without a map).</summary>
        public static NumberLayer Update()
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return null;
            NumberLayer layer = FloodDepth.Layer(map.NumberLayers);
            if (map != s_Map || layer != s_Layer) s_Built = false;

            PlayWater water = map.PlayWater;
            ulong key = FloodDepth.FloodKey(water);
            unchecked
            {
                key = key * 31 + Rain.Revision;
                foreach (IFloodDepthSource s in s_Sources) key = key * 0x100000001B3UL + s.Revision + 1;
            }

            if (s_Built && key == s_Key) return layer;

            layer.Clear();
            FloodDepth.FromWater(layer, water, (i, j) => map.Sample(0, i, j), (i, j) => map.FixedWaterSample(0, i, j));
            Rain.AddDepths(layer);
            foreach (IFloodDepthSource s in s_Sources) s.AddDepths(layer);
            layer.Flush();
            s_Map = map;
            s_Layer = layer;
            s_Key = key;
            s_Built = true;
            Revision++;
            return layer;
        }

        /// <summary>Flood water over the ground at a point, metres; 0 where dry.</summary>
        public static float DepthAt(float x, float z) => FloodDepth.DepthAt(Update(), x, z);

        /// <summary>The flood water's surface at a point of a raster (the ground plus its depth), metres; NaN where dry.</summary>
        public static float SurfaceAt(NumberLayer layer, float x, float z)
        {
            float d = FloodDepth.DepthAt(layer, x, z);
            return d > 0f ? MapSession.GroundHeight(x, z) + d : float.NaN;
        }

        /// <summary>Flood water over something standing at <paramref name="at"/> (a ground floor, a carriageway), millimetres: the surface less its height, 0 when it stands above it.</summary>
        public static long DepthOverMm(NumberLayer layer, float3 at)
        {
            float surface = SurfaceAt(layer, at.x, at.z);
            return float.IsNaN(surface) ? 0 : math.max(0L, (long)math.round((surface - at.y) * 1000f));
        }

        /// <summary>Forget the raster (a new game, tests); it is worked out again when next asked for.</summary>
        public static void Reset()
        {
            s_Map = null;
            s_Layer = null;
            s_Built = false;
            s_Key = 0;
            Rain.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            s_Sources.Clear();
        }
    }

    /// <summary>
    /// The rain left standing on the streets (issue #123 from #241's
    /// street water): each wet street's water along its line, into the
    /// flood depth raster. Set by the utility solve after the street water
    /// moves on (<see cref="Set"/>).
    /// </summary>
    public sealed class StreetRainSource : IFloodDepthSource
    {
        readonly List<(float3 a, float3 b, float depthM)> m_Streets = new List<(float3, float3, float)>();

        public uint Revision { get; private set; }

        public int Count => m_Streets.Count;

        /// <summary>The wet streets now (ends and depth, metres), in a fixed order; the raster is worked out again only when they changed.</summary>
        public void Set(List<(float3 a, float3 b, float depthM)> streets)
        {
            bool same = streets != null && streets.Count == m_Streets.Count;
            for (int k = 0; same && k < streets.Count; k++)
            {
                same = streets[k].a.Equals(m_Streets[k].a) && streets[k].b.Equals(m_Streets[k].b) && streets[k].depthM == m_Streets[k].depthM;
            }

            if (same || (streets == null && m_Streets.Count == 0)) return;
            m_Streets.Clear();
            if (streets != null) m_Streets.AddRange(streets);
            Revision++;
        }

        public void Clear()
        {
            if (m_Streets.Count == 0) return;
            m_Streets.Clear();
            Revision++;
        }

        public void AddDepths(NumberLayer layer)
        {
            float step = layer.CellSize * 0.5f;
            foreach ((float3 a, float3 b, float depth) in m_Streets)
            {
                float length = math.distance(a.xz, b.xz);
                int n = math.max(1, (int)math.ceil(length / step));
                for (int s = 0; s <= n; s++)
                {
                    float2 p = math.lerp(a.xz, b.xz, s / (float)n);
                    FloodDepth.Raise(layer, p.x, p.y, depth);
                }
            }
        }
    }
}
