using System;
using UnityEngine;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The map the city is being built on. One at a time; views, tools and the
    /// road editor read it from here. Main thread only.
    /// </summary>
    public static class MapSession
    {
        public static TerrainMap Current { get; private set; }
        public static string Name { get; private set; }

        /// <summary>
        /// The map's folder on disk, or null for a map that lives only in
        /// memory (an invented map, which saves keep as its generator settings).
        /// </summary>
        public static string Folder { get; private set; }

        /// <summary>Raised after a map is opened.</summary>
        public static event Action<TerrainMap> Opened;

        public static bool HasMap => Current != null;

        public static void Open(TerrainMap map, string name, string folder = null)
        {
            Close();
            Current = map ?? throw new ArgumentNullException(nameof(map));
            Name = name;
            Folder = folder;
            Opened?.Invoke(map);
        }

        public static void Close()
        {
            Current?.Dispose();
            Current = null;
            Name = null;
            Folder = null;
        }

        /// <summary>Ground height at a world position, or 0 with no map open.</summary>
        public static float GroundHeight(float x, float z) => Current?.HeightAt(new Unity.Mathematics.float2(x, z)) ?? 0f;

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Current = null;
            Name = null;
            Folder = null;
            Opened = null;
        }
    }
}
