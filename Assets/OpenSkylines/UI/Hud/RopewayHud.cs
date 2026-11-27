using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Transport;
using OpenSkylines.Simulation.Transport;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The cable car tools (issue #196) in the public transport menu: one per
    /// cable car type, and taking a line down.
    /// </summary>
    public static class RopewayHud
    {
        public static void Register(RopewayTool tool)
        {
            if (tool == null)
            {
                return;
            }

            // The same group as the bus, tram and train tools (TransportHud).
            string group = Translations.Mark("Buses");

            void Build(string id, string name) => HudRegistry.Register(new HudTool
            {
                Id = "transport." + id, Group = group, Order = 41, Name = name, Icon = IconKind.Mountain, Feature = RopewayEditor.Feature,
                IsActive = () => tool.Is(RopewayTool.Mode.Build, id),
                Toggle = () =>
                {
                    if (tool.Is(RopewayTool.Mode.Build, id)) tool.Leave();
                    else tool.SelectBuild(id);
                },
                Hint = () => tool.Hint(),
            });

            Build(RopewayCatalog.Gondola, Translations.Mark("Cable car: gondola lift"));
            Build(RopewayCatalog.Tricable, Translations.Mark("Cable car: tricable gondola"));
            HudRegistry.Register(new HudTool
            {
                Id = "transport.cable.remove", Group = group, Order = 41, Name = Translations.Mark("Take down a cable car"), Icon = IconKind.Remove,
                Feature = RopewayEditor.Feature,
                IsActive = () => tool.Is(RopewayTool.Mode.Remove),
                Toggle = () =>
                {
                    if (tool.Is(RopewayTool.Mode.Remove)) tool.Leave();
                    else tool.SelectRemove();
                },
                Hint = () => tool.Hint(),
            });
        }
    }
}
