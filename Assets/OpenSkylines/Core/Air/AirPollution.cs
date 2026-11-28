using System;
using System.Collections.Generic;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Air
{
    /// <summary>What puts something into the air, for the share of each in the city's emissions.</summary>
    public enum AirSourceKind : byte
    {
        /// <summary>Cars, lorries and buses on the roads.</summary>
        Traffic,

        /// <summary>Firms whose industry has a pollution class above 0.</summary>
        Industry,

        /// <summary>Power plants that burn something (waste to energy).</summary>
        Power,

        /// <summary>District heating plants and homes' own heating.</summary>
        Heating,

        /// <summary>Wildfires' smoke (issue #580, <c>WildfireSmoke</c>).</summary>
        Fire,
    }

    /// <summary>One emitter this hour: where, how much (grams of fine particles an hour) and what kind.</summary>
    public struct AirSource
    {
        public float X, Z;
        public float GramsPerHour;
        public AirSourceKind Kind;

        public AirSource(float x, float z, float gramsPerHour, AirSourceKind kind)
        {
            X = x;
            Z = z;
            GramsPerHour = gramsPerHour;
            Kind = kind;
        }
    }

    /// <summary>The weather the air is stepped in: the hour's mean wind, the rain and the temperature.</summary>
    public readonly struct AirWeather
    {
        /// <summary>Mean wind 10 m above the ground, m/s.</summary>
        public readonly float WindSpeed;

        /// <summary>Direction the wind blows from, degrees clockwise from north.</summary>
        public readonly float WindFrom;

        /// <summary>Rain (or snow) falling, mm an hour.</summary>
        public readonly float Precipitation;

        /// <summary>Air temperature, °C.</summary>
        public readonly float Temperature;

        public AirWeather(float windSpeed, float windFrom, float precipitation, float temperature)
        {
            WindSpeed = float.IsNaN(windSpeed) ? 0f : Math.Max(0f, windSpeed);
            WindFrom = float.IsNaN(windFrom) ? 0f : windFrom;
            Precipitation = float.IsNaN(precipitation) ? 0f : Math.Max(0f, precipitation);
            Temperature = float.IsNaN(temperature) ? 15f : temperature;
        }

        /// <summary>The hour's weather from the weather model.</summary>
        public static AirWeather Of(in WeatherState w) => new AirWeather(w.WindSpeed, w.WindFrom, w.PrecipitationRate, w.Temperature);

        /// <summary>Used when there is no weather yet (a test world): a light westerly, dry and mild.</summary>
        public static AirWeather Default => new AirWeather(3f, 270f, 0f, 12f);
    }

    /// <summary>
    /// Air pollution (issue #112): fine particles (PM2.5) the city adds to the
    /// air, in µg/m³ above the clean background, held in the saved number layer
    /// <see cref="LayerName"/> (32 m cells). Once a game hour the sources emit
    /// (traffic on each road, industry by pollution class and workforce,
    /// burning power plants, district heating plants and homes' heating when
    /// it is cold), the wind carries the field downwind, it spreads to the
    /// neighbouring cells, and it settles and washes out, faster in wind and
    /// rain. Deterministic: only +, -, x and / on floats, the wind's direction
    /// read from a table of 16 compass points, the sources in the caller's fixed
    /// order. Plain C#; the simulation feeds it (<c>AirPollutionSystem</c>).
    /// Land value (#109) and health read the layer.
    /// </summary>
    public static class AirPollution
    {
        /// <summary>The number layer's name: µg/m³ of fine particles above the background, 0 and up.</summary>
        public const string LayerName = "air-pollution";

        /// <summary>Cell size asked for, metres.</summary>
        public const float CellMetres = 32f;

        /// <summary>Highest value a cell holds (a cap against runaway sums).</summary>
        public const float MaxValue = 2000f;

        /// <summary>Below this a cell counts as clean (its tile can be freed), µg/m³.</summary>
        public const float NegligibleValue = 0.01f;

        /// <summary>
        /// Height the emissions mix into, metres: a gram spread over a cell
        /// of air this deep. Shallow on purpose, so pollution is felt near its
        /// source as it is under a real city's inversions.
        /// </summary>
        public const float MixingHeight = 100f;

        /// <summary>
        /// Seconds of wind the field drifts each game hour. A game hour is a
        /// short while to watch, so smog drifts as far as the wind would carry
        /// it in a minute (240 m in a 4 m/s breeze) rather than an hour's 14 km,
        /// and plumes stay on the map.
        /// </summary>
        public const float CarrySeconds = 60f;

        /// <summary>Most one-cell drift steps in an hour (a gale).</summary>
        public const int MaxDriftSteps = 32;

        /// <summary>Hours for half the pollution to settle in still, dry air; wind shortens it.</summary>
        public const float StillHalfLifeHours = 12f;

        /// <summary>Wind speed, m/s, that halves the half-life again (ventilation).</summary>
        public const float VentilationSpeed = 4f;

        /// <summary>Half-life while it rains, hours (washout).</summary>
        public const float RainHalfLifeHours = 3f;

        /// <summary>Rain from which washout counts, mm an hour.</summary>
        public const float RainFrom = 0.3f;

        // ---------------------------------------------------- emission rates

        /// <summary>A car on a road this hour, grams of fine particles an hour (exhaust, tyres and brakes over about 30 km).</summary>
        public const float CarGramsPerHour = 0.5f;

        /// <summary>A lorry or bus on a road this hour, grams an hour.</summary>
        public const float HeavyGramsPerHour = 3f;

        /// <summary>A worker's share of a firm's emissions by its industry's pollution class (0 none to 3 heavy), grams an hour.</summary>
        public static readonly float[] GramsPerWorkerHour = { 0f, 0.05f, 0.3f, 1.5f };

        /// <summary>A household's own heating on the coldest days (wood stoves and boilers mixed), grams an hour.</summary>
        public const float HomeHeatingGramsPerHour = 0.04f;

        /// <summary>Burning utility plants by facility type id: grams an hour at full output. Mods may add theirs.</summary>
        public static readonly Dictionary<string, float> FacilityGramsPerHour = new Dictionary<string, float>
        {
            ["power.waste_to_energy"] = 40f,
            ["heat.boiler_plant"] = 15f,
            ["heat.biomass_plant"] = 120f,
            // Dispatched power plants (issue #247) at full output, with their filters; scaled by load (PowerPlants.AirGrams).
            ["power.coal"] = 600f,
            ["power.biomass"] = 150f,
            ["power.gas_ccgt"] = 20f,
            ["power.gas_peaker"] = 15f,
        };

        /// <summary>Temperature heating starts below, °C (as <see cref="Utilities.DemandModel.HeatingBelowDeci"/>).</summary>
        public const float HeatingBelow = 15.5f;

        /// <summary>Degrees below <see cref="HeatingBelow"/> at which heating is at full output.</summary>
        public const float HeatingFullBelow = 20f;

        /// <summary>Share of a heating plant's output that runs all year for hot water.</summary>
        public const float HotWaterShare = 0.15f;

        /// <summary>How hard heating works at this temperature, 0 (warm) to 1 (bitter cold).</summary>
        public static float HeatingLoad(float temperature)
        {
            if (float.IsNaN(temperature)) return 0f;
            float load = (HeatingBelow - temperature) / HeatingFullBelow;
            return load < 0f ? 0f : load > 1f ? 1f : load;
        }

        /// <summary>A road's traffic counted this hour, grams an hour.</summary>
        public static float TrafficGrams(int light, int heavy) => Math.Max(0, light) * CarGramsPerHour + Math.Max(0, heavy) * HeavyGramsPerHour;

        /// <summary>A firm's emissions, grams an hour: its workers times its industry's class rate.</summary>
        public static float IndustryGrams(int pollutionClass, int workers)
        {
            if (pollutionClass <= 0 || workers <= 0) return 0f;
            int c = Math.Min(pollutionClass, GramsPerWorkerHour.Length - 1);
            return GramsPerWorkerHour[c] * workers;
        }

        /// <summary>A utility facility's emissions at this temperature, grams an hour; 0 for one that burns nothing.</summary>
        public static float FacilityGrams(string typeId, float temperature, out AirSourceKind kind)
        {
            kind = AirSourceKind.Power;
            if (typeId == null || !FacilityGramsPerHour.TryGetValue(typeId, out float full)) return 0f;
            if (!typeId.StartsWith("heat.", StringComparison.Ordinal)) return full;
            kind = AirSourceKind.Heating;
            return full * (HotWaterShare + (1f - HotWaterShare) * HeatingLoad(temperature));
        }

        /// <summary>A household's own heating at this temperature, grams an hour.</summary>
        public static float HomeHeatingGrams(float temperature) => HomeHeatingGramsPerHour * HeatingLoad(temperature);

        // ---------------------------------------------------- the field

        /// <summary>The city's air pollution layer, made empty if there is none. Ask with these settings every time.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) => layers?.GetOrCreateMetres(
            LayerName, NumberLayerKind.Saved, CellMetres, baseline: 0f, min: 0f, max: MaxValue, negligible: NegligibleValue);

        /// <summary>µg/m³ one gram adds to a cell of this size, mixed up to <see cref="MixingHeight"/>.</summary>
        public static float MicrogramsPerGram(float cellSize) => 1e6f / (cellSize * cellSize * MixingHeight);

        /// <summary>
        /// One game hour of the air: the sources emit (in the order given),
        /// the wind carries the field (<see cref="Drift"/>), it spreads, and it
        /// settles (<see cref="Keep"/>). Returns the grams emitted.
        /// </summary>
        public static float Step(NumberLayer layer, IReadOnlyList<AirSource> sources, in AirWeather weather)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            float perGram = MicrogramsPerGram(layer.CellSize);
            float total = 0f;
            if (sources != null)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    AirSource s = sources[i];
                    if (!(s.GramsPerHour > 0f) || float.IsNaN(s.X) || float.IsNaN(s.Z)) continue;
                    layer.AddPoint(s.X, s.Z, s.GramsPerHour * perGram);
                    total += s.GramsPerHour;
                }

                layer.Flush();
            }

            Drift(layer, weather);
            layer.Diffuse(DiffuseRate(weather.WindSpeed));
            layer.Decay(Keep(weather));
            return total;
        }

        /// <summary>Carries the field downwind by <see cref="DriftMetres"/>, one cell or less a step.</summary>
        public static void Drift(NumberLayer layer, in AirWeather weather)
        {
            float distance = DriftMetres(weather.WindSpeed);
            if (!(distance > 0f) || layer.IsEmpty) return;
            Downwind(weather.WindFrom, out float x, out float z);
            int steps = (int)Math.Ceiling(distance / layer.CellSize);
            steps = Math.Max(1, Math.Min(MaxDriftSteps, steps));
            float step = Math.Min(distance / steps, layer.CellSize);
            for (int s = 0; s < steps; s++)
            {
                layer.Advect(x * step, z * step);
            }
        }

        /// <summary>How far the field drifts in a game hour in this wind, metres.</summary>
        public static float DriftMetres(float windSpeed) => float.IsNaN(windSpeed) ? 0f : Math.Max(0f, windSpeed) * CarrySeconds;

        /// <summary>How fast it spreads to the neighbouring cells: a little in a calm, more in a gusty wind.</summary>
        public static float DiffuseRate(float windSpeed)
        {
            float r = 0.05f + 0.02f * (float.IsNaN(windSpeed) ? 0f : Math.Max(0f, windSpeed));
            return Math.Min(0.2f, r);
        }

        /// <summary>The hour's half-life of pollution in the air, hours: shorter in wind, short in rain.</summary>
        public static float HalfLifeHours(in AirWeather weather)
        {
            float h = StillHalfLifeHours / (1f + weather.WindSpeed / VentilationSpeed);
            if (weather.Precipitation >= RainFrom) h = Math.Min(h, RainHalfLifeHours);
            return Math.Max(1f, h);
        }

        /// <summary>
        /// Share kept over one hour, 2^(-1/half-life), by the Padé form
        /// (2h - ln 2) / (2h + ln 2), which needs no Math.Pow and gives the
        /// same bits everywhere (within 0.1 % of the exact value).
        /// </summary>
        public static float Keep(in AirWeather weather)
        {
            const float ln2 = 0.6931472f;
            float h = HalfLifeHours(weather);
            return (2f * h - ln2) / (2f * h + ln2);
        }

        // sin and cos of the 16 compass points, from north clockwise.
        static readonly float[] s_Sin = { 0f, 0.38268343f, 0.70710678f, 0.92387953f, 1f, 0.92387953f, 0.70710678f, 0.38268343f, 0f, -0.38268343f, -0.70710678f, -0.92387953f, -1f, -0.92387953f, -0.70710678f, -0.38268343f };
        static readonly float[] s_Cos = { 1f, 0.92387953f, 0.70710678f, 0.38268343f, 0f, -0.38268343f, -0.70710678f, -0.92387953f, -1f, -0.92387953f, -0.70710678f, -0.38268343f, 0f, 0.38268343f, 0.70710678f, 0.92387953f };

        /// <summary>The compass point (0 north, 4 east ... 15) nearest a direction in degrees.</summary>
        public static int CompassPoint(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return 0;
            int k = (int)Math.Floor(degrees / 22.5f + 0.5f) % 16;
            return k < 0 ? k + 16 : k;
        }

        /// <summary>Unit ground vector (X east, Z north) the wind blows towards, from the direction it blows from, to the nearest compass point.</summary>
        public static void Downwind(float fromDegrees, out float x, out float z)
        {
            int k = CompassPoint(fromDegrees);
            x = -s_Sin[k];
            z = -s_Cos[k];
        }

        // ---------------------------------------------------- effects

        /// <summary>Annual level the WHO guidance aims for, µg/m³; up to here there is no harm counted.</summary>
        public const float HarmlessUpTo = 10f;

        /// <summary>µg/m³ above <see cref="HarmlessUpTo"/> per point of health lost.</summary>
        public const float PerHealthPoint = 6f;

        /// <summary>Most health points pollution takes.</summary>
        public const int MaxHealthPenalty = 15;

        /// <summary>
        /// Points off the health people at home drift towards (0 to 100 scale)
        /// for the pollution there: none up to <see cref="HarmlessUpTo"/>, a
        /// point per <see cref="PerHealthPoint"/> µg/m³ more, at most <see cref="MaxHealthPenalty"/>.
        /// </summary>
        public static int HealthPenalty(float microgramsPerM3)
        {
            if (!(microgramsPerM3 > HarmlessUpTo)) return 0;
            float p = (microgramsPerM3 - HarmlessUpTo) / PerHealthPoint;
            return p >= MaxHealthPenalty ? MaxHealthPenalty : (int)p;
        }

        /// <summary>Bands of the European air quality index for PM2.5 (µg/m³): good, fair, moderate, poor, very poor, extremely poor.</summary>
        public static readonly float[] BandUpTo = { 10f, 20f, 25f, 50f, 75f };

        /// <summary>The band of a level: 0 good ... 5 extremely poor.</summary>
        public static int Band(float microgramsPerM3)
        {
            for (int b = 0; b < BandUpTo.Length; b++)
            {
                if (!(microgramsPerM3 > BandUpTo[b])) return b;
            }

            return BandUpTo.Length;
        }
    }
}
