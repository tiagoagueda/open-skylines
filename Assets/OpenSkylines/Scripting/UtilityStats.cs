using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Gives rulesets and scenarios the utilities' numbers through
    /// <c>game.stat</c>: <c>power_supplied</c> and <c>water_supplied</c>, the
    /// share of demand met, <c>sewage_collected</c> (wastewater carried away)
    /// and <c>sewage_treated</c> (treated rather than spilled), at the last
    /// check of the networks (100 % when there is nothing to measure).
    /// </summary>
    public static class UtilityStats
    {
        public static void Register()
        {
            RuleStats.Register("power_supplied", StatUnit.ShareBp, () => Share(UtilityStatus.Power.Served, UtilityStatus.Power.Demand));
            RuleStats.Register("water_supplied", StatUnit.ShareBp, () => Share(UtilityStatus.Water.Served, UtilityStatus.Water.Demand));
            RuleStats.Register("sewage_collected", StatUnit.ShareBp, () => Share(UtilityStatus.Sewage.Served, UtilityStatus.Sewage.Demand));
            RuleStats.Register("sewage_treated", StatUnit.ShareBp, () => Share(UtilityStatus.SewageTreated, UtilityStatus.SewageTreated + UtilityStatus.SewageOverflow));
        }

        public static long Share(long served, long demand) => demand <= 0 ? 10_000 : System.Math.Min(10_000, served * 10_000 / demand);

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Install() => Register();
    }
}
