using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>trade</c> console command: electricity and water contracts with the neighbours (issue #245; see docs/COMMANDS.md).</summary>
    static class UtilityTradeConsole
    {
        const string UsageText = "Usage: trade | offers | sign <neighbour> power|water import|export <MW or L/s> <months> | end <contract>";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "trade",
                Usage = "| offers | sign <neighbour> power|water import|export <MW or L/s> <months> | end <contract>",
                Help = "Lists the contracts to buy or sell electricity and water with neighbouring municipalities and what they carried at the last check of the networks; shows what each neighbour offers through the interconnectors that reach it; signs a contract (capacity in MW or L/s, 6 to 120 months); or ends one early.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            switch (verb)
            {
                case "":
                    return Contracts();
                case "offers":
                    return Offers();
                case "sign":
                    return Sign(args);
                case "end":
                    if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return UsageText;
                    CommandQueue.Enqueue(new EndTradeContractCommand(id));
                    return Translations.T("Contract {0} ends from the next tick.", id);
                default:
                    return UsageText;
            }
        }

        static string Contracts()
        {
            UtilityTradeBook book = UtilityTradeSession.Of(MapSession.Current);
            if (book == null || book.Contracts.Count == 0 || !TryClock(out SimClock clock)) return Translations.T("No trade contracts with the neighbours. See 'trade offers'.");
            long month = GameCalendar.MonthNumber(clock.CalendarMs);
            var sb = new StringBuilder();
            foreach (TradeContract c in book.Contracts)
            {
                sb.Append(Translations.T("{0}: {1} {2} {3}, up to {4} at {5} a {6}, {7} months left",
                    c.Id, NeighbourName(c.Neighbour), Direction(c.Direction), KindName(c.Kind), Amount(c.Kind, c.Capacity),
                    Price(c.Kind, c.PriceMillicents), Unit(c.Kind), c.EndMonth - System.Math.Max(month, c.StartMonth))).Append('\n');
            }

            UtilityTradeMonth m = UtilityCostSystem.LastTrade;
            sb.Append(Translations.T("A month at the last check: bought {0} kWh of electricity and {1} m³ of water for {2}; sold {3} kWh and {4} m³ for {5}.",
                m.PowerImportKwh, m.WaterImportM3, MunicipalBudget.Money(m.ImportCents), m.PowerExportKwh, m.WaterExportM3, MunicipalBudget.Money(m.ExportCents)));
            return sb.ToString();
        }

        static string Offers()
        {
            if (!TryClock(out SimClock clock)) return Translations.T("No map is open.");
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            TerrainMap map = MapSession.Current;
            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            UtilityTradeBook book = UtilityTradeSession.Of(map);
            long month = GameCalendar.MonthNumber(clock.CalendarMs);

            // One line for each neighbour and utility, with every interconnector towards it.
            var links = new System.Collections.Generic.SortedDictionary<(byte, UtilityKind), long>();
            foreach (Interconnector l in UtilityTradeSystem.Interconnectors(em))
            {
                links.TryGetValue((l.Neighbour, l.Kind), out long c);
                links[(l.Neighbour, l.Kind)] = c + l.Capacity;
            }

            var sb = new StringBuilder();
            foreach (var pair in links)
            {
                var l = new Interconnector { Neighbour = pair.Key.Item1, Kind = pair.Key.Item2, Capacity = pair.Value };
                NeighbourMunicipality n = neighbours.Find(l.Neighbour);
                if (n == null) continue;
                TradeOffer buy = UtilityTrade.Offer(n, l.Kind, TradeDirection.Import, 12, RoadCostRules.Current, book, month);
                TradeOffer sell = UtilityTrade.Offer(n, l.Kind, TradeDirection.Export, 12, RoadCostRules.Current, book, month);
                sb.Append(Translations.T("{0} ({1}), {2} interconnectors of {3}: sells up to {4} at {5} a {6}, buys up to {7} at {8} a {6} (a year's contract)",
                    NeighbourName(l.Neighbour), l.Neighbour, KindName(l.Kind), Amount(l.Kind, l.Capacity),
                    Amount(l.Kind, buy.MaxCapacity), Price(l.Kind, buy.PriceMillicents), Unit(l.Kind),
                    Amount(l.Kind, sell.MaxCapacity), Price(l.Kind, sell.PriceMillicents))).Append('\n');
            }

            return sb.Length == 0
                ? Translations.T("No electricity or water connection of the city's own networks reaches a neighbour.")
                : sb.ToString().TrimEnd('\n');
        }

        static string Sign(string[] args)
        {
            if (args.Length < 6 || !byte.TryParse(args[1], NumberStyles.Integer, Inv, out byte neighbour) ||
                !double.TryParse(args[4], NumberStyles.Float, Inv, out double amount) || !int.TryParse(args[5], NumberStyles.Integer, Inv, out int months))
            {
                return UsageText;
            }

            UtilityKind kind;
            switch (args[2].ToLowerInvariant())
            {
                case "power": kind = UtilityKind.Power; break;
                case "water": kind = UtilityKind.Water; break;
                default: return UsageText;
            }

            TradeDirection direction;
            switch (args[3].ToLowerInvariant())
            {
                case "import": direction = TradeDirection.Import; break;
                case "export": direction = TradeDirection.Export; break;
                default: return UsageText;
            }

            // MW of electricity, L/s of water.
            long capacity = (long)System.Math.Round(amount * (kind == UtilityKind.Power ? 1_000_000.0 : 1000.0));
            CommandQueue.Enqueue(new SignTradeContractCommand(neighbour, kind, direction, capacity, months));
            return Translations.T("The contract is signed from the next tick, unless the neighbour refuses; see 'trade'.");
        }

        static string NeighbourName(byte number)
        {
            string name = TerritoryLayer.NameOf(MapSession.Current, number);
            return string.IsNullOrEmpty(name) ? Translations.T("Neighbouring municipality {0}", number) : name;
        }

        static string KindName(UtilityKind kind) => kind == UtilityKind.Power ? Translations.T("electricity") : Translations.T("water");

        static string Direction(TradeDirection d) => d == TradeDirection.Import ? Translations.T("sells the city") : Translations.T("buys from the city");

        /// <summary>Electricity is priced a MWh (thousandths of a cent a kWh are cents a MWh), water a m³.</summary>
        static string Unit(UtilityKind kind) => kind == UtilityKind.Power ? Translations.T("MWh") : Translations.T("m³");

        static string Price(UtilityKind kind, long millicents) =>
            MunicipalBudget.Money(kind == UtilityKind.Power ? millicents : (millicents + 500) / 1000);

        static bool TryClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null) return false;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() != 1) return false;
            clock = q.GetSingleton<SimClock>();
            return true;
        }

        static string Amount(UtilityKind kind, long amount) => kind == UtilityKind.Power ? UtilityHud.Watts(amount) : UtilityHud.LitresPerSecond(amount);
    }
}
