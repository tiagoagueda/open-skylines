using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Buildings age, are renovated, fall derelict and are abandoned (issue #269;
    /// docs/design/LAND.md, "Ageing and renovation"). Once a calendar month,
    /// every finished building, in persistent-id order, gets a
    /// <see cref="BuildingCondition"/> if it has none (from its age,
    /// <see cref="BuildingAgeing.InitialCondition"/>), then wears, may be
    /// renovated by its owner when that pays, and may be abandoned
    /// (<see cref="BuildingAgeing.Step"/>). An abandoned building is emptied:
    /// its homes leave the housing market (the households living there are
    /// evicted, as when a building comes down; <see cref="People.ZonedHousingMarket"/>)
    /// and its firm premises go. One brought back gets new premises. Derelict
    /// homes are less attractive (<see cref="BuildingAgeing.HomeQuality"/>), and
    /// abandoned buildings are taken as old enough to redevelop.
    /// Deterministic: one random number per building from a stream of its own.
    /// The conditions are saved with the buildings (<see cref="BuildingSaveSection"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(RedevelopmentSystem))]
    public partial class BuildingAgeingSystem : SystemBase
    {
        /// <summary>Random stream id for ageing and renovation. Never reuse it for something else.</summary>
        public const uint Stream = 0x7A0E1269u;

        /// <summary>Lets tests stop ageing.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// The municipality's encouragement to renovate, thousandths (1000 none,
        /// 2000 doubles the chance). Private owners' chance is raised further by the
        /// municipality's renovation grant (<see cref="BuildingOwners.RenovationGrantPermille"/>,
        /// issue #312; docs/design/LAND.md).
        /// </summary>
        public static int IncentivePermille = 1000;

        /// <summary>Changes every month the conditions are looked at, so the housing market re-reads how attractive its homes are.</summary>
        public static uint Revision { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !clock.StartedNewMonth) return;
            CompleteDependency();
            Run(EntityManager, clock);
        }

        /// <summary>Counts of what happened in a month, for tests and the log.</summary>
        public struct MonthResult
        {
            public int Looked;
            public int Renovated;
            public int Abandoned;
            public int Rehabilitated;
        }

        /// <summary>One month of ageing for every finished building.</summary>
        public static MonthResult Run(EntityManager em, in SimClock clock)
        {
            var result = new MonthResult();
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            if (entities.Length == 0) return result;

            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));

            RedevelopmentSystem.Demand(em, entities, buildings, out int housingDemand, out int businessDemand);
            Dictionary<Entity, int> residents = Residents(em);
            int year = GameCalendar.YearOf(clock.CalendarMs);
            Random random = SimRandom.ForTick(clock.WorldSeed, Stream, clock.Tick);
            Core.Terrain.Layers.NumberLayer landValue = LandValueSession.Layer(em);
            Transport.PortSession.Refresh(em); // the jetties' and tank farms' safety distances as placed now (#428)
            bool changed = false;
            foreach (int i in order)
            {
                float roll = random.NextFloat();
                Entity e = entities[i];
                Building b = buildings[i];
                result.Looked++;
                int built = b.BuiltYear > 0 ? year - b.BuiltYear : -1;
                if (!em.HasComponent<BuildingCondition>(e))
                {
                    em.AddComponentData(e, new BuildingCondition { ConditionPermille = (short)BuildingAgeing.InitialCondition(built) });
                }

                BuildingCondition condition = em.GetComponentData<BuildingCondition>(e);
                int age = condition.RenovatedYear > 0 ? year - condition.RenovatedYear : built;
                var weighed = new AgeingCase
                {
                    ConditionPermille = condition.ConditionPermille,
                    AgeYears = age,
                    OccupiedPermille = OccupiedPermille(em, e, b, residents),
                    LandValuePermille = LandValueSession.PlotPermille(landValue, b.Footprint),
                    DemandPermille = b.Homes > 0 ? housingDemand : businessDemand,
                    // How ready its owner is to pay for it (issue #274): 1000 for one without an owner yet.
                    // and the municipality's renovation grant (issue #312).
                    IncentivePermille = IncentivePermille * BuildingOwners.RenovationPermille(em, e, b) / 1000 * BuildingOwners.RenovationGrantPermille(em, e) / 1000,
                    Abandoned = condition.Abandoned,
                    // Homes and shops inside a tanker terminal's safety distance wear out unrenovated (issue #428).
                    InSafetyZone = Transport.TankerSession.InSafetyZone(b),
                };

                AgeingOutcome outcome = BuildingAgeing.Step(weighed, roll, out int after, out bool abandoned);
                condition.ConditionPermille = (short)after;
                condition.Abandoned = abandoned;
                if (outcome == AgeingOutcome.Renovated || outcome == AgeingOutcome.Rehabilitated)
                {
                    condition.RenovatedYear = (short)math.clamp(year, 1, short.MaxValue);
                    // The owner pays for it (issue #274).
                    BuildingOwners.PayRenovation(em, e, b);
                }

                em.SetComponentData(e, condition);
                switch (outcome)
                {
                    case AgeingOutcome.Renovated:
                        result.Renovated++;
                        break;
                    case AgeingOutcome.Abandoned:
                        result.Abandoned++;
                        Abandon(em, e);
                        changed = true;
                        break;
                    case AgeingOutcome.Rehabilitated:
                        result.Rehabilitated++;
                        BringBack(em, e, b);
                        changed = true;
                        break;
                }
            }

            // The housing market recounts its homes, evicting those living in abandoned buildings.
            if (changed) BuildingPlacement.Bump(em);
            Revision++;
            return result;
        }

        /// <summary>Empties a building: its firm premises go (the firm loses them, as in a demolition); its homes leave the market when it next recounts.</summary>
        static void Abandon(EntityManager em, Entity e)
        {
            if (em.HasComponent<FirmSiteSlot>(e)) em.RemoveComponent<FirmSiteSlot>(e);
        }

        /// <summary>A building brought back: new premises for firms if it has the floor area for them, as a new building gets.</summary>
        static void BringBack(EntityManager em, Entity e, in Building b)
        {
            if (em.HasComponent<FirmSiteSlot>(e) || b.Zone == 0 || b.FloorArea - b.HousingArea < BuildingPlacement.MinFirmFloorArea) return;
            em.AddComponentData(e, new FirmSiteSlot { Id = BuildingPlacement.Bump(em, true), FirmId = -1 });
        }

        /// <summary>Share of a building in use, thousandths: its homes lived in, else whether a firm has its premises; 1000 for one with neither.</summary>
        static int OccupiedPermille(EntityManager em, Entity e, in Building b, Dictionary<Entity, int> residents)
        {
            if (b.Homes > 0)
            {
                residents.TryGetValue(e, out int living);
                return math.min(1000, living * 1000 / b.Homes);
            }

            if (em.HasComponent<FirmSiteSlot>(e)) return em.GetComponentData<FirmSiteSlot>(e).FirmId >= 0 ? 1000 : 0;
            return 1000;
        }

        /// <summary>Households living in each building.</summary>
        static Dictionary<Entity, int> Residents(EntityManager em)
        {
            var residents = new Dictionary<Entity, int>();
            using EntityQuery households = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> data = households.ToComponentDataArray<Household>(Allocator.Temp);
            foreach (Household h in data)
            {
                if (h.HomeBuilding == Entity.Null) continue;
                residents.TryGetValue(h.HomeBuilding, out int n);
                residents[h.HomeBuilding] = n + 1;
            }

            return residents;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Enabled = true;
            IncentivePermille = 1000;
        }
    }

    /// <summary>
    /// Clears ruins on their own (issue #690), once a game day while the
    /// game's <c>GameSetup.ClearRuins</c> is on (<c>SetClearRuinsCommand</c>):
    /// every building <see cref="RuinRules.ShouldClear"/> picks, in
    /// persistent-id order, starts coming down as when the player demolishes
    /// it (<see cref="BuildingPlacement.Demolish(EntityManager, Entity)"/>).
    /// As with any demolition, a destroyed one's repair is no longer owed. No state of its own: the
    /// switch is saved with the setup, the rest is the buildings'.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(BuildingAgeingSystem))]
    [UpdateAfter(typeof(Disasters.DamageSystem))]
    public sealed partial class RuinClearanceSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (!Core.Setup.GameSetup.Current.ClearRuins || !SystemAPI.GetSingleton<SimClock>().StartedNewDay) return;
            CompleteDependency();
            Run(EntityManager);
        }

        /// <summary>Starts clearing every ruin there is now; returns how many.</summary>
        public static int Run(EntityManager em)
        {
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using EntityQuery query = em.CreateEntityQuery(finished);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var ruins = new List<(ulong id, Entity e)>();
            for (int i = 0; i < entities.Length; i++)
            {
                Entity e = entities[i];
                if (IsRuin(em, e, ids[i].Value)) ruins.Add((ids[i].Value, e));
            }

            ruins.Sort((a, b) => a.id.CompareTo(b.id));
            int cleared = 0;
            foreach ((ulong id, Entity e) in ruins)
            {
                if (BuildingPlacement.Demolish(em, e)) cleared++;
            }

            return cleared;
        }

        static bool IsRuin(EntityManager em, Entity e, ulong id)
        {
            Core.Services.FireState fire = BuildingFire.StateOf(em, e);
            bool abandoned = BuildingCondition.IsAbandoned(em, e);
            Core.Disasters.DamageRecord damage = Disasters.DisasterDamage.City.Record(Core.Disasters.DamageTarget.Building, id);
            bool destroyed = damage != null && damage.PeakPermille >= Core.Disasters.DamageRules.DestroyedFrom;
            if (!abandoned && !destroyed && fire != Core.Services.FireState.BurntOut) return false; // most buildings
            return RuinRules.ShouldClear(abandoned, fire == Core.Services.FireState.BurntOut, fire == Core.Services.FireState.Burning,
                damage != null, destroyed, HeritageProtection.IsProtected(em, e));
        }
    }
}
