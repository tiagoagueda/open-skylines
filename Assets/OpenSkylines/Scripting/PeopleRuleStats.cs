using OpenSkylines.Core.People;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Gives rulesets the population statistics (see docs/RULESETS.md):
    /// population, households, electors, workers, unemployed and
    /// unemployment_rate, read from the daily recount of the people model.
    /// </summary>
    public static class PeopleRuleStats
    {
        public static void Register()
        {
            RuleStats.Register("population", () => Read().Residents);
            RuleStats.Register("households", () => Read().Households);
            RuleStats.Register("electors", () => Read().Adults);
            RuleStats.Register("workers", () => Read().Workers);
            RuleStats.Register("unemployed", () => Read().JobSeekers);
            // Basis points: permille times ten.
            RuleStats.Register("unemployment_rate", () => Read().UnemploymentPermille * 10L);
        }

        static PopulationStats Read()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return default;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(PeopleSingleton));
            return query.TryGetSingletonEntity<PeopleSingleton>(out Entity e)
                ? world.EntityManager.GetComponentData<PopulationStats>(e)
                : default;
        }

        // After RuleStats clears itself (SubsystemRegistration) at start-up.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();
    }
}
