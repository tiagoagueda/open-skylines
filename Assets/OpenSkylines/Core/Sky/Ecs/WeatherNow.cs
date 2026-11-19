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
}
