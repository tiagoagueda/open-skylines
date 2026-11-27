using System;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// What leisure coverage (parks, squares, playgrounds: issue #294) does for
    /// the homes it serves, besides sending their leisure trips there. Read by
    /// <c>ServiceCityLife</c>: a share of the <c>leisure</c> points adds to
    /// quality of life (and so to satisfaction and migration), and a share to
    /// health, for an active life outdoors. Integer arithmetic, so the same
    /// everywhere. See docs/design/SERVICES.md.
    /// </summary>
    public static class LeisureEffects
    {
        /// <summary>Share of the leisure points added to quality of life.</summary>
        public const int QualityPercent = 10;

        /// <summary>Share of the leisure points added to healthcare access (the health people tend towards).</summary>
        public const int HealthPercent = 15;

        /// <summary>Quality of life points leisure adds: 0 to 10.</summary>
        public static int QualityBonus(int leisurePoints) => Clamp(leisurePoints) * QualityPercent / 100;

        /// <summary>Health points leisure adds to healthcare access: 0 to 15.</summary>
        public static int HealthBonus(int leisurePoints) => Clamp(leisurePoints) * HealthPercent / 100;

        static int Clamp(int points) => Math.Max(0, Math.Min(100, points));
    }
}
