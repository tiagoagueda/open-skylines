using System;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Tools;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The two terraforming tools beside the brushes (issue #699): an even
    /// slope between two clicks, and levelling to a typed height
    /// (<see cref="LevelHeightBox"/>).
    /// </summary>
    public static class GroundHud
    {
        public static void Register(TerraformTool terraform)
        {
            void Tool(string id, [Localised] string name, string lucide, TerraformTool.GroundMode mode, Action select, Func<string> hint) =>
                HudRegistry.Register(new HudTool
                {
                    Id = id, Group = "Terrain", Order = 10, Name = name, Icon = IconKind.Flatten, LucideIcon = lucide, Feature = Features.Terraform,
                    IsActive = () => terraform != null && terraform.IsActive && terraform.Mode == mode,
                    Toggle = () =>
                    {
                        if (terraform.IsActive && terraform.Mode == mode) terraform.Deactivate();
                        else select();
                    },
                    Hint = hint,
                });

            Tool("terrain.slope", "Even slope between two clicks", "trending-up", TerraformTool.GroundMode.Slope,
                () => terraform.SelectSlope(), () => SlopeHint(terraform));
            Tool("terrain.level", "Level to a typed height", "ruler", TerraformTool.GroundMode.Level,
                () => terraform.SelectLevel(), () => LevelHint(terraform));
        }

        static string SlopeHint(TerraformTool terraform)
        {
            if (terraform.SlopeStart is not float2 start || !MapSession.HasMap)
            {
                string first = Translations.T("Click where the slope starts. [ and ] change its width.");
                return terraform.HasHover ? first + "\n" + Ground(terraform) : first;
            }

            string how = GameSession.IsScenarioEditor
                ? Translations.T("Click where the slope ends; the right button starts again. Free in the scenario editor.")
                : Translations.T("Click where the slope ends; the right button starts again. Moving earth costs money in a game.");
            if (!terraform.HasHover) return how;

            float2 end = terraform.Hover.xz;
            float length = math.distance(start, end);
            if (length > SlopeRun.MaxLength)
            {
                return how + "\n" + Translations.T("Too long: at most {0}.", DisplayUnits.Length(SlopeRun.MaxLength));
            }

            double rise = terraform.Hover.y - MapSession.Current.HeightAt(start);
            return how + "\n" + Translations.T("{0} long, {1} wide, from {2} to {3}: a grade of {4}%.",
                       DisplayUnits.Length(length), DisplayUnits.Length(terraform.Radius * 2f),
                       DisplayUnits.Elevation(terraform.Hover.y - rise), DisplayUnits.Elevation(terraform.Hover.y),
                       DisplayUnits.Number(SlopeRun.Percent(rise, length), "+0.#;-0.#;0"))
                   + " " + Translations.T("Moves {0} for {1}.",
                       DisplayUnits.Volume(terraform.Estimate.Volume), DisplayUnits.Money(terraform.Estimate.Cost));
        }

        static string LevelHint(TerraformTool terraform)
        {
            string how = terraform.LevelHeight is null
                ? Translations.T("Type the height to level to.")
                : GameSession.IsScenarioEditor
                    ? Translations.T("Hold the left button on the ground. [ and ] change the brush. Free in the scenario editor.")
                    : Translations.T("Hold the left button on the ground. [ and ] change the brush. Moving earth costs money in a game.");
            if (!terraform.HasHover) return how;
            string ground = Ground(terraform);
            if (terraform.LevelHeight is float)
            {
                ground += " " + Translations.T("Brush {0}: each step moves {1} for {2}.",
                    DisplayUnits.Length(terraform.Radius), DisplayUnits.Volume(terraform.Estimate.Volume), DisplayUnits.Money(terraform.Estimate.Cost));
            }

            return how + "\n" + ground;
        }

        static string Ground(TerraformTool terraform) =>
            Translations.T("Ground here: {0}.", DisplayUnits.Elevation(terraform.Hover.y));
    }
}
