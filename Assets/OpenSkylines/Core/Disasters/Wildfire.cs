using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// What the wildfire disaster needs of the running game (issue #347): the
    /// simulation's <c>WildfireSystem</c> is it, set on <see cref="WildfireSession.Host"/>
    /// while a world runs. Kept apart so the kind stays plain C#.
    /// </summary>
    public interface IWildfireHost
    {
        /// <summary>Fire danger now, 0 to 1 (<see cref="Terrain.Layers.FireRisk.Danger(in Sky.WeatherState, float)"/>).</summary>
        float Danger { get; }

        /// <summary>
        /// Sets a wildfire off near (x, z): at the cell of most fuel within
        /// <paramref name="searchMetres"/>, <paramref name="radiusCells"/> cells
        /// across; the fire's id (<see cref="WildfireIncident.Id"/>), or 0 when
        /// nothing there can burn.
        /// </summary>
        int Start(float x, float z, float searchMetres, int radiusCells, int disasterId);

        /// <summary>What a fire cost: the buildings it set alight that were lost or damaged.</summary>
        DisasterToll TollOf(int incident);
    }

    /// <summary>
    /// The game's wildfires (issue #347): its one <see cref="Wildfires"/>, which
    /// the simulation steps on the movement clock, saves (<c>services.wildfires</c>)
    /// and lights; and the <see cref="Host"/> the disaster kind asks.
    /// </summary>
    public static class WildfireSession
    {
        static Wildfires s_Current;

        /// <summary>The game's wildfires (made empty when there are none).</summary>
        public static Wildfires Current => s_Current ??= new Wildfires();

        /// <summary>The running game, or null (tests, the menu).</summary>
        public static IWildfireHost Host { get; set; }

        public static void Set(Wildfires fires) => s_Current = fires ?? new Wildfires();

        public static void Reset() => s_Current = null;

        /// <summary>The drought's part of the fire danger (issue #351), 0 (none) to 1 (extreme): <see cref="Drought.Strength"/>, by the level declared.</summary>
        public static float DroughtShare => Math.Max(0f, Math.Min(1f, DroughtSession.Current.Strength));

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Current = null;
            Host = null;
        }
    }

    /// <summary>
    /// The wildfire as a disaster kind (issue #347, through the scheduler
    /// #342). It happens where there is vegetation to burn (the
    /// <see cref="DisasterFeatures.Vegetation"/> feature, from the fire fuel
    /// layer), more often the more of it the map has and the drier and hotter
    /// the weather is (<see cref="DangerWeight"/>). When it strikes it lights
    /// the vegetation at its place (<see cref="IWildfireHost.Start"/>, a few
    /// cells for a severe one); the fire then runs by itself in
    /// <see cref="Wildfires"/> (the wind, the slope, the fuel, the fire
    /// engines) and the disaster strikes until it is out, its reach following
    /// the burnt ground. Then two days of aftermath, and its toll: the
    /// buildings it set alight that were lost or damaged.
    /// </summary>
    public sealed class WildfireKind : DisasterKind
    {
        /// <summary>Hectares of full fuel at which the map has the realistic rate (a municipality with this much woods and scrub).</summary>
        public const double ReferenceHectares = 2_000d;

        /// <summary>The longest a wildfire can strike before it is called over, calendar days (it ends sooner, when out).</summary>
        public const int MaxImpactDays = 5;

        public const int AftermathDays = 2;

        public override string Id => DisasterIds.Wildfire;

        public override string Name => Translations.Mark("Wildfire");

        public override DisasterHazard Hazards => DisasterHazard.Fire;

        /// <summary>Wildfires big enough to be disasters, a year, on a map with <see cref="ReferenceHectares"/> of fuel, in average fire weather.</summary>
        public override double YearlyRate => 0.3d;

        public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.Vegetation };

        /// <summary>
        /// How much the fire weather multiplies the rate: none below 0.15
        /// (damp), then the danger over 0.4 squared, at most 4.
        /// </summary>
        public static double DangerWeight(float danger)
        {
            if (!(danger >= 0.15f)) return 0d;
            double w = danger / 0.4d;
            return Math.Min(4d, w * w);
        }

        /// <summary>The rate, times the map's fuel against <see cref="ReferenceHectares"/> (at most three times) and the fire weather now.</summary>
        public override double RateAt(DisasterSite site)
        {
            double rate = base.RateAt(site);
            if (rate <= 0 || site == null) return 0d;
            double fuel = Math.Min(3d, site.Amount(DisasterFeatures.Vegetation) / ReferenceHectares);
            IWildfireHost host = WildfireSession.Host;
            return rate * fuel * DangerWeight(host?.Danger ?? 0.4f);
        }

        /// <summary>Its first reach, metres (the place's radius); it follows the burnt ground once it burns.</summary>
        public override float RadiusM(double severity) => (float)(50 + 450 * Clamp01(severity));

        public override long LeadTimeMs(double severity) => 0;

        public override long ImpactMs(double severity) => MaxImpactDays * DisasterTime.Day;

        public override long AftermathMs(double severity) => AftermathDays * DisasterTime.Day;

        public override bool PostsOwnNotices => true;

        /// <summary>The fire a disaster lit (<see cref="WildfireIncident.Id"/>), or 0.</summary>
        public static int IncidentOf(Disaster d) => d?.Data is int id ? id : 0;

        /// <summary>Cells across the first fire: 0 for a small one, up to 3.</summary>
        public static int StartRadiusCells(double severity) => (int)Math.Round(3 * Clamp01(severity));

        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            IWildfireHost host = WildfireSession.Host;
            int incident = host?.Start(d.Place.X, d.Place.Z, Math.Max(64f, d.RadiusM), StartRadiusCells(d.Severity), d.Id) ?? 0;
            d.Data = incident;
            WildfireIncident fire = incident != 0 ? WildfireSession.Current.Incident(incident) : null;
            if (fire != null)
            {
                d.Place.X = fire.X;
                d.Place.Z = fire.Z;
                d.Place.RadiusM = fire.RadiusMetres;
            }
            else
            {
                // Nothing there would burn (rain, burnt ground): it fizzles out.
                EndImpact(d, ctx.NowMs);
            }
        }

        /// <summary>While it burns its reach follows the fire; once out, the aftermath begins.</summary>
        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            if (d.Phase != DisasterPhase.Impact) return;
            WildfireIncident fire = WildfireSession.Current.Incident(IncidentOf(d));
            if (fire != null) d.Place.RadiusM = fire.RadiusMetres;
            if (fire == null || !fire.Active) EndImpact(d, ctx.NowMs);
        }

        public override void OnOver(Disaster d, DisasterContext ctx)
        {
            int incident = IncidentOf(d);
            if (incident == 0 || WildfireSession.Host == null) return;
            ctx.Scheduler?.Report(d, WildfireSession.Host.TollOf(incident), ctx.NowMs);
        }

        /// <summary>Where it burns now: the cells of its fire, by their fuel; burnt ground and the rest of the map 0.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact) return 0f;
            int incident = IncidentOf(d);
            if (incident == 0) return 0f;
            WildfireCell c = WildfireSession.Current.CellAt(x, z);
            return c != null && c.Incident == incident ? Math.Max(0.3f, c.Fuel) : 0f;
        }

        /// <summary>Moves the aftermath (and the end) up to now, so the scheduler's next step starts it.</summary>
        static void EndImpact(Disaster d, long nowMs)
        {
            if (d.AftermathMs <= nowMs) return;
            d.AftermathMs = nowMs;
            d.OverMs = nowMs + AftermathDays * DisasterTime.Day;
        }

        public override void WriteData(Disaster d, BinaryWriter w) => w.Write(IncidentOf(d));

        public override void ReadData(Disaster d, BinaryReader r, int length) => d.Data = length >= 4 ? r.ReadInt32() : 0;
    }

    /// <summary>
    /// Wildfire smoke (issue #580): each burning cell of the fuel layer is a
    /// source of fine particles for the air pollution field, which carries
    /// and spreads it downwind as it does any (<see cref="Air.AirPollution.Step"/>,
    /// <see cref="Air.AirSourceKind.Fire"/>). What burns is its fuel share of
    /// <see cref="FuelKgPerM2"/>, giving off <see cref="GramsPerKg"/> of PM2.5
    /// (Andreae 2019, forest and scrub); most of the smoke rises with the
    /// fire's heat, <see cref="NearGroundShare"/> of it stays where people
    /// breathe it.
    /// </summary>
    public static class WildfireSmoke
    {
        /// <summary>Fuel a full-fuel cell burns, kg a square metre (litter, undergrowth and some of the canopy).</summary>
        public const float FuelKgPerM2 = 2f;

        /// <summary>Fine particles a kilogram of vegetation burnt gives off, grams.</summary>
        public const float GramsPerKg = 12f;

        /// <summary>The share of the smoke near the ground, the rest lifted by the fire's plume.</summary>
        public const float NearGroundShare = 0.02f;

        /// <summary>
        /// The smoke near the ground of one burning cell of <paramref name="cellMetres"/>
        /// a side with <paramref name="fuel"/> (0 to 1) that burns for
        /// <paramref name="burnSeconds"/>, grams an hour: all it gives off when it
        /// burns out within the hour, else the hour's share.
        /// </summary>
        public static float GramsPerHour(float fuel, int burnSeconds, float cellMetres)
        {
            if (!(fuel > 0f) || !(cellMetres > 0f)) return 0f;
            float grams = Math.Min(1f, fuel) * FuelKgPerM2 * cellMetres * cellMetres * GramsPerKg * NearGroundShare;
            float hourShare = burnSeconds > 3600 ? 3600f / burnSeconds : 1f;
            return grams * hourShare;
        }
    }
}
