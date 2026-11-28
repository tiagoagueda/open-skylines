using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// How big storm surges get on a coast (issue #345): the annual largest
    /// surge (the sea raised by a storm's wind and low pressure, on top of the
    /// tide) follows a Gumbel distribution, the usual extreme-value fit for
    /// tide gauges. Surges counted from <see cref="ThresholdM"/> then come as
    /// a Poisson process whose excesses are exponential with the same scale
    /// (the peaks-over-threshold form of the same law), so
    /// <see cref="StormsPerYear"/> follows from the fit and the largest of a
    /// year's draws is Gumbel again. Rough fits to published gauge statistics:
    /// the Atlantic coast of Iberia and France, the North Sea's German Bight,
    /// an enclosed sea like the Mediterranean.
    /// </summary>
    public struct SurgeClimate
    {
        /// <summary>The Gumbel location (the mode) and scale of the annual largest surge, metres.</summary>
        public float LocationM, ScaleM;

        /// <summary>Surges from this height count as coastal storms (smaller ones pass unnoticed), metres.</summary>
        public float ThresholdM;

        public SurgeClimate(float locationM, float scaleM, float thresholdM)
        {
            LocationM = locationM;
            ScaleM = scaleM;
            ThresholdM = thresholdM;
        }

        /// <summary>The Atlantic coast of Iberia and France: some 0.45 m in a usual year, about a metre once a century (the default for a map with a sea).</summary>
        public static SurgeClimate Atlantic => new SurgeClimate(0.45f, 0.12f, 0.45f);

        /// <summary>A shallow, funnelling sea (the German Bight): metres in a usual winter, 3.5 m once a century.</summary>
        public static SurgeClimate NorthSea => new SurgeClimate(1.9f, 0.35f, 1.9f);

        /// <summary>An enclosed sea with little tide (the Mediterranean): a few tens of centimetres.</summary>
        public static SurgeClimate Enclosed => new SurgeClimate(0.3f, 0.08f, 0.3f);

        /// <summary>No surges (a map without a sea).</summary>
        public static SurgeClimate None => new SurgeClimate(0f, 0f, 0f);

        /// <summary>Whether storms raise this sea at all.</summary>
        public readonly bool Active => ScaleM > 0f;

        /// <summary>Coastal storms (surges over <see cref="ThresholdM"/>) a year: exp((location - threshold) / scale).</summary>
        public readonly double StormsPerYear => Active ? Math.Exp((LocationM - ThresholdM) / ScaleM) : 0d;

        /// <summary>The surge reached on average once in <paramref name="years"/> (the annual largest's quantile), metres.</summary>
        public readonly float ReturnLevelM(double years)
        {
            if (!Active) return 0f;
            if (!(years > 1.0001)) years = 1.0001;
            return (float)(LocationM - ScaleM * Math.Log(-Math.Log(1d - 1d / years)));
        }

        /// <summary>How many years on average between surges this high or higher.</summary>
        public readonly double ReturnYears(float surgeM)
        {
            if (!Active) return double.PositiveInfinity;
            double p = 1d - Math.Exp(-Math.Exp(-(surgeM - LocationM) / ScaleM));
            return p <= 0 ? double.PositiveInfinity : Math.Max(1d, 1d / p);
        }

        /// <summary>The largest surge the game draws: the ten-thousand-year one, metres.</summary>
        public readonly float MaxSurgeM => ReturnLevelM(10_000);

        /// <summary>One coastal storm's surge from a uniform draw in [0, 1): the threshold plus an exponential excess, at most <see cref="MaxSurgeM"/>.</summary>
        public readonly float SurgeFromDraw(double u)
        {
            if (!Active) return 0f;
            double excess = -ScaleM * Math.Log(1d - Math.Min(0.999_999, Math.Max(0d, u)));
            return (float)Math.Min(MaxSurgeM, ThresholdM + excess);
        }

        /// <summary>A disaster's severity (0 to 1) for a surge: its place between the threshold and <see cref="MaxSurgeM"/>.</summary>
        public readonly double SeverityOf(float surgeM)
        {
            float span = MaxSurgeM - ThresholdM;
            return span <= 0 ? 0d : DisasterKind.Clamp01((surgeM - ThresholdM) / span);
        }

        /// <summary>The surge of a severity (the inverse of <see cref="SeverityOf"/>), metres.</summary>
        public readonly float SurgeOf(double severity) => ThresholdM + (float)DisasterKind.Clamp01(severity) * (MaxSurgeM - ThresholdM);

        public readonly void Write(BinaryWriter w)
        {
            w.Write(LocationM);
            w.Write(ScaleM);
            w.Write(ThresholdM);
        }

        public static SurgeClimate Read(BinaryReader r) => new SurgeClimate(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    /// <summary>The warning for a coming coastal flood (issue #345), as national services give them; saved, so values never change.</summary>
    public enum SurgeWarning : byte
    {
        /// <summary>The sea will stay below where the land floods.</summary>
        None = 0,

        /// <summary>Within half a metre of flooding: be ready.</summary>
        Watch = 1,

        /// <summary>The coast floods: close the gates, move what can be moved.</summary>
        Warning = 2,

        /// <summary>A metre or more over the land, or over the flood defences' crests: danger to life, evacuate.</summary>
        Severe = 3,
    }

    /// <summary>
    /// The forecast and warning of a coastal flood (issue #345). Surge models
    /// see a storm some three days out; each forecast is the true surge plus an
    /// error that shrinks as the storm comes (a few centimetres at a few
    /// hours, tens at three days, as in operational surge forecasting). The
    /// warning compares the forecast peak water (the predicted tide plus the
    /// surge) with where the coast floods; warned people move what they can
    /// upstairs, which saves part of the damage by the warning's lead time
    /// (after the "Day curve" of flood warning benefits, Penning-Rowsell and
    /// Green's Multi-Coloured Manual: at most some 12% of a building's damage
    /// with half a day or more, little with under two hours).
    /// </summary>
    public static class SurgeForecast
    {
        /// <summary>How long before the water arrives a storm can be foreseen, hours.</summary>
        public const double FirstSeenHours = 72;

        /// <summary>The leads at which forecasts are issued, hours before the water arrives, longest first.</summary>
        public static readonly double[] LeadsHours = { 72, 48, 24, 12, 6, 3 };

        /// <summary>The warning one level up is given within this much of where the coast floods, metres (<see cref="SurgeWarning.Watch"/>).</summary>
        public const float WatchMarginM = 0.5f;

        /// <summary>Water this far over where the coast floods is severe, metres.</summary>
        public const float SevereDepthM = 1f;

        /// <summary>Evacuating moves people and what they carry: this much more of the damage saved, thousandths.</summary>
        public const int EvacuationSavedPermille = 30;

        // Lead (hours) against share of a building's damage saved by warned people (thousandths).
        static readonly double[,] s_DayCurve = { { 0, 0 }, { 1, 20 }, { 2, 40 }, { 4, 70 }, { 8, 100 }, { 12, 120 } };

        /// <summary>A forecast's typical error at a lead, metres (one standard deviation).</summary>
        public static double ErrorSdM(double leadHours) => 0.05 + 0.004 * Math.Max(0, leadHours);

        /// <summary>The forecast surge at a lead, from the true one and a standard normal draw.</summary>
        public static float Forecast(float surgeM, double leadHours, double normal) =>
            (float)Math.Max(0d, surgeM + ErrorSdM(leadHours) * normal);

        /// <summary>A standard normal draw (Box-Muller) from the stream.</summary>
        public static double Normal(ref DisasterRandom r)
        {
            double u1 = Math.Max(1e-12, r.NextDouble()), u2 = r.NextDouble();
            return Math.Sqrt(-2d * Math.Log(u1)) * Math.Cos(2d * Math.PI * u2);
        }

        /// <summary>
        /// The highest the sea stands while the surge is at its height (from
        /// <paramref name="fromMs"/> to <paramref name="toMs"/>, hourly and at
        /// both ends): the tide then (<paramref name="tideAt"/>, metres above
        /// mean sea level at a calendar time) plus the surge, metres above mean sea level.
        /// </summary>
        public static float PeakLevelM(Func<long, float> tideAt, long fromMs, long toMs, float surgeM)
        {
            if (tideAt == null) return surgeM;
            float best = float.NegativeInfinity;
            if (toMs < fromMs) toMs = fromMs;
            for (long t = fromMs; ; t += DisasterTime.Hour)
            {
                if (t > toMs) t = toMs;
                float tide = tideAt(t);
                if (!float.IsNaN(tide)) best = Math.Max(best, tide);
                if (t >= toMs) break;
            }

            return float.IsNegativeInfinity(best) ? surgeM : best + surgeM;
        }

        /// <summary>
        /// The warning for a forecast peak (metres above mean sea level), where
        /// the coast's land floods (<paramref name="floodFromM"/>, NaN: nowhere
        /// near) and the lowest flood defence crest guarding it (NaN: none).
        /// </summary>
        public static SurgeWarning Level(float peakM, float floodFromM, float defenceCrestM)
        {
            if (float.IsNaN(peakM) || float.IsNaN(floodFromM)) return SurgeWarning.None;
            if (!float.IsNaN(defenceCrestM) && peakM >= defenceCrestM) return SurgeWarning.Severe;
            float from = float.IsNaN(defenceCrestM) ? floodFromM : Math.Max(floodFromM, defenceCrestM);
            if (peakM >= from + SevereDepthM) return SurgeWarning.Severe;
            if (peakM >= from) return SurgeWarning.Warning;
            return peakM >= from - WatchMarginM ? SurgeWarning.Watch : SurgeWarning.None;
        }

        /// <summary>The share of a building's flood damage saved by a warning given this long before the water came, thousandths (more with an evacuation).</summary>
        public static int SavedPermille(double leadHours, bool evacuated)
        {
            if (!(leadHours > 0)) return 0;
            int last = s_DayCurve.GetLength(0) - 1;
            double saved;
            if (leadHours >= s_DayCurve[last, 0])
            {
                saved = s_DayCurve[last, 1];
            }
            else
            {
                int i = 1;
                while (s_DayCurve[i, 0] < leadHours) i++;
                double h0 = s_DayCurve[i - 1, 0], h1 = s_DayCurve[i, 0], p0 = s_DayCurve[i - 1, 1], p1 = s_DayCurve[i, 1];
                saved = p0 + (p1 - p0) * (leadHours - h0) / (h1 - h0);
            }

            return (int)Math.Round(saved) + (evacuated ? EvacuationSavedPermille : 0);
        }
    }

    /// <summary>
    /// One coastal flood's own state (issue #345, the <c>flood.coastal</c>
    /// disaster's data): the storm's true surge and timing, the forecasts
    /// and warning issued so far, the high water it raised, and the response
    /// (gates the city closed, the evacuation and what it cost).
    /// </summary>
    public sealed class CoastalSurge
    {
        const byte Format = 1;

        /// <summary>The storm's surge at its height, metres (the forecasts only approach it).</summary>
        public float SurgeM;

        /// <summary>When the water starts to rise, and its rise, height and fall, calendar ms and seconds.</summary>
        public long ArriveMs;
        public double RiseS, HoldS, RecedeS;

        /// <summary>The latest forecast surge, and the peak water it gives (metres above mean sea level, the tide included).</summary>
        public float ForecastM = float.NaN, ForecastPeakM = float.NaN;

        /// <summary>The warning in force.</summary>
        public SurgeWarning Level;

        /// <summary>Forecasts issued (<see cref="SurgeForecast.LeadsHours"/> passed).</summary>
        public int Forecasts;

        /// <summary>When the coast was first warned (<see cref="SurgeWarning.Warning"/> or worse), or -1.</summary>
        public long WarnedAtMs = -1;

        /// <summary>Where the coast floods from, and the lowest defence crest guarding it, metres above mean sea level (NaN: none), as last worked out.</summary>
        public float FloodFromM = float.NaN, DefenceCrestM = float.NaN;

        /// <summary>The high water (<c>Waterworks</c>) it raised: 0 before, -1 once gone.</summary>
        public int HighWaterId;

        /// <summary>The stations along the coast the surge raises the sea at.</summary>
        public readonly List<(float x, float z)> Stations = new List<(float x, float z)>();

        /// <summary>Gates (wall id, gate index) the city closed for it, opened again after.</summary>
        public readonly List<(int wall, int gate)> ClosedGates = new List<(int wall, int gate)>();

        /// <summary>Whether the gates were closed for it already (once: a gate the player opens again stays open).</summary>
        public bool GatesClosed;

        /// <summary>Whether the low coast was ordered to leave, and when.</summary>
        public bool Evacuated;
        public long EvacuatedAtMs = -1;

        /// <summary>Households and people who left, and the shelter they were given so far (paid up to <see cref="ShelteredToMs"/>), cents.</summary>
        public int EvacuatedHouseholds, EvacuatedPeople;
        public long ShelterCents, ShelteredToMs;

        /// <summary>The highest the sea stood while it struck, metres above mean sea level (NaN before).</summary>
        public float PeakSeenM = float.NaN;

        /// <summary>The seconds of the high water, in all.</summary>
        public double DurationS => RiseS + HoldS + RecedeS;

        /// <summary>When it is at its height (rise done) and when it has gone, calendar ms.</summary>
        public long PeakFromMs => ArriveMs + (long)(RiseS * 1000);
        public long PeakToMs => PeakFromMs + (long)(HoldS * 1000);
        public long GoneMs => ArriveMs + (long)(DurationS * 1000);

        /// <summary>
        /// A storm of this surge lasting <paramref name="hours"/>: a third
        /// rising, a fifth at its height, the rest going down (surge curves
        /// of Atlantic storms last half a day to two).
        /// </summary>
        public static CoastalSurge Of(float surgeM, long arriveMs, double hours)
        {
            double s = Math.Max(1d, hours) * 3600d;
            return new CoastalSurge { SurgeM = Math.Max(0f, surgeM), ArriveMs = arriveMs, RiseS = s * 0.35, HoldS = s * 0.2, RecedeS = s * 0.45 };
        }

        /// <summary>How long a surge of this severity lasts, hours: half a day to a day and a half.</summary>
        public static double HoursOf(double severity) => 12d + 24d * DisasterKind.Clamp01(severity);

        /// <summary>The lead of the next forecast due, hours before arrival, or NaN when all are issued.</summary>
        public double NextLeadHours => Forecasts < SurgeForecast.LeadsHours.Length ? SurgeForecast.LeadsHours[Forecasts] : double.NaN;

        /// <summary>
        /// Issues every forecast due by <paramref name="nowMs"/> (a draw for
        /// each from <paramref name="random"/>), against where the coast
        /// floods (<see cref="FloodFromM"/>, <see cref="DefenceCrestM"/>);
        /// <paramref name="tideAt"/> is the tide (metres above mean sea level
        /// at a calendar time). True when the warning changed.
        /// </summary>
        public bool UpdateForecast(long nowMs, Func<long, float> tideAt, ref DisasterRandom random)
        {
            SurgeWarning before = Level;
            bool issued = false;
            while (Forecasts < SurgeForecast.LeadsHours.Length)
            {
                double lead = SurgeForecast.LeadsHours[Forecasts];
                long due = ArriveMs - (long)(lead * DisasterTime.Hour);
                if (nowMs < due) break;
                double z = SurgeForecast.Normal(ref random);
                ForecastM = SurgeForecast.Forecast(SurgeM, lead, z);
                Forecasts++;
                issued = true;
            }

            if (!issued) return false;
            ForecastPeakM = SurgeForecast.PeakLevelM(tideAt, PeakFromMs, PeakToMs, ForecastM);
            Level = SurgeForecast.Level(ForecastPeakM, FloodFromM, DefenceCrestM);
            if (Level >= SurgeWarning.Warning && WarnedAtMs < 0) WarnedAtMs = nowMs;
            return Level != before;
        }

        /// <summary>Hours of warning the coast had before the water came (0 when never warned).</summary>
        public double WarningLeadHours => WarnedAtMs < 0 ? 0 : Math.Max(0, (ArriveMs - WarnedAtMs) / (double)DisasterTime.Hour);

        /// <summary>The share of buildings' flood damage the warning (and an evacuation) saves, thousandths.</summary>
        public int SavedPermille => SurgeForecast.SavedPermille(WarningLeadHours, Evacuated);

        /// <summary>Emergency shelter, meals and transport for one evacuated person a day, cents.</summary>
        public const long ShelterCentsPerPersonDay = 30_00;

        /// <summary>
        /// The shelter owed for the evacuated from <see cref="ShelteredToMs"/>
        /// to <paramref name="nowMs"/> in whole hours (at most to
        /// <paramref name="untilMs"/>, when they go home), cents; moves
        /// <see cref="ShelteredToMs"/> on and adds to <see cref="ShelterCents"/>.
        /// </summary>
        public long TakeShelterDue(long nowMs, long untilMs)
        {
            if (!Evacuated || EvacuatedPeople <= 0) return 0;
            long to = Math.Min(nowMs, untilMs);
            long hours = (to - ShelteredToMs) / DisasterTime.Hour;
            if (hours <= 0) return 0;
            ShelteredToMs += hours * DisasterTime.Hour;
            long cents = EvacuatedPeople * ShelterCentsPerPersonDay * hours / 24;
            ShelterCents += cents;
            return cents;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Format);
            w.Write(SurgeM);
            w.Write(ArriveMs);
            w.Write(RiseS);
            w.Write(HoldS);
            w.Write(RecedeS);
            w.Write(ForecastM);
            w.Write(ForecastPeakM);
            w.Write((byte)Level);
            w.Write(Forecasts);
            w.Write(WarnedAtMs);
            w.Write(FloodFromM);
            w.Write(DefenceCrestM);
            w.Write(HighWaterId);
            w.Write(Stations.Count);
            foreach ((float x, float z) in Stations)
            {
                w.Write(x);
                w.Write(z);
            }

            w.Write(ClosedGates.Count);
            foreach ((int wall, int gate) in ClosedGates)
            {
                w.Write(wall);
                w.Write(gate);
            }

            w.Write(GatesClosed);
            w.Write(Evacuated);
            w.Write(EvacuatedAtMs);
            w.Write(EvacuatedHouseholds);
            w.Write(EvacuatedPeople);
            w.Write(ShelterCents);
            w.Write(ShelteredToMs);
            w.Write(PeakSeenM);
        }

        public static CoastalSurge Read(BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format != Format) throw new InvalidDataException("Unknown coastal flood format " + format + ".");
            var s = new CoastalSurge
            {
                SurgeM = r.ReadSingle(),
                ArriveMs = r.ReadInt64(),
                RiseS = r.ReadDouble(),
                HoldS = r.ReadDouble(),
                RecedeS = r.ReadDouble(),
                ForecastM = r.ReadSingle(),
                ForecastPeakM = r.ReadSingle(),
                Level = (SurgeWarning)r.ReadByte(),
                Forecasts = r.ReadInt32(),
                WarnedAtMs = r.ReadInt64(),
                FloodFromM = r.ReadSingle(),
                DefenceCrestM = r.ReadSingle(),
                HighWaterId = r.ReadInt32(),
            };
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++) s.Stations.Add((r.ReadSingle(), r.ReadSingle()));
            n = r.ReadInt32();
            for (int k = 0; k < n; k++) s.ClosedGates.Add((r.ReadInt32(), r.ReadInt32()));
            s.GatesClosed = r.ReadBoolean();
            s.Evacuated = r.ReadBoolean();
            s.EvacuatedAtMs = r.ReadInt64();
            s.EvacuatedHouseholds = r.ReadInt32();
            s.EvacuatedPeople = r.ReadInt32();
            s.ShelterCents = r.ReadInt64();
            s.ShelteredToMs = r.ReadInt64();
            s.PeakSeenM = r.ReadSingle();
            return s;
        }
    }

    /// <summary>Picking where along the coast a surge raises the sea (issue #345).</summary>
    public static class CoastStations
    {
        /// <summary>
        /// Up to <paramref name="max"/> coast spots within <paramref name="reachM"/>
        /// of a point, nearest first, at least <paramref name="spacingM"/> apart;
        /// the nearest spot alone when none is that close. Ties go by the
        /// spots' order, so every machine picks the same.
        /// </summary>
        public static List<(float x, float z)> Pick(IReadOnlyList<DisasterSpot> coast, float x, float z, float reachM, float spacingM, int max)
        {
            var result = new List<(float x, float z)>();
            if (coast == null || coast.Count == 0 || max <= 0) return result;
            var order = new List<(float d2, int k)>(coast.Count);
            for (int k = 0; k < coast.Count; k++)
            {
                float dx = coast[k].X - x, dz = coast[k].Z - z;
                order.Add((dx * dx + dz * dz, k));
            }

            order.Sort((a, b) => a.d2 != b.d2 ? a.d2.CompareTo(b.d2) : a.k.CompareTo(b.k));
            float reach2 = reachM * reachM, spacing2 = spacingM * spacingM;
            foreach ((float d2, int k) in order)
            {
                if (result.Count >= max) break;
                if (d2 > reach2 && result.Count > 0) break;
                DisasterSpot s = coast[k];
                bool near = false;
                foreach ((float px, float pz) in result)
                {
                    float ex = px - s.X, ez = pz - s.Z;
                    if (ex * ex + ez * ez < spacing2)
                    {
                        near = true;
                        break;
                    }
                }

                if (!near) result.Add((s.X, s.Z));
            }

            return result;
        }
    }
}
