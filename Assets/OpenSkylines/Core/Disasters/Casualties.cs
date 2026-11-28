using System;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a disaster did to one person (issue #580).</summary>
    public enum CasualtyOutcome : byte
    {
        Unhurt = 0,
        Injured = 1,
        Killed = 2,
    }

    /// <summary>
    /// The chance a person caught by a disaster dies, and the chance one who
    /// survives is hurt (issue #580): shares, 0 to 1.
    /// </summary>
    public readonly struct CasualtyChance
    {
        public readonly double Death, Injury;

        public CasualtyChance(double death, double injury)
        {
            Death = Clamp01(death);
            Injury = Clamp01(injury);
        }

        /// <summary>From chances out of ten thousand (the meteor's tables).</summary>
        public static CasualtyChance Per10000(double deaths, double injured) => new CasualtyChance(deaths / 10_000.0, injured / 10_000.0);

        public bool None => Death <= 0 && Injury <= 0;

        /// <summary>The same chances scaled (a warning that let people shelter).</summary>
        public CasualtyChance Scaled(double deathFactor, double injuryFactor) => new CasualtyChance(Death * deathFactor, Injury * injuryFactor);

        /// <summary>
        /// The chance of a further blow for someone who came through the first
        /// one: a person who had <paramref name="before"/>'s chances and is now
        /// under <paramref name="now"/>'s (a building damaged further by an
        /// aftershock, a tornado's stronger gust) is drawn again for what
        /// <paramref name="now"/> adds, so the whole comes to <paramref name="now"/>'s.
        /// </summary>
        public static CasualtyChance Beyond(CasualtyChance now, CasualtyChance before)
        {
            double death = before.Death >= 1 ? 0 : Math.Max(0, now.Death - before.Death) / (1 - before.Death);
            double injury = before.Injury >= 1 ? 0 : Math.Max(0, now.Injury - before.Injury) / (1 - before.Injury);
            return new CasualtyChance(death, injury);
        }

        static double Clamp01(double v) => v > 0 ? v < 1 ? v : 1 : 0;
    }

    /// <summary>
    /// Who of the people a disaster catches dies or is hurt (issue #580,
    /// docs/design/DISASTERS.md "Casualties"): each person by their own draw,
    /// keyed by (world seed, the kind's stream, the disaster, the person and
    /// a salt that tells several blows of one disaster apart), so the same
    /// game takes the same people on every machine and after a load.
    /// </summary>
    public static class Casualties
    {
        /// <summary>The key of a person's draw: the person alone for salt 0 (one blow), else mixed with the salt.</summary>
        public static ulong Key(ulong person, ulong salt) =>
            salt == 0 ? person : person ^ ((salt + 0x9E3779B97F4A7C15UL) * 0xBF58476D1CE4E5B9UL);

        /// <summary>One person's fate under <paramref name="chance"/>.</summary>
        public static CasualtyOutcome Draw(uint seed, uint stream, long disasterId, ulong person, ulong salt, in CasualtyChance chance)
        {
            if (chance.None) return CasualtyOutcome.Unhurt;
            double u = DisasterRandom.For(seed, stream, disasterId, Key(person, salt)).NextDouble();
            return Of(u, chance);
        }

        /// <summary>The fate a uniform draw (0 to 1) gives: dead below the death chance, hurt next by the injury chance of the survivors.</summary>
        public static CasualtyOutcome Of(double u, in CasualtyChance chance)
        {
            if (u < chance.Death) return CasualtyOutcome.Killed;
            if (u < chance.Death + (1 - chance.Death) * chance.Injury) return CasualtyOutcome.Injured;
            return CasualtyOutcome.Unhurt;
        }
    }

    /// <summary>Where a person is when a disaster strikes (issue #580).</summary>
    public enum Whereabouts : byte
    {
        Home = 0,

        /// <summary>At their job's place (<c>Person.Work</c>).</summary>
        Work = 1,

        /// <summary>At their school or university (<c>Person.School</c>).</summary>
        School = 2,

        /// <summary>Out, indoors somewhere else: shopping, visiting. Not where a blow on a building or a point finds them.</summary>
        Out = 3,

        /// <summary>
        /// Out of doors in their neighbourhood (issue #580): on foot, on a bike,
        /// in a car, in a park; a share of those out by the time of day
        /// (<see cref="PeopleWhereabouts.OutdoorsShare"/>), placed round their
        /// home (<see cref="PeopleWhereabouts.OutdoorsOffset"/>). Found by the
        /// water, the wind and the blast where they are, by no building's roof.
        /// </summary>
        Outdoors = 4,
    }

    /// <summary>
    /// Where people are by the time of day (issue #580): a deterministic share
    /// at work, at school, out and at home, drawn per person. Workers are at
    /// their job through their eight-hour shift on working days (85 % there,
    /// 10 % out), half of them on the way in the hour each side of it; pupils
    /// and students at school on working days from 8:30 to 16:00 (90 %);
    /// everyone else, and the rest of the time, at home (97 % at night, 70 %
    /// by day, the rest out). Monday to Friday are working days.
    /// </summary>
    public static class PeopleWhereabouts
    {
        /// <summary>A shift's length, minutes.</summary>
        public const int ShiftMinutes = 8 * 60;

        /// <summary>School hours, minutes of the day.</summary>
        public const int SchoolFromMinute = 8 * 60 + 30, SchoolToMinute = 16 * 60;

        /// <summary>Night, minutes of the day: from 22:00 to 7:00.</summary>
        public const int NightFromMinute = 22 * 60, NightToMinute = 7 * 60;

        /// <summary>The day of the week of a game day (0 Monday to 6 Sunday; day 0, 1 January 1970, was a Thursday).</summary>
        public static int DayOfWeek(long dayNumber) => (int)(((dayNumber + 3) % 7 + 7) % 7);

        public static bool IsWorkday(long dayNumber) => DayOfWeek(dayNumber) < 5;

        /// <summary>
        /// Where one person is at <paramref name="minuteOfDay"/>, by a uniform
        /// draw <paramref name="u"/> (0 to 1): <paramref name="hasWork"/> /
        /// <paramref name="hasSchool"/> say whether they have a job or school
        /// place to be at, <paramref name="shiftStartMinute"/> when work starts.
        /// </summary>
        public static Whereabouts Of(bool hasWork, int shiftStartMinute, bool hasSchool, int minuteOfDay, bool workday, double u)
        {
            int m = ((minuteOfDay % 1440) + 1440) % 1440;
            if (workday && hasWork)
            {
                int since = ((m - shiftStartMinute) % 1440 + 1440) % 1440;
                if (since < ShiftMinutes) return u < 0.85 ? Whereabouts.Work : u < 0.95 ? Whereabouts.Out : Whereabouts.Home;
                if (since < ShiftMinutes + 60 || since >= 1440 - 60) return u < 0.5 ? Whereabouts.Out : Whereabouts.Home;
            }

            if (workday && hasSchool && m >= SchoolFromMinute && m < SchoolToMinute)
            {
                return u < 0.9 ? Whereabouts.School : u < 0.95 ? Whereabouts.Out : Whereabouts.Home;
            }

            bool night = m >= NightFromMinute || m < NightToMinute;
            return u < (night ? 0.97 : 0.7) ? Whereabouts.Home : Whereabouts.Out;
        }

        /// <summary>People out of doors are placed within this far of their home, metres.</summary>
        public const float OutdoorsRadiusM = 400f;

        /// <summary>
        /// Of the people out (<see cref="Whereabouts.Out"/>) at
        /// <paramref name="minuteOfDay"/>, the share out of doors rather than
        /// inside somewhere else (issue #580): most of them on the way at the
        /// rush hours (7:00 to 9:30 and 16:30 to 19:00, 60 %), half at night
        /// (those out then are mostly going home), 40 % through the day
        /// (shopping, at work's lunch) and 30 % in the evening (visiting, at a
        /// restaurant). Rounded shares, as for the rest.
        /// </summary>
        public static double OutdoorsShare(int minuteOfDay)
        {
            int m = ((minuteOfDay % 1440) + 1440) % 1440;
            if (m >= 7 * 60 && m < 9 * 60 + 30 || m >= 16 * 60 + 30 && m < 19 * 60) return 0.6;
            if (m >= NightFromMinute || m < NightToMinute) return 0.5;
            if (m >= 19 * 60) return 0.3;
            return 0.4;
        }

        /// <summary>Where a person out is, by a second uniform draw <paramref name="u"/>: out of doors (by <see cref="OutdoorsShare"/>) or inside somewhere else.</summary>
        public static Whereabouts OutOf(int minuteOfDay, double u) => u < OutdoorsShare(minuteOfDay) ? Whereabouts.Outdoors : Whereabouts.Out;

        /// <summary>
        /// Where round their home a person out of doors is, by two uniform draws:
        /// evenly over a disc <see cref="OutdoorsRadiusM"/> across (the square
        /// root of the first is the distance's share, the second the bearing).
        /// </summary>
        public static void OutdoorsOffset(double uDistance, double uBearing, out float dx, out float dz)
        {
            double r = OutdoorsRadiusM * Math.Sqrt(Math.Max(0, Math.Min(1, uDistance)));
            double a = 2 * Math.PI * uBearing;
            dx = (float)(r * Math.Cos(a));
            dz = (float)(r * Math.Sin(a));
        }
    }

    /// <summary>
    /// People in a building a disaster damages (issue #580): the dead and hurt
    /// among those inside by how much of it is ruined (the damage model's
    /// severity, thousandths). After HAZUS's indoor casualty rates by damage
    /// state, simplified: a few hurt in a damaged building, about one in a
    /// hundred in one out of use, and in a collapse one and a half in a
    /// hundred killed and fifteen hurt.
    /// </summary>
    public static class BuildingCasualties
    {
        // Severity (thousandths) and the death and injury chances there; straight lines between.
        static readonly int[] s_Severity = { 0, 50, 200, 500, 900, 1000 };
        static readonly double[] s_Death = { 0, 0, 0, 0.0002, 0.003, 0.015 };
        static readonly double[] s_Injury = { 0, 0.0005, 0.0025, 0.012, 0.05, 0.15 };

        /// <summary>What sheltering after a warning leaves of the injuries (an earthquake's early warning: people take cover).</summary>
        public const double ShelteredInjuryShare = 0.75;

        /// <summary>What of the chances inside a damaged building falls on someone out of doors beside it (issue #580): glass, tiles and facades in the street.</summary>
        public const double InTheStreetShare = 0.25;

        /// <summary>The chances inside a building ruined this much, thousandths.</summary>
        public static CasualtyChance At(int severityPermille)
        {
            int s = Math.Max(0, Math.Min(1000, severityPermille));
            if (s < DamageRules.DamagedFrom) return default; // too little to record is too little to hurt anyone
            for (int k = 1; k < s_Severity.Length; k++)
            {
                if (s > s_Severity[k]) continue;
                double t = (s - s_Severity[k - 1]) / (double)(s_Severity[k] - s_Severity[k - 1]);
                return new CasualtyChance(s_Death[k - 1] + (s_Death[k] - s_Death[k - 1]) * t, s_Injury[k - 1] + (s_Injury[k] - s_Injury[k - 1]) * t);
            }

            return new CasualtyChance(s_Death[s_Death.Length - 1], s_Injury[s_Injury.Length - 1]);
        }

        /// <summary>The chances of a blow that takes a building from <paramref name="beforePermille"/> to <paramref name="afterPermille"/> ruined.</summary>
        public static CasualtyChance Between(int beforePermille, int afterPermille) =>
            afterPermille <= beforePermille ? default : CasualtyChance.Beyond(At(afterPermille), At(beforePermille));
    }
}
