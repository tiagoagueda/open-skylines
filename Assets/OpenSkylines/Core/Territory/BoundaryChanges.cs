using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Territory
{
    /// <summary>A cell of the territory layer's finest level, by column and row.</summary>
    public readonly struct TerritoryCell : IEquatable<TerritoryCell>
    {
        public readonly int I;
        public readonly int J;

        public TerritoryCell(int i, int j)
        {
            I = i;
            J = j;
        }

        public bool Equals(TerritoryCell other) => I == other.I && J == other.J;
        public override bool Equals(object obj) => obj is TerritoryCell c && Equals(c);
        public override int GetHashCode() => I * 397 ^ J;
        public override string ToString() => $"({I}, {J})";
    }

    /// <summary>
    /// The municipal boundary changing in a game (issue #337): annexation, a
    /// neighbour's land within an area becoming the governed municipality's,
    /// and merger, all of a neighbour's land becoming it. Works on any grid
    /// of territory values read through <c>cell(i, j)</c> (the territory
    /// layer's finest level in the game), so it is pure and tested in .NET;
    /// the commands (<c>AnnexTerritoryCommand</c>, <c>MergeNeighbourCommand</c>)
    /// redraw the layer and shrink or retire the neighbour's record
    /// (<see cref="NeighbourSet.Cede"/>, <see cref="NeighbourSet.Merge"/>).
    /// </summary>
    public static class BoundaryChanges
    {
        /// <summary>
        /// The cells in the block from (<paramref name="i0"/>, <paramref name="j0"/>)
        /// to (<paramref name="i1"/>, <paramref name="j1"/>), both included and
        /// clamped to the grid, whose value is <paramref name="value"/> and for
        /// which <paramref name="inArea"/> holds (every one when null), row by row.
        /// </summary>
        public static List<TerritoryCell> CellsOf(Func<int, int, byte> cell, byte value, int columns, int rows,
            int i0, int j0, int i1, int j1, Func<int, int, bool> inArea = null)
        {
            var found = new List<TerritoryCell>();
            i0 = Math.Max(0, i0);
            j0 = Math.Max(0, j0);
            i1 = Math.Min(columns - 1, i1);
            j1 = Math.Min(rows - 1, j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if (cell(i, j) == value && (inArea == null || inArea(i, j))) found.Add(new TerritoryCell(i, j));
                }
            }

            return found;
        }

        /// <summary>How many cells of the grid have <paramref name="value"/>.</summary>
        public static long Count(Func<int, int, byte> cell, byte value, int columns, int rows)
        {
            long count = 0;
            for (int j = 0; j < rows; j++)
            {
                for (int i = 0; i < columns; i++)
                {
                    if (cell(i, j) == value) count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Whether any of <paramref name="cells"/> touches the governed
        /// municipality (<see cref="TerritorySet.Governed"/>) across a side:
        /// only land that borders it can be annexed or merged, so the
        /// municipality stays in one piece.
        /// </summary>
        public static bool Borders(Func<int, int, byte> cell, IReadOnlyList<TerritoryCell> cells, int columns, int rows)
        {
            foreach (TerritoryCell c in cells)
            {
                if ((c.I > 0 && cell(c.I - 1, c.J) == TerritorySet.Governed) ||
                    (c.I + 1 < columns && cell(c.I + 1, c.J) == TerritorySet.Governed) ||
                    (c.J > 0 && cell(c.I, c.J - 1) == TerritorySet.Governed) ||
                    (c.J + 1 < rows && cell(c.I, c.J + 1) == TerritorySet.Governed))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Square metres to hectares, rounded to a tenth (at least a tenth), for proposals' titles.</summary>
        public static double Hectares(long cells, double cellSizeM) => Math.Round(Math.Max(cells * cellSizeM * cellSizeM / 10_000.0, 0.1), 1);
    }
}
