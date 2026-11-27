using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Traffic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The traffic map mode in the overlay list (<see cref="TrafficFlowView"/>)
    /// and its legend: a colour per level of flow, and a line on how the
    /// traffic moves as a whole, refreshed twice a second.
    /// </summary>
    public static class TrafficHud
    {
        static MapLegend s_Legend;

        /// <summary>The levels in the legend, from flowing to empty.</summary>
        static readonly TrafficFlowLevel[] s_Order =
        {
            TrafficFlowLevel.Free, TrafficFlowLevel.Busy, TrafficFlowLevel.Slow, TrafficFlowLevel.Jammed, TrafficFlowLevel.Empty,
        };

        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "traffic", Name = "Traffic", Icon = IconKind.Traffic,
                IsShown = () => TrafficFlowView.Shown,
                Show = shown => TrafficFlowView.Shown = shown,
            });

            // Registered again (a new HUD): the old legend leaves the screen.
            s_Legend?.Root.RemoveFromHierarchy();
            var legend = new MapLegend(IconKind.Traffic, "Traffic", () => TrafficFlowView.Shown = false);
            s_Legend = legend;
            string language = null;

            void Refresh()
            {
                legend.Root.SetShown(TrafficFlowView.Shown);
                if (!TrafficFlowView.Shown) return;

                if (language != Translations.Language)
                {
                    language = Translations.Language;
                    var entries = new MapLegend.Entry[s_Order.Length];
                    for (int i = 0; i < s_Order.Length; i++)
                    {
                        entries[i] = new MapLegend.Entry { Colour = TrafficFlowView.ColourOf(s_Order[i]), Name = Name(s_Order[i]) };
                    }

                    legend.SetEntries(entries);
                }

                legend.SetNote(Summary(TrafficFlowView.Flow));
            }

            legend.Root.schedule.Execute(Refresh).Every(500);
            Refresh();
            HudRegistry.Register(new HudPanel { Id = "traffic.legend", Root = legend.Root });
        }

        /// <summary>A level's name in the player's language, with the share of free speed it stands for.</summary>
        public static string Name(TrafficFlowLevel level) => level switch
        {
            TrafficFlowLevel.Free => Translations.T("Flowing ({0} % of free speed or more)", Percent(TrafficFlowMap.FreeFrom)),
            TrafficFlowLevel.Busy => Translations.T("Busy ({0}-{1} %)", Percent(TrafficFlowMap.BusyFrom), Percent(TrafficFlowMap.FreeFrom)),
            TrafficFlowLevel.Slow => Translations.T("Slow ({0}-{1} %)", Percent(TrafficFlowMap.SlowFrom), Percent(TrafficFlowMap.BusyFrom)),
            TrafficFlowLevel.Jammed => Translations.T("Jammed (under {0} %)", Percent(TrafficFlowMap.SlowFrom)),
            _ => Translations.T("No traffic"),
        };

        /// <summary>How the traffic moves as a whole, for the legend's note.</summary>
        public static string Summary(TrafficFlowMap flow)
        {
            string how = Translations.T("Lanes by how fast their vehicles go against the speed they could go there: the limit, the weather and what the vehicle can do.");
            if (flow.Vehicles == 0)
            {
                return how;
            }

            int slow = flow.LanesAt(TrafficFlowLevel.Slow) + flow.LanesAt(TrafficFlowLevel.Jammed);
            return how + "\n" + Translations.T("{0} vehicles on the roads at {1} % of their free speed; {2} lanes slow or jammed.",
                flow.Vehicles, Percent(flow.MeanRatio), slow);
        }

        static int Percent(float share) => (int)System.Math.Round(share * 100f);
    }
}
