using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>One strike of an earthquake disaster (the main shock or an aftershock), as the damage hook sees it.</summary>
    public sealed class EarthquakeStrike
    {
        public Earthquake Quake;

        /// <summary>The disaster it belongs to (an aftershock's is its main shock's).</summary>
        public Disaster Disaster;

        /// <summary>The city's early warning reached people before the strong shaking.</summary>
        public bool Warned;

        /// <summary>Seconds between the alert and the strong shaking at the city's centre (0 without warning or in the blind zone).</summary>
        public double WarningSeconds;

        public long NowMs;
    }

    /// <summary>
    /// What one earthquake disaster holds (<see cref="Disaster.Data"/>): the
    /// main shock, whether the city was warned, its aftershocks to come and
    /// the losses so far.
    /// </summary>
    public sealed class EarthquakeData
    {
        /// <summary>The layout of <see cref="EarthquakeKind.WriteData"/>.</summary>
        public const byte Version = 1;

        public Earthquake Quake;
        public bool Warned;
        public double WarningSeconds;

        /// <summary>Aftershocks to come: calendar ms, magnitude, epicentre; earliest first.</summary>
        public readonly List<(long timeMs, double magnitude, double x, double z)> Aftershocks = new List<(long, double, double, double)>();

        /// <summary>How many of <see cref="Aftershocks"/> have struck.</summary>
        public int AftershocksDone;

        /// <summary>The main shock's and every aftershock's losses together.</summary>
        public EarthquakeLosses Losses = new EarthquakeLosses();

        /// <summary>The ground of the places asked about, by 64 m cell (not saved: read again from the geology).</summary>
        internal readonly Dictionary<long, SiteResponse> Sites = new Dictionary<long, SiteResponse>();
    }

    /// <summary>
    /// The earthquake (issue #346, docs/design/DISASTERS.md "Earthquake"). It
    /// happens by itself at the region's rate (<see cref="SeismicHazard"/>,
    /// from the ruleset's <c>earthquakes</c> table): magnitude 5 or more
    /// anywhere within <see cref="EarthquakeRules.RegionKm"/> of the map, its
    /// magnitude from the Gutenberg-Richter law. Severity 0 to 1 is magnitude
    /// 4 to the region's largest (at least 7). It strikes for a minute, with
    /// no warning but the city's own early-warning sensors (seconds, enough
    /// to shut the gas off: half the fires); its aftershocks follow for 30
    /// days (Reasenberg and Jones). Each strike raises
    /// <see cref="Earthquakes.Happened"/> (landslides, tsunamis) and calls
    /// <see cref="Shake"/>, which the simulation sets to damage the city;
    /// the losses go to the disaster's toll.
    /// </summary>
    public sealed class EarthquakeKind : DisasterKind
    {
        public override string Id => DisasterIds.Earthquake;

        public override string Name => Translations.Mark("Earthquake");

        public override DisasterHazard Hazards => DisasterHazard.Shaking;

        public override double YearlyRate => SeismicHazard.YearlyRate(EarthquakeRules.InForce);

        public override long ImpactMs(double severity) => DisasterTime.Minute;

        /// <summary>The aftershocks' time: the aftermath lasts as long as they are followed.</summary>
        public override long AftermathMs(double severity) => (long)(SeismicHazard.AftershockDays * DisasterTime.Day);

        public override bool PostsOwnNotices => true;

        /// <summary>The people in the buildings it damages, from the households (issue #580, <c>EarthquakeSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        public override float RadiusM(double severity)
        {
            EarthquakeRules rules = EarthquakeRules.InForce;
            var q = new Earthquake { Magnitude = SeismicHazard.MagnitudeOf(rules, severity), DepthKm = rules.DepthKm };
            return (float)Math.Max(1_000, Math.Min(400_000, q.ReachKm(DamagingPgaG) * 1000));
        }

        /// <summary>Shaking weaker than this does no damage (about intensity V).</summary>
        public const double DamagingPgaG = 0.05;

        public override double DrawSeverity(ref DisasterRandom random)
        {
            EarthquakeRules rules = EarthquakeRules.InForce;
            return SeismicHazard.SeverityOf(rules, SeismicHazard.DrawMagnitude(rules, random.NextDouble()));
        }

        /// <summary>An epicentre anywhere within the region around the map's centre (uniform over the area).</summary>
        public override bool TryPlace(DisasterSite site, double severity, ref DisasterRandom random, out DisasterPlace place)
        {
            place = default;
            if (site == null) return false;
            double cx = (site.MinX + site.MaxX) / 2.0, cz = (site.MinZ + site.MaxZ) / 2.0;
            double r = EarthquakeRules.InForce.RegionKm * 1000 * Math.Sqrt(random.NextDouble());
            double a = random.NextDouble() * 2 * Math.PI;
            place = new DisasterPlace((float)(cx + r * Math.Cos(a)), (float)(cz + r * Math.Sin(a)), RadiusM(severity));
            return true;
        }

        /// <summary>How hard it shakes a place while it strikes: intensity V is 0, X and above 1.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact || !(d.Data is EarthquakeData data) || data.Quake == null) return 0f;
            double mmi = data.Quake.At(x, z).Mmi;
            return (float)Clamp01((mmi - 5) / 5);
        }

        // ------------------------------------------------------------------ hooks the simulation sets

        /// <summary>
        /// Damages the city for one strike and returns what it did (null:
        /// nothing). Set by the simulation (<c>Simulation.Disasters.EarthquakeSystem</c>);
        /// null in plain .NET, where quakes do no damage.
        /// </summary>
        public static Func<EarthquakeStrike, EarthquakeLosses> Shake;

        /// <summary>Whether the city has a working earthquake early-warning sensor in range of an epicentre (the warnings, #357). Null: none.</summary>
        public static Func<float, float, bool> HasEarlyWarning;

        /// <summary>Reports errors of handlers (<see cref="Earthquakes.Happened"/>) and the hook.</summary>
        public static Action<Exception> OnError;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Shake = null;
            HasEarlyWarning = null;
            OnError = null;
        }

        // ------------------------------------------------------------------ the disaster's life

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            EarthquakeRules rules = EarthquakeRules.InForce;
            DisasterRandom random = ctx.Random(d, 0x5E15u);
            double magnitude = SeismicHazard.MagnitudeOf(rules, d.Severity);
            double depth = Math.Round(rules.DepthKm * (0.5 + random.NextDouble()), 1);
            double strike = Math.Round(random.NextDouble() * 180);
            var data = new EarthquakeData
            {
                Quake = new Earthquake { Id = d.Id, X = d.Place.X, Z = d.Place.Z, DepthKm = depth, Magnitude = magnitude, StrikeDeg = strike, TimeMs = d.ImpactMs },
            };
            data.Quake.Site = (x, z) => SiteAt(data, x, z);

            // Its aftershocks: when and how strong, along the rupture (and a little to either side).
            double half = GroundMotion.RuptureLengthKm(magnitude) * 500, a = strike * Math.PI / 180;
            double ux = Math.Sin(a), uz = Math.Cos(a);
            foreach ((double days, double m) in SeismicHazard.Aftershocks(magnitude, ref random))
            {
                double along = (random.NextDouble() * 2 - 1) * half, across = (random.NextDouble() * 2 - 1) * Math.Max(1_000, half / 5);
                data.Aftershocks.Add((d.ImpactMs + (long)Math.Round(days * DisasterTime.Day), m,
                    Math.Round(d.Place.X + along * ux + across * uz), Math.Round(d.Place.Z + along * uz - across * ux)));
            }

            d.Data = data;
        }

        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            if (!(d.Data is EarthquakeData data)) OnScheduled(d, ctx);
            data = (EarthquakeData)d.Data;
            data.Quake.TimeMs = ctx.NowMs;

            // Early warning: a sensor near the epicentre raises the alert, seconds before the S waves reach the city's centre.
            DisasterSite site = ctx.Site;
            if (site != null && HasEarlyWarning != null)
            {
                float cx = (site.MinX + site.MaxX) / 2f, cz = (site.MinZ + site.MaxZ) / 2f;
                double seconds = SeismicHazard.WarningSeconds(data.Quake.HypocentralKm(cx, cz));
                float ex = (float)data.Quake.X, ez = (float)data.Quake.Z;
                if (seconds >= 1 && Guard(() => HasEarlyWarning(ex, ez)))
                {
                    data.Warned = true;
                    data.WarningSeconds = Math.Floor(seconds);
                }
            }

            Strike(d, data, data.Quake, ctx);
        }

        /// <summary>The aftershocks whose time has come.</summary>
        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            if (!(d.Data is EarthquakeData data)) return;
            while (data.AftershocksDone < data.Aftershocks.Count && data.Aftershocks[data.AftershocksDone].timeMs <= ctx.NowMs)
            {
                (long time, double m, double x, double z) = data.Aftershocks[data.AftershocksDone];
                data.AftershocksDone++;
                var quake = new Earthquake
                {
                    Id = d.Id * 100L + data.AftershocksDone, MainShockId = d.Id, TimeMs = time, X = x, Z = z,
                    DepthKm = data.Quake.DepthKm, Magnitude = m, StrikeDeg = data.Quake.StrikeDeg,
                };
                quake.Site = (px, pz) => SiteAt(data, px, pz);
                Strike(d, data, quake, ctx);
            }
        }

        void Strike(Disaster d, EarthquakeData data, Earthquake quake, DisasterContext ctx)
        {
            Earthquakes.Raise(quake, OnError);
            EarthquakeLosses losses = null;
            if (Shake != null)
            {
                var strike = new EarthquakeStrike
                {
                    Quake = quake, Disaster = d, NowMs = ctx.NowMs,
                    Warned = data.Warned && !quake.IsAftershock, WarningSeconds = quake.IsAftershock ? 0 : data.WarningSeconds,
                };
                try
                {
                    losses = Shake(strike);
                }
                catch (Exception e)
                {
                    OnError?.Invoke(e);
                }
            }

            if (losses == null) return;
            Add(data.Losses, losses);
            ctx.Scheduler?.Report(d, losses.Toll.IsZero ? Toll(losses) : losses.Toll, ctx.NowMs);
            Earthquakes.RaiseDamaged(quake, losses, OnError);
        }

        /// <summary>What a strike's losses add to the disaster's toll when the damage model gave none (<see cref="EarthquakeLosses.Toll"/>): counts only.</summary>
        public static DisasterToll Toll(EarthquakeLosses l) => new DisasterToll
        {
            Damaged = l.Buildings[1] + l.Buildings[2] + l.Bridges[1] + l.Bridges[2] + l.Bridges[3],
            Destroyed = l.Buildings[(int)QuakeDamage.Extensive] + l.Buildings[(int)QuakeDamage.Complete] + l.Bridges[(int)QuakeDamage.Complete],
        };

        static void Add(EarthquakeLosses to, EarthquakeLosses l)
        {
            for (int i = 0; i < 5; i++)
            {
                to.Buildings[i] += l.Buildings[i];
                to.Bridges[i] += l.Bridges[i];
            }

            to.HomesLost += l.HomesLost;
            to.Fires += l.Fires;
            to.RoadsDamaged += l.RoadsDamaged;
            to.DamsBroken += l.DamsBroken;
            to.Liquefied += l.Liquefied;
            to.LinesDamaged += l.LinesDamaged;
            to.ServicesDamaged += l.ServicesDamaged;
            to.PeakPgaG = Math.Max(to.PeakPgaG, l.PeakPgaG);
        }

        static bool Guard(Func<bool> f)
        {
            try
            {
                return f();
            }
            catch (Exception e)
            {
                OnError?.Invoke(e);
                return false;
            }
        }

        /// <summary>The ground at a place, from the open map's geology (reference rock without one), read once per 64 m cell.</summary>
        static SiteResponse SiteAt(EarthquakeData data, double x, double z)
        {
            GeologyModel model = MapGeology.Current;
            if (model == null) return SiteResponse.Rock;
            long cx = (long)Math.Floor(x / 64.0), cz = (long)Math.Floor(z / 64.0);
            long key = (cx << 32) ^ (cz & 0xFFFFFFFFL);
            if (data.Sites.TryGetValue(key, out SiteResponse s)) return s;
            s = SeismicSite.Of(model.ColumnAt((float)(cx * 64 + 32), (float)(cz * 64 + 32)));
            data.Sites[key] = s;
            return s;
        }

        // ------------------------------------------------------------------ saving

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            if (!(d.Data is EarthquakeData data) || data.Quake == null) return;
            w.Write(EarthquakeData.Version);
            data.Quake.Write(w);
            w.Write(data.Warned);
            w.Write(data.WarningSeconds);
            w.Write(data.Aftershocks.Count);
            foreach ((long t, double m, double x, double z) in data.Aftershocks)
            {
                w.Write(t);
                w.Write(m);
                w.Write(x);
                w.Write(z);
            }

            w.Write(data.AftershocksDone);
            data.Losses.Write(w);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (length <= 0) return;
            byte version = r.ReadByte();
            if (version < 1 || version > EarthquakeData.Version) return;   // a newer game's: starts afresh
            var data = new EarthquakeData { Quake = Earthquake.Read(r), Warned = r.ReadBoolean(), WarningSeconds = r.ReadDouble() };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) data.Aftershocks.Add((r.ReadInt64(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble()));
            data.AftershocksDone = r.ReadInt32();
            data.Losses = EarthquakeLosses.Read(r);
            data.Quake.Site = (x, z) => SiteAt(data, x, z);
            d.Data = data;
        }
    }
}
