using System;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Farming
{
    /// <summary>What grows on a field (issue #310). Part of the save format: never renumber.</summary>
    public enum CropKind : byte
    {
        /// <summary>Nothing sown: the ground rests (and recovers, <c>SoilFertility.MonthlyKeep</c>).</summary>
        Fallow = 0,
        WinterWheat = 1,
        SpringBarley = 2,
        Maize = 3,
        Potatoes = 4,
        Sorghum = 5,
        Vegetables = 6,
        Grass = 7,
        Clover = 8,
    }

    /// <summary>What a farm does with its fields, from the industry of the firm working it. Part of the save format.</summary>
    public enum FarmRole : byte
    {
        /// <summary>No firm farms it: the fields lie fallow.</summary>
        None = 0,
        /// <summary>Cereals and root crops in rotation, with a clover ley (grain).</summary>
        Arable = 1,
        /// <summary>Vegetables, sown again and again while it is warm enough (fruit and vegetables).</summary>
        Garden = 2,
        /// <summary>Grass cut and grazed (livestock and milk).</summary>
        Pasture = 3,
    }

    /// <summary>
    /// One crop's needs and habits (issue #310; docs/design/FARMING.md):
    /// when it is sown, how much warmth it needs to ripen, the cold, heat and
    /// drought it bears, the climates it suits and how hard it is on the soil.
    /// Temperatures are daily means, °C.
    /// </summary>
    public sealed class CropDef
    {
        public CropKind Kind;
        public string Id;
        /// <summary>English, marked for translation.</summary>
        public string Name;

        /// <summary>Sown in autumn as the days cool through <see cref="SowTemperature"/>, overwinters, ripens next summer.</summary>
        public bool WinterSown;
        /// <summary>Never sown: always in the ground, cut each time it has grown <see cref="DegreeDays"/>.</summary>
        public bool Perennial;
        /// <summary>Sown again after each harvest while it is warm enough (vegetables).</summary>
        public bool Repeats;
        /// <summary>What the farm sells: its harvests set the farm's output. Clover (fodder, green manure) is not.</summary>
        public bool CashCrop;

        /// <summary>The normal daily mean at sowing: rising through it in spring, falling through it in autumn.</summary>
        public float SowTemperature;
        /// <summary>Base of its degree days: it grows only above it.</summary>
        public float BaseTemperature;
        /// <summary>Degree days above the base from sowing (or the last cut) to ripe.</summary>
        public float DegreeDays;
        /// <summary>Longest it stays in the ground; a crop not ripe by then is harvested as it is.</summary>
        public int SeasonDays;
        /// <summary>A day's coldest hour below this damages it.</summary>
        public float FrostTemperature;
        /// <summary>The warmest month's mean above this cuts its yield.</summary>
        public float HeatLimit;
        /// <summary>Annual rain it needs for a full crop, mm; and above which it suffers (waterlogging, disease).</summary>
        public float DryMm, WetMm;
        /// <summary>How much a dry spell hurts, 0 (none) to 1.</summary>
        public float DroughtSensitivity;
        /// <summary>
        /// What it takes out of the soil a year while in the ground (<c>SoilUse.PerYear</c>):
        /// about 0.025 for ordinary cropping, more for hungry crops, negative
        /// for clover, which puts nitrogen back.
        /// </summary>
        public float WearPerYear;
    }

    /// <summary>The crops, and when and where they grow (issue #310).</summary>
    public static class Crops
    {
        static readonly CropDef[] s_All =
        {
            new CropDef { Kind = CropKind.Fallow, Id = "fallow", Name = Translations.Mark("Fallow") },
            new CropDef
            {
                Kind = CropKind.WinterWheat, Id = "winter_wheat", Name = Translations.Mark("Winter wheat"), WinterSown = true, CashCrop = true,
                SowTemperature = 13f, BaseTemperature = 0f, DegreeDays = 2000f, SeasonDays = 300, FrostTemperature = -18f, HeatLimit = 27f,
                DryMm = 400f, WetMm = 1000f, DroughtSensitivity = 0.6f, WearPerYear = 0.03f,
            },
            new CropDef
            {
                Kind = CropKind.SpringBarley, Id = "spring_barley", Name = Translations.Mark("Spring barley"), CashCrop = true,
                SowTemperature = 6f, BaseTemperature = 0f, DegreeDays = 1500f, SeasonDays = 150, FrostTemperature = -6f, HeatLimit = 26f,
                DryMm = 350f, WetMm = 1000f, DroughtSensitivity = 0.6f, WearPerYear = 0.025f,
            },
            new CropDef
            {
                Kind = CropKind.Maize, Id = "maize", Name = Translations.Mark("Maize"), CashCrop = true,
                SowTemperature = 12f, BaseTemperature = 10f, DegreeDays = 1300f, SeasonDays = 170, FrostTemperature = -1f, HeatLimit = 32f,
                DryMm = 600f, WetMm = 1400f, DroughtSensitivity = 1f, WearPerYear = 0.045f,
            },
            new CropDef
            {
                Kind = CropKind.Potatoes, Id = "potatoes", Name = Translations.Mark("Potatoes"), CashCrop = true,
                SowTemperature = 8f, BaseTemperature = 7f, DegreeDays = 1100f, SeasonDays = 150, FrostTemperature = -1f, HeatLimit = 24f,
                DryMm = 550f, WetMm = 1200f, DroughtSensitivity = 1f, WearPerYear = 0.05f,
            },
            new CropDef
            {
                Kind = CropKind.Sorghum, Id = "sorghum", Name = Translations.Mark("Sorghum"), CashCrop = true,
                SowTemperature = 16f, BaseTemperature = 10f, DegreeDays = 1800f, SeasonDays = 150, FrostTemperature = 0f, HeatLimit = 37f,
                DryMm = 300f, WetMm = 1000f, DroughtSensitivity = 0.3f, WearPerYear = 0.035f,
            },
            new CropDef
            {
                Kind = CropKind.Vegetables, Id = "vegetables", Name = Translations.Mark("Vegetables"), Repeats = true, CashCrop = true,
                SowTemperature = 9f, BaseTemperature = 5f, DegreeDays = 900f, SeasonDays = 100, FrostTemperature = -2f, HeatLimit = 30f,
                // Market gardens water their beds: dry spells hurt little.
                DryMm = 300f, WetMm = 1400f, DroughtSensitivity = 0.3f, WearPerYear = 0.04f,
            },
            new CropDef
            {
                Kind = CropKind.Grass, Id = "grass", Name = Translations.Mark("Grass"), Perennial = true, CashCrop = true,
                SowTemperature = 5f, BaseTemperature = 5f, DegreeDays = 550f, SeasonDays = 365, FrostTemperature = -25f, HeatLimit = 25f,
                DryMm = 600f, WetMm = 2000f, DroughtSensitivity = 0.8f, WearPerYear = 0.005f,
            },
            new CropDef
            {
                Kind = CropKind.Clover, Id = "clover", Name = Translations.Mark("Clover ley"),
                SowTemperature = 7f, BaseTemperature = 5f, DegreeDays = 900f, SeasonDays = 160, FrostTemperature = -10f, HeatLimit = 27f,
                DryMm = 500f, WetMm = 1500f, DroughtSensitivity = 0.7f, WearPerYear = -0.02f,
            },
        };

        /// <summary>Every crop, by <see cref="CropKind"/>.</summary>
        public static CropDef[] All => s_All;

        public static CropDef Of(CropKind kind) => (int)kind < s_All.Length ? s_All[(int)kind] : s_All[0];

        // An arable farm's rotation: each slot takes whichever of its crops suits the climate best.
        static readonly CropKind[][] s_Rotation =
        {
            new[] { CropKind.WinterWheat, CropKind.Sorghum },
            new[] { CropKind.SpringBarley, CropKind.Maize },
            new[] { CropKind.Potatoes, CropKind.Maize, CropKind.Sorghum },
            new[] { CropKind.Clover },
        };

        /// <summary>Slots in an arable farm's rotation.</summary>
        public static int RotationLength => s_Rotation.Length;

        /// <summary>Below this suitability, thousandths, a farm leaves the field fallow rather than sow.</summary>
        public const int LeastWorthSowing = 300;

        /// <summary>How much better, thousandths, another crop of a rotation slot must suit the climate to replace the usual one.</summary>
        public const int PreferenceMargin = 150;

        /// <summary>
        /// The crop a farm of <paramref name="role"/> sows at a rotation slot, for this climate
        /// (Fallow when nothing is worth it). <paramref name="irrigated"/>: the field is watered
        /// (#398), so the climate's dryness does not count against thirsty crops.
        /// </summary>
        public static CropKind Choose(FarmRole role, int slot, Climate climate, float coolerBy, bool irrigated = false)
        {
            switch (role)
            {
                case FarmRole.Garden:
                    return SuitabilityPermille(Of(CropKind.Vegetables), climate, coolerBy, irrigated) >= LeastWorthSowing ? CropKind.Vegetables : CropKind.Fallow;
                case FarmRole.Pasture:
                    return SuitabilityPermille(Of(CropKind.Grass), climate, coolerBy, irrigated) >= LeastWorthSowing / 2 ? CropKind.Grass : CropKind.Fallow;
                case FarmRole.Arable:
                    // The slot's first crop (the usual one) unless another suits the climate clearly better.
                    CropKind best = CropKind.Fallow;
                    int bestSuit = LeastWorthSowing - 1;
                    foreach (CropKind k in s_Rotation[((slot % s_Rotation.Length) + s_Rotation.Length) % s_Rotation.Length])
                    {
                        int s = SuitabilityPermille(Of(k), climate, coolerBy, irrigated);
                        if (s > bestSuit + (best == CropKind.Fallow ? 0 : PreferenceMargin))
                        {
                            best = k;
                            bestSuit = s;
                        }
                    }

                    return best;
                default:
                    return CropKind.Fallow;
            }
        }

        /// <summary>The normal daily mean temperature on a day of the year, <paramref name="coolerBy"/> degrees below the station's.</summary>
        public static float Normal(Climate climate, int dayOfYear, float coolerBy) =>
            Climate.Daily(climate.MeanTemperature, ((dayOfYear % 365) + 365) % 365) - coolerBy;

        /// <summary>
        /// The day of the year (0 = 1 January) a crop is sown, from the climate's
        /// normals: spring crops on the first day the normal rises through the
        /// sowing temperature, winter crops on the first it falls through it.
        /// Where it never gets that cold, on the coolest day; where it never
        /// gets that warm, -1 (never). Perennials -1.
        /// </summary>
        public static int SowDay(CropDef crop, Climate climate, float coolerBy)
        {
            if (crop == null || climate == null || crop.Perennial || crop.Kind == CropKind.Fallow) return -1;
            float sow = crop.SowTemperature;
            float previous = Normal(climate, 364, coolerBy);
            int coolest = 0, warmest = 0;
            float coolestT = float.MaxValue, warmestT = float.MinValue;
            for (int d = 0; d < 365; d++)
            {
                float t = Normal(climate, d, coolerBy);
                if (crop.WinterSown ? previous >= sow && t < sow : previous < sow && t >= sow) return d;
                if (t < coolestT)
                {
                    coolestT = t;
                    coolest = d;
                }

                if (t > warmestT)
                {
                    warmestT = t;
                    warmest = d;
                }

                previous = t;
            }

            if (crop.WinterSown) return warmestT < sow ? (warmestT > crop.BaseTemperature + 5f ? warmest : -1) : coolest;
            return warmestT < sow ? -1 : coolest;
        }

        /// <summary>
        /// How well a crop does in a climate against the best, thousandths: whether the
        /// season is warm and long enough for it to ripen, the rain, summer heat,
        /// and (winter crops) a winter cold enough to set the grain. Fertility comes on top.
        /// <paramref name="irrigated"/> (#398): watered fields lack no rain (too much still harms).
        /// </summary>
        public static int SuitabilityPermille(CropDef crop, Climate climate, float coolerBy, bool irrigated = false)
        {
            if (crop == null || climate == null || crop.Kind == CropKind.Fallow) return 0;

            // Warmth: the degree days the season gives against what the crop needs.
            double warmth;
            if (crop.Perennial)
            {
                double year = 0;
                for (int d = 0; d < 365; d++) year += Math.Max(0f, Normal(climate, d, coolerBy) - crop.BaseTemperature);
                warmth = Math.Min(1.0, year / (crop.DegreeDays * 3.0)); // three cuts a year at least
            }
            else
            {
                int sow = SowDay(crop, climate, coolerBy);
                if (sow < 0) return 0;
                double sum = 0;
                for (int d = 0; d < crop.SeasonDays; d++) sum += Math.Max(0f, Normal(climate, sow + d, coolerBy) - crop.BaseTemperature);
                warmth = Math.Min(1.0, sum / crop.DegreeDays);
            }

            // Rain: a fifth of a crop at half what it needs, all of it from DryMm to WetMm, 60 % at twice WetMm.
            double rain = climate.AnnualPrecipitation;
            double wet;
            if (rain < crop.DryMm && irrigated) wet = 1.0;
            else if (rain < crop.DryMm) wet = rain <= crop.DryMm * 0.5 ? 0.2 : 0.2 + 0.8 * (rain - crop.DryMm * 0.5) / (crop.DryMm * 0.5);
            else if (rain <= crop.WetMm) wet = 1.0;
            else wet = Math.Max(0.6, 1.0 - 0.4 * (rain - crop.WetMm) / crop.WetMm);

            // Heat: the warmest month's mean over the crop's limit, down to 30 % eight degrees over.
            float hottest = float.MinValue, coldest = float.MaxValue;
            for (int m = 0; m < 12; m++)
            {
                hottest = Math.Max(hottest, climate.MeanTemperature[m] - coolerBy);
                coldest = Math.Min(coldest, climate.MeanTemperature[m] - coolerBy);
            }

            double heat = hottest <= crop.HeatLimit ? 1.0 : Math.Max(0.3, 1.0 - 0.7 * (hottest - crop.HeatLimit) / 8.0);

            // Winter crops need a winter: all of it with the coldest month at 10 °C or under, 30 % from 16 °C.
            double winter = 1.0;
            if (crop.WinterSown && coldest > 10f) winter = Math.Max(0.3, 1.0 - 0.7 * (coldest - 10f) / 6.0);

            return (int)Math.Round(1000.0 * warmth * wet * heat * winter);
        }
    }
}
