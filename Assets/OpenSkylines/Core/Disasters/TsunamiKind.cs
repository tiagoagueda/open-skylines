using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a tsunami tells the player (issue #352); the game in progress posts it (<see cref="TsunamiReadout"/> words it).</summary>
    public enum TsunamiNotice : byte
    {
        /// <summary>It was set off: the waves are on their way.</summary>
        Coming = 0,

        /// <summary>The first wave reached the coast.</summary>
        FirstWave = 1,

        /// <summary>The last wave has gone back: the toll.</summary>
        Over = 2,
    }

    /// <summary>
    /// The game a tsunami happens in (issue #352): the map's sea and tide,
    /// its play-time water, the city's warnings and its people. The
    /// simulation's <c>TsunamiSession</c> is the game's; tests give their own.
    /// Heights are metres above the map's datum (the mean sea level is <see cref="SeaLevel"/>).
    /// </summary>
    public interface ITsunamiWorld
    {
        /// <summary>The play-time water the waves stand in (its grid is the terrain's level-0 samples).</summary>
        PlayWater Water { get; }

        /// <summary>Whether sample (i, j) is the map's own sea (not a lake or river).</summary>
        bool IsSea(int i, int j);

        /// <summary>The mean sea level, and the highest the tide rises above it, metres.</summary>
        float SeaLevel { get; }
        float TideRiseM { get; }

        /// <summary>The tide at a calendar time, metres above the mean sea level.</summary>
        float TideAtM(long calendarMs);

        /// <summary>Tells the city's warnings (#357) the coast the waves will reach and when, from <paramref name="t"/>'s stations.</summary>
        void Announce(Disaster d, Tsunami t, long nowMs);

        /// <summary>What the warning did at a place on the coast: the share reached (basis points), the lead before the water came, a siren heard.</summary>
        WarningReach ReachAt(float x, float z);

        /// <summary>
        /// The people living where flood body <paramref name="bodyId"/> covers
        /// the ground at <paramref name="level"/>, home by home, with the
        /// water's depth over the ground there, metres. Fills <paramref name="into"/>.
        /// </summary>
        void PeopleUnder(int bodyId, float level, List<(int people, float depthM)> into);

        /// <summary>
        /// What the water breaks where station <paramref name="s"/>'s body
        /// stands at <paramref name="level"/>: each building, road and line
        /// under it struck by <see cref="TsunamiResponse.ForcePermille"/> of its
        /// depth there (the damage model, #360). The toll of it.
        /// </summary>
        DisasterToll Damage(Disaster d, TsunamiStation s, float level);

        /// <summary>Flood water over the ground at a point now, metres (0 where dry).</summary>
        float FloodDepthM(float x, float z);

        /// <summary>Tells the player.</summary>
        void Notice(Disaster d, Tsunami t, TsunamiNotice what, long nowMs);
    }

    /// <summary>
    /// A tsunami world whose people are real households (issue #580): the
    /// game's <c>TsunamiSession</c>. Where it is, the people where station
    /// <paramref name="s"/>'s largest wave stands are taken from the
    /// population: each by their own draw, out of the way with the station's
    /// <see cref="TsunamiStation.EvacuatedShare"/>, else dead or hurt by the
    /// depth at their home (<see cref="TsunamiResponse.FatalShare"/>,
    /// <see cref="TsunamiResponse.InjuredShare"/>); the dead leave their
    /// households. Without it (tests) the toll is the expected counts of
    /// <see cref="TsunamiResponse.Toll"/>.
    /// </summary>
    public interface ITsunamiCasualties
    {
        DisasterToll TakeCasualties(Disaster d, TsunamiStation s, float level, long nowMs);
    }

    /// <summary>
    /// A tsunami (issue #352, the <c>tsunami</c> disaster): a train of waves
    /// from the sea floods the coast (<see cref="Tsunami"/>,
    /// <see cref="TsunamiPlanner"/>). By itself it comes from a great
    /// earthquake far offshore (as Lisbon's in 1755, some 200 km out): about
    /// once a century a tsunami reaches an exposed Atlantic coast, mostly
    /// small, a great one every few hundred years. An earthquake under the sea
    /// on or near the map (#346) sets one off as a chained disaster
    /// (<see cref="FromEarthquake"/>). Its warning phase is the waves'
    /// travel: it strikes when the first wave reaches the coast and lasts
    /// until the last has gone back. The city's warnings (#357) are told the
    /// coast it reaches and when (a tide gauge gives about 20 minutes);
    /// sirens, alerts and the felt earthquake get people out of the way, and
    /// those left are counted dead or hurt by the water's depth at their
    /// homes (<see cref="TsunamiResponse"/>). Flood walls, levees and quays
    /// hold the water below their crests, and flood damage reads it as any flood.
    /// </summary>
    public sealed class TsunamiKind : DisasterKind
    {
        /// <summary>Flood water this deep at a point is the worst (intensity 1), metres.</summary>
        public const float FullIntensityDepthM = 3f;

        /// <summary>A tsunami by itself comes from an earthquake this far offshore, km: the least and the most.</summary>
        public const double MinSourceKm = 120, MaxSourceKm = 400;

        /// <summary>The game's world (the session sets it); null: a tsunami is only counted, nothing floods.</summary>
        public static ITsunamiWorld World { get; set; }

        public override string Id => DisasterIds.Tsunami;
        public override string Name => Translations.Mark("Tsunami");
        public override DisasterHazard Hazards => DisasterHazard.Water;

        /// <summary>Tsunamis reaching a coast exposed to the open ocean a year, from offshore earthquakes (most are small).</summary>
        public override double YearlyRate => 1d / 100;

        static readonly string[] s_Needs = { DisasterFeatures.Coast };
        public override IReadOnlyList<string> Needs => s_Needs;

        public override bool PostsOwnNotices => true;

        /// <summary>The people where the water comes, from the households when the world can (<see cref="ITsunamiCasualties"/>, issue #580).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>The earthquake's moment magnitude for a severity: 6.8 at 0, 9.2 at 1.</summary>
        public static double MagnitudeOf(double severity) => 6.8 + 2.4 * Clamp01(severity);

        public static double SeverityOf(double magnitude) => Clamp01((magnitude - 6.8) / 2.4);

        /// <summary>Until it is planned on the map: the waves' travel from a source a typical distance away.</summary>
        public override long LeadTimeMs(double severity) => (long)(TsunamiPlanner.TravelS(250_000) * 1000);

        /// <summary>Until it is planned on the map: three waves of the magnitude's period.</summary>
        public override long ImpactMs(double severity) => (long)(TsunamiPlanner.PeriodFor(MagnitudeOf(severity)) * 3.5 * 1000) + DisasterTime.Hour;

        public override long AftermathMs(double severity) => 3 * DisasterTime.Day;

        public override float RadiusM(double severity) => (float)(2_000 + 6_000 * Clamp01(severity));

        /// <summary>The flood water's depth at a point while it strikes (0 to 1 at <see cref="FullIntensityDepthM"/>), near its stations.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact || World == null || !(d.Data is Tsunami t)) return 0f;
            PlayWater water = World.Water;
            bool near = false;
            foreach (TsunamiStation s in t.Stations)
            {
                if (s.BodyId <= 0) continue;
                float r = s.Radius * (water?.CellSize ?? 8f);
                float dx = x - s.X, dz = z - s.Z;
                if (dx * dx + dz * dz <= r * r)
                {
                    near = true;
                    break;
                }
            }

            if (!near) return 0f;
            return Math.Min(1f, Math.Max(0f, World.FloodDepthM(x, z) / FullIntensityDepthM));
        }

        // ------------------------------------------------------------------ chained from an earthquake

        [ThreadStatic] static Earthquake s_Quake;

        /// <summary>
        /// An earthquake struck (<see cref="Earthquakes.Happened"/>): one under
        /// the sea, strong and shallow enough (<see cref="TsunamiPlanner.Generates"/>),
        /// sets off a tsunami from its epicentre, chained to its disaster
        /// (<paramref name="cause"/>, may be null). The tsunami, or null.
        /// </summary>
        public static Disaster FromEarthquake(DisasterScheduler scheduler, Earthquake quake, Disaster cause, long nowMs)
        {
            if (scheduler == null || quake == null || World?.Water == null) return null;
            if (!TsunamiPlanner.Generates(quake.Magnitude, quake.DepthKm, AtSea(World, (float)quake.X, (float)quake.Z))) return null;
            s_Quake = quake;
            try
            {
                var place = new DisasterPlace((float)quake.X, (float)quake.Z);
                return cause != null
                    ? scheduler.StartChained(cause, DisasterIds.Tsunami, SeverityOf(quake.Magnitude), place, nowMs)
                    : scheduler.Start(DisasterIds.Tsunami, SeverityOf(quake.Magnitude), place, DisasterOrigin.Chained, nowMs, out _);
            }
            finally
            {
                s_Quake = null;
            }
        }

        /// <summary>Whether a point is at sea: the map's sea there, or, beyond the map, the sea at the nearest edge.</summary>
        public static bool AtSea(ITsunamiWorld world, float x, float z)
        {
            PlayWater w = world?.Water;
            if (w == null) return false;
            return world.IsSea(w.CellX(x), w.CellZ(z));
        }

        // ------------------------------------------------------------------ the disaster's life

        /// <summary>
        /// Plans the waves on the map: from the earthquake that set it off, or
        /// from its place (at sea or beyond the map: the source is there; on
        /// land: an earthquake far offshore, out to sea from it). Then its
        /// times are the waves': it strikes when the first reaches the coast.
        /// </summary>
        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            ITsunamiWorld world = World;
            PlayWater water = world?.Water;
            var req = new TsunamiRequest { Cause = TsunamiCause.Earthquake, StartMs = ctx.NowMs, Magnitude = (float)MagnitudeOf(d.Severity) };
            Earthquake quake = s_Quake;
            if (quake != null)
            {
                req.Magnitude = (float)quake.Magnitude;
                req.SourceX = (float)quake.X;
                req.SourceZ = (float)quake.Z;
            }
            else
            {
                req.SourceX = d.Place.X;
                req.SourceZ = d.Place.Z;
            }

            if (water == null)
            {
                d.Data = new Tsunami { Cause = req.Cause, StartMs = req.StartMs, Magnitude = req.Magnitude, SourceX = req.SourceX, SourceZ = req.SourceZ };
                return;
            }

            bool onMap = ctx.Site == null || ctx.Site.Contains(req.SourceX, req.SourceZ);
            if (quake == null && onMap && !world.IsSea(water.CellX(req.SourceX), water.CellZ(req.SourceZ)))
            {
                // On land (a spot of the coast, a click inland): the earthquake is far out at sea.
                List<TsunamiPlanner.CoastCell> coast = TsunamiPlanner.FindCoast(water.SamplesX, water.SamplesZ, world.IsSea);
                (float sx, float sz) = TsunamiPlanner.SeawardOf(coast);
                if (sx == 0f && sz == 0f) sx = 1f;
                DisasterRandom random = ctx.Random(d, 0x7353);
                double km = MinSourceKm + (MaxSourceKm - MinSourceKm) * random.NextDouble();
                req.SourceX += (float)(sx * km * 1000);
                req.SourceZ += (float)(sz * km * 1000);
            }

            Tsunami t = TsunamiPlanner.Plan(req, water.SamplesX, water.SamplesZ, water.OriginX, water.OriginZ, water.CellSize, world.IsSea,
                world.SeaLevel, world.TideRiseM);
            d.Data = t;
            if (t.Stations.Count == 0) return;

            // Its times are the waves': the warning phase is their travel to the coast.
            TsunamiStation first = t.First;
            d.Place = new DisasterPlace(first.X, first.Z, d.Place.RadiusM, d.Place.TargetId);
            d.ImpactMs = t.StartMs + (long)Math.Ceiling(t.FirstArrivalS * 1000);
            d.AftermathMs = Math.Max(d.ImpactMs, t.StartMs + (long)Math.Ceiling(t.EndS * 1000));
            d.OverMs = d.AftermathMs + AftermathMs(d.Severity);
            world.Announce(d, t, ctx.NowMs);
            world.Notice(d, t, TsunamiNotice.Coming, ctx.NowMs);
        }

        public override void OnImpact(Disaster d, DisasterContext ctx) => Step(d, ctx);

        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            if (d.Phase == DisasterPhase.Impact) Step(d, ctx);
        }

        public override void OnAftermath(Disaster d, DisasterContext ctx)
        {
            if (!(d.Data is Tsunami t)) return;
            Step(d, ctx);
            if (t.HasWater) t.Clear(World?.Water);
            if (t.Stations.Count > 0) World?.Notice(d, t, TsunamiNotice.Over, ctx.NowMs);
        }

        public override void OnOver(Disaster d, DisasterContext ctx)
        {
            if (d.Data is Tsunami t && t.HasWater) t.Clear(World?.Water);
        }

        /// <summary>
        /// Moves the waves on; where the largest wave stands at its top, counts
        /// the people (out of the way, hurt, dead) and damages what the water
        /// breaks, once a station, and reports the toll.
        /// </summary>
        static void Step(Disaster d, DisasterContext ctx)
        {
            ITsunamiWorld world = World;
            if (!(d.Data is Tsunami t) || world?.Water == null) return;
            if (d.Warned && double.IsNaN(t.WarningS)) t.WarningS = (d.WarnedMs - t.StartMs) / 1000d;
            double since = (ctx.NowMs - t.StartMs) / 1000d;

            // A step past the end: count what the water reached before it goes.
            if (since >= t.EndS) CountDue(d, t, world, ctx, double.PositiveInfinity);
            t.Step(ctx.NowMs, world.Water, world.TideAtM(ctx.NowMs));
            foreach (TsunamiEvent e in t.TakeEvents())
            {
                if (e.Kind == TsunamiEventKind.FirstWave) world.Notice(d, t, TsunamiNotice.FirstWave, ctx.NowMs);
            }

            CountDue(d, t, world, ctx, since);
        }

        static void CountDue(Disaster d, Tsunami t, ITsunamiWorld world, DisasterContext ctx, double since)
        {
            DisasterToll toll = default;
            foreach (TsunamiStation s in t.Stations)
            {
                if (s.Counted || s.BodyId <= 0 || since < t.LargestTopS(s)) continue;
                toll.Add(Count(d, t, s, world, ctx.NowMs));
            }

            if (!toll.IsZero) ctx.Scheduler?.Report(d, toll, ctx.NowMs);
        }

        static readonly List<(int people, float depthM)> s_People = new List<(int people, float depthM)>();

        static DisasterToll Count(Disaster d, Tsunami t, TsunamiStation s, ITsunamiWorld world, long nowMs)
        {
            s.Counted = true;
            WarningReach reach = world.ReachAt(s.X, s.Z);
            s.EvacuatedShare = (float)TsunamiResponse.EvacuatedShare(t, s, reach.ShareBp / 10_000d, reach.LeadMs / 1000d, reach.Siren);

            // The largest wave on the tide now.
            float level = t.SeaLevel + world.TideAtM(nowMs) + s.HeightM;
            DisasterToll toll;
            if (world is ITsunamiCasualties people)
            {
                // The households themselves (issue #580), before the water breaks their homes.
                toll = people.TakeCasualties(d, s, level, nowMs);
            }
            else
            {
                s_People.Clear();
                world.PeopleUnder(s.BodyId, level, s_People);
                toll = TsunamiResponse.Toll(s_People, s.EvacuatedShare);
                s_People.Clear();
            }

            toll.Add(world.Damage(d, s, level));
            return toll;
        }

        /// <summary>Whether any tsunami's water stands on the map now (flood damage reads it).</summary>
        public static bool AnyWater(DisasterScheduler scheduler)
        {
            if (scheduler == null) return false;
            foreach (Disaster d in scheduler.Active)
            {
                if (d.Data is Tsunami t && t.HasWater) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ saving

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            if (d.Data is Tsunami t) t.Write(w);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length) => d.Data = length > 0 ? Tsunami.Read(r) : null;
    }

    /// <summary>A tsunami in words (issue #352), for its notices and the console. Translated.</summary>
    public static class TsunamiReadout
    {
        /// <summary>A span of time in minutes, or hours beyond an hour and a half.</summary>
        public static string Minutes(double seconds)
        {
            double min = Math.Max(0, seconds) / 60d;
            if (min < 90) return Translations.N((long)Math.Round(min), "{0} minute", "{0} minutes", Setup.DisplayUnits.Count((long)Math.Round(min)));
            return Translations.T("{0} hours", Setup.DisplayUnits.Number(min / 60d, "0.#"));
        }

        public static string Title(TsunamiNotice what) => what switch
        {
            TsunamiNotice.Coming => Translations.T("Tsunami coming"),
            TsunamiNotice.FirstWave => Translations.T("Tsunami strikes"),
            _ => Translations.T("Tsunami over"),
        };

        public static string Body(Tsunami t, TsunamiNotice what, DisasterToll toll, bool warned)
        {
            if (t == null) return string.Empty;
            switch (what)
            {
                case TsunamiNotice.Coming:
                {
                    string cause = t.Cause == TsunamiCause.Landslide
                        ? Translations.T("A landslide into the sea has set off a tsunami.")
                        : !float.IsNaN(t.Magnitude)
                            ? Translations.T("An earthquake of magnitude {0} under the sea {1} away has set off a tsunami.",
                                Setup.DisplayUnits.Number(t.Magnitude, "0.0"), Setup.DisplayUnits.Length(t.First != null ? Distance(t, t.First) : 0))
                            : Translations.T("A tsunami has been set off.");
                    string body = cause + " " + Translations.T("Waves up to {0} high reach the coast in {1}, the second often the largest.",
                        Setup.DisplayUnits.Height(t.HeightM), Minutes(t.FirstArrivalS));
                    return body + " " + Translations.T("Close the gates in the flood walls and get people to high ground.");
                }
                case TsunamiNotice.FirstWave:
                    return Translations.T("The first wave has reached the coast. More follow for {0}: stay on high ground until the all clear.",
                        Minutes(t.EndS - t.FirstArrivalS));
                default:
                {
                    string body = Translations.T("The last wave has gone back. {0} people died, {1} were hurt and {2} got out of the water's way.",
                        Setup.DisplayUnits.Count(toll.Deaths), Setup.DisplayUnits.Count(toll.Injured), Setup.DisplayUnits.Count(toll.Evacuated));
                    if (!warned) body += " " + Translations.T("No warning came before the water: a tide gauge on the coast gives about 20 minutes, sirens bring it to everyone.");
                    return body;
                }
            }
        }

        static double Distance(Tsunami t, TsunamiStation s)
        {
            double dx = s.X - t.SourceX, dz = s.Z - t.SourceZ;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>One line on a tsunami for the console: its height, stations, timing and the earthquake's feel.</summary>
        public static string Describe(Tsunami t)
        {
            if (t == null) return string.Empty;
            if (t.Stations.Count == 0) return Translations.T("A tsunami that floods nothing here: no open sea, or waves too low.");
            string text = Translations.T("Waves up to {0} at {1} places on the coast, the first {2} after it was set off; {3} waves {4} apart.",
                Setup.DisplayUnits.Height(t.HeightM), Setup.DisplayUnits.Count(t.Stations.Count), Minutes(t.FirstArrivalS),
                Setup.DisplayUnits.Count(t.Waves), Minutes(t.PeriodS));
            if (t.Felt) text += " " + Translations.T("The earthquake was felt on the coast.");
            return text;
        }
    }
}
