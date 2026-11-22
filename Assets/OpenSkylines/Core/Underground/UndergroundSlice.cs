using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>How the city is seen below ground.</summary>
    public enum UndergroundViewMode : byte
    {
        /// <summary>The normal view: nothing below ground is drawn.</summary>
        Off,

        /// <summary>The ground turns see-through and everything below it is drawn, all depths at once.</summary>
        XRay,

        /// <summary>Like x-ray, but the ground is cut away down to the slice depth and what lies above it is hidden.</summary>
        Slice,
    }

    /// <summary>
    /// The depth slice of the underground view: the steps it moves by and what
    /// it shows. Depths are metres below the surface at each point, so a slice
    /// follows hills and valleys. Display only; nothing here changes the city.
    /// </summary>
    public static class UndergroundSlice
    {
        /// <summary>Depths the slice stops at, metres below the surface: finer near the top, where most things are.</summary>
        public static readonly float[] Steps = { 0f, 1f, 2f, 3f, 4.5f, 6f, 9f, 12f, 15f, 20f, 25f, 30f, 40f, 50f, 75f, 100f };

        /// <summary>The next step down (<paramref name="direction"/> &gt; 0) or up (&lt; 0) from a depth.</summary>
        public static float Step(float depth, int direction)
        {
            if (direction > 0)
            {
                foreach (float s in Steps)
                {
                    if (s > depth + 1e-3f) return s;
                }

                return Steps[Steps.Length - 1];
            }

            for (int i = Steps.Length - 1; i >= 0; i--)
            {
                if (Steps[i] < depth - 1e-3f) return Steps[i];
            }

            return Steps[0];
        }

        /// <summary>
        /// Whether a volume shows in a mode: in x-ray everything does, in a slice
        /// only what reaches below the slice plane (<paramref name="surface"/> is
        /// the ground's height above the volume).
        /// </summary>
        public static bool Shown(in UndergroundVolume v, UndergroundViewMode mode, float sliceDepth, float surface) => mode switch
        {
            UndergroundViewMode.Off => false,
            UndergroundViewMode.XRay => true,
            _ => v.Bottom < surface - sliceDepth,
        };

        /// <summary>Name of a mode, in English (translated when shown).</summary>
        public static string Name(UndergroundViewMode mode) => mode switch
        {
            UndergroundViewMode.XRay => Translations.Mark("See through the ground"),
            UndergroundViewMode.Slice => Translations.Mark("Cut the ground away to a depth"),
            _ => Translations.Mark("Above ground"),
        };

        /// <summary>The next mode in the cycle Off, x-ray, slice, Off.</summary>
        public static UndergroundViewMode Next(UndergroundViewMode mode) => mode switch
        {
            UndergroundViewMode.Off => UndergroundViewMode.XRay,
            UndergroundViewMode.XRay => UndergroundViewMode.Slice,
            _ => UndergroundViewMode.Off,
        };
    }
}
