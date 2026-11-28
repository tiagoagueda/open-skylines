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
        }

        protected override void OnDestroy()
        {
            if (LobbySession.TakeOverNeighbours == (System.Action<LobbyStartPlan>)TakeOverLobbyNeighbours)
            {
                LobbySession.TakeOverNeighbours = null;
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
                ActInOfficesRunByTheGame(politics);
            }
        }

        /// <summary>The game's monthly duties in the offices it runs, as commands of <see cref="GovernanceActors.Ai"/>, checked like a player's.</summary>
        void ActInOfficesRunByTheGame(PoliticsWorld politics)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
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
            foreach (OfficeAiAction a in OfficeAi.Plan(m_State, treasury))
            {
                switch (a.Duty)
                {
                    case OfficeDuty.TakeLoan:
                        CommandQueue.Enqueue(new TakeLoanCommand(a.AmountCents, a.Years), GovernanceActors.Ai);
                        break;
                    case OfficeDuty.RepayLoan:
                        CommandQueue.Enqueue(new RepayLoanCommand(a.LoanId), GovernanceActors.Ai);
                        break;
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

        void Detach()
        {
            if (m_State != null)
            {
                m_State.Changed -= OnChanged;
                m_State.Spoke -= OnSpoke;
            }

            m_State = null;
            m_Ruleset = null;
            m_PlayerWasMayor = null;
        }

        void OnChanged(GovernanceEvent e)
        {
            string text = GovernanceText.Event(e, m_State.Definition, GovernanceSession.LocalPlayer);
            if (text != null)
            {
                Importance importance = e.Player == GovernanceSession.LocalPlayer ? Importance.Notable : Importance.Info;
                NotificationFeed.Post(m_NowMs, NotificationArea.Politics, importance, text, source: "politics");
            }
        }
    }
}
