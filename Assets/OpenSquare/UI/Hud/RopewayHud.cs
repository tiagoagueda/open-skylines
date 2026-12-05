using OpenSquare.Core.Localization;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Presentation.Transport;
using OpenSquare.Simulation.Transport;

namespace OpenSquare.UI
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

            // One per type in the catalogue (#610): cable cars and, built like them from the valley station to the top, ski lifts (#426).
            foreach (RopewayType type in RopewayCatalog.Types)
            {
                string id = type.Id;
                TransportHud.List(TransportGroups.Of(type), new HudTool
                {
                    Id = "transport." + id, Group = group, Order = 41, Name = type.Name, Icon = IconKind.Mountain, Feature = RopewayEditor.Feature,
                    Refusal = () => TransportHud.EraRefusal(type.FirstYear),
                    IsActive = () => tool.Is(RopewayTool.Mode.Build, id),
                    Toggle = () =>
                    {
                        if (tool.Is(RopewayTool.Mode.Build, id)) tool.Leave();
                        else tool.SelectBuild(id);
                    },
                    Hint = () => tool.Hint(),
                });
            }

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

            // Ski runs (#426), drawn from the top down to the foot, with or without snowmaking.
            SkiRunTool runs = UnityEngine.Object.FindAnyObjectByType<SkiRunTool>();
            if (runs == null)
            {
                return;
            }

            void Run(string id, string name, bool snowmaking) => HudRegistry.Register(new HudTool
            {
                Id = "transport.ski.run." + id, Group = group, Order = 41, Name = name, Icon = IconKind.Mountain, Feature = RopewayEditor.Feature,
                IsActive = () => runs.Is(SkiRunTool.Mode.Build, snowmaking),
                Toggle = () =>
                {
                    if (runs.Is(SkiRunTool.Mode.Build, snowmaking)) runs.Leave();
                    else runs.SelectBuild(snowmaking);
                },
                Hint = () => runs.Hint(),
            });

            Run("plain", Translations.Mark("Ski run"), false);
            Run("snowmaking", Translations.Mark("Ski run with snowmaking"), true);
            HudRegistry.Register(new HudTool
            {
                Id = "transport.ski.run.remove", Group = group, Order = 41, Name = Translations.Mark("Remove a ski run"), Icon = IconKind.Remove,
                Feature = RopewayEditor.Feature,
                IsActive = () => runs.Is(SkiRunTool.Mode.Remove),
                Toggle = () =>
                {
                    if (runs.Is(SkiRunTool.Mode.Remove)) runs.Leave();
                    else runs.SelectRemove();
                },
                Hint = () => runs.Hint(),
            });
        }
    }
}
