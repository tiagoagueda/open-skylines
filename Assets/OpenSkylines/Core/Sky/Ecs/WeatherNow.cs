using Unity.Entities;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// Singleton with the weather for the current calendar hour. Advanced by
    /// <c>WeatherSystem</c>; changed otherwise only by <c>SetWeatherCommand</c>.
    /// Burst jobs read it here; managed code can also read
    /// <see cref="WeatherReport.Current"/>.
    /// </summary>
    public struct WeatherNow : IComponentData
    {
        public WeatherState State;

        /// <summary><see cref="SkySession.Version"/> the weather was started for; a new map or climate starts it afresh.</summary>
        public int SessionVersion;
    }

    /// <summary>
    /// The weather a day is planned by (issue #339), for the systems that
    /// decide a whole day at midnight: who goes shopping or out, and the heat
    /// or cold people live through. Main thread only (it reads
    /// <see cref="SkySession"/>).
    /// </summary>
    public static class WeatherOutlook
    {
        /// <summary>
        /// <see cref="WeatherEffects.DayOutlook"/> of <paramref name="dayNumber"/>
        /// from the saved weather. False, and fair weather, when there is no
        /// weather yet (a test world, the first tick of a game).
        /// </summary>
        public static bool TryForDay(EntityManager em, long dayNumber, uint worldSeed, out WeatherState outlook)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<WeatherNow>());
            if (!query.TryGetSingleton(out WeatherNow now))
            {
                outlook = default;
                return false;
            }

            outlook = WeatherEffects.DayOutlook(now.State, SkySession.Climate, worldSeed, dayNumber, SkySession.Settings);
            return true;
        }
    }
}
