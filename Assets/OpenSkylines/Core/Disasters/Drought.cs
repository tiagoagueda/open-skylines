using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// How bad a drought is (issue #351), as a water authority declares it from
    /// the rain against the normal; kept in saves, so values never change.
    /// </summary>
    public enum DroughtLevel : byte
    {
        /// <summary>Rain about normal.</summary>
        None = 0,

        /// <summary>A dry spell worth watching: three months well short of rain.</summary>
        Watch = 1,

        /// <summary>A drought warning: soils dry, rivers low, reservoirs falling.</summary>
        Warning = 2,

        /// <summary>A declared drought: also the year short; restrictions on water use.</summary>
        Severe = 3,

        /// <summary>An extreme drought: severe restrictions, fires spread easily.</summary>
        Extreme = 4,
    }

    /// <summary>Who set off a drought's dry spell; kept in saves.</summary>
    public enum DroughtOrigin : byte
    {
        /// <summary>The disasters' own schedule.</summary>
        Natural = 0,

        /// <summary>By hand: god mode, a scenario, the console.</summary>
        Triggered = 1,
    }

    /// <summary>What happened to the drought on a day, for the notices.</summary>
    public enum DroughtEventKind : byte
    {
        /// <summary>The level went up.</summary>
        Worse,

        /// <summary>The level went down, but not to none.</summary>
        Easing,

        /// <summary>Back to normal after a drought of at least a warning.</summary>
        Over,
    }

    /// <summary>One change of a drought, with the numbers the notice tells.</summary>
    public readonly struct DroughtEvent
    {
        public readonly DroughtEventKind Kind;
        public readonly DroughtLevel Level;
        public readonly long Day;

        /// <summary>Rain over the last three months against the normal, thousandths.</summary>
        public readonly int ShortPermille;

        /// <summary>Rain over the last year against the normal, thousandths.</summary>
        public readonly int LongPermille;

        /// <summary>For <see cref="DroughtEventKind.Over"/>: the days since it began, and its worst level.</summary>
        public readonly int Days;
        public readonly DroughtLevel Peak;

        /// <summary>For <see cref="DroughtEventKind.Over"/>: the rain over the whole drought against the normal, thousandths.</summary>
        public readonly int EpisodePermille;

        public DroughtEvent(DroughtEventKind kind, DroughtLevel level, long day, int shortPermille, int longPermille, int days, DroughtLevel peak, int episodePermille)
        {
            Kind = kind;
            Level = level;
            Day = day;
            ShortPermille = shortPermille;
            LongPermille = longPermille;
            Days = days;
            Peak = peak;
            EpisodePermille = episodePermille;
        }
    }

    /// <summary>
    /// Drought (issue #351): water sources dry up and fires become more likely.
    /// Two parts:
    /// <list type="bullet">
    /// <item>The dry spell, the disaster itself: a blocking high that keeps
    /// most fronts off the map for months. Set off by the disasters' schedule
    /// or by hand (<see cref="StartSpell"/>); the weather reads it
    /// (<see cref="ClimateSettings.DrynessOn"/>): fewer and lighter wet days,
    /// clearer and warmer dry ones.</item>
    /// <item>The monitor, the warning: the rain that actually fell, day by
    /// day, against the climate's normal, over three months and over a year
    /// (exponential windows), and from those the level a water authority
    /// would declare (<see cref="Level"/>). A dry run of ordinary weather
    /// is declared just the same.</item>
    /// </list>
    /// The damage comes through the systems that already follow the rain:
    /// the soil dries and the rivers fall (<c>RiverFlow</c>), the reservoirs
    /// with them (<c>Dams</c>), crops wilt and ask for more irrigation
    /// (<c>FarmFields</c>, <c>Irrigation</c>), hydropower falls. On top, from
    /// the level: rivers coming from beyond the map bring less
    /// (<see cref="EdgePermille"/>), the water table falls by the recharge
    /// the aquifer missed (<see cref="MissedRechargePermille"/>), fires catch
    /// more easily (<see cref="Strength"/>, the wildfire danger's drought)
    /// and the automatic drinking water policy restricts use
    /// (<see cref="CallsFor"/>). The disaster kind is <see cref="DroughtDisaster"/>;
    /// the game's one drought is <see cref="DroughtSession.Current"/>. Plain
    /// C#, deterministic, saved whole. See docs/design/DISASTERS.md "Drought".
    /// </summary>
    public sealed class Drought
    {
        /// <summary>The short window (rain over about the last three months: its days have the mean age of a four-month block), days: the e-folding time of its memory.</summary>
        public const double ShortDays = 60d;

        /// <summary>The long window (rain over about the last year: the mean age of a twelve-month block), days.</summary>
        public const double LongDays = 180d;

        /// <summary>
        /// Rain added to both sides of each window's ratio, as a share of the
        /// window's share of a normal year, so a dry season with little rain
        /// due is not a drought: a rainless Lisbon summer stays at none, a
        /// rainless winter is a warning.
        /// </summary>
        public const double ShortSmoothing = 0.5d, LongSmoothing = 0.1d;

        /// <summary>Short-window ratio under which each level is declared, thousandths.</summary>
        public const int WatchPermille = 750, WarningPermille = 620, SeverePermille = 500, ExtremePermille = 380;

        /// <summary>Long-window ratio a severe and an extreme drought also need, thousandths.</summary>
        public const int SevereLongPermille = 800, ExtremeLongPermille = 650;

        /// <summary>A level is lifted only once the ratios are this far above its thresholds, thousandths (so it does not flicker).</summary>
        public const int LiftPermille = 100;

        /// <summary>A spell's length at the mildest and the worst severity, days.</summary>
        public const int NaturalMinDays = 150, NaturalMaxDays = 540;

        /// <summary>A spell's strength at the mildest and the worst severity (<see cref="ClimateSettings.DryStrength"/>).</summary>
        public const float NaturalMinStrength = 0.6f, NaturalMaxStrength = 0.95f;

        /// <summary>
        /// Natural dry spells a year at the realistic rate in a climate with
        /// <see cref="ReferenceRainMm"/> a year: a drought every twelve years
        /// or so, as in Iberia (2004-05, 2011-12, 2017, 2022-23).
        /// </summary>
        public const double SpellsPerYear = 1d / 12d;

        /// <summary>The yearly rain <see cref="SpellsPerYear"/> holds for, mm; drier climates have droughts more often.</summary>
        public const double ReferenceRainMm = 800d;

        /// <summary>Version of <see cref="Write"/>'s layout.</summary>
        public const int FormatVersion = 1;

        double m_ShortRain, m_ShortNormal, m_LongRain, m_LongNormal;
        bool m_Primed;
        long m_GatherHour = long.MinValue;
        long m_GatherDay = long.MinValue;
        double m_DayRain;
        double m_EpisodeRain, m_EpisodeNormal;
        readonly List<DroughtEvent> m_Events = new List<DroughtEvent>();

        /// <summary>The dry spell: its first day, its length (0: none) and strength, and who set it off.</summary>
        public long SpellFromDay { get; private set; }
        public int SpellDays { get; private set; }
        public float SpellStrength { get; private set; }
        public DroughtOrigin SpellOrigin { get; private set; }

        /// <summary>The level declared now.</summary>
        public DroughtLevel Level { get; private set; }

        /// <summary>The day the level last changed.</summary>
        public long LevelSinceDay { get; private set; } = long.MinValue;

        /// <summary>The day the dry run began (the first day at <see cref="DroughtLevel.Watch"/> or worse); long.MinValue when there is none.</summary>
        public long EpisodeFromDay { get; private set; } = long.MinValue;

        /// <summary>The worst level of the dry run so far.</summary>
        public DroughtLevel EpisodePeak { get; private set; }

        /// <summary>The normal rain of the last day taken, mm (for the recharge the aquifer misses).</summary>
        public double NormalDayMm { get; private set; }

        /// <summary>The last day taken, or long.MinValue.</summary>
        public long LastDay { get; private set; } = long.MinValue;

        /// <summary>Rain over the last three months against the normal, thousandths (1000 before the first day).</summary>
        public int ShortPermille => Ratio(m_ShortRain, m_ShortNormal, m_ShortSmooth);

        /// <summary>Rain over the last year against the normal, thousandths.</summary>
        public int LongPermille => Ratio(m_LongRain, m_LongNormal, m_LongSmooth);

        double m_ShortSmooth, m_LongSmooth;

        /// <summary>Changes since the last call, for the notices.</summary>
        public List<DroughtEvent> TakeEvents()
        {
            var events = new List<DroughtEvent>(m_Events);
            m_Events.Clear();
            return events;
        }

        // ------------------------------------------------------------ the dry spell

        /// <summary>Whether a dry spell is under way on a day.</summary>
        public bool SpellOn(long day) => SpellDays > 0 && day >= SpellFromDay && day < SpellFromDay + SpellDays;

        /// <summary>
        /// Sets off a dry spell from <paramref name="fromDay"/> for
        /// <paramref name="days"/> days at <paramref name="strength"/> (0 to 1),
        /// replacing any other.
        /// </summary>
        public void StartSpell(long fromDay, int days, float strength, DroughtOrigin origin)
        {
            SpellFromDay = fromDay;
            SpellDays = Math.Max(0, days);
            SpellStrength = float.IsNaN(strength) ? 0f : Math.Max(0f, Math.Min(1f, strength));
            SpellOrigin = origin;
        }

        /// <summary>Breaks the spell up: it eases off over <see cref="ClimateSettings.DryRampDays"/> from <paramref name="day"/>. False when none is under way.</summary>
        public bool EndSpell(long day)
        {
            if (!SpellOn(day)) return false;
            long left = SpellFromDay + SpellDays - day;
            if (left > ClimateSettings.DryRampDays)
            {
                SpellDays = (int)(day - SpellFromDay) + ClimateSettings.DryRampDays;
            }

            return true;
        }

        /// <summary>The spell on the weather's settings, so the weather follows it.</summary>
        public void Apply(ref ClimateSettings settings)
        {
            settings.DryFromDay = SpellFromDay;
            settings.DryDays = SpellDays;
            settings.DryStrength = SpellStrength;
        }

        /// <summary>A spell's length, days, from a disaster's severity (0 to 1): five months to a year and a half.</summary>
        public static int SpellDaysFor(double severity) =>
            NaturalMinDays + (int)Math.Round((NaturalMaxDays - NaturalMinDays) * Clamp01(severity));

        /// <summary>A spell's strength from a disaster's severity (0 to 1).</summary>
        public static float SpellStrengthFor(double severity) =>
            (float)(NaturalMinStrength + (NaturalMaxStrength - NaturalMinStrength) * Clamp01(severity));

        static double Clamp01(double v) => double.IsNaN(v) ? 0d : Math.Max(0d, Math.Min(1d, v));

        /// <summary>Natural dry spells a year at the realistic rate, for a climate's yearly rain: more often in drier climates, within 0.6 to 1.6 times the reference.</summary>
        public static double SpellsPerYearFor(double annualRainMm)
        {
            double factor = annualRainMm > 0d ? ReferenceRainMm / annualRainMm : 1.6d;
            return SpellsPerYear * Math.Max(0.6d, Math.Min(1.6d, factor));
        }

        // ------------------------------------------------------------ the monitor

        /// <summary>A day's normal rain from the climate's monthly normals, mm.</summary>
        public static double NormalRainMm(Climate climate, long day) =>
            climate == null ? 0d : Math.Max(0d, Climate.Daily(climate.Precipitation, WeatherModel.DayOfYear(day)) * 12d / 365d);

        /// <summary>
        /// Gathers an hour's rain (and melted snow), mm. When the hour is in a
        /// later day than the hours gathered so far, that day ends first
        /// (<see cref="EndDay"/>, against <paramref name="climate"/>'s normal).
        /// An hour already gathered is skipped.
        /// </summary>
        public void AddHour(long hourNumber, double waterMm, Climate climate)
        {
            if (hourNumber <= m_GatherHour) return;
            long day = GameCalendar.FloorDiv(hourNumber, 24);
            if (m_GatherDay != long.MinValue && day > m_GatherDay)
            {
                EndDay(m_GatherDay, m_DayRain, NormalRainMm(climate, m_GatherDay), climate?.AnnualPrecipitation ?? 0d);
                m_DayRain = 0d;
            }

            m_GatherDay = day;
            m_GatherHour = hourNumber;
            m_DayRain += Clean(waterMm);
        }

        /// <summary>
        /// Ends a day: its rain against its normal (<paramref name="normalMm"/>)
        /// and the climate's yearly rain (for the windows' smoothing); then the
        /// level. Days missed since the last (a jump in time) count as
        /// normal. A day already taken is skipped.
        /// </summary>
        public void EndDay(long day, double rainMm, double normalMm, double annualMm)
        {
            if (day <= LastDay) return;
            rainMm = Clean(rainMm);
            normalMm = Clean(normalMm);
            annualMm = Clean(annualMm);
            double meanDay = annualMm / 365d;
            double shortKeep = Math.Exp(-1d / ShortDays), longKeep = Math.Exp(-1d / LongDays);
            m_ShortSmooth = meanDay * ShortDays * ShortSmoothing;
            m_LongSmooth = meanDay * LongDays * LongSmoothing;
            if (!m_Primed)
            {
                // As if the rain had been normal for a long time.
                m_ShortRain = m_ShortNormal = meanDay / (1d - shortKeep);
                m_LongRain = m_LongNormal = meanDay / (1d - longKeep);
                m_Primed = true;
            }
            else if (LastDay != long.MinValue && day - LastDay > 1)
            {
                long missed = Math.Min(3650, day - LastDay - 1);
                Fill(ref m_ShortRain, ref m_ShortNormal, shortKeep, missed, meanDay);
                Fill(ref m_LongRain, ref m_LongNormal, longKeep, missed, meanDay);
            }

            m_ShortRain = m_ShortRain * shortKeep + rainMm;
            m_ShortNormal = m_ShortNormal * shortKeep + normalMm;
            m_LongRain = m_LongRain * longKeep + rainMm;
            m_LongNormal = m_LongNormal * longKeep + normalMm;
            LastDay = day;
            NormalDayMm = normalMm;

            if (EpisodeFromDay != long.MinValue)
            {
                m_EpisodeRain += rainMm;
                m_EpisodeNormal += normalMm;
            }

            Declare(day);
        }

        /// <summary><paramref name="days"/> normal days (a mean day's rain on both sides) through a window.</summary>
        static void Fill(ref double rain, ref double normal, double keep, long days, double meanDay)
        {
            double kept = Math.Pow(keep, days);
            double added = meanDay * (1d - kept) / (1d - keep);
            rain = rain * kept + added;
            normal = normal * kept + added;
        }

        static double Clean(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0d : Math.Max(0d, v);

        static int Ratio(double rain, double normal, double smooth)
        {
            double n = normal + smooth;
            if (!(n > 0d)) return 1000;
            return (int)Math.Round(Math.Max(0d, Math.Min(5d, (rain + smooth) / n)) * 1000d);
        }

        /// <summary>The level the ratios call for; <paramref name="margin"/> raises every threshold (lifting a level needs that much more rain).</summary>
        public static DroughtLevel LevelFor(int shortPermille, int longPermille, int margin = 0)
        {
            if (shortPermille < ExtremePermille + margin && longPermille < ExtremeLongPermille + margin) return DroughtLevel.Extreme;
            if (shortPermille < SeverePermille + margin && longPermille < SevereLongPermille + margin) return DroughtLevel.Severe;
            if (shortPermille < WarningPermille + margin) return DroughtLevel.Warning;
            if (shortPermille < WatchPermille + margin) return DroughtLevel.Watch;
            return DroughtLevel.None;
        }

        /// <summary>
        /// The level a drought in force keeps: what the ratios call for with
        /// every threshold <see cref="LiftPermille"/> higher, or, from the long
        /// window alone, a severe drought while the year is under
        /// <see cref="ExtremeLongPermille"/> (plus the margin) and a warning
        /// while under <see cref="SevereLongPermille"/>: a dry season after a
        /// dry year does not end a drought, the rain coming back does.
        /// </summary>
        public static DroughtLevel KeptLevel(int shortPermille, int longPermille)
        {
            DroughtLevel level = LevelFor(shortPermille, longPermille, LiftPermille);
            DroughtLevel fromYear = longPermille < ExtremeLongPermille + LiftPermille ? DroughtLevel.Severe
                : longPermille < SevereLongPermille + LiftPermille ? DroughtLevel.Warning
                : DroughtLevel.None;
            return fromYear > level ? fromYear : level;
        }

        void Declare(long day)
        {
            int s = ShortPermille, l = LongPermille;
            DroughtLevel raise = LevelFor(s, l);
            DroughtLevel keep = KeptLevel(s, l);
            DroughtLevel level = raise > Level ? raise : keep < Level ? keep : Level;
            if (level == Level) return;

            DroughtLevel before = Level;
            Level = level;
            LevelSinceDay = day;
            if (before == DroughtLevel.None)
            {
                EpisodeFromDay = day;
                EpisodePeak = DroughtLevel.None;
                m_EpisodeRain = m_EpisodeNormal = 0d;
            }

            bool worse = level > EpisodePeak;
            if (worse) EpisodePeak = level;

            if (level == DroughtLevel.None)
            {
                if (EpisodePeak >= DroughtLevel.Warning)
                {
                    int days = (int)Math.Min(int.MaxValue, day - EpisodeFromDay);
                    m_Events.Add(new DroughtEvent(DroughtEventKind.Over, level, day, s, l, days, EpisodePeak, EpisodeRatio));
                }

                EpisodeFromDay = long.MinValue;
                EpisodePeak = DroughtLevel.None;
                m_EpisodeRain = m_EpisodeNormal = 0d;
                return;
            }

            if (level > before)
            {
                // A first watch is said once a dry run begins; rising again to a level it had already reached is not news.
                if (worse) m_Events.Add(new DroughtEvent(DroughtEventKind.Worse, level, day, s, l, 0, EpisodePeak, EpisodeRatio));
            }
            else if (before >= DroughtLevel.Warning)
            {
                m_Events.Add(new DroughtEvent(DroughtEventKind.Easing, level, day, s, l, 0, EpisodePeak, EpisodeRatio));
            }
        }

        /// <summary>Rain over the dry run so far against the normal, thousandths (1000 when none).</summary>
        public int EpisodeRatio => m_EpisodeNormal > 0d ? (int)Math.Round(Math.Min(5d, m_EpisodeRain / m_EpisodeNormal) * 1000d) : 1000;

        // ------------------------------------------------------------ effects

        /// <summary>
        /// What rivers coming from beyond the map bring, thousandths of their
        /// usual: the land upstream is in the same drought. 1000 at no
        /// drought; from a watch, the mean of the two windows' ratios, never
        /// under 250.
        /// </summary>
        public int EdgePermille => Level == DroughtLevel.None ? 1000 : Math.Max(250, Math.Min(1000, (ShortPermille + LongPermille) / 2));

        /// <summary>
        /// The share of the normal recharge the aquifer misses, thousandths:
        /// from a warning, what the last three months fell short of normal
        /// (the water table then falls below its natural level).
        /// </summary>
        public int MissedRechargePermille => Level < DroughtLevel.Warning ? 0 : Math.Max(0, Math.Min(1000, 1000 - ShortPermille));

        /// <summary>
        /// The recharge the aquifer misses now, tenths of a millimetre of
        /// rain per hour: the normal rain of the day times
        /// <see cref="MissedRechargePermille"/>.
        /// </summary>
        public int MissedRechargeDeciMmPerHour => (int)Math.Round(NormalDayMm / 24d * 10d * MissedRechargePermille / 1000d);

        /// <summary>
        /// The drought's strength, 0 (none) to 1 (extreme), by the level
        /// declared: what the wildfire danger takes as its drought
        /// (<c>FireRisk.Danger</c>, issues #125/#347: dry fuel and dry ground
        /// let fires catch and run).
        /// </summary>
        public float Strength => StrengthOf(Level);

        /// <summary>
        /// How much more easily fires start and spread, thousandths of usual:
        /// 1000 at no drought, 1300 at a watch, 1700 at a warning, 2300 in a
        /// severe drought and 3000 in an extreme one (the wildfire's
        /// <c>WildfireSession.DroughtShare</c> reads it).
        /// </summary>
        public int FireDangerPermille => FireDangerFor(Level);

        public static int FireDangerFor(DroughtLevel level) => level switch
        {
            DroughtLevel.Watch => 1300,
            DroughtLevel.Warning => 1700,
            DroughtLevel.Severe => 2300,
            DroughtLevel.Extreme => 3000,
            _ => 1000,
        };

        public static float StrengthOf(DroughtLevel level) => level switch
        {
            DroughtLevel.Watch => 0.25f,
            DroughtLevel.Warning => 0.5f,
            DroughtLevel.Severe => 0.75f,
            DroughtLevel.Extreme => 1f,
            _ => 0f,
        };

        /// <summary>
        /// The drinking water restrictions a declared drought calls for under
        /// the automatic policy, wherever the city's water comes from (rivers
        /// and wells as much as reservoirs): restrictions at a severe drought,
        /// severe restrictions at an extreme one.
        /// </summary>
        public RationingStage CallsFor => Level switch
        {
            DroughtLevel.Severe => RationingStage.Restrictions,
            DroughtLevel.Extreme => RationingStage.Severe,
            _ => RationingStage.None,
        };

        // ------------------------------------------------------------ words

        public static string LevelName(DroughtLevel level) => level switch
        {
            DroughtLevel.Watch => Translations.Mark("dry spell (watch)"),
            DroughtLevel.Warning => Translations.Mark("drought warning"),
            DroughtLevel.Severe => Translations.Mark("severe drought"),
            DroughtLevel.Extreme => Translations.Mark("extreme drought"),
            _ => Translations.Mark("none"),
        };

        // ------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(SpellFromDay);
            w.Write(SpellDays);
            w.Write(SpellStrength);
            w.Write((byte)SpellOrigin);
            w.Write(m_Primed);
            w.Write(m_ShortRain);
            w.Write(m_ShortNormal);
            w.Write(m_LongRain);
            w.Write(m_LongNormal);
            w.Write(m_ShortSmooth);
            w.Write(m_LongSmooth);
            w.Write(m_GatherHour);
            w.Write(m_GatherDay);
            w.Write(m_DayRain);
            w.Write(LastDay);
            w.Write(NormalDayMm);
            w.Write((byte)Level);
            w.Write(LevelSinceDay);
            w.Write(EpisodeFromDay);
            w.Write((byte)EpisodePeak);
            w.Write(m_EpisodeRain);
            w.Write(m_EpisodeNormal);
        }

        /// <summary>Reads what <see cref="Write"/> wrote.</summary>
        public static Drought Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException("Unknown drought format " + version);
            var d = new Drought
            {
                SpellFromDay = r.ReadInt64(),
                SpellDays = Math.Max(0, r.ReadInt32()),
                SpellStrength = r.ReadSingle(),
                SpellOrigin = (DroughtOrigin)r.ReadByte(),
            };
            d.m_Primed = r.ReadBoolean();
            d.m_ShortRain = r.ReadDouble();
            d.m_ShortNormal = r.ReadDouble();
            d.m_LongRain = r.ReadDouble();
            d.m_LongNormal = r.ReadDouble();
            d.m_ShortSmooth = r.ReadDouble();
            d.m_LongSmooth = r.ReadDouble();
            d.m_GatherHour = r.ReadInt64();
            d.m_GatherDay = r.ReadInt64();
            d.m_DayRain = r.ReadDouble();
            d.LastDay = r.ReadInt64();
            d.NormalDayMm = r.ReadDouble();
            byte level = r.ReadByte();
            d.Level = level <= (byte)DroughtLevel.Extreme ? (DroughtLevel)level : DroughtLevel.None;
            d.LevelSinceDay = r.ReadInt64();
            d.EpisodeFromDay = r.ReadInt64();
            byte peak = r.ReadByte();
            d.EpisodePeak = peak <= (byte)DroughtLevel.Extreme ? (DroughtLevel)peak : DroughtLevel.None;
            d.m_EpisodeRain = r.ReadDouble();
            d.m_EpisodeNormal = r.ReadDouble();
            return d;
        }
    }
}
