using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>
    /// What a finished lobby means for the game it starts (see
    /// <see cref="LobbyStart.Plan"/>). The same on every machine but for
    /// <see cref="LocalPlayer"/>.
    /// </summary>
    public sealed class LobbyStartPlan
    {
        /// <summary>The player on this machine (<c>GovernanceSession.LocalPlayer</c>); <see cref="LobbyState.DedicatedServer"/> on a dedicated server.</summary>
        public int LocalPlayer { get; internal set; }

        /// <summary>The coordinator when the game starts: <c>GovernanceState.Host</c> (the game's pace and weather).</summary>
        public int Coordinator { get; internal set; }

        public LobbySessionKind Kind { get; internal set; }

        /// <summary>What offices nobody holds do: <see cref="VacancyPolicy.Ai"/> when the governed municipality is shared (co-op), else as in single player.</summary>
        public VacancyPolicy Vacancies { get; internal set; }

        /// <summary>The governed municipality's head: a player, or <see cref="GovernanceActors.Ai"/>.</summary>
        public int Head { get; internal set; } = GovernanceActors.Ai;

        /// <summary>The co-op roles in the governed municipality (not the head), by player.</summary>
        public IReadOnlyList<LobbySeat> Roles { get; internal set; } = Array.Empty<LobbySeat>();

        /// <summary>The seats in neighbours (issue #442): heads and roles, by municipality then player. Each such neighbour gets a government of its own.</summary>
        public IReadOnlyList<LobbySeat> NeighbourSeats { get; internal set; } = Array.Empty<LobbySeat>();

        /// <summary>Neighbours the lobby lists that become fully simulated (an AI mayor or players run them), by number.</summary>
        public IReadOnlyList<byte> GovernedNeighbours { get; internal set; } = Array.Empty<byte>();

        /// <summary>Neighbours the lobby lists as static: never governed, whatever <see cref="NeighbourFallback"/> says.</summary>
        public IReadOnlyList<byte> StaticNeighbours { get; internal set; } = Array.Empty<byte>();

        /// <summary>Who runs the map's neighbours the lobby does not list.</summary>
        public MunicipalityRunner NeighbourFallback { get; internal set; } = MunicipalityRunner.Static;

        /// <summary>
        /// The neighbours to take over in a map whose neighbours are
        /// <paramref name="mapNeighbours"/> (territory numbers): those the
        /// lobby gave an AI mayor or players, and with an AI-mayor
        /// <see cref="NeighbourFallback"/> every one it does not list. Sorted.
        /// </summary>
        public List<byte> NeighboursToGovern(IEnumerable<byte> mapNeighbours)
        {
            var result = new SortedSet<byte>(GovernedNeighbours);
            if (NeighbourFallback == MunicipalityRunner.AiMayor && mapNeighbours != null)
            {
                foreach (byte n in mapNeighbours)
                {
                    if (n > LobbyState.GovernedMunicipality && n <= LobbyState.LastNeighbour && !StaticNeighbours.Contains(n)) result.Add(n);
                }
            }

            return result.ToList();
        }

        /// <summary>
        /// The person the municipality's elections are about (whose party
        /// winning gives them the head office, and losing seats them in the
        /// opposition): the head seated in the lobby, or
        /// <see cref="GovernanceActors.Ai"/> when the AI is mayor (elections
        /// then move no person). The same on every machine, unlike the local player.
        /// </summary>
        public int ElectionPlayer => Head;

        /// <summary>Who holds the state's head office with the god-mode cheat: the head if a person, else the coordinator if a player, else nobody (<see cref="GovernanceActors.Ai"/>).</summary>
        public int GodModePlayer => GovernanceActors.IsHuman(Head) ? Head : GovernanceActors.IsHuman(Coordinator) ? Coordinator : GovernanceActors.Ai;

        /// <summary>Every seated player, by number.</summary>
        public IReadOnlyList<int> Humans { get; internal set; } = Array.Empty<int>();

        /// <summary>True when more than one person is in the game (or a server runs it).</summary>
        public bool Multiplayer { get; internal set; }
    }

    /// <summary>
    /// Applies a finished lobby to the game start, the same on every
    /// machine from the same <see cref="LobbyState"/>: who this machine's
    /// player is, the vacancy policy, which neighbours become full agents,
    /// and who holds which office. With no lobby nothing is called and
    /// single player is unchanged (see docs/MULTIPLAYER.md, "Lobby").
    /// </summary>
    public static class LobbyStart
    {
        /// <summary>What <paramref name="lobby"/> means for a game started on the machine of <paramref name="localPlayer"/>.</summary>
        public static LobbyStartPlan Plan(LobbyState lobby, int localPlayer)
        {
            if (lobby == null) throw new ArgumentNullException(nameof(lobby));
            List<LobbySeat> home = lobby.SeatsIn(LobbyState.GovernedMunicipality).ToList();
            List<LobbySeat> roles = home.Where(s => !s.IsHead).OrderBy(s => s.Player).Select(s => s.Copy()).ToList();
            int head = lobby.HeadOf(LobbyState.GovernedMunicipality);
            List<int> humans = lobby.Seats.Select(s => s.Player).Distinct().OrderBy(p => p).ToList();
            return new LobbyStartPlan
            {
                LocalPlayer = localPlayer,
                Coordinator = lobby.Coordinator,
                Kind = lobby.Kind,
                Head = head >= 0 ? head : GovernanceActors.Ai,
                Roles = roles,
                NeighbourSeats = lobby.Seats.Where(x => x.Municipality != LobbyState.GovernedMunicipality)
                    .OrderBy(x => x.Municipality).ThenBy(x => x.Player).Select(x => x.Copy()).ToList(),
                Vacancies = home.Count > 1 || roles.Count > 0 ? VacancyPolicy.Ai : VacancyPolicy.AppointerActs,
                GovernedNeighbours = lobby.Municipalities
                    .Where(m => !m.IsGovernedOne && lobby.RunnerOf(m.Number) != MunicipalityRunner.Static)
                    .Select(m => m.Number).ToList(),
                StaticNeighbours = lobby.Municipalities
                    .Where(m => !m.IsGovernedOne && lobby.RunnerOf(m.Number) == MunicipalityRunner.Static)
                    .Select(m => m.Number).ToList(),
                NeighbourFallback = lobby.NeighbourFallback,
                Humans = humans,
                Multiplayer = humans.Count > 1 || lobby.Kind == LobbySessionKind.Server || lobby.Players.Count() > 1,
            };
        }

        /// <summary>This machine's settings for the next game: <c>GovernanceSession.LocalPlayer</c> and <c>NextVacancies</c>. Call before the game's first tick.</summary>
        public static void ApplyToSession(LobbyStartPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            GovernanceSession.LocalPlayer = plan.LocalPlayer;
            GovernanceSession.NextVacancies = plan.Vacancies;
        }

        /// <summary>
        /// Seats the lobby's players in the government the game starts with
        /// (a new one, or a loaded save's, whose offices the lobby then
        /// reassigns): the coordinator as its host, the head (a player, or
        /// the AI), then each co-op role by player number. Seats the hierarchy
        /// does not allow are skipped; returns them as "player:office" so the
        /// start flow can report them. The same on every machine.
        /// </summary>
        public static List<string> ApplyToGovernance(GovernanceState state, LobbyStartPlan plan)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var skipped = new List<string>();
            GovernanceDefinition d = state.Definition;
            // The game's pace and weather: the coordinator, or on a dedicated server the mayor it seated.
            state.Host = !GovernanceActors.IsHuman(plan.Coordinator) && GovernanceActors.IsHuman(plan.Head) ? plan.Head : plan.Coordinator;
            state.Vacancies = plan.Vacancies;
            if (d.HeadOffice != null && d.Office(d.HeadOffice) != null)
            {
                state.SetElected(d.HeadOffice, plan.Head);
            }

            SeatRoles(state, plan.Roles, skipped);
            return skipped;
        }

        // Each co-op role by player; the seats the hierarchy does not allow go to `skipped` as "player:office".
        static void SeatRoles(GovernanceState state, IEnumerable<LobbySeat> roles, List<string> skipped)
        {
            GovernanceDefinition d = state.Definition;
            foreach (LobbySeat s in roles)
            {
                OfficeDefinition o = d.Office(s.Office);
                bool full = o != null && state.HoldersIn(o.Id, o.Territorial ? s.Territory : (byte)0).Count >= o.MaxHolders;
                if (o == null || o.Id == d.HeadOffice || o.Filling == OfficeFilling.ExOfficio || o.Playable != Playability.Yes ||
                    (o.Territorial && s.Territory == 0) || full)
                {
                    skipped.Add(s.Player + ":" + s.Office);
                    continue;
                }

                state.TakeOffice(s.Player, o.Id, o.Territorial ? s.Territory : (byte)0);
            }
        }

        /// <summary>
        /// Gives each neighbour the lobby seated players in a government of its
        /// own (issue #442, <see cref="GovernanceSession.StartNeighbour"/>)
        /// under <paramref name="definition"/>, seats its head (a player, or the
        /// AI) and roles as <see cref="ApplyToGovernance"/> does for the
        /// governed municipality (the AI runs offices nobody holds when it is
        /// shared), and makes its players belong to it
        /// (<see cref="GovernanceSession.SeatIn"/>). With
        /// <paramref name="mapNeighbours"/>, a neighbour the map does not have
        /// is skipped, its seats returned as "player:@number"; seats the
        /// hierarchy refuses come back as "player:office". The same on every
        /// machine; call after the governed municipality's government started.
        /// </summary>
        public static List<string> ApplyToNeighbourGovernments(GovernanceDefinition definition, LobbyStartPlan plan, IEnumerable<byte> mapNeighbours = null)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var skipped = new List<string>();
            HashSet<byte> onMap = mapNeighbours == null ? null : new HashSet<byte>(mapNeighbours);
            foreach (IGrouping<byte, LobbySeat> seats in plan.NeighbourSeats.GroupBy(x => x.Municipality).OrderBy(g => g.Key))
            {
                byte n = seats.Key;
                if (!GovernanceSession.IsNeighbour(n) || (onMap != null && !onMap.Contains(n)))
                {
                    skipped.AddRange(seats.Select(x => x.Player + ":@" + n));
                    continue;
                }

                List<LobbySeat> roles = seats.Where(x => !x.IsHead).OrderBy(x => x.Player).ToList();
                int head = seats.Where(x => x.IsHead).Select(x => x.Player).DefaultIfEmpty(GovernanceActors.Ai).First();
                VacancyPolicy vacancies = seats.Count() > 1 || roles.Count > 0 ? VacancyPolicy.Ai : VacancyPolicy.AppointerActs;
                GovernanceState state = GovernanceSession.StartNeighbour(n, definition, vacancies);
                state.Vacancies = vacancies;
                if (definition.HeadOffice != null && definition.Office(definition.HeadOffice) != null)
                {
                    state.SetElected(definition.HeadOffice, head);
                }

                GovernanceSession.SetElectionPlayer(n, head);   // its own elections are about its head
                SeatRoles(state, roles, skipped);
                foreach (LobbySeat s in seats.OrderBy(x => x.Player))
                {
                    GovernanceSession.SeatIn(s.Player, n);
                }
            }

            return skipped;
        }

        /// <summary>
        /// Takes over the plan's neighbours (<see cref="LobbyStartPlan.NeighboursToGovern"/>) in <paramref name="neighbours"/>
        /// (<see cref="NeighbourSet.Govern"/>): their land is simulated in full
        /// from now on. Returns how many changed. For a pure start (tests, a
        /// tool); in a running game the start flow queues
        /// <c>GovernNeighbourCommand(number, true)</c> from the rules for each
        /// of <see cref="LobbyStartPlan.NeighboursToGovern"/> instead.
        /// </summary>
        public static int ApplyToNeighbours(NeighbourSet neighbours, LobbyStartPlan plan)
        {
            if (neighbours == null) throw new ArgumentNullException(nameof(neighbours));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            int changed = 0;
            foreach (byte n in plan.NeighboursToGovern(neighbours.All.Select(x => x.Number)))
            {
                if (neighbours.Govern(n)) changed++;
            }

            return changed;
        }

        static Action<GovernanceState> s_Armed;

        /// <summary>A plan waits for the next government: this machine is the one starting the game.</summary>
        public static bool IsArmed => s_Armed != null;

        /// <summary>
        /// Applies <paramref name="plan"/> to the next government started
        /// (<c>GovernanceSession.Started</c>, the first tick of a new game on
        /// the machine that starts the game), once; also calls
        /// <see cref="ApplyToSession"/> now. Only the machine that starts the
        /// game arms; the others join from its save, offices and all.
        /// </summary>
        public static void Arm(LobbyStartPlan plan)
        {
            Disarm();
            ApplyToSession(plan);
            s_Armed = state =>
            {
                Disarm();
                ApplyToGovernance(state, plan);
                ApplyToNeighbourGovernments(state.Definition, plan, MapNeighbours?.Invoke());
            };
            GovernanceSession.Started += s_Armed;
        }

        /// <summary>
        /// The loaded map's neighbours by number, or null (no map loaded: nothing
        /// to check seats against). Set by the government system, which can
        /// reach the map; null in pure tests.
        /// </summary>
        public static Func<IEnumerable<byte>> MapNeighbours;

        /// <summary>Forgets a plan armed and not yet applied.</summary>
        public static void Disarm()
        {
            if (s_Armed != null)
            {
                GovernanceSession.Started -= s_Armed;
                s_Armed = null;
            }
        }
    }
}
