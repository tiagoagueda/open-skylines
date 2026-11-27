using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>What puts a <see cref="ContaminationSource"/> into the ground.</summary>
    public enum ContaminationSourceKind : byte
    {
        /// <summary>Factories and workshops: spills, stored chemicals, waste on site.</summary>
        Industry = 0,
        /// <summary>Landfills and waste plants: leachate and ash.</summary>
        Landfill = 1,
        /// <summary>Fuel stores and stations: leaking tanks and spills.</summary>
        Fuel = 2,
        /// <summary>Anything else that leaks (sludge, a spill); its rate is given.</summary>
        Leak = 3,
    }

    /// <summary>
    /// Something contaminating the ground around it: a disc of
    /// <see cref="Radius"/> metres, gaining <see cref="PerYear"/> of the
    /// contamination index a year at its centre (less towards the edge).
    /// <see cref="Id"/> is the owner's persistent id (0 if it has none): the
    /// sources are applied in (kind, id, x, z) order, so the result does not
    /// depend on the order they were gathered in.
    /// </summary>
    public readonly struct ContaminationSource
    {
        public readonly ContaminationSourceKind Kind;
        public readonly ulong Id;
        public readonly float X, Z, Radius, PerYear;

        public ContaminationSource(ContaminationSourceKind kind, ulong id, float x, float z, float radius, float perYear)
        {
            Kind = kind;
            Id = id;
            X = x;
            Z = z;
            Radius = radius;
            PerYear = perYear;
        }
    }

    /// <summary>How bad the ground is in a place (<see cref="GroundContamination.LevelOf"/>).</summary>
    public enum ContaminationLevel : byte
    {
        /// <summary>Below the target value: nothing to do.</summary>
        Clean = 0,
        /// <summary>Above the target value: no homes or farms grow happily here.</summary>
        Slight = 1,
        /// <summary>Halfway to the intervention value: homes and farms barely grow.</summary>
        Contaminated = 2,
        /// <summary>Past the intervention value: no homes or farms; clean-up is due.</summary>
        Serious = 3,
    }

    /// <summary>
    /// Ground contamination (issue #113; docs/design/LAYERS.md): the soil
    /// polluted by old industry and leaks, a saved number layer
    /// (<see cref="LayerName"/>, 16 m cells) that builds up around its
    /// sources, fades very slowly (half in <see cref="HalfLifeYears"/>
    /// years) and comes away only when cleaned up, at a cost.
    ///
    /// The value is an index in the spirit of the Dutch soil standards:
    /// 0 untouched, <see cref="Target"/> (0.1) the target value below which
    /// nothing needs doing, 1 the intervention value past which the ground must
    /// be cleaned before anyone lives or farms on it. A heavy plant takes
    /// about 20 years to bring the middle of its plot to 1; a landfill about 15.
    ///
    /// Plain C# and deterministic: one step a month, sources in a fixed order,
    /// a fixed decay factor (no <c>Math.Pow</c> in play).
    /// </summary>
    public static class GroundContamination
    {
        public const string LayerName = "ground-contamination";

        /// <summary>Cell size asked for, metres (a plot's width).</summary>
        public const float CellMetres = 16f;

        /// <summary>Highest index a cell can hold.</summary>
        public const float Max = 10f;

        /// <summary>The target value: below it the ground counts as clean.</summary>
        public const float Target = 0.1f;

        /// <summary>The intervention value: past it homes and farms are not built and clean-up is due.</summary>
        public const float Intervention = 1f;

        /// <summary>Years for contamination left alone to halve (bacteria, leaching, dilution).</summary>
        public const float HalfLifeYears = 40f;

        /// <summary>
        /// What is kept each month: 0.5^(1 / (12 x <see cref="HalfLifeYears"/>)),
        /// written out so every machine uses the same bits.
        /// </summary>
        public const float MonthlyKeep = 0.99855700f;

        /// <summary>Gain a year at the centre of an industrial site, by pollution class (0 clean to 3 heavy).</summary>
        static readonly float[] s_IndustryPerYear = { 0f, 0.005f, 0.02f, 0.06f };

        /// <summary>Gain a year at the centre of a landfill or waste plant.</summary>
        public const float LandfillPerYear = 0.08f;

        /// <summary>Gain a year at the centre of a fuel store or station.</summary>
        public const float FuelPerYear = 0.03f;

        /// <summary>Clean-up: euro cents per square metre for each 1 of the index removed (digging out, disposal, refill).</summary>
        public const long CleanUpCentsPerIndexSquareMetre = 4_000;

        /// <summary>Clean-up: euro cents to bring the plant and crew to a site at all.</summary>
        public const long CleanUpSetUpCents = 500_000;

        /// <summary>Largest clean-up radius, metres.</summary>
        public const float MaxCleanUpRadius = 200f;

        /// <summary>The map's contamination layer, made empty if there is none. Same settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: Max);

        /// <summary>The map's contamination layer if anything has made it yet, else null (nothing is contaminated).</summary>
        public static NumberLayer Existing(NumberLayerSet layers) => layers?.Get(LayerName);

        /// <summary>The colours of the map mode: hidden below half the target value, sand to dark earth at three times the intervention value.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(
            Target * 0.5f,
            (Target * 0.5f, 0xF1E3C6),
            (Target * 3f, 0xD2A86A),
            (Intervention, 0x9C5B2A),
            (Intervention * 3f, 0x3E2414));

        /// <summary>Yearly gain at the centre of an industrial site of this pollution class.</summary>
        public static float IndustryPerYear(int pollutionClass) => s_IndustryPerYear[Math.Max(0, Math.Min(3, pollutionClass))];

        /// <summary>The level an index value falls in.</summary>
        public static ContaminationLevel LevelOf(float value) =>
            value >= Intervention ? ContaminationLevel.Serious :
            value >= Intervention * 0.5f ? ContaminationLevel.Contaminated :
            value >= Target ? ContaminationLevel.Slight : ContaminationLevel.Clean;

        /// <summary>English names of the levels, for <c>Translations.T</c>.</summary>
        public static string Label(ContaminationLevel level) => level switch
        {
            ContaminationLevel.Slight => Translations.Mark("Slightly contaminated"),
            ContaminationLevel.Contaminated => Translations.Mark("Contaminated"),
            ContaminationLevel.Serious => Translations.Mark("Seriously contaminated"),
            _ => Translations.Mark("Clean ground"),
        };

        /// <summary>
        /// One month: every source adds its share of a year at its centre,
        /// falling off smoothly to its edge (sources under half a cell put it
        /// all into the nearest cells), then everything fades by
        /// <see cref="MonthlyKeep"/>. Sources are applied in (kind, id, x, z)
        /// order whatever order they come in. Returns how many were applied.
        /// </summary>
        public static int StepMonth(NumberLayer layer, IEnumerable<ContaminationSource> sources)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            var ordered = new List<ContaminationSource>();
            if (sources != null)
            {
                foreach (ContaminationSource s in sources)
                {
                    if (s.PerYear > 0f && s.Radius >= 0f && !float.IsNaN(s.X) && !float.IsNaN(s.Z)) ordered.Add(s);
                }
            }

            ordered.Sort(Compare);
            foreach (ContaminationSource s in ordered)
            {
                layer.Splat(s.X, s.Z, s.Radius, s.PerYear / 12f, NumberFalloff.Smooth, NumberCombine.Add);
            }

            layer.Decay(MonthlyKeep);
            return ordered.Count;
        }

        static int Compare(ContaminationSource a, ContaminationSource b)
        {
            int c = a.Kind.CompareTo(b.Kind);
            if (c != 0) return c;
            c = a.Id.CompareTo(b.Id);
            if (c != 0) return c;
            c = a.X.CompareTo(b.X);
            return c != 0 ? c : a.Z.CompareTo(b.Z);
        }

        // ---- Effects on building ------------------------------------------

        /// <summary>
        /// How willing developers are to put up homes or farms on ground this
        /// contaminated, thousandths: all of it at the target value, falling
        /// straight to none at the intervention value.
        /// </summary>
        public static int SensitivePermille(float value)
        {
            if (!(value > Target)) return 1000;
            if (value >= Intervention) return 0;
            return (int)Math.Round(1000.0 * (Intervention - value) / (Intervention - Target));
        }

        /// <summary>
        /// The same for shops and offices: they mind less, down to half at the
        /// intervention value and beyond. Industry does not mind (1000).
        /// </summary>
        public static int TolerantPermille(float value) => 500 + SensitivePermille(value) / 2;

        /// <summary>How much a home here still draws households, thousandths: down to a quarter past the intervention value.</summary>
        public static int HomeAttractionPermille(float value) => 250 + SensitivePermille(value) * 3 / 4;

        // ---- Clean-up ------------------------------------------------------

        /// <summary>What cleaning the cells within a radius would remove (index x m²) and cost, euro cents (0 when there is nothing above the target).</summary>
        public static long Quote(NumberLayer layer, float x, float z, float radius, out double removed, out int cells)
        {
            removed = 0;
            cells = 0;
            if (layer == null) return 0;
            double area = (double)layer.CellSize * layer.CellSize;
            double sum = 0;
            int n = 0;
            ForCells(layer, x, z, radius, (i, j) =>
            {
                float v = layer.Get(i, j);
                if (v > Target)
                {
                    sum += v;
                    n++;
                }
            });
            removed = sum * area;
            cells = n;
            return n == 0 ? 0 : CleanUpSetUpCents + (long)Math.Round(removed * CleanUpCentsPerIndexSquareMetre);
        }

        /// <summary>
        /// Cleans the ground within a radius: every cell whose centre is inside
        /// goes back to clean (0). Returns the cells cleaned; what it costs is
        /// <see cref="Quote"/>, asked first.
        /// </summary>
        public static int CleanUp(NumberLayer layer, float x, float z, float radius)
        {
            if (layer == null) return 0;
            int cleaned = 0;
            ForCells(layer, x, z, radius, (i, j) =>
            {
                if (layer.Get(i, j) > Target)
                {
                    layer.Set(i, j, 0f);
                    cleaned++;
                }
            });
            layer.Flush();
            return cleaned;
        }

        /// <summary>Visits the cells whose centres lie within the radius (the nearest cell at least), by Z then X.</summary>
        static void ForCells(NumberLayer layer, float x, float z, float radius, Action<int, int> visit)
        {
            radius = Math.Max(0f, Math.Min(MaxCleanUpRadius, radius));
            layer.CellOf(x - radius, z - radius, out int i0, out int j0);
            layer.CellOf(x + radius, z + radius, out int i1, out int j1);
            float r2 = radius * radius;
            bool any = false;
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float dx = layer.CellX(i) - x, dz = layer.CellZ(j) - z;
                    if (dx * dx + dz * dz > r2) continue;
                    any = true;
                    visit(i, j);
                }
            }

            if (!any)
            {
                layer.CellOf(x, z, out int i, out int j);
                visit(i, j);
            }
        }

        // ---- Old contamination ---------------------------------------------

        /// <summary>
        /// Lays down old contamination in an area: a brownfield start for a
        /// scenario. <paramref name="oldValueAt"/> gives the index at a cell's
        /// centre (from the land-use plan: <see cref="OldIndustry"/>). Only
        /// raises cells (keeps what is there when higher). Returns the cells
        /// raised.
        /// </summary>
        public static int Seed(NumberLayer layer, LayerArea area, Func<float, float, float> oldValueAt)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            if (oldValueAt == null) throw new ArgumentNullException(nameof(oldValueAt));
            layer.CellOf(area.MinX, area.MinZ, out int i0, out int j0);
            layer.CellOf(area.MaxX, area.MaxZ, out int i1, out int j1);
            int raised = 0;
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    float v = oldValueAt(layer.CellX(i), layer.CellZ(j));
                    if (!(v > 0f) || layer.Get(i, j) >= v) continue;
                    layer.Set(i, j, v);
                    raised++;
                }
            }

            layer.Flush();
            return raised;
        }

        /// <summary>
        /// Old contamination under a land-use plan class (its byte value):
        /// heavy industry (polluting plants, quarries, landfills) past the
        /// intervention value, light industry slight, the rest none.
        /// </summary>
        public static float OldIndustry(byte planClass) => planClass switch
        {
            4 => 1.2f, // LandUse.IndustrialHeavy
            3 => 0.25f, // LandUse.IndustrialLight
            _ => 0f,
        };
    }
}
