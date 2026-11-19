using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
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
}
