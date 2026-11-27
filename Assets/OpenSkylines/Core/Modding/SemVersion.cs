using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// A semantic version: major.minor.patch with an optional pre-release tag
    /// ("1.2.0-beta.1"). "1.2" reads as 1.2.0. Build metadata after '+' is ignored.
    /// </summary>
    public readonly struct SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
    {
        public readonly int Major;
        public readonly int Minor;
        public readonly int Patch;
        /// <summary>Empty for a release.</summary>
        public readonly string PreRelease;

        public SemVersion(int major, int minor = 0, int patch = 0, string preRelease = "")
        {
            if (major < 0 || minor < 0 || patch < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(major), "version numbers cannot be negative");
            }

            Major = major;
            Minor = minor;
            Patch = patch;
            PreRelease = preRelease ?? string.Empty;
        }

        public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

        public static SemVersion Parse(string text)
        {
            if (!TryParse(text, out SemVersion v, out _))
            {
                throw new FormatException($"'{text}' is not a version (expected major.minor.patch)");
            }

            return v;
        }

        public static bool TryParse(string text, out SemVersion version) => TryParse(text, out version, out _);

        /// <param name="partCount">How many numeric parts were written (1 to 3), for caret and tilde ranges.</param>
        public static bool TryParse(string text, out SemVersion version, out int partCount)
        {
            version = default;
            partCount = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            text = text.Trim();
            int plus = text.IndexOf('+');
            if (plus >= 0)
            {
                text = text.Substring(0, plus);
            }

            string pre = string.Empty;
            int dash = text.IndexOf('-');
            if (dash >= 0)
            {
                pre = text.Substring(dash + 1);
                text = text.Substring(0, dash);
                if (pre.Length == 0)
                {
                    return false;
                }
            }

            string[] parts = text.Split('.');
            if (parts.Length < 1 || parts.Length > 3)
            {
                return false;
            }

            var numbers = new int[3];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0 || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                {
                    return false;
                }
            }

            partCount = parts.Length;
            version = new SemVersion(numbers[0], numbers[1], numbers[2], pre);
            return true;
        }

        public int CompareTo(SemVersion other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;

            // A release sorts after its pre-releases.
            bool a = IsPreRelease, b = other.IsPreRelease;
            if (!a && !b) return 0;
            if (!a) return 1;
            if (!b) return -1;
            return ComparePreRelease(PreRelease, other.PreRelease);
        }

        static int ComparePreRelease(string x, string y)
        {
            string[] a = x.Split('.');
            string[] b = y.Split('.');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                bool an = int.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out int ai);
                bool bn = int.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out int bi);
                int c = an && bn ? ai.CompareTo(bi) : an ? -1 : bn ? 1 : string.CompareOrdinal(a[i], b[i]);
                if (c != 0) return c;
            }

            return a.Length.CompareTo(b.Length);
        }

        public bool Equals(SemVersion other) => CompareTo(other) == 0;
        public override bool Equals(object obj) => obj is SemVersion v && Equals(v);
        public override int GetHashCode() => ((Major * 397) ^ Minor) * 397 ^ Patch ^ (PreRelease ?? string.Empty).GetHashCode();
        public override string ToString() => IsPreRelease ? $"{Major}.{Minor}.{Patch}-{PreRelease}" : $"{Major}.{Minor}.{Patch}";

        public static bool operator <(SemVersion a, SemVersion b) => a.CompareTo(b) < 0;
        public static bool operator >(SemVersion a, SemVersion b) => a.CompareTo(b) > 0;
        public static bool operator <=(SemVersion a, SemVersion b) => a.CompareTo(b) <= 0;
        public static bool operator >=(SemVersion a, SemVersion b) => a.CompareTo(b) >= 0;
        public static bool operator ==(SemVersion a, SemVersion b) => a.CompareTo(b) == 0;
        public static bool operator !=(SemVersion a, SemVersion b) => a.CompareTo(b) != 0;
    }

    /// <summary>
    /// A set of versions, written like Cargo or npm ranges:
    /// <c>"*"</c> any; <c>"&gt;=0.4, &lt;0.6"</c> all comparators must hold;
    /// <c>"^2.1"</c> compatible (2.1.0 up to, not including, 3.0.0; for 0.x the
    /// minor is the breaking part); <c>"~1.2"</c> patch updates only;
    /// <c>"=1.2.3"</c> exactly. A bare version means the same as caret.
    /// Pre-releases only match when the range names a pre-release.
    /// </summary>
    public sealed class VersionRange
    {
        enum Op { Eq, Gt, Ge, Lt, Le }

        readonly struct Comparator
        {
            public readonly Op Op;
            public readonly SemVersion Version;

            public Comparator(Op op, SemVersion version)
            {
                Op = op;
                Version = version;
            }

            public bool Matches(SemVersion v)
            {
                int c = v.CompareTo(Version);
                switch (Op)
                {
                    case Op.Eq: return c == 0;
                    case Op.Gt: return c > 0;
                    case Op.Ge: return c >= 0;
                    case Op.Lt: return c < 0;
                    default: return c <= 0;
                }
            }
        }

        public static readonly VersionRange Any = new VersionRange("*", new List<Comparator>(), false);

        readonly List<Comparator> m_Comparators;
        readonly bool m_AllowsPreRelease;

        public string Text { get; }

        VersionRange(string text, List<Comparator> comparators, bool allowsPreRelease)
        {
            Text = text;
            m_Comparators = comparators;
            m_AllowsPreRelease = allowsPreRelease;
        }

        public static VersionRange Parse(string text)
        {
            if (!TryParse(text, out VersionRange range, out string error))
            {
                throw new FormatException(error);
            }

            return range;
        }

        public static bool TryParse(string text, out VersionRange range, out string error)
        {
            range = null;
            error = null;
            if (text == null)
            {
                error = "no version range";
                return false;
            }

            string trimmed = text.Trim();
            if (trimmed == "*" || trimmed.Length == 0)
            {
                range = Any;
                return true;
            }

            var comparators = new List<Comparator>();
            bool allowsPre = false;
            foreach (string rawPart in trimmed.Split(','))
            {
                string part = rawPart.Trim();
                Op op;
                int skip;
                char kind = ' ';
                if (part.StartsWith(">=", StringComparison.Ordinal)) { op = Op.Ge; skip = 2; }
                else if (part.StartsWith("<=", StringComparison.Ordinal)) { op = Op.Le; skip = 2; }
                else if (part.StartsWith(">", StringComparison.Ordinal)) { op = Op.Gt; skip = 1; }
                else if (part.StartsWith("<", StringComparison.Ordinal)) { op = Op.Lt; skip = 1; }
                else if (part.StartsWith("=", StringComparison.Ordinal)) { op = Op.Eq; skip = 1; }
                else if (part.StartsWith("^", StringComparison.Ordinal)) { op = Op.Ge; skip = 1; kind = '^'; }
                else if (part.StartsWith("~", StringComparison.Ordinal)) { op = Op.Ge; skip = 1; kind = '~'; }
                else { op = Op.Ge; skip = 0; kind = '^'; }

                string versionText = part.Substring(skip).Trim();
                if (!SemVersion.TryParse(versionText, out SemVersion v, out int parts))
                {
                    error = $"'{part}' in range '{text}' is not a version";
                    return false;
                }

                allowsPre |= v.IsPreRelease;
                if (op == Op.Eq && parts < 3)
                {
                    // "=1.2" means any 1.2.x.
                    comparators.Add(new Comparator(Op.Ge, v));
                    comparators.Add(new Comparator(Op.Lt, parts == 1 ? new SemVersion(v.Major + 1) : new SemVersion(v.Major, v.Minor + 1)));
                    continue;
                }

                comparators.Add(new Comparator(op, v));
                if (kind == '^')
                {
                    SemVersion upper = v.Major > 0 || parts == 1 ? new SemVersion(v.Major + 1)
                        : v.Minor > 0 || parts == 2 ? new SemVersion(0, v.Minor + 1)
                        : new SemVersion(0, 0, v.Patch + 1);
                    comparators.Add(new Comparator(Op.Lt, upper));
                }
                else if (kind == '~')
                {
                    SemVersion upper = parts == 1 ? new SemVersion(v.Major + 1) : new SemVersion(v.Major, v.Minor + 1);
                    comparators.Add(new Comparator(Op.Lt, upper));
                }
            }

            range = new VersionRange(trimmed, comparators, allowsPre);
            return true;
        }

        public bool Matches(SemVersion version)
        {
            if (version.IsPreRelease && !m_AllowsPreRelease && m_Comparators.Count > 0)
            {
                return false;
            }

            foreach (Comparator c in m_Comparators)
            {
                if (!c.Matches(version))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// True when <paramref name="version"/> is newer than this range
        /// allows but on the same compatibility line as the newest version
        /// it does allow (same major; same minor while the major is 0): every
        /// lower bound holds, and each upper bound it breaks is only a patch
        /// or minor release behind. A package whose game range is outgrown
        /// this way was never tried on the game, but no breaking release
        /// separates them. False when the range matches the version.
        /// </summary>
        public bool IsOutgrownBy(SemVersion version)
        {
            if (Matches(version) || m_Comparators.Count == 0)
            {
                return false;
            }

            var release = new SemVersion(version.Major, version.Minor, version.Patch);
            bool brokeUpperBound = false;
            foreach (Comparator c in m_Comparators)
            {
                if (c.Matches(release))
                {
                    continue;
                }

                SemVersion newestAllowed;
                switch (c.Op)
                {
                    case Op.Le:
                    case Op.Eq:
                        if (release.CompareTo(c.Version) < 0) return false; // older than allowed
                        newestAllowed = c.Version;
                        break;
                    case Op.Lt:
                        if (release.CompareTo(c.Version) < 0) return false;
                        SemVersion u = c.Version;
                        if (u.Patch > 0) newestAllowed = new SemVersion(u.Major, u.Minor, u.Patch - 1);
                        else if (u.Minor > 0) newestAllowed = new SemVersion(u.Major, u.Minor - 1, int.MaxValue);
                        else if (u.Major > 0) newestAllowed = new SemVersion(u.Major - 1, int.MaxValue, int.MaxValue);
                        else return false;
                        break;
                    default:
                        return false; // a lower bound fails: the version is too old
                }

                if (!SameLine(newestAllowed, release))
                {
                    return false;
                }

                brokeUpperBound = true;
            }

            // Only a pre-release tag kept it out: treat as untested too.
            return brokeUpperBound || version.IsPreRelease;
        }

        /// <summary>No breaking release between them: same major, and for 0.x the same minor.</summary>
        static bool SameLine(SemVersion a, SemVersion b) => a.Major == b.Major && (a.Major > 0 || a.Minor == b.Minor);

        public override string ToString() => Text;
    }
}
