using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Runs the politics of the game: starts it on the first tick once a
    /// ruleset is in force, steps it once per calendar day after the
    /// ruleset's and scenario's hooks, posts its news to the notification
    /// timeline and carries out what it enacts (as commands, applied at the
    /// start of the next tick like a player's).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ScenarioSystem))]
    public partial class PoliticsSystem : SystemBase
    {
        /// <summary>Households the stand-in electorate invents while no people model provides them.</summary>
        public const int StandInHouseholds = 1500;

        RulesetPolitics m_Rules;
        PoliticsWorld m_World;
        long m_LastCalendarMs;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnDestroy()
        {
            RuleStats.Unregister("approval");
            Detach();
            PoliticsSession.EndGame();
        }

        protected override void OnUpdate()
        {
            Ruleset rules = Rules.Current;
            if (rules == null)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (m_World == null || m_Rules.Ruleset != rules || PoliticsSession.Current != m_World)
            {
                Begin(rules, clock);
            }

            m_Rules.Clock = clock;
            m_LastCalendarMs = clock.CalendarMs;
            if (!m_World.Started || m_World.Day < clock.DayNumber)
            {
                m_World.StepDay(clock.CalendarMs);
                MoveBankruptcy(clock.CalendarMs);
            }
        }

        /// <summary>
        /// An insolvent municipality the player has not taken into bankruptcy:
        /// after a while the opposition (or an AI mayor) moves to declare it
        /// (issue #306). The motion goes through politics like any decision; its
        /// approved copy declares it. Once a year at most.
        /// </summary>
        void MoveBankruptcy(long calendarMs)
        {
            OpenSkylines.Core.Economy.MunicipalBudget budget = OpenSkylines.Core.Economy.EconomySession.Current?.Budget;
            if (budget == null || !budget.BankruptcyMotionDue(calendarMs) || !(m_World.BankruptcyMover() is int sponsor))
            {
                return;
            }

            budget.NoteBankruptcyMotion(calendarMs);
            var declare = new DeclareBankruptcyCommand(byPolitics: true);
            if (PoliticsSession.Gate(PlayerRequests.Bankruptcy(sponsor, budget.DebtCents, declare), out _))
            {
                CommandQueue.EnqueueFromRules(declare);
            }
        }

        void Begin(Ruleset rules, in SimClock clock)
        {
            Detach();
            m_Rules = new RulesetPolitics(rules) { Clock = clock, Municipality = MapSession.Name ?? string.Empty };
            EntityManager em = EntityManager;
            PoliticsServices services = PoliticsSession.Services;
            if (services.Voters is StubVoters stub)
            {
                stub.Seed = clock.WorldSeed;
                stub.Count = () => RuleStats.Has("households") ? (int)RuleStats.Read("households") : StandInHouseholds;
            }

            if (services.City is StubCity city)
            {
                city.Money = () => RuleStats.Read("money");
                city.Debt = () => RuleStats.Read("debt");
                city.Unemployment = () => RuleStats.Has("unemployment_rate") ? (int)RuleStats.Read("unemployment_rate") : 700;
                city.Tax = id => RulesStateAccess.TaxRateBp(em, id, rules.Tax(id)?.DefaultRateBp ?? 0);
            }

            // A loaded game rebuilds its saved politics; a new one starts fresh.
            m_World = PoliticsSession.Start(m_Rules, clock.WorldSeed, clock.CalendarMs);
            m_World.PlayerKeepsOffice = GameSetup.Current.Has(Cheats.TakeMunicipalityWithoutElection);
            m_World.PlayerActsAsState = Rules.GodMode;
            m_World.News.Published += OnNews;
            m_World.Enacted += OnEnacted;
            foreach (string warning in m_World.LoadWarnings)
            {
                // A proposal's decision the save kept but nothing loaded can read (a mod was removed).
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Warning, warning, source: "politics");
            }

            RuleStats.Register("approval", StatUnit.ShareBp, () => PoliticsSession.Current?.ApprovalBp ?? 0);
        }

        void Detach()
        {
            if (m_World == null)
            {
                return;
            }

            m_World.News.Published -= OnNews;
            m_World.Enacted -= OnEnacted;
            m_World = null;
        }

        void OnNews(NewsItem n)
        {
            NotificationArea area = n.Kind == NewsKind.Citizens ? NotificationArea.Citizens : NotificationArea.Politics;
            Importance importance = n.Importance >= 3 ? Importance.Critical : n.Importance == 2 ? Importance.Warning : n.Importance == 1 ? Importance.Notable : Importance.Info;
            NotificationFeed.Post(m_LastCalendarMs, area, importance, n.Text(), source: "politics");
        }

        /// <summary>
        /// Carries out a decision politics approved: the requester's own command
        /// (kept in saved games, see <see cref="IProposalPayload"/>), or else what
        /// an AI mayor or a motion decided, from its effect. Never both.
        /// </summary>
        void OnEnacted(Proposal p)
        {
            if (p.Payload is ISimCommand command)
            {
                CommandQueue.EnqueueFromRules(command);
                return;
            }

            if (p.Effect.Kind == Decisions.TaxRate && Rules.Current?.Tax(p.Effect.Target) is TaxRule tax && tax.MunicipalitySetsRate)
            {
                CommandQueue.EnqueueFromRules(new SetTaxRateCommand(tax.Id, (int)p.Effect.Value, tax.MinRateBp, tax.MaxRateBp, approved: true));
            }

            // A loan or fee whose command a save could not bring back (its reader is gone): its effect is still there.
            if (p.Effect.Kind == Decisions.Loan && int.TryParse(p.Effect.Target, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int years))
            {
                CommandQueue.EnqueueFromRules(new TakeLoanCommand(p.Effect.Value, years, approved: true));
            }

            if (p.Effect.Kind == Decisions.Fees && p.Effect.Target != null)
            {
                CommandQueue.EnqueueFromRules(new SetFeeCommand(p.Effect.Target, p.Effect.Value, approved: true));
            }

            if (p.Effect.Kind == Decisions.Budget && OpenSkylines.Core.Economy.Departments.Parse(p.Effect.Target) is int[] shares)
            {
                CommandQueue.EnqueueFromRules(new SetBudgetSharesCommand(shares, approved: true));
            }

            // A bankruptcy motion whose command a save could not bring back.
            if (p.Effect.Kind == Decisions.Bankruptcy)
            {
                CommandQueue.EnqueueFromRules(new DeclareBankruptcyCommand(byPolitics: true));
            }
        }
    }
}
