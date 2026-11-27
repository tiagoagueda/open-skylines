using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>What a developer does with a free plot before building on it.</summary>
    public enum PlotChange : byte
    {
        /// <summary>Builds on the plot as it is.</summary>
        None = 0,

        /// <summary>Buys the free plots beside it too, for a bigger building.</summary>
        Merge = 1,

        /// <summary>Builds on part of a wide plot and leaves the rest free, for a smaller building.</summary>
        Split = 2,
    }

    /// <summary>
    /// Merging and splitting plots (docs/design/LAND.md "Merging and
    /// splitting plots"). Developers in dense zones (floor area ratio from
    /// <see cref="DenseFloorAreaRatio"/>) sometimes merge a free plot with the
    /// free plots beside it on the same street, up to <see cref="MaxMergedPlots"/>
    /// plots and twice the zone's widest frontage, for a bigger building. In
    /// sparse zones (under <see cref="SparseFloorAreaRatio"/>) a plot at least
    /// twice the zone's narrowest frontage is sometimes split, the building
    /// taking one part and the rest going back to the layout. Nothing here is
    /// saved: a merged or split plot only lasts while a building stands on it,
    /// and the building keeps it (<see cref="Building.Plot"/>, <see cref="Building.PlotKey"/>).
    /// </summary>
    public static class PlotChanges
    {
        /// <summary>Zones allowing at least this floor area ratio merge plots.</summary>
        public const float DenseFloorAreaRatio = 1.5f;

        /// <summary>Zones allowing less than this floor area ratio split wide plots.</summary>
        public const float SparseFloorAreaRatio = 1f;

        /// <summary>Chance that a developer in a dense zone merges the plot with its neighbours.</summary>
        public const float MergeChance = 0.3f;

        /// <summary>Chance that a developer in a sparse zone splits a plot wide enough for two.</summary>
        public const float SplitChance = 0.5f;

        /// <summary>Most plots merged into one.</summary>
        public const int MaxMergedPlots = 3;

        /// <summary>A merged plot is at most this many times the zone's widest frontage.</summary>
        public const float MaxMergedFrontageFactor = 2f;

        /// <summary>Widest gap between two plots that can still be merged, metres.</summary>
        public const float MaxGap = 1f;

        /// <summary>How far apart the street sides of two plots may be to be merged, metres.</summary>
        public const float FrontTolerance = 1.5f;

        /// <summary>Two plots must face the same way to within this (cosine; about 3.6°).</summary>
        public const float MinAlignment = 0.998f;

        public static float MaxMergedFrontage(ZoneRules zone) => zone.MaxFrontage * MaxMergedFrontageFactor;

        /// <summary>
        /// What a developer does with a free plot, from a roll in [0, 1):
        /// merge in a dense zone, split a wide plot in a sparse one, or neither.
        /// </summary>
        public static PlotChange Choose(ZoneRules zone, in Plot plot, float roll)
        {
            if (zone == null || !zone.AllowsBuildings) return PlotChange.None;
            if (zone.MaxFloorAreaRatio >= DenseFloorAreaRatio) return roll < MergeChance ? PlotChange.Merge : PlotChange.None;
            if (zone.MaxFloorAreaRatio < SparseFloorAreaRatio && CanSplit(plot, zone)) return roll < SplitChance ? PlotChange.Split : PlotChange.None;
            return PlotChange.None;
        }

        /// <summary>
        /// Merges two plots side by side along the same street: same zone and
        /// road, facing the same way, street sides in line, at most
        /// <see cref="MaxGap"/> apart. The merged plot spans both (and the gap)
        /// and is as deep as the shallower; it keeps the smaller key and the
        /// open sides of its outer ends.
        /// </summary>
        public static bool TryMerge(in Plot a, in Plot b, out Plot merged)
        {
            merged = default;
            if (a.Zone != b.Zone || a.RoadKey != b.RoadKey) return false;
            if (math.dot(a.Area.Forward, b.Area.Forward) < MinAlignment) return false;

            float2 right = a.Area.Right, forward = a.Area.Forward;
            float2 d = b.Area.Centre - a.Area.Centre;
            float across = math.dot(d, right);
            float gap = math.abs(across) - a.Area.HalfSize.x - b.Area.HalfSize.x;
            if (gap > MaxGap || gap < -0.1f) return false;

            float along = math.dot(d, forward);
            float frontA = a.Area.HalfSize.y, frontB = along + b.Area.HalfSize.y;
            if (math.abs(frontA - frontB) > FrontTolerance) return false;
            // Away from the street by the more set-back front, so the merged plot stays off the road.
            float front = math.min(frontA, frontB);
            float back = math.max(-a.Area.HalfSize.y, along - b.Area.HalfSize.y);
            if (front - back < 1f) return false;

            float lo = math.min(-a.Area.HalfSize.x, across - b.Area.HalfSize.x);
            float hi = math.max(a.Area.HalfSize.x, across + b.Area.HalfSize.x);
            var area = new Rect2(a.Area.Centre + right * ((lo + hi) * 0.5f) + forward * ((front + back) * 0.5f), forward,
                new float2((hi - lo) * 0.5f, (front - back) * 0.5f));

            // +x (Right) is the plot's left as seen from the street.
            Plot left = across > 0f ? b : a, rightPlot = across > 0f ? a : b;
            merged = new Plot
            {
                Area = area,
                Zone = a.Zone,
                RoadKey = a.RoadKey,
                Key = math.min(a.Key, b.Key),
                Ends = (left.Ends & (PlotEnds.OpenLeft | PlotEnds.CornerLeft)) | (rightPlot.Ends & (PlotEnds.OpenRight | PlotEnds.CornerRight)),
            };
            return true;
        }

        /// <summary>
        /// Grows a plot by merging the free plots beside it, left then right,
        /// while the result stays within <see cref="MaxMergedPlots"/> plots and
        /// <see cref="MaxMergedFrontage"/>. Neighbours are found by probing just
        /// outside each side near the street. Returns whether any was merged;
        /// <paramref name="absorbed"/> lists their indices.
        /// </summary>
        /// <param name="plotAt">The plot containing a point, or -1.</param>
        /// <param name="usable">Whether a plot may be merged (free, not taken today).</param>
        public static bool TryMergeRun(in Plot start, ZoneRules zone, IReadOnlyList<Plot> plots, Func<float2, int> plotAt,
            Func<int, bool> usable, List<int> absorbed, out Plot merged)
        {
            absorbed.Clear();
            merged = start;
            if (zone == null) return false;
            float max = MaxMergedFrontage(zone);
            bool grew = true;
            while (grew && absorbed.Count + 1 < MaxMergedPlots)
            {
                grew = false;
                for (int side = 1; side >= -1 && absorbed.Count + 1 < MaxMergedPlots; side -= 2)
                {
                    Rect2 a = merged.Area;
                    float y = a.HalfSize.y - math.min(3f, a.HalfSize.y * 0.5f);
                    int j = plotAt(a.Point(new float2(side * (a.HalfSize.x + 0.75f), y)));
                    if (j < 0 || absorbed.Contains(j) || !usable(j)) continue;
                    if (!TryMerge(merged, plots[j], out Plot bigger) || bigger.Frontage > max + 0.01f) continue;
                    merged = bigger;
                    absorbed.Add(j);
                    grew = true;
                }
            }

            return absorbed.Count > 0;
        }

        /// <summary>Whether a plot is wide enough to make two of the zone's narrowest.</summary>
        public static bool CanSplit(in Plot plot, ZoneRules zone) => zone != null && plot.Frontage >= 2f * zone.MinFrontage - 0.01f;

        /// <summary>
        /// Splits a plot across its frontage in two, each at least the zone's
        /// narrowest frontage: <paramref name="share"/> in [0, 1] picks where,
        /// to the half metre. The first part is on the plot's right as seen
        /// from the street and keeps its key; the rest gets <see cref="SplitKey"/>.
        /// </summary>
        public static bool TrySplit(in Plot plot, ZoneRules zone, float share, out Plot first, out Plot rest)
        {
            first = rest = default;
            if (!CanSplit(plot, zone)) return false;
            float f = plot.Frontage, min = zone.MinFrontage;
            float w = math.round(math.lerp(min, f - min, math.saturate(share)) * 2f) * 0.5f;
            w = math.clamp(w, min, f - min);
            Rect2 a = plot.Area;
            float lo = -a.HalfSize.x;
            first = plot;
            first.Area = new Rect2(a.Point(new float2(lo + w * 0.5f, 0f)), a.Forward, new float2(w * 0.5f, a.HalfSize.y));
            first.Ends = plot.Ends & (PlotEnds.OpenRight | PlotEnds.CornerRight);
            rest = plot;
            rest.Area = new Rect2(a.Point(new float2(lo + w + (f - w) * 0.5f, 0f)), a.Forward, new float2((f - w) * 0.5f, a.HalfSize.y));
            rest.Ends = plot.Ends & (PlotEnds.OpenLeft | PlotEnds.CornerLeft);
            rest.Key = SplitKey(plot.Key);
            return true;
        }

        /// <summary>
        /// Key of the rest of a split plot: its road and side (the high half)
        /// kept, a hash with the top bit set in the low half, which a laid
        /// plot's place along the road (half metres) never reaches.
        /// </summary>
        public static ulong SplitKey(ulong key) =>
            (key & 0xFFFFFFFF00000000UL) | 0x80000000UL | (math.hash(new uint2((uint)key, (uint)(key >> 32))) & 0x7FFFFFFFu);
    }
}
