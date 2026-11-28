using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Counts the households living on each neighbour governed by players
    /// (issue #442), from the full simulation: residents, adults, workers,
    /// job seekers, income, and what they owe under that neighbour's own
    /// rates (<see cref="LocalTaxBill"/> of its budget). In household id
    /// order, whole numbers: the same on every machine. Main thread.
    /// </summary>
    public static class MunicipalCensusCount
    {
        public static SortedDictionary<byte, MunicipalCensus> Count(EntityManager em, TerrainMap map, IEnumerable<byte> neighbours, long day) =>
            Count(em, map, neighbours, day, null, null);

        /// <summary>
        /// As <see cref="Count(EntityManager, TerrainMap, IEnumerable{byte}, long)"/>,
        /// and moves the residents' taxes to their own municipality (issue
        /// #576): with <paramref name="homeBudget"/>, each household on a
        /// neighbour's land, which paid the governed municipality's taxes and
        /// fees (the economy is one), is refunded those and charged its own
        /// municipality's instead (its cash, in household id order), and
        /// <paramref name="paidAtHome"/> gets, by neighbour, what the governed
        /// municipality took from them, which it hands over.
        /// </summary>
        public static SortedDictionary<byte, MunicipalCensus> Count(EntityManager em, TerrainMap map, IEnumerable<byte> neighbours, long day,
            MunicipalBudget homeBudget, SortedDictionary<byte, long> paidAtHome)
        {
            var result = new SortedDictionary<byte, MunicipalCensus>();
            LocalTaxBill homeBill = homeBudget != null ? new LocalTaxBill(homeBudget) : null;
            var bills = new Dictionary<byte, LocalTaxBill>();
            foreach (byte n in neighbours)
            {
                result[n] = new MunicipalCensus { Day = day };
                bills[n] = new LocalTaxBill(GovernanceSession.BudgetOf(n));
            }

            if (map == null || result.Count == 0)
            {
                return result;
            }

            var members = new List<VoterMember>();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                if (h.IsHomeless)
                {
                    continue;
                }

                byte territory = TerritoryLayer.At(map, h.HomePosition.xz);
                if (!result.TryGetValue(territory, out MunicipalCensus c))
                {
                    continue;
                }

                DynamicBuffer<Person> people = em.GetBuffer<Person>(e, true);
                members.Clear();
                c.Households++;
                c.MonthlyIncomeCents += h.MonthlyIncomeCents;
                for (int k = 0; k < people.Length; k++)
                {
                    Person p = people[k];
                    int age = Demography.AgeOn(p.BirthDay, (int)day);
                    c.Residents++;
                    if (age >= HouseholdVoters.VotingAge) c.Adults++;
                    if (p.HasJob) c.Workers++;
                    else if (p.Activity == Activity.JobSeeking) c.JobSeekers++;
                    members.Add(new VoterMember
                    {
                        AgeYears = age,
                        Education = (int)p.Education,
                        Religious = p.IsReligious,
                        JobSeeking = p.Activity == Activity.JobSeeking,
                        MonthlyWageCents = p.HasJob ? p.MonthlyWageCents : 0,
                    });
                }

                long own = bills[territory].For(members);
                c.LocalTaxCents += own;
                if (homeBill != null && paidAtHome != null)
                {
                    long paid = homeBill.For(members);
                    paidAtHome[territory] = (paidAtHome.TryGetValue(territory, out long sum) ? sum : 0) + paid;
                    if (paid != own)
                    {
                        h.CashCents += paid - own;
                        em.SetComponentData(e, h);
                    }
                }
            }

            return result;
        }
    }
}
