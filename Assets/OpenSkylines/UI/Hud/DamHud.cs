using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>The dam tools (issue #394) in the water menu: draw a dam across a valley, and remove one.</summary>
    public static class DamHud
    {
        public static void Register(DamTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // The same group as the water mains and sources (UtilityHud).
            string group = Translations.Mark("Water");
            HudRegistry.Register(new HudTool
            {
                Id = "water.dam", Group = group, Order = 31, Name = Translations.Mark("Dam and reservoir"), Icon = IconKind.WaterSource,
                Feature = UtilityEditor.FeatureOf(UtilityKind.Water),
                IsActive = () => tool.Is(DamTool.Mode.Build),
                Toggle = () =>
                {
                    if (tool.Is(DamTool.Mode.Build)) tool.Leave();
                    else tool.SelectBuild();
                },
                Hint = () => tool.Hint(),
            });
            HudRegistry.Register(new HudTool
            {
                Id = "water.dam.remove", Group = group, Order = 31, Name = Translations.Mark("Remove a dam"), Icon = IconKind.Remove,
                Feature = UtilityEditor.FeatureOf(UtilityKind.Water),
                IsActive = () => tool.Is(DamTool.Mode.Remove),
                Toggle = () =>
                {
                    if (tool.Is(DamTool.Mode.Remove)) tool.Leave();
                    else tool.SelectRemove();
                },
                Hint = () => tool.Hint(),
            });
        }
    }
}
