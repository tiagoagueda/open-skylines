using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>What a meteoroid is made of, which sets its density and strength.</summary>
    public enum MeteoroidKind : byte
    {
        /// <summary>Rock (chondrites): most of what falls, 3 000 kg/m³.</summary>
        Stony,

        /// <summary>Iron-nickel: a few in a hundred, 7 800 kg/m³; strong, so it reaches the ground.</summary>
        Iron,

        /// <summary>A comet's ice and dust: 1 000 kg/m³, weak and fast.</summary>
        Icy,
    }

    /// <summary>
    /// A body arriving from space (issue #355): its size, what it is made of,
    /// its speed at the top of the atmosphere and the angle of its path above
    /// the horizon. Stored quantised (centimetres, metres per second, tenths
    /// of a degree) so a save and a replay work from the same numbers.
    /// </summary>
    public struct Meteoroid
    {
        /// <summary>Diameter before it enters the atmosphere, metres.</summary>
        public float DiameterM;

        public MeteoroidKind Kind;

        /// <summary>Speed at the top of the atmosphere, m/s (11 200 to 72 000).</summary>
        public float SpeedMs;

        /// <summary>Angle of the path above the horizon, degrees (90 straight down; 45 is the most likely).</summary>
        public float AngleDeg;

        public double DensityKgM3 => MeteorPhysics.Density(Kind);

        public double MassKg => DensityKgM3 * Math.PI / 6.0 * (double)DiameterM * DiameterM * DiameterM;

        /// <summary>Kinetic energy at the top of the atmosphere, joules.</summary>
        public double EnergyJ => 0.5 * MassKg * (double)SpeedMs * SpeedMs;

        /// <summary>The same in kilotonnes of TNT (4.184 × 10¹² J).</summary>
        public double EnergyKt => EnergyJ / MeteorPhysics.JoulesPerKiloton;

        /// <summary>The values rounded as they are stored.</summary>
        public Meteoroid Quantised() => new Meteoroid
        {
            DiameterM = (float)Math.Round(Clamp(DiameterM, 0.1, 5000.0), 2),
            Kind = Kind,
            SpeedMs = (float)Math.Round(Clamp(SpeedMs, MeteorPhysics.MinSpeedMs, MeteorPhysics.MaxSpeedMs)),
            AngleDeg = (float)Math.Round(Clamp(AngleDeg, 5.0, 90.0), 1),
        };

        static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>How a meteoroid ends: high in the air, or on the ground (<see cref="MeteorPhysics.Entry"/>).</summary>
    public struct MeteorEntry
    {
        /// <summary>It broke up and burst in the air: a shock wave and no crater.</summary>
        public bool Airburst;

        /// <summary>Height it started to break up at, metres (0 when it reached the ground whole).</summary>
        public double BreakupAltitudeM;

        /// <summary>Height of the burst, metres (0 for a ground impact).</summary>
        public double BurstAltitudeM;

        /// <summary>Speed at the ground, m/s (0 for an airburst).</summary>
        public double ImpactSpeedMs;

        /// <summary>Energy set free at the burst or the impact, joules.</summary>
        public double EnergyJ;

        public double EnergyKt => EnergyJ / MeteorPhysics.JoulesPerKiloton;
    }

    /// <summary>The crater a ground impact leaves (<see cref="MeteorPhysics.Crater"/>).</summary>
    public struct MeteorCrater
    {
        /// <summary>Diameter of the transient crater, metres (what the ejecta is worked out from).</summary>
        public double TransientDiameterM;

        /// <summary>Rim-to-rim diameter of the final crater, metres; 0 for none.</summary>
        public double DiameterM;

        /// <summary>Depth of the floor below the ground as it was, metres.</summary>
        public double FloorDepthM;

        /// <summary>Height of the rim above the ground as it was, metres.</summary>
        public double RimHeightM;

        /// <summary>A complex crater (over 3.2 km: a flat floor and slumped walls) rather than a simple bowl.</summary>
        public bool Complex;

        public bool None => DiameterM <= 0.0;

        public double RadiusM => DiameterM * 0.5;

        /// <summary>
        /// The change to the ground at a distance from the centre, metres: a
        /// bowl down to <see cref="FloorDepthM"/> (flat in its middle third
        /// for a complex crater), up to the rim at <see cref="RadiusM"/>, then
        /// the rim's ejecta falling away as the cube of the distance; nothing
        /// beyond three radii.
        /// </summary>
        public double ShapeAt(double distanceM)
        {
            if (None) return 0.0;
            double r = RadiusM, x = distanceM / r;
            if (x >= 3.0) return 0.0;
            if (x <= 1.0)
            {
                double flat = Complex ? 0.35 : 0.0;
                double t = x <= flat ? 0.0 : (x - flat) / (1.0 - flat);
                // Floor to rim along a smooth curve (zero slope on the floor).
                double s = t * t * (3.0 - 2.0 * t);
                return -FloorDepthM + (FloorDepthM + RimHeightM) * s;
            }

            // The ejecta blanket: as 1/x³ beyond the rim, eased to nothing at three radii.
            double fade = (3.0 - x) / 2.0;
            return RimHeightM / (x * x * x) * Math.Min(1.0, fade * 1.5);
        }
    }

    /// <summary>What the shock wave and the heat do to a building (<see cref="MeteorPhysics.Damage"/>).</summary>
    public enum MeteorDamage : byte
    {
        None,

        /// <summary>Windows broken, tiles and doors blown in (1 kPa and up; as in Chelyabinsk, 2013).</summary>
        Windows,

        /// <summary>Roofs and inner walls damaged (7 kPa).</summary>
        Moderate,

        /// <summary>Walls cracked and partly down, unsafe to live in until repaired (20 kPa).</summary>
        Heavy,

        /// <summary>Collapsed, dug out by the crater or buried under its ejecta (50 kPa).</summary>
        Destroyed,
    }

    /// <summary>
    /// The physics of a meteor (issue #355), after Collins, Melosh and
    /// Marcus (2005), "Earth Impact Effects Program", with Glasstone and
    /// Dolan's blast damage: the break-up in the atmosphere and the airburst,
    /// the crater, the shock wave's overpressure, the fireball's heat and the
    /// ejecta. Pure; doubles throughout from quantised inputs.
    /// </summary>
    public static class MeteorPhysics
    {
        public const double JoulesPerKiloton = 4.184e12;
        public const double MinSpeedMs = 11_200.0, MaxSpeedMs = 72_000.0;

        /// <summary>Atmosphere: surface density, kg/m³, and scale height, m.</summary>
        const double SurfaceAir = 1.0, ScaleHeight = 8000.0;

        /// <summary>Drag coefficient and the pancake factor at which a broken body bursts.</summary>
        const double Drag = 2.0, Pancake = 7.0;

        /// <summary>Gravity, m/s², and the density of the ground, kg/m³.</summary>
        const double Gravity = 9.81, GroundDensity = 2500.0;

        /// <summary>Above this a crater is complex (Earth), metres.</summary>
        public const double ComplexCraterM = 3200.0;

        /// <summary>Overpressure from which each damage starts, pascals.</summary>
        public const double WindowsPa = 1_000.0, ModeratePa = 7_000.0, HeavyPa = 20_000.0, DestroyedPa = 50_000.0;

        /// <summary>Ejecta this deep (metres) destroys a building; this deep damages it heavily.</summary>
        public const double BuriedM = 1.0, HeavyEjectaM = 0.1;

        /// <summary>Fraction of the energy radiated as heat by the fireball (Collins' luminous efficiency).</summary>
        const double Luminous = 3e-3;

        /// <summary>Heat that sets a building on fire for a one-megatonne burst, J/m²; it grows as the sixth root of the energy (longer pulses).</summary>
        public const double IgnitionJm2PerMt = 400_000.0;

        public static double Density(MeteoroidKind kind) => kind == MeteoroidKind.Iron ? 7800.0 : kind == MeteoroidKind.Icy ? 1000.0 : 3000.0;

        static double AirAt(double z) => SurfaceAir * Math.Exp(-z / ScaleHeight);

        /// <summary>
        /// Where and how it ends. A body whose strength is above the air's ram
        /// pressure reaches the ground whole (small irons, all large bodies);
        /// the rest break up, spread out ("pancake") and burst once seven
        /// times as wide, in the air if that comes before the ground. A body
        /// that breaks up but reaches the ground strikes it slower, the more
        /// so the nearer its burst would have been to the ground.
        /// </summary>
        public static MeteorEntry Entry(in Meteoroid m)
        {
            double rho = m.DensityKgM3, l0 = Math.Max(0.01, (double)m.DiameterM), v = m.SpeedMs;
            double sin = Math.Sin(Math.Max(5.0, (double)m.AngleDeg) * Math.PI / 180.0);
            double strength = Math.Pow(10.0, 2.107 + 0.0624 * Math.Sqrt(rho));
            double energy = m.EnergyJ;
            double If = 4.07 * Drag * ScaleHeight * strength / (rho * l0 * v * v * sin);

            if (If >= 1.0)
            {
                double vGround = v * Math.Exp(-3.0 * SurfaceAir * Drag * ScaleHeight / (4.0 * rho * l0 * sin));
                return new MeteorEntry { ImpactSpeedMs = vGround, EnergyJ = energy * Square(vGround / v) };
            }

            double breakup = -ScaleHeight * (Math.Log(strength / (SurfaceAir * v * v)) + 1.308 - 0.314 * If - 1.303 * Math.Sqrt(1.0 - If));
            breakup = Math.Max(0.0, breakup);
            double vBreak = v * Math.Exp(-3.0 * AirAt(breakup) * Drag * ScaleHeight / (4.0 * rho * l0 * sin));
            double spread = l0 * sin * Math.Sqrt(rho / (Drag * AirAt(breakup)));
            double burst = breakup - 2.0 * ScaleHeight * Math.Log(1.0 + spread / (2.0 * ScaleHeight) * Math.Sqrt(Pancake * Pancake - 1.0));
            if (burst > 0.0)
            {
                // Nearly all of its energy goes into the air at the burst.
                return new MeteorEntry { Airburst = true, BreakupAltitudeM = breakup, BurstAltitudeM = burst, EnergyJ = energy };
            }

            // Reaches the ground still spreading: slower the nearer its burst came to the ground.
            double reach = breakup <= 0.0 ? 1.0 : -burst / (breakup - burst);
            double vImpact = vBreak * Math.Sqrt(Math.Max(0.05, Math.Min(1.0, reach)));
            return new MeteorEntry { BreakupAltitudeM = breakup, ImpactSpeedMs = vImpact, EnergyJ = energy * Square(vImpact / v) };
        }

        /// <summary>The crater of a ground impact (Collins et al., equations 21 to 27); none for an airburst.</summary>
        public static MeteorCrater Crater(in Meteoroid m, in MeteorEntry entry)
        {
            if (entry.Airburst || entry.ImpactSpeedMs <= 0.0) return default;
            double sin = Math.Sin(Math.Max(5.0, (double)m.AngleDeg) * Math.PI / 180.0);
            double transient = 1.161 * Math.Pow(m.DensityKgM3 / GroundDensity, 1.0 / 3.0) * Math.Pow(m.DiameterM, 0.78)
                               * Math.Pow(entry.ImpactSpeedMs, 0.44) * Math.Pow(Gravity, -0.22) * Math.Pow(sin, 1.0 / 3.0);
            var c = new MeteorCrater { TransientDiameterM = transient };
            double simple = 1.25 * transient;
            if (simple <= ComplexCraterM)
            {
                // A bowl, as Barringer's (1.2 km across, its floor 130 m below the plain, its rim 45 m above).
                c.DiameterM = simple;
                c.RimHeightM = 0.07 * Math.Pow(transient, 4) / Math.Pow(simple, 3);
                c.FloorDepthM = 0.11 * simple;
            }
            else
            {
                c.Complex = true;
                c.DiameterM = 1.17 * Math.Pow(transient, 1.13) / Math.Pow(ComplexCraterM, 0.13);
                double depth = 1000.0 * 0.294 * Math.Pow(c.DiameterM / 1000.0, 0.301);   // rim to floor
                c.RimHeightM = 0.07 * Math.Pow(transient, 4) / Math.Pow(c.DiameterM, 3);
                c.FloorDepthM = Math.Max(0.0, depth - c.RimHeightM);
            }

            return c;
        }

        /// <summary>
        /// Peak overpressure of the shock wave at a distance along the ground
        /// from the point under the burst, pascals (Collins et al., equation
        /// 54, from the slant distance for an airburst).
        /// </summary>
        public static double OverpressurePa(in MeteorEntry entry, double groundDistanceM)
        {
            double kt = entry.EnergyKt;
            if (kt <= 0.0) return 0.0;
            double slant = Math.Sqrt(groundDistanceM * groundDistanceM + entry.BurstAltitudeM * entry.BurstAltitudeM);
            double r1 = Math.Max(1.0, slant / Math.Pow(kt, 1.0 / 3.0));
            const double px = 75_000.0, rx = 290.0;
            return px * rx / (4.0 * r1) * (1.0 + 3.0 * Math.Pow(rx / r1, 1.3));
        }

        /// <summary>The fireball's heat on the ground at a distance, J/m² (none from a burst too small or too high to glow at the ground).</summary>
        public static double HeatJm2(in MeteorEntry entry, double groundDistanceM)
        {
            double slant2 = groundDistanceM * groundDistanceM + entry.BurstAltitudeM * entry.BurstAltitudeM;
            return Luminous * entry.EnergyJ / (2.0 * Math.PI * Math.Max(1.0, slant2));
        }

        /// <summary>Heat that sets buildings on fire for a burst of this energy, J/m².</summary>
        public static double IgnitionJm2(in MeteorEntry entry) =>
            IgnitionJm2PerMt * Math.Pow(Math.Max(1e-6, entry.EnergyKt / 1000.0), 1.0 / 6.0);

        /// <summary>Depth of the ejecta at a distance from the crater's centre, metres (Collins et al., equation 28); 0 inside the rim and with no crater.</summary>
        public static double EjectaM(in MeteorCrater crater, double distanceM)
        {
            if (crater.None || distanceM <= crater.RadiusM) return 0.0;
            return Math.Pow(crater.TransientDiameterM, 4) / (112.0 * distanceM * distanceM * distanceM);
        }

        /// <summary>What the meteor does to a building at a distance from ground zero (the crater's centre, or the point under the burst).</summary>
        public static MeteorDamage Damage(in MeteorEntry entry, in MeteorCrater crater, double distanceM)
        {
            if (!crater.None && distanceM <= crater.RadiusM) return MeteorDamage.Destroyed;
            double ejecta = EjectaM(crater, distanceM);
            double p = OverpressurePa(entry, distanceM);
            MeteorDamage d = p >= DestroyedPa ? MeteorDamage.Destroyed
                : p >= HeavyPa ? MeteorDamage.Heavy
                : p >= ModeratePa ? MeteorDamage.Moderate
                : p >= WindowsPa ? MeteorDamage.Windows
                : MeteorDamage.None;
            if (ejecta >= BuriedM) return MeteorDamage.Destroyed;
            if (ejecta >= HeavyEjectaM && d < MeteorDamage.Heavy) d = MeteorDamage.Heavy;
            return d;
        }

        /// <summary>Whether the fireball sets a building at that distance on fire.</summary>
        public static bool Ignites(in MeteorEntry entry, double distanceM) => HeatJm2(entry, distanceM) >= IgnitionJm2(entry);

        /// <summary>The farthest distance (metres, to 1 m) at which the damage is at least <paramref name="level"/>; 0 when nowhere.</summary>
        public static double RadiusOf(in MeteorEntry entry, in MeteorCrater crater, MeteorDamage level)
        {
            if (level == MeteorDamage.None) return double.PositiveInfinity;
            double hi = 1.0;
            while (hi < 2_000_000.0 && Damage(entry, crater, hi) >= level) hi *= 2.0;
            if (Damage(entry, crater, 0.0) < level) return 0.0;
            double lo = 0.0;
            while (hi - lo > 1.0)
            {
                double mid = 0.5 * (lo + hi);
                if (Damage(entry, crater, mid) >= level) lo = mid;
                else hi = mid;
            }

            return Math.Floor(lo);
        }

        /// <summary>The farthest distance (metres, to 1 m) at which the fireball sets buildings on fire; 0 when nowhere.</summary>
        public static double FireRadius(in MeteorEntry entry)
        {
            if (!Ignites(entry, 0.0)) return 0.0;
            double lo = 0.0, hi = 1.0;
            while (hi < 2_000_000.0 && Ignites(entry, hi)) hi *= 2.0;
            while (hi - lo > 1.0)
            {
                double mid = 0.5 * (lo + hi);
                if (Ignites(entry, mid)) lo = mid;
                else hi = mid;
            }

            return Math.Floor(lo);
        }

        /// <summary>Damage to a building's condition, per mille, for each damage level.</summary>
        public static int ConditionLossPermille(MeteorDamage d) => d switch
        {
            MeteorDamage.Windows => 60,
            MeteorDamage.Moderate => 200,
            MeteorDamage.Heavy => 550,
            MeteorDamage.Destroyed => 1000,
            _ => 0,
        };

        /// <summary>
        /// Of the people in a building who were not evacuated, how many in ten
        /// thousand die at each damage level (blast casualties in masonry
        /// buildings: Glasstone and Dolan, chapter 12).
        /// </summary>
        public static int DeathsPer10000(MeteorDamage d) => d switch
        {
            MeteorDamage.Moderate => 20,
            MeteorDamage.Heavy => 1_000,
            MeteorDamage.Destroyed => 5_000,
            _ => 0,
        };

        /// <summary>
        /// Of the people in a building who were not evacuated and lived, how
        /// many in ten thousand are hurt (flying glass already at broken
        /// windows: Chelyabinsk hurt some 1 500 of a million people).
        /// </summary>
        public static int InjuredPer10000(MeteorDamage d) => d switch
        {
            MeteorDamage.Windows => 15,
            MeteorDamage.Moderate => 300,
            MeteorDamage.Heavy => 2_000,
            MeteorDamage.Destroyed => 3_000,
            _ => 0,
        };

        static double Square(double x) => x * x;
    }

    /// <summary>
    /// How often meteors come and what they are (issue #355). The rate of
    /// bodies bursting with at least a given energy over the whole Earth is
    /// Brown et al. (2002): 3.7 × E^-0.9 a year, E in kilotonnes. A map gets
    /// its share by area. Small ones (under <see cref="MinKilotons"/>) burst
    /// harmlessly high up and are not counted. Pure and deterministic.
    /// </summary>
    public static class MeteorOdds
    {
        /// <summary>The Earth's surface, m².</summary>
        public const double EarthM2 = 5.1e14;

        /// <summary>Smallest burst counted, kilotonnes (a body about 3 m across).</summary>
        public const double MinKilotons = 1.0;

        /// <summary>Largest body drawn, kilotonnes (about 3 km across: a few in a hundred million years for the whole Earth).</summary>
        public const double MaxKilotons = 1e9;

        /// <summary>Bursts of at least <paramref name="kilotons"/> a year over an area, at a realistic rate.</summary>
        public static double YearlyRate(double areaM2, double kilotons = MinKilotons) =>
            3.7 * Math.Pow(Math.Max(kilotons, 1e-6), -0.9) * Math.Max(0.0, areaM2) / EarthM2;

        /// <summary>
        /// A meteoroid drawn from four uniform numbers in [0, 1): its energy
        /// (the Brown power law above <see cref="MinKilotons"/>), its kind
        /// (ninety in a hundred stony, five iron, five icy), its speed (mostly
        /// 12 to 25 km/s, comets faster) and its angle (sin 2θ: 45° most likely).
        /// </summary>
        public static Meteoroid Draw(double uEnergy, double uKind, double uSpeed, double uAngle)
        {
            double kt = MinKilotons * Math.Pow(Math.Max(1e-12, 1.0 - uEnergy), -1.0 / 0.9);
            if (kt > MaxKilotons) kt = MaxKilotons;
            MeteoroidKind kind = uKind < 0.90 ? MeteoroidKind.Stony : uKind < 0.95 ? MeteoroidKind.Iron : MeteoroidKind.Icy;
            double speed = kind == MeteoroidKind.Icy ? 25_000.0 + 40_000.0 * uSpeed : 11_200.0 + 30_000.0 * Math.Pow(uSpeed, 2.5);
            double angle = Math.Asin(Math.Sqrt(Math.Min(1.0, Math.Max(0.0, uAngle)))) * 180.0 / Math.PI;
            return WithEnergy(kt, kind, speed, angle);
        }

        /// <summary>The meteoroid of a kind, speed and angle that carries <paramref name="kilotons"/>.</summary>
        public static Meteoroid WithEnergy(double kilotons, MeteoroidKind kind, double speedMs, double angleDeg)
        {
            double mass = 2.0 * kilotons * MeteorPhysics.JoulesPerKiloton / (speedMs * speedMs);
            double diameter = Math.Pow(6.0 * mass / (Math.PI * MeteorPhysics.Density(kind)), 1.0 / 3.0);
            return new Meteoroid { DiameterM = (float)diameter, Kind = kind, SpeedMs = (float)speedMs, AngleDeg = (float)Math.Max(5.0, angleDeg) }.Quantised();
        }

        /// <summary>
        /// The chance, per ten thousand, that a body of this size is seen
        /// coming: none under 5 m, almost all from 140 m (the surveys'
        /// target), in between with the logarithm of the size.
        /// </summary>
        public static int DetectionPer10000(double diameterM)
        {
            if (diameterM <= 5.0) return 0;
            if (diameterM >= 140.0) return 9_900;
            double t = Math.Log(diameterM / 5.0) / Math.Log(140.0 / 5.0);
            return (int)Math.Round(9_900.0 * t);
        }

        /// <summary>
        /// The warning a body seen coming gives, hours: from half a day for a
        /// small one (2008 TC3 was seen 19 hours out) to a month for the
        /// largest (they are known years ahead; the game warns a month
        /// before), longer the larger, plus a share drawn from <paramref name="u"/>.
        /// </summary>
        public static int WarningHours(double diameterM, double u)
        {
            double t = diameterM <= 5.0 ? 0.0 : diameterM >= 140.0 ? 1.0 : Math.Log(diameterM / 5.0) / Math.Log(140.0 / 5.0);
            double hours = 12.0 * Math.Pow(60.0, t);      // 12 h to 720 h (30 days)
            return Math.Max(1, (int)Math.Round(hours * (0.5 + Math.Min(1.0, Math.Max(0.0, u)))));
        }

        /// <summary>How far the predicted point may be from where it will strike, metres, with this long to go: 30 km a week out, 300 m in its last hour.</summary>
        public static double ErrorM(double hoursLeft) => Math.Max(300.0, Math.Min(30_000.0, 300.0 + hoursLeft * 178.6));
    }

    /// <summary>What a meteor does to one building (<see cref="MeteorStrike.HitAt"/>).</summary>
    public struct MeteorHit
    {
        public MeteorDamage Damage;

        /// <summary>The blow for the damage model (#360), thousandths of the building ruined.</summary>
        public int SeverityPermille;

        /// <summary>The fireball sets it on fire.</summary>
        public bool Ignites;

        /// <summary>Of the people in it who did not leave, how many in ten thousand die, and of those who live how many are hurt.</summary>
        public int DeathsPer10000, InjuredPer10000;
    }

    /// <summary>
    /// One meteor's own state (issue #355), the <see cref="Disaster.Data"/>
    /// of a <see cref="MeteorKind"/> disaster: the body, whether the sky
    /// surveys saw it coming, which way the first predictions were off, the
    /// evacuation ordered for it, and, once it struck, how it ended.
    /// </summary>
    public sealed class MeteorStrike
    {
        /// <summary>The format of <see cref="Write"/>.</summary>
        public const byte DataVersion = 1;

        public Meteoroid Body;

        /// <summary>Seen coming: the city is warned when it is scheduled, the lead time ahead.</summary>
        public bool Seen;

        /// <summary>Direction (unit) the predictions are off in; the offset shrinks as it nears (<see cref="PredictedAt"/>).</summary>
        public float AimDx = 1f, AimDz;

        /// <summary>The evacuation zone ordered for it (#358), or -1.</summary>
        public int EvacuationZoneId = -1;

        /// <summary>The simulation has posted its warning (and ordered the evacuation).</summary>
        public bool Announced;

        /// <summary>The simulation has applied its impact: the crater, the damage, the fires, the dead.</summary>
        public bool Applied;

        // ---- once it struck
        public bool Struck, Airburst;
        public float BurstAltitudeM, EnergyKt, CraterDiameterM;

        /// <summary>Buildings it set on fire.</summary>
        public int Fires;

        // Worked out from the body once (the damage asks for every building); not saved.
        Meteoroid m_For;
        bool m_Worked;
        MeteorEntry m_Entry;
        MeteorCrater m_Crater;

        void Work()
        {
            if (m_Worked && m_For.DiameterM == Body.DiameterM && m_For.Kind == Body.Kind && m_For.SpeedMs == Body.SpeedMs && m_For.AngleDeg == Body.AngleDeg) return;
            m_For = Body;
            m_Entry = MeteorPhysics.Entry(Body);
            m_Crater = MeteorPhysics.Crater(Body, m_Entry);
            m_Worked = true;
        }

        public MeteorEntry Entry
        {
            get
            {
                Work();
                return m_Entry;
            }
        }

        public MeteorCrater Crater
        {
            get
            {
                Work();
                return m_Crater;
            }
        }

        /// <summary>How far from ground zero it damages buildings heavily or sets them on fire, metres, with the last hour's uncertainty on top.</summary>
        public double DangerRadiusM
        {
            get
            {
                MeteorEntry e = Entry;
                double reach = Math.Max(MeteorPhysics.RadiusOf(e, Crater, MeteorDamage.Heavy), MeteorPhysics.FireRadius(e));
                return reach + MeteorOdds.ErrorM(0);
            }
        }

        /// <summary>How far from ground zero it breaks windows, metres.</summary>
        public double WindowsRadiusM => MeteorPhysics.RadiusOf(Entry, Crater, MeteorDamage.Windows);

        /// <summary>
        /// Where it is predicted to strike with this many hours to go, given
        /// where it will (<paramref name="x"/>, <paramref name="z"/>): off by
        /// half the prediction's error along <see cref="AimDx"/>, closing in;
        /// a circle of the error round it always holds the true point.
        /// </summary>
        public (double x, double z) PredictedAt(float x, float z, double hoursLeft)
        {
            double off = MeteorOdds.ErrorM(hoursLeft) * 0.5;
            return (x + AimDx * off, z + AimDz * off);
        }

        /// <summary>What it does to a building at a distance from ground zero (the crater's centre, or the point under the burst).</summary>
        public MeteorHit HitAt(double distanceM)
        {
            MeteorEntry e = Entry;
            MeteorDamage d = MeteorPhysics.Damage(e, Crater, distanceM);
            return new MeteorHit
            {
                Damage = d,
                SeverityPermille = MeteorPhysics.ConditionLossPermille(d),
                Ignites = d != MeteorDamage.Destroyed && MeteorPhysics.Ignites(e, distanceM),
                DeathsPer10000 = MeteorPhysics.DeathsPer10000(d),
                InjuredPer10000 = MeteorPhysics.InjuredPer10000(d),
            };
        }

        /// <summary>
        /// What the crater and its ejecta do to the ground at a distance, for
        /// roads and tracks (the shock wave hardly hurts them): destroyed in
        /// the crater and under a metre of ejecta, closed under a tenth of one.
        /// </summary>
        public int GroundHitPermille(double distanceM)
        {
            MeteorCrater c = Crater;
            if (c.None) return 0;
            if (distanceM <= c.RadiusM) return 1000;
            double ejecta = MeteorPhysics.EjectaM(c, distanceM);
            return ejecta >= MeteorPhysics.BuriedM ? 1000 : ejecta >= MeteorPhysics.HeavyEjectaM ? 450 : 0;
        }

        /// <summary>How far from ground zero it does anything at all, metres: the broken windows, the fires, the ejecta.</summary>
        public double ReachM
        {
            get
            {
                MeteorCrater c = Crater;
                return Math.Max(Math.Max(WindowsRadiusM, MeteorPhysics.FireRadius(Entry)), c.None ? 0.0 : 3.0 * c.RadiusM);
            }
        }

        /// <summary>Fills in how it ended (at the impact).</summary>
        public void Strike()
        {
            MeteorEntry e = Entry;
            Struck = true;
            Airburst = e.Airburst;
            BurstAltitudeM = (float)Math.Round(e.BurstAltitudeM);
            EnergyKt = (float)e.EnergyKt;
            CraterDiameterM = (float)Math.Round(MeteorPhysics.Crater(Body, e).DiameterM, 1);
        }

        public void Write(BinaryWriter w)
        {
            w.Write(DataVersion);
            w.Write(Body.DiameterM);
            w.Write((byte)Body.Kind);
            w.Write(Body.SpeedMs);
            w.Write(Body.AngleDeg);
            w.Write(Seen);
            w.Write(AimDx);
            w.Write(AimDz);
            w.Write(EvacuationZoneId);
            w.Write(Announced);
            w.Write(Applied);
            w.Write(Struck);
            w.Write(Airburst);
            w.Write(BurstAltitudeM);
            w.Write(EnergyKt);
            w.Write(CraterDiameterM);
            w.Write(Fires);
        }

        public static MeteorStrike Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version < 1 || version > DataVersion) throw new InvalidDataException($"Unknown meteor format {version}.");
            return new MeteorStrike
            {
                Body = new Meteoroid { DiameterM = r.ReadSingle(), Kind = (MeteoroidKind)r.ReadByte(), SpeedMs = r.ReadSingle(), AngleDeg = r.ReadSingle() },
                Seen = r.ReadBoolean(),
                AimDx = r.ReadSingle(),
                AimDz = r.ReadSingle(),
                EvacuationZoneId = r.ReadInt32(),
                Announced = r.ReadBoolean(),
                Applied = r.ReadBoolean(),
                Struck = r.ReadBoolean(),
                Airburst = r.ReadBoolean(),
                BurstAltitudeM = r.ReadSingle(),
                EnergyKt = r.ReadSingle(),
                CraterDiameterM = r.ReadSingle(),
                Fires = r.ReadInt32(),
            };
        }
    }

    /// <summary>
    /// The meteor as a disaster (issue #355, docs/design/DISASTERS.md
    /// "Meteor"). Realistic and extremely rare: its rate is the map's share
    /// of the Earth's (<see cref="MeteorOdds.YearlyRate"/>), anywhere on the
    /// map. Severity is the energy on a logarithmic scale, from
    /// <see cref="MeteorOdds.MinKilotons"/> (0) to <see cref="MeteorOdds.MaxKilotons"/>
    /// (1), drawn by the Brown power law. When scheduled it draws its body
    /// (kind, speed, angle at that energy) and whether the sky surveys see it
    /// coming: a seen one warns the city at once (<see cref="DisasterScheduler.Warn"/>)
    /// and strikes the lead time of its size later, while the simulation
    /// posts the warning and orders the evacuation; an unseen one (all small
    /// ones) strikes unannounced at the end of the same lead. At the impact
    /// the simulation digs the crater, damages and sets fire to buildings and
    /// counts the dead (<c>Simulation.Disasters.MeteorSystem</c>, from the
    /// flags on <see cref="MeteorStrike"/>).
    /// </summary>
    public sealed class MeteorKind : DisasterKind
    {
        /// <summary>Salt of the stream its body is drawn from.</summary>
        const uint BodySalt = 0x4D455452u; // "METR"

        public override string Id => DisasterIds.Meteor;

        public override string Name => Translations.Mark("Meteor");

        public override DisasterHazard Hazards => DisasterHazard.Impact | DisasterHazard.Shaking | DisasterHazard.Fire;

        /// <summary>Over a 20 km square, about once in 350 000 years; <see cref="RateAt"/> works it out for the map.</summary>
        public override double YearlyRate => MeteorOdds.YearlyRate(400e6);

        public override double RateAt(DisasterSite site)
        {
            if (site == null) return YearlyRate;
            double area = Math.Max(0.0, (double)site.MaxX - site.MinX) * Math.Max(0.0, (double)site.MaxZ - site.MinZ);
            return MeteorOdds.YearlyRate(area);
        }

        public override bool PostsOwnNotices => true;

        /// <summary>The dead and hurt are drawn per person at home (issue #580, <c>MeteorSystem</c>).</summary>
        public override bool CountsOwnCasualties => true;

        /// <summary>The energy of a severity, kilotonnes: ten to the power of nine times the severity, from one kilotonne.</summary>
        public static double KilotonsOf(double severity) =>
            MeteorOdds.MinKilotons * Math.Pow(MeteorOdds.MaxKilotons / MeteorOdds.MinKilotons, Clamp01(severity));

        /// <summary>The severity of an energy in kilotonnes.</summary>
        public static double SeverityOf(double kilotons) =>
            Clamp01(Math.Log(Math.Max(kilotons, MeteorOdds.MinKilotons) / MeteorOdds.MinKilotons) / Math.Log(MeteorOdds.MaxKilotons / MeteorOdds.MinKilotons));

        /// <summary>A typical body of a severity (stony, 17 km/s, 45°), for the timings drawn before the body is.</summary>
        public static Meteoroid TypicalBody(double severity) => MeteorOdds.WithEnergy(KilotonsOf(severity), MeteoroidKind.Stony, 17_000, 45);

        public override double DrawSeverity(ref DisasterRandom random)
        {
            double u = random.NextDouble();
            return SeverityOf(MeteorOdds.MinKilotons * Math.Pow(Math.Max(1e-12, 1.0 - u), -1.0 / 0.9));
        }

        /// <summary>The warning a body of this size gets if it is seen (0 for those too small to be seen at all).</summary>
        public override long LeadTimeMs(double severity)
        {
            double d = TypicalBody(severity).DiameterM;
            return MeteorOdds.DetectionPer10000(d) <= 0 ? 0 : MeteorOdds.WarningHours(d, 0.5) * DisasterTime.Hour;
        }

        /// <summary>The fall itself: a minute.</summary>
        public override long ImpactMs(double severity) => DisasterTime.Minute;

        /// <summary>The fires, the search and the clearing: a fortnight.</summary>
        public override long AftermathMs(double severity) => 14 * DisasterTime.Day;

        public override float RadiusM(double severity) => (float)Math.Max(100.0, new MeteorStrike { Body = TypicalBody(severity) }.DangerRadiusM);

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            DisasterRandom r = ctx.Random(d, BodySalt);
            d.Data = Draw(d.Severity, d.ImpactMs - d.ScheduledMs, ref r);
            var strike = (MeteorStrike)d.Data;
            d.Place.RadiusM = (float)Math.Max(100.0, strike.DangerRadiusM);

            // The sky surveys saw it: the city knows at once (no city sensor sees a meteor).
            if (strike.Seen) ctx.Scheduler?.Warn(d, ctx.NowMs);
        }

        /// <summary>
        /// The body of a severity and whether it is seen, from a stream: its
        /// kind (ninety in a hundred stony), speed and angle, the energy the
        /// severity says; seen with the chance of its size when it has a
        /// warning phase (<paramref name="leadMs"/> above 0).
        /// </summary>
        public static MeteorStrike Draw(double severity, long leadMs, ref DisasterRandom r)
        {
            double uKind = r.NextDouble(), uSpeed = r.NextDouble(), uAngle = r.NextDouble(), uSeen = r.NextDouble(), uAim = r.NextDouble();
            MeteoroidKind kind = uKind < 0.90 ? MeteoroidKind.Stony : uKind < 0.95 ? MeteoroidKind.Iron : MeteoroidKind.Icy;
            Meteoroid shape = MeteorOdds.Draw(0.0, uKind, uSpeed, uAngle);
            Meteoroid body = MeteorOdds.WithEnergy(KilotonsOf(severity), kind, shape.SpeedMs, shape.AngleDeg);
            double heading = uAim * 2.0 * Math.PI;
            return new MeteorStrike
            {
                Body = body,
                Seen = leadMs > 0 && uSeen * 10_000.0 < MeteorOdds.DetectionPer10000(body.DiameterM),
                AimDx = (float)Math.Round(Math.Cos(heading), 4),
                AimDz = (float)Math.Round(Math.Sin(heading), 4),
            };
        }

        /// <summary>The meteor's own state of a disaster, or null.</summary>
        public static MeteorStrike Of(Disaster d) => d?.Data as MeteorStrike;

        public override void OnImpact(Disaster d, DisasterContext ctx) => Of(d)?.Strike();

        /// <summary>While it strikes: 1 where it destroys, ¾ heavy damage, ½ moderate, ¼ broken windows; 0 before and after.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs)
        {
            MeteorStrike s = Of(d);
            if (s == null || d.Phase != DisasterPhase.Impact) return 0f;
            double dx = x - d.Place.X, dz = z - d.Place.Z;
            return (int)s.HitAt(Math.Sqrt(dx * dx + dz * dz)).Damage / 4f;
        }

        public override void WriteData(Disaster d, BinaryWriter w) => Of(d)?.Write(w);

        public override void ReadData(Disaster d, BinaryReader r, int length)
        {
            if (length > 0) d.Data = MeteorStrike.Read(r);
        }
    }
}
