using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Adds homes and jobs to the stand-in housing and job markets. The flats
    /// are only offered while the city has no zoned homes (they are the
    /// zoned market's fallback); jobs only while firms do not provide them
    /// (<see cref="CityMarkets"/>). A developer command.
    /// </summary>
    public sealed class AddStubHomesAndJobsCommand : ISimCommand
    {
        public readonly int Homes;
        public readonly int Jobs;

        /// <summary>False if zoning provides homes or jobs and the stubs were not used.</summary>
        public bool Applied { get; private set; }

        public AddStubHomesAndJobsCommand(int homes, int jobs)
        {
            Homes = homes;
            Jobs = jobs;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            // The stand-in flats are the zoned market's fallback: offered only while the city has no zoned homes.
            StubHousingMarket stub = CityMarkets.StubHousing;
            bool homes = stub != null;
            bool jobs = CityMarkets.Jobs is StubJobMarket;
            if (homes && Homes > 0) stub.AddHomes(Homes);
            if (jobs && Jobs > 0) ((StubJobMarket)CityMarkets.Jobs).AddJobs(Jobs);
            Applied = homes || jobs;
        }
    }

    /// <summary>
    /// Settles households with a resident's profile (a spread-out age
    /// structure, as a census would show) in vacant homes. A developer command
    /// until imported maps bring their population from census data.
    /// </summary>
    public sealed class SettleHouseholdsCommand : ISimCommand
    {
        public readonly int Households;

        public int PeopleSettled { get; private set; }
        public int HouseholdsSettled { get; private set; }

        public SettleHouseholdsCommand(int households)
        {
            Households = households;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            PeopleSettled = HouseholdOps.Settle(entityManager, Households, false, (int)clock.DayNumber, clock.WorldSeed, (long)tick, out int households);
            HouseholdsSettled = households;
            PopulationStatsSystem.RecountNow = true;
        }
    }
}
