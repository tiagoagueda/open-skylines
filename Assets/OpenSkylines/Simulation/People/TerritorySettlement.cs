using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// A neighbour's summed residents become households, and back (issue
    /// #576): when a neighbour comes to be governed, or land of it is annexed
    /// or merged, the people the neighbours' record counted there move into
    /// the vacant homes of the buildings standing on that land, drawn from the
    /// census of the place (or the country's), as a real city's starting
    /// population is (<c>SettleCensusCommand</c>); when it is summed again,
    /// the households living on its land leave the full simulation and their
    /// number, and the jobs of its buildings, become its record's. Draws come
    /// from the world seed, the territory and the building's home number, so
    /// every machine settles the same people. Main thread, inside a command.
    /// </summary>
    public static class TerritorySettlement
    {
        /// <summary>Stream for these households, apart from the census's and newcomers'.</summary>
        public const uint StreamId = 0x50454F15u;

        /// <summary>
        /// Settles up to <paramref name="residents"/> people in the vacant homes
        /// of the buildings on <paramref name="territory"/>'s land (within
        /// <paramref name="radius"/> of <paramref name="centre"/> when the
        /// radius is above 0), in home number order. Returns the people settled.
        /// </summary>
        public static int Settle(EntityManager em, TerrainMap map, byte territory, int residents, float2 centre, float radius, CensusProfile census, out int households)
        {
            households = 0;
            if (map == null || residents <= 0 || census == null)
            {
                return 0;
            }

            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return 0;
            }

            ZonedHousingMarket market = HousingMarketSystem.Install(em);
            market.Refresh(force: true);
            var homes = new List<int>();
            market.HomeNumbers(homes);
            Entity singleton = PeopleWorld.Ensure(em);
            PeopleSettings settings = em.GetComponentData<PeopleSettings>(singleton);
            int today = (int)clock.DayNumber;
            var members = new List<CensusMember>();
            var people = new List<Person>();
            int settled = 0;
            foreach (int homeId in homes)
            {
                HomeOffer offer = market.Get(homeId);
                float2 at = offer.Position.xz;
                if (TerritoryLayer.At(map, at) != territory || (radius > 0f && math.distance(at, centre) > radius))
                {
                    continue;
                }

                market.TryGetBuilding(homeId, out int count, out int occupied);
                for (int k = 0; k < count - occupied && settled < residents; k++)
                {
                    ulong key = ((ulong)territory << 56) | ((ulong)(uint)homeId << 16) | (uint)k;
                    CensusRandom draw = CensusRandom.ForKey(clock.WorldSeed ^ StreamId, key);
                    CensusHouseholds.Draw(census, ref draw, members);
                    if (!market.TryMoveInto(homeId, out HomeOffer home)) break;

                    uint id = HouseholdOps.NextHouseholdId(em);
                    Unity.Mathematics.Random random = SimRandom.ForKey(clock.WorldSeed, StreamId, territory, key);
                    long wealth = HouseholdGenerator.FromCensus(id, today, members, settings, ref random, people);
                    Entity e = HouseholdOps.Spawn(em, id, people, home, wealth, today, true, (ushort)people.Count, settings);
                    OpenSkylines.Simulation.Zoning.HomeSalesOps.Settled(em, e, market, false);
                    households++;
                    settled += people.Count;
                }

                if (settled >= residents) break;
            }

            if (households > 0) PopulationStatsSystem.RecountNow = true;
            return settled;
        }

        /// <summary>
        /// The households living on <paramref name="territory"/>'s land leave
        /// the full simulation (it is summed again). Returns the people who
        /// lived there, and in <paramref name="jobs"/> the jobs of the finished
        /// buildings standing on it.
        /// </summary>
        public static int Unsettle(EntityManager em, TerrainMap map, byte territory, out int jobs)
        {
            jobs = 0;
            if (map == null)
            {
                return 0;
            }

            int residents = 0;
            var leaving = new List<Entity>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless || TerritoryLayer.At(map, h.HomePosition.xz) != territory) continue;
                    residents += em.GetBuffer<Person>(e, true).Length;
                    leaving.Add(e);
                }
            }

            foreach (Entity e in leaving)
            {
                HouseholdOps.Remove(em, e);
            }

            using (EntityQuery buildings = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.Exclude<UnderConstruction>()))
            using (NativeArray<Building> all = buildings.ToComponentDataArray<Building>(Allocator.Temp))
            {
                foreach (Building b in all)
                {
                    if (TerritoryLayer.At(map, b.Plot.Centre) == territory) jobs += Math.Max(0, b.Jobs);
                }
            }

            if (leaving.Count > 0) PopulationStatsSystem.RecountNow = true;
            return residents;
        }

        /// <summary>The census to draw a neighbour's people from: the shipped figures for its name, else the country's, else Portugal's.</summary>
        public static CensusProfile CensusFor(TerrainMap map, string municipality)
        {
            string country = map?.Territory?.Country ?? string.Empty;
            double latitude = map != null ? map.Definition.CentreLatitude : 0, longitude = map != null ? map.Definition.CentreLongitude : 0;
            CensusProfile shipped = CensusCatalog.ForPlace(country, municipality ?? string.Empty, latitude, longitude);
            return shipped != null && shipped.IsComplete ? shipped : CensusCatalog.Portugal;
        }
    }
}
