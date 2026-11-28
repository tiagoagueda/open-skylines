using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>A command applied lately, for the report: its tick, issuer and type name only (never its fields).</summary>
    public readonly struct DesyncCommandEntry
    {
        public const int MaxTypeChars = 160;

        public readonly ulong Tick;
        public readonly int Issuer;
        public readonly string TypeName;

        public DesyncCommandEntry(ulong tick, int issuer, string typeName)
        {
            Tick = tick;
            Issuer = issuer;
            TypeName = DesyncReport.Clean(typeName, MaxTypeChars);
        }
    }

    /// <summary>
    /// The desync report file (#372): plain UTF-8 text, written by every
    /// machine that sees a desync into <c>&lt;persistent data&gt;/Desyncs/</c>,
    /// for a bug report. Format 1:
    ///
    /// <code>
    /// OpenSkylines desync report 1
    /// key: value lines (time, game, protocol, session, players, turn, tick, reference, diverged, ...)
    /// [mod set]    the digest's hash and size, then one line per package: id version content-hash
    /// [hashes]     player N (name): hash, "diverged" or "reference"
    /// [sections]   id: N=hash N=hash ... and "differs" where they do
    /// [commands]   tick T player N TypeName, oldest first
    /// </code>
    ///
    /// Names and type names are cleaned of control characters and capped.
    /// The file name is made here from the time and the turn, never from
    /// anything a peer sent.
    /// </summary>
    public sealed class DesyncReport
    {
        public const int FormatVersion = 1;
        public const string Folder = "Desyncs";

        public DesyncFinding Finding;
        public DateTime TimeUtc;
        public string GameVersion = "";
        public int Protocol = NetCodec.ProtocolVersion;
        public Net.SessionKind Kind;
        public ulong Tick;
        public double HashCostMs;
        public string LocalSavePath;
        /// <summary>This machine's mod-set digest bytes (<see cref="Modding.ModSetDigest.ToBytes"/>), as sent in Hello.</summary>
        public byte[] ModSetDigestBytes;
        public int CommandTurns;
        public readonly Dictionary<int, string> Names = new Dictionary<int, string>();
        public readonly List<DesyncCommandEntry> Commands = new List<DesyncCommandEntry>();

        /// <summary>"desync-20261128-153012-turn1234.txt".</summary>
        public static string FileName(DateTime utc, long turn) =>
            "desync-" + utc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-turn" + turn.ToString(CultureInfo.InvariantCulture) + ".txt";

        public string Label(int player)
        {
            string n = Names.TryGetValue(player, out string name) ? Clean(name, 32) : "";
            if (player < 0)
            {
                return n.Length > 0 ? "server (" + n + ")" : "server";
            }

            string p = "player " + player.ToString(CultureInfo.InvariantCulture);
            return n.Length > 0 ? p + " (" + n + ")" : p;
        }

        public string Format()
        {
            DesyncFinding f = Finding;
            DesyncVerdict v = f.Verdict;
            var s = new StringBuilder();
            s.Append("OpenSkylines desync report ").Append(FormatVersion).Append('\n');
            Line(s, "time", TimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            Line(s, "game", Clean(GameVersion, 64));
            Line(s, "protocol", Protocol.ToString(CultureInfo.InvariantCulture));
            Line(s, "session", Kind == Net.SessionKind.Star ? "server" : "mesh");
            Line(s, "this machine", Label(f.LocalPlayer));
            Line(s, "coordinator", Label(f.Coordinator));
            Line(s, "turn", f.Turn.ToString(CultureInfo.InvariantCulture));
            Line(s, "tick", Tick.ToString(CultureInfo.InvariantCulture));
            Line(s, "reference", StateDigest.Hex(v.Reference) + " (" + string.Join(", ", v.ReferencePlayers.Select(Label)) + ")");
            Line(s, "diverged", string.Join(", ", f.NewlyDiverged.Select(Label)));
            List<string> differing = f.AllDiffering();
            Line(s, "sections that differ", f.DifferingByPlayer.Count == 0 ? "unknown (no section hashes came)" : (differing.Count == 0 ? "none of those hashed this turn" : string.Join(", ", differing)));
            foreach (KeyValuePair<int, int> kv in f.StrikeCounts)
            {
                Line(s, "out of sync lately", Label(kv.Key) + ": " + kv.Value.ToString(CultureInfo.InvariantCulture) + (f.Broken.Contains(kv.Key) ? " (not deterministic)" : ""));
            }

            Line(s, "hash cost", HashCostMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms");
            if (!string.IsNullOrEmpty(LocalSavePath))
            {
                Line(s, "local state", Clean(LocalSavePath, 400));
            }

            s.Append("\n[mod set]\n");
            byte[] digest = ModSetDigestBytes ?? Array.Empty<byte>();
            s.Append("digest: ").Append(StateDigest.Hex(StateDigest.Hash(digest))).Append(" (").Append(digest.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes)\n");
            if (digest.Length > 0 && Modding.ModSetDigest.TryRead(digest, out Modding.ModSetDigest parsed, out _))
            {
                foreach (ModSetEntry e in parsed.Entries)
                {
                    s.Append(Clean(e.Id, 128)).Append(' ').Append(Clean(e.Version.ToString(), 64)).Append(' ').Append(e.ContentHex.Length > 16 ? e.ContentHex.Substring(0, 16) : e.ContentHex);
                    if (e.HasCode)
                    {
                        s.Append(" code ").Append(Clean(e.CodeHash, 16));
                    }

                    s.Append('\n');
                }
            }

            s.Append("\n[hashes]\n");
            foreach (KeyValuePair<int, ulong> kv in v.Hashes)
            {
                s.Append(Label(kv.Key)).Append(": ").Append(StateDigest.Hex(kv.Value)).Append(kv.Value == v.Reference ? " reference" : " diverged").Append('\n');
            }

            s.Append("\n[sections]\n");
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (IReadOnlyList<NetSectionHash> l in f.Sections.Values)
            {
                foreach (NetSectionHash h in l)
                {
                    ids.Add(h.Id);
                }
            }

            var differingSet = new HashSet<string>(differing, StringComparer.Ordinal);
            foreach (string id in ids)
            {
                s.Append(Clean(id, SectionHashesMessage.MaxIdBytes)).Append(':');
                foreach (KeyValuePair<int, IReadOnlyList<NetSectionHash>> kv in f.Sections)
                {
                    NetSectionHash? h = kv.Value.Where(x => x.Id == id).Select(x => (NetSectionHash?)x).FirstOrDefault();
                    s.Append(' ').Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('=').Append(h.HasValue ? StateDigest.Hex(h.Value.Hash) : "-");
                }

                if (differingSet.Contains(id))
                {
                    s.Append(" differs");
                }

                s.Append('\n');
            }

            s.Append("\n[commands]");
            if (CommandTurns > 0)
            {
                s.Append(" last ").Append(CommandTurns.ToString(CultureInfo.InvariantCulture)).Append(" turns");
            }

            s.Append('\n');
            foreach (DesyncCommandEntry c in Commands)
            {
                s.Append("tick ").Append(c.Tick.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(IssuerLabel(c.Issuer))
                    .Append(' ').Append(c.TypeName).Append('\n');
            }

            return s.ToString();
        }

        /// <summary>A command's issuer: a player, the rules or the AI.</summary>
        public string IssuerLabel(int issuer)
        {
            if (issuer == Politics.GovernanceActors.Rules)
            {
                return "rules";
            }

            if (issuer == Politics.GovernanceActors.Ai)
            {
                return "ai";
            }

            return issuer >= 0 ? Label(issuer) : "actor " + issuer.ToString(CultureInfo.InvariantCulture);
        }

        static void Line(StringBuilder s, string key, string value) => s.Append(key).Append(": ").Append(value).Append('\n');

        /// <summary>Text cut to <paramref name="max"/> characters with control characters made spaces.</summary>
        public static string Clean(string text, int max)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            var b = new StringBuilder(Math.Min(text.Length, max));
            foreach (char c in text)
            {
                if (b.Length >= max)
                {
                    break;
                }

                b.Append(char.IsControl(c) ? ' ' : c);
            }

            return b.ToString();
        }
    }
}
