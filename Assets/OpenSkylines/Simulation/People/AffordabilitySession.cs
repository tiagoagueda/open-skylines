using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Rent, incomes and displacement in the game in progress (issue #754;
    /// <see cref="Affordability"/>) for the two map modes: built on demand (at
    /// most every <see cref="RefreshSeconds"/> of real time), never in the
    /// tick, and never saved (the displaced households it reads are:
    /// <see cref="DisplacementLog"/>).
    /// </summary>
    public static class AffordabilitySession
    {
        /// <summary>Real seconds a built map is used before it is built again.</summary>
        public const float RefreshSeconds = 5f;

        static Affordability s_Map;
        static World s_For;
        static float s_BuiltAt = float.MinValue;

        /// <summary>The affordability map of the city, a new one when the last is older than <see cref="RefreshSeconds"/>.</summary>
        public static Affordability Current(EntityManager em)
        {
            if (s_Map == null || s_For != em.World || Time.realtimeSinceStartup - s_BuiltAt >= RefreshSeconds)
            {
                s_Map = Build(em);
                s_For = em.World;
                s_BuiltAt = Time.realtimeSinceStartup;
            }

            return s_Map;
        }

        /// <summary>Forgets the built map, so the next <see cref="Current"/> builds it again.</summary>
        public static void Invalidate() => s_Map = null;

        /// <summary>The map from the city now.</summary>
        public static Affordability Build(EntityManager em)
        {
            using EntityQuery clock = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            int today = clock.CalculateEntityCount() == 1 ? (int)clock.GetSingleton<SimClock>().DayNumber : 0;
            return new Affordability(Homes(em), DisplacementLog.Events(em), today);
        }

        /// <summary>Every housed household that has paid for its home (a household just arrived has no month behind it).</summary>
        public static List<HouseholdCost> Homes(EntityManager em)
        {
            var list = new List<HouseholdCost>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            foreach (Household h in households)
            {
                if (h.IsHomeless || (h.MonthlyIncomeCents <= 0 && h.MonthlyRentCents <= 0)) continue;
                list.Add(new HouseholdCost(h.HomePosition.x, h.HomePosition.z, h.MonthlyRentCents, h.MonthlyIncomeCents, h.CashCents));
            }

            return list;
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_For = null;
            s_BuiltAt = float.MinValue;
        }
    }
}
