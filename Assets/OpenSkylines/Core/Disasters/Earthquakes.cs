using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// How well a building or bridge was designed against earthquakes, by the
    /// building code in force when it was built (issue #346; the eras come from
    /// the ruleset's <c>earthquakes.codes</c>). Saved in rulesets by name.
    /// </summary>
    public enum SeismicCode : byte
    {
        /// <summary>No seismic design: unreinforced masonry, early concrete.</summary>
        PreCode = 0,

        /// <summary>A first code with small lateral forces (Portugal's RSCCS of 1958, France's PS 69).</summary>
        Low = 1,

        /// <summary>A modern code with ductility rules (Portugal's RSA/REBAP of 1983, France's PS 92).</summary>
        Moderate = 2,

        /// <summary>Capacity design to Eurocode 8.</summary>
        High = 3,
    }

    /// <summary>What an earthquake did to a building or bridge (HAZUS damage states). Saved, so values never change.</summary>
    public enum QuakeDamage : byte
    {
        None = 0,

        /// <summary>Hairline cracks, fallen plaster: cosmetic repairs.</summary>
        Slight = 1,

        /// <summary>Cracked walls and frames: repairs, people stay.</summary>
        Moderate = 2,

        /// <summary>Large cracks, parts out of plumb: unsafe until repaired.</summary>
        Extensive = 3,

        /// <summary>Collapsed, or about to: lost.</summary>
        Complete = 4,
    }

    /// <summary>Eurocode 8's ground types, from the shear-wave speed of the top 30 m (<see cref="SeismicSite"/>).</summary>
    public enum GroundType : byte
    {
        /// <summary>Rock (Vs30 over 800 m/s).</summary>
        A = 0,

        /// <summary>Very dense sand or gravel, very stiff clay, soft rock (360 to 800 m/s).</summary>
        B = 1,

        /// <summary>Dense to medium-dense sand and gravel, stiff clay (180 to 360 m/s).</summary>
        C = 2,

        /// <summary>Loose soil, soft clay (under 180 m/s).</summary>
        D = 3,

        /// <summary>A soft layer of 5 to 20 m over rock.</summary>
        E = 4,
    }

    /// <summary>
    /// The country's rules for earthquakes (issue #346), from the ruleset's
    /// <c>earthquakes</c> table: how strong the shaking the place should
    /// expect is, the largest quake its faults can make, the building codes
    /// by year, and the city's earthquake plan's cost. Defaults are a
    /// moderately seismic European country.
    /// </summary>
    public sealed class EarthquakeRules
    {
        /// <summary>The peak ground acceleration on rock with a 10 % chance in 50 years (the 475-year shaking of the codes), g.</summary>
        public double ReferencePgaG = 0.10;

        /// <summary>The largest magnitude the region's faults can make.</summary>
        public double MaxMagnitude = 7.0;

        /// <summary>Gutenberg-Richter b-value: each magnitude up is this power of ten rarer.</summary>
        public double BValue = 1.0;

        /// <summary>How far from the map the quakes that are counted can be, km.</summary>
        public double RegionKm = 150;

        /// <summary>Typical focal depth, km (crustal quakes: 5 to 20).</summary>
        public double DepthKm = 10;

        /// <summary>The city's earthquake plan (early-warning alerts, automatic gas shut-off, rapid damage checks), euros a year as cents.</summary>
        public long PlanCentsPerYear = 6_000_000;

        /// <summary>The codes by the year they came into force, oldest first. Before the first: <see cref="SeismicCode.PreCode"/>.</summary>
        public List<(int fromYear, SeismicCode code)> Codes = new List<(int, SeismicCode)>
        {
            (1960, SeismicCode.Low),
            (1985, SeismicCode.Moderate),
            (2010, SeismicCode.High),
        };

        /// <summary>The rules in force; null means the defaults (<see cref="Default"/>).</summary>
        public static EarthquakeRules Current { get; set; }

        /// <summary>The rules in force, or the defaults.</summary>
        public static EarthquakeRules InForce => Current ?? s_Default;

        static readonly EarthquakeRules s_Default = new EarthquakeRules();

        public static EarthquakeRules Default() => new EarthquakeRules();

        /// <summary>The code a building of this year was designed to (0 or less: unknown, <see cref="SeismicCode.Low"/>).</summary>
        public SeismicCode CodeFor(int year)
        {
            if (year <= 0) return SeismicCode.Low;
            SeismicCode code = SeismicCode.PreCode;
            foreach ((int from, SeismicCode c) in Codes)
            {
                if (year >= from) code = c;
            }

            return code;
        }

        public EarthquakeRules Clone()
        {
            var r = (EarthquakeRules)MemberwiseClone();
            r.Codes = new List<(int, SeismicCode)>(Codes);
            return r;
        }

        /// <summary>The code with a name as rulesets write it ("pre_code", "low", "moderate", "high"), or null.</summary>
        public static SeismicCode? ParseCode(string name) => name switch
        {
            "pre_code" => SeismicCode.PreCode,
            "low" => SeismicCode.Low,
            "moderate" => SeismicCode.Moderate,
            "high" => SeismicCode.High,
            _ => (SeismicCode?)null,
        };

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = null;
    }

    /// <summary>How the ground at a place answers shaking: its stiffness and whether it can liquefy.</summary>
    public readonly struct SiteResponse
    {
        /// <summary>Mean shear-wave speed of the top 30 m, m/s.</summary>
        public readonly double Vs30;

        public readonly GroundType Type;

        /// <summary>The peak acceleration at which the ground liquefies in a magnitude 7.5 quake, g; infinity where it cannot.</summary>
        public readonly double LiquefactionPgaG;

        public SiteResponse(double vs30, GroundType type, double liquefactionPgaG)
        {
            Vs30 = vs30;
            Type = type;
            LiquefactionPgaG = liquefactionPgaG;
        }

        /// <summary>Reference rock (760 m/s, the ground motion model's own).</summary>
        public static SiteResponse Rock => new SiteResponse(760, GroundType.B, double.PositiveInfinity);

        public bool CanLiquefy => !double.IsInfinity(LiquefactionPgaG);
    }

    /// <summary>
    /// The ground under a place as an earthquake sees it (issue #346), from
    /// the geology's strata (<see cref="GroundColumn"/>): the shear-wave speed
    /// of each material, averaged over the top 30 m as travel time (Vs30), the
    /// Eurocode 8 ground type, and liquefaction: young loose sand, silt and
    /// fill below a shallow water table.
    /// </summary>
    public static class SeismicSite
    {
        /// <summary>Typical shear-wave speed of a material, m/s.</summary>
        public static double ShearWaveSpeed(GroundMaterial m) => m switch
        {
            GroundMaterial.MadeGround => 170,
            GroundMaterial.Topsoil => 150,
            GroundMaterial.Peat => 60,
            GroundMaterial.Clay => 180,
            GroundMaterial.Silt => 170,
            GroundMaterial.Sand => 230,
            GroundMaterial.Gravel => 350,
            GroundMaterial.Till => 450,
            GroundMaterial.Chalk => 700,
            GroundMaterial.Marl => 500,
            GroundMaterial.Mudstone => 700,
            GroundMaterial.Sandstone => 1_200,
            GroundMaterial.Tuff => 600,
            GroundMaterial.Limestone => 1_500,
            GroundMaterial.Schist => 1_400,
            GroundMaterial.Granite => 2_000,
            GroundMaterial.Basalt => 1_800,
            GroundMaterial.RockSalt => 2_000,
            GroundMaterial.Coal => 1_000,
            _ => 760,
        };

        /// <summary>Peak acceleration (g, in a magnitude 7.5 quake, water table at the surface) that liquefies a saturated layer of it; infinity for one that cannot.</summary>
        public static double LiquefiesAtG(GroundMaterial m) => m switch
        {
            GroundMaterial.Sand => 0.10,
            GroundMaterial.MadeGround => 0.12,
            GroundMaterial.Silt => 0.13,
            GroundMaterial.Gravel => 0.22,
            _ => double.PositiveInfinity,
        };

        /// <summary>Units whose sands are young and loose (Holocene): the others' are old and dense, twice as hard to liquefy.</summary>
        public static bool YoungDeposits(GeologyUnit u) =>
            u == GeologyUnit.Alluvium || u == GeologyUnit.CoastalMarsh || u == GeologyUnit.DuneSand || u == GeologyUnit.PeatBog;

        /// <summary>How the ground of a column answers shaking; reference rock for none.</summary>
        public static SiteResponse Of(GroundColumn c)
        {
            if (c == null || c.Strata.Count == 0) return SiteResponse.Rock;
            double top = c.SurfaceY, bottom = top - 30.0, time = 0, softDepth = 0;
            bool softOverRock = true, below = false;
            double liquefy = double.PositiveInfinity;
            foreach (Stratum s in c.Strata)
            {
                double t = Math.Min(top, s.TopY), b = Math.Max(bottom, s.BottomY);
                if (t <= b) continue;
                double v = ShearWaveSpeed(s.Material);
                time += (t - b) / v;
                if (!below)
                {
                    if (v < 360) softDepth += t - b;
                    else
                    {
                        below = true;
                        softOverRock = v > 800;
                    }
                }

                // A saturated loose layer in the top 15 m can liquefy; harder the deeper the water table.
                double wetTop = Math.Min(t, c.WaterTableY);
                if (wetTop > b && c.SurfaceY - wetTop < 15.0)
                {
                    double g = LiquefiesAtG(s.Material);
                    if (!double.IsInfinity(g))
                    {
                        if (!YoungDeposits(c.Unit) && s.Material != GroundMaterial.MadeGround) g *= 2;
                        g *= 1 + Math.Max(0, c.SurfaceY - c.WaterTableY) / 6.0;
                        liquefy = Math.Min(liquefy, g);
                    }
                }
            }

            double vs30 = time > 0 ? 30.0 / time : 760;
            GroundType type = vs30 > 800 ? GroundType.A : vs30 >= 360 ? GroundType.B : vs30 >= 180 ? GroundType.C : GroundType.D;
            if (below && softOverRock && softDepth >= 5 && softDepth <= 20) type = GroundType.E;
            return new SiteResponse(vs30, type, liquefy);
        }
    }

    /// <summary>The shaking at one place.</summary>
    public readonly struct EarthquakeShaking
    {
        /// <summary>Peak ground acceleration at the surface, g.</summary>
        public readonly double PgaG;

        /// <summary>Modified Mercalli intensity, 1 to 12 (fractional).</summary>
        public readonly double Mmi;

        /// <summary>The ground liquefies here.</summary>
        public readonly bool Liquefies;

        public readonly GroundType Ground;

        public EarthquakeShaking(double pgaG, double mmi, bool liquefies, GroundType ground)
        {
            PgaG = pgaG;
            Mmi = mmi;
            Liquefies = liquefies;
            Ground = ground;
        }

        /// <summary>The intensity in Roman numerals as seismologists write it (I to XII).</summary>
        public string MmiNumeral => GroundMotion.Numeral(Mmi);
    }

    /// <summary>
    /// How strongly the ground shakes (issue #346). A simple ground-motion
    /// model: the peak acceleration on rock falls with the distance to the
    /// rupture (a fault of Wells and Coppersmith's length centred on the
    /// epicentre) and grows with magnitude, more slowly above 7 (saturation),
    /// with a median of about 0.2 g 10 km from a magnitude 6.5; soft ground
    /// amplifies it, less as the shaking gets strong (soil nonlinearity);
    /// Wald's (1999) relation gives the Mercalli intensity.
    /// </summary>
    public static class GroundMotion
    {
        /// <summary>Length of the fault that breaks, km (Wells and Coppersmith 1994, all slip types).</summary>
        public static double RuptureLengthKm(double magnitude) => Math.Pow(10, -2.44 + 0.59 * magnitude);

        /// <summary>Median peak ground acceleration on reference rock at a place <paramref name="epicentralKm"/> from the epicentre (the rupture taken as a disc), g.</summary>
        public static double RockPgaG(double magnitude, double epicentralKm, double depthKm) =>
            RockPgaGFromTrace(magnitude, Math.Max(0, epicentralKm - RuptureLengthKm(magnitude) / 2), depthKm);

        /// <summary>Median peak ground acceleration on reference rock at a place <paramref name="traceKm"/> from the surface trace of the rupture, g.</summary>
        public static double RockPgaGFromTrace(double magnitude, double traceKm, double depthKm)
        {
            double r = Math.Max(3, Math.Sqrt(traceKm * traceKm + depthKm * depthKm));
            double m = 0.32 * Math.Min(magnitude, 7) + 0.12 * Math.Max(0, magnitude - 7);
            double log = -1.72 + m - Math.Log10(r) - 0.002 * r;
            return Math.Min(2.0, Math.Pow(10, log));
        }

        /// <summary>How much the ground multiplies the rock's shaking: up to three times on soft ground in weak shaking, less in strong.</summary>
        public static double Amplification(double vs30, double rockPgaG)
        {
            if (!(vs30 > 0)) return 1;
            double b = 0.6 - 0.5 * Math.Min(1, Math.Max(0, rockPgaG) / 0.4);
            return Math.Max(0.8, Math.Min(3.0, Math.Pow(760 / vs30, b)));
        }

        /// <summary>Modified Mercalli intensity from the peak acceleration (Wald et al. 1999).</summary>
        public static double Mmi(double pgaG)
        {
            if (!(pgaG > 0)) return 1;
            double l = Math.Log10(pgaG * 980.665);
            double mmi = 3.66 * l - 1.66;
            if (mmi < 5) mmi = 2.20 * l + 1.00;
            return Math.Max(1, Math.Min(12, mmi));
        }

        /// <summary>Liquefaction's magnitude scaling: a smaller quake shakes for less time, so it takes more to liquefy.</summary>
        public static double MagnitudeScaling(double magnitude) => Math.Pow(10, 2.24) / Math.Pow(Math.Max(4, magnitude), 2.56);

        /// <summary>The shaking a quake gives a place this far from its epicentre, on this ground.</summary>
        public static EarthquakeShaking At(double magnitude, double epicentralKm, double depthKm, in SiteResponse site) =>
            AtTrace(magnitude, Math.Max(0, epicentralKm - RuptureLengthKm(magnitude) / 2), depthKm, site);

        /// <summary>The shaking a quake gives a place this far from the rupture's surface trace, on this ground.</summary>
        public static EarthquakeShaking AtTrace(double magnitude, double traceKm, double depthKm, in SiteResponse site)
        {
            double rock = RockPgaGFromTrace(magnitude, traceKm, depthKm);
            double pga = rock * Amplification(site.Vs30, rock);
            bool liquefies = site.CanLiquefy && magnitude >= 5 && pga >= site.LiquefactionPgaG * MagnitudeScaling(magnitude);
            return new EarthquakeShaking(pga, Mmi(pga), liquefies, site.Type);
        }

        static readonly string[] s_Numerals = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII" };

        public static string Numeral(double mmi) => s_Numerals[Math.Max(1, Math.Min(12, (int)Math.Floor(mmi + 0.5))) - 1];

        /// <summary>What people feel and see at an intensity, in a few words, marked for translation.</summary>
        public static string Felt(double mmi) => (int)Math.Floor(mmi + 0.5) switch
        {
            <= 2 => Translations.Mark("not felt"),
            3 => Translations.Mark("weak"),
            4 => Translations.Mark("light"),
            5 => Translations.Mark("moderate"),
            6 => Translations.Mark("strong"),
            7 => Translations.Mark("very strong"),
            8 => Translations.Mark("severe"),
            9 => Translations.Mark("violent"),
            _ => Translations.Mark("extreme"),
        };
    }

    /// <summary>
    /// What shaking does to buildings and bridges (issue #346): HAZUS-style
    /// lognormal fragility curves by the code they were built to and their
    /// height, the median acceleration of each damage state lowered for one
    /// in poor condition; liquefaction moves the foundations (one damage
    /// state worse, at least moderate, except tall buildings on piles).
    /// </summary>
    public static class SeismicFragility
    {
        /// <summary>Spread of the fragility curves (lognormal standard deviation).</summary>
        public const double Beta = 0.6;

        // Median PGA (g) for slight, moderate, extensive, complete: [code][height class][state].
        static readonly double[][][] s_Buildings =
        {
            new[] { new[] { 0.12, 0.20, 0.35, 0.55 }, new[] { 0.10, 0.17, 0.30, 0.48 }, new[] { 0.10, 0.16, 0.28, 0.45 } },
            new[] { new[] { 0.16, 0.28, 0.50, 0.80 }, new[] { 0.14, 0.24, 0.44, 0.70 }, new[] { 0.13, 0.22, 0.40, 0.65 } },
            new[] { new[] { 0.20, 0.36, 0.70, 1.10 }, new[] { 0.18, 0.32, 0.62, 1.00 }, new[] { 0.17, 0.30, 0.58, 0.95 } },
            new[] { new[] { 0.25, 0.48, 0.95, 1.50 }, new[] { 0.23, 0.43, 0.85, 1.35 }, new[] { 0.22, 0.40, 0.80, 1.30 } },
        };

        static readonly double[][] s_Bridges =
        {
            new[] { 0.25, 0.35, 0.45, 0.60 },
            new[] { 0.30, 0.45, 0.60, 0.80 },
            new[] { 0.40, 0.60, 0.85, 1.10 },
            new[] { 0.50, 0.80, 1.10, 1.50 },
        };

        /// <summary>0 low-rise (1 to 3 floors), 1 mid-rise (4 to 7), 2 high-rise.</summary>
        public static int HeightClass(int floors) => floors <= 3 ? 0 : floors <= 7 ? 1 : 2;

        /// <summary>The median acceleration of a damage state (1 slight to 4 complete) for a building, g.</summary>
        public static double BuildingMedianG(SeismicCode code, int floors, QuakeDamage state, int conditionPermille) =>
            s_Buildings[(int)code][HeightClass(floors)][(int)state - 1] * ConditionFactor(conditionPermille);

        public static double BridgeMedianG(SeismicCode code, QuakeDamage state, int conditionPermille) =>
            s_Bridges[(int)code][(int)state - 1] * ConditionFactor(conditionPermille);

        /// <summary>A building or bridge in poor condition gives way sooner: 0.6 of the medians at the bottom.</summary>
        public static double ConditionFactor(int conditionPermille) => 0.6 + 0.4 * Math.Max(0, Math.Min(1000, conditionPermille)) / 1000.0;

        /// <summary>The chance shaking of <paramref name="pgaG"/> does at least the damage whose median is <paramref name="medianG"/>.</summary>
        public static double Exceeds(double pgaG, double medianG) => pgaG > 0 && medianG > 0 ? NormalCdf(Math.Log(pgaG / medianG) / Beta) : 0;

        /// <summary>The damage a draw <paramref name="u"/> in [0, 1) gives a building.</summary>
        public static QuakeDamage Building(SeismicCode code, int floors, int conditionPermille, in EarthquakeShaking shaking, double u)
        {
            QuakeDamage d = QuakeDamage.None;
            for (int s = 4; s >= 1; s--)
            {
                if (u < Exceeds(shaking.PgaG, BuildingMedianG(code, floors, (QuakeDamage)s, conditionPermille)))
                {
                    d = (QuakeDamage)s;
                    break;
                }
            }

            if (shaking.Liquefies) d = floors >= 8 ? Max(d, QuakeDamage.Slight) : Max(Next(d), QuakeDamage.Moderate);
            return d;
        }

        /// <summary>The damage a draw gives a bridge (liquefaction moves its piers: one state worse, at least moderate).</summary>
        public static QuakeDamage Bridge(SeismicCode code, int conditionPermille, in EarthquakeShaking shaking, double u)
        {
            QuakeDamage d = QuakeDamage.None;
            for (int s = 4; s >= 1; s--)
            {
                if (u < Exceeds(shaking.PgaG, BridgeMedianG(code, (QuakeDamage)s, conditionPermille)))
                {
                    d = (QuakeDamage)s;
                    break;
                }
            }

            if (shaking.Liquefies) d = Max(Next(d), QuakeDamage.Moderate);
            return d;
        }

        // Buried pipes and cables, and the poles and towers of overhead lines: joints pull apart, pipes crack.
        static readonly double[] s_Lines = { 0.25, 0.45, 0.80, 1.20 };

        /// <summary>The damage a draw gives a utility line (liquefaction breaks buried pipes: one state worse, at least extensive).</summary>
        public static QuakeDamage Line(in EarthquakeShaking shaking, double u)
        {
            QuakeDamage d = QuakeDamage.None;
            for (int s = 4; s >= 1; s--)
            {
                if (u < Exceeds(shaking.PgaG, s_Lines[s - 1]))
                {
                    d = (QuakeDamage)s;
                    break;
                }
            }

            if (shaking.Liquefies) d = Max(Next(d), QuakeDamage.Extensive);
            return d;
        }

        /// <summary>
        /// How much of a thing a damage state ruins, thousandths, as the shared
        /// damage model reads it (<see cref="DamageRules"/>): slight and
        /// moderate leave it in use, extensive puts it out of use, complete
        /// destroys it.
        /// </summary>
        public static int SeverityPermille(QuakeDamage d) => ConditionLoss(d);

        /// <summary>What the damage takes off a building's condition, thousandths (complete: all of it).</summary>
        public static int ConditionLoss(QuakeDamage d) => d switch
        {
            QuakeDamage.Slight => 60,
            QuakeDamage.Moderate => 200,
            QuakeDamage.Extensive => 500,
            QuakeDamage.Complete => 1000,
            _ => 0,
        };

        /// <summary>What the damage adds to a bridge's decay (0 sound, 1 at the end of its life).</summary>
        public static float BridgeDecay(QuakeDamage d) => d switch
        {
            QuakeDamage.Slight => 0.05f,
            QuakeDamage.Moderate => 0.2f,
            QuakeDamage.Extensive => 0.45f,
            QuakeDamage.Complete => 1f,
            _ => 0f,
        };

        /// <summary>Days a bridge is closed for emergency works: extensive damage is repaired, a collapsed span rebuilt; 0 for one that stays open.</summary>
        public static int BridgeClosureDays(QuakeDamage d) => d switch
        {
            QuakeDamage.Extensive => 90,
            QuakeDamage.Complete => 365,
            _ => 0,
        };

        /// <summary>What shaking adds to a road's wear (cracks, settlement; liquefaction heaves it): 0 below 0.3 g.</summary>
        public static float RoadWear(in EarthquakeShaking s) =>
            (float)Math.Min(1.0, Math.Max(0, (s.PgaG - 0.3) / 3.0) + (s.Liquefies ? 0.5 : 0));

        /// <summary>The chance a building damaged so catches fire after the quake (broken gas pipes, fallen wiring); halved by automatic gas shut-off.</summary>
        public static double FireChance(QuakeDamage d, bool gasShutOff)
        {
            double p = d switch
            {
                QuakeDamage.Moderate => 0.003,
                QuakeDamage.Extensive => 0.02,
                QuakeDamage.Complete => 0.05,
                _ => 0,
            };
            return gasShutOff ? p / 2 : p;
        }

        static QuakeDamage Next(QuakeDamage d) => d >= QuakeDamage.Complete ? QuakeDamage.Complete : d + 1;

        static QuakeDamage Max(QuakeDamage a, QuakeDamage b) => a > b ? a : b;

        /// <summary>The standard normal distribution (Abramowitz and Stegun 7.1.26, error under 1.5e-7).</summary>
        public static double NormalCdf(double x)
        {
            double z = Math.Abs(x) / Math.Sqrt(2);
            double t = 1 / (1 + 0.3275911 * z);
            double erf = 1 - ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-z * z);
            return x >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
        }
    }

    /// <summary>
    /// How often earthquakes come and how they are followed (issue #346):
    /// a truncated Gutenberg-Richter distribution of magnitudes from 5 up to
    /// the region's largest, at a rate set by the shaking its codes expect
    /// (<see cref="EarthquakeRules.ReferencePgaG"/>), and aftershocks by
    /// Reasenberg and Jones's (1989) generic model (Omori's law with Båth's
    /// law's largest one about 1.2 below the main shock).
    /// </summary>
    public static class SeismicHazard
    {
        /// <summary>The smallest quake that happens by itself (smaller ones do no harm).</summary>
        public const double MinMagnitude = 5.0;

        /// <summary>Quakes of magnitude 5 or more a year in the region (0.02 a year at 0.05 g, 0.1 at 0.15 g, 0.33 at 0.3 g).</summary>
        public static double YearlyRate(EarthquakeRules rules) =>
            rules.MaxMagnitude <= MinMagnitude ? 0 : 2.0 * Math.Pow(Math.Max(0, rules.ReferencePgaG), 1.5);

        /// <summary>A magnitude from the truncated Gutenberg-Richter distribution; <paramref name="u"/> in [0, 1) (0: the smallest).</summary>
        public static double DrawMagnitude(EarthquakeRules rules, double u, double min = MinMagnitude)
        {
            double max = Math.Max(min, rules.MaxMagnitude), beta = Math.Max(0.1, rules.BValue) * Math.Log(10);
            double span = 1 - Math.Exp(-beta * (max - min));
            return Math.Round(min - Math.Log(1 - Math.Max(0, Math.Min(0.999999, u)) * span) / beta, 1);
        }

        /// <summary>Severity 0 is this magnitude (a quake felt but harmless; god mode's smallest, the smallest aftershocks).</summary>
        public const double ScaleFrom = 4.0;

        /// <summary>Magnitude from a severity in [0, 1] (0 a magnitude 4, 1 the largest the region makes, at least 7), as the registry's severities go.</summary>
        public static double MagnitudeOf(EarthquakeRules rules, double severity) =>
            Math.Round(ScaleFrom + Math.Max(0, Math.Min(1, severity)) * (TopOfScale(rules) - ScaleFrom), 1);

        /// <summary>The severity a magnitude has (inverse of <see cref="MagnitudeOf"/>).</summary>
        public static double SeverityOf(EarthquakeRules rules, double magnitude) =>
            Math.Max(0, Math.Min(1, (magnitude - ScaleFrom) / (TopOfScale(rules) - ScaleFrom)));

        /// <summary>Severity 1's magnitude: the region's largest, but at least 7 (god mode can always set off a strong one).</summary>
        static double TopOfScale(EarthquakeRules rules) => Math.Max(7.0, rules.MaxMagnitude);

        // Reasenberg and Jones's generic parameters.
        public const double AftershockA = -1.67, AftershockB = 0.91, AftershockP = 1.08, AftershockC = 0.05;

        /// <summary>Expected aftershocks of magnitude <paramref name="min"/> or more between <paramref name="fromDays"/> and <paramref name="toDays"/> after a main shock.</summary>
        public static double ExpectedAftershocks(double mainMagnitude, double min, double fromDays, double toDays)
        {
            if (toDays <= fromDays) return 0;
            double k = Math.Pow(10, AftershockA + AftershockB * (mainMagnitude - min));
            double q = 1 - AftershockP;
            return k * (Math.Pow(toDays + AftershockC, q) - Math.Pow(fromDays + AftershockC, q)) / q;
        }

        /// <summary>The chance of at least one aftershock of <paramref name="min"/> or more in the window.</summary>
        public static double AftershockChance(double mainMagnitude, double min, double fromDays, double toDays) =>
            1 - Math.Exp(-ExpectedAftershocks(mainMagnitude, min, fromDays, toDays));

        /// <summary>Aftershocks are followed for this many days.</summary>
        public const double AftershockDays = 30;

        /// <summary>Only aftershocks this far below the main shock or closer are played out (the rest do no harm).</summary>
        public const double AftershockSpan = 2.0;

        /// <summary>At most this many aftershocks per main shock.</summary>
        public const int MaxAftershocks = 12;

        /// <summary>
        /// The aftershocks a main shock will have: how long after it (days) and
        /// how strong, earliest first, drawn from <paramref name="random"/>.
        /// </summary>
        public static List<(double days, double magnitude)> Aftershocks(double mainMagnitude, ref DisasterRandom random)
        {
            var list = new List<(double, double)>();
            double min = Math.Max(4.0, mainMagnitude - AftershockSpan);
            if (min >= mainMagnitude) return list;
            double expected = ExpectedAftershocks(mainMagnitude, min, 0, AftershockDays);

            // A Poisson count (by multiplying uniforms; the means stay small).
            double limit = Math.Exp(-Math.Min(30, expected)), product = random.NextDouble();
            int count = 0;
            while (product > limit && count < MaxAftershocks)
            {
                count++;
                product *= random.NextDouble();
            }

            double q = 1 - AftershockP, lo = Math.Pow(AftershockC, q), hi = Math.Pow(AftershockDays + AftershockC, q);
            double beta = AftershockB * Math.Log(10), span = 1 - Math.Exp(-beta * (mainMagnitude - 0.1 - min));
            for (int i = 0; i < count; i++)
            {
                // Omori's law inverted, then a magnitude below the main shock's.
                double days = Math.Pow(lo + random.NextDouble() * (hi - lo), 1 / q) - AftershockC;
                double m = min - Math.Log(1 - random.NextDouble() * span) / beta;
                list.Add((Math.Max(0.001, days), Math.Round(m, 1)));
            }

            list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return list;
        }

        /// <summary>
        /// Seconds of warning an early-warning system gives a place at
        /// <paramref name="hypocentralKm"/> from the focus: the strong S waves
        /// travel at 3.5 km/s, the alert takes 8 s after the first P waves
        /// reach the stations; 0 in the blind zone near the epicentre.
        /// </summary>
        public static double WarningSeconds(double hypocentralKm) => Math.Max(0, hypocentralKm / 3.5 - 8);
    }

    /// <summary>
    /// One earthquake (issue #346): where and when, how strong, and the
    /// shaking it gives any place (<see cref="At"/>). What landslides (#350),
    /// tsunamis (#352) and the dams read, through <see cref="Earthquakes.Happened"/>.
    /// </summary>
    public sealed class Earthquake
    {
        /// <summary>The disaster's id (the registry's), or a number of its own; aftershocks have their own.</summary>
        public long Id;

        /// <summary>The main shock's id for an aftershock, 0 for a main shock.</summary>
        public long MainShockId;

        /// <summary>Calendar ms it struck.</summary>
        public long TimeMs;

        /// <summary>The epicentre, map metres (it can be off the map, or out at sea).</summary>
        public double X, Z;

        /// <summary>Focal depth, km.</summary>
        public double DepthKm;

        /// <summary>Moment magnitude.</summary>
        public double Magnitude;

        /// <summary>The fault's strike, degrees clockwise from north (+Z): the rupture runs this way and back from the epicentre.</summary>
        public double StrikeDeg;

        /// <summary>The ground at a place (from the geology); null reads reference rock everywhere.</summary>
        public Func<double, double, SiteResponse> Site;

        public bool IsAftershock => MainShockId != 0;

        /// <summary>Distance from the epicentre to a place, km.</summary>
        public double EpicentralKm(double x, double z)
        {
            double dx = x - X, dz = z - Z;
            return Math.Sqrt(dx * dx + dz * dz) / 1000.0;
        }

        /// <summary>Distance from the focus to a place, km.</summary>
        public double HypocentralKm(double x, double z)
        {
            double e = EpicentralKm(x, z);
            return Math.Sqrt(e * e + DepthKm * DepthKm);
        }

        /// <summary>Distance from a place to the rupture's surface trace (a line of <see cref="GroundMotion.RuptureLengthKm"/> along the strike, centred on the epicentre), km.</summary>
        public double TraceKm(double x, double z)
        {
            double half = GroundMotion.RuptureLengthKm(Magnitude) * 500;
            double a = StrikeDeg * Math.PI / 180;
            double ux = Math.Sin(a), uz = Math.Cos(a), dx = x - X, dz = z - Z;
            double t = Math.Max(-half, Math.Min(half, dx * ux + dz * uz));
            double px = dx - t * ux, pz = dz - t * uz;
            return Math.Sqrt(px * px + pz * pz) / 1000.0;
        }

        /// <summary>The shaking at a place.</summary>
        public EarthquakeShaking At(double x, double z) => GroundMotion.AtTrace(Magnitude, TraceKm(x, z), DepthKm, Site != null ? Site(x, z) : SiteResponse.Rock);

        /// <summary>The shaking at a place on given ground (a caller that has read the ground already).</summary>
        public EarthquakeShaking At(double x, double z, in SiteResponse site) => GroundMotion.AtTrace(Magnitude, TraceKm(x, z), DepthKm, site);

        /// <summary>How far from the epicentre the rock still shakes with <paramref name="pgaG"/>, km (where the effects end).</summary>
        public double ReachKm(double pgaG)
        {
            double lo = 0, hi = 1_000;
            if (GroundMotion.RockPgaG(Magnitude, 0, DepthKm) < pgaG) return 0;
            for (int i = 0; i < 40; i++)
            {
                double mid = (lo + hi) / 2;
                if (GroundMotion.RockPgaG(Magnitude, mid, DepthKm) >= pgaG) lo = mid;
                else hi = mid;
            }

            return lo;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.Write(MainShockId);
            w.Write(TimeMs);
            w.Write(X);
            w.Write(Z);
            w.Write(DepthKm);
            w.Write(Magnitude);
            w.Write(StrikeDeg);
        }

        public static Earthquake Read(BinaryReader r) => new Earthquake
        {
            Id = r.ReadInt64(),
            MainShockId = r.ReadInt64(),
            TimeMs = r.ReadInt64(),
            X = r.ReadDouble(),
            Z = r.ReadDouble(),
            DepthKm = r.ReadDouble(),
            Magnitude = r.ReadDouble(),
            StrikeDeg = r.ReadDouble(),
        };

        public override string ToString() => $"M{Magnitude:0.0} at ({X:0}, {Z:0}), {DepthKm:0} km deep, striking {StrikeDeg:0}°";
    }

    /// <summary>What an earthquake did to the city, once its damage is worked out.</summary>
    public sealed class EarthquakeLosses
    {
        /// <summary>Buildings by damage state (index: <see cref="QuakeDamage"/>).</summary>
        public readonly int[] Buildings = new int[5];

        /// <summary>Bridged road segments by damage state.</summary>
        public readonly int[] Bridges = new int[5];

        /// <summary>Homes in buildings that collapsed or became unsafe.</summary>
        public int HomesLost;

        /// <summary>Fires the quake started.</summary>
        public int Fires;

        /// <summary>Roads cracked or heaved.</summary>
        public int RoadsDamaged;

        /// <summary>Dams that broke.</summary>
        public int DamsBroken;

        /// <summary>Places where the ground liquefied (buildings standing on it).</summary>
        public int Liquefied;

        /// <summary>The strongest shaking at any building, g.</summary>
        public double PeakPgaG;

        /// <summary>Utility lines (pipes, cables) broken or cut.</summary>
        public int LinesDamaged;

        /// <summary>Service buildings damaged.</summary>
        public int ServicesDamaged;

        /// <summary>The damage model's toll of the strike (things damaged, destroyed, repairs), for the disaster's; not saved.</summary>
        public DisasterToll Toll;

        /// <summary>Buildings collapsed or unsafe (extensive or complete): what search and rescue goes to.</summary>
        public int Collapsed => Buildings[(int)QuakeDamage.Extensive] + Buildings[(int)QuakeDamage.Complete];

        public int Damaged => Buildings[1] + Buildings[2] + Buildings[3] + Buildings[4];

        public void Write(BinaryWriter w)
        {
            for (int i = 0; i < 5; i++) w.Write(Buildings[i]);
            for (int i = 0; i < 5; i++) w.Write(Bridges[i]);
            w.Write(HomesLost);
            w.Write(Fires);
            w.Write(RoadsDamaged);
            w.Write(DamsBroken);
            w.Write(Liquefied);
            w.Write(PeakPgaG);
            w.Write(LinesDamaged);
            w.Write(ServicesDamaged);
        }

        public static EarthquakeLosses Read(BinaryReader r)
        {
            var l = new EarthquakeLosses();
            for (int i = 0; i < 5; i++) l.Buildings[i] = r.ReadInt32();
            for (int i = 0; i < 5; i++) l.Bridges[i] = r.ReadInt32();
            l.HomesLost = r.ReadInt32();
            l.Fires = r.ReadInt32();
            l.RoadsDamaged = r.ReadInt32();
            l.DamsBroken = r.ReadInt32();
            l.Liquefied = r.ReadInt32();
            l.PeakPgaG = r.ReadDouble();
            l.LinesDamaged = r.ReadInt32();
            l.ServicesDamaged = r.ReadInt32();
            return l;
        }
    }

    /// <summary>
    /// Where the game hears of earthquakes (issue #346). <see cref="Happened"/>
    /// is raised the moment one strikes (main shocks and aftershocks), before
    /// its damage: landslides (#350) and tsunamis (#352) start from it, reading
    /// the epicentre, magnitude and <see cref="Earthquake.At"/>.
    /// <see cref="Damaged"/> follows once the city's damage is worked out.
    /// Handlers run on the main thread in the simulation step, so what they do
    /// stays deterministic; they must not keep the quake past the call.
    /// </summary>
    public static class Earthquakes
    {
        /// <summary>An earthquake struck.</summary>
        public static event Action<Earthquake> Happened;

        /// <summary>The city's damage from an earthquake has been worked out.</summary>
        public static event Action<Earthquake, EarthquakeLosses> Damaged;

        /// <summary>A quake strikes: what the earthquake disaster calls. Handlers that throw are skipped (and reported).</summary>
        public static void Raise(Earthquake quake, Action<Exception> onError = null)
        {
            if (quake == null || Happened == null) return;
            foreach (Delegate d in Happened.GetInvocationList())
            {
                try
                {
                    ((Action<Earthquake>)d)(quake);
                }
                catch (Exception e)
                {
                    onError?.Invoke(e);
                }
            }
        }

        public static void RaiseDamaged(Earthquake quake, EarthquakeLosses losses, Action<Exception> onError = null)
        {
            if (quake == null || Damaged == null) return;
            foreach (Delegate d in Damaged.GetInvocationList())
            {
                try
                {
                    ((Action<Earthquake, EarthquakeLosses>)d)(quake, losses);
                }
                catch (Exception e)
                {
                    onError?.Invoke(e);
                }
            }
        }

        /// <summary>Forgets every handler (tests).</summary>
        public static void ClearHandlers()
        {
            Happened = null;
            Damaged = null;
        }
    }
}
