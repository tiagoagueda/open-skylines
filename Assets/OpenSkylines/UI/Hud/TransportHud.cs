using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Transit;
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
            Place("bus.layby", buses, 41, Translations.Mark("Bus stop with a shelter in a lay-by"), IconKind.BusShelter, Features.Bus);
            Place("bus.interchange", buses, 41, Translations.Mark("Bus interchange, 3 bays"), IconKind.Transport, Features.Bus);
            Place("bus.charger", buses, 41, Translations.Mark("Bus terminus with a fast charger"), IconKind.Battery, Features.Bus);
            Place("coach.terminal", buses, 41, Translations.Mark("Coach terminal"), IconKind.Coach, Features.Bus);
            Place("tram.depot", buses, 41, Translations.Mark("Tram depot"), IconKind.TramDepot, Features.Tram);
            Place("rail.depot", buses, 41, Translations.Mark("Train depot"), IconKind.Warehouse, Features.Rail);
            Place("rail.station", buses, 41, Translations.Mark("Rail station, 160 m platform"), IconKind.Train, Features.Rail);
            Place("rail.station.main", buses, 41, Translations.Mark("Main rail station, 240 m platform"), IconKind.Train, Features.Rail);
            Place("rail.station.highspeed", buses, 41, Translations.Mark("High-speed station, 400 m platform"), IconKind.Train, Features.Rail);
            Place("rail.station.underground", buses, 41, Translations.Mark("Underground station, 120 m platforms"), IconKind.Train, Features.Rail);
            Place("rail.freight.sidings", buses, 41, Translations.Mark("Freight sidings"), IconKind.Train, Features.Rail);
            Place("rail.goods.shed", buses, 41, Translations.Mark("Goods shed"), IconKind.Warehouse, Features.Rail);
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

            // The kind of line the line tool makes: automatic (the depot's usual kind, or what the
            // track takes), or one chosen. Choosing one opens the line tool.
            HudRegistry.Register(new HudMenuOption
            {
                Id = "transport.bus.line.kind.auto", Group = buses, Row = "line kinds", Order = 0,
                Name = Translations.Mark("Automatic kind of line: the depot's, or what its track takes"), LucideIcon = "sparkles",
                IsSelected = () => tool.Is(TransportTool.Mode.Line) && !tool.LineKind.HasValue,
                Select = () => tool.SelectLine(null),
            });
            int kindOrder = 1;
            foreach (TransitMode kind in LineKinds.All)
            {
                if (TransitVehicleCatalog.DefaultFor(kind) == null)
                {
                    continue; // no vehicle of the kind in the base game (light rail): nothing to make it with
                }

                TransitMode k = kind;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "transport.bus.line.kind." + k.ToString().ToLowerInvariant(), Group = buses, Row = "line kinds", Order = kindOrder++,
                    Name = LineKinds.Name(k), LucideIcon = KindIcon(k), Feature = KindFeature(k),
                    Value = KindCode(k) is string code ? new System.Func<string>(() => Translations.T(code)) : null,
                    IsSelected = () => tool.Is(TransportTool.Mode.Line) && tool.LineKind == k,
                    Select = () => tool.SelectLine(k),
                });
            }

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

        static string KindIcon(TransitMode kind) => kind switch
        {
            TransitMode.Tram or TransitMode.LightRail => "tram-front",
            TransitMode.Coach => "bus-front",
            TransitMode.Trolleybus => "zap",
            TransitMode.Bus => "bus",
            _ => "train-front",
        };

        /// <summary>A short mark beside the train pictogram, telling the train kinds apart; untranslated.</summary>
        static string KindCode(TransitMode kind) => kind switch
        {
            TransitMode.LightRail => Translations.Mark("LR"),
            TransitMode.Metro => Translations.Mark("M"),
            TransitMode.CommuterRail => Translations.Mark("C"),
            TransitMode.HeavyRail => Translations.Mark("IC"),
            TransitMode.HighSpeedRail => Translations.Mark("HS"),
            _ => null,
        };

        static string KindFeature(TransitMode kind) => kind switch
        {
            TransitMode.Tram => Features.Tram,
            TransitMode.Metro => Features.Metro,
            _ => TrainRoutes.KindOf(kind) != null ? Features.Rail : Features.Bus,
        };
    }
}
