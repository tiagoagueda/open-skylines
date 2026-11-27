using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>A rectangle on the map (min X, min Z, max X, max Z, in metres) where traffic is detailed.</summary>
    public readonly struct DetailRect : IEquatable<DetailRect>
    {
        public readonly float MinX, MinZ, MaxX, MaxZ;

        public DetailRect(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }

        public bool Contains(float x, float z) => x >= MinX && z >= MinZ && x <= MaxX && z <= MaxZ;

        /// <summary>Finite and not inside out.</summary>
        public bool IsValid =>
            float.IsFinite(MinX) && float.IsFinite(MinZ) && float.IsFinite(MaxX) && float.IsFinite(MaxZ) && MinX <= MaxX && MinZ <= MaxZ;

        public bool Equals(DetailRect other) => MinX == other.MinX && MinZ == other.MinZ && MaxX == other.MaxX && MaxZ == other.MaxZ;
        public override bool Equals(object obj) => obj is DetailRect other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(MinX, MinZ, MaxX, MaxZ);
        public override string ToString() => $"({MinX}, {MinZ})-({MaxX}, {MaxZ})";
    }

    /// <summary>
    /// What the players are looking at, for the traffic's detail area
    /// (<c>DetailMode.Views</c>): each player (a viewer) has up to
    /// <see cref="MaxRectsPerViewer"/> rectangles, one per view on their screen
    /// (the main camera, photo mode, a follow window), and traffic is detailed
    /// inside any rectangle of any player.
    ///
    /// <para><b>Determinism.</b> The views are simulation state. Cameras never
    /// write them: each machine sends its own player's views as a command, snapped
    /// to <see cref="CellMetres"/> squares and only when they change, so replays
    /// and lockstep multiplayer apply the same views at the same ticks, and the
    /// result never depends on where a camera happens to be on one machine.</para>
    /// </summary>
    public sealed class DetailViews
    {
        /// <summary>Views are snapped outwards to squares this size, so a small pan sends nothing.</summary>
        public const float CellMetres = 64f;

        /// <summary>One view never details more than this far from where it looks (a camera tilted to the horizon would take the whole map).</summary>
        public const float MaxReach = 1500f;

        /// <summary>Views one player can have at a time.</summary>
        public const int MaxRectsPerViewer = 4;

        readonly SortedDictionary<int, DetailRect[]> m_ByViewer = new();

        /// <summary>Players with at least one view.</summary>
        public int Count => m_ByViewer.Count;

        /// <summary>Every player's views, by player number.</summary>
        public IEnumerable<KeyValuePair<int, DetailRect[]>> All => m_ByViewer;

        public IReadOnlyList<DetailRect> Of(int viewer) => m_ByViewer.TryGetValue(viewer, out DetailRect[] rects) ? rects : Array.Empty<DetailRect>();

        /// <summary>
        /// Replaces <paramref name="viewer"/>'s views (none removes them). Invalid
        /// rectangles are dropped and at most <see cref="MaxRectsPerViewer"/> kept.
        /// Returns true when anything changed.
        /// </summary>
        public bool Set(int viewer, IReadOnlyList<DetailRect> rects)
        {
            var kept = new List<DetailRect>();
            if (rects != null)
            {
                foreach (DetailRect rect in rects)
                {
                    if (rect.IsValid && kept.Count < MaxRectsPerViewer)
                    {
                        kept.Add(rect);
                    }
                }
            }

            m_ByViewer.TryGetValue(viewer, out DetailRect[] old);
            if (kept.Count == 0)
            {
                return m_ByViewer.Remove(viewer);
            }

            if (old != null && old.Length == kept.Count)
            {
                bool same = true;
                for (int i = 0; i < old.Length && same; i++)
                {
                    same = old[i].Equals(kept[i]);
                }

                if (same)
                {
                    return false;
                }
            }

            m_ByViewer[viewer] = kept.ToArray();
            return true;
        }

        /// <summary>Inside any view of any player.</summary>
        public bool Contains(float x, float z)
        {
            foreach (DetailRect[] rects in m_ByViewer.Values)
            {
                foreach (DetailRect rect in rects)
                {
                    if (rect.Contains(x, z))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public void CopyFrom(DetailViews other)
        {
            m_ByViewer.Clear();
            foreach (KeyValuePair<int, DetailRect[]> pair in other.m_ByViewer)
            {
                m_ByViewer[pair.Key] = (DetailRect[])pair.Value.Clone();
            }
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_ByViewer.Count);
            foreach (KeyValuePair<int, DetailRect[]> pair in m_ByViewer)
            {
                w.Write(pair.Key);
                w.Write(pair.Value.Length);
                foreach (DetailRect rect in pair.Value)
                {
                    w.Write(rect.MinX);
                    w.Write(rect.MinZ);
                    w.Write(rect.MaxX);
                    w.Write(rect.MaxZ);
                }
            }
        }

        public static DetailViews Read(BinaryReader r)
        {
            var views = new DetailViews();
            int viewers = r.ReadInt32();
            for (int v = 0; v < viewers; v++)
            {
                int viewer = r.ReadInt32();
                int count = r.ReadInt32();
                if (count < 0 || count > 1024)
                {
                    throw new InvalidDataException($"Traffic detail views: {count} views for one player.");
                }

                var rects = new DetailRect[count];
                for (int i = 0; i < count; i++)
                {
                    rects[i] = new DetailRect(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                }

                views.Set(viewer, rects);
            }

            return views;
        }

        /// <summary>
        /// The rectangle a view details: the ground it sees (<paramref name="xs"/>,
        /// <paramref name="zs"/>: where the screen's corners and centre meet the ground)
        /// cut to <see cref="MaxReach"/> around where it looks, grown by one
        /// <see cref="CellMetres"/> square so traffic is detailed before it comes into
        /// sight, and snapped outwards to whole squares.
        /// </summary>
        public static DetailRect Snap(IReadOnlyList<float> xs, IReadOnlyList<float> zs, float focusX, float focusZ)
        {
            float minX = focusX, minZ = focusZ, maxX = focusX, maxZ = focusZ;
            for (int i = 0; i < xs.Count && i < zs.Count; i++)
            {
                if (!float.IsFinite(xs[i]) || !float.IsFinite(zs[i]))
                {
                    continue;
                }

                minX = Math.Min(minX, xs[i]);
                minZ = Math.Min(minZ, zs[i]);
                maxX = Math.Max(maxX, xs[i]);
                maxZ = Math.Max(maxZ, zs[i]);
            }

            minX = Math.Max(minX, focusX - MaxReach) - CellMetres;
            minZ = Math.Max(minZ, focusZ - MaxReach) - CellMetres;
            maxX = Math.Min(maxX, focusX + MaxReach) + CellMetres;
            maxZ = Math.Min(maxZ, focusZ + MaxReach) + CellMetres;
            return new DetailRect(
                MathF.Floor(minX / CellMetres) * CellMetres,
                MathF.Floor(minZ / CellMetres) * CellMetres,
                MathF.Ceiling(maxX / CellMetres) * CellMetres,
                MathF.Ceiling(maxZ / CellMetres) * CellMetres);
        }
    }
}
