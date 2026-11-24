using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Presentation.Transport;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The parking and bus menus on the toolbar: one button each, opening the
    /// car parks, or the bus and tram depots, stops, lines and removal. Each tool is a
    /// pictogram; its name and what it costs are in the tooltip and the hint.
    /// </summary>
    public static class TransportHud
    {
        public static void Register(TransportTool tool)
        {
            if (tool == null)
            {
                return;
            }

            string parking = Translations.Mark("Parking"), buses = Translations.Mark("Buses");

            void Place(string id, string group, int order, string name, IconKind icon, string feature) => HudRegistry.Register(new HudTool
            {
                Id = "transport." + id, Group = group, Order = order, Name = name, Icon = icon, Feature = feature,
                IsActive = () => tool.Is(TransportTool.Mode.Place, id),
                Toggle = () =>
                {
                    if (tool.Is(TransportTool.Mode.Place, id)) tool.Leave();
                    else tool.SelectPlace(id);
                },
                Hint = () => tool.Hint(),
            });

            Place("parking.surface", parking, 40, Translations.Mark("Surface car park"), IconKind.SurfaceParking, Features.Parking);
            Place("parking.garage", parking, 40, Translations.Mark("Multi-storey car park"), IconKind.ParkingGarage, Features.Parking);
            Place("parking.underground", parking, 40, Translations.Mark("Underground car park"), IconKind.UndergroundParking, Features.Parking);

            Place("bus.depot", buses, 41, Translations.Mark("Bus depot"), IconKind.BusDepot, Features.Bus);
            Place("bus.stop", buses, 41, Translations.Mark("Bus stop"), IconKind.BusStop, Features.Bus);
            Place("bus.shelter", buses, 41, Translations.Mark("Bus stop with a shelter"), IconKind.BusShelter, Features.Bus);
            Place("tram.depot", buses, 41, Translations.Mark("Tram depot"), IconKind.TramDepot, Features.Tram);
            Place("rail.depot", buses, 41, Translations.Mark("Train depot"), IconKind.Warehouse, Features.Rail);
            Place("rail.station", buses, 41, Translations.Mark("Rail station, 160 m platform"), IconKind.Train, Features.Rail);
            Place("rail.station.main", buses, 41, Translations.Mark("Main rail station, 240 m platform"), IconKind.Train, Features.Rail);
            HudRegistry.Register(new HudTool
            {
                Id = "transport.bus.line", Group = buses, Order = 41, Name = Translations.Mark("Bus line"), Icon = IconKind.BusLine, Feature = Features.Bus,
                IsActive = () => tool.Is(TransportTool.Mode.Line),
                Toggle = () =>
                {
                    if (tool.Is(TransportTool.Mode.Line)) tool.Leave();
                    else tool.SelectLine();
                },
                Hint = () => tool.Hint(),
            });

            foreach (string group in new[] { parking, buses })
            {
                HudRegistry.Register(new HudTool
                {
                    Id = "transport.remove." + group, Group = group, Order = group == parking ? 40 : 41,
                    Name = Translations.Mark("Remove a car park, depot or stop"), Icon = IconKind.Remove,
                    IsActive = () => tool.Is(TransportTool.Mode.Remove),
                    Toggle = () =>
                    {
                        if (tool.Is(TransportTool.Mode.Remove)) tool.Leave();
                        else tool.SelectRemove();
                    },
                    Hint = () => tool.Hint(),
                });
            }

            HudRegistry.Register(new HudMenu { Group = parking, Name = "Parking", Icon = IconKind.SurfaceParking });
            HudRegistry.Register(new HudMenu { Group = buses, Name = "Buses", Icon = IconKind.Transport });
        }
    }
}
