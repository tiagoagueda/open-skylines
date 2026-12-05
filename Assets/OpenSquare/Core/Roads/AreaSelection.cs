using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Roads
{
    /// <summary>What an area bulldoze takes (issue #689).</summary>
    [Flags]
    public enum DemolitionFilter
    {
        None = 0,

        /// <summary>Roads and tracks on the ground or on bridges.</summary>
        Roads = 1,

        /// <summary>Zoned buildings and public service buildings.</summary>
        Buildings = 2,

        /// <summary>Placed props and landmarks, trees apart.</summary>
        Props = 4,

        /// <summary>Placed trees.</summary>
        Trees = 8,

        /// <summary>Road and rail tunnels, buried utility lines, utility galleries and underground malls.</summary>
        Underground = 16,

        /// <summary>Overhead lines, utility facilities and oil pipelines (issue #828).</summary>
        Utilities = 32,

        All = Roads | Buildings | Props | Trees | Utilities | Underground,
    }

    /// <summary>
    /// The rectangle an area bulldoze is dragged over, in map metres (x, z),
    /// along the map's axes, and the bounds of one go (issue #689). Pure, so
    /// it is tested in .NET.
    /// </summary>
    public readonly struct AreaSelection
    {
        /// <summary>The longest a side may be dragged, metres.</summary>
        public const float MaxSide = 1000f;

        /// <summary>The most things one confirmation removes; the rest take another drag.</summary>
        public const int MaxItems = 500;

        public readonly float MinX, MinZ, MaxX, MaxZ;

        AreaSelection(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }

        public float Width => MaxX - MinX;
        public float Depth => MaxZ - MinZ;

        /// <summary>The rectangle from where the drag began to where it is, each side at most <see cref="MaxSide"/> from the start.</summary>
        public static AreaSelection Drag(float fromX, float fromZ, float toX, float toZ)
        {
            float x = fromX + Math.Max(-MaxSide, Math.Min(MaxSide, toX - fromX));
            float z = fromZ + Math.Max(-MaxSide, Math.Min(MaxSide, toZ - fromZ));
            return new AreaSelection(Math.Min(fromX, x), Math.Min(fromZ, z), Math.Max(fromX, x), Math.Max(fromZ, z));
        }

        public bool Contains(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

        /// <summary>Cuts a list of what was found to the first <see cref="MaxItems"/>; returns how many were left out.</summary>
        public static int Bound<T>(List<T> items, int max = MaxItems)
        {
            int over = Math.Max(0, items.Count - max);
            if (over > 0) items.RemoveRange(max, over);
            return over;
        }
    }
}
