using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Underground;
using OpenSkylines.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Changes how fast the calendar runs (1 hour of play = 1 day, 1 week or
    /// 1 month). A command rather than a setting written directly, because the
    /// pace changes simulation results and must replay the same.
    /// </summary>
    public sealed class SetCalendarPaceCommand : ISimCommand
    {
        public readonly CalendarPace Pace;

        public SetCalendarPaceCommand(CalendarPace pace)
        {
            Pace = pace;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!GameCalendar.IsValid(Pace))
            {
                return;
            }

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingletonEntity<SimClock>(out Entity entity))
            {
                return;
            }

            SimClock clock = entityManager.GetComponentData<SimClock>(entity);
            clock.Pace = Pace;
            entityManager.SetComponentData(entity, clock);
        }
    }

    /// <summary>
    /// Changes how long building takes (<see cref="GameSetup.ConstructionSpeed"/>,
    /// #714) from the pause menu. What is being built takes the new speed too:
    /// the share done stays and what is left gets shorter or longer
    /// (permits and private sites, demolitions, new and rebuilt roads,
    /// tunnels, dams and airports; not repairs or maintenance). Only saved
    /// times change, by integer arithmetic, so every machine and every replay
    /// ends the same.
    /// </summary>
    public sealed class SetConstructionSpeedCommand : ISimCommand, IValidatedCommand
    {
        public readonly ConstructionSpeed Speed;

        public SetConstructionSpeedCommand(ConstructionSpeed speed)
        {
            Speed = speed;
        }

        public string Validate() => ConstructionSpeeds.IsValid(Speed) ? null : $"construction speed {(byte)Speed} is not known";

        public void Apply(EntityManager entityManager, ulong tick)
        {
            GameSetup setup = GameSetup.Current;
            ConstructionSpeed from = setup.ConstructionSpeed;
            if (!ConstructionSpeeds.IsValid(Speed) || Speed == from)
            {
                return;
            }

            setup.ConstructionSpeed = Speed;
            using EntityQuery clockQuery = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (clockQuery.TryGetSingleton(out SimClock clock))
            {
                Reschedule(entityManager, clock, from, Speed);
            }
        }

        static void Reschedule(EntityManager em, in SimClock clock, ConstructionSpeed from, ConstructionSpeed to)
        {
            long now = clock.CalendarMs;

            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<UnderConstruction>()))
            using (NativeArray<Entity> sites = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in sites)
                {
                    UnderConstruction s = em.GetComponentData<UnderConstruction>(e);
                    if (s.EndMs <= now) continue;
                    s.StartMs = ConstructionSpeeds.Rescale(s.StartMs, now, from, to);
                    s.EndMs = ConstructionSpeeds.Rescale(s.EndMs, now, from, to);
                    em.SetComponentData(e, s);
                }
            }

            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<UnderDemolition>()))
            using (NativeArray<Entity> sites = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in sites)
                {
                    UnderDemolition d = em.GetComponentData<UnderDemolition>(e);
                    if (d.EndMs <= now) continue;
                    d.StartMs = ConstructionSpeeds.Rescale(d.StartMs, now, from, to);
                    d.EndMs = ConstructionSpeeds.Rescale(d.EndMs, now, from, to);
                    em.SetComponentData(e, d);
                }
            }

            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<RoadWorks>()))
            using (NativeArray<Entity> roads = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in roads)
                {
                    RoadWorks works = em.GetComponentData<RoadWorks>(e);
                    if (works.Kind != Core.Roads.RoadWorksKind.Construction && works.Kind != Core.Roads.RoadWorksKind.Rebuild) continue;
                    if (works.EndMs <= now) continue;
                    // RoadWorksSystem moves a phased road on to its other half, and rebuilds the lanes, on its next check.
                    ConstructionSpeeds.Rescale(ref works.StartMs, ref works.Days, now, from, to);
                    em.SetComponentData(e, works);
                }
            }

            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<RoadTunnel>()))
            using (NativeArray<Entity> tunnels = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in tunnels)
                {
                    RoadTunnel t = em.GetComponentData<RoadTunnel>(e);
                    if (!t.UnderConstruction || TunnelConstructionSystem.EndMs(t) <= now) continue;
                    ConstructionSpeeds.Rescale(ref t.WorksStartMs, ref t.WorksDays, now, from, to);
                    em.SetComponentData(e, t);
                }
            }

            DamWorks dams = DamSession.Current;
            if (dams != null)
            {
                foreach (Dam dam in dams.Dams)
                {
                    dam.Reschedule(now, from, to);
                }
            }

            AirportSystem airports = AirportSystem.Of(em.World);
            if (airports != null)
            {
                foreach (Core.Air.Airport airport in airports.Book.All)
                {
                    airport.Reschedule(clock.DayNumber, from, to);
                }
            }
        }
    }
}
