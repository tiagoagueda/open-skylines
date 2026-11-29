using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// Tornadoes in the game (issue #349, <see cref="TornadoKind"/>;
    /// docs/design/DISASTERS.md "Tornado"). A tornado disaster strikes on the
    /// calendar at once, but the tornado itself runs on the movement clock,
    /// as fires do: each tick, a tornado just made is announced to the city's
    /// warnings (<see cref="WarningSession"/>) on the movement clock along its
    /// track, and touches down the lead the warning facilities give later
    /// (the weather radar's minutes, or the national notice's one minute).
    /// Then every second it moves on along its track: buildings and service
    /// buildings it passes are damaged by the strongest gust they felt
    /// through the shared damage model (<see cref="DisasterDamage.Hit"/>,
    /// raised to the share destroyed), overhead power lines it crosses come
    /// down for the storm crews to mend (<see cref="StormSession.Lines"/>),
    /// and the casualties are counted by the share destroyed and the share
    /// the warning reached. When it lifts, its impact ends
    /// (<see cref="TornadoKind.Lifted"/>) and its toll is reported. Notices
    /// for the warning, the touchdown and the lift. Its state is the
    /// disaster's data, saved with the scheduler. Before the warnings, so a
    /// tornado is announced on its own clock before the warnings would
    /// follow it on the calendar.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(DisasterSystem))]
    [UpdateBefore(typeof(WarningSystem))]
    public sealed partial class TornadoSystem : SystemBase
    {
        readonly List<TornadoEvent> m_Events = new List<TornadoEvent>();
        List<TornadoSite> m_Sites;
        Dictionary<ulong, Entity> m_ById;

        /// <summary>Random stream of who a tornado kills or hurts (issue #580). Never reuse it.</summary>
        public const uint CasualtyStream = 0x70E4_0580u;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || scheduler.Active.Count == 0) return;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            CompleteDependency();
            double now = clock.MovementSeconds;
            bool second = clock.Tick % SimConstants.TicksPerSecond == 0;
            m_Sites = null;
            m_ById = null;

            foreach (Disaster d in new List<Disaster>(scheduler.Active))
            {
                if (d.KindId != DisasterIds.Tornado || !(d.Data is Tornado t) || d.Phase == DisasterPhase.Warning) continue;

                // Ended by hand (or its times ran out): it lifts where it is.
                if (d.Phase != DisasterPhase.Impact)
                {
                    if (t.Stage != TornadoStage.Over)
                    {
                        t.Lift(now, null);
                        Finish(scheduler, d, t, clock);
                    }

                    continue;
                }

                if (t.Stage == TornadoStage.Forming) Form(d, t, clock);
                else KeepWarning(d, t, clock);
                if (!second) continue;

                m_Events.Clear();
                t.Step(now, () => Sites(t), m_Events);
                var toll = new DisasterToll();
                BuildingHits hits = null;
                foreach (TornadoEvent e in m_Events)
                {
                    switch (e.Kind)
                    {
                        case TornadoEventKind.Touchdown:
                            NotifyTouchdown(d, t, clock.CalendarMs);
                            break;
                        case TornadoEventKind.Damage:
                            if (m_ById == null || !m_ById.TryGetValue(e.Building, out Entity entity) || !EntityManager.Exists(entity)) break;
                            DamageOutcome o = DisasterDamage.Hit(EntityManager, entity, e.DamagePermille, DisasterHazard.Wind, d.Id, raise: true);
                            toll.Add(o.Toll);

                            // The people inside, by the share it destroyed and the share warned (issue #580).
                            CasualtyChance chance = TornadoDamage.ChanceBetween(e.BeforePermille, e.DamagePermille, e.WarnedBp);
                            if (chance.None) break;
                            hits ??= new BuildingHits { OutdoorsShare = 1.0 }; // out of doors by a building it wrecks, the flying debris is as deadly as the roof coming in (#580)
                            AddHit(hits, entity, chance);
                            break;
                    }
                }

                if (hits != null)
                {
                    // Everyone in what it hit this second: at home, at work or at school there; the tick tells the seconds apart.
                    CasualtyCount people = DisasterCasualties.InBuildings(EntityManager, hits, d.Id, CasualtyStream, clock.Tick, clock);
                    t.CountCasualties(people.Deaths, people.Injured);
                }

                if (t.Stage == TornadoStage.OnGround || m_Events.Count > 0) toll.CostCents += DownLines(t, clock);
                if (!toll.IsZero) scheduler.Report(d, toll, clock.CalendarMs);
                if (t.Stage == TornadoStage.Over) Finish(scheduler, d, t, clock);
            }

            m_Sites = null;
            m_ById = null;
        }

        /// <summary>A building or service building the tornado damaged, with the chances of the people in it.</summary>
        void AddHit(BuildingHits hits, Entity entity, in CasualtyChance chance)
        {
            if (EntityManager.HasComponent<Building>(entity))
            {
                Building b = EntityManager.GetComponentData<Building>(entity);
                hits.Add(entity, b.Footprint.Centre.x, b.Footprint.Centre.y, math.cmax(b.Footprint.HalfSize), chance);
            }
            else if (EntityManager.HasComponent<ServiceBuilding>(entity))
            {
                float2 p = EntityManager.GetComponentData<ServiceBuilding>(entity).Position;
                hits.Add(entity, p.x, p.y, 15f, chance);
            }
        }

        // ------------------------------------------------------------------ the warning

        /// <summary>
        /// A new tornado: the lead the city's warning facilities give where it
        /// forms, announced on the movement clock with its track, and its
        /// touchdown that lead from now.
        /// </summary>
        void Form(Disaster d, Tornado t, in SimClock clock)
        {
            double now = clock.MovementSeconds;
            WarningSession.Refresh(EntityManager, clock.DayNumber);
            WarningLead lead = WarningSession.LeadFor(HazardKinds.Tornado, t.StartX, t.StartZ);
            t.Form(now, lead.Seconds);
            Announce(d, t, clock);
            if (t.LeadSeconds > WarningRules.UsefulLeadSeconds) NotifyWarning(d, t, clock.CalendarMs);
        }

        /// <summary>Announces (again) the tornado's warning on the movement clock, from where it touches down along its track.</summary>
        static void Announce(Disaster d, Tornado t, in SimClock clock)
        {
            WarningCentre centre = WarningSession.Centre;
            long nowMs = (long)(clock.MovementSeconds * 1000d);
            long touchdownMs = (long)(t.TouchdownSeconds * 1000d);
            // Announced at the touchdown less the lead: it goes out at once (or never, without a lead).
            long announcedMs = Math.Min(nowMs, touchdownMs - (long)(t.LeadSeconds * 1000d));
            centre.Announce(HazardKinds.Tornado, d.Id, WarningClock.Movement, t.StartX, t.StartZ, t.ReachM + 100f, touchdownMs, announcedMs,
                WarningSession.Network, t.WarningPath());
        }

        /// <summary>
        /// The warnings follow every disaster on the calendar; one that got to
        /// a tornado first (a storm's chained one, a game loaded without the
        /// warnings) is replaced by the tornado's own, on its clock.
        /// </summary>
        static void KeepWarning(Disaster d, Tornado t, in SimClock clock)
        {
            WarningCentre centre = WarningSession.Centre;
            DisasterWarning w = centre.Find(HazardKinds.Tornado, d.Id);
            if (w == null || w.Clock == WarningClock.Movement) return;
            centre.End(HazardKinds.Tornado, d.Id, (long)(clock.MovementSeconds * 1000d));
            Announce(d, t, clock);
        }

        /// <summary>The share of the people at a place the tornado's warning reached in time, basis points.</summary>
        static int WarnedBp(DisasterWarning w, float x, float z)
        {
            if (w == null) return 0;
            WarningReach reach = w.ReachAt(x, z);
            if (!reach.Any) return 0;
            return reach.LeadMs / 1000d > WarningRules.UsefulLeadSeconds ? reach.ShareBp : 0;
        }

        // ------------------------------------------------------------------ what is in its way

        /// <summary>Every finished building and service building as the tornado sees it, in persistent-id order (built once a step).</summary>
        List<TornadoSite> Sites(Tornado t)
        {
            if (m_Sites != null) return m_Sites;
            EntityManager em = EntityManager;
            m_Sites = new List<TornadoSite>();
            m_ById = new Dictionary<ulong, Entity>();
            DisasterWarning w = WarningSession.Centre.Find(HazardKinds.Tornado, t.Id);

            using (EntityQuery q = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            }))
            {
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                using NativeArray<Building> buildings = q.ToComponentDataArray<Building>(Allocator.Temp);
                using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
                for (int i = 0; i < entities.Length; i++)
                {
                    Building b = buildings[i];
                    float x = b.Footprint.Centre.x, z = b.Footprint.Centre.y;
                    m_ById[ids[i].Value] = entities[i];
                    m_Sites.Add(new TornadoSite
                    {
                        Id = ids[i].Value, X = x, Z = z, Radius = math.cmax(b.Footprint.HalfSize),
                        Construction = TornadoDamage.ConstructionOf(b.Floors, b.FloorArea, b.IndustryArea, b.FarmingArea),
                        Homes = BuildingCondition.IsAbandoned(em, entities[i]) ? 0 : b.Homes, Jobs = b.Jobs, WarnedBp = WarnedBp(w, x, z),
                    });
                }
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<ServiceBuilding>(), ComponentType.ReadOnly<PersistentId>()))
            {
                using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
                using NativeArray<ServiceBuilding> services = q.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
                using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
                for (int i = 0; i < entities.Length; i++)
                {
                    if (em.HasComponent<UnderConstruction>(entities[i]) || em.HasComponent<UnderDemolition>(entities[i])) continue;
                    float2 p = services[i].Position;
                    m_ById[ids[i].Value] = entities[i];
                    m_Sites.Add(new TornadoSite
                    {
                        Id = ids[i].Value, X = p.x, Z = p.y, Radius = 15f, Construction = WindConstruction.House, WarnedBp = WarnedBp(w, p.x, p.y),
                    });
                }
            }

            m_Sites.Sort((a, c) => a.Id.CompareTo(c.Id));
            return m_Sites;
        }

        /// <summary>
        /// Overhead power lines where the tornado is now: one whose span
        /// passes through a gust strong enough to snap its poles or buckle its
        /// pylons comes down. The repairs' cost, cents.
        /// </summary>
        long DownLines(Tornado t, in SimClock clock)
        {
            if (t.Stage != TornadoStage.OnGround && t.Stage != TornadoStage.Over) return 0;
            EntityManager em = EntityManager;
            StormLines lines = StormSession.Lines;
            (double cx, double cz) = t.Now;
            double s = Math.Min(t.TravelledM, t.LengthM);
            float reach = t.ReachM;
            long hour = clock.CalendarMs / DisasterTime.Hour;
            long cents = 0;
            bool any = false;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<UtilityLine> data = q.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            using NativeArray<PersistentId> ids = q.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var order = new List<int>(ids.Length);
            for (int i = 0; i < ids.Length; i++) order.Add(i);
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
            foreach (int i in order)
            {
                UtilityLine line = data[i];
                ulong id = ids[i].Value;
                if (lines.IsDown(id) || !em.Exists(line.A) || !em.Exists(line.B) || !em.HasComponent<UtilityPoint>(line.A) || !em.HasComponent<UtilityPoint>(line.B)) continue;
                float3 a = em.GetComponentData<UtilityPoint>(line.A).Position, b = em.GetComponentData<UtilityPoint>(line.B).Position;

                // The span's point nearest the tornado's centre.
                double abx = b.x - a.x, abz = b.z - a.z, len2 = abx * abx + abz * abz;
                double u = len2 > 1e-6 ? Math.Max(0, Math.Min(1, ((cx - a.x) * abx + (cz - a.z) * abz) / len2)) : 0;
                double px = a.x + abx * u, pz = a.z + abz * u;
                double dx = px - cx, dz = pz - cz;
                if (dx * dx + dz * dz > (double)reach * reach) continue;

                LineType type = UtilityCatalog.Line(line.Type.ToString());
                if (type == null || !type.Overhead || type.Kind != Core.Networks.UtilityKind.Power) continue;
                bool pylons = type.Rating >= 600;
                if (t.GustAt(s, px, pz) < TornadoDamage.LineDownMs(pylons)) continue;
                if (!lines.BringDown(id, type.Rating, hour)) continue;
                cents += StormRules.LineRepairCents(type.Rating);
                any = true;
            }

            if (any) BumpNetworks(em);
            return cents;
        }

        /// <summary>The power network is solved again: a line came down.</summary>
        static void BumpNetworks(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(UtilityNetworks));
            if (!q.TryGetSingletonEntity<UtilityNetworks>(out Entity e)) return;
            UtilityNetworks n = em.GetComponentData<UtilityNetworks>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        // ------------------------------------------------------------------ the end

        /// <summary>It lifted: the casualties to the toll, the impact over, the notice.</summary>
        static void Finish(DisasterScheduler scheduler, Disaster d, Tornado t, in SimClock clock)
        {
            if (t.TollReported) return;
            DisasterToll casualties = t.TakeToll();
            if (!casualties.IsZero) scheduler.Report(d, casualties, clock.CalendarMs);
            TornadoKind.Lifted(d, clock.CalendarMs);
            NotifyLifted(d, t, clock.CalendarMs);
        }

        // ------------------------------------------------------------------ notices

        /// <summary>The compass point a heading (radians clockwise from north) is towards, translated.</summary>
        static string Towards(float heading)
        {
            int point = (int)Math.Round(heading / (Math.PI / 4)) & 7;
            switch (point)
            {
                case 0: return Translations.T("north");
                case 1: return Translations.T("north-east");
                case 2: return Translations.T("east");
                case 3: return Translations.T("south-east");
                case 4: return Translations.T("south");
                case 5: return Translations.T("south-west");
                case 6: return Translations.T("west");
                default: return Translations.T("north-west");
            }
        }

        static float3 Where(Tornado t)
        {
            (double x, double z) = t.Now;
            return new float3((float)x, 0f, (float)z);
        }

        static void NotifyWarning(Disaster d, Tornado t, long nowMs)
        {
            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Tornado warning"),
                Translations.T("A rotating storm is on the radar: a tornado is expected to touch down in about {0}, moving {1}. Take shelter on the lowest floor, in an inner room away from windows.",
                    WarningReadout.Duration(t.LeadSeconds), Towards(t.Heading)),
                Where(t), alert: AlertKind.DisasterWarning);
        }

        static void NotifyTouchdown(Disaster d, Tornado t, long nowMs)
        {
            string body = Translations.T("A tornado ({0}, gusts up to {1}) has touched down and is moving {2} at {3}.",
                t.RatingName, DisplayUnits.Speed(t.PeakMs * 3.6), Towards(t.Heading), DisplayUnits.Speed(t.SpeedMs * 3.6));
            body += " " + (t.LeadSeconds > WarningRules.UsefulLeadSeconds
                ? Translations.T("The warning went out {0} before.", WarningReadout.Duration(t.LeadSeconds))
                : t.LeadSeconds > 0
                    ? Translations.T("The national notice came only {0} before: few near it could take shelter in time.", WarningReadout.Duration(t.LeadSeconds))
                    : Translations.T("There was no warning: people are caught where they are."));
            NotificationFeed.Post(nowMs, NotificationArea.Environment, Importance.Critical, Translations.T("Tornado"), body, Where(t),
                alert: t.LeadSeconds > 0 ? AlertKind.None : AlertKind.DisasterWarning);
        }

        static void NotifyLifted(Disaster d, Tornado t, long nowMs)
        {
            DisasterToll toll = d.Toll;
            string body = Translations.T("The {0} tornado has lifted after {1} on the ground.", t.RatingName, DisplayUnits.Length(t.TravelledM));
            body += " " + (toll.Damaged + toll.Destroyed == 0
                ? Translations.T("It did no damage to the city.")
                : Translations.T("{0} buildings damaged and {1} destroyed; {2} dead and {3} injured. Repairs: {4}.",
                    DisplayUnits.Count(toll.Damaged), DisplayUnits.Count(toll.Destroyed), DisplayUnits.Count(toll.Deaths), DisplayUnits.Count(toll.Injured),
                    DisplayUnits.Money(toll.CostCents / 100.0)));
            NotificationFeed.Post(nowMs, NotificationArea.Environment, toll.Destroyed > 0 || toll.Deaths > 0 ? Importance.Warning : Importance.Info,
                Translations.T("Tornado over"), body, Where(t));
        }
    }
}
