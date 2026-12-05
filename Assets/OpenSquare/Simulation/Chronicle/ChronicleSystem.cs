using System;
using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Chronicle;
using OpenSquare.Core.Disasters;
using OpenSquare.Core.Districts;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.People;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Politics.Policies;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Simulation.Disasters;
using OpenSquare.Simulation.People;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Chronicle
{
    /// <summary>The running game's chronicle, for the statistics charts and the year in review.</summary>
    public static class ChronicleSession
    {
        public static readonly CityChronicle Current = new CityChronicle();

        /// <summary>Raised when a year ends while playing (not on a load), with its review. Set up by the UI.</summary>
        public static event Action<YearReview> YearEnded;

        internal static void RaiseYearEnded(YearReview review) => YearEnded?.Invoke(review);

        /// <summary>
        /// Raised when a big project opens (issue #762), with where it is when
        /// that is known. Set up by the UI; output only, from inside a tick.
        /// </summary>
        public static event Action<ProjectOpening, float3?> ProjectOpened;

        internal static void RaiseProjectOpened(ProjectOpening opening, float3? place) => ProjectOpened?.Invoke(opening, place);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Current.Clear();
            YearEnded = null;
            ProjectOpened = null;
        }
    }

    /// <summary>
    /// Keeps <see cref="ChronicleSession"/> (issues #672 and #655): every few
    /// seconds of play it notes the elections held, the disasters that struck
    /// and the policies that changed; big builds come as the budget reports
    /// them; and at the first look of a new year it writes the year's review.
    /// It also gives a big project its opening ceremony once it is built
    /// (issue #762) and puts each public holiday in the news (issue #760).
    /// Output only: nothing in the simulation reads the chronicle. Only the
    /// game's own world: a second world (the before and after replay) leaves
    /// it alone.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderLast = true)]
    public sealed partial class ChronicleSystem : SystemBase
    {
        /// <summary>Ticks between looks: five seconds of play. A new calendar day brings one at once.</summary>
        public const int LookEveryTicks = 150;

        /// <summary>Ticks between looks at the openings waiting: one second of play.</summary>
        public const int OpeningEveryTicks = 30;

        EntityQuery m_Clock, m_People, m_Households, m_Works, m_Tunnels;

        // The road segments a waiting opening was last seen building: all gone means it was pulled down. Found again after a load.
        readonly Dictionary<ProjectOpening, List<Entity>> m_Building = new Dictionary<ProjectOpening, List<Entity>>();

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(ComponentType.ReadOnly<SimClock>());
            m_People = GetEntityQuery(ComponentType.ReadOnly<PeopleSingleton>(), ComponentType.ReadOnly<PopulationStats>());
            m_Households = GetEntityQuery(ComponentType.ReadOnly<Household>());
            m_Works = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadWorks>());
            m_Tunnels = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            RequireForUpdate(m_Clock);
            if (World == World.DefaultGameObjectInjectionWorld)
            {
                ChronicleSession.Current.Clear();
                MunicipalBudget.ProjectReported += OnProject;
            }
        }

        protected override void OnDestroy() => MunicipalBudget.ProjectReported -= OnProject;

        // The local municipality's projects only: its own budget paid.
        void OnProject(MunicipalBudget budget, long costCents, string tag, ProjectSite site)
        {
            if (m_Clock.CalculateEntityCount() != 1) return;
            MunicipalBudget local = GovernanceSession.BudgetOf(GovernanceSession.LocalMunicipality) ?? EconomySession.Current?.HomeBudget;
            if (budget != local) return;
            ChronicleSession.Current.ObserveProject(m_Clock.GetSingleton<SimClock>().CalendarMs, tag, costCents, budget.Rules.StartingCashCents,
                site.Name, site.X, site.Z);
        }

        // Each waiting project that nothing is still building opens, with its news and its ceremony.
        void LookAtOpenings(CityChronicle chronicle, long nowMs)
        {
            if (chronicle.WaitingOpenings.Count == 0)
            {
                m_Building.Clear();
                return;
            }

            foreach (ProjectOpening opening in new List<ProjectOpening>(chronicle.WaitingOpenings))
            {
                if (StillBuilding(opening)) continue;
                if (m_Building.TryGetValue(opening, out List<Entity> seen))
                {
                    m_Building.Remove(opening);
                    if (!AnyStands(seen))
                    {
                        chronicle.CancelOpening(opening);
                        continue;
                    }
                }

                if (chronicle.Open(opening, nowMs)) Announce(opening, nowMs);
            }
        }

        // Roads and tracks open when the works that started as they were paid for are done,
        // tunnels being dug among them (#829: a tunnel's works end later than its road's).
        bool StillBuilding(ProjectOpening opening)
        {
            if (opening.Tag != ProjectTags.Roads && opening.Tag != ProjectTags.Transport) return false;
            m_Works.CompleteDependency();
            List<Entity> building = null;
            Entity first = Entity.Null;
            using (NativeArray<Entity> entities = m_Works.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    RoadWorks works = EntityManager.GetComponentData<RoadWorks>(e);
                    if (works.StartMs != opening.PaidMs || (works.Kind != RoadWorksKind.Construction && works.Kind != RoadWorksKind.Rebuild)) continue;
                    (building ??= new List<Entity>()).Add(e);
                    if (first == Entity.Null || e.Index < first.Index) first = e;
                }
            }

            m_Tunnels.CompleteDependency();
            using (NativeArray<Entity> tunnels = m_Tunnels.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in tunnels)
                {
                    RoadTunnel tunnel = EntityManager.GetComponentData<RoadTunnel>(e);
                    if (!tunnel.UnderConstruction || tunnel.WorksStartMs != opening.PaidMs) continue;
                    building ??= new List<Entity>();
                    if (!building.Contains(e)) building.Add(e);
                    if (first == Entity.Null || e.Index < first.Index) first = e;
                }
            }

            // A tunnel dug as it was paid for is still being dug while its works run (RoadTunnel.UnderConstruction).
            m_Tunnels.CompleteDependency();
            using NativeArray<Entity> tunnels = m_Tunnels.ToEntityArray(Allocator.Temp);
            foreach (Entity e in tunnels)
            {
                RoadTunnel tunnel = EntityManager.GetComponentData<RoadTunnel>(e);
                if (!tunnel.UnderConstruction || tunnel.WorksStartMs != opening.PaidMs) continue;
                (building ??= new List<Entity>()).Add(e);
                if (first == Entity.Null || e.Index < first.Index) first = e;
            }

            if (building == null) return false;
            m_Building[opening] = building;
            if (!opening.HasPlace)
            {
                float3 middle = EntityManager.GetComponentData<RoadSegment>(first).Curve.Position(0.5f);
                opening.X = middle.x;
                opening.Z = middle.z;
            }

            return true;
        }

        bool AnyStands(List<Entity> segments)
        {
            foreach (Entity e in segments)
            {
                if (EntityManager.Exists(e) && EntityManager.HasComponent<RoadSegment>(e)) return true;
            }

            return false;
        }

        static void Announce(ProjectOpening opening, long nowMs)
        {
            float3? place = null;
            if (opening.HasPlace) place = new float3(opening.X, MapSession.GroundHeight(opening.X, opening.Z), opening.Z);
            NotificationArea area = opening.Tag == ProjectTags.Roads || opening.Tag == ProjectTags.Transport ? NotificationArea.Transport
                : opening.Tag == ProjectTags.Utilities ? NotificationArea.Utilities
                : opening.Tag == ProjectTags.Services ? NotificationArea.Services
                : NotificationArea.General;
            NotificationFeed.Post(nowMs, area, Importance.Notable, new LocalText("Opening ceremony: {0}", new LocalText(opening.EnglishTitle)),
                Translations.T("The ribbon is cut and people come to see it open."), place);
            ChronicleSession.RaiseProjectOpened(opening, place);
        }

        // A public holiday is news the morning it begins.
        static void TellHoliday(in SimClock clock)
        {
            PublicHoliday holiday = PublicHolidayCalendar.Current.On((int)clock.DayNumber);
            if (holiday == null) return;
            NotificationFeed.Post(clock.CalendarMs, NotificationArea.Citizens, Importance.Notable,
                new LocalText("Public holiday: {0}", new LocalText(holiday.Name)),
                holiday.Festival
                    ? Translations.T("Schools are closed and the city celebrates: expect busy streets into the night.")
                    : Translations.T("Schools are closed, most people have the day off and public transport runs its Sunday timetable."));
        }

        protected override void OnUpdate()
        {
            if (World != World.DefaultGameObjectInjectionWorld) return;
            SimClock clock = m_Clock.GetSingleton<SimClock>();
            CityChronicle chronicle = ChronicleSession.Current;
            if (clock.StartedNewDay) TellHoliday(clock);
            if (clock.StartedNewDay || clock.Tick % OpeningEveryTicks == 0) LookAtOpenings(chronicle, clock.CalendarMs);
            if (!clock.StartedNewDay && clock.Tick % LookEveryTicks != 0) return;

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
            CountObjectives(out int met, out int missed);
            review.SetObjectives(met, missed);
            chronicle.RecordReview(review);
            return review;
        }

        // The scenario's objectives settled so far, met and missed (none in a sandbox game).
        void CountObjectives(out int met, out int missed)
        {
            met = 0;
            missed = 0;
            EntityManager em = EntityManager;
            if (!RulesStateAccess.TryGet(em, out Entity rules)) return;
            foreach (ObjectiveResult o in em.GetBuffer<ObjectiveResult>(rules, true))
            {
                if (o.Failed) missed++;
                else met++;
            }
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

        public override void Read(SaveReader r) => ChronicleSession.Current.Read(r.In, r.Version);

        public override void ReadMissing(SaveReader reader) => ChronicleSession.Current.Clear();
    }
}
