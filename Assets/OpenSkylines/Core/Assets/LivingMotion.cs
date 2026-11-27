using System;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// The arithmetic of two living animations (docs/ASSETS.md, "Animation
    /// keys in asset.toml"): trees swaying in the wind and a fountain's jet.
    /// Pure functions of the drivers' values (<see cref="AnimationInputs"/>),
    /// the movement clock and where a thing stands, never of chance, so every
    /// player sees the same; the views (Presentation/Assets) turn them into
    /// matrices and drops.
    /// </summary>
    public static class LivingMotion
    {
        /// <summary>
        /// The part name a tree sways as when its asset declares no parts of
        /// its own: the whole model, bending from its base. A tree's model may
        /// instead declare <c>parts = ["crown:wind"]</c> to sway only its crown.
        /// </summary>
        public const string TreePart = "tree";

        /// <summary>Lucide icons that make a prop a tree (with an id that is <c>tree</c> or starts <c>tree-</c>).</summary>
        static readonly string[] s_TreeIcons = { "trees", "tree-pine", "tree-deciduous", "tree-palm", "palmtree" };

        /// <summary>Sideways bend at a gale, steady, in metres per metre of height (a 16 m tree leans 0.5 m).</summary>
        public const double MaxLean = 0.03;

        /// <summary>The to-and-fro at a gale, metres per metre of height either side of the lean.</summary>
        public const double MaxSway = 0.022;

        /// <summary>How fast a gust crosses the city, m/s: trees downwind move a moment after those upwind.</summary>
        public const double GustSpeed = 7.0;

        /// <summary>
        /// Whether an asset sways as a whole tree in the wind: a prop whose id
        /// is <c>tree</c> or starts <c>tree-</c>, or whose icon is a tree,
        /// and that declares no [animation] parts of its own (those say what
        /// moves instead).
        /// </summary>
        public static bool SwaysAsTree(AssetDefinition asset)
        {
            if (asset == null || asset.Type != BuildingType.Prop) return false;
            if (asset.Animation != null && asset.Animation.Parts.Count > 0) return false;
            if (AssetAnimation.NodeMatches(asset.Id, TreePart)) return true;
            string icon = asset.Icon?.Trim().ToLowerInvariant() ?? string.Empty;
            return Array.IndexOf(s_TreeIcons, icon) >= 0;
        }

        /// <summary>
        /// How a tree bends at this moment, as a shear: metres sideways per
        /// metre of height, <paramref name="along"/> the wind and
        /// <paramref name="across"/> it. Still in a calm; a gentle to-and-fro
        /// in a breeze; a steady lean with a stronger sway in a gale. Slow
        /// gusts swell and fade the motion. <paramref name="seconds"/> is the
        /// movement clock less this tree's <see cref="GustDelay"/>.
        /// </summary>
        public static void Sway(float wind, double seconds, out double along, out double across)
        {
            along = across = 0;
            if (!(wind > 0f)) return;
            double w = Math.Min(1.0, wind);
            double gust = 0.65 + 0.35 * Math.Sin(2 * Math.PI * 0.09 * seconds);
            along = gust * (w * w * MaxLean + w * MaxSway * Math.Sin(2 * Math.PI * 0.45 * seconds));
            across = gust * w * MaxSway * 0.35 * Math.Sin(2 * Math.PI * 0.31 * seconds + 1.7);
        }

        /// <summary>
        /// How long after the city's clock a tree at (x, z) feels the same
        /// gust, in seconds: gusts travel downwind at <see cref="GustSpeed"/>
        /// (<paramref name="toX"/>, <paramref name="toZ"/>: the direction the
        /// wind blows towards, unit length), and each tree has a little
        /// delay of its own from where it stands so neighbours do not move in
        /// step. Subtract it from the clock before <see cref="Sway"/>.
        /// </summary>
        public static double GustDelay(double x, double z, double toX, double toZ)
        {
            double downwind = x * toX + z * toZ;
            return downwind / GustSpeed + 2.5 * Jitter(x, z);
        }

        /// <summary>A fixed number from 0 to 1 for a spot on the map (half-metre cells), the same on every machine.</summary>
        public static double Jitter(double x, double z)
        {
            unchecked
            {
                uint h = (uint)(int)Math.Floor(x * 2.0) * 0x9E3779B1u ^ (uint)(int)Math.Floor(z * 2.0) * 0x85EBCA77u;
                h ^= h >> 15;
                h *= 0x2C1B3C6Du;
                h ^= h >> 12;
                h *= 0x297A2D39u;
                h ^= h >> 15;
                return h / 4294967296.0;
            }
        }

        /// <summary>The wind's direction of travel, unit (x, z) in the game's axes (+Z north, +X east), from the bearing it blows from (0 = a north wind, 270 = a west wind).</summary>
        public static void BlowingTowards(double fromDegrees, out double toX, out double toZ)
        {
            double r = fromDegrees * Math.PI / 180.0;
            toX = -Math.Sin(r);
            toZ = -Math.Cos(r);
        }

        /// <summary>Drops in one fountain jet at full strength.</summary>
        public const int JetDrops = 48;

        /// <summary>How high a jet throws its water at full strength, metres above its nozzle.</summary>
        public const double JetHeight = 1.8;

        /// <summary>How far below its nozzle a jet's water lands (in the bowl or the basin), metres.</summary>
        public const double JetFall = 0.9;

        /// <summary>How far a gale blows the water sideways, m/s² while it falls.</summary>
        public const double WindPush = 2.5;

        const double Gravity = 9.81;
        const double GoldenAngle = 2.399963229728653;
        const double GoldenFraction = 0.6180339887498949;

        /// <summary>How many of a jet's drops are in the air at this strength (0 to 1): none when off, all at full.</summary>
        public static int JetDropCount(float strength) =>
            !(strength > 0f) ? 0 : (int)Math.Ceiling(JetDrops * Math.Min(1f, strength));

        /// <summary>
        /// Where drop <paramref name="i"/> of a fountain's jet is, metres from
        /// its nozzle (x east, y up, z north), at this moment: thrown up to
        /// a height that grows with the jet's strength (its driver's value,
        /// easing at opening and closing), spreading in a ring and falling
        /// back <see cref="JetFall"/> below the nozzle, pushed downwind by
        /// the wind. Each drop is on its own phase of the same arc, so the
        /// jet is a steady stream.
        /// </summary>
        public static void JetDrop(int i, double seconds, float strength, float wind, double toX, double toZ, out double x, out double y, out double z)
        {
            double s = Math.Max(0.0, Math.Min(1.0, strength));
            double height = JetHeight * (0.25 + 0.75 * s);
            double up = Math.Sqrt(2 * Gravity * height);
            double flight = (up + Math.Sqrt(up * up + 2 * Gravity * JetFall)) / Gravity;
            double phase = seconds / flight + i * GoldenFraction;
            double t = (phase - Math.Floor(phase)) * flight;
            double reach = 0.35 + 0.65 * s;
            double angle = i * GoldenAngle;
            double outward = reach / flight * t;
            double push = 0.5 * WindPush * Math.Max(0.0, Math.Min(1.0, wind)) * t * t;
            x = Math.Cos(angle) * outward + toX * push;
            z = Math.Sin(angle) * outward + toZ * push;
            y = up * t - 0.5 * Gravity * t * t;
        }
    }
}
