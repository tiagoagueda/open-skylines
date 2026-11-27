using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Once a calendar month, before the households decide (they compare the
    /// city with the neighbours, <see cref="NeighbourMigration"/>), the
    /// neighbouring municipalities move on a month (<see cref="NeighbourSet.AdvanceMonth"/>,
    /// issue #334). The governed city takes part in the region's average
    /// attractiveness with its residents, its unemployment and its households'
    /// average satisfaction (standing in for its quality of life). The
    /// neighbours are seeded from the map's territory the first time, and
    /// installed as <see cref="CityMarkets.Neighbours"/> for migration.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateBefore(typeof(HouseholdMonthSystem))]
    public partial class NeighbourMonthSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewMonth || !MapSession.HasMap)
            {
                return;
            }

            int governedAttractiveness = -1, governedPopulation = 0;
            if (SystemAPI.TryGetSingleton(out PopulationStats stats) && stats.Residents > 0)
            {
                governedPopulation = stats.Residents;
                governedAttractiveness = NeighbourSet.Attraction(stats.UnemploymentPermille, stats.AverageSatisfaction, 0, 0);
            }

            Advance(clock, governedAttractiveness, governedPopulation);
        }

        /// <summary>One month of the neighbours. Public so tests and commands can run it.</summary>
        public static void Advance(SimClock clock, int governedAttractiveness = -1, int governedPopulation = 0)
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return;
            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            neighbours.AdvanceMonth(clock.WorldSeed, GameCalendar.MonthNumber(clock.CalendarMs), governedAttractiveness, governedPopulation);
            CityMarkets.Neighbours = neighbours;
        }
    }
}
