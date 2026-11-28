using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// How a dig below the water table is kept dry (issue #572): the player's
    /// choice for the works they place (an underground mall), the game's own
    /// for basements and other works (<see cref="Auto"/>). Part of the save
    /// format: append only.
    /// </summary>
    public enum GroundMitigation : byte
    {
        /// <summary>What the ground calls for: pumped open, inside a diaphragm wall deep in permeable ground (<see cref="GroundMitigations.NeedsWall"/>).</summary>
        Auto = 0,

        /// <summary>
        /// Pumped open, never walled: the cheapest, but in sand or gravel it
        /// draws a lot of water and lowers the table (and sinks soft ground) far around.
        /// </summary>
        Dewatering = 1,

        /// <summary>A diaphragm wall around the dig cuts the inflow to a tenth, so the table around hardly moves; dearer.</summary>
        DiaphragmWall = 2,

        /// <summary>
        /// Pumped open, but most of what is pumped goes back into the ground
        /// through recharge wells around the dig (<see cref="GroundMitigations.RechargePermille"/>),
        /// so the table and the soft ground around stay where they were.
        /// </summary>
        RechargeWells = 3,

        /// <summary>
        /// A tanked box: dug as <see cref="Auto"/>, then sealed watertight, so
        /// once finished nothing seeps in, it needs no sump pumps and does not
        /// flood when the power goes or the table rises.
        /// </summary>
        Tanked = 4,
    }

    /// <summary>What each <see cref="GroundMitigation"/> does and costs (issue #572). Pure.</summary>
    public static class GroundMitigations
    {
        /// <summary>Share of the pumped water recharge wells put back into the ground, thousandths.</summary>
        public const int RechargePermille = 800;

        /// <summary>Price on top of the works, basis points of their build price, when the dig goes below the water table.</summary>
        public const int WallPremiumBp = 1_500, RechargePremiumBp = 800, TankedPremiumBp = 1_000;

        /// <summary>The highest value a saved or sent mitigation may hold.</summary>
        public const GroundMitigation Last = GroundMitigation.Tanked;

        /// <summary>Whether a byte read from a save or a peer is a mitigation this game knows.</summary>
        public static bool IsKnown(GroundMitigation m) => m >= GroundMitigation.Auto && m <= Last;

        /// <summary>
        /// True when a dig this far below the table (millimetres) in ground
        /// this permeable (mm a day) is walled under <see cref="GroundMitigation.Auto"/>:
        /// more than 3 m into ground of 1 m a day or more.
        /// </summary>
        public static bool NeedsWall(long wetDepthMm, int conductivityMmPerDay) =>
            wetDepthMm > 3_000 && conductivityMmPerDay >= 1_000;

        /// <summary>Whether the dig is walled under <paramref name="m"/> (bored tunnels are lined, so walled, whatever the choice).</summary>
        public static bool Walled(GroundMitigation m, long wetDepthMm, int conductivityMmPerDay) => m switch
        {
            GroundMitigation.Dewatering => false,
            GroundMitigation.RechargeWells => false,
            GroundMitigation.DiaphragmWall => true,
            _ => NeedsWall(wetDepthMm, conductivityMmPerDay),
        };

        /// <summary>Share of what is pumped that reaches the groundwater as a withdrawal, thousandths (recharge wells give most back).</summary>
        public static int NetDrawPermille(GroundMitigation m) => m == GroundMitigation.RechargeWells ? 1000 - RechargePermille : 1000;

        /// <summary>Whether a finished work lets water seep in (a tanked box does not).</summary>
        public static bool Seeps(GroundMitigation m) => m != GroundMitigation.Tanked;

        /// <summary>
        /// What the choice adds to the works' price, basis points of it: nothing
        /// when the dig stays above the table; for <see cref="GroundMitigation.Auto"/>
        /// the wall when the ground calls for one.
        /// </summary>
        public static int PremiumBp(GroundMitigation m, long wetDepthMm, int conductivityMmPerDay)
        {
            if (wetDepthMm <= 0)
            {
                return 0;
            }

            return m switch
            {
                GroundMitigation.Dewatering => 0,
                GroundMitigation.DiaphragmWall => WallPremiumBp,
                GroundMitigation.RechargeWells => RechargePremiumBp,
                GroundMitigation.Tanked => TankedPremiumBp + (NeedsWall(wetDepthMm, conductivityMmPerDay) ? WallPremiumBp : 0),
                _ => NeedsWall(wetDepthMm, conductivityMmPerDay) ? WallPremiumBp : 0,
            };
        }

        /// <summary>The works' price with the choice's premium, cents.</summary>
        public static long WithPremium(long buildCents, GroundMitigation m, long wetDepthMm, int conductivityMmPerDay) =>
            Math.Max(0, buildCents) * (10_000 + PremiumBp(m, wetDepthMm, conductivityMmPerDay)) / 10_000;

        /// <summary>English name, translated when shown.</summary>
        public static string Name(GroundMitigation m) => m switch
        {
            GroundMitigation.Dewatering => Translations.Mark("Pumped open (dewatering)"),
            GroundMitigation.DiaphragmWall => Translations.Mark("Diaphragm wall"),
            GroundMitigation.RechargeWells => Translations.Mark("Recharge wells"),
            GroundMitigation.Tanked => Translations.Mark("Tanked basement"),
            _ => Translations.Mark("As the ground needs"),
        };
    }
}
