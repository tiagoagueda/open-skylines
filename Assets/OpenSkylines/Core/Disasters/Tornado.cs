using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The Enhanced Fujita scale (issue #349): a tornado's rating from the
    /// strongest three-second gust it brings, and what tornadoes of each
    /// rating are like (how often, how wide, how far they go). Figures from
    /// the US National Weather Service's EF scale and the path statistics of
    /// the European Severe Storms Laboratory (ESSL) and NOAA's Storm
    /// Prediction Center.
    /// </summary>
    public static class TornadoScale
    {
        /// <summary>The strongest rating, EF5.</summary>
        public const int MaxRating = 5;

        /// <summary>The gust a tornado must bring to count as one at all (EF0's floor, 29 m/s, 105 km/h).</summary>
        public const float DamagingMs = 29f;

        // Lower bounds of each rating's three-second gust, m/s (EF0 105 km/h ... EF5 322 km/h); EF5's top is a practical cap.
        static readonly float[] s_LowerMs = { 29f, 38f, 49f, 61f, 74f, 90f, 105f };

        // The share of tornadoes of each rating (ESSL and SPC climatology, rounded): most are weak.
        static readonly double[] s_Share = { 0.53, 0.32, 0.11, 0.03, 0.008, 0.002 };

        // Mean damage path width, metres, and length, metres, by rating.
        static readonly float[] s_WidthM = { 40f, 90f, 180f, 350f, 550f, 800f };
        static readonly float[] s_LengthM = { 1_500f, 4_000f, 9_000f, 20_000f, 35_000f, 50_000f };

        public static int Clamp(int rating) => rating < 0 ? 0 : rating > MaxRating ? MaxRating : rating;

        /// <summary>The lowest gust of a rating, m/s.</summary>
        public static float LowerMs(int rating) => s_LowerMs[Clamp(rating)];

        /// <summary>The gust above which the next rating starts (EF5: a practical cap), m/s.</summary>
        public static float UpperMs(int rating) => s_LowerMs[Clamp(rating) + 1];

        /// <summary>The share of all tornadoes that have this rating.</summary>
        public static double Share(int rating) => s_Share[Clamp(rating)];

        /// <summary>A rating's mean damage path width, metres.</summary>
        public static float MeanWidthM(int rating) => s_WidthM[Clamp(rating)];

        /// <summary>A rating's mean damage path length, metres.</summary>
        public static float MeanLengthM(int rating) => s_LengthM[Clamp(rating)];

        /// <summary>The rating of a gust, m/s; -1 below EF0.</summary>
        public static int RatingOf(float gustMs)
        {
            if (!(gustMs >= DamagingMs)) return -1;
            for (int r = MaxRating; r > 0; r--)
            {
                if (gustMs >= s_LowerMs[r]) return r;
            }

            return 0;
        }

        /// <summary>The rating whose share of tornadoes holds <paramref name="u"/> (0 to 1): EF0 for most draws.</summary>
        public static int Draw(double u)
        {
            double sum = 0;
            for (int r = 0; r < MaxRating; r++)
            {
                sum += s_Share[r];
                if (u < sum) return r;
            }

            return MaxRating;
        }

        /// <summary>A rating's name, "EF0" to "EF5" (the same in every language).</summary>
        public static string Name(int rating) => "EF" + Clamp(rating);
    }

    /// <summary>
    /// How often tornadoes come (issue #349). Europe sees some 300 a year
    /// over about ten million square kilometres of land (ESSL's database),
    /// three for every hundred thousand square kilometres a year; the
    /// United States' plains many more. Tornadoes come from thunderstorms, so
    /// the year's chance is spread over the days with thunder of the place's
    /// climate. The disaster frequency chosen at the start
    /// (<c>GameSetup.DisasterFrequency</c>) scales it.
    /// </summary>
    public static class TornadoClimatology
    {
        /// <summary>Tornadoes a square kilometre a year, a European mean (ESSL).</summary>
        public const double PerKm2Year = 3e-5;

        /// <summary>The fewest thunder days a year assumed, so a dry climate's storms are not each sure to bring one.</summary>
        public const double MinThunderDays = 5;

        /// <summary>Tornadoes a year expected on a map of this area, at this frequency.</summary>
        public static double YearlyRate(double areaKm2, double frequency) =>
            Math.Max(0, areaKm2) * PerKm2Year * Math.Max(0, frequency);

        /// <summary>The chance that a day with thunder brings a tornado onto the map.</summary>
        public static double ChancePerStormDay(double areaKm2, double thunderDaysPerYear, double frequency)
        {
            double rate = YearlyRate(areaKm2, frequency);
            double days = Math.Max(MinThunderDays, double.IsNaN(thunderDaysPerYear) ? MinThunderDays : thunderDaysPerYear);
            return Math.Min(0.5, rate / days);
        }
    }

    /// <summary>How a building stands up to wind (<see cref="TornadoDamage"/>).</summary>
    public enum WindConstruction : byte
    {
        /// <summary>Sheds, barns and warehouses: light roofs on wide spans.</summary>
        Light = 0,

        /// <summary>Houses and small blocks of load-bearing masonry with tiled roofs.</summary>
        House = 1,

        /// <summary>Engineered frames of four floors and more: offices, tall blocks.</summary>
        Engineered = 2,
    }

    /// <summary>
    /// What a tornado's wind does (issue #349). The wind is a Rankine
    /// vortex: it grows with the distance from the centre up to the core's
    /// edge and falls as one over the distance beyond it, so the damage path
    /// is where it is above <see cref="TornadoScale.DamagingMs"/>; the
    /// tornado's own motion adds to the wind on its right and takes from its
    /// left. A building's damage grows from its construction's onset to total
    /// loss (the EF scale's degrees of damage, simplified); people inside are
    /// hurt by the share of their building lost, much less when a warning
    /// let them shelter.
    /// </summary>
    public static class TornadoDamage
    {
        /// <summary>The people living in a home on average.</summary>
        public const double PeoplePerHome = 2.5;

        /// <summary>The share of a building's workers inside at the time, on average over the day and the week.</summary>
        public const double WorkersInside = 0.25;

        /// <summary>The share of the people in a building lost to the wind who die, unwarned.</summary>
        public const double DeathsOfLost = 0.02;

        /// <summary>Hurt for every death.</summary>
        public const double InjuredPerDeath = 10;

        /// <summary>What sheltering after a warning leaves of the casualties.</summary>
        public const double WarnedShare = 0.4;

        /// <summary>The construction of a building of so many floors and these shares of floor area.</summary>
        public static WindConstruction ConstructionOf(int floors, float floorArea, float industryArea, float farmingArea)
        {
            if (floors >= 4) return WindConstruction.Engineered;
            if (floorArea > 0 && industryArea + farmingArea > floorArea * 0.5f) return WindConstruction.Light;
            return WindConstruction.House;
        }

        /// <summary>The gust where a construction starts to be damaged, m/s.</summary>
        public static float OnsetMs(WindConstruction c) => c switch
        {
            WindConstruction.Light => 29f,
            WindConstruction.Engineered => 45f,
            _ => 33f,
        };

        /// <summary>The gust that destroys a construction, m/s.</summary>
        public static float TotalMs(WindConstruction c) => c switch
        {
            WindConstruction.Light => 65f,
            WindConstruction.Engineered => 115f,
            _ => 82f,
        };

        /// <summary>The share of a building a gust destroys, thousandths: none below its onset, all at its total.</summary>
        public static int DamagePermille(float gustMs, WindConstruction c)
        {
            float onset = OnsetMs(c), total = TotalMs(c);
            if (!(gustMs > onset)) return 0;
            if (gustMs >= total) return 1000;
            double t = (gustMs - onset) / (total - onset);
            return (int)Math.Round(1000 * Math.Pow(t, 1.5));
        }

        /// <summary>
        /// The gust that brings an overhead power line down where the tornado
        /// crosses it, m/s: wooden and concrete poles snap at EF1, steel
        /// pylons buckle at EF2 and above.
        /// </summary>
        public static float LineDownMs(bool pylons) => pylons ? 55f : 38f;

        /// <summary>
        /// The share of the people at a place a warning reached in time to
        /// shelter, basis points: none when the lead is no more than
        /// <see cref="WarningRules.UsefulLeadSeconds"/> (the national notice
        /// alone: a tornado is on people before they hear it), everyone where
        /// a siren is heard, else those the broadcasts reach.
        /// </summary>
        public static int WarnedBp(double leadSeconds, bool siren, bool centre)
        {
            if (leadSeconds <= WarningRules.UsefulLeadSeconds) return 0;
            if (siren) return WarningRules.SirenBp;
            return centre ? WarningRules.CentreBroadcastBp : WarningRules.BroadcastBp;
        }

        /// <summary>The people inside a building at a time, on average.</summary>
        public static double PeopleInside(int homes, int jobs) => Math.Max(0, homes) * PeoplePerHome + Math.Max(0, jobs) * WorkersInside;

        /// <summary>
        /// The deaths expected among people inside a building that loses this
        /// share of itself, when a warning reached <paramref name="warnedBp"/>
        /// of them (basis points) in time to take shelter.
        /// </summary>
        public static double Deaths(double people, int damagePermille, int warnedBp)
        {
            double lost = Math.Max(0, Math.Min(1000, damagePermille)) / 1000.0;
            double warned = Math.Max(0, Math.Min(10_000, warnedBp)) / 10_000.0;
            return people * DeathsOfLost * lost * lost * lost * (1 - warned * (1 - WarnedShare));
        }

        /// <summary>
        /// One person's chances in a building that loses this share of itself,
        /// warned by <paramref name="warnedBp"/> (issue #580): the death chance
        /// of <see cref="Deaths"/> for one person, and <see cref="InjuredPerDeath"/>
        /// times it hurt (at most half of them).
        /// </summary>
        public static CasualtyChance Chance(int damagePermille, int warnedBp)
        {
            double death = Deaths(1, damagePermille, warnedBp);
            return new CasualtyChance(death, Math.Min(0.5, death * InjuredPerDeath));
        }

        /// <summary>The chances of a blow that takes a building from <paramref name="beforePermille"/> to <paramref name="damagePermille"/> lost.</summary>
        public static CasualtyChance ChanceBetween(int beforePermille, int damagePermille, int warnedBp) =>
            damagePermille <= beforePermille ? default : CasualtyChance.Beyond(Chance(damagePermille, warnedBp), Chance(beforePermille, warnedBp));

        /// <summary>
        /// A tornado's gust at a distance from its centre, m/s: <paramref name="lateral"/>
        /// is the signed distance across its track (positive on its right).
        /// </summary>
        public static float GustAt(float peakMs, float coreM, float translationMs, double distance, double lateral)
        {
            if (peakMs <= 0 || coreM <= 0) return 0;
            float spin = Math.Max(0, peakMs - translationMs);
            double rotation = distance <= coreM ? spin * distance / coreM : spin * coreM / distance;
            double side = distance > 1e-6 ? lateral / distance : 0;
            return (float)Math.Max(0, rotation + translationMs * side);
        }
    }

    /// <summary>Where a tornado is in its life.</summary>
    public enum TornadoStage : byte
    {
        /// <summary>Just made: the rotating storm is coming, its touchdown not yet timed (<see cref="Tornado.Form"/>).</summary>
        Forming = 0,

        /// <summary>Timed: it touches down at <see cref="Tornado.TouchdownSeconds"/>; the warning goes out its lead before.</summary>
        Warned = 1,

        /// <summary>On the ground, moving along its track.</summary>
        OnGround = 2,

        /// <summary>Lifted: its damage is done.</summary>
        Over = 3,
    }

    /// <summary>What a building in a tornado's way is, for its damage (<see cref="Tornado.Step"/>).</summary>
    public struct TornadoSite
    {
        public ulong Id;
        public float X, Z;

        /// <summary>Half the building's size, metres: it is hit by the strongest wind over it.</summary>
        public float Radius;
        public WindConstruction Construction;
        public int Homes, Jobs;

        /// <summary>The share of the people there a warning reached in time to shelter, basis points (<c>WarningCentre.ReachAt</c>).</summary>
        public int WarnedBp;
    }

    public enum TornadoEventKind : byte
    {
        /// <summary>It is on the ground.</summary>
        Touchdown = 0,

        /// <summary>A building it damaged further: <see cref="TornadoEvent.DamagePermille"/> is the share destroyed now, all told.</summary>
        Damage = 1,

        /// <summary>It lifted: the totals are in.</summary>
        Lifted = 2,
    }

    public struct TornadoEvent
    {
        public TornadoEventKind Kind;
        public int TornadoId;
        public ulong Building;

        /// <summary>For <see cref="TornadoEventKind.Damage"/>: the share destroyed so far, and before this, thousandths.</summary>
        public int DamagePermille, BeforePermille;

        /// <summary>For <see cref="TornadoEventKind.Damage"/>: the share of the people there the warning reached in time, basis points.</summary>
        public int WarnedBp;
    }

    /// <summary>
    /// One tornado (issue #349): its track and strength, where it is, and
    /// what it did. It runs on the movement clock, as fires do: a tornado
    /// crosses a town in minutes, so it is watched as it happens whatever the
    /// calendar's pace. Formed (<see cref="Form"/>) with its touchdown its
    /// warning's lead ahead, then every second (<see cref="Step"/>) it moves
    /// on along its track; each building it passes is damaged by the
    /// strongest gust it felt (<see cref="TornadoDamage"/>); the game takes
    /// the casualties from the households inside by the share destroyed and
    /// the share warned (<see cref="TornadoDamage.ChanceBetween"/>). Kept
    /// as the <see cref="Disaster.Data"/> of a <see cref="TornadoKind"/> disaster.
    /// </summary>
    public sealed class Tornado
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const byte FormatVersion = 1;

        /// <summary>The disaster's id.</summary>
        public int Id;

        /// <summary>The rating it was planned with (<see cref="TornadoScale"/>); the gust at its peak gives it.</summary>
        public int Rating;

        /// <summary>The strongest gust at its strongest, m/s.</summary>
        public float PeakMs;

        /// <summary>The width of its damage path at its strongest, metres.</summary>
        public float WidthM;

        /// <summary>How far it goes on the ground, metres.</summary>
        public float LengthM;

        /// <summary>How fast it moves over the ground, m/s.</summary>
        public float SpeedMs;

        /// <summary>Where it touches down, world metres (X east, Z north).</summary>
        public float StartX, StartZ;

        /// <summary>The direction it moves towards, radians clockwise from north (+Z towards +X).</summary>
        public float Heading;

        /// <summary>How far its track wanders sideways, metres, and over what distance, metres.</summary>
        public float WanderM, WanderWaveM;

        /// <summary>The phase of the wander, radians.</summary>
        public float WanderPhase;

        public TornadoStage Stage;

        /// <summary>The movement clock (seconds) when it touches down, once formed, and when it lifted.</summary>
        public double TouchdownSeconds, LiftedSeconds;

        /// <summary>Seconds of warning before the touchdown (0: none came in time).</summary>
        public double LeadSeconds;

        /// <summary>How far it has gone on the ground, metres.</summary>
        public double TravelledM;

        /// <summary>The share of each building it has destroyed so far, thousandths, by persistent id.</summary>
        public readonly SortedDictionary<ulong, int> Damaged = new SortedDictionary<ulong, int>();

        /// <summary>Buildings it destroyed, and the people it killed and hurt (<see cref="CountCasualties"/>), so far.</summary>
        public int Destroyed;
        public double Deaths, Injured;

        /// <summary>Adds the people a blow killed and hurt (taken from the households, issue #580), for the toll when it lifts.</summary>
        public void CountCasualties(int deaths, int injured)
        {
            Deaths += Math.Max(0, deaths);
            Injured += Math.Max(0, injured);
        }

        /// <summary>Whether its toll has been reported to the scheduler (<see cref="TakeToll"/>).</summary>
        public bool TollReported;

        /// <summary>A warning came before it touched down.</summary>
        public bool Warned => LeadSeconds > 0;

        /// <summary>The rating the gust at its peak gives (the same as <see cref="Rating"/> unless edited by hand).</summary>
        public string RatingName => TornadoScale.Name(Rating);

        /// <summary>
        /// The core's radius at full strength, where the wind is strongest,
        /// metres: sized so the damage path (above <see cref="TornadoScale.DamagingMs"/>,
        /// wider on the right where the motion adds) is <see cref="WidthM"/> across.
        /// </summary>
        public float CoreM
        {
            get
            {
                double d = TornadoScale.DamagingMs, v = SpeedMs, spin = Math.Max(1, PeakMs - SpeedMs);
                return (float)(WidthM * (d * d - v * v) / (2 * d * spin));
            }
        }

        /// <summary>The distance from its centre beyond which nothing is damaged at full strength (on its right, the wider side), metres.</summary>
        public float ReachM
        {
            get
            {
                double d = TornadoScale.DamagingMs, v = Math.Min(SpeedMs, d - 1), spin = Math.Max(1, PeakMs - SpeedMs);
                return (float)Math.Max(CoreM, spin * CoreM / (d - v));
            }
        }

        /// <summary>How long it is on the ground, seconds.</summary>
        public double DurationSeconds => SpeedMs > 0 ? LengthM / SpeedMs : 0;

        /// <summary>How strong it is at a distance along its track, 0 to 1: it spins up, holds, and weakens before it lifts.</summary>
        public float StrengthAt(double s)
        {
            if (LengthM <= 0 || s < 0 || s > LengthM) return 0;
            double up = s / (0.15 * LengthM), down = (LengthM - s) / (0.2 * LengthM);
            return (float)Math.Max(0.35, Math.Min(1, Math.Min(up, down)));
        }

        /// <summary>Its centre a distance along its track, world metres.</summary>
        public (double x, double z) At(double s)
        {
            double dx = Math.Sin(Heading), dz = Math.Cos(Heading);
            double side = WanderWaveM > 0 ? WanderM * (Math.Sin(s / WanderWaveM * 2 * Math.PI + WanderPhase) - Math.Sin(WanderPhase)) : 0;
            // Right of the motion is (dz, -dx).
            return (StartX + dx * s + dz * side, StartZ + dz * s - dx * side);
        }

        /// <summary>Where it is now, world metres (where it will touch down before it does).</summary>
        public (double x, double z) Now => At(Math.Min(TravelledM, LengthM));

        /// <summary>Its gust now at a point, m/s: 0 before it touches down and after it lifts.</summary>
        public float GustNow(double x, double z) => Stage == TornadoStage.OnGround ? GustAt(TravelledM, x, z) : 0f;

        /// <summary>
        /// Its strongest gust over a disc (a building <paramref name="radius"/>
        /// across, 0 for a point) were its centre a distance along its track, m/s.
        /// </summary>
        public float GustAt(double s, double x, double z, double radius = 0)
        {
            (double cx, double cz) = At(s);
            double ex = x - cx, ez = z - cz;
            double distance = Math.Sqrt(ex * ex + ez * ez);
            double lateral = ex * Math.Cos(Heading) - ez * Math.Sin(Heading);
            float core = CoreM;
            // The disc's point nearest the core's edge, where the wind is strongest.
            double r = distance;
            if (radius > 0)
            {
                double near = Math.Max(0, distance - radius), far = distance + radius;
                r = core < near ? near : core > far ? far : core;
            }

            double side = distance > 1e-6 ? lateral / distance : 0;
            return TornadoDamage.GustAt(PeakMs * StrengthAt(s), core, SpeedMs, r, side * r);
        }

        /// <summary>Times its touchdown <paramref name="leadSeconds"/> after <paramref name="nowSeconds"/> of the movement clock, the warning's lead.</summary>
        public void Form(double nowSeconds, double leadSeconds)
        {
            if (Stage != TornadoStage.Forming) return;
            LeadSeconds = Math.Max(0, leadSeconds);
            TouchdownSeconds = nowSeconds + LeadSeconds;
            Stage = TornadoStage.Warned;
        }

        /// <summary>
        /// Places along its track for the warning, every <paramref name="spacingM"/>
        /// metres, with the time after the touchdown it gets there and how far
        /// its damage reaches: what the sirens cover and when.
        /// </summary>
        public List<WarningPoint> WarningPath(float spacingM = 500f)
        {
            var path = new List<WarningPoint>();
            if (LengthM <= 0 || SpeedMs <= 0) return path;
            float step = Math.Max(50f, spacingM);
            float reach = ReachM + 100f;
            for (double s = step; ; s += step)
            {
                double at = Math.Min(s, LengthM);
                (double x, double z) = At(at);
                path.Add(new WarningPoint { X = (float)x, Z = (float)z, RadiusM = reach, AfterMs = (long)(at / SpeedMs * 1000) });
                if (at >= LengthM) break;
            }

            return path;
        }

        /// <summary>
        /// Moves it on to <paramref name="nowSeconds"/> of the movement clock:
        /// the touchdown, the travel along the track, the damage to
        /// <paramref name="sites"/> (asked for only while it is on the ground)
        /// and the lift. What happened goes to <paramref name="events"/>.
        /// </summary>
        public void Step(double nowSeconds, Func<List<TornadoSite>> sites, List<TornadoEvent> events)
        {
            if (Stage == TornadoStage.Warned && nowSeconds >= TouchdownSeconds)
            {
                Stage = TornadoStage.OnGround;
                events?.Add(new TornadoEvent { Kind = TornadoEventKind.Touchdown, TornadoId = Id });
            }

            if (Stage != TornadoStage.OnGround) return;
            double from = TravelledM;
            double to = Math.Min(LengthM, (nowSeconds - TouchdownSeconds) * SpeedMs);
            if (to > from)
            {
                Sweep(from, to, sites?.Invoke() ?? new List<TornadoSite>(), events);
                TravelledM = to;
            }

            if (TravelledM >= LengthM) Lift(nowSeconds, events);
        }

        /// <summary>Lifts it now (it reached the end of its track, or the disaster was ended).</summary>
        public void Lift(double nowSeconds, List<TornadoEvent> events)
        {
            if (Stage == TornadoStage.Over) return;
            Stage = TornadoStage.Over;
            LiftedSeconds = nowSeconds;
            events?.Add(new TornadoEvent { Kind = TornadoEventKind.Lifted, TornadoId = Id });
        }

        /// <summary>The damage of its centre moving from one distance along its track to another.</summary>
        void Sweep(double from, double to, List<TornadoSite> sites, List<TornadoEvent> events)
        {
            const double StepM = 10;
            (double ax, double az) = At(from);
            (double bx, double bz) = At(to);
            double reach = ReachM;
            double minX = Math.Min(ax, bx) - reach - 100, maxX = Math.Max(ax, bx) + reach + 100;
            double minZ = Math.Min(az, bz) - reach - 100, maxZ = Math.Max(az, bz) + reach + 100;
            foreach (TornadoSite site in sites)
            {
                if (site.X < minX || site.X > maxX || site.Z < minZ || site.Z > maxZ) continue;

                // The strongest gust over the building while the centre moved, sampled every few metres.
                float best = 0;
                for (double s = from; ; s += StepM)
                {
                    double at = Math.Min(s, to);
                    (double cx, double cz) = At(at);
                    double ex = site.X - cx, ez = site.Z - cz;
                    if (Math.Sqrt(ex * ex + ez * ez) - site.Radius <= reach)
                    {
                        float g = GustAt(at, site.X, site.Z, site.Radius);
                        if (g > best) best = g;
                    }

                    if (at >= to) break;
                }

                if (best <= 0) continue;
                int damage = TornadoDamage.DamagePermille(best, site.Construction);
                Damaged.TryGetValue(site.Id, out int before);
                if (damage <= before) continue;
                Damaged[site.Id] = damage;
                // The people inside are the game's to take from the households (issue #580, CountCasualties).
                if (damage >= 1000 && before < 1000) Destroyed++;
                events?.Add(new TornadoEvent
                {
                    Kind = TornadoEventKind.Damage, TornadoId = Id, Building = site.Id, DamagePermille = damage, BeforePermille = before, WarnedBp = site.WarnedBp,
                });
            }
        }

        /// <summary>Buildings it damaged that still stand.</summary>
        public int DamagedStanding
        {
            get
            {
                int n = 0;
                foreach (int v in Damaged.Values)
                {
                    if (v < 1000) n++;
                }

                return n;
            }
        }

        /// <summary>
        /// Its casualties (rounded), once, for <see cref="DisasterScheduler.Report"/>
        /// when it lifts; default after the first call. The buildings damaged
        /// and destroyed and the cost are the damage model's to report
        /// (<c>DamageOutcome.Toll</c>), as each blow lands.
        /// </summary>
        public DisasterToll TakeToll()
        {
            if (TollReported) return default;
            TollReported = true;
            return new DisasterToll
            {
                Deaths = (int)Math.Round(Deaths),
                Injured = (int)Math.Round(Injured),
            };
        }

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(Id);
            w.Write((byte)Rating);
            w.Write(PeakMs);
            w.Write(WidthM);
            w.Write(LengthM);
            w.Write(SpeedMs);
            w.Write(StartX);
            w.Write(StartZ);
            w.Write(Heading);
            w.Write(WanderM);
            w.Write(WanderWaveM);
            w.Write(WanderPhase);
            w.Write((byte)Stage);
            w.Write(TouchdownSeconds);
            w.Write(LiftedSeconds);
            w.Write(LeadSeconds);
            w.Write(TravelledM);
            w.Write(Destroyed);
            w.Write(Deaths);
            w.Write(Injured);
            w.Write(TollReported);
            w.Write(Damaged.Count);
            foreach (KeyValuePair<ulong, int> p in Damaged)
            {
                w.Write(p.Key);
                w.Write((short)p.Value);
            }
        }

        public static Tornado Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException("Tornado format " + version + " is not one this game reads");
            var t = new Tornado
            {
                Id = r.ReadInt32(), Rating = r.ReadByte(), PeakMs = r.ReadSingle(), WidthM = r.ReadSingle(), LengthM = r.ReadSingle(),
                SpeedMs = r.ReadSingle(), StartX = r.ReadSingle(), StartZ = r.ReadSingle(), Heading = r.ReadSingle(),
                WanderM = r.ReadSingle(), WanderWaveM = r.ReadSingle(), WanderPhase = r.ReadSingle(), Stage = (TornadoStage)r.ReadByte(),
                TouchdownSeconds = r.ReadDouble(), LiftedSeconds = r.ReadDouble(), LeadSeconds = r.ReadDouble(), TravelledM = r.ReadDouble(),
                Destroyed = r.ReadInt32(), Deaths = r.ReadDouble(), Injured = r.ReadDouble(), TollReported = r.ReadBoolean(),
            };
            int n = r.ReadInt32();
            if (n < 0 || n > 10_000_000) throw new InvalidDataException("Bad tornado damage count.");
            for (int i = 0; i < n; i++) t.Damaged[r.ReadUInt64()] = r.ReadInt16();
            return t;
        }
    }

    /// <summary>One soft puff of a tornado's funnel or debris cloud, for the presentation's plume shader.</summary>
    public struct FunnelPuff
    {
        /// <summary>Its centre, metres; Y above the ground under the tornado.</summary>
        public float X, Y, Z;
        public float Radius;

        /// <summary>0 to 1.</summary>
        public float Opacity;

        /// <summary>0 soot black to 1 white.</summary>
        public float Shade;
    }

    /// <summary>
    /// What a tornado looks like (issue #349): its condensation funnel, a
    /// column of puffs from the cloud base to the ground, narrow below and
    /// widening up into the cloud, turning at the speed of its wind; and the
    /// dark cloud of debris it raises where it touches the ground. In the
    /// last minute before the touchdown the funnel comes down from the cloud.
    /// Worked out from the movement clock alone, so nothing is kept between
    /// frames. Presentation only.
    /// </summary>
    public static class TornadoFunnel
    {
        /// <summary>The height of the cloud base the funnel hangs from, metres.</summary>
        public const float CloudBaseM = 700f;

        /// <summary>The seconds before the touchdown the funnel starts to come down.</summary>
        public const double DescentSeconds = 60;

        const int Rings = 48, PerRing = 6, Debris = 36;

        /// <summary>Where its centre is at <paramref name="nowSeconds"/>, between the simulation's whole seconds.</summary>
        public static double TravelledAt(Tornado t, double nowSeconds) =>
            t.Stage == TornadoStage.OnGround ? Math.Max(t.TravelledM, Math.Min(t.LengthM, (nowSeconds - t.TouchdownSeconds) * t.SpeedMs)) : t.TravelledM;

        /// <summary>Adds the puffs of a tornado at <paramref name="nowSeconds"/> of the movement clock; none before its funnel comes down or after it lifted.</summary>
        public static void Puffs(Tornado t, double nowSeconds, List<FunnelPuff> into)
        {
            if (t == null || into == null) return;
            double down;
            if (t.Stage == TornadoStage.OnGround) down = 1;
            else if (t.Stage == TornadoStage.Warned) down = 1 - (t.TouchdownSeconds - nowSeconds) / DescentSeconds;
            else return;
            if (down <= 0) return;
            down = Math.Min(1, down);

            double s = TravelledAt(t, nowSeconds);
            (double cx, double cz) = t.At(s);
            float strength = t.Stage == TornadoStage.OnGround ? Math.Max(0.35f, t.StrengthAt(s)) : 0.35f;
            float core = Math.Max(8f, t.CoreM);
            float bottom = (float)(CloudBaseM * (1 - down));
            // The wind at the core's edge turns it: radians a second.
            double spin = Math.Max(0.05, t.PeakMs * strength / core);
            for (int ring = 0; ring < Rings; ring++)
            {
                float f = (ring + 0.5f) / Rings;
                float y = CloudBaseM * f;
                if (y < bottom) continue;
                // Narrow near the ground, widening into the cloud; it leans a little with the storm's motion aloft.
                float radius = core * (0.35f + 2.6f * f * f);
                double lean = y * 0.15;
                double ox = Math.Sin(t.Heading) * lean, oz = Math.Cos(t.Heading) * lean;
                for (int k = 0; k < PerRing; k++)
                {
                    double a = spin * nowSeconds * (1.2 - 0.6 * f) + k * (2 * Math.PI / PerRing) + ring * 0.7;
                    into.Add(new FunnelPuff
                    {
                        X = (float)(cx + ox + Math.Cos(a) * radius * 0.6), Y = y, Z = (float)(cz + oz + Math.Sin(a) * radius * 0.6),
                        Radius = radius * 0.75f + 6f, Opacity = 0.35f + 0.25f * strength, Shade = 0.28f + 0.2f * f,
                    });
                }
            }

            if (t.Stage != TornadoStage.OnGround) return;
            float cloud = Math.Max(20f, t.ReachM * 0.6f) * strength;
            for (int k = 0; k < Debris; k++)
            {
                double a = spin * 0.6 * nowSeconds + k * 2.399963;   // the golden angle spreads them
                float r = cloud * (float)Math.Sqrt((k + 0.5) / Debris);
                into.Add(new FunnelPuff
                {
                    X = (float)(cx + Math.Cos(a) * r), Y = 4f + (k % 5) * cloud * 0.08f, Z = (float)(cz + Math.Sin(a) * r),
                    Radius = cloud * 0.35f + 4f, Opacity = 0.3f + 0.3f * strength, Shade = 0.18f,
                });
            }
        }
    }

    /// <summary>Plans a tornado's track and strength (issue #349), deterministically from its draws.</summary>
    public static class TornadoPlanner
    {
        /// <summary>A tornado's speed over the ground, m/s, the mean of its parent storm's (about 50 km/h).</summary>
        public const float MeanSpeedMs = 14f;

        /// <summary>The direction storms come from where the weather does not say, degrees: the south-west, as most of Europe's tornadic storms.</summary>
        public const float DefaultFromDegrees = 240f;

        /// <summary>
        /// Plans a tornado of <paramref name="rating"/> whose track passes
        /// (<paramref name="aimX"/>, <paramref name="aimZ"/>) somewhere along
        /// its first two thirds. The storm moves with the wind
        /// (<paramref name="windFromDegrees"/>, where it comes from; NaN for
        /// the south-west), veered 10 to 40 degrees to the right as
        /// supercells turn. Width, length, speed and wander are drawn about
        /// the rating's means.
        /// </summary>
        public static Tornado Plan(ref DisasterRandom r, int rating, float aimX, float aimZ, float windFromDegrees)
        {
            int ef = TornadoScale.Clamp(rating);
            float lower = TornadoScale.LowerMs(ef), upper = TornadoScale.UpperMs(ef);
            float peak = lower + (float)r.NextDouble() * (upper - lower) * 0.95f;
            float width = TornadoScale.MeanWidthM(ef) * (float)(0.6 + 0.8 * r.NextDouble());
            float length = TornadoScale.MeanLengthM(ef) * (float)(0.4 + 1.2 * r.NextDouble());
            float speed = MeanSpeedMs * (float)(0.7 + 0.6 * r.NextDouble());

            float from = float.IsNaN(windFromDegrees) ? DefaultFromDegrees : windFromDegrees;
            double toward = (from + 180 + 10 + 30 * r.NextDouble()) % 360 * Math.PI / 180;
            double before = length * (0.15 + 0.5 * r.NextDouble());
            return new Tornado
            {
                Rating = ef, PeakMs = peak, WidthM = width, LengthM = length, SpeedMs = speed, Heading = (float)toward,
                StartX = (float)(aimX - Math.Sin(toward) * before), StartZ = (float)(aimZ - Math.Cos(toward) * before),
                WanderM = width * (float)(0.5 + 1.5 * r.NextDouble()), WanderWaveM = (float)(1_500 + 2_500 * r.NextDouble()),
                WanderPhase = (float)(r.NextDouble() * 2 * Math.PI),
                Stage = TornadoStage.Forming,
            };
        }
    }

    /// <summary>
    /// The tornado (issue #349) as a disaster kind (docs/design/DISASTERS.md
    /// "Tornado"). Natural ones come at the European rate for the map's area
    /// (<see cref="TornadoClimatology"/>); storms (#348) may also set one off
    /// (<c>StartChained(d, DisasterIds.Tornado, ...)</c>). The severity is
    /// the EF rating: sixths of 0 to 1, EF0 below 1/6, EF5 from 5/6. The
    /// disaster's place is a point its track crosses. Its warning and its
    /// life run on the movement clock (<c>TornadoSystem</c> in the
    /// simulation): the disaster strikes at once, and its impact lasts until
    /// the tornado lifts (<see cref="Lifted"/>); the aftermath is the clean-up.
    /// </summary>
    public sealed class TornadoKind : DisasterKind
    {
        /// <summary>The impact phase on the calendar, the longest it can last: the tornado ends it when it lifts.</summary>
        public const long HoldImpactMs = 30 * DisasterTime.Day;

        /// <summary>Salt of the draws of a tornado's track.</summary>
        public const uint PlanSalt = 0x544F524Eu;

        public override string Id => DisasterIds.Tornado;

        public override string Name => Translations.Mark("Tornado");

        public override DisasterHazard Hazards => DisasterHazard.Wind;

        public override int MaxActive => 2;

        public override bool PostsOwnNotices => true;

        /// <summary>The people in the buildings it wrecks, from the households (issue #580, <c>TornadoSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>The map's area times the European rate (ESSL), a year at the realistic frequency.</summary>
        public override double RateAt(DisasterSite site)
        {
            if (site == null || site.MaxX <= site.MinX || site.MaxZ <= site.MinZ) return 0d;
            double km2 = (double)(site.MaxX - site.MinX) * (site.MaxZ - site.MinZ) / 1e6;
            return TornadoClimatology.YearlyRate(km2, 1d);
        }

        /// <summary>The EF rating of a severity: sixths of 0 to 1.</summary>
        public static int RatingOf(double severity) => TornadoScale.Clamp((int)Math.Floor(Clamp01(severity) * (TornadoScale.MaxRating + 1)));

        /// <summary>A severity within a rating's sixth, <paramref name="within"/> 0 to 1.</summary>
        public static double SeverityOf(int rating, double within) =>
            (TornadoScale.Clamp(rating) + Math.Max(0, Math.Min(0.999, within))) / (TornadoScale.MaxRating + 1);

        /// <summary>A rating as tornadoes come (most are EF0 and EF1), then a place within it.</summary>
        public override double DrawSeverity(ref DisasterRandom random)
        {
            int rating = TornadoScale.Draw(random.NextDouble());
            return SeverityOf(rating, random.NextDouble());
        }

        /// <summary>Half its rating's mean track: the area it threatens round its place.</summary>
        public override float RadiusM(double severity) => TornadoScale.MeanLengthM(RatingOf(severity)) * 0.5f;

        public override long LeadTimeMs(double severity) => 0;

        public override long ImpactMs(double severity) => HoldImpactMs;

        public override long AftermathMs(double severity) => 3 * DisasterTime.Day;

        /// <summary>Its gust at the point now, as a share of the strongest an EF5 brings; 0 off its damage path.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            if (d == null || d.Phase != DisasterPhase.Impact || !(d.Data is Tornado t)) return 0f;
            float gust = t.GustNow(x, z);
            if (gust < TornadoScale.DamagingMs) return 0f;
            return (float)Clamp01(gust / TornadoScale.UpperMs(TornadoScale.MaxRating));
        }

        /// <summary>Plans its track from the weather's wind and its place.</summary>
        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            DisasterRandom random = ctx.Random(d, PlanSalt);
            float from = WeatherReport.HasWeather ? WeatherReport.Current.WindFrom : float.NaN;
            Tornado t = TornadoPlanner.Plan(ref random, RatingOf(d.Severity), d.Place.X, d.Place.Z, from);
            t.Id = d.Id;
            d.Data = t;
        }

        /// <summary>
        /// The tornado lifted (or was ended): its impact ends now and its
        /// aftermath runs from now. The scheduler's next step moves it on.
        /// </summary>
        public static void Lifted(Disaster d, long nowMs)
        {
            if (d == null || d.Phase == DisasterPhase.Aftermath || d.Phase == DisasterPhase.Over) return;
            if (d.ImpactMs > nowMs) d.ImpactMs = nowMs;
            if (d.AftermathMs > nowMs) d.AftermathMs = nowMs;
            long after = d.Kind?.AftermathMs(d.Severity) ?? 3 * DisasterTime.Day;
            d.OverMs = nowMs + Math.Max(0, after);
        }

        public override void WriteData(Disaster d, BinaryWriter w)
        {
            if (d?.Data is Tornado t) t.Write(w);
        }

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (d == null || length <= 0) return;
            d.Data = Tornado.Read(r);
        }
    }
}
