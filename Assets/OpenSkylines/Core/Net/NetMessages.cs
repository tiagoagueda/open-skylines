using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Net
{
    /// <summary>The first byte of every message. Values are part of the protocol: add new ones at the end and bump <see cref="NetCodec.ProtocolVersion"/>.</summary>
    public enum NetMessageKind : byte
    {
        None = 0,
        Hello = 1,
        Welcome = 2,
        Refused = 3,
        Redirect = 4,
        PeerHello = 5,
        Admitted = 6,
        Linked = 7,
        Lobby = 8,
        SnapshotBegin = 9,
        SnapshotChunk = 10,
        SnapshotEnd = 11,
        Ready = 12,
        Input = 13,
        ClientCommands = 14,
        Turn = 15,
        Ack = 16,
        Hash = 17,
        Ping = 18,
        Pong = 19,
        Leave = 20,
        DropQuery = 21,
        DropReport = 22,
        Drop = 23,

        /// <summary>A machine's per-save-section hashes for a hash turn, sent after a desync so the report names the sections that differ (#372).</summary>
        SectionHashes = 24,

        /// <summary>Before joining (#587): "what game is this?", on a fresh connection instead of Hello. An older game closes the connection.</summary>
        Probe = 25,

        /// <summary>The answer to a Probe, then the connection closes: the game's version, kind, players and packages (<see cref="SessionInfoMessage"/>).</summary>
        SessionInfo = 26,
    }

    /// <summary>Which kind of game a session is: chosen when the game is created, sent at Welcome, followed by every joiner.</summary>
    public enum SessionKind : byte
    {
        /// <summary>Serverless (the default): every peer connects to every other; symmetric lockstep.</summary>
        Mesh = 0,

        /// <summary>A server orders everyone's commands into turns and relays them; clients connect only to it.</summary>
        Star = 1,
    }

    public enum NetRefusal : byte
    {
        ProtocolMismatch,
        GameVersionMismatch,
        ModSetMismatch,
        Full,
        BadRejoin,

        /// <summary>The session is busy (that player is still being dropped, or the coordinator is changing): try again shortly.</summary>
        Busy,

        /// <summary>A mesh peer must listen, so others can connect to it.</summary>
        NoListener,
        NotAccepting,
    }

    public enum NetLeaveReason : byte
    {
        Left,
        Dropped,
        ProtocolError,
        SessionEnded,
        Diverged,
    }

    /// <summary>A change of who plays, carried in the turn stream so every machine sees it at the same tick.</summary>
    public enum NetControlKind : byte
    {
        Joined,
        Returned,
        Dropped,
    }

    public readonly struct NetCommand
    {
        public readonly int Issuer;
        public readonly byte[] Bytes;

        public NetCommand(int issuer, byte[] bytes)
        {
            Issuer = issuer;
            Bytes = bytes;
        }
    }

    public readonly struct NetControl
    {
        public readonly NetControlKind Kind;
        public readonly int Player;

        public NetControl(NetControlKind kind, int player)
        {
            Kind = kind;
            Player = player;
        }
    }

    /// <summary>The session settings, set by whoever created the game and given to every joiner at Welcome.</summary>
    public sealed class SessionSettings
    {
        public const int DefaultTicksPerTurn = 3;
        public const int DefaultInputDelayTurns = 2;

        public SessionKind Kind = SessionKind.Mesh;

        /// <summary>Ticks in one turn: 3 ticks = 100 ms at 1x.</summary>
        public int TicksPerTurn = DefaultTicksPerTurn;

        /// <summary>A command queued during turn T runs in turn T + delay (or the one after): 2 turns = 200 to 300 ms.</summary>
        public int InputDelayTurns = DefaultInputDelayTurns;

        /// <summary>Players at most, the server's own included when it plays. A mesh suits up to about 8.</summary>
        public int MaxPlayers = 8;

        public int HeartbeatMs = 1000;

        /// <summary>Silence after which a peer is taken for gone.</summary>
        public int TimeoutMs = 10_000;

        /// <summary>The tick turn 0 starts at.</summary>
        public ulong BaseTick;

        /// <summary>Every how many turns each peer reports its state hash.</summary>
        public int HashEveryTurns = 10;

        /// <summary>The game's own settings (rules, roles): opaque here.</summary>
        public byte[] GameSettings = Array.Empty<byte>();

        internal void Write(NetWriter w)
        {
            w.U8((byte)Kind);
            w.U8((byte)TicksPerTurn);
            w.U8((byte)InputDelayTurns);
            w.U8((byte)MaxPlayers);
            w.I32(HeartbeatMs);
            w.I32(TimeoutMs);
            w.U64(BaseTick);
            w.U16((ushort)HashEveryTurns);
            w.Bytes(GameSettings, NetLimits.MaxGameSettingsBytes);
        }

        internal static SessionSettings Read(NetReader r)
        {
            var s = new SessionSettings
            {
                Kind = (SessionKind)r.Enum(2),
                TicksPerTurn = r.U8(),
                InputDelayTurns = r.U8(),
                MaxPlayers = r.U8(),
                HeartbeatMs = r.I32(),
                TimeoutMs = r.I32(),
                BaseTick = r.U64(),
                HashEveryTurns = r.U16(),
                GameSettings = r.Bytes(NetLimits.MaxGameSettingsBytes),
            };
            string bad = s.Problem();
            if (bad != null)
            {
                throw new NetProtocolException(bad);
            }

            return s;
        }

        /// <summary>What is out of range, or null.</summary>
        public string Problem()
        {
            if (TicksPerTurn < 1 || TicksPerTurn > 30) return "ticks per turn out of range";
            if (InputDelayTurns < 1 || InputDelayTurns > 20) return "input delay out of range";
            if (MaxPlayers < 1 || MaxPlayers > NetLimits.MaxPlayers) return "player count out of range";
            if (HeartbeatMs < 50 || HeartbeatMs > 60_000) return "heartbeat out of range";
            if (TimeoutMs < HeartbeatMs || TimeoutMs > 600_000) return "timeout out of range";
            if (HashEveryTurns < 1) return "hash interval out of range";
            return null;
        }

        public SessionSettings Clone()
        {
            var c = (SessionSettings)MemberwiseClone();
            c.GameSettings = (byte[])(GameSettings ?? Array.Empty<byte>()).Clone();
            return c;
        }
    }

    public sealed class NetPeerEntry
    {
        public int Player;
        public string Name;

        /// <summary>"host:port" to dial it; empty for the peer that sent the list (dial what you dialled).</summary>
        public string Address;

        /// <summary>Its rejoin token, so that whoever is coordinator later can let it back in. Peers of a session trust each other.</summary>
        public byte[] Token = Array.Empty<byte>();

        /// <summary>Mesh: a peer of the game now, which the joiner must connect to (false for players who dropped).</summary>
        public bool Dial;
    }

    /// <summary>One line of the mesh membership table: player P's input is needed for turns From ≤ T &lt; Until.</summary>
    public sealed class NetMemberEntry
    {
        public int Player;
        public long From;
        public long Until;

        /// <summary>The span From..Until is a return (the player had played before), not a first join.</summary>
        public bool Returning;
        public string Name;
    }

    public abstract class NetMessage
    {
        public abstract NetMessageKind Kind { get; }

        internal abstract void Write(NetWriter w);
    }

    public sealed class HelloMessage : NetMessage
    {
        public const uint Magic = 0x594B534F; // "OSKY"
        public override NetMessageKind Kind => NetMessageKind.Hello;
        public int ProtocolVersion = NetCodec.ProtocolVersion;
        public string GameVersion = "";
        public string PlayerName = "";

        /// <summary>The joiner's mod set, as Core/Modding digests it; compared by the session's check.</summary>
        public byte[] ModSetDigest = Array.Empty<byte>();

        /// <summary>The port this peer listens on (0: none; a mesh needs one).</summary>
        public int ListenPort;

        /// <summary>A player number to take back after a drop, or -1.</summary>
        public int ReturningPlayer = -1;
        public byte[] Token = Array.Empty<byte>();

        internal override void Write(NetWriter w)
        {
            w.U32(Magic);
            w.U16((ushort)ProtocolVersion);
            w.String(GameVersion, NetLimits.MaxVersionBytes);
            w.String(PlayerName, NetLimits.MaxNameBytes);
            w.Bytes(ModSetDigest, NetLimits.MaxDigestBytes);
            w.I32(ListenPort);
            w.I32(ReturningPlayer);
            w.Bytes(Token, NetLimits.MaxTokenBytes);
        }

        internal static HelloMessage Read(NetReader r)
        {
            if (r.U32() != Magic)
            {
                throw new NetProtocolException("not an Open Skylines peer");
            }

            var m = new HelloMessage { ProtocolVersion = r.U16() };
            if (m.ProtocolVersion != NetCodec.ProtocolVersion)
            {
                // Read no further: a different version may lay the rest out differently.
                m.Mismatched = true;
                return m;
            }

            m.GameVersion = r.String(NetLimits.MaxVersionBytes);
            m.PlayerName = r.String(NetLimits.MaxNameBytes);
            m.ModSetDigest = r.Bytes(NetLimits.MaxDigestBytes);
            m.ListenPort = r.I32();
            m.ReturningPlayer = r.I32();
            m.Token = r.Bytes(NetLimits.MaxTokenBytes);
            if (m.ListenPort < 0 || m.ListenPort > 65535)
            {
                throw new NetProtocolException("bad port");
            }

            r.End();
            return m;
        }

        /// <summary>Another protocol version: nothing after it was read.</summary>
        public bool Mismatched { get; private set; }
    }

    public sealed class WelcomeMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Welcome;
        public int Player;
        public byte[] Token = Array.Empty<byte>();
        public SessionSettings Settings = new SessionSettings();
        public int Coordinator;
        public List<NetPeerEntry> Peers = new List<NetPeerEntry>();

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.Bytes(Token, NetLimits.MaxTokenBytes);
            Settings.Write(w);
            w.I32(Coordinator);
            w.Count(Peers.Count, NetLimits.MaxPlayers);
            foreach (NetPeerEntry p in Peers)
            {
                w.I32(p.Player);
                w.String(p.Name, NetLimits.MaxNameBytes);
                w.String(p.Address, NetLimits.MaxAddressBytes);
                w.Bytes(p.Token, NetLimits.MaxTokenBytes);
                w.Bool(p.Dial);
            }
        }

        internal static WelcomeMessage Read(NetReader r)
        {
            var m = new WelcomeMessage
            {
                Player = NetCodec.ReadPlayer(r),
                Token = r.Bytes(NetLimits.MaxTokenBytes),
                Settings = SessionSettings.Read(r),
                Coordinator = r.I32(),
            };
            int n = r.Count(NetLimits.MaxPlayers);
            for (int i = 0; i < n; i++)
            {
                m.Peers.Add(new NetPeerEntry { Player = NetCodec.ReadPlayer(r), Name = r.String(NetLimits.MaxNameBytes), Address = r.String(NetLimits.MaxAddressBytes), Token = r.Bytes(NetLimits.MaxTokenBytes), Dial = r.Bool() });
            }

            return m;
        }
    }

    public sealed class RefusedMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Refused;
        public NetRefusal Reason;
        public string Text = "";

        internal override void Write(NetWriter w)
        {
            w.U8((byte)Reason);
            w.String(Text, NetLimits.MaxTextBytes);
        }

        internal static RefusedMessage Read(NetReader r) => new RefusedMessage { Reason = (NetRefusal)r.Enum(8), Text = r.String(NetLimits.MaxTextBytes) };
    }

    public sealed class RedirectMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Redirect;
        public string Address = "";

        internal override void Write(NetWriter w) => w.String(Address, NetLimits.MaxAddressBytes);

        internal static RedirectMessage Read(NetReader r) => new RedirectMessage { Address = r.String(NetLimits.MaxAddressBytes) };
    }

    /// <summary>A mesh peer opening its link to another peer, after the coordinator admitted it.</summary>
    public sealed class PeerHelloMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.PeerHello;
        public int Player;
        public byte[] Token = Array.Empty<byte>();
        public int ListenPort;

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.Bytes(Token, NetLimits.MaxTokenBytes);
            w.I32(ListenPort);
        }

        internal static PeerHelloMessage Read(NetReader r) => new PeerHelloMessage { Player = NetCodec.ReadPlayer(r), Token = r.Bytes(NetLimits.MaxTokenBytes), ListenPort = r.I32() };
    }

    /// <summary>The coordinator telling every mesh peer that a joiner was admitted, with the token it will show.</summary>
    public sealed class AdmittedMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Admitted;
        public int Player;
        public string Name = "";
        public string Address = "";
        public byte[] Token = Array.Empty<byte>();

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.String(Name, NetLimits.MaxNameBytes);
            w.String(Address, NetLimits.MaxAddressBytes);
            w.Bytes(Token, NetLimits.MaxTokenBytes);
        }

        internal static AdmittedMessage Read(NetReader r) => new AdmittedMessage
        {
            Player = NetCodec.ReadPlayer(r),
            Name = r.String(NetLimits.MaxNameBytes),
            Address = r.String(NetLimits.MaxAddressBytes),
            Token = r.Bytes(NetLimits.MaxTokenBytes),
        };
    }

    /// <summary>A message with no body (Linked, Ready).</summary>
    public sealed class SignalMessage : NetMessage
    {
        readonly NetMessageKind m_Kind;

        public SignalMessage(NetMessageKind kind)
        {
            m_Kind = kind;
        }

        public override NetMessageKind Kind => m_Kind;

        internal override void Write(NetWriter w)
        {
        }
    }

    public sealed class LobbyMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Lobby;
        public int Player;

        /// <summary>The lobby's own state: opaque here.</summary>
        public byte[] Data = Array.Empty<byte>();

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.Bytes(Data, NetLimits.MaxLobbyBytes);
        }

        internal static LobbyMessage Read(NetReader r) => new LobbyMessage { Player = r.I32(), Data = r.Bytes(NetLimits.MaxLobbyBytes) };
    }

    public sealed class SnapshotBeginMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.SnapshotBegin;

        /// <summary>The tick the save was taken before: the joiner runs this tick next.</summary>
        public ulong Tick;

        /// <summary>The first turn whose commands the save does not hold.</summary>
        public long FirstTurn;
        public int TotalBytes;
        public List<NetMemberEntry> Members = new List<NetMemberEntry>();

        internal override void Write(NetWriter w)
        {
            w.U64(Tick);
            w.I64(FirstTurn);
            w.I32(TotalBytes);
            w.Count(Members.Count, NetLimits.MaxPlayers);
            foreach (NetMemberEntry m in Members)
            {
                w.I32(m.Player);
                w.I64(m.From);
                w.I64(m.Until);
                w.Bool(m.Returning);
                w.String(m.Name, NetLimits.MaxNameBytes);
            }
        }

        internal static SnapshotBeginMessage Read(NetReader r)
        {
            var m = new SnapshotBeginMessage { Tick = r.U64(), FirstTurn = r.I64(), TotalBytes = r.I32() };
            if (m.TotalBytes < 0 || m.TotalBytes > NetLimits.MaxSnapshotBytes || m.FirstTurn < 0)
            {
                throw new NetProtocolException("snapshot out of bounds");
            }

            int n = r.Count(NetLimits.MaxPlayers);
            for (int i = 0; i < n; i++)
            {
                m.Members.Add(new NetMemberEntry { Player = NetCodec.ReadPlayer(r), From = r.I64(), Until = r.I64(), Returning = r.Bool(), Name = r.String(NetLimits.MaxNameBytes) });
            }

            return m;
        }
    }

    public sealed class SnapshotChunkMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.SnapshotChunk;
        public byte[] Data = Array.Empty<byte>();

        internal override void Write(NetWriter w) => w.Bytes(Data, NetLimits.MaxSnapshotChunkBytes);

        internal static SnapshotChunkMessage Read(NetReader r) => new SnapshotChunkMessage { Data = r.Bytes(NetLimits.MaxSnapshotChunkBytes) };
    }

    public sealed class SnapshotEndMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.SnapshotEnd;
        public ulong Checksum;

        internal override void Write(NetWriter w) => w.U64(Checksum);

        internal static SnapshotEndMessage Read(NetReader r) => new SnapshotEndMessage { Checksum = r.U64() };
    }

    /// <summary>Mesh: one player's input for one turn (possibly empty), sent to every peer, or relayed by one.</summary>
    public sealed class InputMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Input;
        public int Player;
        public long Turn;
        public List<NetCommand> Commands = new List<NetCommand>();

        /// <summary>Joins the coordinator scheduled: the player's input is needed from the next turn on.</summary>
        public List<NetControl> Controls = new List<NetControl>();

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.I64(Turn);
            NetCodec.WriteControls(w, Controls);
            NetCodec.WriteCommands(w, Commands);
        }

        internal static InputMessage Read(NetReader r)
        {
            var m = new InputMessage { Player = NetCodec.ReadPlayer(r), Turn = NetCodec.ReadTurn(r) };
            NetCodec.ReadControls(r, m.Controls);
            NetCodec.ReadCommands(r, m.Commands);
            return m;
        }
    }

    /// <summary>Star: a client's commands for the server to put into a turn. The issuer is always the sender.</summary>
    public sealed class ClientCommandsMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.ClientCommands;
        public List<NetCommand> Commands = new List<NetCommand>();

        internal override void Write(NetWriter w) => NetCodec.WriteCommands(w, Commands);

        internal static ClientCommandsMessage Read(NetReader r)
        {
            var m = new ClientCommandsMessage();
            NetCodec.ReadCommands(r, m.Commands);
            return m;
        }
    }

    /// <summary>Star: one turn as the server ordered it.</summary>
    public sealed class TurnMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Turn;
        public long Turn;
        public List<NetControl> Controls = new List<NetControl>();
        public List<NetCommand> Commands = new List<NetCommand>();

        internal override void Write(NetWriter w)
        {
            w.I64(Turn);
            NetCodec.WriteControls(w, Controls);
            NetCodec.WriteCommands(w, Commands);
        }

        internal static TurnMessage Read(NetReader r)
        {
            var m = new TurnMessage { Turn = NetCodec.ReadTurn(r) };
            NetCodec.ReadControls(r, m.Controls);
            NetCodec.ReadCommands(r, m.Commands);
            return m;
        }
    }

    /// <summary>A turn number: Ack (star: turns run), Drop (mesh: the first turn without that player).</summary>
    public sealed class TurnNumberMessage : NetMessage
    {
        readonly NetMessageKind m_Kind;

        public TurnNumberMessage(NetMessageKind kind)
        {
            m_Kind = kind;
        }

        public override NetMessageKind Kind => m_Kind;
        public int Player;
        public long Turn;

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.I64(Turn);
        }

        internal static TurnNumberMessage Read(NetMessageKind kind, NetReader r) => new TurnNumberMessage(kind) { Player = r.I32(), Turn = NetCodec.ReadTurn(r) };
    }

    public sealed class HashMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Hash;
        public int Player;
        public long Turn;
        public ulong Hash;

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.I64(Turn);
            w.U64(Hash);
        }

        internal static HashMessage Read(NetReader r) => new HashMessage { Player = r.I32(), Turn = NetCodec.ReadTurn(r), Hash = r.U64() };
    }

    /// <summary>One save section's hash (#372): its id (opaque here) and the hash of its bytes.</summary>
    public readonly struct NetSectionHash
    {
        public readonly string Id;
        public readonly ulong Hash;

        public NetSectionHash(string id, ulong hash)
        {
            Id = id ?? "";
            Hash = hash;
        }

        public override string ToString() => Id + " " + Hash.ToString("x16");
    }

    /// <summary>
    /// A machine's per-save-section hashes for one hash turn, sent to
    /// everyone after a desync (a star server passes clients' on), so every
    /// machine can name the sections that differ. Bounded: 512 sections, ids
    /// of 96 bytes; peers never name anything but these opaque ids.
    /// </summary>
    public sealed class SectionHashesMessage : NetMessage
    {
        public const int MaxSections = 512;
        public const int MaxIdBytes = 96;

        public override NetMessageKind Kind => NetMessageKind.SectionHashes;
        public int Player;
        public long Turn;
        public readonly List<NetSectionHash> Sections = new List<NetSectionHash>();

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.I64(Turn);
            w.Count(Sections.Count, MaxSections);
            foreach (NetSectionHash s in Sections)
            {
                w.String(s.Id, MaxIdBytes);
                w.U64(s.Hash);
            }
        }

        internal static SectionHashesMessage Read(NetReader r)
        {
            var m = new SectionHashesMessage { Player = r.I32(), Turn = NetCodec.ReadTurn(r) };
            int n = r.Count(MaxSections);
            for (int i = 0; i < n; i++)
            {
                m.Sections.Add(new NetSectionHash(r.String(MaxIdBytes), r.U64()));
            }

            return m;
        }
    }

    public sealed class PingMessage : NetMessage
    {
        readonly NetMessageKind m_Kind;

        public PingMessage(NetMessageKind kind)
        {
            m_Kind = kind;
        }

        public override NetMessageKind Kind => m_Kind;
        public uint Sequence;
        public long TimeMs;

        internal override void Write(NetWriter w)
        {
            w.U32(Sequence);
            w.I64(TimeMs);
        }

        internal static PingMessage Read(NetMessageKind kind, NetReader r) => new PingMessage(kind) { Sequence = r.U32(), TimeMs = r.I64() };
    }

    public sealed class LeaveMessage : NetMessage
    {
        public override NetMessageKind Kind => NetMessageKind.Leave;
        public NetLeaveReason Reason;
        public string Text = "";

        internal override void Write(NetWriter w)
        {
            w.U8((byte)Reason);
            w.String(Text, NetLimits.MaxTextBytes);
        }

        internal static LeaveMessage Read(NetReader r) => new LeaveMessage { Reason = (NetLeaveReason)r.Enum(5), Text = r.String(NetLimits.MaxTextBytes) };
    }

    /// <summary>Mesh drop round: the coordinator asks (DropQuery) for a gone player's inputs; peers relay them and answer (DropReport).</summary>
    public sealed class DropRoundMessage : NetMessage
    {
        readonly NetMessageKind m_Kind;

        public DropRoundMessage(NetMessageKind kind)
        {
            m_Kind = kind;
        }

        public override NetMessageKind Kind => m_Kind;
        public int Player;
        public uint Round;

        internal override void Write(NetWriter w)
        {
            w.I32(Player);
            w.U32(Round);
        }

        internal static DropRoundMessage Read(NetMessageKind kind, NetReader r) => new DropRoundMessage(kind) { Player = NetCodec.ReadPlayer(r), Round = r.U32() };
    }

    /// <summary>
    /// The answer to a <see cref="NetMessageKind.Probe"/> (#587): what a
    /// joiner may want to know before it joins. A format byte first, so a
    /// later version can add fields; an older format's reader takes what it
    /// knows. The packages are <see cref="SessionPackages"/> bytes (empty: not
    /// told), read with <see cref="SessionPackages.TryRead(byte[], out SessionPackages)"/>.
    /// </summary>
    public sealed class SessionInfoMessage : NetMessage
    {
        public const byte InfoFormat = 1;

        public override NetMessageKind Kind => NetMessageKind.SessionInfo;
        public string GameVersion = "";
        public SessionKind SessionKind;
        public int Players;
        public int MaxPlayers;
        public byte[] Packages = Array.Empty<byte>();

        internal override void Write(NetWriter w)
        {
            w.U8(InfoFormat);
            w.String(GameVersion, NetLimits.MaxVersionBytes);
            w.U8((byte)SessionKind);
            w.U8((byte)Math.Max(0, Math.Min(255, Players)));
            w.U8((byte)Math.Max(0, Math.Min(255, MaxPlayers)));
            w.Bytes(Packages, SessionPackages.MaxBytes);
        }

        internal static SessionInfoMessage Read(NetReader r)
        {
            byte format = r.U8();
            if (format != InfoFormat) throw new NetProtocolException("session info format " + format + " is not known");
            return new SessionInfoMessage
            {
                GameVersion = r.String(NetLimits.MaxVersionBytes),
                SessionKind = (SessionKind)r.Enum(2),
                Players = r.U8(),
                MaxPlayers = r.U8(),
                Packages = r.Bytes(SessionPackages.MaxBytes),
            };
        }
    }

    /// <summary>Encodes and decodes messages; decoding refuses anything out of bounds with <see cref="NetProtocolException"/>.</summary>
    public static class NetCodec
    {
        /// <summary>Bump when any message changes; peers of different versions refuse each other at Hello.</summary>
        public const int ProtocolVersion = 3; // 2: SectionHashes (#372); 3: keepalive frames (length 0)

        /// <summary>Turns beyond this are refused (about 29 000 years at 100 ms).</summary>
        public const long MaxTurn = 1L << 42;

        public static byte[] Encode(NetMessage message)
        {
            var w = new NetWriter(64);
            w.U8((byte)message.Kind);
            message.Write(w);
            return w.ToArray();
        }

        public static NetMessage Decode(byte[] payload)
        {
            if (payload == null || payload.Length == 0)
            {
                throw new NetProtocolException("empty message");
            }

            var r = new NetReader(payload, 1);
            var kind = (NetMessageKind)payload[0];
            NetMessage m;
            switch (kind)
            {
                case NetMessageKind.Hello:
                    return HelloMessage.Read(r); // checks its own end (it may stop early on a version mismatch)
                case NetMessageKind.Welcome: m = WelcomeMessage.Read(r); break;
                case NetMessageKind.Refused: m = RefusedMessage.Read(r); break;
                case NetMessageKind.Redirect: m = RedirectMessage.Read(r); break;
                case NetMessageKind.PeerHello: m = PeerHelloMessage.Read(r); break;
                case NetMessageKind.Admitted: m = AdmittedMessage.Read(r); break;
                case NetMessageKind.Linked:
                case NetMessageKind.Ready:
                case NetMessageKind.Probe:
                    m = new SignalMessage(kind);
                    break;
                case NetMessageKind.SessionInfo: m = SessionInfoMessage.Read(r); break;
                case NetMessageKind.Lobby: m = LobbyMessage.Read(r); break;
                case NetMessageKind.SnapshotBegin: m = SnapshotBeginMessage.Read(r); break;
                case NetMessageKind.SnapshotChunk: m = SnapshotChunkMessage.Read(r); break;
                case NetMessageKind.SnapshotEnd: m = SnapshotEndMessage.Read(r); break;
                case NetMessageKind.Input: m = InputMessage.Read(r); break;
                case NetMessageKind.ClientCommands: m = ClientCommandsMessage.Read(r); break;
                case NetMessageKind.Turn: m = TurnMessage.Read(r); break;
                case NetMessageKind.Ack:
                case NetMessageKind.Drop:
                    m = TurnNumberMessage.Read(kind, r);
                    break;
                case NetMessageKind.Hash: m = HashMessage.Read(r); break;
                case NetMessageKind.SectionHashes: m = SectionHashesMessage.Read(r); break;
                case NetMessageKind.Ping:
                case NetMessageKind.Pong:
                    m = PingMessage.Read(kind, r);
                    break;
                case NetMessageKind.Leave: m = LeaveMessage.Read(r); break;
                case NetMessageKind.DropQuery:
                case NetMessageKind.DropReport:
                    m = DropRoundMessage.Read(kind, r);
                    break;
                default:
                    throw new NetProtocolException("unknown message kind " + payload[0]);
            }

            r.End();
            return m;
        }

        public static bool TryDecode(byte[] payload, out NetMessage message, out string error)
        {
            try
            {
                message = Decode(payload);
                error = null;
                return true;
            }
            catch (NetProtocolException e)
            {
                message = null;
                error = e.Message;
                return false;
            }
        }

        /// <summary>A player number: 0 to 15 (the lobby's numbers), or a dedicated server's actor (<see cref="LockstepSession.NoPlayer"/>). Never the rules or the AI.</summary>
        internal static int ReadPlayer(NetReader r)
        {
            int p = r.I32();
            if ((p < 0 && p != LockstepSession.NoPlayer) || p >= NetLimits.MaxPlayers)
            {
                throw new NetProtocolException("bad player number " + p);
            }

            return p;
        }

        internal static long ReadTurn(NetReader r)
        {
            long t = r.I64();
            if (t < -1 || t > MaxTurn)
            {
                throw new NetProtocolException("bad turn " + t);
            }

            return t;
        }

        internal static void WriteCommands(NetWriter w, List<NetCommand> commands)
        {
            w.Count(commands.Count, NetLimits.MaxCommandsPerMessage);
            int total = 0;
            foreach (NetCommand c in commands)
            {
                total += c.Bytes?.Length ?? 0;
                if (total > NetLimits.MaxCommandBytesPerMessage)
                {
                    throw new ArgumentException("commands too big for one message");
                }

                w.I32(c.Issuer);
                w.Bytes(c.Bytes, NetLimits.MaxCommandBytes);
            }
        }

        internal static void ReadCommands(NetReader r, List<NetCommand> into)
        {
            int n = r.Count(NetLimits.MaxCommandsPerMessage);
            int total = 0;
            for (int i = 0; i < n; i++)
            {
                int issuer = ReadPlayer(r);
                byte[] b = r.Bytes(NetLimits.MaxCommandBytes);
                total += b.Length;
                if (total > NetLimits.MaxCommandBytesPerMessage)
                {
                    throw new NetProtocolException("commands too big for one message");
                }

                if (b.Length == 0)
                {
                    throw new NetProtocolException("empty command");
                }

                into.Add(new NetCommand(issuer, b));
            }
        }

        internal static void WriteControls(NetWriter w, List<NetControl> controls)
        {
            w.Count(controls.Count, NetLimits.MaxControls);
            foreach (NetControl c in controls)
            {
                w.U8((byte)c.Kind);
                w.I32(c.Player);
            }
        }

        internal static void ReadControls(NetReader r, List<NetControl> into)
        {
            int n = r.Count(NetLimits.MaxControls);
            for (int i = 0; i < n; i++)
            {
                var kind = (NetControlKind)r.Enum(3);
                int p = ReadPlayer(r);
                if (p < 0)
                {
                    throw new NetProtocolException("control for a non-player");
                }

                into.Add(new NetControl(kind, p));
            }
        }

        /// <summary>FNV-1a, 64 bits: the snapshot's checksum.</summary>
        public static ulong Checksum(byte[] data)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in data)
            {
                h = (h ^ b) * 1099511628211UL;
            }

            return h;
        }
    }
}
