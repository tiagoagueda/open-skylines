using System;
using OpenSkylines.Core.Networks;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// What a facility with <see cref="OutputProfile.RiverFlow"/> can make
    /// from the river at its own site (issue #393): a water intake may take
    /// a share of the flow (the rest is kept for the river), a small hydro
    /// plant turns the share it diverts into power over a typical head. So a
    /// small stream no longer supplies what a big river does.
    /// </summary>
    public static class RiverIntakes
    {
        /// <summary>Share of a river's flow an abstraction licence allows; the rest stays in the river.</summary>
        public const double WaterTakeShare = 0.3d;

        /// <summary>Share of the flow a run-of-river plant diverts through its turbines.</summary>
        public const double HydroTakeShare = 0.7d;

        /// <summary>Head a small hydro plant works over, metres.</summary>
        public const double HydroHeadM = 15d;

        /// <summary>Turbine and generator efficiency.</summary>
        public const double HydroEfficiency = 0.9d;

        /// <summary>How far from a facility's edge the river it draws on may be, metres.</summary>
        public const float SiteReachM = 150f;

        /// <summary>Flow, m³/s, at which the facility makes its full capacity.</summary>
        public static double FullAtM3s(FacilityType type)
        {
            if (type.Kind == UtilityKind.Power)
            {
                // P = rho g Q H eta, so Q = P / (9810 H eta), over the share diverted.
                return type.Capacity / (9810d * HydroHeadM * HydroEfficiency) / HydroTakeShare;
            }

            // Capacity is millilitres per second.
            return type.Capacity / 1e6d / WaterTakeShare;
        }

        /// <summary>Share of its capacity the facility makes with this flow at its site, thousandths.</summary>
        public static int Permille(FacilityType type, double flowM3s)
        {
            double full = FullAtM3s(type);
            if (full <= 0d || double.IsNaN(flowM3s)) return 1000;
            return (int)Math.Max(0d, Math.Min(1000d, Math.Floor(flowM3s / full * 1000d)));
        }
    }
}
