using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// What an earthquake does to the city (issue #346, docs/design/DISASTERS.md
    /// "Earthquake"). Sets <see cref="EarthquakeKind.Shake"/>, which the
    /// earthquake disaster calls for its main shock and each aftershock while
    /// the scheduler steps (<see cref="DisasterSystem"/>): every building,
    /// service building, road segment (bridges and viaducts by their own
    /// curves) and utility line, in persistent-id order, is shaken by the
    /// quake at its place on its own ground (<see cref="Earthquake.At"/>) and
    /// damaged by its fragility (<see cref="SeismicFragility"/>: the building
    /// code of its year from the ruleset, its height and condition,
    /// liquefaction) through the shared damage model
    /// (<see cref="DisasterDamage.Hit"/>: emptied, closed, cut, repaired over
    /// time and paid for there); damaged buildings may catch fire
    /// (<see cref="FireSystem.Ignite"/>; half as often when the early warning
    /// shut the gas off); the dams are shaken (<see cref="DamSafetySession.Shake"/>).
    /// Also sets <see cref="EarthquakeKind.HasEarlyWarning"/> from the city's
    /// warning facilities (#357), and posts the quake's notices: the early
    /// warning, the shaking and its damage, the aftershock forecast. Holds no
    /// state of its own (the disaster's data is saved by the scheduler).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateBefore(typeof(DisasterSystem))]
    public sealed partial class EarthquakeSystem : SystemBase
    {
        /// <summary>Random stream id for the damage draws. Never reuse it for something else.</summary>
        public const uint Stream = 0xEA27_0346u;

        /// <summary>Random stream id for who in a damaged building is killed or hurt (issue #580). Never reuse it.</summary>
        public const uint CasualtyStream = 0xEA27_0580u;

        /// <summary>Weaker shaking than this is not looked at (it damages nothing), g.</summary>
        public const double IgnoreBelowG = 0.03;

        /// <summary>Lets tests stop earthquakes doing damage (the quakes still happen and are heard of).</summary>
        public static bool DamageEnabled = true;

        Func<EarthquakeStrike, EarthquakeLosses> m_Shake;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Install();
        }

        protected override void OnDestroy()
        {
            if (EarthquakeKind.Shake == m_Shake) EarthquakeKind.Shake = null;
            if (EarthquakeKind.HasEarlyWarning == (Func<float, float, bool>)EarlyWarning) EarthquakeKind.HasEarlyWarning = null;
        }

        /// <summary>The hooks are static: put them back if something reset them (entering play mode, tests).</summary>
        protected override void OnUpdate()
        {
            if (EarthquakeKind.Shake == null) Install();
        }

        void Install()
        {
            m_Shake ??= strike => Apply(EntityManager, strike);
            EarthquakeKind.Shake = m_Shake;
            EarthquakeKind.HasEarlyWarning = EarlyWarning;
            EarthquakeKind.OnError ??= e => UnityEngine.Debug.LogException(e);
        }

        /// <summary>A working seismic sensor of the city's in range of the epicentre.</summary>
        static bool EarlyWarning(float x, float z) => WarningSession.Network.SensorFor(HazardKinds.Earthquake, x, z) != 0;

        /// <summary>One strike's damage to the city; null without a map.</summary>
        public static EarthquakeLosses Apply(EntityManager em, EarthquakeStrike strike)
        {
            if (strike?.Quake == null || !MapSession.HasMap) return null;
            em.CompleteAllTrackedJobs();
            Earthquake q = strike.Quake;
            SimClock clock = DisasterDamage.Clock(em);
            var losses = new EarthquakeLosses();
            int disasterId = strike.Disaster?.Id ?? 0;
            if (DamageEnabled)
            {
                EarthquakeRules rules = EarthquakeRules.InForce;
                int year = GameCalendar.YearOf(clock.CalendarMs);
                var fires = new List<Entity>();
                Buildings(em, q, rules, year, clock, strike.Warned, disasterId, losses, fires);
                Services(em, q, rules, clock.WorldSeed, disasterId, losses);
                Roads(em, q, rules, clock.WorldSeed, disasterId, losses);
                Lines(em, q, clock.WorldSeed, disasterId, losses);
                losses.DamsBroken = DamSafetySession.Shake(d => q.At(d.BedX, d.BedZ).PgaG, strike.NowMs).Count;

                // Fires after the quake: broken gas pipes and fallen wiring in the damaged buildings.
                FireSystem fire = em.World.GetExistingSystemManaged<FireSystem>();
                if (fire != null)
                {
                    foreach (Entity e in fires)
                    {
                        if (fire.Ignite(e, clock.Tick)) losses.Fires++;
                    }
                }
            }

            Notify(q, strike, losses);
            return losses;
        }

        static DisasterRandom Draw(uint seed, Earthquake q, ulong id, uint salt) => DisasterRandom.For(seed, Stream ^ salt, q.Id, id);

        static void Buildings(EntityManager em, Earthquake q, EarthquakeRules rules, int year, in SimClock clock, bool gasShutOff, int disasterId,
            EarthquakeLosses losses, List<Entity> fires)
        {
            uint seed = clock.WorldSeed;
            var hits = new BuildingHits();
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            foreach (int i in Ordered(ids))
            {
                Building b = buildings[i];
                EarthquakeShaking s = q.At(b.Footprint.Centre.x, b.Footprint.Centre.y);
                if (s.PgaG < IgnoreBelowG) continue;
                losses.PeakPgaG = Math.Max(losses.PeakPgaG, s.PgaG);
                if (s.Liquefies) losses.Liquefied++;

                Entity e = entities[i];
                int condition, built = b.BuiltYear;
                if (em.HasComponent<BuildingCondition>(e))
                {
                    BuildingCondition c = em.GetComponentData<BuildingCondition>(e);
                    condition = c.ConditionPermille;
                    built = Math.Max(built, c.RenovatedYear);   // a major renovation is brought up to the code of its day
                }
                else
                {
                    condition = BuildingAgeing.InitialCondition(b.BuiltYear > 0 ? year - b.BuiltYear : -1);
                }

                DisasterRandom random = Draw(seed, q, ids[i].Value, 1);
                QuakeDamage damage = SeismicFragility.Building(rules.CodeFor(built), b.Floors, condition, s, random.NextDouble());
                if (damage == QuakeDamage.None) continue;
                int before = DisasterDamage.RecordOf(em, e)?.SeverityPermille ?? 0;
                DamageOutcome o = DisasterDamage.Hit(em, e, SeismicFragility.SeverityPermille(damage), DisasterHazard.Shaking, disasterId);
                if (!o.Worse) continue;
                losses.Buildings[(int)damage]++;
                losses.Toll.Add(o.Toll);

                // The people inside, by how much more of it the shaking ruined (issue #580); taking cover after an early warning spares some.
                CasualtyChance inside = BuildingCasualties.Between(before, o.Record?.SeverityPermille ?? before)
                    .Scaled(1d, gasShutOff ? BuildingCasualties.ShelteredInjuryShare : 1d);
                hits.Add(e, b.Footprint.Centre.x, b.Footprint.Centre.y, math.cmax(b.Footprint.HalfSize), inside);
                if (damage >= QuakeDamage.Extensive) losses.HomesLost += b.Homes;
                if (random.NextDouble() < SeismicFragility.FireChance(damage, gasShutOff)) fires.Add(e);
            }

            // Everyone in those buildings now: at home, or at work or school there (issue #580).
            CasualtyCount people = DisasterCasualties.InBuildings(em, hits, disasterId, CasualtyStream, (ulong)q.Id, clock);
            losses.Toll.Deaths += people.Deaths;
            losses.Toll.Injured += people.Injured;
        }

        /// <summary>Schools, clinics, stations: public buildings are built to a code of their day (an unknown day: a first code).</summary>
        static void Services(EntityManager em, Earthquake q, EarthquakeRules rules, uint seed, int disasterId, EarthquakeLosses losses)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<ServiceBuilding>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<ServiceBuilding> services = query.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            foreach (int i in Ordered(ids))
            {
                ServiceBuilding sb = services[i];
                EarthquakeShaking s = q.At(sb.Position.x, sb.Position.y);
                if (s.PgaG < IgnoreBelowG) continue;
                int built = sb.BuiltDay > 0 ? GameCalendar.YearOf(sb.BuiltDay * GameCalendar.MsPerDay) : 0;
                DisasterRandom random = Draw(seed, q, ids[i].Value, 2);
                QuakeDamage damage = SeismicFragility.Building(rules.CodeFor(built), 2, 1000, s, random.NextDouble());
                if (damage == QuakeDamage.None) continue;
                DamageOutcome o = DisasterDamage.Hit(em, entities[i], SeismicFragility.SeverityPermille(damage), DisasterHazard.Shaking, disasterId);
                if (!o.Worse) continue;
                losses.ServicesDamaged++;
                losses.Toll.Add(o.Toll);
            }
        }

        /// <summary>Bridges and viaducts by their fragility and age; roads on the ground crack and heave (liquefaction); tunnels ride it out.</summary>
        static void Roads(EntityManager em, Earthquake q, EarthquakeRules rules, uint seed, int disasterId, EarthquakeLosses losses)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            foreach (int i in Ordered(ids))
            {
                Entity e = entities[i];
                if (em.HasComponent<RoadWorks>(e) && em.GetComponentData<RoadWorks>(e).Kind == RoadWorksKind.Construction) continue;
                RoadSegment seg = segments[i];
                float3 mid = seg.Curve.Position(0.5f);
                EarthquakeShaking s = q.At(mid.x, mid.z);
                if (s.PgaG < IgnoreBelowG) continue;

                bool bridged = em.HasBuffer<RoadBridgeSpan>(e) && em.GetBuffer<RoadBridgeSpan>(e, true).Length > 0;
                int severity;
                QuakeDamage damage = QuakeDamage.None;
                if (bridged)
                {
                    int built = 0, condition = 1000;
                    if (BridgeUpkeepSession.TryGet(e, out Core.Roads.Bridges.BridgeCell cell))
                    {
                        built = GameCalendar.YearOf(cell.BuiltDay * GameCalendar.MsPerDay);
                        condition = (int)math.round(math.saturate(1f - cell.Decay) * 1000f);
                    }

                    DisasterRandom random = Draw(seed, q, ids[i].Value, 3);
                    damage = SeismicFragility.Bridge(rules.CodeFor(built), condition, s, random.NextDouble());
                    severity = SeismicFragility.SeverityPermille(damage);
                }
                else
                {
                    if (seg.Vertical.Tunnels() && !s.Liquefies) continue;
                    severity = (int)math.round(SeismicFragility.RoadWear(s) * 1000f);
                }

                if (severity < DamageRules.DamagedFrom) continue;
                DamageOutcome o = DisasterDamage.Hit(em, e, severity, DisasterHazard.Shaking, disasterId);
                if (!o.Worse) continue;
                if (bridged) losses.Bridges[(int)damage]++;
                else losses.RoadsDamaged++;
                losses.Toll.Add(o.Toll);
            }
        }

        /// <summary>Pipes and cables: joints pull apart, mains crack; liquefied ground breaks them.</summary>
        static void Lines(EntityManager em, Earthquake q, uint seed, int disasterId, EarthquakeLosses losses)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            foreach (int i in Ordered(ids))
            {
                UtilityLine l = lines[i];
                float3 a = em.Exists(l.A) && em.HasComponent<UtilityPoint>(l.A) ? em.GetComponentData<UtilityPoint>(l.A).Position : float3.zero;
                float3 b = em.Exists(l.B) && em.HasComponent<UtilityPoint>(l.B) ? em.GetComponentData<UtilityPoint>(l.B).Position : a;
                EarthquakeShaking s = q.At((a.x + b.x) * 0.5f, (a.z + b.z) * 0.5f);
                if (s.PgaG < IgnoreBelowG) continue;
                DisasterRandom random = Draw(seed, q, ids[i].Value, 4);
                QuakeDamage damage = SeismicFragility.Line(s, random.NextDouble());
                if (damage == QuakeDamage.None) continue;
                DamageOutcome o = DisasterDamage.Hit(em, entities[i], SeismicFragility.SeverityPermille(damage), DisasterHazard.Shaking, disasterId);
                if (!o.Worse) continue;
                losses.LinesDamaged++;
                losses.Toll.Add(o.Toll);
            }
        }

        /// <summary>Indices in persistent-id order, so every machine shakes things in the same order.</summary>
        static List<int> Ordered(NativeArray<PersistentId> ids)
        {
            var order = new List<int>(ids.Length);
            for (int i = 0; i < ids.Length; i++) order.Add(i);
            order.Sort((x, y) => ids[x].Value.CompareTo(ids[y].Value));
            return order;
        }

        // ------------------------------------------------------------------ notices

        static void Notify(Earthquake q, EarthquakeStrike strike, EarthquakeLosses l)
        {
            long now = strike.NowMs;
            var epicentre = new float3((float)q.X, 0f, (float)q.Z);
            string magnitude = DisplayUnits.Number(q.Magnitude, "0.0");
            DisasterSite site = DisasterSession.Site;
            double cx = site != null ? (site.MinX + site.MaxX) / 2.0 : 0, cz = site != null ? (site.MinZ + site.MaxZ) / 2.0 : 0;
            string distance = DisplayUnits.Length(q.EpicentralKm(cx, cz) * 1000);
            double mmi = l.PeakPgaG > 0 ? GroundMotion.Mmi(l.PeakPgaG) : q.At(cx, cz).Mmi;

            // An aftershock that did nothing and was hardly felt passes without a notice.
            if (q.IsAftershock && l.Damaged == 0 && l.Bridges[1] + l.Bridges[2] + l.Bridges[3] + l.Bridges[4] == 0 && mmi < 5) return;

            if (strike.Warned)
            {
                NotificationFeed.Post(now, NotificationArea.Services, Importance.Critical, Translations.T("Earthquake early warning"),
                    Translations.T("The seismic sensors raised the alarm {0} seconds before the strong shaking: people took cover and the gas was shut off.",
                        DisplayUnits.Number(strike.WarningSeconds)), epicentre, alert: AlertKind.DisasterWarning);
            }

            string title = q.IsAftershock ? Translations.T("Aftershock") : Translations.T("Earthquake");
            string body = Translations.T("A magnitude {0} earthquake {1} from the city, {2} deep. Strongest shaking in the city: intensity {3} ({4}).",
                magnitude, distance, DisplayUnits.Length(q.DepthKm * 1000), GroundMotion.Numeral(mmi), Translations.T(GroundMotion.Felt(mmi)));
            int damaged = l.Damaged, unsafeOrDown = l.Collapsed;
            if (damaged > 0)
            {
                body += " " + Translations.T("{0} buildings damaged, {1} of them collapsed or unsafe ({2} homes lost).",
                    DisplayUnits.Count(damaged), DisplayUnits.Count(unsafeOrDown), DisplayUnits.Count(l.HomesLost));
            }

            if (l.Toll.Deaths + l.Toll.Injured > 0)
            {
                body += " " + Translations.T("{0} people were killed and {1} hurt in the buildings.", DisplayUnits.Count(l.Toll.Deaths), DisplayUnits.Count(l.Toll.Injured));
            }

            int bridgesClosed = l.Bridges[(int)QuakeDamage.Extensive] + l.Bridges[(int)QuakeDamage.Complete];
            if (bridgesClosed > 0) body += " " + Translations.T("{0} bridges closed.", DisplayUnits.Count(bridgesClosed));
            if (l.Liquefied > 0) body += " " + Translations.T("The ground liquefied under {0} buildings.", DisplayUnits.Count(l.Liquefied));
            if (l.Fires > 0) body += " " + Translations.T("{0} fires broke out.", DisplayUnits.Count(l.Fires));
            if (l.LinesDamaged > 0) body += " " + Translations.T("{0} pipes and cables broken.", DisplayUnits.Count(l.LinesDamaged));
            bool serious = damaged > 0 || l.DamsBroken > 0 || bridgesClosed > 0;
            NotificationFeed.Post(now, NotificationArea.Services, serious ? Importance.Critical : Importance.Notable, title, body, epicentre,
                alert: serious && !strike.Warned ? AlertKind.DisasterWarning : AlertKind.None);

            // The aftershock forecast, after a main shock strong enough to have dangerous ones.
            if (!q.IsAftershock && q.Magnitude >= 5.5)
            {
                double big = q.Magnitude - 1;
                double week = SeismicHazard.AftershockChance(q.Magnitude, big, 0, 7);
                double larger = SeismicHazard.AftershockChance(q.Magnitude, q.Magnitude, 0, 7);
                NotificationFeed.Post(now, NotificationArea.Services, Importance.Warning, Translations.T("Aftershock forecast"),
                    Translations.T("Aftershocks will follow, most in the first days. Chance of one of magnitude {0} or more this week: {1}; of one larger than this earthquake: {2}. Keep out of damaged buildings.",
                        DisplayUnits.Number(big, "0.0"), DisplayUnits.Permille((int)Math.Round(week * 1000)), DisplayUnits.Permille((int)Math.Round(larger * 1000))), epicentre);
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => DamageEnabled = true;
    }
}
