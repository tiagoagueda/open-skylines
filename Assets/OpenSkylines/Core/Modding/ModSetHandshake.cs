using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// The content check in the join handshake (#377): what the session's
    /// <c>LocalIdentity.CheckModSet</c> runs on the coordinator with its own
    /// digest and the joiner's (both <see cref="ModSetDigest.ToBytes"/>).
    /// </summary>
    public static class ModSetHandshake
    {
        /// <summary>
        /// Null when the joiner may play (the sets match), else the refusal
        /// text to send: the differences as facts (<see cref="ModSetRefusal"/>),
        /// which the joiner turns into lines in its own language. Never throws.
        /// </summary>
        public static string Check(byte[] mine, byte[] theirs)
        {
            if (!ModSetDigest.TryRead(mine, out ModSetDigest host, out _))
            {
                // Our own digest is broken: compare bytes, as the session would without a check.
                return Same(mine, theirs) ? null : ModSetRefusal.Encode(new ModSetComparison(new[] { new ModSetDifference(ModSetDifferenceKind.Unreadable) }));
            }

            if (!ModSetDigest.TryRead(theirs, out ModSetDigest joiner, out _))
            {
                return ModSetRefusal.Encode(new ModSetComparison(new[] { new ModSetDifference(ModSetDifferenceKind.Unreadable) }));
            }

            ModSetComparison c = ModSetMatch.Compare(host, joiner);
            return c.IsMatch ? null : ModSetRefusal.Encode(c);
        }

        static bool Same(byte[] a, byte[] b) => (a ?? Array.Empty<byte>()).SequenceEqual(b ?? Array.Empty<byte>());
    }

    /// <summary>
    /// The differences of a refused join as short, language-free text that
    /// fits the protocol's refusal text (at most <see cref="MaxBytes"/> UTF-8
    /// bytes): a header line <c>osmodset1</c>, then one line per difference
    /// (<c>M a.metro 2.1.0 r https://...</c>), and <c>N 12</c> for those that
    /// did not fit. Sources are left out first when room runs short. The
    /// joiner reads it with <see cref="TryDecode"/> (untrusted: every field is
    /// checked again, unknown lines are skipped) and shows
    /// <see cref="ModSetComparison.Lines"/> in its own language.
    /// </summary>
    public static class ModSetRefusal
    {
        public const string Header = "osmodset1";
        /// <summary>Below the protocol's 512-byte refusal text.</summary>
        public const int MaxBytes = 500;
        const int MaxReadChars = 4096;
        const int MaxLines = 128;

        public static string Encode(ModSetComparison comparison)
        {
            var sb = new StringBuilder(Header);
            int used = Bytes(Header);
            const int reserve = 8; // "\nN 99999"
            var diffs = comparison?.Differences ?? Array.Empty<ModSetDifference>();
            int listed = 0;
            foreach (ModSetDifference d in diffs)
            {
                string full = Line(d, true);
                string brief = Line(d, false);
                string pick = used + 1 + Bytes(full) + reserve <= MaxBytes ? full : used + 1 + Bytes(brief) + reserve <= MaxBytes ? brief : null;
                if (pick == null) break;
                sb.Append('\n').Append(pick);
                used += 1 + Bytes(pick);
                listed++;
            }

            int rest = diffs.Count - listed + (comparison?.NotListed ?? 0);
            if (rest > 0) sb.Append("\nN ").Append(Math.Min(rest, 99999).ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>True when <paramref name="text"/> (a refusal text, possibly after a "Reason: " prefix) holds a content refusal.</summary>
        public static bool TryDecode(string text, out ModSetComparison comparison)
        {
            comparison = null;
            if (string.IsNullOrEmpty(text)) return false;
            if (text.Length > MaxReadChars) text = text.Substring(0, MaxReadChars);
            int at = text.IndexOf(Header, StringComparison.Ordinal);
            if (at < 0) return false;
            string[] lines = text.Substring(at).Split('\n');
            if (lines[0].Trim() != Header) return false;
            var list = new List<ModSetDifference>();
            int notListed = 0;
            foreach (string raw in lines.Skip(1).Take(MaxLines))
            {
                string[] f = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length == 0) continue;
                if (f[0] == "N")
                {
                    if (f.Length > 1 && int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out int n)) notListed = Math.Min(n, 99999);
                    continue;
                }

                ModSetDifference d = Parse(f);
                if (d != null) list.Add(d);
            }

            comparison = new ModSetComparison(list, list.Count == 0 && notListed == 0 ? 1 : notListed);
            return true;
        }

        static ModSetDifference Parse(string[] f)
        {
            string Field(int i) => i < f.Length ? f[i] : string.Empty;
            SemVersion? V(int i) => SemVersion.TryParse(Field(i), out SemVersion v) ? v : (SemVersion?)null;
            string Id() => ModManifest.IsValidId(Field(1)) ? Field(1) : null;
            switch (f[0])
            {
                case "G":
                    return V(1) is SemVersion gh && V(2) is SemVersion gj ? new ModSetDifference(ModSetDifferenceKind.GameVersion, hostVersion: gh, joinerVersion: gj) : null;
                case "A":
                    return new ModSetDifference(ModSetDifferenceKind.PluginApi, hostApis: Apis(Field(1)), joinerApis: Apis(Field(2)));
                case "S":
                    return new ModSetDifference(ModSetDifferenceKind.CommandSchema);
                case "U":
                    return new ModSetDifference(ModSetDifferenceKind.Unreadable);
            }

            string id = Id();
            if (id == null) return null;
            switch (f[0])
            {
                case "M":
                    return V(2) is SemVersion m ? new ModSetDifference(ModSetDifferenceKind.Missing, id, m, null, Source(f, 3)) : null;
                case "X":
                    return V(2) is SemVersion x ? new ModSetDifference(ModSetDifferenceKind.Extra, id, null, x) : null;
                case "V":
                    return V(2) is SemVersion vh && V(3) is SemVersion vj ? new ModSetDifference(ModSetDifferenceKind.OtherVersion, id, vh, vj, Source(f, 4)) : null;
                case "C":
                    return V(2) is SemVersion c ? new ModSetDifference(ModSetDifferenceKind.OtherContent, id, c, c, Source(f, 3)) : null;
                case "D":
                    return V(2) is SemVersion dv ? new ModSetDifference(ModSetDifferenceKind.CodeDiffers, id, dv, dv, Source(f, 3)) : null;
                case "P":
                    return V(2) is SemVersion p && (Field(3) == "1" || Field(3) == "0")
                        ? new ModSetDifference(ModSetDifferenceKind.CodeAllowed, id, p, p, hostRunsCode: Field(3) == "1")
                        : null;
                default:
                    return null;
            }
        }

        static ModSetSource Source(string[] f, int i)
        {
            if (f.Length <= i + 1) return ModSetSource.Unknown;
            if (f[i] == "r") return ModSetSource.Repository(f[i + 1]);
            if (f[i] == "g") return ModSetSource.Git(f[i + 1], f.Length > i + 2 ? f[i + 2] : string.Empty);
            return ModSetSource.Unknown;
        }

        /// <summary>A comma-separated API list as sent, or "?" when it is not one.</summary>
        static string Apis(string text)
        {
            if (text == "-") return string.Empty;
            return text.Length <= 64 && text.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == ',') ? text : "?";
        }

        static string Line(ModSetDifference d, bool withSource)
        {
            string hv = d.HostVersion?.ToString() ?? "-";
            string jv = d.JoinerVersion?.ToString() ?? "-";
            string src = withSource ? SourceText(d.Source) : string.Empty;
            switch (d.Kind)
            {
                case ModSetDifferenceKind.GameVersion: return $"G {hv} {jv}";
                case ModSetDifferenceKind.PluginApi: return $"A {Dash(d.HostApis)} {Dash(d.JoinerApis)}";
                case ModSetDifferenceKind.CommandSchema: return "S";
                case ModSetDifferenceKind.Unreadable: return "U";
                case ModSetDifferenceKind.Missing: return $"M {d.Id} {hv}{src}";
                case ModSetDifferenceKind.Extra: return $"X {d.Id} {jv}";
                case ModSetDifferenceKind.OtherVersion: return $"V {d.Id} {hv} {jv}{src}";
                case ModSetDifferenceKind.OtherContent: return $"C {d.Id} {hv}{src}";
                case ModSetDifferenceKind.CodeDiffers: return $"D {d.Id} {hv}{src}";
                case ModSetDifferenceKind.CodeAllowed: return $"P {d.Id} {hv} {(d.HostRunsCode ? "1" : "0")}";
                default: return "U";
            }
        }

        static string SourceText(ModSetSource s)
        {
            switch (s.Kind)
            {
                case ModSourceKind.Repository: return " r " + s.Address;
                case ModSourceKind.Git: return " g " + s.Address + (s.Commit.Length > 0 ? " " + s.Commit : string.Empty);
                default: return string.Empty;
            }
        }

        static string Dash(string s) => string.IsNullOrEmpty(s) ? "-" : s;

        static int Bytes(string s) => Encoding.UTF8.GetByteCount(s);
    }
}
