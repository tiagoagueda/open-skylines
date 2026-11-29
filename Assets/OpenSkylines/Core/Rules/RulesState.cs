using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Core.Rules
{
    // UnlockMode and ScenarioOutcome live in ScenarioEnd.cs (Unity-free, linked into the .NET tests).

    /// <summary>
    /// Singleton holding the rule state that belongs to the saved game:
    /// unlocks, objectives and the tax rates the municipality chose. Changed
    /// only by commands (see OpenSkylines.Commands.RulesCommands), read by any
    /// system through <see cref="RulesStateAccess"/>.
    /// </summary>
    public struct RulesState : IComponentData
    {
        public UnlockMode Mode;
        public ScenarioOutcome Outcome;

        /// <summary>
        /// The scenario is won or lost and the player chose to keep playing
        /// (<see cref="ScenarioEnd"/>). Until then the HUD asks whether to
        /// keep playing or stop, and the scenario's rules wait.
        /// </summary>
        public bool PlayingOn;
    }

    /// <summary>A feature the scenario locked at the start ("service.police", "transport.metro").</summary>
    [InternalBufferCapacity(0)]
    public struct LockedFeature : IBufferElementData
    {
        public FixedString64Bytes Id;
    }

    /// <summary>A feature unlocked during play, with the calendar time it happened.</summary>
    [InternalBufferCapacity(0)]
    public struct UnlockedFeature : IBufferElementData
    {
        public FixedString64Bytes Id;
        public long CalendarMs;
    }

    /// <summary>A scenario objective that has been met (or failed, when <see cref="Failed"/>).</summary>
    [InternalBufferCapacity(0)]
    public struct ObjectiveResult : IBufferElementData
    {
        public FixedString64Bytes Id;
        public long CalendarMs;
        public bool Failed;
    }

    /// <summary>A tax rate the municipality set, in basis points (100 = 1 %).</summary>
    [InternalBufferCapacity(0)]
    public struct TaxRateSetting : IBufferElementData
    {
        public FixedString64Bytes TaxId;
        public int RateBp;
    }

    /// <summary>
    /// Reading and creating the <see cref="RulesState"/> singleton. Main
    /// thread. With no singleton (a game that has not started rules yet)
    /// everything counts as unlocked and no tax has been set.
    /// </summary>
    public static class RulesStateAccess
    {
        public static bool TryGet(EntityManager em, out Entity entity)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RulesState>());
            return q.TryGetSingletonEntity<RulesState>(out entity);
        }

        public static Entity GetOrCreate(EntityManager em)
        {
            if (TryGet(em, out Entity entity))
            {
                return entity;
            }

            entity = em.CreateEntity(typeof(RulesState), typeof(LockedFeature), typeof(UnlockedFeature), typeof(ObjectiveResult), typeof(TaxRateSetting));
            em.SetName(entity, "RulesState");
            return entity;
        }

        public static RulesState State(EntityManager em) =>
            TryGet(em, out Entity e) ? em.GetComponentData<RulesState>(e) : default;

        /// <summary>
        /// True when the player may use a feature. Sandbox: always. Scenario:
        /// when the scenario never locked it, or it has been unlocked since.
        /// Feature ids are listed in docs/RULESETS.md ("Features"). In either
        /// mode, a feature an achievement unlocks stays locked until the game
        /// has that achievement (docs/ACHIEVEMENTS.md "Unlocks").
        /// </summary>
        public static bool IsUnlocked(EntityManager em, string featureId)
        {
            if (Achievements.AchievementContent.Current.IsFeatureLocked(featureId))
            {
                return false;
            }

            return !IsLockedByScenario(em, featureId);
        }

        /// <summary>True when the scenario's rules keep the feature locked (achievements aside; never in sandbox).</summary>
        public static bool IsLockedByScenario(EntityManager em, string featureId)
        {
            if (!TryGet(em, out Entity e) || em.GetComponentData<RulesState>(e).Mode == UnlockMode.AllUnlocked)
            {
                return false;
            }

            var id = new FixedString64Bytes(featureId);
            bool locked = false;
            foreach (LockedFeature l in em.GetBuffer<LockedFeature>(e, true))
            {
                if (l.Id == id)
                {
                    locked = true;
                    break;
                }
            }

            if (!locked)
            {
                return false;
            }

            foreach (UnlockedFeature u in em.GetBuffer<UnlockedFeature>(e, true))
            {
                if (u.Id == id)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The rate the municipality set for a tax, or <paramref name="fallbackBp"/> (the ruleset's default) when never set.</summary>
        public static int TaxRateBp(EntityManager em, string taxId, int fallbackBp)
        {
            if (!TryGet(em, out Entity e))
            {
                return fallbackBp;
            }

            var id = new FixedString64Bytes(taxId);
            foreach (TaxRateSetting t in em.GetBuffer<TaxRateSetting>(e, true))
            {
                if (t.TaxId == id)
                {
                    return t.RateBp;
                }
            }

            return fallbackBp;
        }

        public static bool HasObjective(EntityManager em, string objectiveId, out bool failed)
        {
            failed = false;
            if (!TryGet(em, out Entity e))
            {
                return false;
            }

            var id = new FixedString64Bytes(objectiveId);
            foreach (ObjectiveResult o in em.GetBuffer<ObjectiveResult>(e, true))
            {
                if (o.Id == id)
                {
                    failed = o.Failed;
                    return true;
                }
            }

            return false;
        }
    }
}

namespace OpenSkylines.Core.Rules
{
    /// <summary>
    /// Ids of features a scenario can lock, by family: "service.*" (one per
    /// service id of the ruleset), "transport.*", "utility.*", "zone.*" (one
    /// per land-use class id), "policy.*" and "tool.*". Systems check them with
    /// <see cref="RulesStateAccess.IsUnlocked"/> before offering a tool or
    /// building. Mods may use new ids in the same style.
    /// </summary>
    public static class Features
    {
        public const string ServicePrefix = "service.";
        public const string TransportPrefix = "transport.";
        public const string UtilityPrefix = "utility.";
        public const string ZonePrefix = "zone.";
        public const string PolicyPrefix = "policy.";
        public const string ToolPrefix = "tool.";

        public const string Police = "service.police";
        public const string Fire = "service.fire";
        public const string Health = "service.health";
        public const string EducationPrimary = "service.education_primary";
        public const string EducationSecondary = "service.education_secondary";
        public const string Garbage = "service.garbage";
        public const string Parks = "service.parks";
        public const string Deathcare = "service.deathcare";
        public const string Bus = "transport.bus";
        public const string Tram = "transport.tram";
        public const string Metro = "transport.metro";
        public const string Rail = "transport.rail";
        public const string Parking = "transport.parking";
        public const string Electricity = "utility.electricity";
        public const string Water = "utility.water";
        public const string Sewage = "utility.sewage";
        public const string Gas = "utility.gas";
        public const string Telecom = "utility.telecom";
        public const string Heating = "utility.heating";
        public const string Terraform = "tool.terraform";

        public static string Service(string serviceId) => ServicePrefix + serviceId;
        public static string Zone(string landUseClassId) => ZonePrefix + landUseClassId;
    }
}
