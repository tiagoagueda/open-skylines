using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The speed limit row of the road panel: lower and raise the chosen road's
    /// limit by 10 km/h or 5 mph (<see cref="RoadSpeedSteps"/>, per the units
    /// setting), the limit itself, the class default from the ruleset
    /// (<see cref="RoadSpeedRules"/>; clicking it goes back to it) and, read-only,
    /// the lower limit lorries and buses keep to on that kind of road. Like the
    /// <c>road speed</c> console command it changes the road tool's cross-section:
    /// new roads are built with it and the upgrade tool (U) signs a built road at
    /// it, both through their commands (<c>BuildRoadCommand</c>,
    /// <c>SetCrossSectionCommand</c>). State roads need the state's office.
    /// </summary>
    static class RoadSpeedOptions
    {
        public static void Register()
        {
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speed.lower", Group = "Roads", Row = "speed", Order = 270,
                Name = "Lower the speed limit of the chosen road", LucideIcon = "chevron-down",
                Permission = Permission,
                Select = () => Set(RoadSpeedSteps.Step(RoadTool.Section.SpeedLimit, false, DisplayUnits.System)),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speed.value", Group = "Roads", Row = "speed", Order = 271,
                Name = "Speed limit of the chosen road: new roads get it, the upgrade tool (U) signs a built road at it",
                LucideIcon = "gauge", Permission = Permission,
                Value = () => Speed(RoadTool.Section.SpeedLimit),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speed.raise", Group = "Roads", Row = "speed", Order = 272,
                Name = "Raise the speed limit of the chosen road", LucideIcon = "chevron-up",
                Permission = Permission,
                Select = () => Set(RoadSpeedSteps.Step(RoadTool.Section.SpeedLimit, true, DisplayUnits.System)),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speed.default", Group = "Roads", Row = "speed", Order = 273,
                Name = "Back to the usual speed limit for this kind of road", LucideIcon = "undo-2",
                Permission = Permission,
                IsSelected = () => DefaultLimit() is float d && RoadSpeedSteps.Same(d, RoadTool.Section.SpeedLimit),
                Value = () => DefaultLimit() is float d ? Speed(d) : "–",
                Select = () =>
                {
                    if (DefaultLimit() is float d) Set(d);
                },
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.speed.heavy", Group = "Roads", Row = "speed", Order = 274,
                Name = "Speed limit for lorries and buses on this kind of road, from the ruleset", LucideIcon = "truck",
                Value = () => HeavyLimit() is float h ? Speed(h) : "–",
            });
        }

        /// <summary>Changing the limit of a state road is the central government's; otherwise the road tool's permission.</summary>
        static string Permission() => RoadCosts.IsState(RoadTool.Section) ? Core.Politics.Permissions.StateRoads : null;

        static string Speed(float metresPerSecond) => DisplayUnits.Speed(metresPerSecond * 3.6);

        /// <summary>The limit the chosen road's preset is signed at under the ruleset (its class's), or null when it is no preset.</summary>
        static float? DefaultLimit()
        {
            CrossSection preset = RoadPresets.Get(RoadTool.Section.Id);
            return preset != null && preset.SpeedLimit > 0f ? preset.SpeedLimit : null;
        }

        /// <summary>The lower limit lorries and buses keep to on the chosen road, or null when they keep to its own.</summary>
        static float? HeavyLimit()
        {
            CrossSection section = RoadTool.Section;
            if (RoadSpeedRules.Current == null || section.Network != TrackNetwork.Road)
            {
                return null;
            }

            float heavy = RoadSpeedRules.Current.HeavyLimitFor(section.Class, section.SpeedLimit);
            return heavy > 0f ? heavy : null;
        }

        /// <summary>
        /// Signs the chosen road at a limit. The tool's mode stays as it is: the
        /// upgrade tool rebuilds a road with the whole chosen cross-section, so the
        /// player picks it (U) knowingly.
        /// </summary>
        static void Set(float metresPerSecond)
        {
            CrossSection next = RoadTool.Section.WithSpeedLimit(metresPerSecond);
            if (next.Validate().Count == 0)
            {
                RoadTool.Section = next;
            }
        }
    }
}
