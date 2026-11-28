using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The state's own projects in the municipality (issue #579): on the third
    /// day of a month, about once in <see cref="MonthsBetweenProjects"/>
    /// months (a draw of the world seed and the month), the state announces a
    /// service it runs where homes go unserved by it
    /// (<see cref="PoliticsWorld.AnnounceStateProject"/>, its payload a
    /// <see cref="StateServiceCommand"/>); the city may object
    /// (<see cref="ObjectToStateProjectCommand"/>) before the notice runs out.
    /// Not in god mode (the player is the state) nor the scenario editor.
    /// Everything it reads is saved, so loads and replays decide the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GovernanceSystem))]
    public partial class StateProjectSystem : SystemBase
    {
        public const int ProjectDayOfMonth = 3;
        public const int MonthsBetweenProjects = 24;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay || clock.Date.Day != ProjectDayOfMonth || GameSession.IsScenarioEditor)
            {
                return;
            }

            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null || !politics.Started || politics.PlayerActsAsState)
            {
                return;
            }

            long month = Core.Calendar.GameCalendar.MonthNumber(clock.CalendarMs);
            if (PoliticsRandom.Range(PoliticsRandom.Hash(clock.WorldSeed, 0x5354_414EL, month), 0, MonthsBetweenProjects) != 0)
            {
                return;
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            List<ServiceSite> sites = ServiceMonthSystem.Sites(EntityManager);
            ServiceCoverageMap coverage = ServiceBuildings.Coverage(EntityManager);
            foreach (ServiceCategory category in registry.Categories)
            {
                if (!ServiceOwnership.StateRun(category.Id)) continue;
                ServiceType type = registry.TypesOf(category.Id).FirstOrDefault(t => t.Demand == ServiceDemand.Residents || t.Demand == ServiceDemand.Households);
                if (type == null || !MayorPlanner.TryPickCentre(sites, s => coverage.ServedBy(s.X, s.Z, category.Id) == 0, type.Demand, type.RangeMetres * 0.5f,
                        out float x, out float z, out int reached) || reached < MayorPlanner.MinUnserved)
                {
                    continue;
                }

                var spec = new LobbySpec
                {
                    Kind = LobbyKind.Service,
                    Title = new LocalText(type.Name),
                    Target = category.Id,
                    CostCents = System.Math.Max(1, type.BuildCostCents),
                    HasLocation = true,
                    Location = new MapPoint((int)math.round(x), (int)math.round(z)),
                    Payload = new StateServiceCommand(type.Id, new float2(x, z), 0f),
                };
                if (politics.AnnounceStateProject(spec) != null) return;
            }
        }
    }
}
