using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a coastal flood tells the player (issue #345); the game in progress words and posts them.</summary>
    public enum CoastalFloodNotice : byte
    {
        /// <summary>A forecast changed the warning (<see cref="CoastalSurge.Level"/>; None: stood down).</summary>
        Forecast = 0,

        /// <summary>The sea starts to rise.</summary>
        Arrives = 1,

        /// <summary>The water has gone: what it cost, how many left.</summary>
        Receded = 2,

        /// <summary>The low coast was ordered to leave (<see cref="CoastalSurge.EvacuatedPeople"/>).</summary>
        Evacuated = 3,
    }

    /// <summary>
    /// The game a coastal flood happens in (issue #345): the tide, the coast's
    /// buildings and defences, the sea's water and the city's purse. The
    /// simulation's <c>CoastalFloodSession</c> is the game's; tests give their own.
    /// Heights are metres above mean sea level.
    /// </summary>
    public interface ICoastalFloodWorld
    {
        /// <summary>How big surges get on this map's sea.</summary>
        SurgeClimate Climate { get; }

        /// <summary>The predicted tide at a calendar time, metres above mean sea level.</summary>
        float TideAtM(long calendarMs);

        /// <summary>Where the coast near the surge's stations floods from (the lowest doorstep), and the lowest flood defence crest there; NaN for none.</summary>
        void Thresholds(Disaster d, CoastalSurge s, out float floodFromM, out float defenceCrestM);

        /// <summary>Raises the sea at the stations (a storm surge high water); its id, or 0 when there is no sea to raise.</summary>
        int RaiseSea(Disaster d, CoastalSurge s, long nowMs);

        /// <summary>The sea at the surge's first station now, NaN when not known.</summary>
        float SeaNowM(CoastalSurge s, long nowMs);

        /// <summary>Flood water over the ground at a point now, metres (0 where dry).</summary>
        float FloodDepthM(float x, float z);

        /// <summary>Closes every open gate in the flood walls and levees within reach, adding each to <see cref="CoastalSurge.ClosedGates"/>.</summary>
        void CloseGates(Disaster d, CoastalSurge s);

        /// <summary>Opens the gates in <see cref="CoastalSurge.ClosedGates"/> again and clears it.</summary>
        void OpenGates(CoastalSurge s);

        /// <summary>Counts the households and people living below the forecast peak within reach into <see cref="CoastalSurge.EvacuatedHouseholds"/> and <see cref="CoastalSurge.EvacuatedPeople"/>.</summary>
        void CountEvacuees(Disaster d, CoastalSurge s);

        /// <summary>Pays for the evacuees' shelter from the city's budget, cents.</summary>
        void PayShelter(long cents);

        /// <summary>The flood damage done while it struck, for its toll.</summary>
        DisasterToll Losses(Disaster d, CoastalSurge s);

        /// <summary>Tells the player.</summary>
        void Notice(Disaster d, CoastalSurge s, CoastalFloodNotice what, long nowMs);
    }

    /// <summary>
    /// A coastal flood (issue #345, the <c>flood.coastal</c> disaster): a
    /// storm surge on top of the tide floods the low coast. Rare by the
    /// map's <see cref="SurgeClimate"/> (about once a year a storm worth
    /// watching; the worst draws are the ten-thousand-year surge), it is seen
    /// three days out and forecast again at 72, 48, 24, 12, 6 and 3 hours
    /// (<see cref="SurgeForecast"/>); a forecast that floods the coast warns
    /// the city (<see cref="DisasterScheduler.Warn"/>) and closes the flood
    /// gates. While it strikes, Waterworks' storm surge high water
    /// (issue #38) raises the sea at stations along the coast: flood walls
    /// and levees hold, overtop or breach, and the water's flood bodies do
    /// the damage (issue #241) and fill the flood depth layer (issue #123).
    /// The warning's lead saves part of the damage; an evacuation moves people
    /// out (paid as shelter) and saves a little more. A storm (#348) may set
    /// one off as a chained disaster.
    /// </summary>
    public sealed class CoastalFloodKind : DisasterKind
    {
        public const string KindId = DisasterIds.CoastalFlood;

        /// <summary>Stations are picked at least this far apart along the coast, metres, and at most this many.</summary>
        public const float StationSpacingM = 1_000f;
        public const int MaxStations = 12;

        /// <summary>How far each station's water may spread, metres.</summary>
        public const float StationRadiusM = 1_500f;

        /// <summary>A surge set off by a storm already raging (a chained disaster) comes this soon, calendar ms.</summary>
        public const long ChainedLeadMs = 6 * DisasterTime.Hour;

        /// <summary>Flood water this deep at a point is the worst (intensity 1), metres.</summary>
        public const float FullIntensityDepthM = 2f;

        /// <summary>The game's world (the session sets it); null: the surge is only counted, nothing is raised.</summary>
        public static ICoastalFloodWorld World { get; set; }

        /// <summary>The sea's surge climate: the world's, else the Atlantic's.</summary>
        public static SurgeClimate Climate => World?.Climate ?? SurgeClimate.Atlantic;

        public override string Id => KindId;
        public override string Name => Translations.Mark("Coastal flood");
        public override DisasterHazard Hazards => DisasterHazard.Water;

        /// <summary>Storms whose surge is worth watching: about one a year with the default climate.</summary>
        public override double YearlyRate => Climate.StormsPerYear;

        static readonly string[] s_Needs = { DisasterFeatures.Coast };
        public override IReadOnlyList<string> Needs => s_Needs;

        public override bool PostsOwnNotices => true;

        /// <summary>The people in deep or fast flood water are drawn from the households (issue #580, <c>FloodPeopleSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>The surge from the climate (the threshold plus an exponential excess), as a severity.</summary>
        public override double DrawSeverity(ref DisasterRandom random)
        {
            SurgeClimate c = Climate;
            return c.SeverityOf(c.SurgeFromDraw(random.NextDouble()));
        }

        public override long LeadTimeMs(double severity) => (long)(SurgeForecast.FirstSeenHours * DisasterTime.Hour);

        public override long ImpactMs(double severity) => (long)(CoastalSurge.HoursOf(severity) * DisasterTime.Hour);

        public override long AftermathMs(double severity) => 2 * DisasterTime.Day;

        /// <summary>A surge raises a long stretch of coast: 3 to 8 km round its place.</summary>
        public override float RadiusM(double severity) => (float)(3_000 + 5_000 * Clamp01(severity));

        /// <summary>The flood water's depth at a point while it strikes (0 to 1 at <see cref="FullIntensityDepthM"/>), within its reach.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact || World == null) return 0f;
            float r = d.RadiusM + StationRadiusM;
            float dx = x - d.Place.X, dz = z - d.Place.Z;
            if (dx * dx + dz * dz > r * r) return 0f;
            float depth = World.FloodDepthM(x, z);
            return depth > 0f ? Math.Min(1f, depth / FullIntensityDepthM) : 0f;
        }

        /// <summary>The coastal flood's own state, or null.</summary>
        public static CoastalSurge SurgeOf(Disaster d) => d?.Data as CoastalSurge;

        // ------------------------------------------------------------------ its life

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            // Set off by a storm already raging (#348): the surge comes with it, hours away rather than days.
            if (d.Origin == DisasterOrigin.Chained)
            {
                long sooner = d.ImpactMs - (ctx.NowMs + ChainedLeadMs);
                if (sooner > 0)
                {
                    d.ImpactMs -= sooner;
                    d.AftermathMs -= sooner;
                    d.OverMs -= sooner;
                }
            }

            var s = CoastalSurge.Of(Climate.SurgeOf(d.Severity), d.ImpactMs, CoastalSurge.HoursOf(d.Severity));
            s.Stations.AddRange(CoastStations.Pick(ctx.Site?.SpotsOf(DisasterFeatures.Coast), d.Place.X, d.Place.Z, d.RadiusM, StationSpacingM, MaxStations));
            if (s.Stations.Count == 0) s.Stations.Add((d.Place.X, d.Place.Z));
            d.Data = s;
            Forecast(d, ctx.Scheduler, ctx.NowMs);
        }

        /// <summary>
        /// Issues the forecasts due (each a draw of its own, the same on every
        /// machine), warns the city and closes the gates when the coast will
        /// flood, and charges the evacuees' shelter. The session calls it each
        /// step while the disaster is coming (the scheduler steps kinds only
        /// once they strike).
        /// </summary>
        public void Forecast(Disaster d, DisasterScheduler scheduler, long nowMs)
        {
            CoastalSurge s = SurgeOf(d);
            if (s == null) return;
            ICoastalFloodWorld world = World;
            if (!double.IsNaN(s.NextLeadHours) && nowMs >= s.ArriveMs - (long)(s.NextLeadHours * DisasterTime.Hour))
            {
                if (world != null)
                {
                    world.Thresholds(d, s, out float floodFrom, out float crest);
                    s.FloodFromM = floodFrom;
                    s.DefenceCrestM = crest;
                }

                DisasterRandom random = DisasterRandom.For(scheduler?.Seed ?? 0, DisasterScheduler.StreamId ^ 0x00345000u, s.Forecasts, (ulong)d.Id);
                Func<long, float> tide = null;
                if (world != null) tide = world.TideAtM;
                if (s.UpdateForecast(nowMs, tide, ref random)) world?.Notice(d, s, CoastalFloodNotice.Forecast, nowMs);
            }

            if (s.Level >= SurgeWarning.Warning)
            {
                if (!d.Warned) scheduler?.Warn(d, nowMs);
                if (!s.GatesClosed)
                {
                    s.GatesClosed = true;
                    world?.CloseGates(d, s);
                }
            }

            PayShelter(d, s, nowMs);
        }

        /// <summary>Steps every coastal flood still coming (from the session, each step).</summary>
        public static void StepComing(DisasterScheduler scheduler, long nowMs)
        {
            if (scheduler == null) return;
            foreach (Disaster d in scheduler.Active)
            {
                if (d.Phase == DisasterPhase.Warning && d.Kind is CoastalFloodKind kind) kind.Forecast(d, scheduler, nowMs);
            }
        }

        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            CoastalSurge s = SurgeOf(d);
            if (s == null) return;
            Forecast(d, ctx.Scheduler, ctx.NowMs);
            s.ArriveMs = ctx.NowMs;   // the impact's time (sooner when ended early by hand)
            ICoastalFloodWorld world = World;
            if (world == null) return;
            s.HighWaterId = world.RaiseSea(d, s, ctx.NowMs);
            world.Notice(d, s, CoastalFloodNotice.Arrives, ctx.NowMs);
        }

        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            CoastalSurge s = SurgeOf(d);
            if (s == null || World == null) return;
            if (d.Phase == DisasterPhase.Impact)
            {
                float sea = World.SeaNowM(s, ctx.NowMs);
                if (!float.IsNaN(sea) && (float.IsNaN(s.PeakSeenM) || sea > s.PeakSeenM)) s.PeakSeenM = sea;
            }

            PayShelter(d, s, ctx.NowMs);
        }

        public override void OnAftermath(Disaster d, DisasterContext ctx)
        {
            CoastalSurge s = SurgeOf(d);
            if (s == null) return;
            PayShelter(d, s, ctx.NowMs);
            ICoastalFloodWorld world = World;
            if (world == null) return;
            world.OpenGates(s);
            DisasterToll toll = world.Losses(d, s);
            toll.Evacuated = s.Evacuated ? s.EvacuatedPeople : 0;
            toll.CostCents += s.ShelterCents;
            ctx.Scheduler?.Report(d, toll, ctx.NowMs);
            world.Notice(d, s, CoastalFloodNotice.Receded, ctx.NowMs);
        }

        public override void OnOver(Disaster d, DisasterContext ctx)
        {
            CoastalSurge s = SurgeOf(d);
            if (s != null && s.ClosedGates.Count > 0) World?.OpenGates(s);
        }

        // ------------------------------------------------------------------ the response

        /// <summary>
        /// Orders the low coast to leave before the water comes (or while it
        /// stands): the households below the forecast peak go to shelters until
        /// the water has gone, paid by the city. False when it is over or
        /// already ordered.
        /// </summary>
        public static bool Evacuate(Disaster d, long nowMs)
        {
            CoastalSurge s = SurgeOf(d);
            if (s == null || !d.Active || d.Phase == DisasterPhase.Aftermath || s.Evacuated) return false;
            s.Evacuated = true;
            s.EvacuatedAtMs = nowMs;
            s.ShelteredToMs = nowMs;
            World?.CountEvacuees(d, s);
            World?.Notice(d, s, CoastalFloodNotice.Evacuated, nowMs);
            return true;
        }

        static void PayShelter(Disaster d, CoastalSurge s, long nowMs)
        {
            long cents = s.TakeShelterDue(nowMs, d.AftermathMs);
            if (cents > 0) World?.PayShelter(cents);
        }

        /// <summary>The share of buildings' flood damage saved now by the warnings of the coastal floods striking, thousandths (the best of them).</summary>
        public static int SavedPermille(IEnumerable<Disaster> active)
        {
            int best = 0;
            if (active == null) return 0;
            foreach (Disaster d in active)
            {
                if (d.Phase != DisasterPhase.Impact || !(d.Kind is CoastalFloodKind)) continue;
                CoastalSurge s = SurgeOf(d);
                if (s != null) best = Math.Max(best, s.SavedPermille);
            }

            return best;
        }

        // ------------------------------------------------------------------ saving

        public override void WriteData(Disaster d, BinaryWriter w) => SurgeOf(d)?.Write(w);

        public override void ReadData(Disaster d, BinaryReader r, int length) => d.Data = length > 0 ? CoastalSurge.Read(r) : null;
    }
}
