using OpenSkylines.Core;
using OpenSkylines.Core.Sky;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Forces the weather for a number of calendar hours (the console's
    /// weather command, scenarios, god mode), or hands it back to the
    /// simulation with <see cref="WeatherOverride.None"/>. A command because
    /// the weather changes simulation results (demand, traffic, floods).
    /// </summary>
    public sealed class SetWeatherCommand : ISimCommand
    {
        public readonly WeatherOverride Weather;
        public readonly int Hours;

        public SetWeatherCommand(WeatherOverride weather, int hours)
        {
            Weather = weather;
            Hours = hours < 1 ? 1 : hours > 24 * 31 ? 24 * 31 : hours;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery clocks = entityManager.CreateEntityQuery(typeof(SimClock));
            using EntityQuery weathers = entityManager.CreateEntityQuery(typeof(WeatherNow));
            if (!clocks.TryGetSingleton(out SimClock clock) || !weathers.TryGetSingletonEntity<WeatherNow>(out Entity entity))
            {
                return;
            }

            WeatherNow now = entityManager.GetComponentData<WeatherNow>(entity);
            long until = WeatherModel.HourNumber(clock.CalendarMs) + Hours;
            WeatherModel.SetOverride(ref now.State, SkySession.Climate, clock.WorldSeed, Weather, until, SkySession.Settings);
            entityManager.SetComponentData(entity, now);
            WeatherReport.Publish(now.State, SkySession.Climate);
        }
    }

    /// <summary>
    /// Moves the calendar forward to a later moment (the console's time
    /// command). Never backwards: daily and monthly systems see at most one
    /// day or month boundary, as after a normal tick, and the weather
    /// simulates the hours in between.
    /// </summary>
    public sealed class AdvanceCalendarCommand : ISimCommand
    {
        public readonly long TargetCalendarMs;

        public AdvanceCalendarCommand(long targetCalendarMs)
        {
            TargetCalendarMs = targetCalendarMs;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingletonEntity<SimClock>(out Entity entity))
            {
                return;
            }

            SimClock clock = entityManager.GetComponentData<SimClock>(entity);
            if (TargetCalendarMs <= clock.CalendarMs)
            {
                return;
            }

            clock.PreviousCalendarMs = clock.CalendarMs;
            clock.CalendarMs = TargetCalendarMs;
            entityManager.SetComponentData(entity, clock);
        }
    }
}
