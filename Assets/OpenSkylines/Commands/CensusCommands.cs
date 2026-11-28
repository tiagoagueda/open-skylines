using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Settles a real place's starting population at the start of a new game
    /// (issue #265): households drawn from the place's census
    /// (<see cref="CensusProfile"/>: the map folder's <c>census.csv</c>, else
    /// the shipped figures, <see cref="CensusCatalog"/>) move into the homes
    /// of the buildings standing on the map, the imported OpenStreetMap ones
    /// (queued just before) and any others. Each building gets its share of
    /// the census's occupied homes (<see cref="CensusHouseholds.Plan"/>), in
    /// home number order; each household's size and ages follow the census,
    /// drawn from the world seed, the building and its place in it, so the
    /// same map and seed always give the same people. Rent is not checked:
    /// these households already live there. Invented maps, and real places
    /// without census figures, start empty as before. A saved game keeps its
    /// households (people.households).
    /// </summary>
    public sealed class SettleCensusCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("census", m_Census);

        /// <summary>Stream for census households, apart from newcomers' (<see cref="HouseholdGenerator.StreamId"/>).</summary>
        public const uint StreamId = 0x50454F05u;

        readonly CensusProfile m_Census;

        public int HouseholdsSettled { get; private set; }
        public int PeopleSettled { get; private set; }

        public SettleCensusCommand(CensusProfile census) => m_Census = census ?? throw new ArgumentNullException(nameof(census));

        /// <summary>
        /// The census for the open map: its folder's table (completed from the
        /// shipped country figures) or the shipped figures for its governed
        /// municipality or country; null for an invented map or a place
        /// without figures.
        /// </summary>
        public static CensusProfile ForOpenMap()
        {
            if (!MapSession.HasMap || !MapSession.Current.Definition.IsGeographic) return null;
            TerrainMap map = MapSession.Current;
            double latitude = map.Definition.CentreLatitude, longitude = map.Definition.CentreLongitude;
            string country = map.Territory?.Country ?? string.Empty;
            string municipality = map.Territory?.GovernedMunicipality?.Name ?? string.Empty;
            CensusProfile shipped = CensusCatalog.ForPlace(country, municipality, latitude, longitude);
            try
            {
                var errors = new List<string>();
                CensusProfile own = CensusProfile.Load(MapSession.Folder, errors, shipped);
                foreach (string e in errors)
                {
                    UnityEngine.Debug.LogWarning($"OpenSkylines: {CensusProfile.FileName}: {e}");
                }

                if (own != null && own.IsComplete) return own;
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning($"OpenSkylines: the map's census could not be read: {e.Message}");
            }

            return shipped != null && shipped.IsComplete ? shipped : null;
        }

        /// <summary>Queues the starting population of the open map when it is a real place with census figures. For a new game only.</summary>
        public static bool EnqueueForNewGame()
        {
            CensusProfile census = ForOpenMap();
            if (census == null) return false;
            CommandQueue.Enqueue(new SettleCensusCommand(census));
            return true;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            ZonedHousingMarket market = HousingMarketSystem.Install(entityManager);
            market.Refresh(force: true);
            var buildings = new List<int>();
            market.HomeNumbers(buildings);
            var vacant = new List<int>(buildings.Count);
            foreach (int homeId in buildings)
            {
                market.TryGetBuilding(homeId, out int homes, out int occupied);
                vacant.Add(Math.Max(0, homes - occupied));
            }

            int[] plan = CensusHouseholds.Plan(vacant, m_Census.OccupiedShare, m_Census.HouseholdCount);
            Entity singleton = PeopleWorld.Ensure(entityManager);
            PeopleSettings settings = entityManager.GetComponentData<PeopleSettings>(singleton);
            int today = (int)clock.DayNumber;
            var members = new List<CensusMember>();
            var people = new List<Person>();
            for (int b = 0; b < buildings.Count; b++)
            {
                for (int k = 0; k < plan[b]; k++)
                {
                    ulong key = ((ulong)(uint)buildings[b] << 32) | (uint)k;
                    CensusRandom draw = CensusRandom.ForKey(clock.WorldSeed, key);
                    CensusHouseholds.Draw(m_Census, ref draw, members);
                    if (!market.TryMoveInto(buildings[b], out HomeOffer home)) break;

                    uint id = HouseholdOps.NextHouseholdId(entityManager);
                    Unity.Mathematics.Random random = SimRandom.ForKey(clock.WorldSeed, StreamId, 0, key);
                    long wealth = HouseholdGenerator.FromCensus(id, today, members, settings, ref random, people);
                    Entity settled = HouseholdOps.Spawn(entityManager, id, people, home, wealth, today, true, (ushort)people.Count, settings);
                    // The census's people bought their homes before the game began (issue #275).
                    Simulation.Zoning.HomeSalesOps.Settled(entityManager, settled, market, false);
                    HouseholdsSettled++;
                    PeopleSettled += people.Count;
                }
            }

            PopulationStatsSystem.RecountNow = true;
            UnityEngine.Debug.Log($"OpenSkylines: {HouseholdsSettled} households ({PeopleSettled} people) settled from {m_Census.Area}'s census ({m_Census.Source})."); // i18n-ignore: log line
        }
    }
}
