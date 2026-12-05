using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Transit;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The lines panel's fleet view (issue #613): the city's own company's
    /// vehicles by type, how many are in service, spare, idle or held, their
    /// age, condition and worth; buying more, and selling an idle one, the
    /// oldest, or all those past their service life, through
    /// <see cref="BuyTransitVehiclesCommand"/> and <see cref="SellTransitVehiclesCommand"/>.
    /// Below, the types on sale it owns none of.
    /// </summary>
    public sealed partial class LinesPanel
    {
        bool m_ShowFleet;
        int m_ShownFleet;

        /// <summary>The last purchase sent, to show why it was refused.</summary>
        BuyTransitVehiclesCommand m_BuySent;

        void ToggleFleet()
        {
            m_ShowFleet = !m_ShowFleet;
            if (m_ShowFleet) m_ShowFares = m_ShowRobotaxi = false;
            m_BuySent = null;
            m_ShownVersion = uint.MaxValue;
        }

        static TransportSystem Transport()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? TransportSystem.Of(world) : null;
        }

        static long TodayNumber()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Core.SimClock>());
            return query.TryGetSingleton(out Core.SimClock clock) ? Core.Calendar.GameCalendar.DayNumber(clock.CalendarMs) : 0;
        }

        /// <summary>True while the fleet view shows and the fleet (or the answer to a purchase) changed since it was drawn.</summary>
        bool FleetChanged()
        {
            if (!m_ShowFleet) return false;
            int hash = 17;
            TransportSystem transport = Transport();
            if (transport != null)
            {
                foreach (FleetVehicle v in transport.Fleet.Vehicles) hash = hash * 31 + v.Id * 8 + (int)v.State;
            }

            hash = hash * 31 + (m_BuySent?.Reason?.GetHashCode() ?? 0);
            if (hash == m_ShownFleet) return false;
            m_ShownFleet = hash;
            return true;
        }

        void BuildFleet()
        {
            m_Detail.Add(SectionTitle(IconKind.Transport, "Fleet: the city's own company's vehicles, by type; lines buy what they lack on their own"));
            TransportSystem transport = Transport();
            if (transport == null) return;
            if (m_BuySent?.Reason != null) m_Detail.Add(Ui.Raw(Translations.T(m_BuySent.Reason), "os-error"));
            long day = TodayNumber();
            long? today = AssetCalendar.Now();
            var owned = new HashSet<string>();
            var pastLife = new List<int>();
            List<FleetTypeSummary> fleet = FleetSummary.ByType(transport.Fleet.Vehicles, day, TransportSystem.PaidByCity);
            if (fleet.Count == 0) m_Detail.Add(Ui.Text("The city's company owns no vehicles yet.", "os-note"));
            foreach (FleetTypeSummary s in fleet)
            {
                owned.Add(s.TypeId);
                pastLife.AddRange(s.PastLife);
                TransitVehicleType type = TransitVehicleCatalog.Type(s.TypeId);
                string name = type != null ? Translations.T(type.Name) : s.TypeId;
                var head = Ui.Box("os-row", "os-lines-section");
                if (type != null) head.Add(new Icon(ModeIcon(type)).Classes("os-lead-sm"));
                head.Add(Ui.Raw(name, "os-grow"));
                head.Add(Ui.Raw(s.Owned.ToString(Translations.Culture), "os-stat-value"));
                head.tooltip = Translations.T("{0}: {1} in service, {2} spare, {3} idle, {4} in the workshop or charging; {5} years old on average, condition {6} %, {7} past their service life; worth {8}",
                    name, s.InService, s.Spare, s.Idle, s.Held, DisplayUnits.Number(s.AverageAgeYears, "0.0"), s.AverageConditionBp / 100, s.PastLife.Count,
                    MunicipalBudget.Money(s.ValueCents));
                m_Detail.Add(head);

                var row = Ui.Box("os-row", "os-lines-section");
                row.style.flexWrap = Wrap.Wrap;
                row.Add(Ui.Raw(Translations.T("{0} in service, {1} idle", s.InService, s.Idle), "os-note"));
                row.Add(Ui.Box("os-grow"));
                if (type != null && OnSale(type, today)) row.Add(BuyButton(type));
                if (s.IdleToSell != 0)
                {
                    int idle = s.IdleToSell;
                    row.Add(Ui.Button("Sell an idle one", () => CommandQueue.Enqueue(new SellTransitVehiclesCommand(new[] { idle }))));
                }

                int oldest = s.Oldest;
                Button sellOldest = Ui.Button("Sell the oldest", () => CommandQueue.Enqueue(new SellTransitVehiclesCommand(new[] { oldest })));
                Ui.LocaliseTooltip(sellOldest, "Sells the oldest of these, whatever it is doing: a line that loses one buys a new one in its place");
                row.Add(sellOldest);
                m_Detail.Add(row);
                if (type != null) BuildRenewal(transport, type, today); // auto-replace of worn ones (issue #719)
            }

            BuildOtherRenewals(transport, owned, today);

            if (pastLife.Count > 0)
            {
                var old = Ui.Box("os-row", "os-lines-section");
                old.Add(Ui.Raw(Translations.T("{0} past their service life", pastLife.Count), "os-grow"));
                int[] ids = pastLife.ToArray();
                Button sell = Ui.Button("Sell them all", () => CommandQueue.Enqueue(new SellTransitVehiclesCommand(ids)));
                Ui.LocaliseTooltip(sell, "Lines that lose one buy a new one in its place");
                old.Add(sell);
                m_Detail.Add(old);
            }

            m_Detail.Add(SectionTitle(IconKind.Plus, "Other vehicles on sale: bought ahead, they wait idle for a line of their type"));
            foreach (TransitVehicleType type in TransitVehicleCatalog.Types)
            {
                if (owned.Contains(type.Id) || type.Mode == TransitMode.Freight || !OnSale(type, today)) continue;
                var row = Ui.Box("os-row", "os-lines-section");
                row.Add(new Icon(ModeIcon(type)).Classes("os-lead-sm"));
                row.Add(Ui.Raw(Translations.T(type.Name), "os-grow"));
                row.Add(BuyButton(type));
                m_Detail.Add(row);
            }
        }

        static bool OnSale(TransitVehicleType type, long? today) =>
            !today.HasValue || TransitVehicleCatalog.Offered(type, today.Value);

        Button BuyButton(TransitVehicleType type)
        {
            string id = type.Id;
            var buy = new Button(() =>
            {
                m_BuySent = new BuyTransitVehiclesCommand(id);
                CommandQueue.Enqueue(m_BuySent);
            });
            buy.AddToClassList("os-row");
            buy.Add(new Icon(IconKind.Plus).Classes("os-icon-sm"));
            buy.Add(Ui.Raw(Short(type.PurchaseCents), "os-vehicle-card-small"));
            buy.tooltip = Translations.T("Buy one {0} for {1}", Translations.T(type.Name), MunicipalBudget.Money(type.PurchaseCents));
            return buy;
        }
    }
}
