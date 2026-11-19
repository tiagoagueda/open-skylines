using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// The current weather for managed code: utilities, audio, the HUD, the
    /// economy. The weather system publishes here once per calendar hour,
    /// after it advanced the <c>WeatherNow</c> ECS singleton (Burst code reads
    /// that one). Read only; change the weather with <c>SetWeatherCommand</c>.
    ///
    /// <code>
    /// WeatherState w = WeatherReport.Current;
    /// float demand = baseDemand * WeatherEffects.WaterDemandFactor(w);
    /// WeatherReport.HourChanged += OnWeatherHour;
    /// </code>
    /// </summary>
    public static class WeatherReport
    {
        /// <summary>False until the first weather is simulated (no game running).</summary>
        public static bool HasWeather { get; private set; }

        public static WeatherState Current { get; private set; }

        /// <summary>The climate the weather follows.</summary>
        public static Climate Climate { get; private set; }

        /// <summary>Raised after every calendar hour, with the new weather.</summary>
        public static event Action<WeatherState> HourChanged;

        /// <summary>Raised when the one-word condition changes (clear to rain, rain to storm...).</summary>
        public static event Action<WeatherCondition, WeatherCondition> ConditionChanged;

        /// <summary>Called by the weather system only.</summary>
        public static void Publish(in WeatherState state, Climate climate)
        {
            WeatherCondition previous = Current.Condition;
            bool had = HasWeather;
            Current = state;
            Climate = climate;
            HasWeather = true;
            HourChanged?.Invoke(state);
            if (had && previous != state.Condition)
            {
                ConditionChanged?.Invoke(previous, state.Condition);
            }
        }

        /// <summary>Forgets the weather when a game ends.</summary>
        public static void Clear()
        {
            HasWeather = false;
            Current = default;
            Climate = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Clear();
            HourChanged = null;
            ConditionChanged = null;
        }
    }
}
