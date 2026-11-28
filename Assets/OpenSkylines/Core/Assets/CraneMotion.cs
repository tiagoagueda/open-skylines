using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>The moving parts of a port crane, by their glTF node's name (Tools/assets/infra.py).</summary>
    public enum CranePart : byte
    {
        None,

        /// <summary><c>boom</c>: a container crane's boom, hinged at the waterside legs, drawn level over the berth; raised when idle.</summary>
        Boom,

        /// <summary><c>trolley</c>: runs along the boom and its backreach, carrying the cab and the spreader.</summary>
        Trolley,

        /// <summary><c>slew</c>: a harbour crane's superstructure, turning about the vertical through its origin.</summary>
        Slew,

        /// <summary><c>jib</c>: a harbour crane's jib, luffing about its foot (inside the slew).</summary>
        Jib,
    }

    /// <summary>
    /// How port cranes work (issue #390, docs/ASSETS.md "Port cranes"): the
    /// boom, trolley, slew and jib as pure functions of how hard the crane is
    /// working (0 idle to 1 working a ship: its <c>use</c> driver, eased with
    /// <see cref="Ease"/>), the movement clock and a phase of its own from
    /// where it stands, never of chance, so every player sees the same.
    ///
    /// <para>A container crane lowers its boom (raised 80° when idle) as
    /// work starts, and only once it is down does the trolley run: out over
    /// the ship to a row across its beam, a pause to pick the box up, back
    /// over a lane under the portal, a pause to set it down, every cycle a
    /// different row and lane. At the end of work the trolley parks behind
    /// the hinge, on the fixed backreach, before the boom rises again. A
    /// harbour crane slews between the ship (its jib out over the hold) and
    /// the quay behind it (the jib luffed in), and when idle parks with its
    /// jib raised along the quay.</para>
    ///
    /// <para>The geometry is that of the base game's cranes
    /// (core.europe-ports): the boom is modelled level, the trolley
    /// <see cref="TrolleyDrawnAt"/> along it, the jib at
    /// <see cref="JibDrawnDegrees"/>. Presentation turns these into matrices
    /// (Presentation/Assets/CraneParts.cs); nothing here is saved.</para>
    /// </summary>
    public static class CraneMotion
    {
        /// <summary>A container crane's boom when idle, degrees above level.</summary>
        public const double BoomRaisedDegrees = 80.0;

        /// <summary>Where the model draws the trolley, metres along the boom from its hinge.</summary>
        public const double TrolleyDrawnAt = 18.0;

        /// <summary>Where the trolley parks while the boom is raised: behind the hinge, on the fixed backreach.</summary>
        public const double TrolleyParked = -6.0;

        /// <summary>The rows over a moored feeder the trolley works, metres along the boom from its hinge (nearest, furthest).</summary>
        public const double ShipNear = 6.0, ShipFar = 30.0;

        /// <summary>The lanes under the portal it sets boxes down on (nearest, furthest behind the hinge).</summary>
        public const double LaneNear = -8.0, LaneFar = -24.0;

        /// <summary>One container move, out and back, in seconds of the movement clock (about 50 moves an hour).</summary>
        public const double ContainerCycleSeconds = 72.0;

        /// <summary>The angle the model draws the jib at, degrees above level.</summary>
        public const double JibDrawnDegrees = 50.0;

        /// <summary>A harbour crane's jib when idle (raised), and its lowest working angle.</summary>
        public const double JibParkedDegrees = 80.0, JibLowestDegrees = 15.0;

        /// <summary>The slew when idle: the jib along the quay, clear of the berth.</summary>
        public const double SlewParkedDegrees = 90.0;

        /// <summary>One lift, ship to quay and back, in seconds of the movement clock.</summary>
        public const double HarbourCycleSeconds = 90.0;

        /// <summary>Seconds of the movement clock a crane takes to go from idle to full work or back (the boom lowering, then the trolley starting).</summary>
        public const double WorkEaseSeconds = 40.0;

        /// <summary>The crane part a glTF node is (<c>boom</c> also matches <c>boom.001</c>); None for any other.</summary>
        public static CranePart PartOf(string node)
        {
            if (AssetAnimation.NodeMatches(node, "boom")) return CranePart.Boom;
            if (AssetAnimation.NodeMatches(node, "trolley")) return CranePart.Trolley;
            if (AssetAnimation.NodeMatches(node, "slew")) return CranePart.Slew;
            if (AssetAnimation.NodeMatches(node, "jib")) return CranePart.Jib;
            return CranePart.None;
        }

        /// <summary>A crane's own phase, 0 to 1, from where it stands, so the cranes along a quay do not move in step.</summary>
        public static double PhaseAt(double x, double z) => LivingMotion.Jitter(x, z);

        /// <summary>
        /// Moves how hard a crane works towards <paramref name="target"/> over
        /// <paramref name="seconds"/> of the movement clock, at most the whole
        /// way in <see cref="WorkEaseSeconds"/>, so a ship arriving or leaving
        /// lowers or raises the boom smoothly; still while paused.
        /// </summary>
        public static float Ease(float current, float target, double seconds)
        {
            current = Clamp01(current);
            target = Clamp01(target);
            if (!(seconds > 0)) return current;
            double step = seconds / WorkEaseSeconds;
            if (Math.Abs(target - current) <= step) return target;
            return (float)(current + Math.Sign(target - current) * step);
        }

        /// <summary>
        /// A container crane at work <paramref name="work"/> (0 idle to 1) at
        /// <paramref name="seconds"/> of the movement clock: its boom's angle,
        /// degrees above level, and where its trolley is, metres along the
        /// boom from the hinge (negative behind it). The boom is down before
        /// the trolley leaves its parking place, and the trolley is parked
        /// whenever the boom is not level.
        /// </summary>
        public static void ContainerCrane(float work, double seconds, double phase, out double boomDegrees, out double trolley)
        {
            double w = Clamp01(work);
            boomDegrees = BoomRaisedDegrees * (1.0 - Smooth(Clamp01(w * 2.0)));
            double running = Smooth(Clamp01(w * 2.0 - 1.0));
            if (running <= 0)
            {
                trolley = TrolleyParked;
                return;
            }

            Cycle(seconds, phase, ContainerCycleSeconds, out long n, out double f);
            int seed = Seed(phase);
            double lane = Lerp(LaneNear, LaneFar, Pick(n, seed, 1));
            double row = Lerp(ShipNear, ShipFar, Pick(n, seed, 2));
            double nextLane = Lerp(LaneNear, LaneFar, Pick(n + 1, seed, 1));
            double at = Along(f, lane, row, nextLane);
            trolley = TrolleyParked + running * (at - TrolleyParked);
        }

        /// <summary>
        /// A harbour crane at work <paramref name="work"/> (0 idle to 1): its
        /// slew, degrees from the jib pointing over the berth (as drawn), and
        /// its jib's angle above level. Working, it swings between a hatch of
        /// the ship (near 0°, the jib well out) and the quay behind (about
        /// 150° to 200°, the jib luffed in); idle, it parks at
        /// <see cref="SlewParkedDegrees"/> with the jib raised.
        /// </summary>
        public static void HarbourCrane(float work, double seconds, double phase, out double slewDegrees, out double jibDegrees)
        {
            double a = Smooth(Clamp01(work));
            if (a <= 0)
            {
                slewDegrees = SlewParkedDegrees;
                jibDegrees = JibParkedDegrees;
                return;
            }

            Cycle(seconds, phase, HarbourCycleSeconds, out long n, out double f);
            int seed = Seed(phase);
            double quaySlew = Lerp(150.0, 200.0, Pick(n, seed, 3)), quayJib = Lerp(55.0, 70.0, Pick(n, seed, 4));
            double shipSlew = Lerp(-20.0, 20.0, Pick(n, seed, 5)), shipJib = Lerp(28.0, 45.0, Pick(n, seed, 6));
            double nextSlew = Lerp(150.0, 200.0, Pick(n + 1, seed, 3)), nextJib = Lerp(55.0, 70.0, Pick(n + 1, seed, 4));
            double slew = Along(f, quaySlew, shipSlew, nextSlew);
            double jib = Along(f, quayJib, shipJib, nextJib);
            slewDegrees = Lerp(SlewParkedDegrees, slew, a);
            jibDegrees = Math.Max(JibLowestDegrees, Lerp(JibParkedDegrees, jib, a));
        }

        /// <summary>
        /// One cycle's path, 0 to 1 through it: a pause at <paramref name="from"/>
        /// (the box set down), the way out to <paramref name="to"/> (the ship),
        /// a pause there (the box picked up), and back to <paramref name="next"/>,
        /// where the next cycle starts, so the path never jumps.
        /// </summary>
        static double Along(double f, double from, double to, double next) =>
            f < 0.525 ? Lerp(from, to, Smooth(Clamp01((f - 0.15) / 0.3))) : Lerp(to, next, Smooth(Clamp01((f - 0.6) / 0.3)));

        /// <summary>Which cycle the crane is in and how far through it; each crane's period is a little its own.</summary>
        static void Cycle(double seconds, double phase, double period, out long n, out double f)
        {
            double t = seconds / (period * (0.9 + 0.2 * phase)) + phase;
            double whole = Math.Floor(t);
            n = (long)whole;
            f = t - whole;
        }

        static int Seed(double phase) => (int)(phase * 1000003.0);

        /// <summary>A fixed number from 0 to 1 for cycle <paramref name="n"/> of a crane, the same on every machine.</summary>
        static double Pick(long n, int seed, int salt)
        {
            unchecked
            {
                ulong h = (ulong)n * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)seed * 0xC2B2AE3D27D4EB4FUL ^ (ulong)salt * 0x165667B19E3779F9UL;
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                h *= 0xC4CEB9FE1A85EC53UL;
                h ^= h >> 33;
                return (h >> 11) / 9007199254740992.0;
            }
        }

        static double Smooth(double x) => x * x * (3.0 - 2.0 * x);
        static double Lerp(double a, double b, double t) => a + (b - a) * t;
        static double Clamp01(double v) => double.IsNaN(v) ? 0.0 : Math.Max(0.0, Math.Min(1.0, v));
        static float Clamp01(float v) => float.IsNaN(v) ? 0f : Math.Max(0f, Math.Min(1f, v));
    }
}
