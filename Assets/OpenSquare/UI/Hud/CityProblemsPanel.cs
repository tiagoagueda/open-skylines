using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.People;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Services;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Traffic;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Simulation.Air;
using OpenSquare.Simulation.Services;
using OpenSquare.Simulation.Traffic;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The top problems list (issue #665), from the City group of the toolbar:
    /// the five worst problems by people affected, each with its commonest
    /// reason, Go to (the place with the most people) and the map mode that
    /// explains it. It reads the world every few seconds while open, and only
    /// then; the counting and ranking are <see cref="CityProblemTally"/>'s.
    /// </summary>
    public static class CityProblemsPanel
    {
        public const string ToolId = "city.problems";

        /// <summary>How often an open list counts again, milliseconds.</summary>
        const int RefreshMs = 3000;

        static PanelFrame s_Frame;
        static readonly ProblemReader s_Reader = new ProblemReader();

        /// <summary>Puts the list on the toolbar of the city that has just opened.</summary>
        public static void Register()
        {
            s_Frame?.Dispose();
            var frame = new PanelFrame(ToolId, HudSlot.Manage, IconKind.Warning, "City problems");
            s_Frame = frame;
            frame.Root.schedule.Execute(() =>
            {
                if (frame.IsOpen) Fill(frame);
            }).Every(RefreshMs);
            HudRegistry.Register(new HudPanel { Id = ToolId, Root = frame.Root });
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "City", Order = 94, Name = "City problems", Icon = IconKind.Warning,
                IsActive = () => frame.IsOpen,
                Toggle = () =>
                {
                    if (frame.IsOpen)
                    {
                        frame.Close();
                    }
                    else
                    {
                        frame.Open();
                        Fill(frame);
                    }
                },
            });
        }

        static void Fill(PanelFrame frame)
        {
            VisualElement body = frame.Body;
            body.Clear();
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            List<CityProblem> worst = Gather(world).Worst();
            if (worst.Count == 0)
            {
                body.Add(Ui.Text("No problems found.", "os-note"));
                return;
            }

            foreach (CityProblem problem in worst)
            {
                body.Add(Row(problem));
            }
        }

        static VisualElement Row(CityProblem problem)
        {
            var row = Ui.Box("os-col", "os-problem");
            var head = Ui.Box("os-row");
            head.Add(new Icon(IconOf(problem.Kind)).Classes("os-lead"));
            head.Add(Ui.Raw(Translations.T(CityProblemTally.Title(problem.Kind)), "os-problem-title", "os-grow", "os-wrap"));
            row.Add(head);
            row.Add(Ui.Raw(Figure(problem), "os-wrap"));
            if (problem.Reason != null) row.Add(Ui.Raw(Translations.T(problem.Reason), "os-note"));

            var actions = Ui.Box("os-row", "os-wrap-items");
            if (problem.HasPlace)
            {
                var point = new float3(problem.X, problem.Y, problem.Z);
                actions.Add(Ui.Button("Go to", () => UnityEngine.Object.FindAnyObjectByType<RtsCameraController>()?.JumpTo(point), "os-frame-action"));
            }

            HudOverlay lens = HudRegistry.Overlays.FirstOrDefault(o => o.Id == problem.LensId);
            if (lens != null && lens.Available)
            {
                Button show = Ui.Button("Lens", () => InspectPanel.ShowLens(lens), "os-frame-action");
                show.tooltip = Translations.T(lens.Name);
                show.EnableInClassList("os-on", lens.IsShown());
                actions.Add(show);
            }

            row.Add(actions);
            return row;
        }

        static string Figure(CityProblem p) => p.Kind switch
        {
            CityProblemKind.Homeless => Translations.N(p.People, "{0} person affected", "{0} people affected"),
            CityProblemKind.OutOfWork => Translations.N(p.People, "{0} resident looking for work", "{0} residents looking for work"),
            CityProblemKind.Gridlock => Translations.N(p.People, "{0} vehicle taken off the road in the last hour of play", "{0} vehicles taken off the road in the last hour of play"),
            CityProblemKind.Abandoned => Translations.N(p.Places, "{0} building", "{0} buildings"),
            _ => Translations.T("{0} · {1}", Translations.N(p.People, "{0} person affected", "{0} people affected"),
                Translations.N(p.Places, "{0} building", "{0} buildings")),
        };

        static IconKind IconOf(CityProblemKind kind) => kind switch
        {
            CityProblemKind.Electricity => IconKind.Electric,
            CityProblemKind.Water => IconKind.Water,
            CityProblemKind.Sewage => IconKind.Sewage,
            CityProblemKind.Heating => IconKind.DistrictHeat,
            CityProblemKind.FloodDamage => IconKind.Rain,
            CityProblemKind.Homeless => IconKind.Home,
            CityProblemKind.OutOfWork => IconKind.Jobs,
            CityProblemKind.Gridlock => IconKind.Traffic,
            CityProblemKind.RoadAccess => IconKind.Warning,
            CityProblemKind.Noise => IconKind.Sound,
            CityProblemKind.Pollution => IconKind.Pollution,
            CityProblemKind.MissingService => IconKind.Hospital,
            CityProblemKind.Abandoned => IconKind.Vacant,
            _ => IconKind.Warning,
        };

        /// <summary>Which buildings a street reaches, kept between counts (rebuilt when the roads change).</summary>
        static readonly ProblemReader s_Roads = new ProblemReader();

        /// <summary>
        /// Counts the city's troubles now. A building's people are those living
        /// in it and those working for the firm in it; what is wrong with it
        /// is <see cref="ProblemFacts"/>' rules, plus heating and flood damage.
        /// </summary>
        public static CityProblemTally Gather(World world)
        {
            var tally = new CityProblemTally();
            EntityManager em = world.EntityManager;
            Dictionary<Entity, int> residents = Households(em, tally);

            var workers = new Dictionary<int, int>();
            if (EconomySession.Current is EconomyWorld economy)
            {
                foreach (Firm firm in economy.Firms) workers[firm.Id] = firm.Workers;
            }

            NumberLayerSet layers = MapSession.HasMap ? MapSession.Current.NumberLayers : null;
            NumberLayer air = AirPollutionSession.Layer;
            s_Reader.FollowRoads(world);
            bool solved = UtilityStatus.SolvedAtMs != 0;
            s_Roads.FollowRoads(world);   // road access (#828), as the icons read it
            using (EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            }))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int i = 0; i < buildings.Length; i++)
                {
                    Entity e = entities[i];
                    Building b = buildings[i];
                    float x = b.Footprint.Centre.x, y = b.GroundLevel, z = b.Footprint.Centre.y;
                    ProblemInput input = s_Reader.Read(em, e, b);
                    if (input.Abandoned)
                    {
                        // Nobody lives or works in it, so nothing else about it touches anyone.
                        tally.AddBuilding(input, 0, x, y, z);
                        continue;
                    }

                    residents.TryGetValue(e, out int people);
                    if (em.HasComponent<FirmSiteSlot>(e) && workers.TryGetValue(em.GetComponentData<FirmSiteSlot>(e).FirmId, out int employed))
                    {
                        people += employed;
                    }

                    if (layers != null) input.CrimeIndex = Crime.At(layers, x, z);
                    s_Roads.ReadRoad(b, ref input);
                    ProblemReader.ReadUtilities(em, e, ref input);
                    tally.AddBuilding(input, people, x, y, z);
                    if (layers != null) tally.AddNoise(TrafficNoise.LevelAt(layers, x, z), people, x, y, z);
                    if (air != null) tally.AddPollution(air.Sample(x, z), people, x, y, z);
                    if (solved && em.HasComponent<UtilityService>(e)) CheckHeatingAndFloods(em, e, tally, people, x, y, z);
                }
            }

            AddUnserved(em, tally);

            TrafficSim traffic = TrafficSystem.Of(world);
            if (traffic != null)
            {
                foreach (GridlockSpot spot in traffic.Gridlocks.Spots)
                {
                    tally.AddAt(CityProblemKind.Gridlock, spot.TakenOff, spot.X, spot.Y, spot.Z);
                }
            }

            return tally;
        }

        // The homes a service reaches nowhere near, for each service the city has built somewhere (one it has not
        // built, or the scenario still locks, is not yet a failing).
        static void AddUnserved(EntityManager em, CityProblemTally tally)
        {
            using EntityQuery state = em.CreateEntityQuery(typeof(ServiceCoverageState));
            if (state.IsEmpty) return;
            ServiceCoverageMap coverage = ServiceBuildings.Coverage(em);
            if (coverage == null) return;
            List<ServiceSite> sites = ServiceMonthSystem.Sites(em);
            foreach (ServiceCategory category in ServiceRegistry.Current.Categories)
            {
                if (!RulesStateAccess.IsUnlocked(em, Features.Service(category.Id))) continue;
                bool built = false;
                foreach (ServiceSite site in sites)
                {
                    if (coverage.ServedBy(site.X, site.Z, category.Id) == 0) continue;
                    built = true;
                    break;
                }

                if (!built) continue;
                foreach (ServiceSite site in sites)
                {
                    if (coverage.ServedBy(site.X, site.Z, category.Id) != 0) continue;
                    tally.AddUnserved(category.Name, site.Residents, site.X, MapSession.GroundHeight(site.X, site.Z), site.Z);
                }
            }
        }

        static void CheckHeatingAndFloods(EntityManager em, Entity e, CityProblemTally tally, int people, float x, float y, float z)
        {
            UtilityService s = em.GetComponentData<UtilityService>(e);
            if (s.HeatCut) tally.AddFact(CityProblemKind.Heating, BuildingFacts.Heating((int)s.HeatedBy, true), people, x, y, z);

            if (FloodDamageSession.TryGetBuilding(e, out FloodDamageRecord flood) && flood.ChargedDepthMm > 0
                && (flood.Wet || flood.RepairUntilMs > UtilityStatus.SolvedAtMs))
            {
                tally.AddAt(CityProblemKind.FloodDamage, people, x, y, z,
                    flood.Wet ? Translations.Mark("Water inside now") : Translations.Mark("Being repaired after a flood"));
            }
        }

        /// <summary>
        /// Residents by home building; and, into the tally, households without
        /// a home and, when unemployment is high, residents looking for work.
        /// </summary>
        static Dictionary<Entity, int> Households(EntityManager em, CityProblemTally tally)
        {
            var residents = new Dictionary<Entity, int>();
            bool outOfWork = false;
            using (EntityQuery stats = em.CreateEntityQuery(ComponentType.ReadOnly<PopulationStats>()))
            {
                if (stats.TryGetSingleton(out PopulationStats s)) outOfWork = CityProblemTally.UnemploymentIsHigh(s.Workers, s.JobSeekers);
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            for (int i = 0; i < households.Length; i++)
            {
                Household h = households[i];
                DynamicBuffer<Person> members = em.GetBuffer<Person>(entities[i], true);
                float3 at = h.HomePosition;
                if (h.IsHomeless)
                {
                    Count(tally, CityProblemKind.Homeless, members.Length, at);
                }
                else if (h.HomeBuilding != Entity.Null)
                {
                    residents.TryGetValue(h.HomeBuilding, out int n);
                    residents[h.HomeBuilding] = n + members.Length;
                }

                if (!outOfWork) continue;
                int seekers = 0;
                for (int m = 0; m < members.Length; m++)
                {
                    if (members[m].Activity == Activity.JobSeeking) seekers++;
                }

                if (seekers > 0) Count(tally, CityProblemKind.OutOfWork, seekers, at);
            }

            return residents;
        }

        // A household with no position (never housed) is counted, but is nowhere to go to.
        static void Count(CityProblemTally tally, CityProblemKind kind, int people, float3 at)
        {
            if (math.all(at == float3.zero)) tally.Add(kind, people);
            else tally.AddAt(kind, people, at.x, at.y, at.z);
        }
    }
}
