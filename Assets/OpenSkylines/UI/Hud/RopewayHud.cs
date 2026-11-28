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
            // Ski lifts (#426): built like a cable car, from the valley station to the top.
            Build(RopewayCatalog.Chairlift, Translations.Mark("Ski lift: fixed-grip chairlift"));
            Build(RopewayCatalog.DetachableChairlift, Translations.Mark("Ski lift: detachable chairlift with bubbles"));
            Build(RopewayCatalog.TBar, Translations.Mark("Ski lift: T-bar drag lift"));
            Build(RopewayCatalog.MagicCarpet, Translations.Mark("Ski lift: magic carpet"));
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
