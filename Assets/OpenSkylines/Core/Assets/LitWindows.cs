using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>Whose hours a building's windows keep (the order of <c>NightLights.Use</c>, plus none).</summary>
    public enum WindowUse : byte
    {
        /// <summary>Not a building (props, vehicles): its glass never lights up.</summary>
        None = 0,
        Home = 1,
        Office = 2,
        Shop = 3,
        Industry = 4,
    }

    /// <summary>
    /// Lit windows and shop signs at night. The share of a building's windows
    /// that are lit comes from <c>NightLights.WindowLitShare</c> (its use and
    /// the hour); which windows are lit is a hash of the window and of the
    /// building, so the same windows stay lit, and more of them light up as
    /// the share grows. The window glow shader (<c>OpenSkylines/WindowGlow</c>)
    /// does the same per pixel; these are the rules on the CPU, for tests and
    /// for the seeds written into models at load. Presentation only: the
    /// simulation never reads them.
    /// </summary>
    public static class LitWindows
    {
        /// <summary>The window hash is kept to 16 bits so it travels exactly in a float vertex channel.</summary>
        public const int SeedMask = 0xFFFF;

        /// <summary>Whose hours a building of this type keeps; <see cref="WindowUse.None"/> for things that are not buildings.</summary>
        public static WindowUse UseOf(BuildingType type) => type switch
        {
            BuildingType.Residential => WindowUse.Home,
            BuildingType.Commercial => WindowUse.Shop,
            BuildingType.Office => WindowUse.Office,
            BuildingType.Service => WindowUse.Office,
            BuildingType.Transport => WindowUse.Shop,
            BuildingType.Landmark => WindowUse.Office,
            BuildingType.Industrial => WindowUse.Industry,
            BuildingType.Agricultural => WindowUse.Industry,
            BuildingType.Utility => WindowUse.Industry,
            _ => WindowUse.None,
        };

        /// <summary>Whether a model material is window glass that lights up (named <c>window</c> or <c>glass</c>, or starting <c>window_</c> or <c>glass_</c>).</summary>
        public static bool IsWindowMaterial(string name) =>
            name != null && (name == "window" || name == "glass" ||
                             name.StartsWith("window_", StringComparison.Ordinal) || name.StartsWith("glass_", StringComparison.Ordinal));

        /// <summary>Whether a model material is a shop sign that is lit at night while the shop is open (named <c>fascia_*</c>).</summary>
        public static bool IsSignMaterial(string name) => name != null && name.StartsWith("fascia_", StringComparison.Ordinal);

        /// <summary>An integer hash (Wang's), the same one the window glow shader uses.</summary>
        public static uint Hash(uint x)
        {
            unchecked
            {
                x = (x ^ 61u) ^ (x >> 16);
                x *= 9u;
                x ^= x >> 4;
                x *= 0x27d4eb2du;
                x ^= x >> 15;
                return x;
            }
        }

        /// <summary>A hash from 0 (inclusive) to 1 (exclusive).</summary>
        public static float Hash01(uint x) => (Hash(x) & 0xFFFFFFu) / 16777216f;

        /// <summary>
        /// The seed of one window, from 1 to 65536, from its centre in model
        /// space (metres, quantised to centimetres), so it is the same on
        /// every load. 0 means no seed: the shader then cuts the glass into
        /// windows by itself.
        /// </summary>
        public static int WindowSeed(float x, float y, float z)
        {
            unchecked
            {
                uint h = Hash((uint)(int)Math.Floor(x * 100f + 0.5f) * 73856093u
                              ^ (uint)(int)Math.Floor(y * 100f + 0.5f) * 19349663u
                              ^ (uint)(int)Math.Floor(z * 100f + 0.5f) * 83492791u);
                return (int)(h & SeedMask) + 1;
            }
        }

        /// <summary>
        /// The seed of a building, from where it stands (decimetres on the
        /// ground), as the shader takes it from the instance's position; 24
        /// bits, so it travels exactly in a float.
        /// </summary>
        public static uint BuildingSeed(float worldX, float worldZ)
        {
            unchecked
            {
                return Hash((uint)(int)Math.Floor(worldX * 10f) * 73856093u ^ (uint)(int)Math.Floor(worldZ * 10f) * 19349663u) & 0xFFFFFFu;
            }
        }

        /// <summary>
        /// This building's share of lit windows: the hour's share for its use,
        /// varied a little by the building (some keep later hours) and scaled
        /// by how full it is, 0 to 1, when that is known (negative: unknown,
        /// taken as full).
        /// </summary>
        public static float BuildingShare(float useShare, uint buildingSeed, float occupancy = -1f)
        {
            float vary = 0.7f + 0.6f * Hash01(buildingSeed ^ 0x9e3779b9u);
            float full = occupancy < 0f ? 1f : Clamp01(occupancy);
            return Clamp01(useShare * vary * full);
        }

        /// <summary>Whether one window is lit: its hash under the building's share, so a window lit at a share stays lit at any higher one.</summary>
        public static bool IsLit(int windowSeed, uint buildingSeed, float share) =>
            share > 0f && Hash01(unchecked((uint)windowSeed ^ buildingSeed)) < share;

        /// <summary>
        /// How brightly shop signs shine, 0 to 1: only when it is dark (0 to
        /// 1) and the shop is open, by its share of lit windows (opening
        /// hours: about 0.9 open, 0.1 shut).
        /// </summary>
        public static float SignGlow(float shopShare, float darkness)
        {
            float open = Clamp01((shopShare - 0.3f) / 0.3f);
            return open * Clamp01((darkness - 0.3f) / 0.4f);
        }

        /// <summary>How brightly lit windows shine for how dark it is outside, 0 to 1: they show from dusk.</summary>
        public static float GlowFor(float darkness)
        {
            float t = Clamp01((darkness - 0.25f) / 0.6f);
            return t * t * (3f - 2f * t);
        }

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
