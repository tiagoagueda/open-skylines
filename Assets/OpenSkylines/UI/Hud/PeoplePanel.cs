using System;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The population info panel, opened from the residents count on the top
    /// bar (or H). Pictograms with numbers; every name is a tooltip. Shows
    /// what people do, births, deaths and migration this month, education and
    /// skills, health, religion, income, the age pyramid and the last two years.
    /// </summary>
    public sealed class PeoplePanel
    {
        const int HistoryMonths = 24;

        readonly Label m_Residents;
        readonly Label m_Households;
        readonly VisualElement m_Tiles;
        readonly VisualElement m_Education;
        readonly VisualElement m_Skills;
        readonly VisualElement m_Pyramid;
        readonly VisualElement m_History;
        readonly Label m_Empty;

        EntityQuery m_Query;
        World m_QueryWorld;
        float m_NextRefresh;

        public VisualElement Root { get; }
        public bool IsOpen { get; private set; }

        public PeoplePanel()
        {
            Root = Ui.Box("os-panel", "os-people", "os-col", "os-hidden");

            var header = Ui.Box("os-row", "os-people-header");
            var residents = Ui.Box("os-row");
            residents.Add(new Icon(IconKind.Residents).Classes("os-icon-lg", "os-lead"));
            m_Residents = Ui.Raw("0", "os-people-big");
            residents.Add(m_Residents);
            Ui.LocaliseTooltip(residents, "Residents");
            header.Add(residents);
            var households = Ui.Box("os-row", "os-people-households");
            households.Add(new Icon(IconKind.Home).Classes("os-lead-sm"));
            m_Households = Ui.Raw("0", "os-stat-value");
            households.Add(m_Households);
            Ui.LocaliseTooltip(households, "Households");
            header.Add(households);
            header.Add(Ui.Box("os-grow"));
            header.Add(Ui.IconButton(IconKind.Eye, "Look inside a household (again for the next one)", () => HouseholdInspector.OpenNext(), "os-tool"));
            header.Add(Ui.IconButton(IconKind.Close, "Close", () => SetOpen(false), "os-tool"));
            Root.Add(header);

            m_Empty = Ui.Text("Nobody lives here yet. Households move in when there are homes and jobs.", "os-note");
            Root.Add(m_Empty);

            m_Tiles = Ui.Box("os-people-grid");
            Root.Add(m_Tiles);

            m_Education = Ui.Box("os-people-bar");
            Root.Add(Labelled(IconKind.Graduate, "Education of adults: none, basic, secondary, university", m_Education));
            m_Skills = Ui.Box("os-people-bar");
            Root.Add(Labelled(IconKind.Work, "Skills of workers and job seekers: basic, skilled, professional, expert", m_Skills));

            m_Pyramid = Ui.Box("os-pyramid");
            Ui.LocaliseTooltip(m_Pyramid, "Age pyramid: men left, women right, five years a row");
            Root.Add(m_Pyramid);

            m_History = Ui.Box("os-spark");
            Ui.LocaliseTooltip(m_History, "Residents, last two years");
            Root.Add(m_History);
        }

        static VisualElement Labelled(IconKind icon, [Localised] string tooltip, VisualElement bar)
        {
            var row = Ui.Box("os-row", "os-people-row");
            row.Add(new Icon(icon).Classes("os-lead"));
            bar.AddToClassList("os-grow");
            row.Add(bar);
            Ui.LocaliseTooltip(row, tooltip);
            return row;
        }

        public void Toggle() => SetOpen(!IsOpen);

        public void SetOpen(bool open)
        {
            IsOpen = open;
            Root.SetShown(open);
            if (open)
            {
                PopulationStatsSystem.RecountNow = true;
                m_NextRefresh = 0f;
            }
        }

        /// <summary>Called every frame by the HUD; refreshes twice a second while open.</summary>
        public void Update()
        {
            if (!IsOpen || Time.unscaledTime < m_NextRefresh)
            {
                return;
            }

            m_NextRefresh = Time.unscaledTime + 0.5f;
            if (!TryRead(out PopulationStats stats, out DynamicBuffer<AgePyramidBand> pyramid, out DynamicBuffer<PopulationMonth> history))
            {
                return;
            }

            m_Residents.text = DisplayUnits.Count(stats.Residents);
            m_Households.text = DisplayUnits.Count(stats.Households);
            m_Empty.SetShown(stats.Residents == 0);

            m_Tiles.Clear();
            Tile(IconKind.Infant, stats.Infants, "Under school age");
            Tile(IconKind.Pupil, stats.Pupils, "Pupils");
            Tile(IconKind.Graduate, stats.Students, "University students");
            Tile(IconKind.Work, stats.Workers, "Workers");
            Tile(IconKind.JobSeeking, stats.JobSeekers, "Job seekers", DisplayUnits.Permille(stats.UnemploymentPermille));
            Tile(IconKind.Retired, stats.Retired, "Retired");
            Tile(IconKind.Baby, stats.BirthsThisMonth, "Births this month", null, stats.BirthsThisYear, "This year: {0}");
            Tile(IconKind.Died, stats.DeathsThisMonth, "Deaths this month", null, stats.DeathsThisYear, "This year: {0}");
            Tile(IconKind.Arrivals, stats.ArrivalsThisMonth, "Moved in this month", null, stats.ArrivalsThisYear, "This year: {0}");
            Tile(IconKind.Departures, stats.DeparturesThisMonth, "Moved away this month", null, stats.DeparturesThisYear, "This year: {0}");
            TileText(IconKind.Health, stats.AverageHealth.ToString(), "Average health (0 to 100)");
            TileText(IconKind.Religious, Percent(stats.Religious, stats.Residents), "Religious residents");
            TileText(IconKind.Money, DisplayUnits.Money(stats.MedianHouseholdIncomeCents / 100.0), "Median household income per month");
            TileText(IconKind.Opinion, stats.AverageSatisfaction.ToString(), "How happy households are here (0 to 100)");
            TileText(IconKind.Traffic, stats.AverageCommuteMinutes > 0 ? Translations.T("{0} min", stats.AverageCommuteMinutes) : "-", "Average commute");
            Tile(IconKind.Traffic, stats.Cars, "Cars households own", Translations.T("{0} electric", Percent(stats.ElectricCars, stats.Cars)), stats.CarFreeHouseholds, "Households without a car: {0}");
            TileText(IconKind.Calendar, DisplayUnits.Number(stats.AverageAgeTenths / 10.0, "0.0"), "Average age");

            Bar(m_Education, new[] { stats.EducationNone, stats.EducationBasic, stats.EducationSecondary, stats.EducationTertiary },
                new[] { Translations.Mark("No schooling"), Translations.Mark("Basic school"), Translations.Mark("Secondary school"), Translations.Mark("University") });
            Bar(m_Skills, new[] { stats.SkillBasic, stats.SkillSkilled, stats.SkillProfessional, stats.SkillExpert },
                new[] { Translations.Mark("skill", "Basic"), Translations.Mark("skill", "Skilled"), Translations.Mark("skill", "Professional"), Translations.Mark("skill", "Expert") }, "skill");
            DrawPyramid(pyramid);
            DrawHistory(history, stats.Residents);
        }

        void Tile(IconKind icon, int value, [Localised] string tooltip, string extra = null, int year = -1, [Localised] string yearFormat = null)
        {
            string text = extra == null ? DisplayUnits.Count(value) : Translations.T("{0} · {1}", DisplayUnits.Count(value), extra);
            var tile = TileText(icon, text, tooltip);
            if (year >= 0)
            {
                tile.tooltip += "\n" + Translations.T(yearFormat, DisplayUnits.Count(year));
            }
        }

        VisualElement TileText(IconKind icon, string text, [Localised] string tooltip)
        {
            var tile = Ui.Box("os-row", "os-people-tile");
            tile.Add(new Icon(icon).Classes("os-lead-sm"));
            tile.Add(Ui.Raw(text, "os-stat-value"));
            tile.tooltip = Translations.T(tooltip);
            m_Tiles.Add(tile);
            return tile;
        }

        static string Percent(int part, int whole) => whole == 0 ? "-" : DisplayUnits.Permille((int)(part * 1000L / whole));

        static void Bar(VisualElement bar, int[] values, string[] names, string context = null)
        {
            bar.Clear();
            int total = 0;
            foreach (int v in values) total += v;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == 0) continue;
                var segment = Ui.Box("os-people-segment", "os-seg-" + i);
                segment.style.flexGrow = values[i];
                string name = context == null ? Translations.T(names[i]) : Translations.TC(context, names[i]);
                segment.tooltip = Translations.T("{0}: {1} ({2})", name, DisplayUnits.Count(values[i]), Percent(values[i], total));
                bar.Add(segment);
            }
        }

        void DrawPyramid(DynamicBuffer<AgePyramidBand> bands)
        {
            m_Pyramid.Clear();
            int max = 1;
            for (int i = 0; i < bands.Length; i++)
            {
                max = Math.Max(max, Math.Max(bands[i].Male, bands[i].Female));
            }

            // Oldest at the top.
            for (int i = bands.Length - 1; i >= 0; i--)
            {
                AgePyramidBand b = bands[i];
                var row = Ui.Box("os-pyramid-row");
                var left = Ui.Box("os-pyramid-half", "os-pyramid-left");
                var men = Ui.Box("os-pyramid-male");
                men.style.width = Length.Percent(100f * b.Male / max);
                left.Add(men);
                var right = Ui.Box("os-pyramid-half");
                var women = Ui.Box("os-pyramid-female");
                women.style.width = Length.Percent(100f * b.Female / max);
                right.Add(women);
                row.Add(left);
                row.Add(right);
                int from = i * AgePyramidBand.Years;
                row.tooltip = i == bands.Length - 1
                    ? Translations.T("Aged {0} and over: men {1}, women {2}", from, DisplayUnits.Count(b.Male), DisplayUnits.Count(b.Female))
                    : Translations.T("Aged {0} to {1}: men {2}, women {3}", from, from + AgePyramidBand.Years - 1, DisplayUnits.Count(b.Male), DisplayUnits.Count(b.Female));
                m_Pyramid.Add(row);
            }
        }

        void DrawHistory(DynamicBuffer<PopulationMonth> history, int now)
        {
            m_History.Clear();
            int start = Math.Max(0, history.Length - (HistoryMonths - 1));
            int max = Math.Max(1, now);
            for (int i = start; i < history.Length; i++)
            {
                max = Math.Max(max, history[i].Residents);
            }

            for (int i = start; i < history.Length; i++)
            {
                PopulationMonth m = history[i];
                Spark(m.Residents, max, Translations.T("{0} {1}: residents {2}, births {3}, deaths {4}, moved in {5}, moved away {6}",
                    GameDates.MonthName(m.Month % 12 + 1), 1970 + m.Month / 12, DisplayUnits.Count(m.Residents), m.Births, m.Deaths, m.Arrivals, m.Departures));
            }

            Spark(now, max, Translations.T("Now: residents {0}", DisplayUnits.Count(now)));
        }

        void Spark(int value, int max, string tooltip)
        {
            var bar = Ui.Box("os-spark-bar");
            bar.style.height = Length.Percent(Math.Max(2f, 100f * value / max));
            bar.tooltip = tooltip;
            m_History.Add(bar);
        }

        bool TryRead(out PopulationStats stats, out DynamicBuffer<AgePyramidBand> pyramid, out DynamicBuffer<PopulationMonth> history)
        {
            stats = default;
            pyramid = default;
            history = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            if (m_QueryWorld != world)
            {
                m_Query = world.EntityManager.CreateEntityQuery(typeof(PeopleSingleton));
                m_QueryWorld = world;
            }

            if (!m_Query.TryGetSingletonEntity<PeopleSingleton>(out Entity e))
            {
                return false;
            }

            EntityManager em = world.EntityManager;
            stats = em.GetComponentData<PopulationStats>(e);
            pyramid = em.GetBuffer<AgePyramidBand>(e, true);
            history = em.GetBuffer<PopulationMonth>(e, true);
            return true;
        }

        /// <summary>Residents for the top bar, or -1 when there is no city.</summary>
        public int ResidentsNow()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return -1;
            }

            if (m_QueryWorld != world)
            {
                m_Query = world.EntityManager.CreateEntityQuery(typeof(PeopleSingleton));
                m_QueryWorld = world;
            }

            return m_Query.TryGetSingletonEntity<PeopleSingleton>(out Entity e)
                ? world.EntityManager.GetComponentData<PopulationStats>(e).Residents
                : -1;
        }
    }
}
