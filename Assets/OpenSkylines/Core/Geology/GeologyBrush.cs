using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// One geology cell (level 0 of the geology layer, 64 m) and a unit: what a
    /// change sets, or what it found there before. For the strata depth and
    /// water table layers (<see cref="GeologyOverrides"/>) it holds the cell's
    /// code instead: read it as <see cref="Value"/>.
    /// </summary>
    public readonly struct GeologyCell : IEquatable<GeologyCell>
    {
        public readonly int X;
        public readonly int Z;
        public readonly GeologyUnit Unit;

        public GeologyCell(int x, int z, GeologyUnit unit)
        {
            X = x;
            Z = z;
            Unit = unit;
        }

        public GeologyCell(int x, int z, byte value) : this(x, z, (GeologyUnit)value)
        {
        }

        /// <summary>The cell's byte in its layer: the unit, or an override code.</summary>
        public byte Value => (byte)Unit;

        public bool Equals(GeologyCell other) => X == other.X && Z == other.Z && Unit == other.Unit;
        public override bool Equals(object obj) => obj is GeologyCell other && Equals(other);
        public override int GetHashCode() => (X * 73856093) ^ (Z * 19349663) ^ (int)Unit;
        public override string ToString() => $"({X}, {Z}) {Unit}";
    }

    /// <summary>
    /// What one brush stroke of the geology tool changed: each cell once, with
    /// the unit it had before the stroke first touched it, so undo can put it
    /// back. A stroke is many paint commands (the editor paints as the brush
    /// moves); a cell painted twice keeps its first value.
    /// </summary>
    public sealed class GeologyStroke
    {
        readonly List<GeologyCell> m_Before = new List<GeologyCell>();
        readonly HashSet<long> m_Seen = new HashSet<long>();

        /// <summary>The cells changed, with what each was before the stroke, in the order first changed.</summary>
        public IReadOnlyList<GeologyCell> Before => m_Before;

        public int Count => m_Before.Count;

        /// <summary>Notes that a cell of an override layer is about to change from a code; ignored when the stroke already changed it.</summary>
        public void Record(int x, int z, byte before) => Record(x, z, (GeologyUnit)before);

        /// <summary>Notes that a cell is about to change from <paramref name="before"/>; ignored when the stroke already changed it.</summary>
        public void Record(int x, int z, GeologyUnit before)
        {
            if (m_Seen.Add(((long)x << 32) | (uint)z))
            {
                m_Before.Add(new GeologyCell(x, z, before));
            }
        }

        /// <summary>Adds another record's cells (a later command of the same stroke): cells already here keep their value.</summary>
        public void Merge(GeologyStroke later)
        {
            if (later == null) return;
            foreach (GeologyCell c in later.m_Before) Record(c.X, c.Z, c.Unit);
        }
    }

    /// <summary>
    /// The scenario editor's geology brush: its size limits and the unit ids
    /// the console takes (<c>geology paint alluvium ...</c>). The tool itself is
    /// Presentation/Tools/GeologyTool.cs; see docs/GEOLOGY.md.
    /// </summary>
    public static class GeologyBrush
    {
        /// <summary>Half a geology cell: anything smaller can miss every cell centre.</summary>
        public const float MinRadius = 32f;
        public const float MaxRadius = 2_000f;
        public const float DefaultRadius = 200f;

        /// <summary>Strokes the tool can undo, at most.</summary>
        public const int UndoDepth = 32;

        /// <summary>The next brush size up or down ([ and ]), kept within the limits.</summary>
        public static float Resize(float radius, bool larger) =>
            larger ? Math.Min(MaxRadius, radius * 1.25f) : Math.Max(MinRadius, radius / 1.25f);

        /// <summary>The unit's id in the console: <c>coastal_marsh</c> for <see cref="GeologyUnit.CoastalMarsh"/>.</summary>
        public static string Id(GeologyUnit unit)
        {
            string name = unit.ToString();
            var sb = new System.Text.StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        /// <summary>The paintable unit with this console id (any case); false for unknown ids and <see cref="GeologyUnit.Unknown"/>.</summary>
        public static bool TryParse(string id, out GeologyUnit unit)
        {
            foreach (GeologyUnit u in GeologyUnits.All)
            {
                if (string.Equals(Id(u), id, StringComparison.OrdinalIgnoreCase))
                {
                    unit = u;
                    return true;
                }
            }

            unit = GeologyUnit.Unknown;
            return false;
        }
    }
}
