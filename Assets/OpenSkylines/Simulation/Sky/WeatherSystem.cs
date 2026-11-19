using OpenSkylines.Core;
using OpenSkylines.Core.Sky;
using Unity.Entities;

namespace OpenSkylines.Simulation.Sky
{
    /// <summary>
    /// Runs the weather: creates the <see cref="WeatherNow"/> singleton for the
    /// map's climate when a game starts, advances it at every calendar hour
    /// with <see cref="WeatherModel"/>, and publishes it to
    /// <see cref="WeatherReport"/>. Cheap (one small step an hour), so it is a
    /// plain managed system. Deterministic: the weather depends only on the
    /// world seed, the map's place and the calendar.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateBefore(typeof(SimClockSystem))]
    public partial class WeatherSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnDestroy()
        {
            WeatherReport.Clear();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Climate climate = SkySession.Climate;
            ClimateSettings settings = SkySession.Settings;
            long hour = WeatherModel.HourNumber(clock.CalendarMs);

            if (!SystemAPI.TryGetSingletonRW(out RefRW<WeatherNow> weather))
            {
                Entity entity = EntityManager.CreateEntity(typeof(WeatherNow));
                EntityManager.SetName(entity, "WeatherNow");
                var state = new WeatherNow
                {
                    State = WeatherModel.Start(climate, clock.WorldSeed, clock.CalendarMs, settings),
                    SessionVersion = SkySession.Version,
                };
                EntityManager.SetComponentData(entity, state);
                WeatherReport.Publish(state.State, climate);
                return;
            }

            ref WeatherNow now = ref weather.ValueRW;
            if (now.SessionVersion != SkySession.Version)
            {
                // Another map or climate: start afresh, keeping forced weather.
                WeatherOverride kept = now.State.Override;
                long until = now.State.OverrideUntilHour;
                now.State = WeatherModel.Start(climate, clock.WorldSeed, clock.CalendarMs, settings);
                now.SessionVersion = SkySession.Version;
                if (until > hour)
                {
                    WeatherModel.SetOverride(ref now.State, climate, clock.WorldSeed, kept, until, settings);
                }

                WeatherReport.Publish(now.State, climate);
                return;
            }

            if (hour > now.State.HourNumber)
            {
                WeatherModel.AdvanceTo(ref now.State, climate, clock.WorldSeed, hour, settings);
                WeatherReport.Publish(now.State, climate);
            }
        }
    }
}
