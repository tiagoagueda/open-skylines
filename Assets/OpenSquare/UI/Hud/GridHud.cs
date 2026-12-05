using OpenSquare.Core;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation.Tools;

namespace OpenSquare.UI
{
    /// <summary>
    /// The street grid in the roads menu (issue #686): the tool, the block
    /// size, and whether the four streets round the grid are another road.
    /// </summary>
    public static class GridHud
    {
        public static void Register(RoadTool road)
        {
            HudRegistry.Register(new HudTool
            {
                Id = "road.grid", Group = "Roads", Order = 0, Name = "Street grid", Icon = IconKind.Road, LucideIcon = "grid-3x3",
                IsActive = () => road != null && road.CurrentMode == RoadTool.Mode.Grid,
                Toggle = () => road.SetMode(road.CurrentMode == RoadTool.Mode.Grid ? RoadTool.Mode.None : RoadTool.Mode.Grid),
                Hint = () => road.Hint(),
                Price = () => Hud.RoadPrice(RoadTool.Section),
            });

            void Show()
            {
                if (road.CurrentMode != RoadTool.Mode.Grid) road.SetMode(RoadTool.Mode.Grid);
            }

            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.smaller", Group = "Roads", Row = "grid", Order = 330, Name = "Smaller grid blocks ([)", Icon = IconKind.Minus,
                Select = () => { RoadTool.StepGridBlockSize(false); Show(); },
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.size", Group = "Roads", Row = "grid", Order = 331, Name = "Grid block size", LucideIcon = "grid-3x3",
                Value = () => DisplayUnits.Length(RoadTool.GridBlockSize),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.larger", Group = "Roads", Row = "grid", Order = 332, Name = "Larger grid blocks (])", Icon = IconKind.Plus,
                Select = () => { RoadTool.StepGridBlockSize(true); Show(); },
            });
            // Oblong blocks (issue #828): the depth across the first side, as the length is above.
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.shallower", Group = "Roads", Row = "grid", Order = 334, Name = "Shallower grid blocks (Shift+[)", Icon = IconKind.Minus,
                Select = () => { RoadTool.StepGridBlockDepth(false); Show(); },
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.depth", Group = "Roads", Row = "grid", Order = 335, Name = "Grid block depth across the street", LucideIcon = "grid-3x3",
                Value = () => DisplayUnits.Length(RoadTool.GridBlockDepth),
            });
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.deeper", Group = "Roads", Row = "grid", Order = 336, Name = "Deeper grid blocks (Shift+])", Icon = IconKind.Plus,
                Select = () => { RoadTool.StepGridBlockDepth(true); Show(); },
            });
            // Takes the road chosen now for the ring; the roads menu then chooses the streets inside. Again to drop it.
            HudRegistry.Register(new HudMenuOption
            {
                Id = "road.grid.edge", Group = "Roads", Row = "grid", Order = 333,
                Name = "Keep the road chosen now for the streets round the grid; then choose the road inside", LucideIcon = "square-dashed",
                IsSelected = () => RoadTool.GridEdge != null,
                Select = () =>
                {
                    RoadTool.GridEdge = RoadTool.GridEdge == null ? RoadTool.Section.Clone() : null;
                    Show();
                },
            });
        }
    }
}
