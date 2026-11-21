using OpenSkylines.Core.Terrain;
using UnityEngine;

namespace OpenSkylines.Core
{
    /// <summary>
    /// Whether the player is editing a scenario or playing a city, and running
    /// totals that will move into the city budget once there is one.
    /// </summary>
    public static class GameSession
    {
        /// <summary>True in the scenario editor, where terraforming and other map edits are free.</summary>
        public static bool IsScenarioEditor;

        /// <summary>Money spent on terraforming this session.</summary>
        public static double TerraformSpent;

        /// <summary>Money the city spent on power lines, water mains and utility facilities it runs itself.</summary>
        public static double UtilitySpent;

        /// <summary>What concessionaires spent building the layers they run for the city (not the city's money).</summary>
        public static double ConcessionSpent;

        /// <summary>Money the city spent on road structures (viaducts) this session.</summary>
        public static double RoadStructureSpent;

        public static TerraformContext TerraformContext =>
            IsScenarioEditor ? TerraformContext.ScenarioEditor : TerraformContext.Game;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            IsScenarioEditor = false;
            TerraformSpent = 0;
            UtilitySpent = 0;
            ConcessionSpent = 0;
            RoadStructureSpent = 0;
        }
    }
}
