using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Net
{
    /// <summary>One community package a game runs, as announced before joining: its id and the versions that do.</summary>
    public sealed class SessionPackage
    {
        public string Id { get; }

        /// <summary>The versions that join: the game's own exactly (<c>=1.2.0</c>), as a range so a later format can loosen it.</summary>
        public VersionRange Range { get; }

        public SessionPackage(string id, VersionRange range)
        {
            Id = id;
            Range = range ?? VersionRange.Any;
        }

        public override string ToString() => Id + " " + Range;
    }

    /// <summary>
    /// What a game runs, told to someone who has not joined yet (#587,
    /// docs/MULTIPLAYER.md "Content before joining"): a hash of the
    /// coordinator's whole mod-set digest (<see cref="ModSetDigest.ToBytes"/>,
    /// so a joiner whose own digest hashes the same knows it matches), and
    /// its community packages (the game's own core.* ones come with the
    /// game) with the versions that join, as many as fit in the bytes
    /// allowed (<see cref="NotListed"/> says how many more). Sent in the
    /// local network's package datagram (<see cref="LanPackages"/>) and in
    /// the answer to a probe (<see cref="SessionInfoMessage"/>).
    /// <para>
    /// Bytes: magic <c>OSPK</c>, a format byte, the 32-byte hash, the number
    /// of community packages (16 bits) and of those listed (8 bits), then each
    /// listed one's id and range as a byte length and UTF-8. Untrusted:
    /// <see cref="TryRead"/> bounds every length and count, checks every id and
    /// range, and never throws; a later format is simply not read.
    /// </para>
    /// </summary>
    public sealed class SessionPackages
    {
        public const byte Format = 1;
        public const int HashBytes = 32;

        /// <summary>The most bytes ever written or read.</summary>
        public const int MaxBytes = 4096;

        public const int MaxListed = 64;
        public const int MaxIdBytes = 128;
        public const int MaxRangeBytes = 64;

        static readonly byte[] Magic = { (byte)'O', (byte)'S', (byte)'P', (byte)'K' };
        static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);
        const int HeaderBytes = 4 + 1 + HashBytes + 2 + 1;

        readonly List<SessionPackage> m_Packages;

        SessionPackages(byte[] digestHash, List<SessionPackage> packages, int total)
        {
            DigestHash = digestHash;
            m_Packages = packages;
            Total = total;
        }

        /// <summary>SHA-256 of the coordinator's digest bytes; all zero when it had none.</summary>
        public byte[] DigestHash { get; }

        /// <summary>The community packages listed, by id.</summary>
        public IReadOnlyList<SessionPackage> Packages => m_Packages;

        /// <summary>Every community package the game runs, listed or not.</summary>
        public int Total { get; }

        /// <summary>Packages the game runs that did not fit in the list.</summary>
        public int NotListed => Total - m_Packages.Count;

        /// <summary>The hash a digest's bytes give (<see cref="DigestHash"/>); all zero for none.</summary>
        public static byte[] HashOf(byte[] digestBytes)
        {
            if (digestBytes == null || digestBytes.Length == 0) return new byte[HashBytes];
            using (SHA256 sha = SHA256.Create())
            {
                return sha.ComputeHash(digestBytes);
            }
        }

        /// <summary>
        /// What a coordinator with this digest (<see cref="ModSetDigest.ToBytes"/>)
        /// announces, listing as many community packages as fit in
        /// <paramref name="maxBytes"/> (at most <see cref="MaxBytes"/>). An
        /// unreadable or empty digest lists nothing.
        /// </summary>
        public static SessionPackages FromDigest(byte[] digestBytes, int maxBytes = MaxBytes)
        {
            maxBytes = Math.Max(HeaderBytes, Math.Min(MaxBytes, maxBytes));
            var listed = new List<SessionPackage>();
            int total = 0;
            if (digestBytes != null && digestBytes.Length > 0 && ModSetDigest.TryRead(digestBytes, out ModSetDigest digest, out _))
            {
                int used = HeaderBytes;
                foreach (ModSetEntry e in digest.Entries)
                {
                    if (e.IsCore) continue;
                    total++;
                    VersionRange range = VersionRange.Parse("=" + e.Version);
                    int need = 2 + Strict.GetByteCount(e.Id) + Strict.GetByteCount(range.Text);
                    if (listed.Count < MaxListed && listed.Count == total - 1 && used + need <= maxBytes && Strict.GetByteCount(e.Id) <= MaxIdBytes && Strict.GetByteCount(range.Text) <= MaxRangeBytes)
                    {
                        listed.Add(new SessionPackage(e.Id, range));
                        used += need;
                    }
                }
            }

            return new SessionPackages(HashOf(digestBytes), listed, Math.Min(total, ushort.MaxValue));
        }

        /// <summary>Whether this machine's own digest bytes are the coordinator's: then nothing is missing or different.</summary>
        public bool Matches(byte[] myDigestBytes) => HashOf(myDigestBytes).SequenceEqual(DigestHash);

        public byte[] ToBytes()
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Magic);
                w.Write(Format);
                w.Write(DigestHash);
                w.Write((ushort)Math.Min(ushort.MaxValue, Total));
                w.Write((byte)m_Packages.Count);
                foreach (SessionPackage p in m_Packages)
                {
                    WriteString(w, p.Id);
                    WriteString(w, p.Range.Text);
                }

                w.Flush();
                return ms.ToArray();
            }
        }

        static void WriteString(BinaryWriter w, string s)
        {
            byte[] b = Strict.GetBytes(s);
            w.Write((byte)b.Length);
            w.Write(b);
        }

        /// <summary>Reads <see cref="ToBytes"/> from <paramref name="length"/> bytes at <paramref name="offset"/>; false (never throws) for anything else.</summary>
        public static bool TryRead(byte[] data, int offset, int length, out SessionPackages packages)
        {
            packages = null;
            if (data == null || offset < 0 || length < HeaderBytes || length > MaxBytes || offset > data.Length - length)
            {
                return false;
            }

            int at = offset, end = offset + length;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[at++] != Magic[i]) return false;
            }

            if (data[at++] != Format) return false;
            var hash = new byte[HashBytes];
            Buffer.BlockCopy(data, at, hash, 0, HashBytes);
            at += HashBytes;
            int total = data[at] | (data[at + 1] << 8);
            at += 2;
            int count = data[at++];
            if (count > MaxListed || count > total) return false;
            var list = new List<SessionPackage>(count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                if (!TryReadString(data, end, ref at, MaxIdBytes, out string id) || !ModManifest.IsValidId(id) || id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal) || !seen.Add(id))
                {
                    return false;
                }

                if (!TryReadString(data, end, ref at, MaxRangeBytes, out string rangeText) || !VersionRange.TryParse(rangeText, out VersionRange range, out _))
                {
                    return false;
                }

                list.Add(new SessionPackage(id, range));
            }

            if (at != end) return false;
            packages = new SessionPackages(hash, list, total);
            return true;
        }

        public static bool TryRead(byte[] data, out SessionPackages packages) => TryRead(data, 0, data?.Length ?? 0, out packages);

        static bool TryReadString(byte[] data, int end, ref int at, int maxBytes, out string s)
        {
            s = null;
            if (at >= end) return false;
            int n = data[at++];
            if (n == 0 || n > maxBytes || at + n > end) return false;
            try
            {
                s = Strict.GetString(data, at, n);
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (s.Any(char.IsControl)) return false;
            at += n;
            return true;
        }

        /// <summary>
        /// What this machine lacks to join, from what is installed (every
        /// version, <paramref name="installed"/>) and what it would join with
        /// (<paramref name="enabled"/>, its community packages switched on).
        /// <paramref name="canGet"/>: whether a version in a range can be got
        /// from a repository or git source (null: never).
        /// </summary>
        public SessionPackageCheck Check(IEnumerable<(string Id, SemVersion Version)> installed, IEnumerable<string> enabled, Func<string, VersionRange, bool> canGet = null)
        {
            var byId = new Dictionary<string, List<SemVersion>>(StringComparer.Ordinal);
            foreach ((string id, SemVersion v) in installed ?? Enumerable.Empty<(string, SemVersion)>())
            {
                if (id == null) continue;
                if (!byId.TryGetValue(id, out List<SemVersion> list)) byId[id] = list = new List<SemVersion>();
                list.Add(v);
            }

            var on = new HashSet<string>(enabled ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var result = new SessionPackageCheck { NotListed = NotListed };
            foreach (SessionPackage p in m_Packages)
            {
                SessionPackageState state;
                if (!byId.TryGetValue(p.Id, out List<SemVersion> versions)) state = SessionPackageState.Missing;
                else if (!versions.Any(p.Range.Matches)) state = SessionPackageState.OtherVersion;
                else if (!on.Contains(p.Id)) state = SessionPackageState.Off;
                else state = SessionPackageState.Ready;
                bool get = (state == SessionPackageState.Missing || state == SessionPackageState.OtherVersion) && canGet != null && canGet(p.Id, p.Range);
                result.Packages.Add(new SessionPackageNeed(p, state, get));
            }

            // What this machine would bring that the game does not run (only known when the list is whole).
            if (NotListed == 0)
            {
                var theirs = new HashSet<string>(m_Packages.Select(p => p.Id), StringComparer.Ordinal);
                result.Extra.AddRange(on.Where(id => !id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal) && !theirs.Contains(id)).OrderBy(id => id, StringComparer.Ordinal));
            }

            return result;
        }
    }

    /// <summary>Where this machine stands with one of a game's packages (<see cref="SessionPackages.Check"/>).</summary>
    public enum SessionPackageState : byte
    {
        /// <summary>Installed at a version that joins, and switched on.</summary>
        Ready,

        /// <summary>Installed at a version that joins, but switched off.</summary>
        Off,

        /// <summary>Installed, but at no version that joins.</summary>
        OtherVersion,

        /// <summary>Not installed.</summary>
        Missing,
    }

    public sealed class SessionPackageNeed
    {
        public SessionPackage Package { get; }
        public SessionPackageState State { get; }

        /// <summary>A version that joins can be got from a repository or git source this machine knows.</summary>
        public bool CanGet { get; }

        public SessionPackageNeed(SessionPackage package, SessionPackageState state, bool canGet)
        {
            Package = package;
            State = state;
            CanGet = canGet;
        }
    }

    /// <summary>The outcome of <see cref="SessionPackages.Check"/>.</summary>
    public sealed class SessionPackageCheck
    {
        /// <summary>Each listed package of the game, in the game's order (by id).</summary>
        public List<SessionPackageNeed> Packages { get; } = new List<SessionPackageNeed>();

        /// <summary>Community packages switched on here that the game does not run (empty when the game's list was cut short).</summary>
        public List<string> Extra { get; } = new List<string>();

        /// <summary>The game's packages that did not fit in the announcement: not checked here (the join's own check still is).</summary>
        public int NotListed { get; internal set; }

        /// <summary>Packages to install or update before joining.</summary>
        public IEnumerable<SessionPackageNeed> Lacking => Packages.Where(p => p.State == SessionPackageState.Missing || p.State == SessionPackageState.OtherVersion);

        /// <summary>Nothing known stands in the way (the join's handshake still compares the files).</summary>
        public bool LooksReady => Packages.All(p => p.State == SessionPackageState.Ready) && Extra.Count == 0;
    }

    /// <summary>
    /// Asks a game at an address what it is and runs, before joining (#587):
    /// dials, sends <see cref="NetMessageKind.Probe"/>, and waits for the
    /// <see cref="SessionInfoMessage"/> at most <see cref="TimeoutMs"/>. An
    /// older game answers nothing (it closes the connection): then
    /// <see cref="Answered"/> stays false and joining goes on as before. Call
    /// <see cref="Poll"/> each frame until <see cref="Done"/>. Never throws on
    /// what comes back: a malformed answer counts as none.
    /// </summary>
    public sealed class SessionProbe : IDisposable
    {
        public const int TimeoutMs = 4000;
        const int MaxMessages = 8;

        readonly INetConnection m_Connection;
        readonly long m_StartMs;

        public SessionProbe(INetDialer dialer, string address, long nowMs)
        {
            m_StartMs = nowMs;
            m_Connection = dialer.Dial(address);
            m_Connection.Send(NetCodec.Encode(new SignalMessage(NetMessageKind.Probe)));
        }

        public bool Done { get; private set; }

        /// <summary>The game answered.</summary>
        public bool Answered => Info != null;

        public SessionInfoMessage Info { get; private set; }

        /// <summary>The packages it told, or null (none told, or unreadable).</summary>
        public SessionPackages Packages { get; private set; }

        /// <summary>Reads what came; true once done (answered, refused, closed or timed out).</summary>
        public bool Poll(long nowMs)
        {
            if (Done) return true;
            for (int i = 0; i < MaxMessages && m_Connection.TryReceive(out byte[] payload); i++)
            {
                if (payload == null || payload.Length == 0) continue; // a keepalive
                if (NetCodec.TryDecode(payload, out NetMessage m, out _) && m is SessionInfoMessage info)
                {
                    Info = info;
                    Packages = info.Packages.Length > 0 && SessionPackages.TryRead(info.Packages, out SessionPackages p) ? p : null;
                }

                Finish();
                return true;
            }

            if (m_Connection.State == NetConnectionState.Closed || nowMs - m_StartMs > TimeoutMs)
            {
                Finish();
            }

            return Done;
        }

        void Finish()
        {
            Done = true;
            m_Connection.Close();
        }

        public void Dispose()
        {
            if (!Done) Finish();
        }
    }

    /// <summary>
    /// The local network's package datagram (#587): magic <c>OSLP</c>, a
    /// format byte, the game's TCP port, then <see cref="SessionPackages"/>.
    /// Sent beside each <see cref="LanAnnouncement"/>, whose own format stays
    /// as it was, so an older game ignores this one (another magic) and an
    /// older host simply never sends it. At most <see cref="MaxBytes"/>.
    /// </summary>
    public static class LanPackages
    {
        public const int MaxBytes = 1200;
        const byte Format = 1;
        static readonly byte[] Magic = { (byte)'O', (byte)'S', (byte)'L', (byte)'P' };

        /// <summary>The datagram for a game on <paramref name="port"/>.</summary>
        public static byte[] ToBytes(int port, SessionPackages packages)
        {
            byte[] body = packages.ToBytes();
            if (body.Length + 7 > MaxBytes) throw new ArgumentException("the package list is too long for a datagram; build it with SessionPackages.FromDigest(bytes, LanPackages.MaxBody)", nameof(packages));
            var b = new byte[7 + body.Length];
            Buffer.BlockCopy(Magic, 0, b, 0, 4);
            b[4] = Format;
            int p = Math.Max(1, Math.Min(65535, port));
            b[5] = (byte)p;
            b[6] = (byte)(p >> 8);
            Buffer.BlockCopy(body, 0, b, 7, body.Length);
            return b;
        }

        /// <summary>The most bytes of <see cref="SessionPackages"/> that fit in the datagram.</summary>
        public const int MaxBody = MaxBytes - 7;

        /// <summary>Reads a package datagram; false (never throws) for anything else.</summary>
        public static bool TryRead(byte[] data, int length, out int port, out SessionPackages packages)
        {
            port = 0;
            packages = null;
            if (data == null || length < 7 || length > MaxBytes || length > data.Length) return false;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i]) return false;
            }

            if (data[4] != Format) return false;
            port = data[5] | (data[6] << 8);
            if (port == 0) return false;
            return SessionPackages.TryRead(data, 7, length - 7, out packages);
        }
    }
}
