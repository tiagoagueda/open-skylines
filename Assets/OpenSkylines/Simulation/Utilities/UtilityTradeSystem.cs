using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Trade in electricity and water with the neighbours (issue #245), once a
    /// calendar month: the city receives what it sold over the month just
    /// ended, at the rate of the last solve (<see cref="UtilityCostSystem.LastTrade"/>,
    /// on the budget line <see cref="ExportLine"/>), then the contracts whose
    /// term is over end. What it buys under contract is a monthly cost that
    /// <see cref="UtilityCostSystem"/> keeps up to date. Nothing is booked in
    /// the scenario editor.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(UtilityCostSystem))]
    public sealed partial class UtilityTradeSystem : SystemBase
    {
        /// <summary>The budget line of electricity and water sold to neighbours.</summary>
        public const string ExportLine = "trade:utilities";

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewMonth || !MapSession.HasMap) return;
            UtilityTradeBook book = UtilityTradeSession.Of(MapSession.Current);
            if (book == null || book.Contracts.Count == 0) return;

            MunicipalBudget budget = GameSession.IsScenarioEditor ? null : EconomySession.Current?.Budget;
            budget?.Receive(ExportLine, UtilityCostSystem.LastTrade.ExportCents);
            book.Expire(GameCalendar.MonthNumber(clock.CalendarMs));
        }

        /// <summary>
        /// The interconnectors the city trades through: its electricity and
        /// water outside connections into networks it runs itself
        /// (<see cref="UtilityCosts.CityBuys"/>), each with the neighbour it
        /// reaches and its capacity, in entity order.
        /// </summary>
        public static List<Interconnector> Interconnectors(EntityManager em)
        {
            var links = new List<Interconnector>();
            TerrainMap map = MapSession.Current;
            if (map == null) return links;
            UtilityRules rules = UtilityRules.Current;
            UtilityNetworks networks = UtilityEditor.GetNetworks(em);
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>());
            using NativeArray<UtilityFacility> all = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            foreach (UtilityFacility f in all)
            {
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                if (type == null || !UtilityTrade.Tradable(type.Kind) || !UtilityCosts.CityBuys(type, rules, layer => networks.Operator(layer, rules))) continue;
                byte neighbour = UtilityTrade.NeighbourAt(map.Territory, f.Position.x, f.Position.z);
                if (neighbour == 0) continue;
                links.Add(new Interconnector { Neighbour = neighbour, Kind = type.Kind, Capacity = f.CapacityOverride > 0 ? f.CapacityOverride : type.Capacity });
            }

            return links;
        }
    }

    /// <summary>
    /// The trade contracts with the neighbours (issue #245) as
    /// <see cref="UtilityTradeBook.Write"/> writes them: each contract's
    /// neighbour, utility, direction, capacity, price, start and term. A game
    /// that never traded writes none; a save made before trade existed opens
    /// with no contracts.
    /// </summary>
    [SaveSection]
    public sealed class UtilityTradeSaveSection : SaveSection
    {
        public override string Id => "utilities.trade";
        public override int Version => UtilityTrade.SaveVersion;

        /// <summary>After the utility networks (150) and the neighbours (6).</summary>
        public override int Order => 168;

        public override void Write(SaveWriter w)
        {
            UtilityTradeBook book = MapSession.HasMap ? UtilityTradeSession.Of(MapSession.Current) : null;
            w.Out.Write(book != null);
            book?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (r.In.ReadBoolean()) UtilityTradeSession.Set(MapSession.Current, UtilityTradeBook.Read(r.In, r.Version));
            else UtilityTradeSession.Clear();
        }

        public override void ReadMissing(SaveReader r) => UtilityTradeSession.Clear();
    }
}
