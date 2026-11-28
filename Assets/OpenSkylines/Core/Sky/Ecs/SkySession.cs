using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// Where the sky is: the map's latitude and longitude (Lisbon for invented
    /// maps), its civil time zone (map.json's, else its place's) and its
    /// climate (the map folder's climate.json, else a generated map's chosen
    /// station, else the stations near its place), worked out once per map.
    /// Read by the weather system, the weather commands and the sky view, so
    /// they all agree. Main thread only.
    /// </summary>
    public static class SkySession
    {
        static TerrainMap s_Map;
        static bool s_Resolved;
        static double s_Latitude, s_Longitude;
        static MapTimeZone s_Zone;
        static string s_ZoneId;
        static Climate s_Climate;

        /// <summary>The climate to use instead of the map's, set by the console; null for the map's own.</summary>
        static Climate s_ClimateOverride;

        public static double Latitude { get { Resolve(); return s_Latitude; } }
        public static double Longitude { get { Resolve(); return s_Longitude; } }
        public static MapTimeZone Zone { get { Resolve(); return s_Zone; } }

        /// <summary>The zone's IANA name, "Europe/Lisbon", for the clock's tooltip and the console.</summary>
        public static string ZoneId { get { Resolve(); return s_ZoneId; } }
        public static Climate Climate { get { Resolve(); return s_ClimateOverride ?? s_Climate; } }

        /// <summary>Climate change and its base year, from the game's setup; a drought's dry spell (issue #351).</summary>
        public static ClimateSettings Settings
        {
            get
            {
                ClimateSettings s = ClimateSettings.Default;
                s.ClimateChange = GameSetup.Current.ClimateChange;
                s.BaseYear = Calendar.GameCalendar.YearOf(GameSetup.Current.StartCalendarMs);
                Disasters.DroughtSession.Current.Apply(ref s);
                return s;
            }
        }

        /// <summary>The sky at a calendar moment over this map.</summary>
        public static SkyNow SkyAt(long calendarMs) => SkyNow.At(calendarMs, Latitude, Longitude, Zone);

        /// <summary>Changes counted by the weather system to start the weather afresh.</summary>
        public static int Version { get; private set; }

        static void Resolve()
        {
            TerrainMap map = MapSession.Current;
            if (s_Resolved && ReferenceEquals(map, s_Map))
            {
                return;
            }

            s_Map = map;
            s_Resolved = true;
            Version++;
            MapDefinition definition = map != null ? map.Definition : default;
            bool geographic = map != null && definition.IsGeographic;
            s_Latitude = geographic ? definition.CentreLatitude : ClimateCatalog.DefaultLatitude;
            s_Longitude = geographic ? definition.CentreLongitude : ClimateCatalog.DefaultLongitude;
            // The map's own zone and climate (map.json, climate.json) when it has them; older maps use their place's.
            s_ZoneId = map != null && TimeZones.TryFromId(map.TimeZoneId, out _) ? map.TimeZoneId : TimeZones.IdForPlace(s_Latitude, s_Longitude);
            s_Zone = TimeZones.ForMap(s_ZoneId, s_Latitude, s_Longitude);
            s_Climate = ClimateCatalog.ForMap(map?.Climate, map?.ClimateName, s_Latitude, s_Longitude);
        }

        /// <summary>Uses another climate on this map (the console's climate command); null goes back to the map's.</summary>
        public static void OverrideClimate(Climate climate)
        {
            s_ClimateOverride = climate;
            Version++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Map = null;
            s_Resolved = false;
            s_ZoneId = null;
            s_Climate = null;
            s_ClimateOverride = null;
            Version = 0;
        }
    }
}
