using OpenSquare.Core.Localization;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Presentation.Transport;
using OpenSquare.Simulation.Transport;
using OpenSquare.Simulation.Utilities;

namespace OpenSquare.UI
{
    /// <summary>
    /// The ferry tools (issue #215) in the public transport menu: one per
    /// ferry type, and closing a line.
    /// </summary>
    public static class FerryHud
    {
        public static void Register(FerryTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // The same group as the bus, tram and train tools (TransportHud).
            string group = Translations.Mark("Buses");

            // One per type in the catalogue (#610).
            foreach (FerryType type in FerryCatalog.Types)
            {
                string id = type.Id;
                TransportHud.List(TransportGroups.Of(type), new HudTool
                {
                    Id = "transport." + id, Group = group, Order = 42, Name = type.Name, Icon = IconKind.Water, Feature = FerryEditor.Feature,
                    Refusal = () => TransportHud.SailingRefusal(type.FirstYear),
                    IsActive = () => tool.Is(FerryTool.Mode.Build, id),
                    Toggle = () =>
                    {
                        if (tool.Is(FerryTool.Mode.Build, id)) tool.Leave();
                        else tool.SelectBuild(id);
                    },
                    Hint = () => tool.Hint(),
                    // Greyed on a map with no water to sail (#602); where it goes is still checked at the pointer.
                    Refusal = () => UtilityEditor.MapWaterRefusal(SiteRequirement.AnyWater),
                });
            }

            HudRegistry.Register(new HudTool
            {
                Id = "transport.ferry.remove", Group = group, Order = 42, Name = Translations.Mark("Close a ferry line"), Icon = IconKind.Remove,
                Feature = FerryEditor.Feature,
                IsActive = () => tool.Is(FerryTool.Mode.Remove),
                Toggle = () =>
                {
                    if (tool.Is(FerryTool.Mode.Remove)) tool.Leave();
                    else tool.SelectRemove();
                },
                Hint = () => tool.Hint(),
            });
        }
    }
}
