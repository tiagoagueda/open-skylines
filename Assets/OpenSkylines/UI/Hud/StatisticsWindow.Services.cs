using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The Services tab (emergency response times per district, issue #741;
    /// waste at a glance, issue #743) and the Utilities tab's demand against
    /// capacity (issue #746).
    /// </summary>
    public sealed partial class StatisticsWindow
    {
        /// <summary>The most districts the response time chart shows: those with the most calls.</summary>
        const int ChartDistricts = 8;

        /// <summary>The most services the chart has series for (the chart's colours).</summary>
        const int ChartServices = 6;

        static string ServicesSignature()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            string districts = MapSession.HasMap ? MapSession.Current.Districts.Revision + "." + MapSession.Current.DistrictCells.Revision : "-";
            return (ServiceDispatchSystem.Of(world)?.Responses.Revision ?? 0) + "/" + (WasteCollectionSystem.Of(world)?.Version ?? 0)
                   + "/" + (ServiceDispatchSystem.Of(world)?.VehiclesOut ?? 0) + "/" + districts;
        }

        void FillServices(VisualElement body)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(world);
            FillResponseTimes(body, dispatcher);
            FillWaste(body, WasteCollectionSystem.Of(world), WasteFacilitySystem.Of(world), dispatcher);
        }

        // ---------- Emergency response times ----------

        static void FillResponseTimes(VisualElement body, ServiceDispatcher dispatcher)
        {
            Heading(body, IconKind.Clock, "Emergency response times");
            if (dispatcher == null || dispatcher.Responses.Count == 0 || !MapSession.HasMap)
            {
                Note(body, "No emergency calls yet.");
                return;
            }

            TerrainMap map = MapSession.Current;
            ResponseReport report = ResponseReport.Of(dispatcher.Responses.Samples, (x, z) => ResponseTimeOverlay.DistrictAt(map, x, z));
            body.Add(Ui.Raw(Translations.T("From the call to the first vehicle there, over the latest emergency calls ({0}). The Emergency response times map mode shows them by district.",
                DisplayUnits.Count(dispatcher.Responses.Count)), "os-note"));

            body.Add(Ui.Text("The whole municipality", "os-district-heading"));
            AddResponseRows(body, report, ResponseReport.Everywhere);
            if (map.Districts.Count == 0)
            {
                Note(body, "Draw districts to compare them.");
                return;
            }

            // Mean minutes by district (a column each) and service (a series each).
            List<District> charted = map.Districts.All.Where(d => report.Of(d.Id).Answered > 0)
                .OrderByDescending(d => report.Of(d.Id).Calls).Take(ChartDistricts).OrderBy(d => d.Id).ToList();
            List<string> services = report.Categories.OrderByDescending(c => report.Of(ResponseReport.Everywhere, c).Calls).Take(ChartServices).ToList();
            if (charted.Count > 0)
            {
                var series = new ChartSeries[services.Count];
                for (int s = 0; s < services.Count; s++)
                {
                    var minutes = new double[charted.Count];
                    for (int i = 0; i < charted.Count; i++)
                    {
                        ResponseFigures f = report.Of(charted[i].Id, services[s]);
                        minutes[i] = f.Answered == 0 ? double.NaN : f.MeanMinutes;
                    }

                    ServiceCategory category = ServiceRegistry.Current.FindCategory(services[s]);
                    series[s] = new ChartSeries(category?.Name ?? services[s], minutes);
                }

                AddChart(body, ChartKind.Bar, charted.Select(d => d.Name).ToArray(), null,
                    v => Translations.T("{0} min", DisplayUnits.Number(v, "0.#")), v => DisplayUnits.Number(v, "0.#"), series);
            }

            foreach (District d in map.Districts.All)
            {
                if (report.Of(d.Id).Calls == 0) continue;
                body.Add(Ui.Raw(d.Name, "os-district-heading"));
                AddResponseRows(body, report, d.Id);
            }

            if (report.Of(DistrictSet.None).Calls > 0)
            {
                body.Add(Ui.Text("Outside any district", "os-district-heading"));
                AddResponseRows(body, report, DistrictSet.None);
            }
        }

        static void AddResponseRows(VisualElement body, ResponseReport report, int district)
        {
            foreach (string id in report.Categories)
            {
                ResponseFigures f = report.Of(district, id);
                if (f.Calls == 0) continue;
                string line = f.Answered == 0
                    ? Translations.T("{0}: no vehicle came to any of the calls ({1}).", ResponseTimeOverlay.CategoryName(id), DisplayUnits.Count(f.Unanswered))
                    : Translations.T("{0}: {1} min on average, slowest {2} min; calls answered: {3}; no vehicle came: {4}.", ResponseTimeOverlay.CategoryName(id),
                        DisplayUnits.Number(f.MeanMinutes, "0.#"), DisplayUnits.Number(f.SlowestSeconds / 60.0, "0.#"),
                        DisplayUnits.Count(f.Answered), DisplayUnits.Count(f.Unanswered));
                body.Add(Ui.Raw(line, "os-note"));
            }
        }

        // ---------- Waste ----------

        static string Tonnes(long grams) => DisplayUnits.Mass(grams / 1_000_000.0);

        static void FillWaste(VisualElement body, WasteLedger ledger, WasteFacilities facilities, ServiceDispatcher dispatcher)
        {
            Heading(body, IconKind.Remove, "Waste");
            if (ledger == null || (ledger.Count == 0 && ledger.Stats.GeneratedGrams == 0))
            {
                Note(body, "No waste yet: buildings make it each day.");
                return;
            }

            WasteGlance glance = WasteGlance.Of(ledger, facilities);
            int fleet = 0, free = 0;
            var names = new Dictionary<long, string>();
            if (dispatcher != null)
            {
                foreach (ServicePoint p in dispatcher.Buildings)
                {
                    ServiceType type = dispatcher.Registry.Find(p.TypeKey);
                    if (type == null) continue;
                    names[p.Id] = type.Name;
                    if (type.CategoryId != WasteRules.Category) continue;
                    fleet += dispatcher.Fleet(p.Id);
                    free += dispatcher.Free(p.Id);
                }
            }

            VisualElement top = Stats(body);
            StatTile(top, IconKind.Building, DisplayUnits.Permille(glance.CoveragePermille), "Collection coverage: buildings whose waste still fits in their bins");
            StatTile(top, IconKind.Remove, Tonnes(glance.WaitingGrams), "Waste waiting at buildings");
            StatTile(top, IconKind.Calendar, Tonnes(glance.DailyGrams), "Waste made a day");
            body.Add(Ui.Raw(Translations.T("Buildings with too much waste piled up: {0} of {1}. Refuse trucks free: {2} of {3}.",
                DisplayUnits.Count(glance.Buildings - glance.KeptUp), DisplayUnits.Count(glance.Buildings),
                DisplayUnits.Count(free), DisplayUnits.Count(fleet)), "os-note"));

            Heading(body, IconKind.Remove, "Where waste has gone, since the game began");
            if (glance.Delivered == 0)
            {
                Note(body, "No truck has brought any back yet.");
            }
            else
            {
                string[] places =
                {
                    Translations.T("Recycled"), Translations.T("Composted"), Translations.T("Burned"), Translations.T("Landfill"), Translations.T("Sent out of the city"),
                };
                AddChart(body, ChartKind.Bar, places, null, v => DisplayUnits.Mass(v), Short,
                    new ChartSeries("Tonnes", new[]
                    {
                        glance.Recycled / 1e6, glance.Composted / 1e6, glance.Incinerated / 1e6, glance.Landfilled / 1e6, glance.SentAway / 1e6,
                    }));
            }

            Heading(body, IconKind.Building, "How full the waste facilities are");
            if (glance.Facilities.Count == 0)
            {
                Note(body, "No waste facility: what the trucks collect is sent out of the city. A new one shows from its first day.");
                return;
            }

            foreach (WasteFacilityFill f in glance.Facilities)
            {
                string name = f.Key < 0 ? Translations.T("Waste-to-energy plant")
                    : names.TryGetValue(f.Key, out string typeName) ? Translations.T(typeName)
                    : Translations.T(WasteFacilitySpec.Name(f.Kind));
                string full = DisplayUnits.Permille(f.FillPermille);
                string line = f.Kind == WasteFacilityKind.Landfill
                    ? Translations.T("{0}: {1} full ({2} of {3}).", name, full, Tonnes(f.UsedGrams), Tonnes(f.CapacityGrams))
                    : Translations.T("{0}: {1} of a day's capacity used yesterday ({2} of {3}).", name, full, Tonnes(f.UsedGrams), Tonnes(f.CapacityGrams));
                if (!f.Working) line += " " + Translations.T("Closed or without staff.");
                body.Add(Ui.Raw(line, "os-note"));
            }
        }

        // ---------- Demand against capacity ----------

        void FillDemandOutlook(VisualElement body)
        {
            // The residents' growth stands in for demand's until two years of it are kept.
            var residents = new List<int>();
            int year = 0;
            if (TryReadPeople(out PopulationStats stats, out _, out DynamicBuffer<PopulationMonth> people))
            {
                for (int i = 0; i < people.Length; i++) residents.Add(people[i].Residents);
                residents.Add(stats.Residents);
                year = 1970 + (int)(GameCalendar.MonthNumber(stats.Day * GameCalendar.MsPerDay) / 12);
            }

            FillOneOutlook(body, 0, IconKind.Utilities, "Power: demand against capacity",
                UtilityStatus.Power, UtilityHud.Watts, residents, year);
            FillOneOutlook(body, 1, IconKind.Water, "Water: demand against capacity",
                UtilityStatus.Water, UtilityHud.LitresPerSecond, residents, year);
        }

        static void FillOneOutlook(VisualElement body, int kind, IconKind icon, [Localised] string title, UtilityTotals now,
            Func<long, string> unit, List<int> residents, int year)
        {
            IReadOnlyList<UtilityMonth> history = NetworkHistorySession.Current.Utilities;
            if (now.Demand <= 0 && now.Capacity <= 0) return;

            string Format(double v) => unit((long)v);
            Heading(body, icon, title);

            // The months that kept their capacity.
            List<UtilityMonth> kept = history.Where(m => m.Capacity != null).ToList();
            if (kept.Count > 0)
            {
                AddMonths(body, kind, kept, Format);
            }

            DemandOutlook outlook = DemandOutlook.Of(history, kind, now.Demand, now.Capacity, residents);
            var labels = new string[DemandOutlook.Years + 1];
            var capacity = new double[DemandOutlook.Years + 1];
            for (int y = 0; y <= DemandOutlook.Years; y++)
            {
                labels[y] = y == 0 ? Translations.T("Now") : year > 0 ? (year + y).ToString(Translations.Culture) : "+" + y;
                capacity[y] = outlook.Capacity;
            }

            AddChart(body, ChartKind.Line, labels, null, Format, Format,
                new ChartSeries("Expected peak demand", outlook.Demand), new ChartSeries("Capacity as it is now", capacity));

            string growth = DisplayUnits.Number(outlook.GrowthPermille / 10.0, "0.#");
            string basis = outlook.Basis switch
            {
                OutlookBasis.Demand => Translations.T("Demand carried forward at {0} % a year, its growth over the last year.", growth),
                OutlookBasis.Residents => Translations.T("Demand carried forward at {0} % a year, as the residents have grown lately.", growth),
                _ => Translations.T("Too little history to see a trend: demand is shown as it is now."),
            };
            string verdict = outlook.ShortfallYear switch
            {
                -1 => Translations.T("Capacity as it is now covers it for the years shown."),
                0 => Translations.T("Peak demand is already over capacity."),
                1 => Translations.T("Peak demand passes capacity within a year."),
                int y => Translations.T("Peak demand passes capacity in {0} years.", y),
            };
            body.Add(Ui.Raw(basis + " " + verdict, "os-note"));
        }

        static void AddMonths(VisualElement body, int kind, List<UtilityMonth> months, Func<double, string> format)
        {
            int n = months.Count;
            var labels = new string[n];
            var titles = new string[n];
            var at = new int[n];
            double[] demand = new double[n], peak = new double[n], capacity = new double[n];
            for (int i = 0; i < n; i++)
            {
                UtilityMonth m = months[i];
                at[i] = m.Month;
                labels[i] = MonthLabel(m.Month);
                titles[i] = MonthTitle(m.Month);
                demand[i] = m.Demand[kind];
                peak[i] = m.PeakOf(kind);
                capacity[i] = m.Capacity[kind];
            }

            MarkEvents(AddChart(body, ChartKind.Line, labels, titles, format, format,
                new ChartSeries("Average demand", demand), new ChartSeries("Highest demand", peak), new ChartSeries("Average capacity", capacity)), at);
        }
    }
}
