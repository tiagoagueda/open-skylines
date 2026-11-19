using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Gives rulesets and scenarios the utilities' numbers through
    /// <c>game.stat</c>: <c>power_supplied</c> and <c>water_supplied</c>, the
    /// share of demand met at the last check of the networks (100 % when
    /// nothing is asked for).
    /// </summary>
    public static class UtilityStats
    {
        public static void Register()
        {
            RuleStats.Register("power_supplied", StatUnit.ShareBp, () => Share(UtilityStatus.Power.Served, UtilityStatus.Power.Demand));
            RuleStats.Register("water_supplied", StatUnit.ShareBp, () => Share(UtilityStatus.Water.Served, UtilityStatus.Water.Demand));
        }

        public static long Share(long served, long demand) => demand <= 0 ? 10_000 : System.Math.Min(10_000, served * 10_000 / demand);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Install() => Register();
    }
}
