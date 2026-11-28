using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a firm (issue #91): its industry and what it does, whether it
    /// is open now and its hours, what holds it back today (each outage at its
    /// premises and what it costs, inputs running short), its workers and
    /// wages by skill, last month's and this month's accounts, its cash and
    /// how it is doing, its premises and rent, its stock of each good it
    /// makes, uses or sells, and the deliveries on their way from its
    /// suppliers and to its customers.
    /// <para>
    /// The target's <see cref="InspectTarget.Id"/> is the firm's id and its
    /// entity the building it works in (or <see cref="Entity.Null"/>). Opened
    /// from the firm row of the building panel; a click on the city picks
    /// the building, so <see cref="TryPick"/> finds nothing and this
    /// inspector is not registered for clicks. Read only: the economy keeps
    /// two months of accounts per firm, so that is the history shown.
    /// </para>
    /// </summary>
    public sealed class FirmInspector : IInspector
    {
        public static readonly FirmInspector Instance = new FirmInspector();

        /// <summary>Deliveries listed each way before the rest are summed up.</summary>
        const int MaxShipmentRows = 5;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            return false;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            EconomySession.Current?.FirmById((int)target.Id) != null;

        /// <summary>Opens the inspect panel on a firm, working in <paramref name="building"/> (or Entity.Null).</summary>
        public static void Open(Entity building, int firmId)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(Instance, new InspectTarget(building, firmId));
        }

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            EconomyWorld economy = EconomySession.Current;
            Firm f = economy?.FirmById((int)target.Id);
            if (f == null || f.Industry == null)
            {
                return;
            }

            long now = CalendarNow(em);
            IndustryDef industry = f.Industry;
            view.Title(KindIcon(industry.Kind), Translations.T(industry.Name),
                Translations.T("{0} · founded on {1}", Translations.T(FirmFacts.Kind(industry.Kind)), GameDates.Day(f.FoundedMs)));

            Entity building = target.Entity;
            if (building != Entity.Null && em.Exists(building) && em.HasComponent<Building>(building))
            {
                Link(view.Row(IconKind.Building, Translations.T("Premises: {0}", BuildingName(em, building)), Translations.T("Click to look at the building")),
                    () => OpenBuilding(building));
            }

            Status(economy, f, now, view);
            HeldBack(economy, f, view);
            Workers(f, view);
            Money(economy, f, view);
            Goods(economy, f, view);
            Trade(economy, f, view);
        }

        // ---- Open, outlook ----

        static void Status(EconomyWorld economy, Firm f, long now, InspectView view)
        {
            OpeningHours hours = f.Hours;
            view.Row(IconKind.Clock, FirmFacts.OpenNow(f.State, f.WorkPermille, hours, now), FirmFacts.HoursText(hours));
            view.Row(IconKind.Calendar, FirmFacts.HoursText(hours),
                f.Industry.CustomerFacing ? Translations.T("Its staff come half an hour before it opens") : Translations.T("Its staff start within an hour and a half of opening"));

            Fact outlook = FirmFacts.Outlook(f.State, f.LossMonths, f.IdleMonths, f.Cash, f.LastMonth.Wages);
            string why = f.IdleMonths > 0
                ? Translations.N(f.IdleMonths, "Idle {0} month in a row; a firm closes after four", "Idle {0} months in a row; a firm closes after four")
                : f.LossMonths > 0
                    ? Translations.N(f.LossMonths, "Lost money {0} month in a row; three months of losses with no cash close it", "Lost money {0} months in a row; three months of losses with no cash close it")
                    : Translations.T("It grows when it sells well and is fully staffed, and shrinks when it loses money");
            view.Row(IconKind.Statistics, outlook, why);
        }

        // ---- What holds it back ----

        static void HeldBack(EconomyWorld economy, Firm f, InspectView view)
        {
            if (f.State != FirmState.Active)
            {
                return;
            }

            SiteServices services = economy.Services.Utilities.TryGetServices(f.SiteId, out SiteServices found) ? found : SiteServices.All;
            List<FirmHoldback> holdbacks = FirmFacts.Holdbacks(f.Industry, services);
            var shortInputs = new List<GoodDef>();
            if (f.Workers > 0 && f.Industry.Kind != IndustryKind.Retail)
            {
                foreach (GoodRate r in f.Industry.Inputs)
                {
                    GoodDef g = economy.Catalog.Goods[r.Good];
                    if (!g.IsService && f.Stock[r.Good] < r.MuPerWorkerDay * f.Workers) shortInputs.Add(g);
                }
            }

            if (holdbacks.Count == 0 && shortInputs.Count == 0 && f.WorkPermille >= FirmOutages.Full)
            {
                return;
            }

            view.Section(IconKind.Warning, Translations.T("Held back today"));
            if (f.WorkPermille < FirmOutages.Full)
            {
                view.Row(IconKind.Warning, f.WorkPermille == 0 ? Translations.T("Shut today: it cannot work at all") : Translations.T("Doing {0} of its usual work", DisplayUnits.Permille(f.WorkPermille)),
                    Translations.T("Checked each morning from the utilities at its premises"), f.WorkPermille == 0 ? FactTone.Bad : FactTone.Warning);
            }

            foreach (FirmHoldback h in holdbacks)
            {
                view.Row(HoldbackIcon(h.English), Translations.T(h.English),
                    h.WorkPermille == 0 ? Translations.T("On its own this shuts it") : Translations.T("On its own this leaves {0} of its usual work", DisplayUnits.Permille(h.WorkPermille)),
                    h.WorkPermille == 0 ? FactTone.Bad : FactTone.Warning);
            }

            foreach (GoodDef g in shortInputs)
            {
                view.Row(IconKind.Freight, Translations.T("Short of {0}", Translations.T(g.Name)),
                    Translations.T("Less than a day's worth in stock: it makes only what its inputs allow until deliveries arrive"), FactTone.Warning);
            }
        }

        // ---- Workers and wages ----

        static void Workers(Firm f, InspectView view)
        {
            int residents = 0, commuters = 0;
            long wages = 0;
            foreach (Employee e in f.Employees)
            {
                if (e.HouseholdId >= 0) residents++;
                else commuters++;
                wages += e.MonthlyWageCents;
            }

            view.Section(IconKind.Jobs, Translations.N(f.TargetWorkers, "{0} job", "{0} jobs"));
            Fact staffing = FirmFacts.Staffing(f.Workers, f.TargetWorkers);
            view.Row(IconKind.Work, Translations.T(staffing.English, f.Workers, f.TargetWorkers),
                Translations.T("{0} living in the city, {1} commuting in from outside. Its premises hold up to {2}.", residents, commuters, f.Capacity), staffing.Tone);
            if (f.Workers > 0)
            {
                view.Row(IconKind.Money, Translations.T("Wages: {0} a month", DisplayUnits.Money(wages / 100.0)),
                    Translations.T("{0} a month per worker on average", DisplayUnits.Money(wages / 100.0 / f.Workers)));
            }

            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                int want = f.TargetAt((SkillLevel)s);
                int have = 0;
                long pay = 0;
                foreach (Employee e in f.Employees)
                {
                    if ((int)e.Skill != s) continue;
                    have++;
                    pay += e.MonthlyWageCents;
                }

                if (want == 0 && have == 0) continue;
                string skill = Translations.TC("skill", HouseholdFacts.Skill(s));
                view.Row(IconKind.Briefcase,
                    have > 0 ? Translations.T("{0}: {1} of {2}, {3} a month each", skill, have, want, DisplayUnits.Money(pay / 100.0 / have)) : Translations.T("{0}: {1} of {2}", skill, have, want),
                    want > have ? Translations.N(want - have, "{0} job open", "{0} jobs open") : null,
                    want > have ? FactTone.Warning : FactTone.Normal);
            }
        }

        // ---- Money ----

        static void Money(EconomyWorld economy, Firm f, InspectView view)
        {
            view.Section(IconKind.Money, Translations.T("Accounts"));
            Accounts(Translations.T("Last month"), f.LastMonth, view);
            Accounts(Translations.T("This month so far"), f.ThisMonth, view);
            view.Row(IconKind.Savings, f.Cash < 0 ? Translations.T("Debt: {0}", DisplayUnits.Money(-f.Cash / 100.0)) : Translations.T("Cash: {0}", DisplayUnits.Money(f.Cash / 100.0)),
                null, f.Cash < 0 ? FactTone.Bad : FactTone.Normal);
            if (f.TaxReliefBp > 0 && f.TaxReliefUntilMs > economy.NowMs)
            {
                view.Row(IconKind.Tax, Translations.T("Tax relief: {0} off its business taxes", DisplayUnits.Permille(f.TaxReliefBp / 10)),
                    Translations.T("Granted when it was founded, until {0}", GameDates.Day(f.TaxReliefUntilMs)), FactTone.Good);
            }

            // Premises.
            if (economy.Services.Sites.TryGetSite(f.SiteId, out FirmSite site))
            {
                view.Row(IconKind.Building, Translations.T("Premises: {0}, rent {1} a month", DisplayUnits.Area(f.FloorAreaM2), DisplayUnits.Money(site.MonthlyRentCents / 100.0)),
                    site.AssessedValueCents > 0 ? Translations.T("Assessed at {0}", DisplayUnits.Money(site.AssessedValueCents / 100.0)) : null);
            }
            else
            {
                view.Row(IconKind.Building, Translations.T("Premises: {0}", DisplayUnits.Area(f.FloorAreaM2)));
            }
        }

        static void Accounts(string when, in FirmAccounts a, InspectView view)
        {
            long profit = a.Profit;
            view.Row(profit < 0 ? IconKind.Expense : IconKind.Income,
                profit < 0 ? Translations.T("{0}: {1} loss", when, DisplayUnits.Money(-profit / 100.0)) : Translations.T("{0}: {1} profit", when, DisplayUnits.Money(profit / 100.0)),
                Translations.T("Sales {0}, exports {1}\nInputs {2}, freight {3}, wages {4}, rent {5}, taxes {6}",
                    DisplayUnits.Money(a.Sales / 100.0), DisplayUnits.Money(a.Exports / 100.0), DisplayUnits.Money(a.Inputs / 100.0), DisplayUnits.Money(a.Freight / 100.0),
                    DisplayUnits.Money(a.Wages / 100.0), DisplayUnits.Money(a.Rent / 100.0), DisplayUnits.Money(a.Taxes / 100.0)),
                FirmFacts.ProfitTone(profit));
        }

        // ---- Goods ----

        static void Goods(EconomyWorld economy, Firm f, InspectView view)
        {
            IReadOnlyList<GoodDef> goods = economy.Catalog.Goods;
            IndustryDef industry = f.Industry;
            int workers = System.Math.Max(1, f.Workers);
            if (industry.Kind == IndustryKind.Retail)
            {
                view.Section(IconKind.Shop, Translations.T("On the shelves"));
                foreach (int g in industry.Sells)
                {
                    GoodDef good = goods[g];
                    long days = FirmFacts.StockTenthsOfDays(f.Stock[g], f.SoldYesterday[g]);
                    view.Row(IconKind.Package, Translations.T("{0}: {1} in stock, sold at {2}", Translations.T(good.Name), Quantity(f.Stock[g], good), DisplayUnits.Money(f.Price[g] / 100.0)),
                        Translations.T("Sold yesterday: {0}; on order: {1}; {2}", Quantity(f.SoldYesterday[g], good), Quantity(f.InTransit[g], good), DaysText(days)),
                        FirmFacts.StockTone(days));
                }

                return;
            }

            view.Section(IconKind.Factory, Translations.T("Makes"));
            foreach (GoodRate r in industry.Outputs)
            {
                GoodDef good = goods[r.Good];
                long daily = r.MuPerWorkerDay * workers;
                string tip = good.IsService
                    ? Translations.T("A service: what is not sold the same day is lost. Sold yesterday: {0}", Quantity(f.SoldYesterday[r.Good], good))
                    : Translations.T("{0} in stock; sold yesterday: {1}", Quantity(f.Stock[r.Good], good), Quantity(f.SoldYesterday[r.Good], good));
                view.Row(IconKind.Package, Translations.T("{0}: up to {1} a day, at {2}", Translations.T(good.Name), Quantity(daily, good), DisplayUnits.Money(f.Price[r.Good] / 100.0)), tip);
            }

            if (industry.Inputs.Count == 0)
            {
                return;
            }

            view.Section(IconKind.Import, Translations.T("Uses"));
            foreach (GoodRate r in industry.Inputs)
            {
                GoodDef good = goods[r.Good];
                long daily = r.MuPerWorkerDay * workers;
                if (good.IsService)
                {
                    view.Row(IconKind.Briefcase, Translations.T("{0}: {1} a day", Translations.T(good.Name), Quantity(daily, good)),
                        Translations.T("A service, bought each day where it is offered"));
                    continue;
                }

                long days = FirmFacts.StockTenthsOfDays(f.Stock[r.Good], daily);
                view.Row(IconKind.Package, Translations.T("{0}: {1} in stock, {2}", Translations.T(good.Name), Quantity(f.Stock[r.Good], good), DaysText(days)),
                    Translations.T("Uses {0} a day; on order: {1}", Quantity(daily, good), Quantity(f.InTransit[r.Good], good)),
                    FirmFacts.StockTone(days));
            }
        }

        // ---- Suppliers and customers ----

        static void Trade(EconomyWorld economy, Firm f, InspectView view)
        {
            var inbound = new List<Shipment>();
            var outbound = new List<Shipment>();
            economy.ShipmentsOf(f.Id, inbound, outbound);
            view.Section(IconKind.Freight, Translations.T("Deliveries on the way"));
            if (inbound.Count == 0 && outbound.Count == 0)
            {
                view.Note(Translations.T("Nothing on the way to or from it now. Services are bought and sold without deliveries."));
                return;
            }

            Shipments(economy, inbound, true, view);
            Shipments(economy, outbound, false, view);
        }

        static void Shipments(EconomyWorld economy, List<Shipment> shipments, bool toUs, InspectView view)
        {
            for (int i = 0; i < shipments.Count && i < MaxShipmentRows; i++)
            {
                Shipment s = shipments[i];
                GoodDef good = economy.Catalog.Goods[s.Good];
                string other = Party(economy, toUs ? s.FromFirm : s.ToFirm);
                view.Row(toUs ? IconKind.Import : IconKind.Export,
                    toUs ? Translations.T("{0} {1} from {2}", Quantity(s.QuantityMu, good), Translations.T(good.Name), other)
                         : Translations.T("{0} {1} to {2}", Quantity(s.QuantityMu, good), Translations.T(good.Name), other),
                    Translations.T("Sent on {0}, {1}", GameDates.Day(s.DispatchedMs), GameDates.Time(s.DispatchedMs)));
            }

            if (shipments.Count > MaxShipmentRows)
            {
                view.Note(toUs ? Translations.N(shipments.Count - MaxShipmentRows, "and {0} more delivery coming in", "and {0} more deliveries coming in")
                    : Translations.N(shipments.Count - MaxShipmentRows, "and {0} more delivery going out", "and {0} more deliveries going out"));
            }
        }

        /// <summary>Who is at the other end of a delivery: a firm by its industry, or outside the city.</summary>
        static string Party(EconomyWorld economy, int firmId)
        {
            Firm other = firmId >= 0 ? economy.FirmById(firmId) : null;
            return other?.Industry != null ? Translations.T(other.Industry.Name) : Translations.T("outside the city");
        }

        // ---- Helpers ----

        /// <summary>An amount in milli-units, with the good's unit.</summary>
        static string Quantity(long mu, GoodDef good) =>
            Translations.T("{0} {1}", DisplayUnits.Number(mu / 1000.0, "#,0.#"), good.Unit);

        static string DaysText(long tenths) =>
            tenths < 0 ? Translations.T("none used lately") : Translations.T("enough for {0} days", DisplayUnits.Number(tenths / 10.0, "0.#"));

        static void Link(VisualElement row, System.Action open)
        {
            row.Add(new Icon(IconKind.Next).Classes("os-lead-sm"));
            row.RegisterCallback<ClickEvent>(_ => open());
        }

        static void OpenBuilding(Entity building)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(BuildingInspector.Instance, new InspectTarget(building));
        }

        static string BuildingName(EntityManager em, Entity building)
        {
            Building b = em.GetComponentData<Building>(building);
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            return zone != null ? Translations.T(zone.Name) : Translations.T("Building");
        }

        static long CalendarNow(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        static IconKind KindIcon(IndustryKind kind) => kind switch
        {
            IndustryKind.Retail => IconKind.Shop,
            IndustryKind.Office => IconKind.Briefcase,
            IndustryKind.Service => IconKind.Handshake,
            _ => IconKind.Factory,
        };

        static IconKind HoldbackIcon(string english) => english switch
        {
            "No power at its premises" => IconKind.Electric,
            "No water at its premises" => IconKind.Water,
            "Broadband slower than businesses expect" => IconKind.Fibre,
            _ => IconKind.Rain,
        };
    }
}
