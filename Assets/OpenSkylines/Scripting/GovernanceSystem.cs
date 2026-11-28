using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Runs the government of the game: starts it with the ruleset's
    /// hierarchy once a ruleset is in force (a saved one on load), gives the
    /// local player the head office or an opposition seat as elections
    /// decide, the state's head office in god mode, and posts appointments
    /// and dismissals to the timeline. Commands ask it who may do what
    /// (<see cref="GovernanceSession.Allows"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(PoliticsSystem))]
    public partial class GovernanceSystem : SystemBase
    {
        GovernanceState m_State;
        Ruleset m_Ruleset;
        bool? m_PlayerWasMayor;
        long m_NowMs;
        uint m_WorldSeed;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            LobbySession.TakeOverNeighbours = TakeOverLobbyNeighbours;
            LobbyStart.MapNeighbours = MapNeighbours;
            GovernanceSession.TerritoryAt = TerritoryAtPoint;
            GovernanceSession.NeighbourEnacted = OnNeighbourEnacted;
        }

        /// <summary>The municipality's number on the territory layer at a map point (issue #442), 0 with no map.</summary>
        static byte TerritoryAtPoint(MapPoint p)
        {
            TerrainMap map = MapSession.Current;
            return map == null ? (byte)0 : OpenSkylines.Core.Terrain.Layers.TerritoryLayer.At(map, new Unity.Mathematics.float2(p.X, p.Z));
        }

        /// <summary>The loaded map's neighbours, for seating players in them (issue #442); null with no map.</summary>
        static IEnumerable<byte> MapNeighbours()
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return null;
            return map.Territory == null ? new List<byte>() : map.Territory.All.Select(m => m.Number).Where(TerritorySet.IsNeighbour).ToList();
        }

        protected override void OnDestroy()
        {
            if (LobbySession.TakeOverNeighbours == (System.Action<LobbyStartPlan>)TakeOverLobbyNeighbours)
            {
                LobbySession.TakeOverNeighbours = null;
            }

            if (LobbyStart.MapNeighbours == (System.Func<IEnumerable<byte>>)MapNeighbours)
            {
                LobbyStart.MapNeighbours = null;
            }

            if (GovernanceSession.TerritoryAt == (System.Func<MapPoint, byte>)TerritoryAtPoint)
            {
                GovernanceSession.TerritoryAt = null;
            }

            if (GovernanceSession.NeighbourEnacted == (System.Action<byte, Proposal>)OnNeighbourEnacted)
            {
                GovernanceSession.NeighbourEnacted = null;
            }

            Detach();
            GovernanceSession.EndGame();
        }

        protected override void OnUpdate()
        {
            Ruleset rules = Rules.Current;
            if (rules == null || rules.Governance == null)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            m_NowMs = clock.CalendarMs;
            m_WorldSeed = clock.WorldSeed;
            if (m_State == null || m_Ruleset != rules || GovernanceSession.Current != m_State)
            {
                Begin(rules);
            }

            m_State.NowMs = clock.CalendarMs;
            GovernanceSession.FollowHost();   // neighbours' own governments (issue #442): the same host and clock
            FollowNeighbourGovernments();

            // Follow elections and motions: only when who governs changes, so
            // a role taken on the dev console stays until the next change.
            PoliticsWorld politics = PoliticsSession.Current;
            bool playerIsMayor = politics == null || politics.PlayerIsMayor;
            if (m_PlayerWasMayor != playerIsMayor)
            {
                // Multiplayer: elections are about the lobby's head, the same person on every
                // machine (the local player differs per machine); with an AI head they move no person.
                int electionPlayer = LobbySession.ElectionPlayer(GovernanceSession.LocalPlayer);
                if (GovernanceActors.IsHuman(electionPlayer))
                {
                    m_State.SyncElection(electionPlayer, playerIsMayor);
                }

                m_PlayerWasMayor = playerIsMayor;
            }

            // The team's own politics, and once a month the game's duties in the offices it runs (issue #328).
            var climate = new TeamClimate
            {
                ApprovalBp = politics?.ApprovalBp ?? 5_000,
                MayorPartyId = politics?.MayorPartyId ?? -1,
                InCampaign = politics != null && politics.InCampaign,
                ElectionsHeld = politics?.Elections.Count ?? 0,
                Parties = politics?.Parties,
            };
            if (m_State.StepTeam(climate))
            {
                ActInOfficesRunByTheGame(politics, EconomySession.Current?.Budget, m_State, GovernanceSession.HomeMunicipality);
            }

            RunNeighbours(clock);

            // Neighbours come with offers or requests about their boundary (issue #576), at most one a month.
            if (clock.StartedNewMonth && !GameSession.IsScenarioEditor)
            {
                BoundaryOffers.Propose(EntityManager, clock.WorldSeed, OpenSkylines.Core.Calendar.GameCalendar.MonthNumber(clock.CalendarMs));
            }
        }

        /// <summary>
        /// The neighbours governed by players (issue #442): their budgets and
        /// politics made when missing, a day of their politics and elections,
        /// once a month their census from the households on their land and
        /// their budget's month, and the game's duties in the offices they leave
        /// to it. Nothing at all without neighbour governments.
        /// </summary>
        void RunNeighbours(in SimClock clock)
        {
            if (!GovernanceSession.HasNeighbourGovernments)
            {
                return;
            }

            GovernanceSession.EnsureNeighbourWorlds(clock.CalendarMs);
            GovernanceSession.StepNeighbourPolitics(clock.CalendarMs, clock.DayNumber);
            if (clock.StartedNewMonth)
            {
                // Its residents' taxes go to its own budget (issue #576): the governed municipality hands over what it took from them.
                MunicipalBudget home = EconomySession.Current?.HomeBudget;
                var paidAtHome = new SortedDictionary<byte, long>();
                var counts = OpenSkylines.Simulation.People.MunicipalCensusCount.Count(EntityManager, MapSession.Current,
                    GovernanceSession.NeighbourGovernments.Keys, clock.DayNumber, home, paidAtHome);
                foreach (KeyValuePair<byte, MunicipalCensus> c in counts)
                {
                    GovernanceSession.SetCensus(c.Key, c.Value);
                }

                long handedOver = 0;
                foreach (long paid in paidAtHome.Values) handedOver += paid;
                if (home != null && handedOver > 0)
                {
                    home.Pay("transfer:neighbours_residents", handedOver);
                }

                // And the business taxes of the firms on its land (issue #576): handed over at the governed municipality's share.
                if (home != null && GovernanceSession.TerritoryAt != null)
                {
                    SortedDictionary<byte, long> firms = NeighbourFirms.TaxesPaidBy(EconomySession.Current, GovernanceSession.TerritoryAt,
                        n => GovernanceSession.IsNeighbour(n) && GovernanceSession.BudgetOf(n) != null);
                    foreach (KeyValuePair<byte, long> f in firms)
                    {
                        if (f.Value <= 0) continue;
                        home.Pay("transfer:neighbours_firms", f.Value);
                        GovernanceSession.BudgetOf(f.Key).Receive("tax:firms", f.Value);
                    }
                }

                GovernanceSession.CloseNeighbourMonths(clock.CalendarMs);
            }

            foreach (KeyValuePair<byte, GovernanceState> pair in GovernanceSession.NeighbourGovernments.ToList())
            {
                PoliticsWorld politics = GovernanceSession.PoliticsOf(pair.Key);
                var climate = new TeamClimate
                {
                    ApprovalBp = politics?.ApprovalBp ?? 5_000,
                    MayorPartyId = politics?.MayorPartyId ?? -1,
                    InCampaign = politics != null && politics.InCampaign,
                    ElectionsHeld = politics?.Elections.Count ?? 0,
                    Parties = politics?.Parties,
                };
                if (pair.Value.StepTeam(climate))
                {
                    ActInOfficesRunByTheGame(politics, GovernanceSession.BudgetOf(pair.Key), pair.Value, pair.Key);
                }
            }
        }

        /// <summary>A neighbour's politics enacted a proposal: carried out in that neighbour, as the governed municipality's are (PoliticsSystem).</summary>
        static void OnNeighbourEnacted(byte municipality, Proposal p)
        {
            ISimCommand command = p.Payload as ISimCommand;
            if (command == null && p.Effect.Kind == Decisions.Loan && int.TryParse(p.Effect.Target, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int years))
            {
                command = new TakeLoanCommand(p.Effect.Value, years, approved: true);
            }
            else if (command == null && p.Effect.Kind == Decisions.Fees && p.Effect.Target != null)
            {
                command = new SetFeeCommand(p.Effect.Target, p.Effect.Value, approved: true);
            }
            else if (command == null && p.Effect.Kind == Decisions.TaxRate && Rules.Current?.Tax(p.Effect.Target) is TaxRule tax && tax.MunicipalitySetsRate)
            {
                command = new SetTaxRateCommand(tax.Id, (int)p.Effect.Value, tax.MinRateBp, tax.MaxRateBp, approved: true);
            }

            if (command != null)
            {
                CommandQueue.EnqueueFromRules(new InMunicipalityCommand(municipality, command));
            }
        }

        /// <summary>The game's monthly duties in the offices it runs, as commands of <see cref="GovernanceActors.Ai"/>, checked like a player's; in a neighbour, done for it (<see cref="InMunicipalityCommand"/>).</summary>
        static void ActInOfficesRunByTheGame(PoliticsWorld politics, MunicipalBudget budget, GovernanceState state, byte municipality)
        {
            if (budget == null || budget.UnlimitedMoney)
            {
                return;
            }

            var loans = new List<LoanView>();
            foreach (Loan l in budget.Loans)
            {
                loans.Add(new LoanView { Id = l.Id, OutstandingCents = l.OutstandingCents, Restructuring = budget.IsRestructuringLoan(l.Id) });
            }

            var treasury = new TreasuryView
            {
                BalanceCents = budget.BalanceCents,
                DebtCents = budget.DebtCents,
                DebtLimitCents = budget.DebtLimitCents,
                MonthlyExpensesCents = budget.History.Count > 0 ? budget.History[budget.History.Count - 1].TotalExpenses : 0,
                UnderOversight = budget.UnderOversight,
                MaxLoanYears = budget.Rules.Debt.MaxYears,
                LoanProposalOpen = politics != null && politics.Proposals.Any(p => p.IsOpen && p.Kind == Decisions.Loan),
                Loans = loans,
            };
            foreach (OfficeAiAction a in OfficeAi.Plan(state, treasury))
            {
                ISimCommand command = null;
                switch (a.Duty)
                {
                    case OfficeDuty.TakeLoan:
                        command = new TakeLoanCommand(a.AmountCents, a.Years);
                        break;
                    case OfficeDuty.RepayLoan:
                        command = new RepayLoanCommand(a.LoanId);
                        break;
                }

                if (command != null)
                {
                    CommandQueue.Enqueue(municipality == GovernanceSession.HomeMunicipality ? command : new InMunicipalityCommand(municipality, command), GovernanceActors.Ai);
                }
            }
        }

        void OnSpoke(TeamStatement st)
        {
            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null)
            {
                return;
            }

            foreach (NewsItem n in GovernanceText.StatementNews(st, m_State.Definition, politics.Parties, politics.MayorPartyId, politics.Day))
            {
                politics.News.Publish(n);
            }
        }

        void Begin(Ruleset rules)
        {
            Detach();
            m_Ruleset = rules;
            bool loaded = GovernanceSession.PendingLoad != null;
            bool startingFromLobby = LobbyStart.IsArmed;   // this machine starts a multiplayer game: the lobby seats the government (GovernanceSession.Started)
            if (LobbySession.Plan != null)
            {
                // A world torn down on the way (GovernanceSession.EndGame) forgot who plays here.
                GovernanceSession.LocalPlayer = LobbySession.Plan.LocalPlayer;
                if (!loaded) GovernanceSession.NextVacancies = LobbySession.Plan.Vacancies;
            }
            m_State = GovernanceSession.Start(rules.Governance, GovernanceSession.NextVacancies);
            m_State.NowMs = m_NowMs;
            if (!loaded && Rules.GodMode)
            {
                int god = LobbySession.GodModePlayer(GovernanceSession.LocalPlayer);
                if (GovernanceActors.IsHuman(god))
                {
                    m_State.SetGodMode(god);
                }
            }

            if (startingFromLobby && LobbySession.Plan != null)
            {
                TakeOverLobbyNeighbours(LobbySession.Plan);
            }

            // A loaded game already holds its offices; only a change of government re-syncs.
            m_PlayerWasMayor = loaded ? PoliticsSession.Current?.PlayerIsMayor ?? true : (bool?)null;
            m_State.Changed += OnChanged;
            m_State.Spoke += OnSpoke;
        }

        /// <summary>
        /// The neighbours the lobby gave an AI mayor (or players) become fully
        /// simulated: one <see cref="GovernNeighbourCommand"/> each, from the
        /// rules, on the machine that starts the game, before any other player
        /// joins from its save (docs/MULTIPLAYER.md, "Lobby"): when its
        /// government starts, or at once when the lobby starts a game that
        /// already runs (<see cref="LobbySession.TakeOverNeighbours"/>).
        /// </summary>
        void TakeOverLobbyNeighbours(LobbyStartPlan plan)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || m_State == null)
            {
                return;   // no game here yet: it seats and takes over when it starts (Begin)
            }

            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, m_WorldSeed);
            foreach (byte n in plan.NeighboursToGovern(neighbours.All.Select(x => x.Number)))
            {
                CommandQueue.EnqueueFromRules(new GovernNeighbourCommand(n, true));
            }
        }

        // The neighbours' own governments whose changes go to the timeline (issue #442).
        readonly List<GovernanceState> m_Neighbours = new List<GovernanceState>();

        /// <summary>Follows the changes of the neighbours' own governments too (they start when the lobby seats players in them, or with a load).</summary>
        void FollowNeighbourGovernments()
        {
            if (m_Neighbours.Count == GovernanceSession.NeighbourGovernments.Count)
            {
                return;
            }

            foreach (GovernanceState g in GovernanceSession.NeighbourGovernments.Values)
            {
                if (!m_Neighbours.Contains(g))
                {
                    g.Changed += OnChanged;
                    m_Neighbours.Add(g);
                }
            }
        }

        void Detach()
        {
            if (m_State != null)
            {
                m_State.Changed -= OnChanged;
                m_State.Spoke -= OnSpoke;
            }

            foreach (GovernanceState g in m_Neighbours)
            {
                g.Changed -= OnChanged;
            }

            m_Neighbours.Clear();

            m_State = null;
            m_Ruleset = null;
            m_PlayerWasMayor = null;
        }

        // An event is raised just after it is recorded: the last one of the government that raised it.
        static bool FromLocalGovernment(GovernanceEvent e)
        {
            GovernanceState local = GovernanceSession.Local;
            return local == null || (local.History.Count > 0 && ReferenceEquals(local.History[local.History.Count - 1], e));
        }

        void OnChanged(GovernanceEvent e)
        {
            // Each player hears of their own municipality's government (issue #442): in single player, the only one.
            if (!FromLocalGovernment(e))
            {
                return;
            }

            string text = GovernanceText.Event(e, m_State.Definition, GovernanceSession.LocalPlayer);
            if (text != null)
            {
                Importance importance = e.Player == GovernanceSession.LocalPlayer ? Importance.Notable : Importance.Info;
                NotificationFeed.Post(m_NowMs, NotificationArea.Politics, importance, text, source: "politics");
            }
        }
    }
}
