using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Transport;
using OpenSkylines.Simulation.Transport;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The balloon field and airship mast tools (issue #222) in the public
    /// transport menu: one per launch site type, and taking one down.
    /// </summary>
    public static class AirTourHud
    {
        public static void Register(AirTourTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // The same group as the bus, tram, train and cable car tools (TransportHud).
            string group = Translations.Mark("Buses");

            // One per type in the catalogue (#610).
            foreach (AirTourType type in AirTourCatalog.Types)
            {
                string id = type.Id;
                TransportHud.List(TransportGroups.Of(type), new HudTool
                {
                    Id = "transport." + id, Group = group, Order = 42, Name = type.Name, Icon = IconKind.CloudSun, Feature = AirTourEditor.Feature,
                    Price = () => HudPrice.Each(type.BuildCents),
                    IsActive = () => tool.Is(AirTourTool.Mode.Build, id),
                    Toggle = () =>
                    {
                        if (tool.Is(AirTourTool.Mode.Build, id)) tool.Leave();
                        else tool.SelectBuild(id);
                    },
                    Hint = () => tool.Hint(),
                });
            }

            HudRegistry.Register(new HudTool
            {
                Id = "transport.air.remove", Group = group, Order = 42, Name = Translations.Mark("Take down a launch site"), Icon = IconKind.Remove,
                Feature = AirTourEditor.Feature,
                IsActive = () => tool.Is(AirTourTool.Mode.Remove),
                Toggle = () =>
                {
                    if (tool.Is(AirTourTool.Mode.Remove)) tool.Leave();
                    else tool.SelectRemove();
                },
                Hint = () => tool.Hint(),
            });
        }
    }
}
