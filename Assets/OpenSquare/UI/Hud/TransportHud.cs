using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Presentation.Transport;

namespace OpenSquare.UI
{
    /// <summary>
    /// The parking and bus menus on the toolbar: one button each, opening the
    /// car parks, or the bus and tram depots, stops, lines and removal. Each tool is a
    /// pictogram; its name and what it costs are in the tooltip and the hint.
    ///
    /// The tools that build a transport type are listed from the catalogues
    /// (issue #610), here and in the ferry, cable car, air tour and path tool
    /// classes: each hands its types to <see cref="List"/>, and
    /// <see cref="ListAll"/> registers them in the order of their
    /// <see cref="TransportGroup"/>. A package's types so appear on their own.
    /// <see cref="Stale"/> says the catalogues changed since (another game's
    /// packages), and the HUD then lists them again.
    /// </summary>
    public static class TransportHud
    {
        static readonly List<(TransportGroup group, HudTool tool)> s_Pending = new List<(TransportGroup, HudTool)>();
        static readonly Dictionary<string, TransportGroup> s_Listed = new Dictionary<string, TransportGroup>();
        static TransportContent s_Content;

        /// <summary>True when the catalogues in play are not those the tools were listed from.</summary>
        public static bool Stale => s_Content != null && !ReferenceEquals(s_Content, TransportContent.Current);

        /// <summary>Takes the listed tools off the toolbar, before listing again.</summary>
        public static void Unlist()
        {
            foreach (string id in s_Listed.Keys.ToList()) HudRegistry.Unregister(id);
            s_Listed.Clear();
            s_Pending.Clear();
            s_Content = null;
        }

        /// <summary>A tool that builds a catalogue type, waiting for <see cref="ListAll"/>.</summary>
        internal static void List(TransportGroup group, HudTool tool) => s_Pending.Add((group, tool));

        /// <summary>Registers what was listed, group by group (a submenu shows its tools in the order registered).</summary>
        public static void ListAll()
        {
            s_Content = TransportContent.Current;
            foreach ((TransportGroup group, HudTool tool) in s_Pending.OrderBy(p => p.group).ToList())
            {
                s_Listed[tool.Id] = group;
                // The dock's transport category, a tab per group (#600).
                tool.Category = HudTaxonomy.Transport;
                tool.Tab = TransportGroups.Id(group);
                HudRegistry.Register(tool);
            }

            s_Pending.Clear();
        }

