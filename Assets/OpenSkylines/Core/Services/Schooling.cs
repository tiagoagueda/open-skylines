using System;

namespace OpenSkylines.Core.Services
{
    /// <summary>Which kind of school place someone needs, by age (issue #292).</summary>
    public enum SchoolLevel : byte
    {
        /// <summary>Not in education.</summary>
        None,

        /// <summary>Infants (under <see cref="Schooling.SchoolAge"/>) in day care.</summary>
        DayCare,

        /// <summary>Pupils from <see cref="Schooling.SchoolAge"/> to <see cref="Schooling.SecondaryAge"/>: basic education (primary and lower secondary).</summary>
        Primary,

        /// <summary>Pupils from <see cref="Schooling.SecondaryAge"/> to adulthood: upper secondary.</summary>
        Secondary,

        /// <summary>Students at university or college.</summary>
        University,
    }

    /// <summary>
    /// Schools and what they do for the pupils (issue #292, docs/design/SERVICES.md
    /// "Education"): which service demand takes which level, how good a school
    /// place is, and how that moves the chance of finishing basic and
    /// secondary school. Pure arithmetic, shared by the people simulation's
    /// Burst job and the services.
    /// <para>A pupil's school quality is a running mean, month by month, of the
    /// place they had: a city school counts its <c>school</c> points times its
    /// staffing; no place in the city (no school, or all full) counts
    /// <see cref="StandInQuality"/>, the neighbouring towns' schools, which
    /// gives exactly the rates of a city without schools.</para>
    /// </summary>
    public static class Schooling
    {
        /// <summary>Age school starts (as <c>Demography.SchoolAge</c>).</summary>
        public const int SchoolAge = 6;

        /// <summary>Age basic education ends and upper secondary starts (as <c>Demography.BasicSchoolEndAge</c>).</summary>
        public const int SecondaryAge = 15;

        /// <summary>Quality of a place in the neighbouring towns' schools: no place in the city's own.</summary>
        public const int StandInQuality = 50;

        /// <summary>Months the running mean of school quality looks back over, about.</summary>
        public const int MeanMonths = 24;

        /// <summary>The level of someone in education: infants in day care, pupils by age, students at university.</summary>
        public static SchoolLevel LevelOf(bool infant, bool pupil, bool student, int age)
        {
            if (student) return SchoolLevel.University;
            if (pupil) return age >= SecondaryAge ? SchoolLevel.Secondary : SchoolLevel.Primary;
            if (infant) return SchoolLevel.DayCare;
            return SchoolLevel.None;
        }

        /// <summary>Whether a service with this demand takes people of this level.</summary>
        public static bool Serves(ServiceDemand demand, SchoolLevel level)
        {
            switch (level)
            {
                case SchoolLevel.DayCare: return demand == ServiceDemand.Infants;
                case SchoolLevel.Primary: return demand == ServiceDemand.Pupils || demand == ServiceDemand.PrimaryPupils;
                case SchoolLevel.Secondary: return demand == ServiceDemand.Pupils || demand == ServiceDemand.SecondaryPupils;
                case SchoolLevel.University: return demand == ServiceDemand.Students;
                default: return false;
            }
        }

        /// <summary>The effect a school of this level is chosen by: <c>university</c> for students, <c>school</c> otherwise.</summary>
        public static string EffectOf(SchoolLevel level) =>
            level == SchoolLevel.University ? ServiceEffects.University : ServiceEffects.School;

        /// <summary>
        /// Quality of a place at a city school, 0 to 100: its <c>school</c>
        /// points times its staffing (basis points). Distance does not change
        /// the teaching; it only makes the trip longer.
        /// </summary>
        public static int PlaceQuality(int schoolPoints, int staffingBp)
        {
            long q = (long)Math.Max(0, Math.Min(100, schoolPoints)) * Math.Max(0, Math.Min(10_000, staffingBp)) / 10_000;
            return (int)q;
        }

        /// <summary>
        /// One more month at a place of this quality: the running mean
        /// (<paramref name="meanHundredths"/>, quality times 100) over the
        /// months so far, then over about <see cref="MeanMonths"/>.
        /// </summary>
        public static void Attend(ref byte months, ref ushort meanHundredths, int quality)
        {
            int m = Math.Min(255, months + 1);
            int n = Math.Min(m, MeanMonths);
            int target = Math.Max(0, Math.Min(100, quality)) * 100;
            int mean = months == 0 ? target : meanHundredths + (target - meanHundredths) / n;
            months = (byte)m;
            meanHundredths = (ushort)Math.Max(0, Math.Min(10_000, mean));
        }

        /// <summary>The quality a pupil had so far, 0 to 100; <see cref="StandInQuality"/> before any month at school.</summary>
        public static int QualityOf(byte months, ushort meanHundredths) =>
            months == 0 ? StandInQuality : Math.Max(0, Math.Min(100, (meanHundredths + 50) / 100));

        /// <summary>Chance, in percent, of finishing basic education at 15: 97 % at the stand-in's quality (as before #292), 91 % at none, 99 % at most.</summary>
        public static int BasicChancePercent(int quality) => Math.Max(85, Math.Min(99, 91 + quality * 12 / 100));

        /// <summary>Chance, in percent, of finishing secondary school at 18: 85 % at the stand-in's quality, 65 % at none, 97 % at most.</summary>
        public static int SecondaryChancePercent(int quality) => Math.Max(60, Math.Min(97, 65 + quality * 40 / 100));
    }
}
