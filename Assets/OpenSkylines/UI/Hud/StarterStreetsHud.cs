using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The switch in the roads menu for bare streets (issue #638): on, a street
    /// picked there comes with the water main and low-voltage cable its preset
    /// names (<see cref="RoadPresets.StarterLines"/>); off, it is bare. It
    /// changes the chosen road at once. A choice of this machine's player,
    /// kept in the settings; what is built goes through the road commands.
    /// </summary>
    static class StarterStreetsHud
    {
        public static void Register()
        {
            RoadTool.StarterLines = !UserSettings.Current.BareStreets;
            if (!RoadTool.StarterLines)
            {
                RoadTool.Section = RoadPresets.WithoutStarterLines(RoadTool.Section);
            }

            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.starter", Group = "Roads", Row = "underground", Order = 299, LucideIcon = "plug-zap",
                Name = "Town streets come with a water main and a power cable under them (off: bare streets)",
                IsSelected = () => RoadTool.StarterLines,
                Select = () =>
                {
                    RoadTool.StarterLines = !RoadTool.StarterLines;
                    RoadTool.Section = RoadTool.StarterLines
                        ? RoadTool.WithStarterLines(RoadTool.Section)
                        : RoadPresets.WithoutStarterLines(RoadTool.Section);
                    UserSettings.Current.BareStreets = !RoadTool.StarterLines;
                    UserSettings.Current.Save();
                },
            });
        }
    }
}
