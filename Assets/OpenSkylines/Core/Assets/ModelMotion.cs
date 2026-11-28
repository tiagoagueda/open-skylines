using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>How a part of a model moves (see <see cref="ModelMotion"/>).</summary>
    public enum PartMotion : byte
    {
        /// <summary>Fixed to the model.</summary>
        None,

        /// <summary>A wheel: turns about its own X axis (the axle) as the vehicle travels.</summary>
        Wheel,

        /// <summary>A door leaf that slides its own width towards -Z (towards the back) to open.</summary>
        DoorMinusZ,

        /// <summary>A door leaf that slides its own width towards +Z (towards the front) to open.</summary>
        DoorPlusZ,

        /// <summary>A walker's left leg (+X): swings about X at the hip as they walk.</summary>
        LegLeft,

        /// <summary>A walker's right leg (-X), in the opposite phase to the left.</summary>
        LegRight,

        /// <summary>A walker's left arm: swings about X at the shoulder, against the left leg.</summary>
        ArmLeft,

        /// <summary>A walker's right arm, against the right leg.</summary>
        ArmRight,

        /// <summary>A cyclist's left leg: rises and falls a little about the hip with the pedal stroke.</summary>
        PedalLeft,

        /// <summary>A cyclist's right leg, half a turn of the cranks from the left.</summary>
        PedalRight,

        /// <summary>A door that rises its own height (a fire station's sectional bay door).</summary>
        DoorPlusY,

        /// <summary>A playground swing: a pendulum about its X axis through its origin (the top bar), while the park is open.</summary>
        Swing,

        /// <summary>A playground roundabout: turns about its Y axis while the park is open.</summary>
        Spin,

        /// <summary>A gate leaf hinged at its origin: turns up to 90° about Y while the place is open.</summary>
        GateLeft,

        /// <summary>The other leaf of a pair, turning the other way.</summary>
        GateRight,

        /// <summary>Sails or blades turning about their Z axis (the shaft) through the hub.</summary>
        Rotor,

        /// <summary>
        /// The walking beam of a beam pump (an oil well's nodding donkey): nods
        /// about its X axis through its origin (the bearing on the samson post),
        /// the horse's head at its -Z end going down as the +Z end goes up, a
        /// few strokes a minute, day and night.
        /// </summary>
        BeamPump,

        /// <summary>The cranks and counterweights of a beam pump: turn about their X axis (the gearbox shaft), one turn a stroke, in step with the beam.</summary>
        PumpCrank,
    }

    /// <summary>
    /// Moving parts of models, by the name of their glTF node: a node called
    /// <c>wheel</c> (or <c>wheel.1</c>, <c>wheel_front</c>...) turns about its
    /// X axis through its origin as the vehicle travels; <c>door+z</c> and
    /// <c>door-z</c> slide by their own depth along Z while the vehicle stands
    /// at a stop with its doors open. People walk: <c>leg-l</c>, <c>leg-r</c>
    /// swing about X at the hip and <c>arm-l</c>, <c>arm-r</c> at the shoulder,
    /// one stride for every <see cref="StrideMetres"/> walked; a cyclist's
    /// <c>pedal-l</c>, <c>pedal-r</c> legs rise and fall with the pedals. Driven
    /// only by simulation state (how far a vehicle or person has gone, how
    /// fast, when it pulled in and when it leaves), so every player sees the
    /// same. Pure maths for the views; see docs/ASSETS.md.
    /// </summary>
    public static class ModelMotion
    {
        /// <summary>Seconds a door takes to open or to close.</summary>
        public const float DoorSeconds = 1.5f;

        /// <summary>Metres walked in one full stride (a step with each foot).</summary>
        public const float StrideMetres = 1.5f;

        /// <summary>How far legs and arms swing forwards and back at a full walking pace, degrees.</summary>
        public const float LegSwingDegrees = 30f, ArmSwingDegrees = 20f;

        /// <summary>Metres a town bicycle goes for one turn of the pedals, and how far a cyclist's legs rise and fall, degrees.</summary>
        public const float PedalStrokeMetres = 4.4f, PedalSwingDegrees = 14f;

        /// <summary>Walking at this speed or faster swings the limbs fully; standing still, not at all (metres a second).</summary>
        public const float FullGaitSpeed = 1.0f;

        /// <summary>The motion a node's name asks for.</summary>
        public static PartMotion FromNodeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return PartMotion.None;
            string n = name.Trim().ToLowerInvariant();
            if (Named(n, "door+z")) return PartMotion.DoorPlusZ;
            if (Named(n, "door-z")) return PartMotion.DoorMinusZ;
            if (Named(n, "wheel")) return PartMotion.Wheel;
            if (Named(n, "leg-l")) return PartMotion.LegLeft;
            if (Named(n, "leg-r")) return PartMotion.LegRight;
            if (Named(n, "arm-l")) return PartMotion.ArmLeft;
            if (Named(n, "arm-r")) return PartMotion.ArmRight;
            if (Named(n, "pedal-l")) return PartMotion.PedalLeft;
            if (Named(n, "pedal-r")) return PartMotion.PedalRight;
            if (Named(n, "door+y")) return PartMotion.DoorPlusY;
            if (Named(n, "swing")) return PartMotion.Swing;
            if (Named(n, "spin")) return PartMotion.Spin;
            if (Named(n, "gate-left")) return PartMotion.GateLeft;
            if (Named(n, "gate-right")) return PartMotion.GateRight;
            if (Named(n, "rotor")) return PartMotion.Rotor;
            if (Named(n, "beam-pump")) return PartMotion.BeamPump;
            if (Named(n, "pump-crank")) return PartMotion.PumpCrank;
            return PartMotion.None;
        }

        /// <summary>The name itself, or the name and a suffix after '.', '_', '-' or ' ' (Blender's wheel.001, wheel_front).</summary>
        static bool Named(string n, string stem) =>
            n == stem || (n.StartsWith(stem, StringComparison.Ordinal) && n.Length > stem.Length && ".-_ ".IndexOf(n[stem.Length]) >= 0);

        /// <summary>
        /// How far a wheel of this radius has turned after rolling this far,
        /// radians in [0, 2π): forward travel turns it forwards.
        /// </summary>
        public static float WheelAngle(double distanceMetres, float radiusMetres)
        {
            if (radiusMetres <= 1e-4f) return 0f;
            double turns = distanceMetres / (2.0 * Math.PI * radiusMetres);
            turns -= Math.Floor(turns);
            return (float)(turns * 2.0 * Math.PI);
        }

        /// <summary>Whether a part swings with walking or pedalling (<see cref="SwingDegrees"/>).</summary>
        public static bool Swings(PartMotion motion) => motion >= PartMotion.LegLeft && motion <= PartMotion.PedalRight;

        /// <summary>How fully a person's limbs swing at this speed, 0 (standing) to 1.</summary>
        public static float Gait(float speedMetresPerSecond) =>
            Math.Max(0f, Math.Min(1f, speedMetresPerSecond / FullGaitSpeed));

        /// <summary>
        /// How far a swinging limb is turned about X, degrees, after walking or
        /// riding <paramref name="travelledMetres"/> at <paramref name="gait"/>
        /// (0 to 1): positive turns the bottom of a hanging limb back. Left and
        /// right are in opposite phase, and each arm swings against the leg on
        /// its side, as people walk.
        /// </summary>
        public static float SwingDegrees(PartMotion motion, double travelledMetres, float gait)
        {
            if (!Swings(motion) || gait <= 0f) return 0f;
            bool pedal = motion == PartMotion.PedalLeft || motion == PartMotion.PedalRight;
            double cycle = travelledMetres / (pedal ? PedalStrokeMetres : StrideMetres);
            cycle -= Math.Floor(cycle);
            float wave = (float)Math.Sin(cycle * 2.0 * Math.PI);
            float amplitude = motion switch
            {
                PartMotion.LegLeft => LegSwingDegrees,
                PartMotion.LegRight => -LegSwingDegrees,
                PartMotion.ArmLeft => -ArmSwingDegrees,
                PartMotion.ArmRight => ArmSwingDegrees,
                PartMotion.PedalLeft => PedalSwingDegrees,
                _ => -PedalSwingDegrees,
            };
            return amplitude * wave * Math.Min(1f, gait);
        }

        /// <summary>Hours a park and its gates are open, local time: from 7:00 until 21:00.</summary>
        public const int OpensAt = 7, ClosesAt = 21;

        /// <summary>A swing's arc either way, degrees, and how long one there-and-back takes, seconds.</summary>
        public const float SwingDegreesMax = 25f, SwingPeriod = 2.6f;

        /// <summary>Seconds a playground roundabout takes for a turn, and a windmill's turns a minute.</summary>
        public const float SpinSeconds = 3.5f, RotorRpm = 12f;

        /// <summary>How far a gate opens, degrees.</summary>
        public const float GateDegrees = 90f;

        /// <summary>A beam pump's strokes a minute, and how far its walking beam nods either way, degrees.</summary>
        public const float PumpStrokesPerMinute = 8f, PumpBeamDegrees = 18f;

        /// <summary>
        /// A beam pump's own phase, 0 to 1, from where its parts stand across
        /// the model (<paramref name="nodeX"/>, metres): the pumps of a wellsite
        /// stand side by side and do not nod in step, while a pump's beam and
        /// cranks, whose nodes share their X, stay together. Rounded to a
        /// quarter metre so float noise in the node's matrix does not change it.
        /// </summary>
        public static double PumpPhase(float nodeX) => LivingMotion.Jitter(Math.Round(nodeX * 4.0) / 4.0 + 0.1, 0.1);

        /// <summary>
        /// A beam pump's part, degrees about its X axis, after
        /// <paramref name="seconds"/> of the movement clock at its own
        /// <paramref name="phase"/> (turns, <see cref="PumpPhase"/>). The beam
        /// nods <see cref="PumpBeamDegrees"/> either way: positive lifts its -Z
        /// end, the horse's head, and lowers the other. The cranks turn a full
        /// turn a stroke; a crank modelled pointing up (+Y) from its shaft
        /// stands level towards +Z when the beam is level and is at the top as
        /// the beam's +Z end is, so the counterweights rise as the head goes
        /// down. Runs day and night; 0 for other parts.
        /// </summary>
        public static float PumpDegrees(PartMotion motion, double seconds, double phase = 0)
        {
            if (motion != PartMotion.BeamPump && motion != PartMotion.PumpCrank) return 0f;
            double turns = seconds * PumpStrokesPerMinute / 60.0 + phase;
            turns -= Math.Floor(turns);
            if (motion == PartMotion.BeamPump) return PumpBeamDegrees * (float)Math.Sin(turns * 2.0 * Math.PI);
            double crank = turns * 360.0 + 90.0;
            return (float)(crank - Math.Floor(crank / 360.0) * 360.0);
        }

        /// <summary>
        /// How open a public place is, 0 to 1, at this calendar time: open from
        /// <see cref="OpensAt"/> to <see cref="ClosesAt"/>, its gates taking a
        /// minute of the calendar to swing.
        /// </summary>
        public static float PlaceOpen(long calendarMs)
        {
            const long minute = 60_000, day = 24 * 60 * minute;
            long ms = ((calendarMs % day) + day) % day;
            float minutes = ms / (float)minute;
            float sinceOpening = minutes - OpensAt * 60f, untilClosing = ClosesAt * 60f - minutes;
            return Math.Max(0f, Math.Min(1f, Math.Min(sinceOpening, untilClosing)));
        }

        /// <summary>
        /// How far a part that turns with time (swings, roundabouts, gates,
        /// sails) is turned, degrees, after <paramref name="seconds"/> of the
        /// movement clock, with the place <paramref name="open"/> (0 to 1).
        /// Swings and roundabouts rest while the place is shut; sails and beam
        /// pumps (at no phase of their own, <see cref="PumpDegrees"/>) turn all
        /// the time; gates follow the opening.
        /// </summary>
        public static float TurnDegrees(PartMotion motion, double seconds, float open)
        {
            switch (motion)
            {
                case PartMotion.Swing:
                {
                    double phase = seconds / SwingPeriod;
                    phase -= Math.Floor(phase);
                    return SwingDegreesMax * (float)Math.Sin(phase * 2.0 * Math.PI) * Math.Max(0f, Math.Min(1f, open));
                }
                case PartMotion.Spin:
                {
                    if (open <= 0f) return 0f;
                    double turns = seconds / SpinSeconds;
                    return (float)((turns - Math.Floor(turns)) * 360.0);
                }
                case PartMotion.Rotor:
                {
                    double turns = seconds * RotorRpm / 60.0;
                    return (float)((turns - Math.Floor(turns)) * 360.0);
                }
                case PartMotion.GateLeft:
                    return GateDegrees * Math.Max(0f, Math.Min(1f, open));
                case PartMotion.GateRight:
                    return -GateDegrees * Math.Max(0f, Math.Min(1f, open));
                case PartMotion.BeamPump:
                case PartMotion.PumpCrank:
                    return PumpDegrees(motion, seconds);
                default:
                    return 0f;
            }
        }

        /// <summary>
        /// Which side of a vehicle a point lies on, as its doors see it: +1 on
        /// its right, -1 on its left, 0 straight ahead or behind. The vehicle
        /// stands at (fx, fz) facing (dx, dz) on the ground; the model's right
        /// is +X in the game (-X in glTF, where a bus's kerb doors are).
        /// </summary>
        public static sbyte SideOf(float fx, float fz, float dx, float dz, float px, float pz)
        {
            // Facing +Z, right is +X: the right of (dx, dz) is (dz, -dx).
            float d = (px - fx) * dz - (pz - fz) * dx;
            return d > 1e-3f ? (sbyte)1 : d < -1e-3f ? (sbyte)-1 : (sbyte)0;
        }

        /// <summary>
        /// The side a train's doors open at a station: its platform is on the
        /// outer side of a double track, away from the other track beside it
        /// (<paramref name="hasOther"/> and the nearest point of that track); a
        /// single track with platforms on both sides opens both (0).
        /// </summary>
        public static sbyte PlatformSide(float fx, float fz, float dx, float dz, bool hasOther, float ox, float oz) =>
            hasOther ? (sbyte)-SideOf(fx, fz, dx, dz, ox, oz) : (sbyte)0;

        /// <summary>
        /// How open the doors are, 0 to 1, for a vehicle that pulled in at
        /// <paramref name="arrivedTick"/> and leaves at <paramref name="leavesTick"/>:
        /// they open over <see cref="DoorSeconds"/> after it stops and are shut
        /// again by the time it leaves. A stop too short for both still opens
        /// them part way.
        /// </summary>
        public static float DoorOpening(ulong nowTick, ulong arrivedTick, ulong leavesTick, int ticksPerSecond)
        {
            if (nowTick < arrivedTick || nowTick >= leavesTick || ticksPerSecond <= 0) return 0f;
            float since = (nowTick - arrivedTick) / (float)ticksPerSecond;
            float until = (leavesTick - nowTick) / (float)ticksPerSecond;
            return Math.Min(1f, Math.Min(since, until) / DoorSeconds);
        }
    }
}
