using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// What a meteor does to the city (issue #355, <see cref="MeteorKind"/>;
    /// docs/design/DISASTERS.md "Meteor"). Each step it follows the meteor
    /// disasters of <see cref="DisasterSession"/>:
    /// <list type="bullet">
    /// <item>A meteor the sky surveys saw (warned when scheduled): the warning
    /// notice, with the predicted point, the time left and the danger zone,
    /// and an evacuation of that zone (<see cref="EvacuationSystem"/>, #358)
    /// until a day after the impact.</item>
    /// <item>At the impact, once: the dead and hurt among those at home and not
    /// evacuated, the damage to buildings, services and lines from the shock
    /// wave and to roads from the crater and its ejecta
    /// (<see cref="DisasterDamage"/>, #360), fires the fireball lights
    /// (<see cref="FireSystem.Ignite"/>), the crater dug through layer 1
    /// (<see cref="Terraformer.Deposit"/>) and the buildings it dug out
    /// removed; the toll reported to the scheduler; the impact notice.</item>
    /// <item>When it is over, the toll's notice.</item>
    /// </list>
    /// All of it reads saved state (the disaster's <see cref="MeteorStrike"/>
    /// flags), in persistent-id order, so a save between the impact and this
    /// step, or a replay, does the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    public sealed partial class MeteorSystem : SystemBase
    {
        /// <summary>Random stream of who dies and who is hurt ("METD"). Never reuse it.</summary>
        public const uint CasualtyStream = 0x4D455444u;

        /// <summary>How long after the impact the evacuation lasts (the fires, the search).</summary>
        public const long EvacuationAfterMs = DisasterTime.Day;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            DisasterEvents.Raised += OnDisasterEvent;
        }

        protected override void OnDestroy() => DisasterEvents.Raised -= OnDisasterEvent;

        protected override void OnUpdate()
        {
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            Follow(EntityManager, s, clock);
        }

        /// <summary>Warns, evacuates and strikes for every meteor that is due (main thread).</summary>
        public static void Follow(EntityManager em, DisasterScheduler s, in SimClock clock)
        {
            var due = new List<Disaster>();
            foreach (Disaster d in s.Active)
            {
                if (MeteorKind.Of(d) != null) due.Add(d);
            }

            // One that struck and ended in the same step (ended by hand) is already in the history.
            foreach (Disaster d in s.History)
            {
                MeteorStrike m = MeteorKind.Of(d);
                if (m != null && m.Struck && !m.Applied) due.Add(d);
            }

            foreach (Disaster d in due)
            {
                MeteorStrike m = MeteorKind.Of(d);
                if (d.Warned && !m.Announced && !m.Struck)
                {
                    m.Announced = true;
                    Warn(em, d, m, clock.CalendarMs);
                }

                if (m.Struck && !m.Applied)
                {
                    m.Applied = true;
                    Strike(em, s, d, m, clock);
                }
            }
        }

        // ------------------------------------------------------------------ warning and response

        /// <summary>The warning notice and the evacuation of the danger zone around the predicted point.</summary>
        static void Warn(EntityManager em, Disaster d, MeteorStrike m, long nowMs)
        {
            double hours = Math.Max(0, d.ImpactMs - nowMs) / (double)DisasterTime.Hour;
            (double px, double pz) = m.PredictedAt(d.Place.X, d.Place.Z, hours);
            double error = MeteorOdds.ErrorM(hours);
            double radius = m.DangerRadiusM + error;

            EvacuationLedger ledger = EvacuationSystem.Of(em.World);
            bool evacuating = false;
            if (ledger != null && ledger.ZoneAt((float)px, (float)pz) == null)
            {
                var zone = new EvacuationZone
                {
                    Reason = Translations.Mark("Meteor"),
                    Source = EvacuationSource.Disaster,
                    SourceId = d.Id,
                    UntilMs = d.ImpactMs + EvacuationAfterMs,
                };
                zone.Circles.Add(new EvacuationCircle((float)px, (float)pz, (float)radius));
                m.EvacuationZoneId = ledger.Order(zone, nowMs);
                evacuating = m.EvacuationZoneId > 0;
            }

            string body = Translations.T("The sky surveys have found a body about {0} across that will strike near here in about {1} hours, within {2} of the point marked.",
                DisplayUnits.Length(m.Body.DiameterM), DisplayUnits.Number(hours, "0.#"), DisplayUnits.Length(error));
            body += " " + (evacuating
                ? Translations.T("Everyone within {0} of it is being evacuated.", DisplayUnits.Length(radius))
                : Translations.T("Order the evacuation of everyone within {0} of it.", DisplayUnits.Length(radius)));
            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Meteor coming"), body, new float3((float)px, 0f, (float)pz));
        }

        // ------------------------------------------------------------------ the impact

        /// <summary>The dead and hurt, the damage, the fires, the crater, the toll and the notice.</summary>
        static void Strike(EntityManager em, DisasterScheduler s, Disaster d, MeteorStrike m, in SimClock clock)
        {
            float x = d.Place.X, z = d.Place.Z;
            long now = clock.CalendarMs;
            MeteorCrater crater = m.Crater;
            float reach = (float)m.ReachM;
            float minX = x - reach, minZ = z - reach, maxX = x + reach, maxZ = z + reach;

            // The people first, while they are still in their homes.
            (int deaths, int injured) = Casualties(em, d, m, clock);

            // The shock wave on buildings, services and lines; the crater and its ejecta on roads.
            DamageSummary blast = DisasterDamage.Where(em, (px, pz) => m.HitAt(Distance(px, pz, x, z)).SeverityPermille, DisasterHazard.Impact, d.Id,
                DamageTargets.Buildings | DamageTargets.Services | DamageTargets.Lines, minX, minZ, maxX, maxZ);
            DamageSummary ground = crater.None
                ? default
                : DisasterDamage.Where(em, (px, pz) => m.GroundHitPermille(Distance(px, pz, x, z)), DisasterHazard.Impact, d.Id,
                    DamageTargets.Roads, minX, minZ, maxX, maxZ);

            m.Fires = Ignite(em, m, x, z, clock.Tick);
            int dugOut = crater.None ? 0 : Dig(em, crater, x, z);

            DisasterToll toll = blast.Toll;
            toll.Add(ground.Toll);
            toll.Deaths += deaths;
            toll.Injured += injured;
            s.Report(d, toll, now);

            Notify(d, m, d.Toll, dugOut, now);
        }

        static double Distance(float px, float pz, float x, float z)
        {
            double dx = px - x, dz = pz - z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>
        /// Among those at home and not evacuated, each person dies or is hurt
        /// with the chances of the damage where they live, drawn per person
        /// from (world seed, <see cref="CasualtyStream"/>, the disaster, the person).
        /// </summary>
        static (int deaths, int injured) Casualties(EntityManager em, Disaster d, MeteorStrike m, in SimClock clock)
        {
            EvacuationLedger ledger = EvacuationSystem.Of(em.World);
            var dead = new List<(Entity household, ulong person)>();
            int injured = 0;
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            foreach (Entity e in households)
            {
                Household h = em.GetComponentData<Household>(e);
                if (h.IsHomeless) continue;
                MeteorHit hit = m.HitAt(Distance(h.HomePosition.x, h.HomePosition.z, d.Place.X, d.Place.Z));
                if (hit.DeathsPer10000 <= 0 && hit.InjuredPer10000 <= 0) continue;
                if (ledger != null && ledger.IsAway(h.Id, clock.CalendarMs)) continue;
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                for (int i = 0; i < members.Length; i++)
                {
                    ulong person = members[i].Id;
                    double u = DisasterRandom.For(clock.WorldSeed, CasualtyStream, d.Id, person).NextDouble() * 10_000.0;
                    if (u < hit.DeathsPer10000) dead.Add((e, person));
                    else if (u < hit.DeathsPer10000 + (10_000.0 - hit.DeathsPer10000) * hit.InjuredPer10000 / 10_000.0) injured++;
                }
            }

            return (Die(em, dead), injured);
        }

        /// <summary>The dead leave their households and jobs and are counted; households left empty go.</summary>
        static int Die(EntityManager em, List<(Entity household, ulong person)> dead)
        {
            int n = 0;
            foreach ((Entity e, ulong id) in dead)
            {
                if (!em.Exists(e)) continue;
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e);
                for (int i = 0; i < members.Length; i++)
                {
                    if (members[i].Id != id) continue;
                    if (members[i].JobId >= 0) CityMarkets.Jobs.Release(members[i].JobId, id);
                    members.RemoveAt(i);
                    n++;
                    break;
                }
            }

            if (n == 0) return 0;
            using (EntityQuery q = em.CreateEntityQuery(typeof(PopulationStats)))
            {
                if (q.CalculateEntityCount() == 1)
                {
                    Entity statsEntity = q.GetSingletonEntity();
                    PopulationStats stats = em.GetComponentData<PopulationStats>(statsEntity);
                    stats.DeathsThisMonth += n;
                    stats.DeathsThisYear += n;
                    em.SetComponentData(statsEntity, stats);
                }
            }

            HouseholdOps.RemoveEmptyHouseholds(em);
            return n;
        }

        /// <summary>Sets on fire the buildings the fireball's heat reaches and the blast left standing, in persistent-id order.</summary>
        static int Ignite(EntityManager em, MeteorStrike m, float x, float z, ulong tick)
        {
            double radius = MeteorPhysics.FireRadius(m.Entry);
            FireSystem fires = em.World.GetExistingSystemManaged<FireSystem>();
            if (radius <= 0 || fires == null) return 0;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var order = new List<int>();
            for (int i = 0; i < entities.Length; i++)
            {
                if (Distance(buildings[i].Footprint.Centre.x, buildings[i].Footprint.Centre.y, x, z) <= radius) order.Add(i);
            }

            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
            int lit = 0;
            foreach (int i in order)
            {
                Entity e = entities[i];
                if (!m.HitAt(Distance(buildings[i].Footprint.Centre.x, buildings[i].Footprint.Centre.y, x, z)).Ignites) continue;
                if (DisasterDamage.StateOf(em, e) == Core.Disasters.DamageState.Destroyed) continue;
                if (fires.Ignite(e, tick)) lit++;
            }

            return lit;
        }

        /// <summary>
        /// Digs the crater through layer 1 (the bowl, the rim and the ejecta
        /// round it, free: nature's earthworks) and removes the zoned
        /// buildings it dug out. Returns how many it removed.
        /// </summary>
        static int Dig(EntityManager em, in MeteorCrater crater, float x, float z)
        {
            TerrainMap map = MapSession.Current;
            if (map != null)
            {
                MeteorCrater c = crater;
                float reach = (float)(3.0 * c.RadiusM);
                Terraformer.Deposit(map, new float4(x - reach, z - reach, x + reach, z + reach),
                    p => (float)c.ShapeAt(Distance(p.x, p.y, x, z)));
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            int removed = 0;
            for (int i = 0; i < entities.Length; i++)
            {
                if (Distance(buildings[i].Footprint.Centre.x, buildings[i].Footprint.Centre.y, x, z) > crater.RadiusM) continue;
                em.DestroyEntity(entities[i]);
                removed++;
            }

            if (removed > 0) BuildingPlacement.Bump(em);
            return removed;
        }

        // ------------------------------------------------------------------ notices

        static void Notify(Disaster d, MeteorStrike m, in DisasterToll toll, int dugOut, long nowMs)
        {
            var where = new float3(d.Place.X, 0f, d.Place.Z);
            string size = DisplayUnits.Length(m.Body.DiameterM);
            string body = m.Airburst
                ? Translations.T("A meteor about {0} across burst {1} up with the energy of {2} kilotonnes of TNT.", size,
                    DisplayUnits.Length(m.BurstAltitudeM), DisplayUnits.Number(m.EnergyKt, m.EnergyKt < 10 ? "0.#" : "#,0"))
                : Translations.T("A meteor about {0} across struck the ground, leaving a crater {1} across.", size, DisplayUnits.Length(m.CraterDiameterM));
            if (!toll.IsZero || m.Fires > 0)
            {
                body += " " + Translations.T("{0} buildings destroyed, {1} damaged, {2} set on fire; {3} dead, {4} hurt.",
                    DisplayUnits.Count(Math.Max(toll.Destroyed, dugOut)), DisplayUnits.Count(toll.Damaged), DisplayUnits.Count(m.Fires),
                    DisplayUnits.Count(toll.Deaths), DisplayUnits.Count(toll.Injured));
            }
            else
            {
                body += " " + Translations.T("It did no harm.");
            }

            if (!d.Warned) body += " " + Translations.T("It came without warning.");
            Importance importance = toll.IsZero && m.Fires == 0 ? Importance.Info : Importance.Critical;
            NotificationFeed.Post(nowMs, NotificationArea.Environment, importance, Translations.T("Meteor strike"), body, where);
        }

        static void OnDisasterEvent(DisasterEvent e)
        {
            Disaster d = e.Disaster;
            if (e.What != DisasterEventKind.Over || d == null || d.KindId != DisasterIds.Meteor) return;
            DisasterToll t = d.Toll;
            if (t.IsZero) return;
            NotificationFeed.Post(e.NowMs, NotificationArea.Environment, Importance.Info, Translations.T("Meteor strike: the toll"),
                Translations.T("The meteor strike is over: {0} buildings damaged, {1} destroyed, {2} dead, {3} hurt; damage {4}.",
                    DisplayUnits.Count(t.Damaged), DisplayUnits.Count(t.Destroyed), DisplayUnits.Count(t.Deaths), DisplayUnits.Count(t.Injured),
                    DisplayUnits.Money(t.CostCents / 100.0)),
                new float3(d.Place.X, 0f, d.Place.Z));
        }
    }
}
