using System;
using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>What the ground is like at a point, for its natural fertility (<see cref="SoilFertility.NaturalAt"/>).</summary>
    public readonly struct SoilGround
    {
        /// <summary>The geology unit: the parent material the soil formed from.</summary>
        public readonly GeologyUnit Unit;
        /// <summary>The land-use plan's class there (a <see cref="LandUse"/> byte): what covers the ground.</summary>
        public readonly byte PlanClass;
        /// <summary>Rise over run of the original ground (0.1 is a 10 % slope).</summary>
        public readonly float SlopeGrade;
        /// <summary>Metres from the surface down to the water table.</summary>
        public readonly float WaterTableDepth;
        /// <summary>Height of the ground, metres (the climate is colder higher up).</summary>
        public readonly float Height;
        /// <summary>Water stands over the ground: no soil to farm.</summary>
        public readonly bool IsWater;

        public SoilGround(GeologyUnit unit, byte planClass, float slopeGrade, float waterTableDepth, float height, bool isWater)
        {
            Unit = unit;
            PlanClass = planClass;
            SlopeGrade = slopeGrade;
            WaterTableDepth = waterTableDepth;
            Height = height;
            IsWater = isWater;
        }
    }

    /// <summary>The climate as the soil sees it: the place's yearly normals and the height they are for.</summary>
    public readonly struct SoilClimate
    {
        public readonly float MeanTemperature, Precipitation, StationHeight;

        /// <param name="meanTemperature">Annual mean air temperature at the station, °C.</param>
        /// <param name="precipitation">Annual precipitation, mm.</param>
        /// <param name="stationHeight">Height of the station, metres.</param>
        public SoilClimate(float meanTemperature, float precipitation, float stationHeight)
        {
            MeanTemperature = meanTemperature;
            Precipitation = precipitation;
            StationHeight = stationHeight;
        }

        /// <summary>A mild, moist climate that limits nothing (12 °C, 800 mm at sea level).</summary>
        public static SoilClimate Temperate => new SoilClimate(12f, 800f, 0f);
    }

    /// <summary>
    /// Ground in use that wears (or rests) the soil: a field, a farmyard. An
    /// oriented rectangle, <see cref="HalfWidth"/> either side of its centre
    /// line along <see cref="ForwardX"/>, <see cref="ForwardZ"/> (a unit
    /// vector) and <see cref="HalfDepth"/> along it. <see cref="PerYear"/> is
    /// the fertility taken a year where it covers a whole cell (negative gives
    /// it back: manure, clover, a cover crop). <see cref="Id"/> is the owner's
    /// persistent id: uses are applied in (id, x, z) order.
    /// </summary>
    public readonly struct SoilUse
    {
        public readonly ulong Id;
        public readonly float X, Z, ForwardX, ForwardZ, HalfWidth, HalfDepth, PerYear;

        public SoilUse(ulong id, float x, float z, float forwardX, float forwardZ, float halfWidth, float halfDepth, float perYear)
        {
            Id = id;
            X = x;
            Z = z;
            ForwardX = forwardX;
            ForwardZ = forwardZ;
            HalfWidth = halfWidth;
            HalfDepth = halfDepth;
            PerYear = perYear;
        }

        /// <summary>An axis-aligned square <paramref name="half"/> metres either side of (x, z).</summary>
        public static SoilUse Square(ulong id, float x, float z, float half, float perYear) => new SoilUse(id, x, z, 0f, 1f, half, half, perYear);
    }

    /// <summary>How good the soil is for crops (<see cref="SoilFertility.ClassOf"/>).</summary>
    public enum FertilityClass : byte
    {
        /// <summary>No soil to speak of: water, rock, sealed or poisoned ground.</summary>
        Unfit = 0,
        Poor = 1,
        Moderate = 2,
        Good = 3,
        /// <summary>The best farmland: deep, level, moist and rich.</summary>
        Prime = 4,
    }

    /// <summary>
    /// Soil fertility (issue #120; docs/design/LAYERS.md): how well the
    /// ground grows crops, an index from 0 (nothing grows) to 1 (the best
    /// farmland there is), on 32 m cells. Three number layers:
    /// <list type="bullet">
    /// <item><see cref="NaturalLayerName"/> (derived): what the soil is by
    /// nature, from the rock it formed on, the slope, the water table, the
    /// climate and the land cover (<see cref="NaturalAt"/>).</item>
    /// <item><see cref="DepletionLayerName"/> (saved): what farming has taken
    /// out and not yet got back, 0 to 1. Fields add to it
    /// (<see cref="StepMonth"/>); left fallow it comes back, half in
    /// <see cref="RecoveryHalfLifeYears"/> years.</item>
    /// <item><see cref="LayerName"/> (derived): the fertility now, the natural
    /// value lowered by ground contamination (#113,
    /// <see cref="ContaminationFactor"/>) less the depletion
    /// (<see cref="Combine"/>). What readers want.</item>
    /// </list>
    /// Plain C# and deterministic: + - x / and sqrt only, uses in a fixed order.
    /// </summary>
    public static class SoilFertility
    {
        public const string LayerName = "soil-fertility";
        public const string NaturalLayerName = "soil-fertility-natural";
        public const string DepletionLayerName = "soil-depletion";

        /// <summary>What volcanic ash weathered into the soil adds (saved, issue #580): 0 to <see cref="MaxAshBoost"/>.</summary>
        public const string AshLayerName = "soil-volcanic-ash";

        /// <summary>Fertility a millimetre of ash adds once it has weathered into the soil (fresh tephra's potassium and phosphorus).</summary>
        public const float AshBoostPerMm = 0.002f;

        /// <summary>The most ash adds (deep ash smothers before it feeds).</summary>
        public const float MaxAshBoost = 0.25f;

        /// <summary>Years for the ash's boost to fall by half, as the soil's nutrients are used and leached.</summary>
        public const float AshBoostHalfLifeYears = 30f;

        /// <summary>The boost kept each day: 0.5^(1 / (365.25 x <see cref="AshBoostHalfLifeYears"/>)), written out so every machine uses the same bits.</summary>
        public const float AshBoostDailyKeep = 0.99993675f;

        /// <summary>Cell size asked for, metres (a small field).</summary>
        public const float CellMetres = 32f;

        /// <summary>From here up the soil counts as prime farmland and crops give their full yield.</summary>
        public const float Prime = 0.75f;

        /// <summary>From here up farms set up as readily as anywhere (<see cref="DevelopmentPermille"/>).</summary>
        public const float Good = 0.5f;

        /// <summary>Years for depleted soil left alone (fallow, grass) to win back half of what it lost.</summary>
        public const float RecoveryHalfLifeYears = 6f;

        /// <summary>Depletion kept each month: 0.5^(1 / (12 x <see cref="RecoveryHalfLifeYears"/>)), written out so every machine uses the same bits.</summary>
        public const float MonthlyKeep = 0.99041915f;

        /// <summary>
        /// Fertility a year a farm takes from the ground it covers, cropped every
        /// year with ordinary care. Against <see cref="MonthlyKeep"/> it levels
        /// off at about 0.22 below the natural value (a farm on prime alluvium
        /// still gives good soil; one on poor sandstone wears it out).
        /// </summary>
        public const float FarmWearPerYear = 0.025f;

        /// <summary>The map's fertility now (derived). Same settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: 1f);

        /// <summary>The map's natural fertility (derived). Same settings every time.</summary>
        public static NumberLayer Natural(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(NaturalLayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: 1f);

        /// <summary>What farming has taken out (saved), made empty if there is none. Same settings every time.</summary>
        public static NumberLayer Depletion(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(DepletionLayerName, NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: 1f);

        /// <summary>The ash's boost (saved), made empty if there is none. Same settings every time.</summary>
        public static NumberLayer AshBoost(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(AshLayerName, NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: MaxAshBoost);

        /// <summary>The ash's boost if any ash has weathered in yet, else null.</summary>
        public static NumberLayer ExistingAshBoost(NumberLayerSet layers) => layers?.Get(AshLayerName);

        /// <summary>
        /// Ash on the ground weathering into the soil (issue #580): of each
        /// cell's ash (mm), the share <paramref name="weatheredShare"/> that
        /// goes this step (washed in, ploughed in) adds <see cref="AshBoostPerMm"/>
        /// a millimetre to the boost under it, so the crops feel it later, as
        /// the ash goes. Cells in index order. Returns the cells fed.
        /// </summary>
        public static int WeatherAsh(NumberLayer ash, NumberLayer boost, float weatheredShare)
        {
            if (ash == null || boost == null || ash.IsEmpty || !(weatheredShare > 0f)) return 0;
            float share = Math.Min(1f, weatheredShare), half = ash.CellSize * 0.5f, quarter = ash.CellSize * 0.25f;
            int fed = 0;
            for (int tj = 0; tj < ash.TilesZ; tj++)
            {
                for (int ti = 0; ti < ash.TilesX; ti++)
                {
                    if (!ash.HasTile(ti, tj)) continue;
                    int i1 = Math.Min(ash.CellsX, (ti + 1) * NumberLayer.TileSize), j1 = Math.Min(ash.CellsZ, (tj + 1) * NumberLayer.TileSize);
                    for (int j = tj * NumberLayer.TileSize; j < j1; j++)
                    {
                        for (int i = ti * NumberLayer.TileSize; i < i1; i++)
                        {
                            float mm = ash.Get(i, j);
                            if (!(mm > 0f)) continue;
                            float gain = mm * share * AshBoostPerMm;
                            if (!(gain > 0f)) continue;
                            float cx = ash.CellX(i) + half, cz = ash.CellZ(j) + half;
                            // The finer boost cells under the ash cell, each once.
                            long k0 = long.MinValue, k1 = long.MinValue, k2 = long.MinValue;
                            for (int k = 0; k < 4; k++)
                            {
                                boost.CellOf(cx + (k % 2 == 0 ? -quarter : quarter), cz + (k < 2 ? -quarter : quarter), out int bi, out int bj);
                                long key = ((long)bi << 32) | (uint)bj;
                                if (key == k0 || key == k1 || key == k2) continue;
                                if (k == 0) k0 = key;
                                else if (k == 1) k1 = key;
                                else if (k == 2) k2 = key;
                                boost.Add(bi, bj, gain);
                            }

                            fed++;
                        }
                    }
                }
            }

            if (fed > 0) boost.Flush();
            return fed;
        }

        /// <summary>The depletion layer if any farming has made it yet, else null (no soil worn anywhere).</summary>
        public static NumberLayer ExistingDepletion(NumberLayerSet layers) => layers?.Get(DepletionLayerName);

        // ---- What the soil is by nature ----------------------------------------

        /// <summary>
        /// How rich a soil a geology unit weathers into, 0 to 1, on level,
        /// well-drained ground in a kind climate: river silts and volcanic ash
        /// the best, dune sand and bog the worst.
        /// </summary>
        public static float ParentMaterial(GeologyUnit unit) => unit switch
        {
            GeologyUnit.Alluvium => 0.9f,
            GeologyUnit.Volcanic => 0.85f,
            GeologyUnit.MarlBasin => 0.7f,
            GeologyUnit.ClayVale => 0.65f,
            GeologyUnit.GlacialTill => 0.6f,
            GeologyUnit.CoastalMarsh => 0.6f,
            GeologyUnit.Chalk => 0.55f,
            GeologyUnit.CoalMeasures => 0.5f,
            GeologyUnit.Limestone => 0.45f,
            GeologyUnit.SaltBasin => 0.4f,
            GeologyUnit.Sandstone => 0.35f,
            GeologyUnit.Granite => 0.35f,
            GeologyUnit.Schist => 0.3f,
            GeologyUnit.PeatBog => 0.25f,
            GeologyUnit.DuneSand => 0.15f,
            _ => 0.7f, // Unknown reads as a marl basin
        };

        /// <summary>Thin, eroded soil on slopes: all of it up to 8 %, 0.4 at 30 %, 0.1 from 60 %.</summary>
        public static float SlopeFactor(float grade)
        {
            if (!(grade > 0.08f)) return 1f;
            if (grade <= 0.3f) return Lerp(1f, 0.4f, (grade - 0.08f) / 0.22f);
            if (grade <= 0.6f) return Lerp(0.4f, 0.1f, (grade - 0.3f) / 0.3f);
            return 0.1f;
        }

        /// <summary>Waterlogged roots: half under 0.3 m to the water table, all of it from 1 m.</summary>
        public static float WetnessFactor(float waterTableDepth)
        {
            if (float.IsNaN(waterTableDepth) || waterTableDepth >= 1f) return 1f;
            if (waterTableDepth <= 0.3f) return 0.5f;
            return Lerp(0.5f, 1f, (waterTableDepth - 0.3f) / 0.7f);
        }

        /// <summary>
        /// How much the climate lets grow, 0.05 to 1, from the annual mean
        /// temperature (°C) and precipitation (mm): cold (under 8 °C) and dry
        /// (under 600 mm) limit it most, great heat and heavy rain (leaching) a little.
        /// </summary>
        public static float ClimateFactor(float meanTemperature, float precipitation)
        {
            float t;
            if (meanTemperature <= 0f) t = 0.2f;
            else if (meanTemperature < 8f) t = Lerp(0.2f, 1f, meanTemperature / 8f);
            else if (meanTemperature <= 20f) t = 1f;
            else if (meanTemperature < 30f) t = Lerp(1f, 0.7f, (meanTemperature - 20f) / 10f);
            else t = 0.7f;

            float p;
            if (!(precipitation > 200f)) p = 0.25f;
            else if (precipitation < 600f) p = Lerp(0.25f, 1f, (precipitation - 200f) / 400f);
            else if (precipitation <= 1500f) p = 1f;
            else if (precipitation < 3000f) p = Lerp(1f, 0.8f, (precipitation - 1500f) / 1500f);
            else p = 0.8f;
            return t * p;
        }

        /// <summary>The climate factor at a height: colder by 6.5 °C a kilometre above the station.</summary>
        public static float ClimateFactor(in SoilClimate climate, float height) =>
            ClimateFactor(climate.MeanTemperature - 0.0065f * (height - climate.StationHeight), climate.Precipitation);

        /// <summary>
        /// What the land cover (the land-use plan's class, a <see cref="LandUse"/>
        /// byte; on real maps from OpenStreetMap) has left of the soil: long-tended
        /// farmland a little better, woods and parks as nature made it, built-up
        /// land stripped and compacted, heavy industry and transport land most.
        /// </summary>
        public static float LandCoverFactor(byte planClass) => planClass switch
        {
            1 => 0.85f, // Residential: gardens between the houses
            2 => 0.7f, // Commercial
            3 => 0.6f, // IndustrialLight
            4 => 0.35f, // IndustrialHeavy: quarries, tips, yards
            5 => 1.05f, // Agricultural: tended for generations
            8 => 0.9f, // Park
            9 => 0.5f, // Transport: ballast, aprons, embankments
            _ => 1f, // Unplanned, Natural, Protected
        };

        /// <summary>Natural fertility at a point, 0 to 1: the parent material, times the slope, wetness, climate and land-cover factors; 0 under water.</summary>
        public static float NaturalAt(in SoilGround ground, in SoilClimate climate)
        {
            if (ground.IsWater) return 0f;
            float v = ParentMaterial(ground.Unit) * SlopeFactor(ground.SlopeGrade) * WetnessFactor(ground.WaterTableDepth)
                      * ClimateFactor(climate, ground.Height) * LandCoverFactor(ground.PlanClass);
            return Clamp01(v);
        }

        /// <summary>Rebuilds the natural layer from the ground at each cell's centre.</summary>
        public static void RebuildNatural(NumberLayer natural, Func<float, float, SoilGround> groundAt, SoilClimate climate)
        {
            if (natural == null) throw new ArgumentNullException(nameof(natural));
            if (groundAt == null) throw new ArgumentNullException(nameof(groundAt));
            natural.Fill((x, z) => NaturalAt(groundAt(x, z), climate));
        }

        // ---- What it is now --------------------------------------------------

        /// <summary>
        /// What ground contamination (#113, its index) leaves of the soil's
        /// fertility: all of it up to the target value, 0.4 at the intervention
        /// value, 0.1 from three times that (crops would not be fit to eat).
        /// </summary>
        public static float ContaminationFactor(float contamination)
        {
            if (!(contamination > GroundContamination.Target)) return 1f;
            if (contamination <= GroundContamination.Intervention)
                return Lerp(1f, 0.4f, (contamination - GroundContamination.Target) / (GroundContamination.Intervention - GroundContamination.Target));
            if (contamination <= GroundContamination.Intervention * 3f)
                return Lerp(0.4f, 0.1f, (contamination - GroundContamination.Intervention) / (GroundContamination.Intervention * 2f));
            return 0.1f;
        }

        /// <summary>The fertility now from its parts: natural x <see cref="ContaminationFactor"/> - depletion, 0 to 1.</summary>
        public static float Combine(float natural, float depletion, float contamination) =>
            Clamp01(natural * ContaminationFactor(contamination) - Math.Max(0f, depletion));

        /// <summary>The same with the volcanic ash's boost (issue #580) added, 0 to 1.</summary>
        public static float Combine(float natural, float depletion, float contamination, float ashBoost) =>
            Clamp01(natural * ContaminationFactor(contamination) - Math.Max(0f, depletion) + Math.Max(0f, Math.Min(MaxAshBoost, ashBoost)));

        /// <summary>Rebuilds the fertility layer from the natural one, the depletion and the contamination (each null for none).</summary>
        public static void Rebuild(NumberLayer fertility, NumberLayer natural, NumberLayer depletion, NumberLayer contamination) =>
            Rebuild(fertility, natural, depletion, contamination, null);

        /// <summary>The same with the volcanic ash's boost (null for none, issue #580).</summary>
        public static void Rebuild(NumberLayer fertility, NumberLayer natural, NumberLayer depletion, NumberLayer contamination, NumberLayer ashBoost)
        {
            if (fertility == null) throw new ArgumentNullException(nameof(fertility));
            if (natural == null) throw new ArgumentNullException(nameof(natural));
            if (depletion != null && depletion.IsEmpty) depletion = null;
            if (contamination != null && contamination.IsEmpty) contamination = null;
            if (ashBoost != null && ashBoost.IsEmpty) ashBoost = null;
            fertility.Fill((x, z) => Combine(natural.Sample(x, z), depletion?.Sample(x, z) ?? 0f, contamination?.Sample(x, z) ?? 0f, ashBoost?.Sample(x, z) ?? 0f));
        }

        // ---- Farming wears it, fallow restores it -----------------------------

        /// <summary>
        /// One month: every use takes a twelfth of its <see cref="SoilUse.PerYear"/>
        /// from the cells it covers (in proportion to how much of each it
        /// covers; a negative rate gives back), then all depletion recovers a
        /// little (<see cref="MonthlyKeep"/>): ground no longer farmed comes back
        /// by itself. Uses are applied in (id, x, z) order whatever order they
        /// come in. Returns how many were applied.
        /// </summary>
        public static int StepMonth(NumberLayer depletion, IEnumerable<SoilUse> uses)
        {
            if (depletion == null) throw new ArgumentNullException(nameof(depletion));
            var ordered = new List<SoilUse>();
            if (uses != null)
            {
                foreach (SoilUse u in uses)
                {
                    if (u.PerYear != 0f && !float.IsNaN(u.PerYear) && u.HalfWidth > 0f && u.HalfDepth > 0f && !float.IsNaN(u.X) && !float.IsNaN(u.Z)) ordered.Add(u);
                }
            }

            ordered.Sort(Compare);
            foreach (SoilUse u in ordered) Wear(depletion, u, u.PerYear / 12f);
            depletion.Flush();
            depletion.Decay(MonthlyKeep);
            return ordered.Count;
        }

        static int Compare(SoilUse a, SoilUse b)
        {
            int c = a.Id.CompareTo(b.Id);
            if (c != 0) return c;
            c = a.X.CompareTo(b.X);
            return c != 0 ? c : a.Z.CompareTo(b.Z);
        }

        /// <summary>Points per cell side used to measure how much of a cell a use covers.</summary>
        const int Sub = 8;

        /// <summary>
        /// Adds <paramref name="amount"/> to the depletion of every cell the
        /// use's rectangle covers, times the share of the cell it covers (on an
        /// 8x8 grid of points). Call <see cref="NumberLayer.Flush"/> after.
        /// </summary>
        public static void Wear(NumberLayer depletion, in SoilUse u, float amount)
        {
            if (depletion == null) throw new ArgumentNullException(nameof(depletion));
            if (!(u.HalfWidth > 0f) || !(u.HalfDepth > 0f) || amount == 0f) return;
            float reach = (float)Math.Sqrt(u.HalfWidth * u.HalfWidth + u.HalfDepth * u.HalfDepth);
            float cell = depletion.CellSize;
            int i0 = Math.Max(0, (int)Math.Floor((u.X - reach - depletion.OriginX) / cell - 0.5f));
            int j0 = Math.Max(0, (int)Math.Floor((u.Z - reach - depletion.OriginZ) / cell - 0.5f));
            int i1 = Math.Min(depletion.CellsX - 1, (int)Math.Ceiling((u.X + reach - depletion.OriginX) / cell + 0.5f));
            int j1 = Math.Min(depletion.CellsZ - 1, (int)Math.Ceiling((u.Z + reach - depletion.OriginZ) / cell + 0.5f));
            float step = cell / Sub;
            float perPoint = amount / (Sub * Sub);
            // Right of forward: (fz, -fx).
            float rx = u.ForwardZ, rz = -u.ForwardX;
            for (int j = j0; j <= j1; j++)
            {
                float cz = depletion.OriginZ + j * cell;
                for (int i = i0; i <= i1; i++)
                {
                    float cx = depletion.OriginX + i * cell;
                    int inside = 0;
                    for (int b = 0; b < Sub; b++)
                    {
                        float dz = cz + (b + 0.5f) * step - cell * 0.5f - u.Z;
                        for (int a = 0; a < Sub; a++)
                        {
                            float dx = cx + (a + 0.5f) * step - cell * 0.5f - u.X;
                            float across = dx * rx + dz * rz;
                            float along = dx * u.ForwardX + dz * u.ForwardZ;
                            if (Math.Abs(across) <= u.HalfWidth && Math.Abs(along) <= u.HalfDepth) inside++;
                        }
                    }

                    if (inside > 0) depletion.Add(i, j, inside * perPoint);
                }
            }
        }

        // ---- Reading it -------------------------------------------------------

        /// <summary>The class a fertility value falls in.</summary>
        public static FertilityClass ClassOf(float value) =>
            value >= Prime ? FertilityClass.Prime :
            value >= Good ? FertilityClass.Good :
            value >= 0.3f ? FertilityClass.Moderate :
            value >= 0.1f ? FertilityClass.Poor : FertilityClass.Unfit;

        /// <summary>English names of the classes, for <c>Translations.T</c>.</summary>
        public static string Label(FertilityClass c) => c switch
        {
            FertilityClass.Prime => Translations.Mark("Prime farmland"),
            FertilityClass.Good => Translations.Mark("Good soil"),
            FertilityClass.Moderate => Translations.Mark("Moderate soil"),
            FertilityClass.Poor => Translations.Mark("Poor soil"),
            _ => Translations.Mark("No soil to farm"),
        };

        /// <summary>A crop's yield on soil this fertile against prime farmland, thousandths: in proportion, all of it from <see cref="Prime"/> up.</summary>
        public static int YieldPermille(float fertility)
        {
            if (!(fertility > 0f)) return 0;
            if (fertility >= Prime) return 1000;
            return (int)Math.Round(1000.0 * fertility / Prime);
        }

        /// <summary>How willing farmers are to set up on soil this fertile, thousandths: all of it from <see cref="Good"/> up, falling straight to a quarter on bare ground.</summary>
        public static int DevelopmentPermille(float fertility)
        {
            if (fertility >= Good) return 1000;
            if (!(fertility > 0f)) return 250;
            return 250 + (int)Math.Round(750.0 * fertility / Good);
        }

        /// <summary>The colours of the map mode: hidden where there is no soil, pale sand through to deep green.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(
            0.02f,
            (0.02f, 0xEADFC4),
            (0.3f, 0xCDB875),
            (Good, 0x9DB85A),
            (Prime, 0x4F8F35),
            (1f, 0x23571F));

        static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
