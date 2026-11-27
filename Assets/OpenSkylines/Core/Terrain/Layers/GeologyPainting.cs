using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Changes to the geology layer, recording what each changed cell was so
    /// the editor's tool can undo a stroke (<see cref="GeologyStroke"/>). Who may
    /// change it (only the scenario editor) is checked by the commands
    /// (Commands/GeologyCommands.cs). Changes are layer overrides, saved with
    /// the scenario or game like the land-use plan.
    /// </summary>
    public static class GeologyPainting
    {
        /// <summary>
        /// Paints a unit on the cells whose centres lie within the radius.
        /// Adds what each changed cell was to <paramref name="before"/> when
        /// given. Returns the number of cells changed.
        /// </summary>
        public static int Paint(CategoryLayer layer, float2 centre, float radius, GeologyUnit unit, GeologyStroke before = null)
        {
            if (layer == null || !GeologyUnits.IsKnown((byte)unit))
            {
                return 0;
            }

            MapDefinition map = layer.Map;
            int2 lo = math.max((int2)math.floor((centre - radius - map.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - map.Min) / layer.CellSize), new int2(layer.CellsX(0) - 1, layer.CellsZ(0) - 1));
            var cells = new List<int2>();
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (math.distance(layer.CellPosition(0, i, j), centre) > radius)
                    {
                        continue;
                    }

                    byte now = layer.Get(0, i, j);
                    if (now == (byte)unit)
                    {
                        continue;
                    }

                    before?.Record(i, j, (GeologyUnit)now);
                    cells.Add(new int2(i, j));
                }
            }

            return cells.Count == 0 ? 0 : layer.SetCells(cells, (byte)unit);
        }

        /// <summary>
        /// Sets cells to the units given (undo puts back a stroke's
        /// <see cref="GeologyStroke.Before"/>). Cells outside the layer are
        /// skipped, and so is "no data" (0) except where the map itself has it. Adds what each changed cell was to
        /// <paramref name="before"/> when given. Returns the number changed.
        /// </summary>
        public static int Set(CategoryLayer layer, IReadOnlyList<GeologyCell> cells, GeologyStroke before = null)
        {
            if (layer == null || cells == null)
            {
                return 0;
            }

            var byUnit = new Dictionary<GeologyUnit, List<int2>>();
            foreach (GeologyCell c in cells)
            {
                if (c.X < 0 || c.Z < 0 || c.X >= layer.CellsX(0) || c.Z >= layer.CellsZ(0))
                {
                    continue;
                }

                // 0 is "no data" (an import's gap, read as invented geology): it may only be put back where the map has it.
                if (!GeologyUnits.IsKnown((byte)c.Unit) && !(c.Unit == GeologyUnit.Unknown && layer.Original(0, c.X, c.Z) == 0))
                {
                    continue;
                }

                byte now = layer.Get(0, c.X, c.Z);
                if (now == (byte)c.Unit)
                {
                    continue;
                }

                before?.Record(c.X, c.Z, (GeologyUnit)now);
                if (!byUnit.TryGetValue(c.Unit, out List<int2> list))
                {
                    byUnit[c.Unit] = list = new List<int2>();
                }

                list.Add(new int2(c.X, c.Z));
            }

            int changed = 0;
            foreach (KeyValuePair<GeologyUnit, List<int2>> pair in byUnit)
            {
                changed += layer.SetCells(pair.Value, (byte)pair.Key);
            }

            return changed;
        }

        /// <summary>
        /// Paints an override code (<see cref="GeologyOverrides"/>: a strata
        /// depth or water table, or <see cref="GeologyOverrides.Natural"/> to
        /// clear) on the cells of an override layer whose centres lie within the
        /// radius. Adds what each changed cell was to <paramref name="before"/>
        /// when given. Returns the number of cells changed.
        /// </summary>
        public static int PaintCode(CategoryLayer layer, float2 centre, float radius, byte code, GeologyStroke before = null)
        {
            if (layer == null || code > GeologyOverrides.MaxCode)
            {
                return 0;
            }

            MapDefinition map = layer.Map;
            int2 lo = math.max((int2)math.floor((centre - radius - map.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - map.Min) / layer.CellSize), new int2(layer.CellsX(0) - 1, layer.CellsZ(0) - 1));
            var cells = new List<int2>();
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (math.distance(layer.CellPosition(0, i, j), centre) > radius)
                    {
                        continue;
                    }

                    byte now = layer.Get(0, i, j);
                    if (now == code)
                    {
                        continue;
                    }

                    before?.Record(i, j, now);
                    cells.Add(new int2(i, j));
                }
            }

            return cells.Count == 0 ? 0 : layer.SetCells(cells, code);
        }

        /// <summary>
        /// Sets cells of an override layer to the codes given (<see cref="GeologyCell.Value"/>;
        /// undo puts back a stroke's <see cref="GeologyStroke.Before"/>). Cells
        /// outside the layer and codes above <see cref="GeologyOverrides.MaxCode"/>
        /// are skipped. Returns the number changed.
        /// </summary>
        public static int SetCodes(CategoryLayer layer, IReadOnlyList<GeologyCell> cells, GeologyStroke before = null)
        {
            if (layer == null || cells == null)
            {
                return 0;
            }

            var byCode = new Dictionary<byte, List<int2>>();
            foreach (GeologyCell c in cells)
            {
                if (c.X < 0 || c.Z < 0 || c.X >= layer.CellsX(0) || c.Z >= layer.CellsZ(0) || c.Value > GeologyOverrides.MaxCode)
                {
                    continue;
                }

                byte now = layer.Get(0, c.X, c.Z);
                if (now == c.Value)
                {
                    continue;
                }

                before?.Record(c.X, c.Z, now);
                if (!byCode.TryGetValue(c.Value, out List<int2> list))
                {
                    byCode[c.Value] = list = new List<int2>();
                }

                list.Add(new int2(c.X, c.Z));
            }

            int changed = 0;
            foreach (KeyValuePair<byte, List<int2>> pair in byCode)
            {
                changed += layer.SetCells(pair.Value, pair.Key);
            }

            return changed;
        }
    }
}
