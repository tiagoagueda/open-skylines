using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Signs a contract with a neighbouring municipality to buy or sell
    /// electricity or water (issue #245) at the price the neighbour offers now
    /// (<see cref="UtilityTrade.Offer"/>). Refused, with <see cref="Reason"/>,
    /// without a map, a neighbour of that number, or an interconnector of
    /// that utility towards it, and for more than the neighbour will take.
    /// </summary>
    public sealed class SignTradeContractCommand : ISimCommand
    {
        public readonly byte Neighbour;
        public readonly UtilityKind Kind;
        public readonly TradeDirection Direction;
        public readonly long Capacity;
        public readonly int Months;

        public TradeContract Signed { get; private set; }
        public string Reason { get; private set; }

        public SignTradeContractCommand(byte neighbour, UtilityKind kind, TradeDirection direction, long capacity, int months)
        {
            Neighbour = neighbour;
            Kind = kind;
            Direction = direction;
            Capacity = capacity;
            Months = months;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || !UtilityTrade.Tradable(Kind))
            {
                Reason = Translations.Mark("There is no such neighbour to trade with.");
                return;
            }

            SimClock clock;
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() != 1)
                {
                    Reason = Translations.Mark("There is no such neighbour to trade with.");
                    return;
                }

                clock = q.GetSingleton<SimClock>();
            }

            NeighbourMunicipality neighbour = NeighbourSession.For(map, map.Territory, clock.WorldSeed).Find(Neighbour);
            if (neighbour == null || neighbour.Governed) // a governed neighbour's network is the city's own (issue #305)
            {
                Reason = Translations.Mark("There is no such neighbour to trade with.");
                return;
            }

            bool linked = false;
            foreach (Interconnector l in UtilityTradeSystem.Interconnectors(entityManager))
            {
                linked |= l.Neighbour == Neighbour && l.Kind == Kind;
            }

            if (!linked)
            {
                Reason = Translations.Mark("No interconnector of the city's own network reaches that neighbour.");
                return;
            }

            long month = GameCalendar.MonthNumber(clock.CalendarMs);
            UtilityTradeBook book = UtilityTradeSession.For(map);
            TradeOffer offer = UtilityTrade.Offer(neighbour, Kind, Direction, Months, RoadCostRules.Current, book, month);
            Signed = book.Sign(offer, Capacity, Months, month, out string reason);
            Reason = reason;
        }
    }

    /// <summary>Ends a trade contract with a neighbour before its term is over (issue #245).</summary>
    public sealed class EndTradeContractCommand : ISimCommand
    {
        public readonly int Id;

        public string Reason { get; private set; }

        public EndTradeContractCommand(int id) => Id = id;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            UtilityTradeBook book = MapSession.HasMap ? UtilityTradeSession.Of(MapSession.Current) : null;
            if (book == null || !book.End(Id)) Reason = Translations.Mark("There is no trade contract with that number.");
        }
    }
}
