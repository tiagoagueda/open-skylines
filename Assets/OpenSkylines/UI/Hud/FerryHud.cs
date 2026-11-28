using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Transport;
using OpenSkylines.Simulation.Transport;

namespace OpenSkylines.UI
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

            void Build(string id, string name) => HudRegistry.Register(new HudTool
            {
                Id = "transport." + id, Group = group, Order = 42, Name = name, Icon = IconKind.Water, Feature = FerryEditor.Feature,
                IsActive = () => tool.Is(FerryTool.Mode.Build, id),
                Toggle = () =>
                {
                    if (tool.Is(FerryTool.Mode.Build, id)) tool.Leave();
                    else tool.SelectBuild(id);
                },
                Hint = () => tool.Hint(),
            });

            Build(FerryCatalog.Passenger, Translations.Mark("Ferry line: passenger catamaran"));
            Build(FerryCatalog.RoPax, Translations.Mark("Ferry line: car ferry"));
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
