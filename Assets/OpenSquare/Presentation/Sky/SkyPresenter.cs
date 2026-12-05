using System;
using System.Collections;
using System.Globalization;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Sky;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Debugging;
using OpenSquare.Presentation.Tools;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSquare.Presentation.Sky
{
    /// <summary>
    /// Lights the city from the sky: the sun where it really is for the map's
    /// place and the calendar time, the moon at night, sky colour, ambient
    /// light, haze and fog from the weather, lightning flashes in storms, and
    /// the global shader values the terrain, street lamps and (later)
    /// buildings use for seasons, snow, wet streets and lit windows.
    ///
    /// One directional light does both jobs: it follows the sun by day and
    /// fades over to the moon at night, so every shader that reads the main
    /// light keeps working. Reads the simulation, never writes it.
    ///
    /// Photo mode's time of day, day of the year and weather are registered
    /// here: while photo mode is open the sky shows that moment and weather
    /// instead of the city's, and goes back when it closes. Only the view
    /// changes; the clock and the simulated weather carry on untouched.
    ///
    /// While a tool is in hand at night the ambient light and the moonlight
    /// are lifted so the ground can be read for building (<see cref="NightWork"/>,
    /// issue #596); the sky, fog, lamps and windows keep the real night.
    /// </summary>
    public sealed class SkyPresenter : MonoBehaviour
    {
        // Globals for shaders. _OsSkyActive is 1 while this runs, so shaders
        // can fall back to their own defaults in the menu or in tests.
        static readonly int SkyActiveId = Shader.PropertyToID("_OsSkyActive");
        static readonly int SnowLineId = Shader.PropertyToID("_OsSnowLine");
        static readonly int SnowCoverId = Shader.PropertyToID("_OsSnowCover");
        static readonly int WetnessId = Shader.PropertyToID("_OsWetness");
        static readonly int GrassTintId = Shader.PropertyToID("_OsGrassTint");
        static readonly int StreetLightsId = Shader.PropertyToID("_OsStreetLights");
        static readonly int DarknessId = Shader.PropertyToID("_OsDarkness");
        static readonly int HourOfDayId = Shader.PropertyToID("_OsHourOfDay");
        static readonly int WindowSharesId = Shader.PropertyToID("_OsWindowShares");

        /// <summary>Raised on each lightning flash with where it struck and how far from the camera, for thunder.</summary>
        public static event Action<Vector3, float> LightningFlashed;

        /// <summary>The sky as last shown, for other views (street lamps, particles, audio).</summary>
        public static SkyNow Sky { get; private set; }

        /// <summary>The weather as last shown, eased between hours.</summary>
        public static WeatherState ShownWeather { get; private set; }

        /// <summary>Street lamps from 0 (off) to 1 (on).</summary>
        public static float StreetLights { get; private set; }

        Light m_Light;
        Material m_Skybox;
        EntityQuery m_ClockQuery;
        World m_World;

        // Eased values, so an hour's change in the weather takes a few seconds on screen.
        float m_Cloud = -1f, m_Fog, m_Wet, m_Snow, m_Rain;
        float m_Flash;
        float m_NextFlash;
        float m_LastShownFlash = float.NegativeInfinity;
        readonly System.Random m_FlashRandom = new System.Random(1);

        // Photo mode's preview: the calendar moment and weather shown instead of the city's while it is open.
        static readonly WeatherOverride[] PhotoWeathers =
        {
            WeatherOverride.None, WeatherOverride.Clear, WeatherOverride.Cloudy,
            WeatherOverride.Rain, WeatherOverride.Snow, WeatherOverride.Fog,
        };

        // Month names as the top bar has them translated (context "month").
        static readonly string[] MonthNames =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December",
        };

        // How far the light is lifted for building at night, 0 to 1, eased; and the
        // real moonlight over the shown one, so the night sky keeps its exposure.
        float m_Lift;
        float m_SkyLightScale = 1f;

        bool m_Preview;
        long m_PreviewMs;
        int m_PreviewWeather;

        void Awake()
        {
            m_Light = FindSun();
            if (RenderSettings.skybox != null && RenderSettings.skybox.shader.name == "Skybox/Procedural")
            {
                // A copy, so the project's skybox asset is never changed.
                m_Skybox = new Material(RenderSettings.skybox) { name = "Sky (runtime)" };
                RenderSettings.skybox = m_Skybox;
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            Shader.SetGlobalFloat(SkyActiveId, 1f);
        }

        void Start()
        {
            StartCoroutine(ApplyDeveloperSwitches());
            RegisterPhotoControls();
        }

        void OnDestroy()
        {
            UnregisterPhotoControls();
            Shader.SetGlobalFloat(SkyActiveId, 0f);
            if (m_Skybox != null)
            {
                Destroy(m_Skybox);
            }
        }

        static Light FindSun()
        {
            if (RenderSettings.sun != null)
            {
                return RenderSettings.sun;
            }

            foreach (Light light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (light.type == LightType.Directional)
                {
                    RenderSettings.sun = light;
                    return light;
                }
            }

            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            RenderSettings.sun = sun;
            return sun;
        }

        bool TryGetClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            if (m_World != world)
            {
                m_World = world;
                m_ClockQuery = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            }

            return m_ClockQuery.TryGetSingleton(out clock);
        }

        void LateUpdate()
        {
            if (!TryGetClock(out SimClock clock))
            {
                return;
            }

            // Photo mode may show another moment and weather; the simulation keeps its own.
            long calendarMs = m_Preview ? m_PreviewMs : clock.CalendarMs;
            SkyNow sky = SkySession.SkyAt(calendarMs);
            Sky = sky;
            WeatherState weather = WeatherReport.HasWeather ? WeatherReport.Current : new WeatherState { Visibility = 30000f, Temperature = 15f };
            if (m_Preview)
            {
                weather = WeatherModel.Preview(weather, PhotoWeathers[m_PreviewWeather]);
            }

            float ease = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 1.5f);
            if (m_Cloud < 0f)
            {
                ease = 1f;
            }

            m_Cloud = Mathf.Lerp(Mathf.Max(m_Cloud, 0f), weather.CloudCover, ease);
            float fogDensity = 3.912f / Mathf.Max(weather.Visibility, 50f);
            m_Fog = Mathf.Lerp(m_Fog <= 0f ? fogDensity : m_Fog, fogDensity, ease);
            m_Wet = Mathf.Lerp(m_Wet, weather.GroundWetness, ease);
            m_Snow = Mathf.Lerp(m_Snow, Mathf.Clamp01(weather.SnowWater / 3f), ease);
            m_Rain = Mathf.Lerp(m_Rain, weather.PrecipitationRate, ease);
            WeatherState shown = weather;
            shown.CloudCover = m_Cloud;
            shown.PrecipitationRate = m_Rain;
            ShownWeather = shown;

            float sunEl = (float)sky.Sun.ElevationDegrees;
            float daylight = (float)sky.Daylight;
            float cloudDim = 1f - 0.75f * m_Cloud * m_Cloud;

            // A tool in hand at night: the light is lifted (not in photo mode, which shows the real light).
            m_Lift = NightWork.NextLift(m_Lift, ToolCoordinator.ToolInHand && !m_Preview, Time.unscaledDeltaTime);
            UpdateMainLight(sky, sunEl, daylight, cloudDim);
            UpdateSkyAndAmbient(sunEl, daylight, NightWork.ShownDaylight(daylight, m_Lift), cloudDim, MoonSkyLight(sky.Moon));
            UpdateLightning(weather);

            // Shader globals for the terrain, lamps and buildings.
            StreetLights = NightLights.StreetLights(sunEl, shown);
            float stationHeight = SkySession.Climate.StationHeight;
            Shader.SetGlobalFloat(SnowLineId, weather.SnowLine(stationHeight) + 300f);
            Shader.SetGlobalFloat(SnowCoverId, m_Snow);
            Shader.SetGlobalFloat(WetnessId, m_Wet);
            Shader.SetGlobalVector(GrassTintId, GrassTint(SkySession.Climate, calendarMs));
            Shader.SetGlobalFloat(StreetLightsId, StreetLights);
            Shader.SetGlobalFloat(DarknessId, 1f - daylight * cloudDim);
            long msOfDay = calendarMs - GameCalendar.DayNumber(calendarMs) * GameCalendar.MsPerDay;
            double hour = msOfDay / (double)GameCalendar.MsPerHour;
            Shader.SetGlobalFloat(HourOfDayId, (float)hour);
            // Share of windows lit by use at this hour (the window glow shader adds the darkness): home, office, shop, industry.
            Shader.SetGlobalVector(WindowSharesId, new Vector4(
                NightLights.WindowLitShare(NightLights.Use.Home, hour, 1f),
                NightLights.WindowLitShare(NightLights.Use.Office, hour, 1f),
                NightLights.WindowLitShare(NightLights.Use.Shop, hour, 1f),
                NightLights.WindowLitShare(NightLights.Use.Industry, hour, 1f)));
        }

        // ---------- Photo mode ----------

        void RegisterPhotoControls()
        {
            PhotoModeControls.Opened += BeginPreview;
            PhotoModeControls.Closed += EndPreview;
            PhotoModeControls.Register(new PhotoSlider
            {
                Id = "time", Name = "Time of day", Icon = "clock", Min = 0f, Max = 24f, Order = 100,
                Get = () => PreviewHour, Set = SetPreviewHour, Format = FormatHour,
            });
            PhotoModeControls.Register(new PhotoSlider
            {
                Id = "date", Name = "Day of the year: the sun's path and the season", Icon = "calendar", Min = 0f, Max = 365f, Order = 101,
                Get = () => PreviewDayOfYear, Set = SetPreviewDayOfYear, Format = FormatDayOfYear,
            });
            PhotoModeControls.Register(new PhotoChoice
            {
                Id = "weather", Name = "Weather", Icon = "cloud-sun", Order = 100,
                Options = new[] { "As it is", "Clear", "Cloudy", "Rain", "Snow", "Fog" },
                Get = () => m_PreviewWeather, Set = i => m_PreviewWeather = Mathf.Clamp(i, 0, PhotoWeathers.Length - 1),
            });
            for (int i = 0; i < PhotoLightPresets.All.Count; i++)
            {
                PhotoLightPreset light = PhotoLightPresets.All[i];
                PhotoModeControls.Register(new PhotoPreset { Id = "light." + light.Id, Name = light.Name, Order = i, Apply = () => ApplyLight(light) });
            }

            if (PhotoModeControls.IsOpen)
            {
                BeginPreview();
            }
        }

        /// <summary>One click to a light for a picture: its moment of the previewed day, under its sky.</summary>
        void ApplyLight(PhotoLightPreset light)
        {
            m_PreviewMs = PhotoLightPresets.TimeOn(light, m_PreviewMs, ms => SkySession.SkyAt(ms).Sun.ElevationDegrees);
            m_PreviewWeather = Mathf.Max(0, Array.IndexOf(PhotoWeathers, light.Weather));
            if (MotionComfort.Reduced)
            {
                m_Cloud = -1f; // no easing: the new sky at once
            }
        }

        void UnregisterPhotoControls()
        {
            PhotoModeControls.Opened -= BeginPreview;
            PhotoModeControls.Closed -= EndPreview;
            PhotoModeControls.Unregister("time");
            PhotoModeControls.Unregister("date");
            PhotoModeControls.Unregister("weather");
            foreach (PhotoLightPreset light in PhotoLightPresets.All)
            {
                PhotoModeControls.Unregister("light." + light.Id);
            }
        }

        /// <summary>Photo mode opened: start from the city's own moment and weather.</summary>
        void BeginPreview()
        {
            m_PreviewMs = TryGetClock(out SimClock clock) ? clock.CalendarMs : GameCalendar.DefaultStartMs;
            m_PreviewWeather = 0;
            m_Preview = true;
        }

        /// <summary>Photo mode closed: back to the city's sky at once, without easing.</summary>
        void EndPreview()
        {
            m_Preview = false;
            m_PreviewWeather = 0;
            m_Cloud = -1f;
        }

        long PreviewDayStart => GameCalendar.DayNumber(m_PreviewMs) * GameCalendar.MsPerDay;

        float PreviewHour => (float)((m_PreviewMs - PreviewDayStart) / (double)GameCalendar.MsPerHour);

        void SetPreviewHour(float hours)
        {
            // To the minute, and never 24:00, which would be the next day.
            long minutes = Math.Min((long)Mathf.Round(hours * 60f), 24 * 60 - 1);
            m_PreviewMs = PreviewDayStart + Math.Max(0L, minutes) * GameCalendar.MsPerMinute;
        }

        long PreviewYearStart => GameCalendar.ToMilliseconds(GameCalendar.YearOf(m_PreviewMs), 1, 1);

        float PreviewDayOfYear => GameCalendar.DayNumber(m_PreviewMs) - GameCalendar.DayNumber(PreviewYearStart);

        void SetPreviewDayOfYear(float day)
        {
            int year = GameCalendar.YearOf(m_PreviewMs);
            int last = GameCalendar.IsLeapYear(year) ? 365 : 364;
            long msOfDay = m_PreviewMs - PreviewDayStart;
            m_PreviewMs = PreviewYearStart + Mathf.Clamp(Mathf.RoundToInt(day), 0, last) * GameCalendar.MsPerDay + msOfDay;
        }

        static string FormatHour(float hours)
        {
            int minutes = Mathf.Clamp(Mathf.RoundToInt(hours * 60f), 0, 24 * 60 - 1);
            return $"{minutes / 60:00}:{minutes % 60:00}";
        }

        string FormatDayOfYear(float day)
        {
            // The slider gives the day of the year; show it as a date in the preview's year.
            int year = GameCalendar.YearOf(m_PreviewMs);
            int last = GameCalendar.IsLeapYear(year) ? 365 : 364;
            CalendarDate date = GameCalendar.ToDate(GameCalendar.ToMilliseconds(year, 1, 1) + Mathf.Clamp(Mathf.RoundToInt(day), 0, last) * GameCalendar.MsPerDay);
            return $"{date.Day} {Translations.TC("month", MonthNames[date.Month - 1])}";
        }

        void UpdateMainLight(SkyNow sky, float sunEl, float daylight, float cloudDim)
        {
            if (m_Light == null)
            {
                return;
            }

            // By day the sun; when the sun is well down, the moon if it is up; otherwise faint starlight from above.
            MoonState moon = sky.Moon;
            float moonEl = (float)moon.Position.ElevationDegrees;
            float sunWeight = Mathf.InverseLerp(-4f, 0f, sunEl);
            Vector3 sunDir = Direction(sky.Sun);
            Vector3 moonDir = moonEl > 0f ? Direction(moon.Position) : Vector3.up;

            float sunIntensity = 1.25f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, 12f, sunEl)) * cloudDim;
            float moonIntensity = (moonEl > 0f ? 0.12f * (float)moon.Illumination * Mathf.InverseLerp(0f, 10f, moonEl) : 0f) + 0.02f;
            moonIntensity *= cloudDim;
            // Building at night (#596): more moonlight while a tool is in hand. The procedural sky is
            // lit by this light after dark, so its exposure is scaled back by as much (UpdateSkyAndAmbient).
            float shownMoon = NightWork.ShownMoonlight(moonIntensity, m_Lift);
            m_SkyLightScale = moonIntensity / Mathf.Max(shownMoon, 1e-4f);
            moonIntensity = shownMoon;

            Vector3 toLight = sunWeight > 0f ? sunDir : moonDir;
            if (sunEl < 0f)
            {
                // Keep the light above the horizon so it never shines up through the ground.
                toLight = sunWeight > 0.5f ? new Vector3(sunDir.x, Mathf.Max(sunDir.y, 0.02f), sunDir.z).normalized : moonDir;
            }

            m_Light.transform.rotation = Quaternion.LookRotation(-toLight, Mathf.Abs(toLight.y) > 0.99f ? Vector3.forward : Vector3.up);
            Color sunColor = SunColour(sunEl);
            Color moonColor = new Color(0.62f, 0.72f, 1f);
            m_Light.color = Color.Lerp(moonColor, sunColor, sunWeight);
            m_Light.intensity = Mathf.Lerp(moonIntensity, sunIntensity, sunWeight) * (1f + m_Flash * 6f);
            m_Light.shadowStrength = Mathf.Lerp(0.35f, 0.9f, sunWeight) * (1f - 0.8f * m_Cloud);
        }

        /// <summary>
        /// How much the moon lights the night sky, 0 (no moon up, or a thin
        /// crescent low down) to 1 (a full moon 20° or more up).
        /// </summary>
        static float MoonSkyLight(in MoonState moon)
        {
            float elevation = (float)moon.Position.ElevationDegrees;
            return elevation <= 0f ? 0f : (float)moon.Illumination * Mathf.InverseLerp(0f, 20f, elevation);
        }

        /// <summary>
        /// Sky, ambient light and fog. <paramref name="ambientDaylight"/> is the
        /// daylight the ambient is drawn with: the real one, or more while a
        /// tool is in hand at night.
        /// </summary>
        void UpdateSkyAndAmbient(float sunEl, float daylight, float ambientDaylight, float cloudDim, float moonSky)
        {
            float twilight = Mathf.Clamp01(1f - Mathf.Abs(sunEl) / 8f);
            Color daySky = new Color(0.55f, 0.68f, 0.88f);
            Color overcast = new Color(0.62f, 0.64f, 0.67f);
            Color nightSky = new Color(0.035f, 0.045f, 0.08f);
            Color dusk = new Color(0.85f, 0.55f, 0.42f);

            Color sky = Color.Lerp(daySky, overcast, m_Cloud);
            sky = Color.Lerp(sky, Color.Lerp(dusk, overcast, m_Cloud), twilight * 0.5f);
            Color litSky = sky;
            sky = Color.Lerp(nightSky, litSky, daylight);
            Color ambientSky = Color.Lerp(nightSky, litSky, ambientDaylight);
            float flash = m_Flash * 3f;

            Color skyAmbient = ambientSky * (0.9f + flash);
            Color equator = Color.Lerp(ambientSky, new Color(0.5f, 0.5f, 0.48f) * ambientDaylight, 0.4f) * (0.8f + flash);
            Color ground = Color.Lerp(new Color(0.01f, 0.01f, 0.015f), new Color(0.3f, 0.29f, 0.26f), ambientDaylight) * (1f + flash);
            RenderSettings.ambientSkyColor = skyAmbient;
            RenderSettings.ambientEquatorColor = equator;
            RenderSettings.ambientGroundColor = ground;

            // Unity only rebuilds the ambient probe for baked lighting; build it here so SampleSH follows.
            var probe = new SphericalHarmonicsL2();
            probe.AddAmbientLight(equator);
            probe.AddDirectionalLight(Vector3.up, (skyAmbient - equator) * 1.2f, 1f);
            probe.AddDirectionalLight(Vector3.down, (ground - equator) * 1.2f, 1f);
            RenderSettings.ambientProbe = probe;

            RenderSettings.fogColor = Color.Lerp(sky, overcast * daylight, 0.3f + 0.4f * Mathf.Clamp01(m_Fog * 500f));
            RenderSettings.fogDensity = m_Fog;

            if (m_Skybox != null)
            {
                // After dark the procedural sky is lit by the main light, which is then the moon (or,
                // with no moon up, a light straight overhead): at a constant exposure a low moon got a
                // sunset glow round it and a moonless sky a pale daytime blue (seen in a player build,
                // issue #589). So the night exposure follows how much the moon lights the sky.
                float nightExposure = Mathf.Lerp(0.03f, 0.08f, moonSky) * m_SkyLightScale;
                m_Skybox.SetFloat("_Exposure", Mathf.Lerp(nightExposure, 1.3f, daylight) * Mathf.Lerp(1f, 0.65f, m_Cloud) + flash * 0.4f);
                m_Skybox.SetFloat("_AtmosphereThickness", Mathf.Lerp(1f, 2.2f, m_Cloud));
                m_Skybox.SetColor("_SkyTint", Color.Lerp(new Color(0.5f, 0.5f, 0.5f), new Color(0.6f, 0.6f, 0.6f), m_Cloud));
                m_Skybox.SetColor("_GroundColor", Color.Lerp(new Color(0.37f, 0.35f, 0.34f), overcast, m_Cloud));
                // The sun's disc. Once the light has gone over to the moon (sun 2° down, see
                // UpdateMainLight) none: SkyLayersPresenter draws the moon with its phase.
                float sunDisc = sunEl < -2f ? 0f : Mathf.Lerp(0.03f, 0.04f, Mathf.InverseLerp(-4f, 0f, sunEl));
                m_Skybox.SetFloat("_SunSize", sunDisc * (1f - m_Cloud));
            }
        }

        void UpdateLightning(in WeatherState weather)
        {
            m_Flash = Mathf.Max(0f, m_Flash - Time.unscaledDeltaTime * MotionComfort.FlashFade);
            if (weather.LightningStrikes <= 0 || Time.timeScale == 0f)
            {
                return;
            }

            // Strikes per real second scale with the storm and with how fast the calendar runs.
            float perSecond = weather.LightningStrikes / 20f;
            m_NextFlash -= Time.unscaledDeltaTime * perSecond;
            if (m_NextFlash > 0f)
            {
                return;
            }

            m_NextFlash = (float)(0.5 + m_FlashRandom.NextDouble() * 2.0);
            float strength = 0.6f + (float)m_FlashRandom.NextDouble() * 0.4f;
            // With reduced motion a strike lights the scene faintly and not often; every strike still thunders.
            if (MotionComfort.ShowsFlash(Time.unscaledTime, m_LastShownFlash))
            {
                m_LastShownFlash = Time.unscaledTime;
                m_Flash = strength * MotionComfort.FlashStrength;
            }

            Camera camera = Camera.main;
            Vector3 centre = camera != null ? camera.transform.position : Vector3.zero;
            double angle = m_FlashRandom.NextDouble() * Math.PI * 2;
            float distance = 300f + (float)m_FlashRandom.NextDouble() * 6000f;
            var at = new Vector3(centre.x + (float)Math.Cos(angle) * distance, 0f, centre.z + (float)Math.Sin(angle) * distance);
            LightningFlashed?.Invoke(at, distance);
        }

        static Vector3 Direction(SkyPosition p) => new Vector3((float)p.DirX, (float)p.DirY, (float)p.DirZ).normalized;

        /// <summary>Sunlight colour: deep orange on the horizon to near white high in the sky.</summary>
        public static Color SunColour(float elevation)
        {
            Color horizon = new Color(1f, 0.42f, 0.18f);
            Color low = new Color(1f, 0.78f, 0.58f);
            Color high = new Color(1f, 0.97f, 0.93f);
            return elevation < 8f
                ? Color.Lerp(horizon, low, Mathf.InverseLerp(-1f, 8f, elevation))
                : Color.Lerp(low, high, Mathf.InverseLerp(8f, 35f, elevation));
        }

        /// <summary>
        /// Colour of the grass for the time of year: lush green when the month
        /// is wet and mild, straw when it is dry and warm (a Lisbon summer),
        /// dull when it is cold. From the climate's normals.
        /// </summary>
        public static Vector4 GrassTint(Climate climate, long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            int doy = WeatherModel.DayOfYear(day);
            float rain = Climate.Daily(climate.Precipitation, doy);
            float temperature = Climate.Daily(climate.MeanTemperature, doy);
            float wet = Mathf.Clamp01(rain / 40f);
            float warm = Mathf.Clamp01((temperature - 3f) / 10f);
            float green = wet * warm;
            Color straw = new Color(1.3f, 1.08f, 0.62f);
            Color lush = new Color(0.92f, 1.1f, 0.86f);
            Color dull = new Color(0.95f, 0.92f, 0.85f);
            Color tint = Color.Lerp(straw, lush, green);
            tint = Color.Lerp(dull, tint, Mathf.Clamp01((temperature + 2f) / 8f));
            return tint;
        }

        /// <summary>
        /// -osdate 2026-07-15, -ostime 21:30 and -osweather storm move the
        /// calendar and force the weather once the game runs, for screenshots.
        /// </summary>
        IEnumerator ApplyDeveloperSwitches()
        {
            string date = DevCommandLine.Value("-osdate");
            string time = DevCommandLine.Value("-ostime");
            string weather = DevCommandLine.Value("-osweather");
            if (date == null && time == null && weather == null)
            {
                yield break;
            }

            SimClock clock;
            while (!TryGetClock(out clock) || !WeatherReport.HasWeather)
            {
                yield return null;
            }

            long target = clock.CalendarMs;
            if (date != null && DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
            {
                target = Math.Max(target, GameCalendar.ToMilliseconds(d.Year, d.Month, d.Day, 0, 0));
            }

            if (time != null)
            {
                string[] parts = time.Split(':');
                int h = int.Parse(parts[0], CultureInfo.InvariantCulture);
                int m = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
                long day = GameCalendar.DayNumber(target) * GameCalendar.MsPerDay;
                long at = day + h * GameCalendar.MsPerHour + m * GameCalendar.MsPerMinute;
                target = at > clock.CalendarMs ? at : at + GameCalendar.MsPerDay;
            }

            if (target > clock.CalendarMs)
            {
                CommandQueue.Enqueue(new AdvanceCalendarCommand(target));
                long targetHour = WeatherModel.HourNumber(target);
                while (WeatherReport.Current.HourNumber < targetHour)
                {
                    yield return null;
                }
            }

            if (weather != null && TryParseWeather(weather, out WeatherOverride kind))
            {
                CommandQueue.Enqueue(new SetWeatherCommand(kind, 24));
            }
        }

        static bool TryParseWeather(string word, out WeatherOverride kind)
        {
            if (string.Equals(word, "heavyrain", StringComparison.OrdinalIgnoreCase))
            {
                kind = WeatherOverride.HeavyRain;
                return true;
            }

            return Enum.TryParse(word, true, out kind);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            LightningFlashed = null;
            StreetLights = 0f;
        }
    }
}
