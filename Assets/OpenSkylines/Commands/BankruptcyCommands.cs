using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Declares the insolvent municipality bankrupt (issue #306): the player
    /// accepts it (from the budget panel or the <c>bankruptcy accept</c>
    /// console command), or politics declared it (the approved copy a
    /// <c>bankruptcy</c> proposal carries, <see cref="ByPolitics"/>). The
    /// budget hands the finances to the state (<see cref="MunicipalBudget.DeclareBankruptcy"/>);
    /// this also sets every municipal tax to its maximum in the rule state the
    /// economy reads, and a scenario still running is lost and goes on as a
    /// sandbox. Refused, with a notification, when the municipality is not
    /// insolvent.
    /// </summary>
    public sealed class DeclareBankruptcyCommand : ISimCommand, IProposalPayload
    {
        /// <summary>Politics declared it (false: the player accepted it).</summary>
        [Net.RulesOnly] public readonly bool ByPolitics;

        /// <summary>Why it was refused, translated, or null when done.</summary>
        public string Error { get; private set; }

        public DeclareBankruptcyCommand(bool byPolitics = false)
        {
            ByPolitics = byPolitics;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            EconomyWorld world = EconomySession.Current;
            Error = world == null ? Translations.T("The economy has not started yet.") : world.Budget.DeclareBankruptcy(world.NowMs, ByPolitics);
            if (Error != null)
            {
                NotificationFeed.Post(world?.NowMs ?? 0, NotificationArea.Finance, Importance.Warning, Translations.T("Not done"), Error, null, "finance");
                return;
            }

            // Taxes at their maximum where the rate lives, so the panels and the economy agree.
            foreach (TaxRate t in world.Budget.Rules.Taxes)
            {
                if (!t.SetByState) new SetTaxRateCommand(t.Id, t.MaxRateBp, t.MinRateBp, t.MaxRateBp, approved: true).Apply(em, tick);
            }

            // Only scenarios can be lost: one still running ends here and play goes on in sandbox.
            if (RulesStateAccess.TryGet(em, out Entity e))
            {
                RulesState state = em.GetComponentData<RulesState>(e);
                bool scenario = GameSetup.Current.Mode == GameMode.Scenario || state.Mode != UnlockMode.AllUnlocked;
                if (scenario && !state.PlayingOn)
                {
                    state.Outcome = ScenarioEnd.OutcomeAfterBankruptcy(state.Outcome, scenario);
                    state.PlayingOn = true;
                    state.Mode = UnlockMode.AllUnlocked;
                    em.SetComponentData(e, state);
                    NotificationFeed.Post(world.NowMs, NotificationArea.General, Importance.Critical,
                        Translations.T("Bankruptcy ends the scenario"), Translations.T("Play goes on in sandbox: everything is unlocked."), null, "scenario");
                }
            }
        }

        // Kept in saved games while its proposal is open (the bankruptcy motion, PoliticsSystem).
        public string PayloadId => "economy.bankruptcy";

        public void WritePayload(BinaryWriter o) => o.Write(ByPolitics);

        [ProposalPayloadReader("economy.bankruptcy")]
        static DeclareBankruptcyCommand ReadPayload(BinaryReader i) => new DeclareBankruptcyCommand(i.ReadBoolean());
    }
}
