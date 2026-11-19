using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using Unity.Entities;

namespace OpenSkylines.Presentation.Terrain
{
    /// <summary>The sea level right now, from the map's tide and the simulation clock.</summary>
    public static class TideClock
    {
        static EntityQuery s_Clock;
        static World s_World;

        /// <summary>Calendar hours since 1 January 1970 (the calendar's epoch); 0 before the simulation runs.</summary>
        public static double GameHours()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return 0.0;
            }

            if (s_World != world)
            {
                s_Clock = world.EntityManager.CreateEntityQuery(typeof(SimClock));
                s_World = world;
            }

            // Tides follow the calendar clock, like the days and seasons.
            return s_Clock.TryGetSingleton(out SimClock clock)
                ? clock.CalendarMs / 3_600_000.0
                : 0.0;
        }

        public static float SeaLevelNow(in MapDefinition map)
        {
            // -ostide 1.5 pins the tide at +1.5 m, for screenshots and checks.
            string pinned = Debugging.DevCommandLine.Value("-ostide");
            if (pinned != null && float.TryParse(pinned, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float offset))
            {
                return map.SeaLevel + offset;
            }

            return map.SeaLevel + map.Tide.Offset(GameHours());
        }
    }
}
