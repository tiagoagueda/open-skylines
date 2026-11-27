using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// <see cref="ICityLife"/> from the city's service buildings, for one world
    /// (installed in <see cref="CityMarkets.Life"/> by <see cref="ServiceMonthSystem"/>).
    /// Each answer comes from the coverage of the home (<see cref="ServiceCoverageMap"/>):
    /// <list type="bullet">
    /// <item>Quality of life: the stand-in's baseline plus the <c>quality</c> effect's points times <see cref="QualityWeightPercent"/>,
    /// plus a share of the <c>leisure</c> points (<see cref="LeisureEffects.QualityBonus"/>: parks, issue #294),
    /// plus a share of the <c>post</c> points times the post office's reliability (<see cref="PostalRules.QualityBonus"/>, issue #296).</item>
    /// <item>Healthcare: the <c>healthcare</c> effect, never below the stand-in's (the region's health service),
    /// plus a share of the <c>leisure</c> points for an active life (<see cref="LeisureEffects.HealthBonus"/>).</item>
    /// <item>School and university: the building with that effect serving the home whose demand takes the person's level (<see cref="SchoolFor"/>: day care, primary, secondary, university).</item>
    /// <item>Leisure: the building with the <c>leisure</c> effect serving the home.</item>
    /// <item>Worship: a building with the <c>worship</c> effect in reach, or the stand-in's.</item>
    /// <item>Uncollected waste at the home's building (issue #283) takes off quality of life and healthcare (<see cref="WasteRules.QualityPenalty"/>, <see cref="WasteRules.HealthPenalty"/>);
    /// the smell and noise of a landfill, composting site or transfer station near the home take off quality of life (issue #284, <see cref="WasteFacilityRules.QualityPenalty"/>).</item>
    /// </list>
    /// Wherever the city has no building with the effect, or none serves the
    /// home, the stand-in (<see cref="StubCityLife"/>) answers, so a city
    /// without services lives as before. Shops are not a public service: the
    /// household's shops stay the stand-in's, and each shopping trip goes to
    /// a real shop open at the time instead (<c>TripDestinations</c>, issue #297).
    /// </summary>
    public sealed class ServiceCityLife : ICityLife, ISchoolPlaces
    {
        /// <summary>Share of the quality effect's points added to quality of life.</summary>
        public const int QualityWeightPercent = 40;

        readonly ICityLife m_Fallback;

        public ServiceCityLife(EntityManager em, ICityLife fallback)
        {
            EntityManager = em;
            m_Fallback = fallback ?? new StubCityLife();

            // The singletons exist from now on: creating them later, while the
            // people systems hold a household's buffer, would invalidate it.
            m_Registry = ServiceBuildings.Registry(em);
            m_State = ServiceBuildings.State(em);
            m_Post = PostalStore.State(em);
        }

        public EntityManager EntityManager { get; }

        /// <summary>What answers where the services do not.</summary>
        public ICityLife Fallback => m_Fallback;

        Entity m_Registry;
        ServiceCoverageState m_State;
        PostalState m_Post;

        /// <summary>The world's coverage; the singletons are looked up once, not for every household.</summary>
        ServiceCoverageMap Map
        {
            get
            {
                if (m_State == null || !EntityManager.Exists(m_Registry))
                {
                    m_Registry = ServiceBuildings.Registry(EntityManager);
                    m_State = ServiceBuildings.State(EntityManager);
                    m_Post = PostalStore.State(EntityManager);
                }

                return ServiceBuildings.Refresh(EntityManager, m_State, EntityManager.GetComponentData<ServiceBuildingRegistry>(m_Registry).Version);
            }
        }

        public int QualityOfLife(float3 home)
        {
            int baseline = m_Fallback.QualityOfLife(home);
            ServiceCoverageMap map = Map;
            int bonus = map.Score(home.x, home.z, ServiceEffects.Quality) * QualityWeightPercent / 100
                + LeisureEffects.QualityBonus(map.Score(home.x, home.z, ServiceEffects.Leisure))
                + PostBonus(map, home)
                - WasteRules.QualityPenalty(WasteNuisance(home))
                - WasteFacilityRules.QualityPenalty(WasteFacilitySystem.NuisanceAt(EntityManager.World, home.x, home.z))
                - DeathcarePenalty(home);
            return math.clamp(baseline + bonus, 0, 100);
        }

        /// <summary>The post (issue #296): the home's <c>post</c> points times its office's reliability last month (<see cref="PostalRules.QualityBonus"/>).</summary>
        int PostBonus(ServiceCoverageMap map, float3 home)
        {
            int score = map.Score(home.x, home.z, PostalRules.Effect);
            if (score <= 0) return 0;
            int office = map.ServedBy(home.x, home.z, PostalRules.Category);
            return PostalRules.QualityBonus(score, m_Post.Ledger.ReliabilityBp(office));
        }

        /// <summary>
        /// Healthcare points the hospital serving the home loses while it is
        /// over full (issue #289, <see cref="HealthRules.CrowdingPenalty"/>).
        /// </summary>
        int HospitalCrowding(ServiceCoverageMap map, float3 home)
        {
            HealthCare health = HealthSystem.CareOf(EntityManager.World);
            if (health == null) return 0;
            int id = map.ServedBy(home.x, home.z, HealthRules.HospitalCategory);
            if (id == 0 || !TryPoint(map, id, out ServicePoint b)) return 0;
            ServiceType t = map.Registry.Find(b.TypeKey);
            if (t == null) return 0;
            int points = t.PointsOf(ServiceEffects.Healthcare) * math.min(b.StaffingBp, 10_000) / 10_000;
            return HealthRules.CrowdingPenalty(points, health.OccupancyBp(id));
        }

        public int HealthcareAccess(float3 home)
        {
            ServiceCoverageMap map = Map;
            int care = math.max(m_Fallback.HealthcareAccess(home), map.Score(home.x, home.z, ServiceEffects.Healthcare) - HospitalCrowding(map, home));
            return math.clamp(care + LeisureEffects.HealthBonus(map.Score(home.x, home.z, ServiceEffects.Leisure))
                - WasteRules.HealthPenalty(WasteNuisance(home))
                - Deathcare.HealthPenalty(DeathcarePenalty(home)), 0, 100);
        }

        /// <summary>Quality of life points lost to the deceased left uncollected near a home (issue #291, <see cref="DeathcareLedger.PenaltyAt"/>).</summary>
        public int DeathcarePenalty(float3 home) => DeathcareSystem.Of(EntityManager.World)?.PenaltyAt(home.x, home.z) ?? 0;

        /// <summary>Uncollected waste piled up at a home's building, 0 to 100 (issue #283, <see cref="WasteLedger.NuisanceAt"/>).</summary>
        public int WasteNuisance(float3 home) => WasteCollectionSystem.Of(EntityManager.World)?.NuisanceAt(home.x, home.z) ?? 0;

        /// <summary>A school for a pupil of basic education (or a university for a student); <see cref="SchoolFor"/> chooses by age.</summary>
        public PlaceRef School(float3 home, bool university) =>
            SchoolFor(home, university ? SchoolLevel.University : SchoolLevel.Primary, out _);

        /// <summary>
        /// The place for someone of <paramref name="level"/> (issue #292): the
        /// building serving the home, in any category, whose demand takes that
        /// level (<see cref="Schooling.Serves"/>) and which has the
        /// <c>school</c> effect (<c>university</c> for students); its quality is
        /// its points times its staffing. With none (no school of that level, or
        /// all full) the stand-in's place, at <see cref="Schooling.StandInQuality"/>.
        /// </summary>
        public PlaceRef SchoolFor(float3 home, SchoolLevel level, out int quality)
        {
            quality = Schooling.StandInQuality;
            if (level == SchoolLevel.None) return PlaceRef.None;
            ServiceCoverageMap map = Map;
            string effect = Schooling.EffectOf(level);
            foreach (ServiceCategory category in map.Registry.Categories)
            {
                int id = map.ServedBy(home.x, home.z, category.Id);
                if (id == 0 || !TryPoint(map, id, out ServicePoint b)) continue;
                ServiceType t = map.Registry.Find(b.TypeKey);
                if (t == null || !t.Has(effect) || !Schooling.Serves(t.Demand, level)) continue;
                quality = Schooling.PlaceQuality(t.PointsOf(effect), b.StaffingBp);
                return new PlaceRef(PlaceKind.School, b.Id, new float3(b.X, 0f, b.Z));
            }

            return m_Fallback.School(home, level == SchoolLevel.University);
        }

        static bool TryPoint(ServiceCoverageMap map, int id, out ServicePoint point)
        {
            IReadOnlyList<ServicePoint> points = map.Points;
            int lo = 0, hi = points.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (points[mid].Id == id)
                {
                    point = points[mid];
                    return true;
                }

                if (points[mid].Id < id) lo = mid + 1;
                else hi = mid - 1;
            }

            point = default;
            return false;
        }

        public PlaceRef Shops(float3 home) => m_Fallback.Shops(home);

        public PlaceRef Leisure(float3 home) =>
            Map.TryServing(home.x, home.z, ServiceEffects.Leisure, out ServicePoint b)
                ? new PlaceRef(PlaceKind.Leisure, b.Id, new float3(b.X, 0f, b.Z))
                : m_Fallback.Leisure(home);

        public bool ReligiousServiceNear(float3 home) =>
            Map.Score(home.x, home.z, ServiceEffects.Worship) > 0 || m_Fallback.ReligiousServiceNear(home);

        /// <summary>Whether a school or leisure place came from the stand-in, not from a service building.</summary>
        public bool IsStandIn(PlaceRef place)
        {
            foreach (ServicePoint b in Map.Points)
            {
                if (b.Id == place.Id && math.abs(b.X - place.Position.x) < 0.01f && math.abs(b.Z - place.Position.z) < 0.01f) return false;
            }

            return true;
        }

        /// <summary>Whether a place a household was given is a stand-in one, whatever <see cref="CityMarkets.Life"/> is now.</summary>
        public static bool IsStandInPlace(PlaceRef place) =>
            !(CityMarkets.Life is ServiceCityLife life) || life.IsStandIn(place);

        /// <summary>Any other effect at a home, 0 to 100 (safety, fire cover, waste collection...).</summary>
        public int Score(float3 home, string effect) => Map.Score(home.x, home.z, effect);
    }
}
