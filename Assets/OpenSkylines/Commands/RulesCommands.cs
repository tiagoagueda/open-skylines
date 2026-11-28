using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using Unity.Collections;
using Unity.Entities;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Starts the rule state of a game: sandbox (everything unlocked) or a
    /// scenario that locks some features until its unlock rules are met.
    /// Issued once when a game starts, so a replay sets the same state.
    /// </summary>
    public sealed class BeginRulesCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("LockedFeatures", LockedFeatures);

        public readonly UnlockMode Mode;
        public readonly IReadOnlyList<string> LockedFeatures;

        public BeginRulesCommand(UnlockMode mode, IReadOnlyList<string> lockedFeatures = null)
        {
            Mode = mode;
            LockedFeatures = lockedFeatures ?? Array.Empty<string>();
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity e = RulesStateAccess.GetOrCreate(em);
            em.SetComponentData(e, new RulesState { Mode = Mode, Outcome = ScenarioOutcome.Running });
            em.GetBuffer<UnlockedFeature>(e).Clear();
            em.GetBuffer<ObjectiveResult>(e).Clear();
            DynamicBuffer<LockedFeature> locked = em.GetBuffer<LockedFeature>(e);
            locked.Clear();
            foreach (string id in LockedFeatures)
            {
                locked.Add(new LockedFeature { Id = new FixedString64Bytes(id) });
            }
        }
    }

    /// <summary>Unlocks a feature the scenario had locked. Unlocking twice, or something never locked, does nothing.</summary>
    public sealed class UnlockFeatureCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("FeatureId", FeatureId);

        public readonly string FeatureId;
        public readonly string Message;

        public UnlockFeatureCommand(string featureId, string message = null)
        {
            FeatureId = featureId ?? throw new ArgumentNullException(nameof(featureId));
            Message = message;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity e = RulesStateAccess.GetOrCreate(em);
            if (RulesStateAccess.IsUnlocked(em, FeatureId))
            {
                return;
            }

            long now = RulesCommandUtil.CalendarMs(em);
            em.GetBuffer<UnlockedFeature>(e).Add(new UnlockedFeature { Id = new FixedString64Bytes(FeatureId), CalendarMs = now });
            NotificationFeed.Post(now, NotificationArea.General, Importance.Notable, Message ?? Translations.T("Unlocked: {0}", FeatureId), source: "scenario");
        }
    }

    /// <summary>Records that a scenario objective was met or failed, and the scenario's outcome when that settles it.</summary>
    public sealed class ObjectiveResultCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("ObjectiveId", ObjectiveId);

        public readonly string ObjectiveId;
        public readonly bool Failed;
        public readonly ScenarioOutcome OutcomeAfter;
        public readonly string Message;

        public ObjectiveResultCommand(string objectiveId, bool failed, ScenarioOutcome outcomeAfter, string message = null)
        {
            ObjectiveId = objectiveId ?? throw new ArgumentNullException(nameof(objectiveId));
            Failed = failed;
            OutcomeAfter = outcomeAfter;
            Message = message;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity e = RulesStateAccess.GetOrCreate(em);
            if (RulesStateAccess.HasObjective(em, ObjectiveId, out _))
            {
                return;
            }

            long now = RulesCommandUtil.CalendarMs(em);
            em.GetBuffer<ObjectiveResult>(e).Add(new ObjectiveResult { Id = new FixedString64Bytes(ObjectiveId), CalendarMs = now, Failed = Failed });
            RulesState state = em.GetComponentData<RulesState>(e);
            if (state.Outcome == ScenarioOutcome.Running)
            {
                state.Outcome = OutcomeAfter;
                em.SetComponentData(e, state);
            }

            if (Message != null)
            {
                NotificationFeed.Post(now, NotificationArea.General, Failed ? Importance.Critical : Importance.Notable, Message, source: "scenario");
            }
        }
    }

    /// <summary>
    /// The player chose to keep playing a scenario that is won or lost:
    /// records it so the question is not asked again, and sets the unlock
    /// mode play goes on with (<see cref="ScenarioEnd.ModeAfterPlayingOn"/>,
    /// worked out where the command is built). Does nothing while the
    /// scenario still runs or once play already goes on.
    /// </summary>
    public sealed class PlayOnAfterScenarioCommand : ISimCommand
    {
        public readonly UnlockMode Mode;

        public PlayOnAfterScenarioCommand(UnlockMode mode)
        {
            Mode = mode;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            if (!RulesStateAccess.TryGet(em, out Entity e))
            {
                return;
            }

            RulesState state = em.GetComponentData<RulesState>(e);
            if (!ScenarioEnd.ShouldAsk(state.Outcome, state.PlayingOn))
            {
                return;
            }

            bool toSandbox = state.Mode != UnlockMode.AllUnlocked && Mode == UnlockMode.AllUnlocked;
            state.PlayingOn = true;
            state.Mode = Mode;
            em.SetComponentData(e, state);
            NotificationFeed.Post(RulesCommandUtil.CalendarMs(em), NotificationArea.General, Importance.Info,
                toSandbox ? Translations.T("Playing on in sandbox: everything is unlocked.") : Translations.T("Playing on under the scenario's rules."),
                source: "scenario");
        }
    }

    /// <summary>
    /// Sets a municipal tax rate. The ruleset's range is checked where the
    /// command is built (the tax tool or a script) and again here, so a
    /// stale command can never apply an out-of-range rate.
    ///
    /// While politics runs, a player's change goes through it first: if the
    /// ruleset wants the assembly to vote on tax rates, the command becomes
    /// a proposal and its approved copy is applied once the vote passes.
    /// Scripts (the rules themselves) and approved copies apply at once.
    ///
    /// A tax the state sets (VAT, the state's income tax) needs
    /// <c>state.taxes</c> instead of <c>finance.taxes</c> and is refused
    /// outside god mode by the command itself, so a game without governance
    /// keeps the rule; the state's own change goes to no municipal vote
    /// (issue #329).
    /// </summary>
    public sealed class SetTaxRateCommand : ISimCommand, IProposalPayload, IGovernedCommand, IValidatedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("TaxId", TaxId);

        static Core.Economy.IFiscalRules FiscalRules => Core.Economy.EconomySession.Current?.Budget?.Rules;

        /// <summary>True when the economy in force has the state set this tax.</summary>
        public bool StateTax => Core.Economy.MunicipalBudget.IsStateTax(FiscalRules, TaxId);

        public string Permission => Core.Economy.MunicipalBudget.TaxPermission(FiscalRules, TaxId);

        public readonly string TaxId;
        public readonly int RateBp;
        public readonly int MinRateBp;
        public readonly int MaxRateBp;

        /// <summary>Already approved (by politics, or because a script set it): apply without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        public SetTaxRateCommand(string taxId, int rateBp, int minRateBp, int maxRateBp, bool approved = false)
        {
            TaxId = taxId ?? throw new ArgumentNullException(nameof(taxId));
            RateBp = rateBp;
            MinRateBp = minRateBp;
            MaxRateBp = maxRateBp;
            Approved = approved;
        }

        /// <summary>
        /// The bounds the rate must keep to: the economy's rules for the tax
        /// when they know it, whatever the command says (issue #499: a peer
        /// sends <see cref="MinRateBp"/> and <see cref="MaxRateBp"/> too), and
        /// the command's own only when no rules know the tax.
        /// </summary>
        public (int min, int max) Bounds()
        {
            System.Collections.Generic.IReadOnlyList<Core.Economy.TaxRate> taxes = FiscalRules?.Taxes;
            if (taxes != null)
            {
                foreach (Core.Economy.TaxRate t in taxes)
                {
                    if (t.Id == TaxId) return (t.MinRateBp, t.MaxRateBp);
                }
            }

            return (MinRateBp, MaxRateBp);
        }

        public void Apply(EntityManager em, ulong tick)
        {
            (int min, int max) = Bounds();
            if (RateBp < min || RateBp > max)
            {
                return;
            }

            // The state's taxes are god mode's only (issue #329).
            bool stateTax = StateTax;
            if (stateTax && !Core.Economy.MunicipalBudget.GodMode)
            {
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(em), NotificationArea.Finance, Importance.Warning, Translations.T("Not done"),
                    Translations.T("The state sets this rate."), null, "finance");
                return;
            }

            // Under the state's recovery programme after a bankruptcy, municipal taxes stay at their maximum (issue #306).
            if (Core.Economy.EconomySession.Current?.Budget is Core.Economy.MunicipalBudget budget && RateBp < budget.TaxFloorBp(TaxId))
            {
                NotificationFeed.Post(RulesCommandUtil.CalendarMs(em), NotificationArea.Finance, Importance.Warning, Translations.T("Not done"),
                    Translations.T("Under the state's recovery programme municipal taxes stay at their maximum."), null, "finance");
                return;
            }

            // The state decides its own rates: no municipal vote.
            if (!Approved && !stateTax && PoliticsSession.Current != null && !PoliticalGate.TaxRate(em, this))
            {
                return;
            }

            // A neighbour governed by players sets its own budget's rate, not the main municipality's (issue #442).
            if (Core.Economy.BudgetScope.Override is Core.Economy.MunicipalBudget own)
            {
                own.SetTaxRate(TaxId, RateBp);
                return;
            }

            Entity e = RulesStateAccess.GetOrCreate(em);
            DynamicBuffer<TaxRateSetting> rates = em.GetBuffer<TaxRateSetting>(e);
            var id = new FixedString64Bytes(TaxId);
            for (int i = 0; i < rates.Length; i++)
            {
                if (rates[i].TaxId == id)
                {
                    rates[i] = new TaxRateSetting { TaxId = id, RateBp = RateBp };
                    return;
                }
            }

            rates.Add(new TaxRateSetting { TaxId = id, RateBp = RateBp });
        }

        public SetTaxRateCommand AsApproved() => new SetTaxRateCommand(TaxId, RateBp, MinRateBp, MaxRateBp, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.TaxRate).
        public string PayloadId => "rules.tax_rate";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(TaxId);
            o.Write(RateBp);
            o.Write(MinRateBp);
            o.Write(MaxRateBp);
            o.Write(Approved);
        }

        [ProposalPayloadReader("rules.tax_rate")]
        static SetTaxRateCommand ReadPayload(BinaryReader i) =>
            new SetTaxRateCommand(i.ReadString(), i.ReadInt32(), i.ReadInt32(), i.ReadInt32(), i.ReadBoolean());
    }

    /// <summary>A message on the notification timeline from a ruleset or scenario script.</summary>
    public sealed class PostNotificationCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("Title", Title);

        public readonly Importance Importance;
        public readonly NotificationArea Area;
        public readonly string Title;
        public readonly string Body;
        public readonly string Source;

        public PostNotificationCommand(Importance importance, NotificationArea area, string title, string body, string source)
        {
            Importance = importance;
            Area = area;
            Title = title ?? throw new ArgumentNullException(nameof(title));
            Body = body;
            Source = source;
        }

        public void Apply(EntityManager em, ulong tick) =>
            NotificationFeed.Post(RulesCommandUtil.CalendarMs(em), Area, Importance, Title, Body, source: Source);
    }

    static class RulesCommandUtil
    {
        public static long CalendarMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }
    }
}