        public static void Register(TransportTool tool)
        {
            if (tool == null)
            {
                return;
            }

            string parking = Translations.Mark("Parking"), buses = Translations.Mark("Buses");

            // Every car park, depot, stop and station in the catalogue; the id is the type's, after "transport.".
            foreach (TransportFacilityType type in TransportCatalog.Types)
            {
                string id = type.Id;
                string menu = type.IsParking ? parking : buses;
                List(TransportGroups.Of(type), new HudTool
                {
                    Id = "transport." + id, Group = menu, Order = type.IsParking ? 40 : 41, Name = type.Name,
                    Icon = IconOf(type), Feature = FeatureOf(type), Refusal = () => EraRefusal(type.FirstYear),
                    // As placed by default, on ordinary ground (#600).
                    Price = () => HudPrice.Each(Core.Transport.TransportRules.Current.BuildCostCents(type, type.DefaultLevels)),
                    IsActive = () => tool.Is(TransportTool.Mode.Place, id),
                    Toggle = () =>
                    {
                        if (tool.Is(TransportTool.Mode.Place, id)) tool.Leave();
                        else tool.SelectPlace(id);
                    },
                    Hint = () => tool.Hint(),
                });
            }

            // Car sharing bays (#424): the station prop, placed with the props tool, here beside the other kerb uses.
            string carShare = Simulation.Transport.OnDemandSystem.CarShareStationAsset;
            Presentation.Tools.PropTool FindProps() => UnityEngine.Object.FindAnyObjectByType<Presentation.Tools.PropTool>();
            HudRegistry.Register(new HudTool
            {
                Id = "transport.car-share-station", Group = parking, Order = 40, Name = Translations.Mark("Car sharing bays"), Icon = IconKind.Battery, Feature = Features.Parking,
                IsActive = () => FindProps() is Presentation.Tools.PropTool p && p.AssetId == carShare && p.IsOn(Presentation.Tools.PropTool.Mode.Single),
                Toggle = () =>
                {
                    Presentation.Tools.PropTool p = FindProps();
                    if (p == null) return;
                    if (p.AssetId == carShare && p.IsOn(Presentation.Tools.PropTool.Mode.Single)) p.Toggle(Presentation.Tools.PropTool.Mode.Single);
                    else
                    {
                        p.Pick(carShare);
                        if (!p.IsOn(Presentation.Tools.PropTool.Mode.Single)) p.Toggle(Presentation.Tools.PropTool.Mode.Single);
                    }
                },
                Hint = () => FindProps()?.Hint() ?? string.Empty,
            });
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
                // A kind whose trains only the vehicle packs bring (light rail, rack, maglev, vacuum tube: #420, #427)
                // is greyed while no loaded package offers one, rather than left out.
                TransitMode k = kind;
                HudRegistry.Register(new HudMenuOption
                {
                    Id = "transport.bus.line.kind." + k.ToString().ToLowerInvariant(), Group = buses, Row = "line kinds", Order = kindOrder++,
                    Name = LineKinds.Name(k), LucideIcon = KindIcon(k), Feature = KindFeature(k),
                    Value = KindCode(k) is string code ? new System.Func<string>(() => Translations.T(code)) : null,
                    IsSelected = () => tool.Is(TransportTool.Mode.Line) && tool.LineKind == k,
                    Refusal = () => MissingVehicle(k),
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

        static int s_EraFrame = -1;
        static int? s_EraYear;

        /// <summary>
        /// Why a type that opens in <paramref name="firstYear"/> cannot be built on the game's date (marked English), or null: its
        /// tool is greyed with it (issue #829, <see cref="TransportEra"/>). The scenario editor and a game with no clock refuse nothing.
        /// </summary>
        internal static string EraRefusal(int firstYear)
        {
            if (firstYear <= 0 || Core.GameSession.IsScenarioEditor) return null;
            // Asked each frame for every tool: the year is looked up once a frame.
            int frame = UnityEngine.Time.frameCount;
            if (frame != s_EraFrame)
            {
                s_EraFrame = frame;
                long? now = OpenSquare.Commands.AssetCalendar.Now();
                s_EraYear = now.HasValue ? Core.Calendar.GameCalendar.YearOf(now.Value) : (int?)null;
            }

            return TransportEra.Refusal(firstYear, s_EraYear);
        }

        /// <summary>The date's reason, then a map with no water to sail (marked English), or null: for the ferries.</summary>
        internal static string SailingRefusal(int firstYear) =>
            EraRefusal(firstYear) ?? TransportEra.WaterRefusal(Simulation.Utilities.UtilityEditor.MapHasWater());

        /// <summary>Why no line of a kind can be opened today for want of a vehicle (marked English), or null.</summary>
        static string MissingVehicle(TransitMode kind)
        {
            if (TransitVehicleCatalog.DefaultFor(kind) == null) return Translations.Mark("No vehicle for this kind of line is made yet.");
            long? now = OpenSquare.Commands.AssetCalendar.Now();
            return now.HasValue && TransitVehicleCatalog.DefaultFor(kind, now.Value) == null
                ? Translations.Mark("No vehicle of this kind can be ordered on this date.")
                : null;
        }

        static IconKind IconOf(TransportFacilityType type)
        {
            switch (type.Kind)
            {
                case TransportFacilityKind.SurfaceParking: return IconKind.SurfaceParking;
                case TransportFacilityKind.ParkingGarage: return IconKind.ParkingGarage;
                case TransportFacilityKind.UndergroundParking: return IconKind.UndergroundParking;
                case TransportFacilityKind.BusDepot: return IconKind.BusDepot;
                case TransportFacilityKind.BusStop:
                    if (type.ChargerKw > 0) return IconKind.Battery;
                    if (type.StopBays > 1) return IconKind.Transport;
                    return type.OffStreet || (type.AssetId?.Contains("shelter") ?? false) ? IconKind.BusShelter : IconKind.BusStop;
                case TransportFacilityKind.CoachTerminal: return IconKind.Coach;
                case TransportFacilityKind.TramDepot: return IconKind.TramDepot;
                case TransportFacilityKind.RailDepot: return IconKind.Warehouse;
                case TransportFacilityKind.FreightYard: return type.Sidings > 1 ? IconKind.Train : IconKind.Warehouse;
                default: return IconKind.Train;
            }
        }

        /// <summary>The feature a scenario locks a facility with: its kind's, a depot with a metro yard the metro's.</summary>
        static string FeatureOf(TransportFacilityType type)
        {
            if (type.IsParking) return Features.Parking;
            switch (type.Kind)
            {
                case TransportFacilityKind.TramDepot: return Features.Tram;
                case TransportFacilityKind.RailDepot: return type.Yards != null && type.Yards.Contains("metro") ? Features.Metro : Features.Rail;
                case TransportFacilityKind.RailStation:
                case TransportFacilityKind.FreightYard: return Features.Rail;
                default: return Features.Bus;
            }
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
            TransitMode.RackRailway => Translations.Mark("R"),
            TransitMode.Maglev => Translations.Mark("MG"),
            TransitMode.VacuumTube => Translations.Mark("VT"),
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
