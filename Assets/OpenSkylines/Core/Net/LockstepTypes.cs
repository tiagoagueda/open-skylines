using System;
using System.Collections.Generic;
using System.Text;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Net
{
    public enum TurnEntryKind : byte
    {
        /// <summary>A game command: <see cref="TurnEntry.Bytes"/> as the command codec wrote it, issued by <see cref="TurnEntry.Player"/>.</summary>
        Command,

        /// <summary>A player joined for the first time; their commands count from this tick on.</summary>
        PlayerJoined,

        /// <summary>A player who had dropped is back: end the AI cover.</summary>
        PlayerReturned,

        /// <summary>A player dropped (timed out, left, too slow): cover them with AI from this tick.</summary>
        PlayerDropped,
    }

    /// <summary>
    /// One thing to apply at a tick, the same on every machine. Membership
    /// changes come first, by player number; then commands, by player number
    /// and each player's own order (mesh) or in the server's order (star).
    /// </summary>
    public readonly struct TurnEntry
    {
        public readonly TurnEntryKind Kind;

        /// <summary>The issuer of a command (always the player who sent it; a dedicated server's own commands carry its actor), or the player a membership change is about.</summary>
        public readonly int Player;

        /// <summary>The command's bytes; null for membership changes.</summary>
        public readonly byte[] Bytes;

        public TurnEntry(TurnEntryKind kind, int player, byte[] bytes)
        {
            Kind = kind;
            Player = player;
            Bytes = bytes;
        }

        public override string ToString() => Kind == TurnEntryKind.Command ? $"{Player}:{Convert.ToBase64String(Bytes)}" : $"{Kind}({Player})";
    }

    public enum SessionPhase : byte
    {
        /// <summary>Dialled, waiting for Welcome.</summary>
        Joining,

        /// <summary>Mesh: welcomed, connecting to the other peers.</summary>
        Linking,
        AwaitingSnapshot,

        /// <summary>The save arrived: the game must take it (<see cref="LockstepSession.TryTakeSnapshot"/>) and load it.</summary>
        Loading,

        /// <summary>Running turns to reach the others; not yet a player of the session.</summary>
        CatchingUp,

        /// <summary>Playing (or serving).</summary>
        Active,
        Ended,
    }

    public enum SessionEndReason : byte
    {
        Left,
        Refused,

        /// <summary>The others dropped this machine (it went silent, too slow, or was on the losing side of a split).</summary>
        Dropped,
        ConnectionFailed,

        /// <summary>Star: the server went away.</summary>
        ServerLost,
        ProtocolError,

        /// <summary>This machine ran a turn with a player the others then dropped before that turn: it can no longer agree with them.</summary>
        Diverged,
    }

    /// <summary>Who this machine is to the others: shown name, game version, mod set.</summary>
    public sealed class LocalIdentity
    {
        public string PlayerName = "Player";
        public string GameVersion = "";

        /// <summary>The installed mod set's digest (Core/Modding). Opaque here.</summary>
        public byte[] ModSetDigest = Array.Empty<byte>();

        /// <summary>
        /// Compares a joiner's digest (second) with ours (first): null when they
        /// may play together, else a reason to show. Null check: the bytes must
        /// be equal.
        /// </summary>
        public Func<byte[], byte[], string> CheckModSet;
    }

    /// <summary>What the UI shows about one player.</summary>
    public readonly struct NetPeerInfo
    {
        public readonly int Player;
        public readonly string Name;

        /// <summary>A player of the session now (their input counts).</summary>
        public readonly bool Member;

        /// <summary>This machine hears from them (always true for itself).</summary>
        public readonly bool Connected;
        public readonly int RoundTripMs;

        public NetPeerInfo(int player, string name, bool member, bool connected, int roundTripMs)
        {
            Player = player;
            Name = name;
            Member = member;
            Connected = connected;
            RoundTripMs = roundTripMs;
        }
    }

    /// <summary>
    /// Everyone's state hashes by turn. A hash that differs from this
    /// machine's own for the same turn is a desync.
    /// </summary>
    public sealed class HashLedger
    {
        /// <summary>How far behind this machine's next turn a peer's hash may be and still count (#497).</summary>
        public const int KeepTurns = 2000;

        /// <summary>
        /// Whether a peer's hash (or section hashes) for <paramref name="turn"/>
        /// may be taken while this machine runs <paramref name="nextTurn"/>
        /// next: from <see cref="KeepTurns"/> behind to
        /// <paramref name="turnsAhead"/> ahead. A hash for a far turn would
        /// otherwise push the real ones out of the ledger and the desync
        /// tracker (#497).
        /// </summary>
        public static bool InWindow(long turn, long nextTurn, int turnsAhead) =>
            turn >= 0 && turn >= nextTurn - KeepTurns && turn <= nextTurn + turnsAhead;
        readonly SortedDictionary<long, Dictionary<int, ulong>> m_ByTurn = new SortedDictionary<long, Dictionary<int, ulong>>();
        readonly Dictionary<long, ulong> m_Own = new Dictionary<long, ulong>();
        long m_Latest = long.MinValue;

        /// <summary>A desync: (player, turn, their hash, our hash).</summary>
        public event Action<int, long, ulong, ulong> Mismatch;

        public void RecordOwn(long turn, ulong hash)
        {
            m_Own[turn] = hash;
            Touch(turn);
            if (m_ByTurn.TryGetValue(turn, out Dictionary<int, ulong> others))
            {
                foreach (KeyValuePair<int, ulong> kv in others)
                {
                    if (kv.Value != hash)
                    {
                        Mismatch?.Invoke(kv.Key, turn, kv.Value, hash);
                    }
                }
            }
        }

        public void Record(int player, long turn, ulong hash)
        {
            if (turn < m_Latest - KeepTurns)
            {
                return;
            }

            if (!m_ByTurn.TryGetValue(turn, out Dictionary<int, ulong> d))
            {
                d = new Dictionary<int, ulong>();
                m_ByTurn[turn] = d;
            }

            if (d.Count >= NetLimits.MaxPlayers + 2 && !d.ContainsKey(player))
            {
                return;
            }

            d[player] = hash;
            Touch(turn);
            if (m_Own.TryGetValue(turn, out ulong own) && own != hash)
            {
                Mismatch?.Invoke(player, turn, hash, own);
            }
        }

        void Touch(long turn)
        {
            if (turn <= m_Latest)
            {
                return;
            }

            m_Latest = turn;
            while (m_ByTurn.Count > 0)
            {
                long first = FirstKey();
                if (first >= m_Latest - KeepTurns)
                {
                    break;
                }

                m_ByTurn.Remove(first);
                m_Own.Remove(first);
            }

            if (m_Own.Count > KeepTurns * 2)
            {
                m_Own.Clear();
            }
        }

        long FirstKey()
        {
            foreach (long k in m_ByTurn.Keys)
            {
                return k;
            }

            return long.MaxValue;
        }
    }

    /// <summary>
    /// A token bucket of bytes for what one peer may make this machine pass
    /// on (#498: a star server relays clients' lobby bytes): holds up to
    /// <see cref="Capacity"/>, refills <see cref="PerSecond"/>; every message
    /// costs at least <see cref="MinCost"/>, so floods of tiny ones count too.
    /// </summary>
    public sealed class NetRateBudget
    {
        public readonly long Capacity;
        public readonly long PerSecond;
        public const int MinCost = 64;

        long m_Tokens;
        long m_LastMs = long.MinValue;

        public NetRateBudget(long capacity, long perSecond)
        {
            Capacity = Math.Max(MinCost, capacity);
            PerSecond = Math.Max(0, perSecond);
            m_Tokens = Capacity;
        }

        /// <summary>Takes the cost of a message of <paramref name="bytes"/> at <paramref name="nowMs"/>: false (nothing taken) when over budget.</summary>
        public bool TryTake(long nowMs, int bytes)
        {
            if (m_LastMs != long.MinValue && nowMs > m_LastMs)
            {
                long add = (nowMs - m_LastMs) * PerSecond / 1000;
                m_Tokens = Math.Min(Capacity, m_Tokens + add);
            }

            if (m_LastMs == long.MinValue || nowMs > m_LastMs)
            {
                m_LastMs = nowMs;
            }

            long cost = Math.Max(MinCost, (long)bytes);
            if (cost > m_Tokens)
            {
                return false;
            }

            m_Tokens -= cost;
            return true;
        }
    }

    static class NetNames
    {
        public const int MaxChars = 32;

        /// <summary>A shown name from the network: no control characters, trimmed, at most 32 characters.</summary>
        public static string Clean(string name, int player)
        {
            var b = new StringBuilder();
            foreach (char c in name ?? "")
            {
                if (!char.IsControl(c) && b.Length < MaxChars)
                {
                    b.Append(c);
                }
            }

            string s = b.ToString().Trim();
            return s.Length > 0 ? s : PlayerNames.Of(player);
        }
    }
}
