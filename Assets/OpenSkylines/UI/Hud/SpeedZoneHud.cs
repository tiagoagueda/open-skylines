using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The speed zone tool in the roads menu (issue #734): the tool, the limit
    /// it paints in steps of 10 km/h or 5 mph (<see cref="RoadSpeedSteps"/>),
    /// and "back to the usual limit".
    /// </summary>
    static class SpeedZoneHud
    {
        public static void Register(RoadTool road)
        {
            HudRegistry.Register(new HudTool
            {
                Id = "road.speedzone", Group = "Roads", Order = 0, Name = "Speed zone: paint a speed limit over streets",
                Icon = IconKind.Road, LucideIcon = "gauge",
                IsActive = () => road != null && road.CurrentMode == RoadTool.Mode.SpeedZone,
                Toggle = () => road.SetMode(road.CurrentMode == RoadTool.Mode.SpeedZone ? RoadTool.Mode.None : RoadTool.Mode.SpeedZone),
                Hint = () => road.Hint(),
            });

            void Show()
            {
                if (road.CurrentMode != RoadTool.Mode.SpeedZone) road.SetMode(RoadTool.Mode.SpeedZone);
            }

            void Step(bool up)
            {
                RoadTool.SpeedZoneLimit = RoadSpeedSteps.Step(RoadTool.SpeedZoneLimit, up, DisplayUnits.System);
                RoadTool.SpeedZoneUsual = false;
                Show();
            }

            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speedzone.lower", Group = "Roads", Row = "speedzone", Order = 340, Name = "Lower the speed zone's limit",
                LucideIcon = "chevron-down", Select = () => Step(false),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speedzone.value", Group = "Roads", Row = "speedzone", Order = 341, Name = "The speed limit the speed zone tool paints",
                LucideIcon = "gauge", Value = () => DisplayUnits.Speed(RoadTool.SpeedZoneLimit * 3.6f),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speedzone.raise", Group = "Roads", Row = "speedzone", Order = 342, Name = "Raise the speed zone's limit",
                LucideIcon = "chevron-up", Select = () => Step(true),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speedzone.usual", Group = "Roads", Row = "speedzone", Order = 343,
                Name = "Paint streets back to their usual speed limit", LucideIcon = "undo-2",
                IsSelected = () => RoadTool.SpeedZoneUsual,
                Select = () =>
                {
                    RoadTool.SpeedZoneUsual = !RoadTool.SpeedZoneUsual;
                    Show();
                },
            });
        }
    }
}
