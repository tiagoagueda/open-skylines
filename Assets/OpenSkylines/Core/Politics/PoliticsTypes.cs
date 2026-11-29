using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>The axes parties and households place themselves on.</summary>
    public enum Axis : byte
    {
        /// <summary>-100: public services and redistribution first; +100: low taxes and the market first.</summary>
        Economy,

        /// <summary>-100: development first; +100: nature and clean air first.</summary>
        Environment,

        /// <summary>-100: keep the town as it is; +100: build and grow.</summary>
        Growth,

        /// <summary>-100: traditional; +100: progressive.</summary>
        Social,
    }

    /// <summary>
    /// A position on the four ideology axes, each from -100 to +100. Parties,
    /// households, the national government and proposals all have one; a
    /// proposal's is the direction it pushes the town (0 on axes it does not touch).
    /// </summary>
    [Serializable]
    public struct Ideology : IEquatable<Ideology>
    {
        public const int AxisCount = 4;
        public const int Max = 100;

        public int Economy;
        public int Environment;
        public int Growth;
        public int Social;

        public Ideology(int economy, int environment, int growth, int social)
        {
            Economy = Clamp(economy);
            Environment = Clamp(environment);
            Growth = Clamp(growth);
            Social = Clamp(social);
        }

        public int this[Axis axis]
        {
            get
            {
                switch (axis)
                {
                    case Axis.Economy: return Economy;
                    case Axis.Environment: return Environment;
                    case Axis.Growth: return Growth;
                    default: return Social;
                }
            }
            set
            {
                switch (axis)
                {
                    case Axis.Economy: Economy = Clamp(value); break;
                    case Axis.Environment: Environment = Clamp(value); break;
                    case Axis.Growth: Growth = Clamp(value); break;
                    default: Social = Clamp(value); break;
                }
            }
        }

        /// <summary>Sum of the gaps on each axis: 0 (the same) to 800 (opposite corners).</summary>
        public int DistanceTo(in Ideology o) =>
            Math.Abs(Economy - o.Economy) + Math.Abs(Environment - o.Environment) + Math.Abs(Growth - o.Growth) + Math.Abs(Social - o.Social);

        /// <summary>
        /// How much someone at this position likes a proposal pushing in
        /// <paramref name="push"/>: positive when they agree. -400 to +400.
        /// </summary>
        public int Agreement(in Ideology push) =>
            (Economy * push.Economy + Environment * push.Environment + Growth * push.Growth + Social * push.Social) / Max;

        static int Clamp(int v) => v < -Max ? -Max : v > Max ? Max : v;

        public bool Equals(Ideology o) => Economy == o.Economy && Environment == o.Environment && Growth == o.Growth && Social == o.Social;
        public override bool Equals(object obj) => obj is Ideology o && Equals(o);
        public override int GetHashCode() => ((Economy * 397 + Environment) * 397 + Growth) * 397 + Social;
        public override string ToString() => $"economy {Economy}, environment {Environment}, growth {Growth}, social {Social}";
    }

    /// <summary>What households judge from their own lives.</summary>
    public enum Topic : byte
    {
        Commute,
        Housing,
        Services,
        Pollution,
        Noise,
        Safety,
        Jobs,
        Taxes,
    }

    public static class Topics
    {
        public const int Count = 8;

        public static readonly Topic[] All =
        {
            Topic.Commute, Topic.Housing, Topic.Services, Topic.Pollution, Topic.Noise, Topic.Safety, Topic.Jobs, Topic.Taxes,
        };

        /// <summary>The topic's name in English, for <see cref="Translations.T(string)"/>.</summary>
        public static string Name(Topic t)
        {
            switch (t)
            {
                case Topic.Commute: return Translations.Mark("Commute");
                case Topic.Housing: return Translations.Mark("Housing costs");
                case Topic.Services: return Translations.Mark("Public services");
                case Topic.Pollution: return Translations.Mark("Pollution");
                case Topic.Noise: return Translations.Mark("Noise");
                case Topic.Safety: return Translations.Mark("Safety");
                case Topic.Jobs: return Translations.Mark("Jobs");
                default: return Translations.Mark("Taxes");
            }
        }
    }

    /// <summary>
    /// English text with values, translated when shown. Values that are
    /// themselves <see cref="LocalText"/> are translated too; others (names,
    /// numbers) are shown as they are.
    /// </summary>
    public readonly struct LocalText
    {
        public readonly string English;
        public readonly object[] Args;

        public LocalText([Localised] string english, params object[] args)
        {
            English = english ?? string.Empty;
            Args = args ?? Array.Empty<object>();
        }

        public bool IsEmpty => string.IsNullOrEmpty(English);

        // A measured value kept as one: written in the reader's units when shown
        // (issue #776), and saved like any nested text (a key and a whole number).
        const string AreaValue = "unit-value:area", LengthValue = "unit-value:length", SpeedValue = "unit-value:speed", WindValue = "unit-value:wind";

        const string MillimetresValue = "unit-value:mm", HeightValue = "unit-value:height", VolumeValue = "unit-value:volume", FlowValue = "unit-value:litres-per-second";

        /// <summary>A pipe's size in millimetres, shown as <see cref="Setup.DisplayUnits.Millimetres"/>.</summary>
        public static LocalText Millimetres(double millimetres) => Measure(MillimetresValue, millimetres);

        /// <summary>A height in metres, shown as <see cref="Setup.DisplayUnits.Height"/>.</summary>
        public static LocalText Height(double metres) => Measure(HeightValue, metres);

        /// <summary>A volume in cubic metres, shown as <see cref="Setup.DisplayUnits.Volume"/>.</summary>
        public static LocalText Volume(double cubicMetres) => Measure(VolumeValue, cubicMetres);

        /// <summary>A flow in litres a second, shown as <see cref="Setup.DisplayUnits.SmallFlow"/>.</summary>
        public static LocalText SmallFlow(double litresPerSecond) => Measure(FlowValue, litresPerSecond);

        /// <summary>A wind's speed in m/s, shown as <see cref="Setup.DisplayUnits.WindSpeed"/>.</summary>
        public static LocalText Wind(double metresPerSecond) => Measure(WindValue, metresPerSecond);

        static LocalText Measure(string kind, double value) => new LocalText(kind, new object[] { (long)Math.Round(value) }); // i18n-ignore

        /// <summary>An area in square metres, shown as <see cref="Setup.DisplayUnits.Area"/>.</summary>
        public static LocalText Area(double squareMetres) => Measure(AreaValue, squareMetres);

        /// <summary>A distance in metres, shown as <see cref="Setup.DisplayUnits.Length"/>.</summary>
        public static LocalText Length(double metres) => Measure(LengthValue, metres);

        /// <summary>A speed in km/h, shown as <see cref="Setup.DisplayUnits.Speed"/>.</summary>
        public static LocalText Speed(double kilometresPerHour) => Measure(SpeedValue, kilometresPerHour);

        /// <summary>The text in the player's language.</summary>
        public override string ToString()
        {
            if (Args.Length == 1 && Args[0] is long measured)
            {
                switch (English)
                {
                    case AreaValue: return Setup.DisplayUnits.Area(measured);
                    case LengthValue: return Setup.DisplayUnits.Length(measured);
                    case SpeedValue: return Setup.DisplayUnits.Speed(measured);
                    case WindValue: return Setup.DisplayUnits.WindSpeed(measured);
                    case MillimetresValue: return Setup.DisplayUnits.Millimetres(measured);
                    case HeightValue: return Setup.DisplayUnits.Height(measured);
                    case VolumeValue: return Setup.DisplayUnits.Volume(measured);
                    case FlowValue: return Setup.DisplayUnits.SmallFlow(measured, "#,0");
                }
            }

            if (Args.Length == 0)
            {
                return Translations.T(English);
            }

            var shown = new object[Args.Length];
            for (int i = 0; i < Args.Length; i++)
            {
                shown[i] = Args[i] is LocalText t ? t.ToString() : Args[i];
            }

            return Translations.T(English, shown);
        }
    }

    /// <summary>The kinds of decision rulesets assign approvers to (same names as the ruleset API).</summary>
    public static class Decisions
    {
        public const string Budget = "budget";
        public const string TaxRate = "tax_rate";
        public const string Fees = "fees";
        public const string Loan = "loan";
        public const string LandUsePlanChange = "land_use_plan_change";
        public const string Expropriation = "expropriation";
        public const string ContestedProject = "contested_project";
        public const string Works = "works";
        public const string ServiceLevel = "service_level";
        public const string TransitLine = "transit_line";
        public const string SellLand = "sell_land";
        public const string Concession = "concession";
        public const string Annexation = "annexation";
        public const string Merger = "merger";
        public const string HeritageDemolition = "heritage_demolition";

        /// <summary>
        /// Declaring the insolvent municipality bankrupt, so the state takes over
        /// its finances (issue #306). Moved by the opposition or an AI mayor; a
        /// ruleset that leaves it out has the mayor's body vote on a motion
        /// from anyone but the mayor's side.
        /// </summary>
        public const string Bankruptcy = "bankruptcy";

        /// <summary>
        /// An environmental permit for a quarry, clay pit, mine, oil and gas
        /// field or geothermal wells (issue #136, <c>ExtractionPermits</c>):
        /// always contested, so a court may hear a challenge once approved.
        /// </summary>
        public const string EnvironmentalPermit = "environmental_permit";

        /// <summary>
        /// Putting a policy in force or repealing it, city-wide or in a district (issues #318
        /// and #319, <c>Policies.PolicyDefinition</c>); a policy may name another kind.
        /// </summary>
        public const string Policy = "policy";

        /// <summary>
        /// An agreement with a neighbouring municipality or the region: shared
        /// services, cost sharing, regional co-funding (issue #336,
        /// <c>AgreementBook</c>), tiered by what it is worth over its term.
        /// </summary>
        public const string Agreement = "agreement";

        /// <summary>A motion of no confidence in the mayor. Always voted in the mayor's body.</summary>
        public const string NoConfidence = "no_confidence";

        /// <summary>Kinds courts can hear a challenge against once approved.</summary>
        public static bool Challengeable(string kind) =>
            kind == ContestedProject || kind == LandUsePlanChange || kind == Expropriation || kind == HeritageDemolition || kind == Annexation;
    }

    /// <summary>Who decides, mirrored from the ruleset's approval tiers.</summary>
    public enum Approver : byte
    {
        Mayor,
        Body,
        Referendum,
        State,
    }

    public enum VoteMajority : byte
    {
        /// <summary>More for than against among those voting.</summary>
        Simple,

        /// <summary>More than half of all seats.</summary>
        Absolute,

        /// <summary>Two thirds of those voting.</summary>
        TwoThirds,
    }

    /// <summary>Who must approve one decision, and the steps before it.</summary>
    public struct ApprovalRule
    {
        public Approver By;
        public string BodyId;
        public VoteMajority Majority;
        public int ConsultationDays;
        public bool StateOpinion;
        public bool ReferendumAllowed;

        public static ApprovalRule MayorAlone => new ApprovalRule { By = Approver.Mayor };
    }

    public enum Vote : byte
    {
        Abstain,
        For,
        Against,
    }

    /// <summary>
    /// Small deterministic hashing for politics: every draw is a pure function
    /// of the game seed and what it is about, so results never depend on the
    /// order things were asked in.
    /// </summary>
    public static class PoliticsRandom
    {
        public static ulong Mix(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }

        public static ulong Hash(uint seed, long a, long b = 0, long c = 0, long d = 0) =>
            Mix(Mix(Mix(Mix(seed ^ 0x5851F42D4C957F2DUL ^ (ulong)a) ^ (ulong)b) ^ (ulong)c) ^ (ulong)d);

        /// <summary>A whole number from <paramref name="min"/> to <paramref name="maxExclusive"/> - 1.</summary>
        public static int Range(ulong hash, int min, int maxExclusive) =>
            maxExclusive <= min ? min : min + (int)(hash % (ulong)(maxExclusive - min));

        /// <summary>0 to 9 999, for chances in basis points: <c>Bp(h) &lt; chanceBp</c>.</summary>
        public static int Bp(ulong hash) => (int)(hash % 10_000UL);
    }

    static class PMath
    {
        public static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        public static long Clamp(long v, long min, long max) => v < min ? min : v > max ? max : v;

        /// <summary>Linear interpolation of y over x between two points, clamped at the ends.</summary>
        public static int Lerp(long x, long x0, int y0, long x1, int y1)
        {
            if (x <= x0) return y0;
            if (x >= x1) return y1;
            return (int)(y0 + (y1 - y0) * (x - x0) / (x1 - x0));
        }
    }
}
