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

        public static TerraformContext TerraformContext =>
            IsScenarioEditor ? TerraformContext.ScenarioEditor : TerraformContext.Game;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            IsScenarioEditor = false;
            TerraformSpent = 0;
        }
    }
}
