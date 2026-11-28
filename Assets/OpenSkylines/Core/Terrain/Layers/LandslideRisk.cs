using System;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>How strong a ground material is against sliding: effective cohesion and friction (Mohr-Coulomb).</summary>
    public readonly struct SlipStrength
    {
        /// <summary>Effective cohesion c', kPa.</summary>
        public readonly float CohesionKPa;

        /// <summary>tan φ', the tangent of the effective angle of friction (written out, so no trigonometry runs in play).</summary>
        public readonly float TanFriction;

        public SlipStrength(float cohesionKPa, float tanFriction)
        {
            CohesionKPa = cohesionKPa;
            TanFriction = tanFriction;
        }
    }

    /// <summary>
    /// The plane a slope would slide on at one cell (<see cref="LandslideRisk.SurfaceOf"/>):
    /// the ground over it, its strength and the water in it. What the factor of
    /// safety is worked out from, under any rain and shaking
    /// (<see cref="LandslideRisk.FactorOfSafety"/>).
    /// </summary>
    public readonly struct SlipSurface
    {
        /// <summary>Rise over run of the ground now (0.5 is a 50 % slope, about 27°).</summary>
        public readonly float Grade;

        /// <summary>Depth of the plane below the surface, metres.</summary>
        public readonly float Depth;

        /// <summary>Vertical stress on the plane from the moist ground over it, kPa.</summary>
        public readonly float WeightKPa;

        /// <summary>Cohesion on the plane, the material's and the roots', kPa.</summary>
        public readonly float CohesionKPa;

        /// <summary>tan φ' of the material the plane runs through.</summary>
        public readonly float TanFriction;

        /// <summary>Metres from the surface down to the water table in ordinary weather.</summary>
        public readonly float WaterTableDepth;

        /// <summary>
        /// The ground as it stands holds in ordinary weather (nature's slopes
        /// have stood for ages; builders shape their cuts and fills to hold):
        /// where the model would have it fail in ordinary weather, its strength
        /// is taken this many times higher (1 elsewhere). Only rain soaking it
        /// and shaking bring it down; such slopes are the most at risk.
        /// </summary>
        public readonly float Strength;

        /// <summary>The material the plane runs through.</summary>
        public readonly GroundMaterial Material;

        public SlipSurface(float grade, float depth, float weightKPa, float cohesionKPa, float tanFriction, float waterTableDepth, float strength, GroundMaterial material)
        {
            Grade = grade;
            Depth = depth;
            WeightKPa = weightKPa;
            CohesionKPa = cohesionKPa;
            TanFriction = tanFriction;
            WaterTableDepth = waterTableDepth;
            Strength = strength;
            Material = material;
        }

        /// <summary>The same plane with another strength multiplier.</summary>
        public SlipSurface WithStrength(float strength) => new SlipSurface(Grade, Depth, WeightKPa, CohesionKPa, TanFriction, WaterTableDepth, strength, Material);
    }

    /// <summary>How likely the ground is to slide (<see cref="LandslideRisk.ClassOf"/>).</summary>
    public enum LandslideRiskClass : byte
    {
        /// <summary>Level, or firm enough to stand even soaked.</summary>
        None = 0,
        Low = 1,
        Moderate = 2,
        High = 3,
        /// <summary>Would give way soaked through, or shaken, without question.</summary>
        VeryHigh = 4,
    }

    /// <summary>
    /// Landslide risk (issue #124; docs/design/LAYERS.md "Landslide risk"):
    /// how likely each patch of ground is to slide, from its slope and its
    /// geology, on 16 m cells. The model is the infinite slope of soil
    /// mechanics: the ground over a plane parallel to the surface, held by the
    /// cohesion and friction of the material the plane runs through
    /// (<see cref="StrengthOf"/>) and by roots, pushed by its own weight down
    /// the slope; water in the ground (the water table, raised by rain)
    /// pushes the grains apart and takes friction away; an earthquake's
    /// shaking adds a push sideways (<see cref="SeismicCoefficient"/>). The
    /// factor of safety (<see cref="FactorOfSafety"/>) is what holds over what
    /// pushes: under 1 the slope gives way.
    /// <para>
    /// The layer (<see cref="LayerName"/>, derived) holds the risk 0 to 1 from
    /// the factor of safety with the ground soaked to the surface (the worst
    /// rain can do, <see cref="RiskOf"/>). The landslide disaster (#350,
    /// <c>Landslides</c>) reads the same planes under the weather of the hour.
    /// </para>
    /// Plain C# and deterministic: + - x / and sqrt only.
    /// </summary>
    public static class LandslideRisk
    {
        public const string LayerName = "landslide-risk";

        /// <summary>Cell size asked for, metres.</summary>
        public const float CellMetres = 16f;

        /// <summary>Deepest plane looked at, metres: deeper slides are rare in a city's lifetime.</summary>
        public const float MaxSlipDepth = 8f;

        /// <summary>Unit weight of water, kN/m³.</summary>
        public const float WaterWeight = 9.81f;

        /// <summary>Cohesion roots add under full tree cover near the surface, kPa (fading below <see cref="RootDepth"/>).</summary>
        public const float RootCohesionKPa = 6f;

        /// <summary>How deep roots reach, metres.</summary>
        public const float RootDepth = 1.5f;

        /// <summary>Gentler than this (rise over run, about 3°) nothing slides: the layer skips it.</summary>
        public const float MinGrade = 0.05f;

        /// <summary>A factor of safety soaked of this or more counts as no risk; <see cref="CertainFs"/> or less as certain.</summary>
        public const float SafeFs = 1.3f, CertainFs = 0.7f;

        /// <summary>The highest factor of safety worked out (flat ground has no limit).</summary>
        public const float MaxFs = 10f;

        /// <summary>The ground as it stands is taken to hold in ordinary weather with at least this margin (<see cref="SlipSurface.Strength"/>).</summary>
        public const float StandingFs = 1.1f;

        /// <summary>Most the strength is raised for ground the model would have fail as made (a cliff of clay is really firmer than the table says).</summary>
        public const float MaxStrength = 4f;

        /// <summary>The planes looked at, metres below the surface (besides the foot of each soft layer).</summary>
        static readonly float[] s_Depths = { 0.75f, 1.5f, 3f, 5f, MaxSlipDepth };

        /// <summary>The map's landslide risk (derived), 0 to 1. Same settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: 1f);

        /// <summary>The layer if it was made, else null.</summary>
        public static NumberLayer Existing(NumberLayerSet layers) => layers?.Get(LayerName);

        // ---- Materials ---------------------------------------------------------

        /// <summary>
        /// Typical effective strengths, rounded: weathered or softened values
        /// for the soft rocks (a slope slides on its weakest layer), the
        /// cohesion of the rock mass with its joints for the hard ones.
        /// </summary>
        public static SlipStrength StrengthOf(GroundMaterial material) => material switch
        {
            GroundMaterial.MadeGround => new SlipStrength(2f, 0.53f),   // 28°, loose fill
            GroundMaterial.Topsoil => new SlipStrength(3f, 0.58f),      // 30°
            GroundMaterial.Peat => new SlipStrength(3f, 0.36f),         // 20°
            GroundMaterial.Clay => new SlipStrength(5f, 0.36f),         // 20°
            GroundMaterial.Silt => new SlipStrength(2f, 0.53f),         // 28°
            GroundMaterial.Sand => new SlipStrength(0f, 0.62f),         // 32°
            GroundMaterial.Gravel => new SlipStrength(0f, 0.73f),       // 36°
            GroundMaterial.Till => new SlipStrength(8f, 0.58f),         // 30°
            GroundMaterial.Chalk => new SlipStrength(15f, 0.70f),       // 35°, weathered
            GroundMaterial.Marl => new SlipStrength(8f, 0.45f),         // 24°
            GroundMaterial.Mudstone => new SlipStrength(10f, 0.45f),    // 24°
            GroundMaterial.Sandstone => new SlipStrength(30f, 0.70f),   // 35°
            GroundMaterial.Tuff => new SlipStrength(15f, 0.58f),        // 30°
            GroundMaterial.Limestone => new SlipStrength(100f, 0.84f),  // 40°
            GroundMaterial.Schist => new SlipStrength(25f, 0.53f),      // 28°, along the foliation
            GroundMaterial.Granite => new SlipStrength(150f, 0.90f),    // 42°
            GroundMaterial.Basalt => new SlipStrength(120f, 0.84f),     // 40°
            GroundMaterial.RockSalt => new SlipStrength(50f, 0.58f),    // 30°
            GroundMaterial.Coal => new SlipStrength(20f, 0.53f),        // 28°
            _ => new SlipStrength(3f, 0.58f),
        };

        /// <summary>Moist unit weight of a material, kN/m³: its dry density with some water, at least 10.</summary>
        public static float UnitWeight(GroundMaterial material)
        {
            int density = GroundMaterials.Props(material).DensityKgPerM3;
            float g = density * 0.00981f + 1.5f;
            return g < 10f ? 10f : g;
        }

        // ---- The plane --------------------------------------------------------

        /// <summary>
        /// The plane a slope would slide on at a column: of planes at 0.75, 1.5,
        /// 3, 5 and 8 m and at the foot of each soft layer over them, the one
        /// with the lowest factor of safety soaked to the surface. The column's
        /// surface is the ground now (earthworks, made ground included).
        /// </summary>
        /// <param name="column">The ground under the cell's centre.</param>
        /// <param name="grade">Rise over run of the ground now.</param>
        /// <param name="treeCover">Share of the ground under trees, 0 to 1 (roots hold the top metre or so).</param>
        public static SlipSurface SurfaceOf(GroundColumn column, float grade, float treeCover)
        {
            if (column == null) throw new ArgumentNullException(nameof(column));
            grade = Abs(grade);
            float waterDepth = column.WaterTableDepth;
            if (float.IsNaN(waterDepth)) waterDepth = 100f;

            SlipSurface best = default;
            float bestFs = float.MaxValue;
            bool any = false;
            for (int k = 0; k < s_Depths.Length; k++) Consider(column, s_Depths[k], grade, waterDepth, treeCover, ref best, ref bestFs, ref any);
            var strata = column.Strata;
            for (int k = 0; k < strata.Count; k++)
            {
                Stratum s = strata[k];
                if (GroundMaterials.Props(s.Material).Hardness == DigClass.HardRock) break; // the soft cover ends on hard rock
                float foot = column.SurfaceY - s.BottomY;
                if (foot >= MaxSlipDepth) break;
                if (foot > 0.1f) Consider(column, foot, grade, waterDepth, treeCover, ref best, ref bestFs, ref any);
            }

            if (!any) return default;
            return best.WithStrength(StrengthFor(best));
        }

        static void Consider(GroundColumn column, float depth, float grade, float waterDepth, float treeCover, ref SlipSurface best, ref float bestFs, ref bool any)
        {
            // The plane runs through the material just above its depth.
            GroundMaterial material = column.MaterialAtDepth(depth - 0.01f);
            SlipStrength strength = StrengthOf(material);
            float weight = WeightOver(column, depth);
            float roots = Clamp01(treeCover) * RootCohesionKPa * (depth <= RootDepth ? 1f : RootDepth / depth);
            var s = new SlipSurface(grade, depth, weight, strength.CohesionKPa + roots, strength.TanFriction, waterDepth, 1f, material);
            float fs = FactorOfSafety(s, Soaked, 0f);
            if (!any || fs < bestFs)
            {
                best = s;
                bestFs = fs;
                any = true;
            }
        }

        /// <summary>Vertical stress from the moist ground over a depth, kPa.</summary>
        public static float WeightOver(GroundColumn column, float depth)
        {
            float top = column.SurfaceY, plane = top - depth, w = 0f;
            var strata = column.Strata;
            for (int k = 0; k < strata.Count; k++)
            {
                Stratum s = strata[k];
                float t = Math.Min(s.TopY, top), b = Math.Max(s.BottomY, plane);
                if (t > b) w += (t - b) * UnitWeight(s.Material);
                if (s.BottomY <= plane) break;
            }

            if (w <= 0f) w = depth * 18f;
            return w;
        }

        /// <summary>
        /// The strength multiplier for a plane: enough for the ground as it
        /// stands to hold with <see cref="StandingFs"/> in ordinary weather,
        /// at most <see cref="MaxStrength"/>; 1 where it already does.
        /// </summary>
        public static float StrengthFor(in SlipSurface plane)
        {
            float fs = FactorOfSafety(plane.WithStrength(1f), 0f, 0f);
            if (fs >= StandingFs) return 1f;
            if (!(fs > StandingFs / MaxStrength)) return MaxStrength;
            return StandingFs / fs;
        }

        /// <summary>A water table rise that soaks any plane to the surface.</summary>
        public const float Soaked = 1_000f;

        /// <summary>
        /// The factor of safety of a plane, 0 to <see cref="MaxFs"/>: what holds
        /// it (cohesion, and friction on the weight pressing it down less the
        /// water's pressure) over what pushes it down the slope.
        /// </summary>
        /// <param name="s">The plane.</param>
        /// <param name="waterRise">Metres the water table stands above its ordinary level (rain); <see cref="Soaked"/> for soaked to the surface.</param>
        /// <param name="seismicK">Horizontal push of shaking as a share of the weight (<see cref="SeismicCoefficient"/>), 0 without.</param>
        public static float FactorOfSafety(in SlipSurface s, float waterRise, float seismicK)
        {
            if (!(s.Depth > 0f) || !(s.WeightKPa > 0f)) return MaxFs;
            float g = Abs(s.Grade);
            float cos2 = 1f / (1f + g * g);   // cos² β
            float sincos = g * cos2;          // sin β cos β
            float k = seismicK > 0f ? seismicK : 0f;
            float tau = s.WeightKPa * (sincos + k * cos2);
            if (!(tau > 1e-6f)) return MaxFs;
            float table = s.WaterTableDepth - (waterRise > 0f ? waterRise : 0f);
            if (table < 0f) table = 0f;
            float wet = s.Depth - table;
            if (wet < 0f) wet = 0f;
            float u = WaterWeight * wet * cos2;
            float sigma = s.WeightKPa * (cos2 - k * sincos) - u;
            if (sigma < 0f) sigma = 0f;
            float strength = s.Strength > 0f ? s.Strength : 1f;
            float fs = strength * (s.CohesionKPa + sigma * s.TanFriction) / tau;
            return fs > MaxFs ? MaxFs : fs < 0f ? 0f : fs;
        }

        /// <summary>The risk, 0 to 1, from the factor of safety soaked: 0 from <see cref="SafeFs"/>, 1 at <see cref="CertainFs"/> or under, straight between.</summary>
        public static float RiskOf(float soakedFs)
        {
            if (!(soakedFs < SafeFs)) return 0f;
            if (soakedFs <= CertainFs) return 1f;
            return (SafeFs - soakedFs) / (SafeFs - CertainFs);
        }

        /// <summary>The factor of safety soaked that gives a risk (the inverse of <see cref="RiskOf"/>).</summary>
        public static float SoakedFsOf(float risk) => SafeFs - Clamp01(risk) * (SafeFs - CertainFs);

        /// <summary>The risk of a plane.</summary>
        public static float RiskOf(in SlipSurface s) => RiskOf(FactorOfSafety(s, Soaked, 0f));

        /// <summary>
        /// The horizontal push of an earthquake's shaking as a share of the
        /// weight, from the peak ground acceleration (in g): half of it, as
        /// engineers take it for slopes (Hynes-Griffin and Franklin).
        /// </summary>
        public static float SeismicCoefficient(float peakGroundAccelerationG) =>
            peakGroundAccelerationG > 0f ? 0.5f * peakGroundAccelerationG : 0f;

        // ---- Rain ---------------------------------------------------------------

        /// <summary>
        /// Rain soaks in and drains away: the ground's extra water is kept this
        /// much an hour, 0.5^(1/72) (half drains in three days), written out so
        /// every machine uses the same bits.
        /// </summary>
        public const float SoilWaterKeepPerHour = 0.99041915f;

        /// <summary>Millimetres of extra water in the ground that raise the water table a metre (a drainable porosity of 8 %).</summary>
        public const float RainMmPerMetreRise = 80f;

        /// <summary>One hour of rain: the extra water kept, plus the hour's rain, mm.</summary>
        public static float StepSoilWater(float soilWaterMm, float rainMm)
        {
            float s = (soilWaterMm > 0f ? soilWaterMm : 0f) * SoilWaterKeepPerHour + (rainMm > 0f ? rainMm : 0f);
            return s < 0.001f ? 0f : s;
        }

        /// <summary>How far the water table stands above its ordinary level after so much extra water, metres.</summary>
        public static float WaterRise(float soilWaterMm) => soilWaterMm > 0f ? soilWaterMm / RainMmPerMetreRise : 0f;

        // ---- The layer ------------------------------------------------------

        /// <summary>
        /// Builds the layer from the plane at each cell's centre: <paramref name="surfaceAt"/>
        /// gives it, or false where nothing can slide (level ground, water).
        /// Cells by Z then X. Returns how many cells hold any risk.
        /// </summary>
        public static int Rebuild(NumberLayer risk, SurfaceAt surfaceAt, Action<int, int, SlipSurface> keep = null)
        {
            if (risk == null) throw new ArgumentNullException(nameof(risk));
            if (surfaceAt == null) throw new ArgumentNullException(nameof(surfaceAt));
            risk.Clear();
            int count = 0;
            for (int j = 0; j < risk.CellsZ; j++)
            {
                float z = risk.CellZ(j);
                for (int i = 0; i < risk.CellsX; i++)
                {
                    if (!surfaceAt(risk.CellX(i), z, out SlipSurface s)) continue;
                    float r = RiskOf(s);
                    if (!(r > 0f)) continue;
                    risk.Set(i, j, r);
                    keep?.Invoke(i, j, s);
                    count++;
                }
            }

            risk.Flush();
            return count;
        }

        /// <summary>The plane at a point, false where nothing can slide.</summary>
        public delegate bool SurfaceAt(float x, float z, out SlipSurface surface);

        // ---- Reading it -------------------------------------------------------

        /// <summary>The class a risk falls in.</summary>
        public static LandslideRiskClass ClassOf(float risk) =>
            risk >= 0.75f ? LandslideRiskClass.VeryHigh :
            risk >= 0.5f ? LandslideRiskClass.High :
            risk >= 0.25f ? LandslideRiskClass.Moderate :
            risk >= 0.05f ? LandslideRiskClass.Low : LandslideRiskClass.None;

        /// <summary>English names of the classes, for <c>Translations.T</c>.</summary>
        public static string Label(LandslideRiskClass c) => c switch
        {
            LandslideRiskClass.VeryHigh => Translations.Mark("Very high landslide risk"),
            LandslideRiskClass.High => Translations.Mark("High landslide risk"),
            LandslideRiskClass.Moderate => Translations.Mark("Moderate landslide risk"),
            LandslideRiskClass.Low => Translations.Mark("Low landslide risk"),
            _ => Translations.Mark("No landslide risk"),
        };

        /// <summary>How willing developers are to build at a risk, thousandths: all of it up to moderate, down to a third at certain.</summary>
        public static int DevelopmentPermille(float risk)
        {
            if (!(risk > 0.25f)) return 1000;
            if (risk >= 1f) return 333;
            return 1000 - (int)Math.Round(667.0 * (risk - 0.25f) / 0.75f);
        }

        /// <summary>The colours of the map mode: hidden where there is no risk, pale yellow through orange to deep red-brown.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(
            0.05f,
            (0.05f, 0xF3E9A8),
            (0.25f, 0xF0C060),
            (0.5f, 0xE07A30),
            (0.75f, 0xB8401E),
            (1f, 0x6E2412));

        static float Abs(float v) => v < 0f ? -v : v;

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
