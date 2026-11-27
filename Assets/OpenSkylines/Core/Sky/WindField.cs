using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// The wind at one moment, for whatever moves with it: its speed with the
    /// gusts in it, its strength (0 calm to 1 a gale), the direction it blows
    /// from and that direction as a ground vector (X east, Z north, pointing
    /// upwind). From <see cref="WindField.At"/>.
    /// </summary>
    public readonly struct WindSample
    {
        /// <summary>Speed 10 m above the ground with the gusts in it, m/s.</summary>
        public readonly float Speed;

        /// <summary><see cref="Speed"/> against a gale (<see cref="WindField.GaleSpeed"/>), 0 to 1: the <c>wind</c> animation driver.</summary>
        public readonly float Strength;

        /// <summary>Direction it blows from, degrees clockwise from north.</summary>
        public readonly float FromDegrees;

        /// <summary>Unit ground vector towards where it comes from: X east, Z north.</summary>
        public readonly float UpwindX, UpwindZ;

        public WindSample(float speed, float fromDegrees)
        {
            Speed = Math.Max(0f, float.IsNaN(speed) ? 0f : speed);
            Strength = WindField.StrengthOf(Speed);
            FromDegrees = Astronomy.Wrap360Float(float.IsNaN(fromDegrees) ? 0f : fromDegrees);
            double a = Astronomy.Rad(FromDegrees);
            UpwindX = (float)Math.Sin(a);
            UpwindZ = (float)Math.Cos(a);
        }

        /// <summary>Unit ground vector the wind blows towards (where smoke drifts): X east, Z north.</summary>
        public float DownwindX => -UpwindX;
        public float DownwindZ => -UpwindZ;

        public override string ToString() => $"{Speed:0.0} m/s from {FromDegrees:0}° (strength {Strength:0.00})";
    }

    /// <summary>
    /// The wind as things on the map feel it (issue #383): flags, windsocks,
    /// vanes, wind turbines and windmill sails, smoke (#382), trees (#386).
    /// The weather (<see cref="WeatherModel"/>) sets each calendar hour's mean
    /// wind, its strongest gusts and its direction, saved with the weather;
    /// this adds the gusts and veering within the hour as a fixed function of
    /// the movement clock's seconds, so it needs nothing saved, has no chance
    /// in it and every player sees the same. Plain C#.
    ///
    /// <code>
    /// WindSample wind = WindField.Now(seconds);       // from WeatherReport.Current
    /// float flutter = wind.Strength;                  // 0 calm .. 1 gale
    /// Vector3 drift = new Vector3(wind.DownwindX, 0f, wind.DownwindZ) * wind.Speed;
    /// </code>
    /// </summary>
    public static class WindField
    {
        /// <summary>A gale (Beaufort 8, about 18 m/s): strength 1.</summary>
        public const float GaleSpeed = 18f;

        /// <summary>How much the direction swings within the hour, degrees either way, in a light wind (half that in a gale).</summary>
        public const float VeerDegrees = 8f;

        /// <summary>A modern wind turbine: starts turning at 3 m/s at the hub, full power from 12 m/s, stops (feathered) from 25 m/s.</summary>
        public const float CutInSpeed = 3f, RatedSpeed = 12f, CutOutSpeed = 25f;

        /// <summary>A large turbine's turns a minute at rated speed.</summary>
        public const float TurbineRatedRpm = 15f;

        /// <summary>Hub height the turbines' wind is taken at, metres, and the roughness of the land round them.</summary>
        public const float HubHeight = 80f, HubRoughness = 0.1f;

        /// <summary>No wind: before there is weather.</summary>
        public static WindSample Calm => new WindSample(0f, 0f);

        /// <summary>Strength of a wind of this speed, 0 calm to 1 a gale or more.</summary>
        public static float StrengthOf(float speed) => float.IsNaN(speed) ? 0f : Math.Max(0f, Math.Min(1f, speed / GaleSpeed));

        /// <summary>
        /// The wind now, from the current weather (<see cref="WeatherReport"/>);
        /// calm when there is no weather (no game, a test world). The one place
        /// a view asks for the wind.
        /// </summary>
        public static WindSample Now(double seconds) => WeatherReport.HasWeather ? At(WeatherReport.Current, seconds) : Calm;

        /// <summary>
        /// The wind of an hour's weather at a moment of the movement clock: the
        /// mean speed rising to the hour's gusts now and then (three slow waves
        /// that line up only rarely), the direction veering a little.
        /// </summary>
        public static WindSample At(in WeatherState w, double seconds)
        {
            float mean = Math.Max(0f, w.WindSpeed);
            float gust = Math.Max(mean, w.WindGust);
            return new WindSample(mean + (gust - mean) * Gustiness(seconds), w.WindFrom + Veer(seconds, StrengthOf(mean)));
        }

        /// <summary>How far towards the hour's gusts the wind is at this moment, 0 to 1: mostly low, short peaks.</summary>
        public static float Gustiness(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return 0f;
            double s = 0.5 * Math.Sin(Tau * seconds / 7.3) + 0.3 * Math.Sin(Tau * seconds / 13.1 + 1.3) + 0.2 * Math.Sin(Tau * seconds / 31.7 + 2.1);
            double g = 0.5 + 0.5 * s;
            return (float)(g * g * g);
        }

        /// <summary>Degrees the wind is off its hour's direction at this moment.</summary>
        public static float Veer(double seconds, float strength)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return 0f;
            double v = 0.7 * Math.Sin(Tau * seconds / 23.0) + 0.3 * Math.Sin(Tau * seconds / 9.7 + 0.6);
            return (float)(v * VeerDegrees * (1.0 - 0.5 * Math.Max(0f, Math.Min(1f, strength))));
        }

        // ---------------------------------------------------- wind turbines

        /// <summary>Wind at a turbine's hub from the 10 m reading (<see cref="WeatherEffects.WindAtHeight"/>).</summary>
        public static float HubSpeed(float speedAt10m, float hubHeight = HubHeight)
        {
            var w = new WeatherState { WindSpeed = Math.Max(0f, speedAt10m) };
            return WeatherEffects.WindAtHeight(w, hubHeight, HubRoughness);
        }

        /// <summary>
        /// A turbine's turns a minute in this wind at its hub: none below
        /// cut-in, from a third of rated speed at cut-in up to rated, rated
        /// beyond, and none from cut-out on (the blades feathered in a storm).
        /// </summary>
        public static float TurbineRpm(float hubSpeed)
        {
            if (!(hubSpeed >= CutInSpeed) || hubSpeed >= CutOutSpeed) return 0f;
            float f = Math.Min(1f, (hubSpeed - CutInSpeed) / (RatedSpeed - CutInSpeed));
            return TurbineRatedRpm * (1f / 3f + 2f / 3f * f);
        }

        /// <summary>
        /// A turbine's output against its rating in this wind at its hub, 0 to
        /// 1: the cube of the speed between cut-in and rated, full up to cut-out,
        /// none beyond. Every wind turbine of the utilities follows it
        /// (<see cref="OpenSkylines.Core.Utilities.WindFarms"/>, issue #43).
        /// </summary>
        public static float TurbinePower(float hubSpeed)
        {
            if (!(hubSpeed >= CutInSpeed) || hubSpeed >= CutOutSpeed) return 0f;
            if (hubSpeed >= RatedSpeed) return 1f;
            double c = CutInSpeed * CutInSpeed * CutInSpeed, r = RatedSpeed * RatedSpeed * RatedSpeed;
            return (float)((hubSpeed * (double)hubSpeed * hubSpeed - c) / (r - c));
        }

        /// <summary>A wind farm's output this hour, per mille of its rating (the hour's mean wind at the hub).</summary>
        public static int TurbinePermille(in WeatherState w) =>
            (int)Math.Round(1000.0 * TurbinePower(WeatherEffects.WindAtHeight(w, HubHeight, HubRoughness)));

        /// <summary>
        /// A windmill's sails, turns a minute: still in a calm, about 6 in a
        /// breeze up to 15 in a strong wind, and furled (still again) in a gale.
        /// </summary>
        public static float SailRpm(float strength)
        {
            if (!(strength > 0.08f) || strength >= 0.95f) return 0f;
            return 4f + 11f * Math.Min(1f, strength / 0.6f);
        }

        // ---------------------------------------------------- flags and vanes

        /// <summary>
        /// Turn about the vertical, degrees, that brings a part made facing +Z
        /// (a vane's arrow, a turbine's rotor) to face a direction given in its
        /// own axes (x, z): 0 for +Z, 90 for +X. 0 for no direction.
        /// </summary>
        public static float YawTowards(float x, float z) =>
            x * x + z * z < 1e-12f ? 0f : (float)(Math.Atan2(x, z) * 180.0 / Math.PI);

        /// <summary>How far out a flag or windsock flies, 0 hanging to 1 straight out: fully from a fresh breeze (strength 0.4, about 7 m/s).</summary>
        public static float FlagLift(float strength)
        {
            float t = Math.Max(0f, Math.Min(1f, (float.IsNaN(strength) ? 0f : strength) / 0.4f));
            return t * t * (3f - 2f * t);
        }

        /// <summary>How many times a second a flag flaps: faster in a stronger wind.</summary>
        public static float FlutterHz(float strength) => 0.4f + 2.6f * Math.Max(0f, Math.Min(1f, strength));

        /// <summary>
        /// A flapping part's swing either way at this phase (turns), degrees:
        /// wide and lazy in a light wind, tight in a strong one, none in a calm.
        /// </summary>
        public static float FlutterDegrees(double phaseTurns, float strength)
        {
            if (!(strength > 0.01f)) return 0f;
            float amplitude = 14f * Math.Min(1f, strength / 0.15f) * (1f - 0.6f * Math.Min(1f, strength));
            double p = phaseTurns - Math.Floor(phaseTurns);
            return amplitude * (float)(0.75 * Math.Sin(Tau * p) + 0.25 * Math.Sin(2.0 * Tau * p + 0.9));
        }

        const double Tau = 2.0 * Math.PI;
    }
}
