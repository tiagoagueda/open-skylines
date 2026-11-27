using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// A date in an asset.toml (<c>available</c>, <c>discontinued</c>), as precise as
    /// the author knows it: a year ("1966"), a year and month ("1966-08") or a full
    /// ISO date ("1966-08-06"). <see cref="Month"/> and <see cref="Day"/> are 0 when
    /// not given.
    /// </summary>
    public readonly struct AssetDate : IEquatable<AssetDate>
    {
        public const int MinYear = 1, MaxYear = 9999;

        static readonly Regex s_Pattern = new Regex(@"^(\d{4})(?:-(\d{2})(?:-(\d{2}))?)?$", RegexOptions.CultureInvariant);

        public readonly int Year;
        /// <summary>1 to 12, or 0 when only the year is known.</summary>
        public readonly int Month;
        /// <summary>1 to 31, or 0 when only the year or the month is known.</summary>
        public readonly int Day;

        public AssetDate(int year, int month = 0, int day = 0)
        {
            if (!IsValid(year, month, day))
            {
                throw new ArgumentOutOfRangeException(nameof(year), $"{year}-{month}-{day} is not a date");
            }

            Year = year;
            Month = month;
            Day = day;
        }

        /// <summary>How much of the date is known: 1 the year, 2 the month too, 3 the day too.</summary>
        public int Precision => Day > 0 ? 3 : Month > 0 ? 2 : 1;

        public static bool IsValid(int year, int month, int day) =>
            year >= MinYear && year <= MaxYear && month >= 0 && month <= 12 && day >= 0 &&
            (month == 0 ? day == 0 : day <= DateTime.DaysInMonth(year, month));

        /// <summary>Reads "1966", "1966-08" or "1966-08-06". False for anything else, an impossible date included.</summary>
        public static bool TryParse(string text, out AssetDate date)
        {
            date = default;
            Match m = text == null ? Match.Empty : s_Pattern.Match(text.Trim());
            if (!m.Success)
            {
                return false;
            }

            int year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int month = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            int day = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            if ((m.Groups[2].Success && month == 0) || (m.Groups[3].Success && day == 0) || !IsValid(year, month, day))
            {
                return false;
            }

            date = new AssetDate(year, month, day);
            return true;
        }

        /// <summary>
        /// Compares at the precision both dates share: 1966 and 1966-08 are the same,
        /// 1966-07 is before 1966-08.
        /// </summary>
        public static int CompareShared(AssetDate a, AssetDate b)
        {
            int precision = Math.Min(a.Precision, b.Precision);
            int c = a.Year.CompareTo(b.Year);
            if (c != 0 || precision < 2) return c;
            c = a.Month.CompareTo(b.Month);
            if (c != 0 || precision < 3) return c;
            return a.Day.CompareTo(b.Day);
        }

        /// <summary>The ISO form the file holds: "1966", "1966-08" or "1966-08-06".</summary>
        public override string ToString() => Precision switch
        {
            3 => string.Format(CultureInfo.InvariantCulture, "{0:0000}-{1:00}-{2:00}", Year, Month, Day),
            2 => string.Format(CultureInfo.InvariantCulture, "{0:0000}-{1:00}", Year, Month),
            _ => Year.ToString("0000", CultureInfo.InvariantCulture),
        };

        public bool Equals(AssetDate other) => Year == other.Year && Month == other.Month && Day == other.Day;
        public override bool Equals(object obj) => obj is AssetDate d && Equals(d);
        public override int GetHashCode() => (Year * 13 + Month) * 32 + Day;
        public static bool operator ==(AssetDate a, AssetDate b) => a.Equals(b);
        public static bool operator !=(AssetDate a, AssetDate b) => !a.Equals(b);
    }
}
