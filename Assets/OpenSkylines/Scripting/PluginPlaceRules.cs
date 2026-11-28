using System;
using System.Collections.Generic;

namespace OpenSkylines.Scripting
{
    /// <summary>One thing a place query found: its id, where it is and its fields.</summary>
    public sealed class PlaceRecord
    {
        public ulong Id;
        public double X, Z;
        public Dictionary<string, object> Fields = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>What the query layer keeps with it (a building's footprint), not returned to scripts.</summary>
        public object Tag;
    }

    /// <summary>
    /// A grid of square cells over the map (issue #587): each thing is listed
    /// in every cell its reach (a circle around its centre: half a
    /// building's diagonal) touches, so a search looks only at the cells
    /// around it instead of everything. It only narrows what is looked at:
    /// results go through <see cref="PluginPlaceRules.Nearest"/> as a full
    /// scan's would, so they are the same. Unity-free.
    /// </summary>
    public sealed class PlaceGrid
    {
        /// <summary>The side of a cell, metres.</summary>
        public const double CellSize = 64;

        readonly Dictionary<long, List<PlaceRecord>> m_Cells = new Dictionary<long, List<PlaceRecord>>();
        readonly Dictionary<ulong, PlaceRecord> m_ById = new Dictionary<ulong, PlaceRecord>();

        public int Count => m_ById.Count;

        static int Cell(double v) => (int)Math.Floor(v / CellSize);

        static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        /// <summary>Lists a thing (ids are unique; a second with the same id is ignored).</summary>
        public void Add(PlaceRecord r, double reach = 0)
        {
            if (r == null || m_ById.ContainsKey(r.Id)) return;
            m_ById[r.Id] = r;
            reach = Math.Max(0, Math.Min(reach, PluginPlaceRules.MaxRadius));
            for (int cx = Cell(r.X - reach); cx <= Cell(r.X + reach); cx++)
            {
                for (int cz = Cell(r.Z - reach); cz <= Cell(r.Z + reach); cz++)
                {
                    long k = Key(cx, cz);
                    if (!m_Cells.TryGetValue(k, out List<PlaceRecord> list)) m_Cells[k] = list = new List<PlaceRecord>();
                    list.Add(r);
                }
            }
        }

        /// <summary>The thing with this id, or null.</summary>
        public PlaceRecord Find(ulong id) => m_ById.TryGetValue(id, out PlaceRecord r) ? r : null;

        /// <summary>
        /// Every thing listed in a cell the square around the circle touches,
        /// each once, sorted by id: all whose centre is within
        /// <paramref name="radius"/>, and all whose reach covers the centre.
        /// </summary>
        public List<PlaceRecord> Candidates(double x, double z, double radius)
        {
            radius = Math.Max(0, radius);
            var seen = new HashSet<ulong>();
            var result = new List<PlaceRecord>();
            for (int cx = Cell(x - radius); cx <= Cell(x + radius); cx++)
            {
                for (int cz = Cell(z - radius); cz <= Cell(z + radius); cz++)
                {
                    if (!m_Cells.TryGetValue(Key(cx, cz), out List<PlaceRecord> list)) continue;
                    foreach (PlaceRecord r in list)
                    {
                        if (seen.Add(r.Id)) result.Add(r);
                    }
                }
            }

            result.Sort((a, b) => a.Id.CompareTo(b.Id));
            return result;
        }

        /// <summary>What <see cref="PluginPlaceRules.Nearest"/> gives over everything, looking only at the cells around: how many were looked at in <paramref name="scanned"/>.</summary>
        public List<PlaceRecord> Nearest(double x, double z, double radius, int limit, out int scanned)
        {
            List<PlaceRecord> candidates = Candidates(x, z, radius);
            scanned = candidates.Count;
            return PluginPlaceRules.Nearest(candidates, x, z, radius, limit);
        }
    }

    /// <summary>
    /// The limits and order of the plugin API's place queries (issue #587,
    /// docs/PLUGINS.md "Queries about places"): how far a search reaches,
    /// how many records it returns, what each costs against the plugin's
    /// instruction budget, and the order (nearest first, then by id), which
    /// does not depend on how the simulation stores things, so every machine
    /// returns the same list. Unity-free: tested in .NET.
    /// </summary>
    public static class PluginPlaceRules
    {
        /// <summary>The widest search, metres.</summary>
        public const double MaxRadius = 2000;

        /// <summary>The most records one query returns.</summary>
        public const int MaxLimit = 500;

        /// <summary>Records returned when the script names no limit.</summary>
        public const int DefaultLimit = 100;

        /// <summary>Instructions charged for each thing a query looks at.</summary>
        public const int CostPerScanned = 20;

        /// <summary>Instructions charged for each record it returns.</summary>
        public const int CostPerRecord = 200;

        /// <summary>The radius a script asked for, checked: from 0 to <see cref="MaxRadius"/>.</summary>
        public static double Radius(double asked, string query)
        {
            if (double.IsNaN(asked) || asked < 0 || asked > MaxRadius)
            {
                throw new ArgumentException($"{query}: 'radius' must be from 0 to {MaxRadius} metres");
            }

            return asked;
        }

        /// <summary>The limit a script asked for, checked: from 1 to <see cref="MaxLimit"/>.</summary>
        public static int Limit(long asked, string query)
        {
            if (asked < 1 || asked > MaxLimit)
            {
                throw new ArgumentException($"{query}: 'limit' must be from 1 to {MaxLimit}");
            }

            return (int)asked;
        }

        /// <summary>True when (x, z) is within <paramref name="radius"/> of the centre (on the ground, ignoring height).</summary>
        public static bool Within(double cx, double cz, double radius, double x, double z)
        {
            double dx = x - cx, dz = z - cz;
            return dx * dx + dz * dz <= radius * radius;
        }

        /// <summary>
        /// The records within the circle, nearest first (ties by id), at most
        /// <paramref name="limit"/>. Distances are compared squared, in
        /// doubles, from the stored coordinates: the same order everywhere.
        /// </summary>
        public static List<PlaceRecord> Nearest(IEnumerable<PlaceRecord> found, double cx, double cz, double radius, int limit)
        {
            var near = new List<(double d, PlaceRecord r)>();
            foreach (PlaceRecord r in found)
            {
                double dx = r.X - cx, dz = r.Z - cz;
                double d = dx * dx + dz * dz;
                if (d <= radius * radius) near.Add((d, r));
            }

            near.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : a.r.Id.CompareTo(b.r.Id));
            var result = new List<PlaceRecord>(Math.Min(limit, near.Count));
            for (int i = 0; i < near.Count && i < limit; i++) result.Add(near[i].r);
            return result;
        }

        /// <summary>A record as the plain data a query returns: its fields with <c>id</c>, <c>x</c> and <c>z</c>.</summary>
        public static Dictionary<string, object> ToData(PlaceRecord r)
        {
            var d = new Dictionary<string, object>(r.Fields, StringComparer.Ordinal)
            {
                ["id"] = (double)r.Id,
                ["x"] = r.X,
                ["z"] = r.Z,
            };
            return d;
        }
    }
}
