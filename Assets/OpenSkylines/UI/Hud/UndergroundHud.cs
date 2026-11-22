using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Underground;
using OpenSkylines.Presentation.Underground;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The underground view on the toolbar: one button opening see-through
    /// (x-ray) and cut-away (slice) pictograms, with the slice's depth and its
    /// up and down arrows in a second row. Also listed with the overlays.
    /// </summary>
    public static class UndergroundHud
    {
        public static void Register()
        {
            string group = Translations.Mark("Underground");

            void View(string id, [Localised] string name, IconKind icon, string key, UndergroundViewMode mode) => HudRegistry.Register(new HudTool
            {
                Id = id, Group = group, Order = 60, Name = name, Icon = icon, Key = key,
                IsActive = () => UndergroundView.Mode == mode,
                Toggle = () => UndergroundView.SetMode(UndergroundView.Mode == mode ? UndergroundViewMode.Off : mode),
                Hint = UndergroundView.Hint,
            });
            View("underground.xray", "See through the ground (U)", IconKind.Underground, "U", UndergroundViewMode.XRay);
            View("underground.slice", "Cut the ground away to a depth (U, then I and K)", IconKind.Lower, null, UndergroundViewMode.Slice);

            HudRegistry.Register(new HudMenuOption
            {
                Id = "underground.slice.up", Group = group, Row = "slice", Order = 100, Name = "Cut shallower (I)", Icon = IconKind.Raise,
                Select = () => UndergroundView.StepSlice(-1),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "underground.slice.depth", Group = group, Row = "slice", Order = 101, Name = "Depth of the cut", LucideIcon = "ruler",
                Value = () => "−" + DisplayUnits.Length(UndergroundView.SliceDepth),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "underground.slice.down", Group = group, Row = "slice", Order = 102, Name = "Cut deeper (K)", Icon = IconKind.Lower,
                Select = () => UndergroundView.StepSlice(1),
            });

            HudRegistry.Register(new HudMenu { Group = group, Name = "Underground", Icon = IconKind.Underground });
            HudRegistry.Register(new HudOverlay
            {
                Id = "underground", Name = "Underground", Icon = IconKind.Underground,
                IsShown = () => UndergroundView.Mode != UndergroundViewMode.Off,
                Show = shown => UndergroundView.SetMode(shown ? UndergroundViewMode.XRay : UndergroundViewMode.Off),
            });
        }
    }
}
