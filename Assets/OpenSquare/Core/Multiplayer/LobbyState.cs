using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Multiplayer
{
    /// <summary>How the machines of a game talk (docs/MULTIPLAYER.md).</summary>
    public enum LobbySessionKind : byte
    {
        /// <summary>Serverless, the default: every peer talks to every other; the coordinator is the lowest-numbered connected player and hands over.</summary>
        Mesh = 0,

        /// <summary>A star: clients talk to a server that orders the turns. The server is always the coordinator; it may be a player's game or a dedicated instance with no player.</summary>
        Server = 1,
    }

    /// <summary>Who runs a municipality nobody is seated in.</summary>
    public enum MunicipalityRunner : byte
    {
        /// <summary>Simulated coarsely, as a summed neighbour (issue #334): a neighbour's default, as in single player.</summary>
        Static = 0,

        /// <summary>An AI mayor: its land is simulated in full (issue #305) and the game governs it.</summary>
        AiMayor = 1,

        /// <summary>One or more human players (derived: there are seats in it).</summary>
        Humans = 2,
    }

    /// <summary>A person in the lobby.</summary>
    public sealed class LobbyPlayer
    {
        /// <summary>The player's number in the game (0 to <see cref="LobbyState.MaxPlayers"/> - 1): their <c>GovernanceActors</c> actor id.</summary>
        public int Number { get; internal set; }

        public string Name { get; internal set; } = string.Empty;
        public bool Connected { get; internal set; }

        /// <summary>Ready to start with the assignments as they are; cleared whenever they change.</summary>
        public bool Ready { get; internal set; }

        /// <summary>The player who created the session (shown; the coordinator is <see cref="LobbyState.Coordinator"/>).</summary>
        public bool Creator { get; internal set; }

        internal LobbyPlayer Copy() => (LobbyPlayer)MemberwiseClone();
    }

    /// <summary>One of the game's municipalities: the governed one (number 1) or a neighbour that could be governed (2 to 254).</summary>
    public sealed class LobbyMunicipality
    {
        /// <summary>Its number on the territory layer (<c>TerritorySet</c>): 1 the governed municipality, 2 to 254 a neighbour.</summary>
        public byte Number { get; internal set; }

        /// <summary>Its name as the territory gives it (not translated); empty for invented maps.</summary>
        public string Name { get; internal set; } = string.Empty;

        /// <summary>Who runs it when nobody is seated in it: <see cref="MunicipalityRunner.Static"/> or <see cref="MunicipalityRunner.AiMayor"/>.</summary>
        public MunicipalityRunner Fallback { get; internal set; }

        public bool IsGovernedOne => Number == LobbyState.GovernedMunicipality;

        internal LobbyMunicipality Copy() => (LobbyMunicipality)MemberwiseClone();
    }

    /// <summary>A player's place in a municipality's government: its head (the mayor), or a co-op role (an office of the ruleset's hierarchy).</summary>
    public sealed class LobbySeat
    {
        public int Player { get; internal set; }
        public byte Municipality { get; internal set; }

        /// <summary>The office id (<c>GovernanceDefinition.Offices</c>), or empty for the head office whatever the ruleset calls it.</summary>
        public string Office { get; internal set; } = string.Empty;

        /// <summary>For a territorial office: the district served (1 to 255); else 0.</summary>
        public byte Territory { get; internal set; }

        public bool IsHead => Office.Length == 0;

        internal LobbySeat Copy() => (LobbySeat)MemberwiseClone();
    }

    /// <summary>
    /// The lobby of a multiplayer game (issues #374, #338): the players,
    /// the game's municipalities, who runs each one (people seated in its
    /// government, an AI mayor, or left static), and in co-op which player
    /// holds which office, the rest run by the AI. Plain C#, deterministic.
    ///
    /// Every peer keeps a copy and changes it only through
    /// <see cref="Apply"/>, with <see cref="LobbyChange"/>s the coordinator
    /// sequences and broadcasts, so every copy goes through the same
    /// changes in the same order (<see cref="Revision"/>). Assignments are
    /// the coordinator's to edit; a player may set their own name and ready
    /// flag, and leave. A joiner gets the whole state (<see cref="Write"/>,
    /// <see cref="Read"/>). See docs/MULTIPLAYER.md, "Lobby".
    /// </summary>
    public sealed partial class LobbyState
    {
        public const int MaxPlayers = 16;
        public const int MaxMunicipalities = 254;
        public const int MaxNameChars = 32;
        public const int MaxMunicipalityNameChars = 100;

        /// <summary>The city's own name, at most this many letters (as a municipality's, issue #626).</summary>
        public const int MaxCityNameChars = 100;
        public const int MaxOfficeChars = 64;

        /// <summary>The governed municipality's number (<c>TerritorySet.Governed</c>).</summary>
        public const byte GovernedMunicipality = 1;

        /// <summary>The last neighbour's number (<c>TerritorySet.LastNeighbour</c>).</summary>
        public const byte LastNeighbour = 254;

        /// <summary>The coordinator of a server game run by a dedicated instance: an actor that is no player and holds nothing. Distinct from every <c>GovernanceActors</c> value.</summary>
        public const int DedicatedServer = -16;

        /// <summary>No coordinator (a mesh lobby with nobody connected).</summary>
        public const int NoCoordinator = int.MinValue;

        readonly SortedDictionary<int, LobbyPlayer> m_Players = new SortedDictionary<int, LobbyPlayer>();
        readonly SortedDictionary<byte, LobbyMunicipality> m_Municipalities = new SortedDictionary<byte, LobbyMunicipality>();
        readonly List<LobbySeat> m_Seats = new List<LobbySeat>();

        LobbyState()
        {
        }

        /// <summary>
        /// A new lobby with one municipality per entry of
        /// <paramref name="municipalities"/> (number 1 must be among them;
        /// neighbours start static, as in single player, the governed one with
        /// an AI mayor). In a mesh game, or a server game run from a
        /// player's game, the creator is player <paramref name="creatorNumber"/>
        /// (the session's number for this machine, 0 by default), connected,
        /// seated as the governed municipality's head. A dedicated server
        /// (<paramref name="dedicated"/>, server games only) is no player: the
        /// lobby starts with nobody in it. The map's neighbours need not be
        /// listed: those that are not follow <see cref="NeighbourFallback"/>.
        /// <paramref name="cityName"/> is the city's own name (issue #626), shown
        /// in the lobby; empty when the city goes by its map's name.
        /// </summary>
        public static LobbyState Create(LobbySessionKind kind, string creatorName, IEnumerable<(byte number, string name)> municipalities, bool dedicated = false, int creatorNumber = 0, string cityName = null)
        {
            if (dedicated && kind != LobbySessionKind.Server)
            {
                throw new ArgumentException("only a server game has a dedicated server", nameof(dedicated));
            }

            if (creatorNumber < 0 || creatorNumber >= MaxPlayers)
            {
                throw new ArgumentOutOfRangeException(nameof(creatorNumber));
            }

            var s = new LobbyState { Kind = kind, ServerPlayer = kind == LobbySessionKind.Server ? (dedicated ? DedicatedServer : creatorNumber) : NoCoordinator };
            s.CityName = CleanCityName(cityName) ?? string.Empty;
            foreach ((byte number, string name) in municipalities ?? Array.Empty<(byte, string)>())
            {
                if (number < GovernedMunicipality || number > LastNeighbour || s.m_Municipalities.ContainsKey(number))
                {
                    throw new ArgumentException($"bad or repeated municipality number {number}", nameof(municipalities));
                }

                s.m_Municipalities[number] = new LobbyMunicipality
                {
                    Number = number,
                    Name = Clip(name ?? string.Empty, MaxMunicipalityNameChars),
                    Fallback = number == GovernedMunicipality ? MunicipalityRunner.AiMayor : MunicipalityRunner.Static,
                };
            }

            if (!s.m_Municipalities.ContainsKey(GovernedMunicipality))
            {
                throw new ArgumentException("the governed municipality (1) is missing", nameof(municipalities));
            }

            if (!dedicated)
            {
                string name = CleanName(creatorName);
                if (name == null)
                {
                    throw new ArgumentException("the creator needs a name", nameof(creatorName));
                }

                s.m_Players[creatorNumber] = new LobbyPlayer { Number = creatorNumber, Name = name, Connected = true, Creator = true };
                s.m_Seats.Add(new LobbySeat { Player = creatorNumber, Municipality = GovernedMunicipality });
            }

            return s;
        }

        /// <summary>A one-player lobby for the governed municipality alone: what single player amounts to.</summary>
        public static LobbyState SinglePlayer(string name) => Create(LobbySessionKind.Mesh, name, new[] { (GovernedMunicipality, string.Empty) });

        // ---- reading -----------------------------------------------------------

        public LobbySessionKind Kind { get; private set; }

        /// <summary>In a server game: the server's player number, or <see cref="DedicatedServer"/>. In a mesh game: <see cref="NoCoordinator"/>.</summary>
        public int ServerPlayer { get; private set; } = NoCoordinator;

        /// <summary>Goes up by one with every change applied; a change names the revision it applies to.</summary>
        public uint Revision { get; private set; }

        /// <summary>The city's own name (issue #626), as the new game set it; empty when the city goes by its map's name.</summary>
        public string CityName { get; private set; } = string.Empty;

        /// <summary>The lobby's name for the city: its own name, else the governed municipality's (the map's).</summary>
        public string CityLabel => CityName.Length > 0 ? CityName : Municipality(GovernedMunicipality)?.Name ?? string.Empty;

        /// <summary>Players by number.</summary>
        public IEnumerable<LobbyPlayer> Players => m_Players.Values;

        /// <summary>Municipalities by number (the governed one first).</summary>
        public IEnumerable<LobbyMunicipality> Municipalities => m_Municipalities.Values;

        /// <summary>Every seat, by player number.</summary>
        public IReadOnlyList<LobbySeat> Seats => m_Seats;

        public LobbyPlayer Player(int number) => m_Players.TryGetValue(number, out LobbyPlayer p) ? p : null;
        public LobbyMunicipality Municipality(byte number) => m_Municipalities.TryGetValue(number, out LobbyMunicipality m) ? m : null;

        /// <summary>The seat <paramref name="player"/> holds, or null.</summary>
        public LobbySeat SeatOf(int player) => m_Seats.FirstOrDefault(s => s.Player == player);

        /// <summary>The seats in a municipality, by player number.</summary>
        public IEnumerable<LobbySeat> SeatsIn(byte municipality) => m_Seats.Where(s => s.Municipality == municipality);

        /// <summary>The player seated as a municipality's head, or <c>GovernanceActors.Ai</c> (-1).</summary>
        public int HeadOf(byte municipality) => SeatsIn(municipality).Where(s => s.IsHead).Select(s => s.Player).DefaultIfEmpty(-1).First();

        /// <summary>Who runs a municipality: <see cref="MunicipalityRunner.Humans"/> when someone is seated in it, else its fallback.</summary>
        /// <summary>
        /// Who runs the map's neighbours the lobby does not list (all of them
        /// when the lobby was made before the map existed): static, the
        /// default as in single player, or an AI mayor each. Set with
        /// <see cref="LobbyChange.SetFallback"/> for municipality 0.
        /// </summary>
        public MunicipalityRunner NeighbourFallback { get; private set; } = MunicipalityRunner.Static;

        /// <summary>Who runs a municipality: <see cref="MunicipalityRunner.Humans"/> when someone is seated in it, else its fallback (a neighbour the lobby does not list: <see cref="NeighbourFallback"/>).</summary>
        public MunicipalityRunner RunnerOf(byte municipality)
        {
            LobbyMunicipality m = Municipality(municipality);
            if (m == null) return municipality > GovernedMunicipality && municipality <= LastNeighbour ? NeighbourFallback : MunicipalityRunner.Static;
            return m_Seats.Any(s => s.Municipality == municipality) ? MunicipalityRunner.Humans : m.Fallback;
        }

        /// <summary>
        /// Who may edit the assignments now. A server game: the server,
        /// always (a player's number, or <see cref="DedicatedServer"/>), it
        /// never hands over. A mesh game: the lowest-numbered connected player
        /// (the creator at first; when they leave it passes on by itself), or
        /// <see cref="NoCoordinator"/>.
        /// </summary>
        public int Coordinator => CoordinatorWithout(NoCoordinator);

        /// <summary>The coordinator if <paramref name="leaving"/> were gone: who announces that a mesh coordinator left.</summary>
        public int CoordinatorWithout(int leaving)
        {
            if (Kind == LobbySessionKind.Server)
            {
                return ServerPlayer;
            }

            foreach (LobbyPlayer p in m_Players.Values)
            {
                if (p.Connected && p.Number != leaving) return p.Number;
            }

            return NoCoordinator;
        }

        /// <summary>True when the coordinator is a dedicated server (no player, holds nothing).</summary>
        public bool DedicatedCoordinator => Kind == LobbySessionKind.Server && ServerPlayer == DedicatedServer;

        /// <summary>The lowest player number nobody has, or -1 when the lobby is full.</summary>
        public int FreeNumber()
        {
            for (int n = 0; n < MaxPlayers; n++)
            {
                if (!m_Players.ContainsKey(n)) return n;
            }

            return -1;
        }

        /// <summary>
        /// Why the game cannot start yet, in English (translate with
        /// <c>Translations.T</c> before showing); empty when it can. Needs: a
        /// coordinator; the coordinator seated when it is a player (a
        /// dedicated server: someone seated); every seated player connected;
        /// every connected player but the coordinator ready; with
        /// <paramref name="definition"/>, every seat valid in the ruleset's
        /// hierarchy. People may be seated in neighbours the lobby lists
        /// (<see cref="LobbyChangeKind.ListMunicipality"/>): each such neighbour
        /// gets a government of its own when the game starts (issue #442).
        /// </summary>
        public List<string> StartProblems(Politics.GovernanceDefinition definition = null)
        {
            var problems = new List<string>();
            int coordinator = Coordinator;
            if (coordinator == NoCoordinator || (coordinator >= 0 && !(Player(coordinator)?.Connected ?? false)))
            {
                problems.Add(Translations.Mark("Nobody is coordinating the game."));
                return problems;
            }

            if (coordinator >= 0 && SeatOf(coordinator) == null)
            {
                problems.Add(Translations.Mark("The coordinator must run a municipality or hold a role."));
            }

            if (m_Seats.Count == 0)
            {
                problems.Add(Translations.Mark("Nobody runs a municipality."));
            }

            if (m_Seats.Any(s => !(Player(s.Player)?.Connected ?? false)))
            {
                problems.Add(Translations.Mark("A player with a municipality or role is not connected."));
            }

            // A dedicated server's game already runs (it starts from switches): players join it as they come, ready or not.
            if (!DedicatedCoordinator && m_Players.Values.Any(p => p.Connected && p.Number != coordinator && !p.Ready))
            {
                problems.Add(Translations.Mark("Not every player is ready."));
            }

            if (definition != null)
            {
                foreach (LobbySeat s in m_Seats)
                {
                    string why = SeatProblem(definition, s.Municipality, s.Office, s.Territory, s.Player);
                    if (why != null)
                    {
                        problems.Add(why);
                        break;
                    }
                }
            }

            return problems;
        }

        public bool CanStart(Politics.GovernanceDefinition definition = null) => StartProblems(definition).Count == 0;

        /// <summary>
        /// Why a seat is not valid in the ruleset's hierarchy, or null: the
        /// office must exist and be playable, not be held ex officio, have a
        /// free place (its <c>MaxHolders</c>, per district for a territorial
        /// one, which needs a district). The head office counts as the empty id.
        /// </summary>
        public string SeatProblem(Politics.GovernanceDefinition definition, byte municipality, string office, byte territory, int player)
        {
            if (definition == null || string.IsNullOrEmpty(office))
            {
                return null;
            }

            Politics.OfficeDefinition o = definition.Office(office);
            if (o == null)
            {
                return Translations.Mark("There is no such office in this game's government.");
            }

            if (o.Id == definition.HeadOffice)
            {
                return Translations.Mark("Seat the head of government as the municipality's head.");
            }

            if (o.Playable != Politics.Playability.Yes)
            {
                return Translations.Mark("That office cannot be played.");
            }

            if (o.Filling == Politics.OfficeFilling.ExOfficio)
            {
                return Translations.Mark("That office comes with another one; take that one instead.");
            }

            if (o.Territorial && territory == 0)
            {
                return Translations.Mark("That office serves a district; choose one.");
            }

            byte t = o.Territorial ? territory : (byte)0;
            int others = m_Seats.Count(s => s.Player != player && s.Municipality == municipality && s.Office == office && s.Territory == t);
            if (others >= o.MaxHolders)
            {
                return Translations.Mark("That office has no free place.");
            }

            return null;
        }

        // ---- helpers -------------------------------------------------------------

        /// <summary>A deep copy (a peer can try changes on it).</summary>
        public LobbyState Clone()
        {
            var c = new LobbyState { Kind = Kind, ServerPlayer = ServerPlayer, Revision = Revision, NeighbourFallback = NeighbourFallback, CityName = CityName };
            foreach (LobbyPlayer p in m_Players.Values) c.m_Players[p.Number] = p.Copy();
            foreach (LobbyMunicipality m in m_Municipalities.Values) c.m_Municipalities[m.Number] = m.Copy();
            foreach (LobbySeat s in m_Seats) c.m_Seats.Add(s.Copy());
            return c;
        }

        /// <summary>The name trimmed, or null when it is empty, too long or has control characters.</summary>
        internal static string CleanName(string name)
        {
            if (name == null) return null;
            name = name.Trim();
            if (name.Length == 0 || name.Length > MaxNameChars || name.Any(char.IsControl)) return null;
            return name;
        }

        /// <summary>The city's name trimmed; null when it has control characters or is too long (empty is fine: no own name).</summary>
        internal static string CleanCityName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            name = name.Trim();
            return name.Length > MaxCityNameChars || name.Any(char.IsControl) ? null : name;
        }

        static string Clip(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        /// <summary>A well-formed office id: lower-case snake_case words and dots, no wildcard.</summary>
        internal static bool IsOfficeId(string office) =>
            office.Length == 0 || (office.Length <= MaxOfficeChars && office.IndexOf('*') < 0 && Politics.Permissions.IsWellFormed(office));

        void SortSeats() => m_Seats.Sort((a, b) => a.Player.CompareTo(b.Player));

        void ResetReady()
        {
            foreach (LobbyPlayer p in m_Players.Values) p.Ready = false;
        }

        /// <summary>For tests and diagnostics: the state in one line.</summary>
        public override string ToString()
        {
            var b = new StringBuilder();
            b.Append(Kind).Append(" r").Append(Revision).Append(" coord ").Append(Coordinator).Append(':');
            foreach (LobbyPlayer p in m_Players.Values) b.Append(' ').Append(p.Number).Append(p.Connected ? "+" : "-").Append(p.Ready ? "R" : "");
            foreach (LobbySeat s in m_Seats) b.Append(" [").Append(s.Player).Append('@').Append(s.Municipality).Append(' ').Append(s.Office).Append(']');
            return b.ToString();
        }
    }
}
