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
            var legend = new MapLegend(IconKind.Traffic, "Traffic", () => TrafficFlowView.Shown = false, lens: "traffic");
            s_Legend = legend;
            string language = null;

            void Refresh()
            {
                legend.Root.SetShown(TrafficFlowView.Shown);
                if (!TrafficFlowView.Shown) return;

                if (language != Translations.Language)
                {
                    language = Translations.Language;
                    var entries = new MapLegend.Entry[s_Order.Length + 1];
                    for (int i = 0; i < s_Order.Length; i++)
                    {
                        entries[i] = new MapLegend.Entry { Colour = TrafficFlowView.ColourOf(s_Order[i]), Name = Name(s_Order[i]) };
                    }

                    entries[s_Order.Length] = new MapLegend.Entry
                    {
                        Colour = TrafficFlowView.GridlockColour,
                        Name = Translations.T("Ring: vehicles taken off in a gridlock in the last hour (wider for more)"),
                    };

                    legend.SetEntries(entries);
                }

                string note = Summary(TrafficFlowView.Flow);
                if (TrafficFlowView.GridlockPlaces > 0)
                {
                    note += "\n" + Translations.T("Gridlocks in the last hour: {0} vehicles taken off at {1} places; they try again a few minutes later.",
                        TrafficFlowView.GridlockVehicles, TrafficFlowView.GridlockPlaces);
                }

                note += ExternalLinksNote();
                legend.SetNote(note);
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

        /// <summary>Most roads leaving the map listed one by one in the legend; the rest are only counted.</summary>
        const int ListedLinks = 6;

        /// <summary>
        /// The roads leaving the map (<see cref="ExternalLinkMarkers"/>): how the posts read,
        /// then each road's class and lanes with the freight it carried today and the
        /// in-commuters it brings, against what it can carry. Empty without any.
        /// </summary>
        public static string ExternalLinksNote()
        {
            OpenSkylines.Simulation.Traffic.RoadExternalConnections connections = ExternalLinkMarkers.Connections();
            if (connections == null || (connections.Links.Count == 0 && connections.RailLinks.Count == 0 && connections.SeaLinks.Count == 0 && connections.AirLinks.Count == 0))
            {
                return string.Empty;
            }

            var text = new System.Text.StringBuilder();
            text.Append('\n').Append(Translations.T("Posts at the map edge: roads to the outside world, taller for more capacity, coloured by how full they are today. Trade a full road cannot take goes by another or waits for the next day; in-commuters come by the road nearest their job, and jobs wait when it is full."));
            int shown = 0;
            foreach (OpenSkylines.Simulation.Traffic.RoadLinkInfo link in connections.Links)
            {
                if (shown++ == ListedLinks)
                {
                    text.Append('\n').Append(Translations.T("... and {0} more roads leaving the map.", connections.Links.Count - ListedLinks));
                    break;
                }

                OpenSkylines.Core.Economy.ExternalLink used = ExternalLinkMarkers.EconomyLink(link.Id);
                long tonnes = (used?.UsedKgToday ?? 0) / 1000;
                int commuters = used?.Commuters ?? 0;
                text.Append('\n').Append(Translations.T("{0} ({1} lanes in, {2} out): {3} of {4} of freight today; {5} of {6} in-commuters.",
                    ClassName(link.Class), link.LanesIn, link.LanesOut, Freight(tonnes), Freight(link.CapacityKgPerDay / 1000), commuters, System.Math.Max(0, link.CommutersPerDay)));
            }

            // Railways leaving the map (#211): freight by their tracks, in-commuters by the trains that leave the map there.
            foreach (OpenSkylines.Simulation.Traffic.RailLinkInfo link in connections.RailLinks)
            {
                OpenSkylines.Core.Economy.ExternalLink used = ExternalLinkMarkers.EconomyLink(link.Id);
                text.Append('\n').Append(Translations.T("Railway ({0} tracks, {1} lines out of the map): {2} of {3} of freight today; {4} of {5} in-commuters.",
                    link.Tracks, link.Lines, Freight((used?.UsedKgToday ?? 0) / 1000), Freight(System.Math.Max(0L, link.CapacityKgPerDay) / 1000), used?.Commuters ?? 0, System.Math.Max(0, link.CommutersPerDay)));
            }

            // Ports' sea lanes and airports' air routes (#223): freight by their berths and runways, passengers who may come by them.
            foreach (OpenSkylines.Simulation.Traffic.SeaLinkInfo link in connections.SeaLinks)
            {
                OpenSkylines.Core.Economy.ExternalLink used = ExternalLinkMarkers.EconomyLink(link.Id);
                text.Append('\n').Append(Translations.T("Port ({0} cargo berths, {1} passenger berths): {2} of {3} of freight today; room for {4} passengers a day.",
                    link.CargoBerths, link.PassengerBerths, Freight((used?.UsedKgToday ?? 0) / 1000), Freight(System.Math.Max(0L, link.CapacityKgPerDay) / 1000), System.Math.Max(0, link.PassengersPerDay)));
            }

            foreach (OpenSkylines.Simulation.Traffic.AirLinkInfo link in connections.AirLinks)
            {
                OpenSkylines.Core.Economy.ExternalLink used = ExternalLinkMarkers.EconomyLink(link.Id);
                text.Append('\n').Append(Translations.T("Airport ({0} runways, longest {1}): {2} of {3} of air freight today; room for {4} passengers a day.",
                    link.Runways, Core.Setup.DisplayUnits.Height(link.LongestRunwayM), Freight((used?.UsedKgToday ?? 0) / 1000), Freight(System.Math.Max(0L, link.CapacityKgPerDay) / 1000), System.Math.Max(0, link.PassengersPerDay)));
            }

            return text.ToString();
        }

        static string Freight(long tonnes) => Core.Setup.DisplayUnits.Mass(tonnes, "#,0");

        /// <summary>A road class's name in the player's language.</summary>
        static string ClassName(OpenSkylines.Core.Roads.Lanes.RoadClass roadClass) => roadClass switch
        {
            OpenSkylines.Core.Roads.Lanes.RoadClass.Motorway => Translations.T("Motorway"),
            OpenSkylines.Core.Roads.Lanes.RoadClass.Trunk => Translations.T("Trunk road"),
            OpenSkylines.Core.Roads.Lanes.RoadClass.Arterial => Translations.T("Arterial road"),
            OpenSkylines.Core.Roads.Lanes.RoadClass.Rural => Translations.T("Rural road"),
            OpenSkylines.Core.Roads.Lanes.RoadClass.Collector => Translations.T("Collector road"),
            _ => Translations.T("Local street"),
        };
    }
}
