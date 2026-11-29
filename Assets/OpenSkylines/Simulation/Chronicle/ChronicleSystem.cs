using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Chronicle;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Disasters;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Chronicle
{
    /// <summary>The running game's chronicle, for the statistics charts and the year in review.</summary>
    public static class ChronicleSession
    {
        public static readonly CityChronicle Current = new CityChronicle();

        /// <summary>Raised when a year ends while playing (not on a load), with its review. Set up by the UI.</summary>
        public static event Action<YearReview> YearEnded;

        internal static void RaiseYearEnded(YearReview review) => YearEnded?.Invoke(review);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Current.Clear();
            YearEnded = null;
        }
    }

    /// <summary>
    /// Keeps <see cref="ChronicleSession"/> (issues #672 and #655): every few
    /// seconds of play it notes the elections held, the disasters that struck
    /// and the policies that changed; big builds come as the budget reports
    /// them; and at the first look of a new year it writes the year's review.
    /// Output only: nothing in the simulation reads the chronicle. Only the
    /// game's own world: a second world (the before and after replay) leaves
    /// it alone.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderLast = true)]
    public sealed partial class ChronicleSystem : SystemBase
    {
        /// <summary>Ticks between looks: five seconds of play. A new calendar day brings one at once.</summary>
        public const int LookEveryTicks = 150;

        EntityQuery m_Clock, m_People, m_Households;

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<SimClock>());
            m_People = GetEntityQuery(ComponentType.ReadOnly<PeopleSingleton>(), ComponentType.ReadOnly<PopulationStats>());
            m_Households = GetEntityQuery(ComponentType.ReadOnly<Household>());
            RequireForUpdate(m_Clock);
            if (World == World.DefaultGameObjectInjectionWorld)
            {
                ChronicleSession.Current.Clear();
                MunicipalBudget.ProjectReported += OnProject;
            }
        }

        protected override void OnDestroy() => MunicipalBudget.ProjectReported -= OnProject;

        // The local municipality's projects only: its own budget paid.
        void OnProject(MunicipalBudget budget, long costCents, string tag)
        {
            if (m_Clock.CalculateEntityCount() != 1) return;
            MunicipalBudget local = GovernanceSession.BudgetOf(GovernanceSession.LocalMunicipality) ?? EconomySession.Current?.HomeBudget;
            if (budget != local) return;
            ChronicleSession.Current.ObserveProject(m_Clock.GetSingleton<SimClock>().CalendarMs, tag, costCents, budget.Rules.StartingCashCents);
        }

        protected override void OnUpdate()
        {
            if (World != World.DefaultGameObjectInjectionWorld) return;
            SimClock clock = m_Clock.GetSingleton<SimClock>();
            if (!clock.StartedNewDay && clock.Tick % LookEveryTicks != 0) return;

            CityChronicle chronicle = ChronicleSession.Current;
            YearReview ended = null;
            byte municipality = GovernanceSession.LocalMunicipality;
            // A joiner who governs a neighbour starts its own chronicle, not the one the snapshot carried.
            if (chronicle.Municipality >= 0 && chronicle.Municipality != municipality) chronicle.Clear();
            chronicle.Municipality = municipality;

            using (GovernanceSession.EnterMunicipality(municipality))
            {
                ObserveEvents(chronicle, clock.CalendarMs);
                ended = ObserveYear(chronicle, clock.CalendarMs);
            }

            if (ended != null) ChronicleSession.RaiseYearEnded(ended);
        }

        static void ObserveEvents(CityChronicle chronicle, long nowMs)
        {
            PoliticsWorld politics = PoliticsSession.Current;
            if (politics != null && politics.Started)
            {
                chronicle.ObserveElections(politics.Elections,
                    id => id >= 0 && id < politics.Parties.Count ? politics.Parties[id].Name : string.Empty);
            }

            DisasterScheduler disasters = DisasterSession.Scheduler;
            if (disasters != null)
            {
                foreach (Disaster d in disasters.History) Observe(chronicle, d);
                foreach (Disaster d in disasters.Active)
                {
                    if (d.Phase != DisasterPhase.Warning) Observe(chronicle, d);
                }
            }

            TerrainMap map = MapSession.Current;
            chronicle.ObservePolicies(PolicySession.Book.All, id => PolicySession.Find(id)?.Name,
                district => map?.Districts.Find(district)?.Name, nowMs);
        }

        static void Observe(CityChronicle chronicle, Disaster d) =>
            chronicle.ObserveDisaster(d.Id, d.Kind != null ? d.Kind.Name : d.KindId, d.ImpactMs);

        YearReview ObserveYear(CityChronicle chronicle, long nowMs)
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null || m_People.CalculateEntityCount() != 1) return null;
            int year = GameCalendar.YearOf(nowMs);
            if (chronicle.YearStart.Year == year) return null;

            PoliticsWorld politics = PoliticsSession.Current;
            var now = new YearFigures
            {
                Year = year,
                CalendarMs = nowMs,
                Residents = m_People.GetSingleton<PopulationStats>().Residents,
                ApprovalBp = politics != null && politics.Started ? politics.ApprovalBp : -1,
            };
            if (!chronicle.ObserveYear(now, out YearFigures start)) return null;

            MunicipalBudget budget = economy.Budget;
            YearReview review = YearReview.Build(start, now, budget.History, budget.BalanceCents, budget.UnlimitedMoney, Districts());
            chronicle.LastReview = review;
            return review;
        }

        // Each district's households and their average satisfaction. A pass over every household, once a year.
        List<DistrictScore> Districts()
        {
            TerrainMap map = MapSession.Current;
            var scores = new List<DistrictScore>();
            if (map == null || map.Districts.Count == 0) return scores;

            var households = new int[256];
            var satisfaction = new long[256];
            m_Households.CompleteDependency();
            using (NativeArray<Household> all = m_Households.ToComponentDataArray<Household>(Allocator.Temp))
            {
                foreach (Household h in all)
                {
                    if (h.IsHomeless) continue;
                    byte d = DistrictLayer.At(map, h.HomePosition.xz);
                    households[d]++;
                    satisfaction[d] += h.Satisfaction;
                }
            }

            foreach (District district in map.Districts.All)
            {
                int count = households[district.Id];
                if (count > 0)
                {
                    scores.Add(new DistrictScore { Name = district.Name, Households = count, Satisfaction = (int)(satisfaction[district.Id] / count) });
                }
            }

            return scores;
        }
    }

    /// <summary>
    /// Saves <see cref="ChronicleSession"/>. Of this machine's municipality, so
    /// a multiplayer game never hashes it (<c>DesyncHashPlan.LocalOnly</c>). A
    /// save from before starts with none: the elections, the disasters the
    /// scheduler remembers and the policies in force are marked again at the
    /// first look.
    /// </summary>
    [SaveSection]
    public sealed class ChronicleSaveSection : SaveSection
    {
        public const string SectionId = "statistics.chronicle";

        public override string Id => SectionId;
        public override int Version => CityChronicle.Layout;

        public override void Write(SaveWriter w) => ChronicleSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => ChronicleSession.Current.Read(r.In);

        public override void ReadMissing(SaveReader reader) => ChronicleSession.Current.Clear();
    }
}
