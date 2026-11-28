using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Geology
{
    /// <summary>What a resource's amounts are counted in.</summary>
    public enum ResourceUnit : byte
    {
        Tonnes = 0,
        /// <summary>Heat that can be drawn (geothermal), megawatt hours.</summary>
        MegawattHours = 1,
    }

    /// <summary>Which amounts a reading or the map shows.</summary>
    public enum ResourceView : byte
    {
        /// <summary>What is really in the ground (the scenario editor, the game's own rules).</summary>
        True = 0,
        /// <summary>What surveys have found: nothing where nobody has looked.</summary>
        Known = 1,
    }

    /// <summary>
    /// Natural resources by the amount (issue #121; docs/GEOLOGY.md "Resource
    /// amounts"): how much of each <see cref="ResourceKind"/> lies in each
    /// 32 m cell, at which depths, how much has been taken out, and what
    /// surveys say is there.
    ///
    /// <list type="bullet">
    /// <item>The original amount is never stored: it follows from the deposits
    /// of the geology column at the cell's centre (<see cref="GeologyModel.ColumnAt"/>,
    /// generated from the seed or from imported geological maps), times the
    /// cell's area, the kind's yield per cubic metre and the deposit's grade.</item>
    /// <item>What has been taken out is a saved number layer per kind
    /// (<see cref="ExtractedLayerName"/>, tonnes or MWh per cell). Extraction
    /// works from the top of the shallowest deposit down, so what is left
    /// at a depth is known too (<see cref="RemainingBetween"/>).</item>
    /// <item>What surveys found (issue #133) is two saved layers per kind:
    /// the estimate of the original amount (<see cref="SurveyLayerName"/>)
    /// and its uncertainty (<see cref="UncertaintyLayerName"/>, per mille,
    /// 1000 = never surveyed). The known amount left is the estimate less
    /// what was taken out.</item>
    /// </list>
    ///
    /// Saved with the other number layers in <c>core.number-layers</c>; an
    /// older save has none of these layers, so nothing has been taken out and
    /// nothing surveyed. Plain C#, deterministic, main thread only (the
    /// geology model reads the map's tile caches).
    /// </summary>
    public sealed class ResourceDeposits
    {
        /// <summary>Cell size of the layers, metres.</summary>
        public const float CellMetres = 32f;

        /// <summary>Uncertainty of a cell nobody has surveyed, per mille.</summary>
        public const int Unsurveyed = 1000;

        /// <summary>Every kind with deposits, in enum order.</summary>
        public static readonly ResourceKind[] Kinds =
        {
            ResourceKind.SandGravel, ResourceKind.BrickClay, ResourceKind.Limestone, ResourceKind.BuildingStone, ResourceKind.Coal,
            ResourceKind.Oil, ResourceKind.NaturalGas, ResourceKind.MetalOre, ResourceKind.Salt, ResourceKind.Geothermal,
        };

        public readonly GeologyModel Model;
        public readonly NumberLayerSet Layers;

        public ResourceDeposits(GeologyModel model, NumberLayerSet layers)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            Layers = layers ?? throw new ArgumentNullException(nameof(layers));
        }

        static ResourceDeposits s_Last;

        /// <summary>The deposits of a map's geology and layers; the same object while both stay the same.</summary>
        public static ResourceDeposits Of(GeologyModel model, NumberLayerSet layers)
        {
            ResourceDeposits last = s_Last;
            if (last != null && last.Model == model && last.Layers == layers) return last;
            return s_Last = new ResourceDeposits(model, layers);
        }

        // ---- Kinds ---------------------------------------------------------

        /// <summary>Plain id used in layer names and the console: <c>sand-gravel</c>, <c>oil</c>...</summary>
        public static string Id(ResourceKind kind) => kind switch
        {
            ResourceKind.SandGravel => "sand-gravel",
            ResourceKind.BrickClay => "brick-clay",
            ResourceKind.Limestone => "limestone",
            ResourceKind.BuildingStone => "building-stone",
            ResourceKind.Coal => "coal",
            ResourceKind.Oil => "oil",
            ResourceKind.NaturalGas => "natural-gas",
            ResourceKind.MetalOre => "metal-ore",
            ResourceKind.Salt => "salt",
            ResourceKind.Geothermal => "geothermal",
            _ => "none",
        };

        /// <summary>The kind with that <see cref="Id"/> (or enum name, any case); None if there is none.</summary>
        public static ResourceKind Parse(string id)
        {
            if (string.IsNullOrEmpty(id)) return ResourceKind.None;
            foreach (ResourceKind kind in Kinds)
            {
                if (string.Equals(Id(kind), id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kind.ToString(), id, StringComparison.OrdinalIgnoreCase))
                {
                    return kind;
                }
            }

            return ResourceKind.None;
        }

        public static ResourceUnit UnitOf(ResourceKind kind) =>
            kind == ResourceKind.Geothermal ? ResourceUnit.MegawattHours : ResourceUnit.Tonnes;

        /// <summary>
        /// What a cubic metre of deposit at full grade gives: tonnes in place
        /// for solids; for oil and gas the recoverable tonnes (porosity 0.2,
        /// three quarters filled, a third to two thirds recovered); for
        /// geothermal the MWh of heat drawn (2.5 MJ/m³K over 50 K, a tenth
        /// recovered).
        /// </summary>
        public static float YieldPerCubicMetre(ResourceKind kind) => kind switch
        {
            ResourceKind.SandGravel => 1.9f,
            ResourceKind.BrickClay => 1.9f,
            ResourceKind.Limestone => 2.5f,
            ResourceKind.BuildingStone => 2.6f,
            ResourceKind.Coal => 1.35f,
            ResourceKind.Oil => 0.04f,
            ResourceKind.NaturalGas => 0.03f,
            ResourceKind.MetalOre => 3f,
            ResourceKind.Salt => 2.1f,
            ResourceKind.Geothermal => 0.0035f,
            _ => 0f,
        };

        /// <summary>
        /// The deposit kinds an industry's <c>resource</c> (core.economy's
        /// goods.lua) works: aggregates are sand and gravel, limestone and
        /// building stone; clay brick clay; oil_gas oil and natural gas. Empty
        /// for resources that are not underground (fish, forest) and unknown ones.
        /// </summary>
        public static ResourceKind[] ForIndustryResource(string resource) => resource switch
        {
            "aggregates" => new[] { ResourceKind.SandGravel, ResourceKind.Limestone, ResourceKind.BuildingStone },
            "clay" => new[] { ResourceKind.BrickClay },
            "metal_ore" => new[] { ResourceKind.MetalOre },
            "oil_gas" => new[] { ResourceKind.Oil, ResourceKind.NaturalGas },
            "coal" => new[] { ResourceKind.Coal },
            "salt" => new[] { ResourceKind.Salt },
            "geothermal" => new[] { ResourceKind.Geothermal },
            _ => Array.Empty<ResourceKind>(),
        };

        public static string ExtractedLayerName(ResourceKind kind) => "resource-extracted-" + Id(kind);
        public static string SurveyLayerName(ResourceKind kind) => "resource-survey-" + Id(kind);
        public static string UncertaintyLayerName(ResourceKind kind) => "resource-uncertainty-" + Id(kind);

        /// <summary>Name of the derived layer the map mode draws (one, refilled for the kind shown).</summary>
        public const string ViewLayerName = "resource-view";

        // ---- Layers --------------------------------------------------------

        /// <summary>What has been taken out of each cell, made empty if there is none.</summary>
        public NumberLayer Extracted(ResourceKind kind) =>
            Layers.GetOrCreateMetres(ExtractedLayerName(kind), NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, negligible: 1e-3f);

        /// <summary>The surveys' estimates of each cell's original amount, made empty if there is none.</summary>
        public NumberLayer Survey(ResourceKind kind) =>
            Layers.GetOrCreateMetres(SurveyLayerName(kind), NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, negligible: 1e-3f);

        /// <summary>How uncertain each cell's estimate is, per mille (<see cref="Unsurveyed"/> where nobody looked).</summary>
        public NumberLayer Uncertainty(ResourceKind kind) =>
            Layers.GetOrCreateMetres(UncertaintyLayerName(kind), NumberLayerKind.Saved, CellMetres, baseline: Unsurveyed, min: 0f, max: Unsurveyed, negligible: 0.5f);

        /// <summary>The cells' grid, shared by all the resource layers (the derived view layer's, so reading makes no saved layer).</summary>
        public NumberLayer Grid => ViewLayer();

        public void CellOf(float x, float z, out int i, out int j) => Grid.CellOf(x, z, out i, out j);

        float Value(string name, int i, int j, float otherwise)
        {
            NumberLayer layer = Layers.Get(name);
            return layer == null ? otherwise : layer.Get(i, j);
        }

        // ---- The truth -----------------------------------------------------

        /// <summary>Plan area of a cell, square metres.</summary>
        public float CellArea
        {
            get
            {
                float size = Grid.CellSize;
                return size * size;
            }
        }

        /// <summary>The deposits of a kind under a cell's centre, shallowest first.</summary>
        public Deposit[] DepositsAt(ResourceKind kind, int i, int j)
        {
            NumberLayer grid = Grid;
            float x = grid.CellX(i), z = grid.CellZ(j);
            if ((Model.ResourceMask(x, z) & (1u << (int)kind)) == 0) return Array.Empty<Deposit>();

            var list = new List<Deposit>();
            foreach (Deposit d in Model.ColumnAt(x, z).Deposits)
            {
                if (d.Kind == kind && d.TopY > d.BottomY) list.Add(d);
            }

            // Stable insertion sort by top, highest first (a few deposits at most).
            for (int a = 1; a < list.Count; a++)
            {
                Deposit d = list[a];
                int b = a - 1;
                while (b >= 0 && list[b].TopY < d.TopY)
                {
                    list[b + 1] = list[b];
                    b--;
                }

                list[b + 1] = d;
            }

            return list.ToArray();
        }

        /// <summary>Amount a metre of this deposit's thickness holds in a cell.</summary>
        float PerMetre(in Deposit d, float area) => area * YieldPerCubicMetre(d.Kind) * d.GradePermille / 1000f;

        /// <summary>What was in a cell before anyone dug: tonnes (MWh for geothermal).</summary>
        public float Original(ResourceKind kind, int i, int j) => OriginalBetween(kind, i, j, float.PositiveInfinity, float.NegativeInfinity);

        /// <summary>What was in a cell between two elevations before anyone dug.</summary>
        public float OriginalBetween(ResourceKind kind, int i, int j, float topY, float bottomY)
        {
            float area = CellArea;
            double sum = 0;
            foreach (Deposit d in DepositsAt(kind, i, j))
            {
                float overlap = Math.Min(d.TopY, topY) - Math.Max(d.BottomY, bottomY);
                if (overlap > 0f) sum += overlap * PerMetre(d, area);
            }

            return (float)sum;
        }

        /// <summary>What has been taken out of a cell.</summary>
        public float ExtractedAt(ResourceKind kind, int i, int j) => Value(ExtractedLayerName(kind), i, j, 0f);

        /// <summary>What is left in a cell.</summary>
        public float Remaining(ResourceKind kind, int i, int j) => Math.Max(0f, Original(kind, i, j) - ExtractedAt(kind, i, j));

        /// <summary>
        /// What is left in a cell between two elevations: extraction has eaten
        /// each deposit from its top down, shallowest deposit first.
        /// </summary>
        public float RemainingBetween(ResourceKind kind, int i, int j, float topY, float bottomY)
        {
            float area = CellArea;
            double taken = ExtractedAt(kind, i, j);
            double sum = 0;
            foreach (Deposit d in DepositsAt(kind, i, j))
            {
                float perMetre = PerMetre(d, area);
                if (perMetre <= 0f) continue;
                double whole = perMetre * (double)(d.TopY - d.BottomY);
                double eaten = Math.Min(taken, whole);
                taken -= eaten;
                float top = d.TopY - (float)(eaten / perMetre);
                float overlap = Math.Min(top, topY) - Math.Max(d.BottomY, bottomY);
                if (overlap > 0f) sum += overlap * perMetre;
            }

            return (float)sum;
        }

        /// <summary>
        /// Takes up to <paramref name="amount"/> out of a cell, no deeper than
        /// <paramref name="floorY"/> (a quarry's floor; negative infinity for
        /// wells that reach it all). Returns what was taken.
        /// </summary>
        public float Extract(ResourceKind kind, int i, int j, float amount, float floorY = float.NegativeInfinity)
        {
            if (!(amount > 0f)) return 0f;
            float available = RemainingBetween(kind, i, j, float.PositiveInfinity, floorY);
            float taken = Math.Min(amount, available);
            if (taken <= 0f) return 0f;
            NumberLayer layer = Extracted(kind);
            layer.Add(i, j, taken);
            layer.Flush();
            return taken;
        }

        /// <summary>
        /// Takes up to <paramref name="amount"/> out of the cells whose centres
        /// lie within <paramref name="radius"/> of a point (the nearest cell if
        /// none does), shared by what each has above the floor; cells in
        /// order, so every machine takes the same. Returns what was taken.
        /// </summary>
        public float ExtractAround(ResourceKind kind, float x, float z, float radius, float amount, float floorY = float.NegativeInfinity)
        {
            if (!(amount > 0f)) return 0f;
            List<(int i, int j)> cells = CellsAround(x, z, radius);
            var available = new float[cells.Count];
            double total = 0;
            for (int n = 0; n < cells.Count; n++)
            {
                available[n] = RemainingBetween(kind, cells[n].i, cells[n].j, float.PositiveInfinity, floorY);
                total += available[n];
            }

            if (total <= 0) return 0f;
            double share = Math.Min(1.0, amount / total);
            NumberLayer layer = Extracted(kind);
            double taken = 0;
            for (int n = 0; n < cells.Count; n++)
            {
                float take = (float)(available[n] * share);
                if (take <= 0f) continue;
                layer.Add(cells[n].i, cells[n].j, take);
                taken += take;
            }

            layer.Flush();
            return (float)taken;
        }

        /// <summary>The cells whose centres lie within a radius of a point, by Z then X; the nearest cell when none does.</summary>
        public List<(int i, int j)> CellsAround(float x, float z, float radius)
        {
            NumberLayer grid = Grid;
            var cells = new List<(int, int)>();
            grid.CellOf(x - radius, z - radius, out int i0, out int j0);
            grid.CellOf(x + radius, z + radius, out int i1, out int j1);
            float r2 = radius * radius;
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float dx = grid.CellX(i) - x, dz = grid.CellZ(j) - z;
                    if (dx * dx + dz * dz <= r2) cells.Add((i, j));
                }
            }

            if (cells.Count == 0)
            {
                grid.CellOf(x, z, out int i, out int j);
                cells.Add((i, j));
            }

            return cells;
        }

        // ---- What is known -------------------------------------------------

        /// <summary>How uncertain the known amount of a cell is, per mille (<see cref="Unsurveyed"/> where nobody looked).</summary>
        public int UncertaintyAt(ResourceKind kind, int i, int j) => (int)Math.Round(Value(UncertaintyLayerName(kind), i, j, Unsurveyed));

        public bool IsSurveyed(ResourceKind kind, int i, int j) => UncertaintyAt(kind, i, j) < Unsurveyed;

        /// <summary>What surveys say was in a cell originally; 0 where nobody looked.</summary>
        public float KnownOriginal(ResourceKind kind, int i, int j) => IsSurveyed(kind, i, j) ? Value(SurveyLayerName(kind), i, j, 0f) : 0f;

        /// <summary>What surveys say is left: their estimate less what has been taken out.</summary>
        public float KnownRemaining(ResourceKind kind, int i, int j) =>
            IsSurveyed(kind, i, j) ? Math.Max(0f, KnownOriginal(kind, i, j) - ExtractedAt(kind, i, j)) : 0f;

        /// <summary>
        /// Records a survey of a cell: the original amount, off by up to
        /// ± <paramref name="uncertaintyPermille"/> per mille (deterministically,
        /// from the map's seed, the kind, the cell and the uncertainty). Kept
        /// only if it is surer than what was known. Returns whether it was kept.
        /// </summary>
        public bool RecordSurvey(ResourceKind kind, int i, int j, int uncertaintyPermille)
        {
            uncertaintyPermille = Math.Max(0, Math.Min(Unsurveyed - 1, uncertaintyPermille));
            if (uncertaintyPermille >= UncertaintyAt(kind, i, j)) return false;
            float truth = Original(kind, i, j);
            float error = uncertaintyPermille / 1000f * SurveyNoise(kind, i, j, uncertaintyPermille);
            NumberLayer survey = Survey(kind), uncertainty = Uncertainty(kind);
            survey.Set(i, j, Math.Max(0f, truth * (1f + error)));
            uncertainty.Set(i, j, uncertaintyPermille);
            survey.Flush();
            uncertainty.Flush();
            return true;
        }

        /// <summary>A survey's error in [-1, 1], the same on every machine.</summary>
        float SurveyNoise(ResourceKind kind, int i, int j, int uncertaintyPermille)
        {
            uint h = GeoNoise.Hash(GeoNoise.Hash(Model.Seed ^ 0x5EE0u, (int)kind, uncertaintyPermille), i, j);
            return (h >> 8) * (2f / (1 << 24)) - 1f;
        }

        // ---- Reading for people -------------------------------------------

        /// <summary>What is left in a cell as the view sees it.</summary>
        public float RemainingAt(ResourceKind kind, int i, int j, ResourceView view) =>
            view == ResourceView.Known ? KnownRemaining(kind, i, j) : Remaining(kind, i, j);

        /// <summary>
        /// Fills <paramref name="target"/> (cleared first) with what is left
        /// per square metre in the cells within an area, as the view sees it:
        /// for the map mode, which shows a window around the camera because a
        /// whole large map is too many columns to read.
        /// </summary>
        public void FillView(NumberLayer target, ResourceKind kind, ResourceView view, LayerArea area)
        {
            target.Clear();
            NumberLayer grid = Grid;
            float area1 = CellArea;
            grid.CellOf(area.MinX, area.MinZ, out int i0, out int j0);
            grid.CellOf(area.MaxX, area.MaxZ, out int i1, out int j1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float left = RemainingAt(kind, i, j, view);
                    if (left <= 0f) continue;
                    target.CellOf(grid.CellX(i), grid.CellZ(j), out int ti, out int tj);
                    target.Set(ti, tj, left / area1);
                }
            }

            target.Flush();
        }

        /// <summary>The derived layer the map mode fills (same cells as the resource layers).</summary>
        public NumberLayer ViewLayer() =>
            Layers.GetOrCreateMetres(ViewLayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f);

        /// <summary>A rich deposit's amount per square metre: the top of the map's ramp.</summary>
        public static float RichPerSquareMetre(ResourceKind kind) => kind switch
        {
            ResourceKind.SandGravel => 20f,
            ResourceKind.BrickClay => 20f,
            ResourceKind.Limestone => 100f,
            ResourceKind.BuildingStone => 80f,
            ResourceKind.Coal => 4f,
            ResourceKind.Oil => 1.5f,
            ResourceKind.NaturalGas => 1.5f,
            ResourceKind.MetalOre => 80f,
            ResourceKind.Salt => 150f,
            ResourceKind.Geothermal => 1f,
            _ => 1f,
        };

        /// <summary>The map mode's ramp for a kind: hidden where there is none, pale to the kind's colour where it is rich.</summary>
        public static NumberRamp Ramp(ResourceKind kind)
        {
            float high = RichPerSquareMetre(kind);
            int rgb = kind == ResourceKind.Salt ? 0x7F93B5 : GeologyUnits.Rgb(kind); // white salt would not show
            return NumberRamp.Of(0f, (high * 0.02f, 0xF6F0DC), (high, rgb));
        }
    }
}
