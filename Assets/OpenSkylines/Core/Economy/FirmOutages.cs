namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// How much of its usual work a firm does when a utility fails at its
    /// premises, in thousandths. Each missing service scales the work; they
    /// multiply when several fail. Firms use the figure for a day: producers,
    /// services and offices make that share, and a shop or service at 0 is
    /// shut, so nobody shops there.
    /// <list type="table">
    /// <item><term>No power</term><description>Factories, shops, services and offices stop; farms
    /// carry on in the fields at 70 %, quarries and forestry at 50 %.</description></item>
    /// <item><term>No water</term><description>Services (restaurants, hairdressers, clinics) shut;
    /// factories run at half (process and cooling water); farms at 80 %; shops and offices at 90 %.</description></item>
    /// <item><term>Slow broadband</term><description>Offices work at half; shops and services at 90 %
    /// (card payments, bookings); producers at 95 %.</description></item>
    /// </list>
    /// </summary>
    public static class FirmOutages
    {
        public const int Full = 1000;

        public static int WorkPermille(IndustryDef industry, in SiteServices s)
        {
            int work = Full;
            if (!s.Power) work = work * WithoutPower(industry) / Full;
            if (!s.Water) work = work * WithoutWater(industry) / Full;
            if (!s.Broadband) work = work * WithoutBroadband(industry) / Full;
            return work;
        }

        /// <summary>The service whose loss hurts the firm most, in English for the player, or null when it lacks none.</summary>
        public static string Reason(IndustryDef industry, in SiteServices s)
        {
            int power = s.Power ? Full : WithoutPower(industry);
            int water = s.Water ? Full : WithoutWater(industry);
            int broadband = s.Broadband ? Full : WithoutBroadband(industry);
            if (power == Full && water == Full && broadband == Full) return null;
            if (power <= water && power <= broadband) return "no power";
            return water <= broadband ? "no water" : "slow broadband";
        }

        static int WithoutPower(IndustryDef i) => i.Kind switch
        {
            IndustryKind.Producer => i.LandUse switch
            {
                "agricultural" => 700,
                "natural" => 500,
                _ => 0,
            },
            _ => 0,
        };

        static int WithoutWater(IndustryDef i) => i.Kind switch
        {
            IndustryKind.Service => 0,
            IndustryKind.Producer => i.LandUse == "agricultural" ? 800 : i.LandUse == "natural" ? 900 : 500,
            _ => 900,
        };

        static int WithoutBroadband(IndustryDef i) => i.Kind switch
        {
            IndustryKind.Office => 500,
            IndustryKind.Producer => 950,
            _ => 900,
        };
    }
}
