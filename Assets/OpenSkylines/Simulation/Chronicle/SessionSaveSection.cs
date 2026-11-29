using OpenSkylines.Core;
using OpenSkylines.Core.Chronicle;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Simulation.Chronicle
{
    /// <summary>
    /// The running game's session of play (issue #804), for the summary shown
    /// on loading. Nothing in the simulation reads it.
    /// </summary>
    public static class PlaySession
    {
        public static readonly SessionLog Current = new SessionLog();

        /// <summary>
        /// The city's figures now, for this machine's municipality; unset until
        /// the city has its clock, people and economy (a new game's first tick).
        /// </summary>
        public static SessionMark MarkNow(EntityManager em)
        {
            using EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            using EntityQuery people = em.CreateEntityQuery(ComponentType.ReadOnly<PeopleSingleton>(), ComponentType.ReadOnly<PopulationStats>());
            EconomyWorld economy = EconomySession.Current;
            if (economy == null || !clocks.TryGetSingleton(out SimClock clock) || people.CalculateEntityCount() != 1) return default;

            byte municipality = GovernanceSession.LocalMunicipality;
            MunicipalBudget budget = GovernanceSession.BudgetOf(municipality) ?? economy.HomeBudget;
            int approval;
            using (GovernanceSession.EnterMunicipality(municipality))
            {
                PoliticsWorld politics = PoliticsSession.Current;
                approval = politics != null && politics.Started ? politics.ApprovalBp : -1;
            }

            return new SessionMark
            {
                Set = true,
                CalendarMs = clock.CalendarMs,
                Residents = people.GetSingleton<PopulationStats>().Residents,
                BalanceCents = budget.BalanceCents,
                UnlimitedMoney = budget.UnlimitedMoney,
                ApprovalBp = approval,
            };
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current.Clear();
    }

    /// <summary>
    /// Saves where the last session of play began (<see cref="SessionLog.ToSave"/>).
    /// Of this machine's play, so a multiplayer game never hashes it
    /// (<c>DesyncHashPlan.LocalOnly</c>). A save from before has none, and its
    /// first load shows no summary.
    /// </summary>
    [SaveSection]
    public sealed class PlaySessionSaveSection : SaveSection
    {
        public const string SectionId = "statistics.session";

        public override string Id => SectionId;
        public override int Version => 1;

        public override void Write(SaveWriter w)
        {
            using EntityQuery clocks = w.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = clocks.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            PlaySession.Current.ToSave(now).Write(w.Out);
        }

        public override void Read(SaveReader r) => PlaySession.Current.Load(SessionMark.Read(r.In));

        public override void ReadMissing(SaveReader reader) => PlaySession.Current.Clear();
    }
}
