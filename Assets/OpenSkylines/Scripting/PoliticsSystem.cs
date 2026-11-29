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
            // The electorate is the city's own households (issue #314): the stand-in, and a
            // directory left from an earlier game's world, give way to this world's people.
            // A mod that plugged in voters of its own keeps them.
            if (services.Voters is StubVoters || (services.Voters is OpenSkylines.Simulation.People.PeopleVoters old && old.World != World))
            {
                services.Voters = new OpenSkylines.Simulation.People.PeopleVoters(World);
            }

            if (services.City is StubCity city)
            {
                city.Money = () => RuleStats.Read("money");
                city.Debt = () => RuleStats.Read("debt");
                city.Unemployment = () => RuleStats.Has("unemployment_rate") ? (int)RuleStats.Read("unemployment_rate") : 700;
                city.Tax = id => RulesStateAccess.TaxRateBp(em, id, rules.Tax(id)?.DefaultRateBp ?? 0);
            }

            // Residents feel the policies in force where they live (issue #318).
            services.Policies ??= new OpenSkylines.Core.Politics.Policies.PolicyOpinion(at =>
            {
                if (!MapSession.HasMap) return 0;
                byte d = OpenSkylines.Core.Terrain.Layers.DistrictLayer.At(MapSession.Current, new Unity.Mathematics.float2(at.X, at.Z));
                return MapSession.Current.Districts.Contains(d) ? d : (byte)0;
            });

            // A loaded game rebuilds its saved politics; a new one starts fresh.
            m_World = PoliticsSession.Start(m_Rules, clock.WorldSeed, clock.CalendarMs);
            m_World.PlayerKeepsOffice = GameSetup.Current.Has(Cheats.TakeMunicipalityWithoutElection);
            m_World.PlayerActsAsState = Rules.GodMode;
            m_World.News.Published += OnNews;
            m_World.Enacted += OnEnacted;
            m_World.Settled += OnSettled;
            m_World.LobbyGranted += OnLobbyGranted;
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
            m_World.Settled -= OnSettled;
            m_World.LobbyGranted -= OnLobbyGranted;
            m_World = null;
        }

        /// <summary>A refused extraction permit gets a notice of its own, where it was asked for (issue #614; a grant's is the command's).</summary>
        void OnSettled(Proposal p)
        {
            if (Core.Geology.ExtractionPermits.RefusedNotice(p) is LocalText refused)
            {
                Unity.Mathematics.float3? at = p.HasLocation && MapSession.HasMap
                    ? new Unity.Mathematics.float3(p.Location.X, MapSession.GroundHeight(p.Location.X, p.Location.Z), p.Location.Z)
                    : (Unity.Mathematics.float3?)null;
                NotificationFeed.Post(m_LastCalendarMs, NotificationArea.Politics, Importance.Warning, refused, location: at, source: "politics");
            }
        }

        void OnNews(NewsItem n)
        {
            if (n.Importance < 0)
            {
                return;   // a quiet copy of a story for a second party (a defector's new party): it moves opinion only
            }

            NotificationArea area = n.Kind == NewsKind.Citizens ? NotificationArea.Citizens : NotificationArea.Politics;
            Importance importance = n.Importance >= 3 ? Importance.Critical : n.Importance == 2 ? Importance.Warning : n.Importance == 1 ? Importance.Notable : Importance.Info;
            // As LocalText: shown translated, and kept with its English headline and values (#513).
            // The campaign opening and the result (not the smaller election stories) can pause the game (issue #709).
            AlertKind alert = n.Kind == NewsKind.Election && n.Importance >= 2 ? AlertKind.Election : AlertKind.None;
            NotificationFeed.Post(m_LastCalendarMs, area, importance, new LocalText(n.Headline, n.Args), source: "politics", alert: alert);
        }

        /// <summary>
        /// The state granted a request of the mayor's (issue #325): it builds the
        /// works (the request's command, from the rules) and the city pays the
        /// share it offered; co-funding is paid as a grant the city must match
        /// with its own projects by the deadline, or pay back.
        /// </summary>
        void OnLobbyGranted(LobbyRequest r)
        {
            if (r.Payload is IStateWork work)
            {
                work.RequestId = r.Id;   // to settle what it really costs once built (issue #579)
            }

            if (r.Payload is ISimCommand command)
            {
                CommandQueue.EnqueueFromRules(command);
            }

            OpenSkylines.Core.Economy.EconomyWorld economy = OpenSkylines.Core.Economy.EconomySession.Current;
            if (economy == null)
            {
                return;
            }

            if (r.CityShareCents > 0)
            {
                economy.Budget.Pay("cofunding:state_works", r.CityShareCents);
            }

            if (r.Kind == LobbyKind.Funding)
            {
                economy.Budget.AwardGrant(new OpenSkylines.Core.Economy.GrantRule
                {
                    Id = "state_" + r.Target,
                    Name = PoliticsWorld.FundingName(r.Target),
                    AmountCents = r.CostCents,
                    CoFundingBp = r.CityShareBp,
                    DeadlineMonths = PoliticsWorld.FundingDeadlineMonths,
                    Requires = r.Target,
                }, economy.NowMs);
            }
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

            // A policy whose command a save could not bring back (issue #318).
            if (p.Effect.Kind == OpenSkylines.Core.Politics.Policies.PolicyRequests.EffectKind
                && OpenSkylines.Core.Politics.Policies.PolicyRequests.ParseEffectTarget(p.Effect.Target, out bool enact, out string policyId, out byte district))
            {
                CommandQueue.EnqueueFromRules(enact
                    ? new EnactPolicyCommand(policyId, district, (int)p.Effect.Value, approved: true)
                    : (ISimCommand)new RepealPolicyCommand(policyId, district, approved: true));
            }

            // A bankruptcy motion whose command a save could not bring back.
            if (p.Effect.Kind == Decisions.Bankruptcy)
            {
                CommandQueue.EnqueueFromRules(new DeclareBankruptcyCommand(byPolitics: true));
            }

            // A merger whose command a save could not bring back (issue #337); an annexation's area is only in its command.
            if (p.Effect.Kind == Decisions.Merger && p.Effect.Value > 0 && p.Effect.Value <= byte.MaxValue)
            {
                CommandQueue.EnqueueFromRules(new MergeNeighbourCommand((byte)p.Effect.Value, approved: true));
            }
        }
    }
}
