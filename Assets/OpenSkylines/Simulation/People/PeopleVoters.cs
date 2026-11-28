using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The electorate from the people model (issue #314): every household of
    /// the city, in id order, with its members' ages, education, religion and
    /// work, what its home costs, its commute, and what the city does at its
    /// home (services, air and water, noise, crime, local taxes), read from the
    /// same whole-number penalties the households' own month uses
    /// (<c>HouseholdMonthSystem</c>), so every machine sees the same
    /// electorate. <c>PoliticsSystem</c> installs it in
    /// <see cref="PoliticsSession.Services"/>; main thread only.
    /// </summary>
    public sealed class PeopleVoters : IVoterDirectory, IMunicipalVoters
    {
        struct Place
        {
            public int QualityOfLife, Air, Water, Noise, Crime;
        }

        readonly List<VoterMember> m_Members = new List<VoterMember>();
        readonly Dictionary<float3, Place> m_Places = new Dictionary<float3, Place>();

        public PeopleVoters(World world)
        {
            World = world;
        }

        /// <summary>The simulation world whose households vote.</summary>
        public World World { get; }

        /// <summary>
        /// The governed municipality's electorate: every household, but those
        /// living on a neighbour governed by players, who vote there (issue
        /// #576). With no such neighbour, every household, as always.
        /// </summary>
        public void GetVoters(List<VoterHousehold> into) =>
            Collect(into, GovernanceSession.HasNeighbourGovernments ? (byte)0 : (byte)255);

        /// <summary>The households living on <paramref name="municipality"/>'s land (a neighbour governed by players).</summary>
        public void GetVotersIn(byte municipality, List<VoterHousehold> into) => Collect(into, municipality);

        // only: 255 every household; 0 the governed municipality's (all but those on a player-run neighbour's land); else that territory's.
        void Collect(List<VoterHousehold> into, byte only)
        {
            into.Clear();
            if (World == null || !World.IsCreated) return;
            EntityManager em = World.EntityManager;
            int today;
            using (EntityQuery clock = em.CreateEntityQuery(typeof(SimClock)))
            {
                if (!clock.TryGetSingleton(out SimClock c)) return;
                today = (int)c.DayNumber;
            }

            var taxes = new LocalTaxBill(EconomySession.Current?.Budget);
            m_Places.Clear();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                if (only != 255 && !Counts(h, only))
                {
                    continue;
                }

                DynamicBuffer<Person> people = em.GetBuffer<Person>(e, true);
                m_Members.Clear();
                for (int k = 0; k < people.Length; k++)
                {
                    Person p = people[k];
                    m_Members.Add(new VoterMember
                    {
                        AgeYears = Demography.AgeOn(p.BirthDay, today),
                        Education = (int)p.Education,
                        Religious = p.IsReligious,
                        JobSeeking = p.Activity == Activity.JobSeeking,
                        MonthlyWageCents = p.HasJob ? p.MonthlyWageCents : 0,
                    });
                }

                Place place = h.IsHomeless ? default : At(h.HomePosition);
                var life = new HouseholdLife
                {
                    Id = (int)h.Id,
                    Home = HouseholdDirectory.ToMapPoint(h.HomePosition),
                    Homeless = h.IsHomeless,
                    OwnsHome = !h.IsHomeless && OpenSkylines.Simulation.Zoning.HomeSalesOps.OwnsHome(em, h),
                    MonthlyIncomeCents = h.MonthlyIncomeCents,
                    HousingCostCents = h.MonthlyRentCents,
                    CommuteMinutes = h.CommuteMinutes,
                    // Homeless households have no services at a home of their own.
                    QualityOfLife = h.IsHomeless ? 0 : place.QualityOfLife,
                    AirPenalty = place.Air,
                    WaterPenalty = place.Water,
                    NoisePenalty = place.Noise,
                    // A private security firm (issue #298) takes its share of the crime away, as in the household's month.
                    CrimePenalty = PrivateServices.CrimePenaltyFor((int)h.Id, place.Crime),
                    LocalTaxCents = taxes.For(m_Members),
                };
                into.Add(HouseholdVoters.Make(life, m_Members));
            }
        }

        // Whether a household votes in `only` (0: the governed municipality, anyone not on a player-run neighbour's land).
        static bool Counts(in Household h, byte only)
        {
            System.Func<Core.Economy.MapPoint, byte> territory = GovernanceSession.TerritoryAt;
            byte at = territory == null ? (byte)1 : territory(HouseholdDirectory.ToMapPoint(h.HomePosition));
            bool neighbour = GovernanceSession.IsNeighbour(at) && GovernanceSession.For(at) != null;
            return only == 0 ? !neighbour : neighbour && at == only;
        }

        /// <summary>What the city does at a home; neighbours in one building share it, read once per refresh.</summary>
        Place At(float3 home)
        {
            if (m_Places.TryGetValue(home, out Place place)) return place;
            HomeHazards hazards = CityMarkets.Hazards.At(home);
            place = new Place
            {
                QualityOfLife = CityMarkets.Life.QualityOfLife(home),
                Air = OpenSkylines.Simulation.Air.AirPollutionSession.HealthPenaltyAt(home),
                Water = hazards.QualityPenalty + OpenSkylines.Simulation.Services.DiseaseSession.ChronicPenaltyAt(home),
                Noise = OpenSkylines.Simulation.Traffic.NoiseSession.QualityPenaltyAt(home),
                Crime = CrimeSession.QualityPenaltyAt(home),
            };
            m_Places.Add(home, place);
            return place;
        }
    }
}
