using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Building fires and the fire engines that answer them (issue #288,
    /// docs/design/SERVICES.md "Fire"). Once a calendar day every finished
    /// building, in persistent-id order, may catch fire, by its risk
    /// (<see cref="FireRules.DailyRiskPerMillion"/>: use, height, state of
    /// repair, the fire stations' prevention) against a roll of its own. Every
    /// second of the movement clock the fires (<see cref="CityFires"/>, which
    /// also hears the fire engines' calls) grow, spread, are fought and go
    /// out; this system then marks the buildings (<see cref="BuildingFire"/>)
    /// and applies the damage: the building's condition (<see cref="BuildingCondition"/>,
    /// issue #269) falls by it, and one lost or left at the bottom is
    /// abandoned, its households evicted and its firm premises gone, as an
    /// abandoned building is (<see cref="BuildingAgeingSystem"/>); renovation
    /// or rehabilitation then rebuilds it, or a developer replaces it.
    /// Saved by <see cref="FireSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ServiceDispatchSystem))]
    public sealed partial class FireSystem : SystemBase
    {
        /// <summary>Random stream id for buildings catching fire. Never reuse it for something else.</summary>
        public const uint Stream = 0xF12E1288u;

        /// <summary>Lets tests stop fires breaking out on their own (fires lit by hand still burn).</summary>
        public static bool IgnitionEnabled = true;

        ServiceDispatcher m_Handled;
        readonly List<FireEvent> m_Events = new List<FireEvent>();

        /// <summary>The fires burning in this world.</summary>
        public CityFires Fires { get; } = new CityFires();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            Fires.Seed = clock.WorldSeed;
            ServiceDispatcher dispatcher = Dispatcher();
            if (IgnitionEnabled && clock.StartedNewDay) Ignitions(clock, dispatcher);
            if (clock.StartedNewDay) ClearRepairedMarks(EntityManager);
            if (Fires.Count == 0) return;
            Step(clock.Tick, GameCalendar.YearOf(clock.CalendarMs), dispatcher);
        }

        /// <summary>The world's dispatcher, with the fire handler registered on it.</summary>
        ServiceDispatcher Dispatcher()
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            if (dispatcher != null && dispatcher != m_Handled)
            {
                dispatcher.Handle(FireRules.Kind, Fires);
                m_Handled = dispatcher;
            }

            return dispatcher;
        }

        /// <summary>The fires of a world, or null when it has no such system.</summary>
        public static CityFires Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<FireSystem>()?.Fires;

        /// <summary>
        /// Lights a fire in a building now (the console, tests, disasters).
        /// False when it is not a finished building, already burns or is a burnt-out shell.
        /// </summary>
        public bool Ignite(Entity building, ulong tick)
        {
            EntityManager em = EntityManager;
            if (!CanBurn(em, building)) return false;
            ulong id = PersistentIds.Of(em, building);
            Building b = em.GetComponentData<Building>(building);
            if (!Fires.Ignite(id, b.Footprint.Centre.x, b.Footprint.Centre.y, FightSeconds(b), Dispatcher(), tick)) return false;
            Mark(em, building, Fires.Fire(id));
            return true;
        }

        static bool CanBurn(EntityManager em, Entity e) =>
            em.Exists(e) && em.HasComponent<Building>(e) && em.HasComponent<PersistentId>(e)
            && !em.HasComponent<UnderConstruction>(e) && !em.HasComponent<UnderDemolition>(e)
            && BuildingFire.StateOf(em, e) != FireState.BurntOut;

        static int FightSeconds(in Building b) =>
            FireRules.FightSeconds(b.HousingArea + b.ShopsArea + b.OfficesArea + b.IndustryArea + b.FarmingArea);

        EntityQuery FinishedBuildings() => EntityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
            None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
        });

        /// <summary>A day's rolls: every building, in persistent-id order, against its risk.</summary>
        void Ignitions(in SimClock clock, ServiceDispatcher dispatcher)
        {
            EntityManager em = EntityManager;
            using EntityQuery query = FinishedBuildings();
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            if (entities.Length == 0) return;
            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++) order.Add(i);
            order.Sort((a, c) => ids[a].Value.CompareTo(ids[c].Value));

            ServiceCoverageMap coverage = null;
            bool anyCover = false;
            int year = GameCalendar.YearOf(clock.CalendarMs);
            long day = clock.DayNumber;
            foreach (int i in order)
            {
                Entity e = entities[i];
                Building b = buildings[i];
                ulong id = ids[i].Value;
                if (Fires.IsBurning(id) || BuildingFire.StateOf(em, e) == FireState.BurntOut) continue;
                int roll = FireRules.Roll(clock.WorldSeed, Stream, day, id);
                FireRiskCase risk = RiskCase(em, e, b, year);
                // Cover only lowers the risk: look it up only for a roll that could start a fire without it.
                if (roll >= FireRules.DailyRiskPerMillion(risk)) continue;
                if (coverage == null)
                {
                    coverage = ServiceBuildings.Coverage(em);
                    anyCover = coverage.AnyWith(FireRules.Effect);
                }

                if (anyCover)
                {
                    risk.Cover = coverage.Score(b.Footprint.Centre.x, b.Footprint.Centre.y, FireRules.Effect);
                    if (roll >= FireRules.DailyRiskPerMillion(risk)) continue;
                }

                if (Fires.Ignite(id, b.Footprint.Centre.x, b.Footprint.Centre.y, FightSeconds(b), dispatcher, clock.Tick))
                {
                    Mark(em, e, Fires.Fire(id));
                }
            }
        }

        static FireRiskCase RiskCase(EntityManager em, Entity e, in Building b, int year)
        {
            int condition;
            bool abandoned = false;
            if (em.HasComponent<BuildingCondition>(e))
            {
                BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
                condition = c.ConditionPermille;
                abandoned = c.Abandoned;
            }
            else
            {
                condition = BuildingAgeing.InitialCondition(b.BuiltYear > 0 ? year - b.BuiltYear : -1);
            }

            return new FireRiskCase
            {
                ConditionPermille = condition, Abandoned = abandoned, Floors = b.Floors,
                HousingArea = b.HousingArea, ShopsArea = b.ShopsArea, OfficesArea = b.OfficesArea,
                IndustryArea = b.IndustryArea, FarmingArea = b.FarmingArea,
            };
        }

        /// <summary>A second of the fires, then what it did to the buildings.</summary>
        void Step(ulong tick, int year, ServiceDispatcher dispatcher)
        {
            if (tick % SimConstants.TicksPerSecond != 0) return;
            EntityManager em = EntityManager;
            Dictionary<ulong, Entity> byId = BuildingsById(em, out List<FireSite> sites);

            // Buildings pulled down or replaced while burning take their fire with them.
            var gone = new List<ulong>();
            foreach (BuildingFireRecord f in Fires.Fires)
            {
                if (!byId.ContainsKey(f.Building)) gone.Add(f.Building);
            }

            foreach (ulong id in gone) Fires.Remove(id, dispatcher, tick);

            m_Events.Clear();
            Fires.Step(tick, dispatcher, () => sites, m_Events);
            bool emptied = false;
            foreach (FireEvent ev in m_Events)
            {
                if (!byId.TryGetValue(ev.Building, out Entity e)) continue;
                switch (ev.Kind)
                {
                    case FireEventKind.Lost:
                        emptied |= Damage(em, e, 1000, year);
                        break;
                    case FireEventKind.Out:
                        if (!ev.Lost) emptied |= Damage(em, e, ev.DamagePermille, year);
                        Scar(em, e, ev);
                        break;
                }
            }

            foreach (BuildingFireRecord f in Fires.Fires)
            {
                if (byId.TryGetValue(f.Building, out Entity e)) Mark(em, e, f);
            }

            // The housing market recounts its homes, evicting those living in buildings the fire emptied.
            if (emptied) BuildingPlacement.Bump(em);
        }

        /// <summary>Every finished building by persistent id, and those that can catch fire as sites for spreading.</summary>
        Dictionary<ulong, Entity> BuildingsById(EntityManager em, out List<FireSite> sites)
        {
            using EntityQuery query = FinishedBuildings();
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var byId = new Dictionary<ulong, Entity>(entities.Length);
            sites = new List<FireSite>(entities.Length);
            // The fire spread risk (issue #125): dense blocks and greenery carry a fire next door more easily.
            Core.Terrain.Layers.NumberLayer risk = FireRiskSession.Layer(em);
            if (risk != null && risk.IsEmpty) risk = null;
            for (int i = 0; i < entities.Length; i++)
            {
                byId[ids[i].Value] = entities[i];
                if (BuildingFire.StateOf(em, entities[i]) == FireState.BurntOut) continue;
                Building b = buildings[i];
                sites.Add(new FireSite
                {
                    Id = ids[i].Value, X = b.Footprint.Centre.x, Z = b.Footprint.Centre.y,
                    Radius = (b.Footprint.HalfSize.x + b.Footprint.HalfSize.y) * 0.5f, FightSeconds = FightSeconds(b),
                    SpreadExtraPercent = risk != null ? Core.Terrain.Layers.FireRisk.SpreadExtraPercent(risk.Sample(b.Footprint.Centre.x, b.Footprint.Centre.y)) : 0,
                });
            }

            sites.Sort((a, c) => a.Id.CompareTo(c.Id));
            return byId;
        }

        /// <summary>
        /// The fire's damage to the building's condition; at the bottom (or lost)
        /// it is abandoned and emptied. True when it was emptied now.
        /// </summary>
        static bool Damage(EntityManager em, Entity e, int damagePermille, int year)
        {
            BuildingCondition c;
            if (em.HasComponent<BuildingCondition>(e))
            {
                c = em.GetComponentData<BuildingCondition>(e);
            }
            else
            {
                Building b = em.GetComponentData<Building>(e);
                c = new BuildingCondition { ConditionPermille = (short)BuildingAgeing.InitialCondition(b.BuiltYear > 0 ? year - b.BuiltYear : -1) };
                em.AddComponentData(e, c);
            }

            int after = damagePermille >= 1000 ? 0 : FireRules.ConditionAfter(c.ConditionPermille, damagePermille);
            c.ConditionPermille = (short)after;
            bool emptied = false;
            if (!c.Abandoned && (damagePermille >= 1000 || after < BuildingAgeing.AbandonBelow))
            {
                c.Abandoned = true;
                if (em.HasComponent<FirmSiteSlot>(e)) em.RemoveComponent<FirmSiteSlot>(e);
                emptied = true;
            }

            em.SetComponentData(e, c);
            return emptied;
        }

        /// <summary>The marks a fire that went out leaves: a burnt-out shell, scorch marks, or none for a small one.</summary>
        static void Scar(EntityManager em, Entity e, in FireEvent ev)
        {
            int condition = em.HasComponent<BuildingCondition>(e) ? em.GetComponentData<BuildingCondition>(e).ConditionPermille : 1000;
            if (!ev.Lost && ev.DamagePermille < FireRules.ScarFromPermille)
            {
                if (em.HasComponent<BuildingFire>(e)) em.RemoveComponent<BuildingFire>(e);
                return;
            }

            Set(em, e, new BuildingFire
            {
                State = ev.Lost ? FireState.BurntOut : FireState.Damaged,
                DamagePercent = (byte)math.clamp(ev.Lost ? 100 : ev.DamagePermille / 10, 0, 100),
                ScarConditionPermille = (short)condition,
            });
        }

        static void Mark(EntityManager em, Entity e, BuildingFireRecord fire)
        {
            if (fire == null) return;
            Set(em, e, new BuildingFire
            {
                State = FireState.Burning,
                IntensityPercent = (byte)math.clamp(fire.IntensityPercent, 0, 100),
                DamagePercent = (byte)math.clamp(fire.DamagePermille / 10, 0, 100),
                ScarConditionPermille = 0,
            });
        }

        static void Set(EntityManager em, Entity e, in BuildingFire value)
        {
            if (em.HasComponent<BuildingFire>(e)) em.SetComponentData(e, value);
            else em.AddComponentData(e, value);
        }

        /// <summary>Marks of fires past go once the building is renovated or rebuilt (its condition rose above what the fire left).</summary>
        static void ClearRepairedMarks(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<BuildingFire>(), ComponentType.ReadOnly<BuildingCondition>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                BuildingFire fire = em.GetComponentData<BuildingFire>(e);
                if (fire.State == FireState.Burning || fire.State == FireState.None) continue;
                BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
                if (c.ConditionPermille > fire.ScarConditionPermille && !c.Abandoned) em.RemoveComponent<BuildingFire>(e);
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => IgnitionEnabled = true;
    }

    /// <summary>
    /// Fires in saved games (issue #288): the fires burning and the totals
    /// (<see cref="CityFires.Write"/>), then every building marked by fire
    /// (<see cref="BuildingFire"/>), in persistent-id order. After the
    /// buildings and the service vehicles (545), whose calls the fires hold.
    /// A save without it had no fires.
    /// </summary>
    [SaveSection]
    public sealed class FireSaveSection : SaveSection
    {
        public override string Id => "services.fires";
        public override int Version => CityFires.SaveVersion;
        public override int Order => 546;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            CityFires fires = FireSystem.Of(em.World) ?? new CityFires();
            fires.Write(w.Out);
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<BuildingFire>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
            w.Out.Write(order.Count);
            foreach (int i in order)
            {
                BuildingFire f = em.GetComponentData<BuildingFire>(entities[i]);
                w.WriteEntity(entities[i]);
                w.Out.Write((byte)f.State);
                w.Out.Write(f.IntensityPercent);
                w.Out.Write(f.DamagePercent);
                w.Out.Write(f.ScarConditionPermille);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            CityFires fires = FireSystem.Of(em.World) ?? new CityFires();
            fires.Read(r.In, r.Version);
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var f = new BuildingFire
                {
                    State = (FireState)r.In.ReadByte(),
                    IntensityPercent = r.In.ReadByte(),
                    DamagePercent = r.In.ReadByte(),
                    ScarConditionPermille = r.In.ReadInt16(),
                };
                if (e == Entity.Null || !em.Exists(e)) continue;
                if (em.HasComponent<BuildingFire>(e)) em.SetComponentData(e, f);
                else em.AddComponentData(e, f);
            }
        }

        public override void ReadMissing(SaveReader r) => FireSystem.Of(r.EntityManager.World)?.Clear();
    }
}
