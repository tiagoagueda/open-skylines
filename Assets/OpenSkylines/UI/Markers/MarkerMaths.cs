using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.UI
{
    /// <summary>How far a site or road works has come (issue #670), from its start and end on the calendar.</summary>
    public static class SiteProgress
    {
        /// <summary>The share of the time gone, 0 to 1: 0 before the start (waiting for a permit), 1 at the end or when it takes no time.</summary>
        public static float Fraction(long startMs, long endMs, long nowMs)
        {
            if (endMs <= startMs || nowMs >= endMs) return 1f;
            if (nowMs <= startMs) return 0f;
            return (float)((nowMs - startMs) / (double)(endMs - startMs));
        }

        /// <summary>Days left until the end, a part day counting as a whole one; 0 at the end.</summary>
        public static int DaysLeft(long endMs, long nowMs) =>
            nowMs >= endMs ? 0 : (int)Math.Min(int.MaxValue, (endMs - nowMs + GameCalendar.MsPerDay - 1) / GameCalendar.MsPerDay);
    }

    /// <summary>
    /// Which plots a road reaches (issue #662): road centre lines cut into
    /// straight pieces, in a grid of square cells, so one question costs a few
    /// pieces however long the city's streets are. A point is reached within
    /// <see cref="Margin"/> metres of a road's edge.
    /// </summary>
    public sealed class RoadReachGrid
    {
        const float CellMetres = 64f;

        struct Piece
        {
            public float AX, AZ, BX, BZ, Reach;
        }

        readonly Dictionary<long, List<Piece>> m_Cells = new Dictionary<long, List<Piece>>();

        public readonly float Margin;

        public RoadReachGrid(float margin = 30f) => Margin = margin;

        public void Clear() => m_Cells.Clear();

        /// <summary>Adds a straight piece of a road's centre line, <paramref name="halfWidth"/> metres to either side of it.</summary>
        public void Add(float ax, float az, float bx, float bz, float halfWidth)
        {
            var piece = new Piece { AX = ax, AZ = az, BX = bx, BZ = bz, Reach = halfWidth + Margin };
            int x0 = Cell(Math.Min(ax, bx) - piece.Reach), x1 = Cell(Math.Max(ax, bx) + piece.Reach);
            int z0 = Cell(Math.Min(az, bz) - piece.Reach), z1 = Cell(Math.Max(az, bz) + piece.Reach);
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    long key = Key(x, z);
                    if (!m_Cells.TryGetValue(key, out List<Piece> list)) m_Cells[key] = list = new List<Piece>();
                    list.Add(piece);
                }
            }
        }

        public bool Reaches(float x, float z)
        {
            if (!m_Cells.TryGetValue(Key(Cell(x), Cell(z)), out List<Piece> list)) return false;
            foreach (Piece p in list)
            {
                float dx = p.BX - p.AX, dz = p.BZ - p.AZ;
                float length = dx * dx + dz * dz;
                float t = length > 0f ? Math.Max(0f, Math.Min(1f, ((x - p.AX) * dx + (z - p.AZ) * dz) / length)) : 0f;
                float ex = p.AX + dx * t - x, ez = p.AZ + dz * t - z;
                if (ex * ex + ez * ez <= p.Reach * p.Reach) return true;
            }

            return false;
        }

        static int Cell(float v) => (int)Math.Floor(v / CellMetres);

        static long Key(int x, int z) => ((long)x << 32) | (uint)z;
    }

    /// <summary>
    /// Which markers over the city are drawn: the nearest first, none within
    /// <c>spacing</c> screen units of one already taken, and no more than a
    /// pool's worth. Keeps the cost and the clutter bounded whatever the city's size.
    /// </summary>
    public sealed class MarkerSelector
    {
        public struct Candidate
        {
            /// <summary>The caller's own number for it.</summary>
            public int Index;

            /// <summary>Distance from the camera (or its square): only the order counts. Ties go to the lower index.</summary>
            public float Distance;

            /// <summary>Where it falls on screen.</summary>
            public float X, Y;
        }

        static readonly Comparison<Candidate> s_Nearest = (a, b) =>
        {
            int c = a.Distance.CompareTo(b.Distance);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        };

        readonly Dictionary<long, List<Candidate>> m_Taken = new Dictionary<long, List<Candidate>>();

        /// <summary>Puts the indices chosen in <paramref name="chosen"/>, nearest first. Sorts <paramref name="candidates"/>.</summary>
        public void Select(List<Candidate> candidates, int max, float spacing, List<int> chosen)
        {
            chosen.Clear();
            m_Taken.Clear();
            candidates.Sort(s_Nearest);
            float cell = Math.Max(1f, spacing);
            foreach (Candidate c in candidates)
            {
                if (chosen.Count >= max) break;
                int cx = (int)Math.Floor(c.X / cell), cy = (int)Math.Floor(c.Y / cell);
                if (Crowded(c, cx, cy, spacing)) continue;
                long key = ((long)cx << 32) | (uint)cy;
                if (!m_Taken.TryGetValue(key, out List<Candidate> list)) m_Taken[key] = list = new List<Candidate>();
                list.Add(c);
                chosen.Add(c.Index);
            }
        }

        bool Crowded(in Candidate c, int cx, int cy, float spacing)
        {
            for (int x = cx - 1; x <= cx + 1; x++)
            {
                for (int y = cy - 1; y <= cy + 1; y++)
                {
                    if (!m_Taken.TryGetValue(((long)x << 32) | (uint)y, out List<Candidate> list)) continue;
                    foreach (Candidate o in list)
                    {
                        float dx = o.X - c.X, dy = o.Y - c.Y;
                        if (dx * dx + dy * dy < spacing * spacing) return true;
                    }
                }
            }

            return false;
        }
    }
}
