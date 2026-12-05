using System;
using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Districts;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.People;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Scripting;
using OpenSquare.Simulation.Chronicle;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The debrief's page in the scenario-end dialog (issue #661,
    /// <see cref="ScenarioDebrief"/>): what went well, what failed, and the
    /// key moments, which "Replay" steps through one at a time with the date
    /// and the residents of that month. Read-only.
    /// </summary>
    public static class ScenarioDebriefPage
    {
        /// <summary>How long the replay stays on a moment, milliseconds.</summary>
        const long StepMs = 2500;

        /// <summary>What the running game holds about its scenario; null when there is nothing to read.</summary>
        public static DebriefInput Read(EntityManager em)
        {
            if (!RulesStateAccess.TryGet(em, out Entity rules)) return null;
            var input = new DebriefInput { StartMs = GameSetup.Current.StartCalendarMs, Events = ChronicleSession.Current.Events };
            using (EntityQuery clock = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (clock.TryGetSingleton(out SimClock now)) input.EndMs = now.CalendarMs;
            }

            var results = new Dictionary<string, ObjectiveResult>(StringComparer.Ordinal);
            foreach (ObjectiveResult r in em.GetBuffer<ObjectiveResult>(rules, true)) results[r.Id.ToString()] = r;

            Scenario scenario = Scenarios.Current;
            if (scenario != null)
            {
                foreach (Objective o in scenario.Objectives)
                {
                    bool settled = results.TryGetValue(o.Id, out ObjectiveResult result);
                    input.Objectives.Add(new DebriefObjective
                    {
                        Text = o.Text, Optional = o.Optional, Settled = settled, Failed = settled && result.Failed, CalendarMs = settled ? result.CalendarMs : 0,
                    });
                }
            }

            foreach (UnlockedFeature u in em.GetBuffer<UnlockedFeature>(rules, true))
            {
                string id = u.Id.ToString();
                string message = null;
                if (scenario != null)
                {
                    foreach (UnlockRule rule in scenario.Unlocks)
                    {
                        if (rule.Feature == id) message = rule.Message;
                    }
                }

                input.Unlocks.Add(new DebriefUnlock { Text = message ?? Translations.T("Unlocked: {0}", id), CalendarMs = u.CalendarMs });
            }

            using (EntityQuery people = em.CreateEntityQuery(ComponentType.ReadOnly<PopulationStats>(), ComponentType.ReadOnly<PopulationMonth>()))
            {
                if (people.CalculateEntityCount() == 1)
                {
                    Entity e = people.GetSingletonEntity();
                    input.Residents = em.GetComponentData<PopulationStats>(e).Residents;
                    foreach (PopulationMonth month in em.GetBuffer<PopulationMonth>(e, true)) input.Population.Add((month.Month, month.Residents));
                }
            }

            MunicipalBudget budget = GovernanceSession.BudgetOf(GovernanceSession.LocalMunicipality) ?? EconomySession.Current?.HomeBudget;
            if (budget != null)
            {
                input.UnlimitedMoney = budget.UnlimitedMoney;
                input.BalanceCents = budget.BalanceCents;
                input.Bankrupt = budget.Standing == FiscalStanding.Bankrupt;
                long startMonth = Core.Calendar.GameCalendar.MonthNumber(input.StartMs);
                foreach (BudgetMonth month in budget.History)
                {
                    if (Core.Calendar.GameCalendar.MonthNumber(Core.Calendar.GameCalendar.ToMilliseconds(month.Year, month.Month, 1)) < startMonth) continue;
                    input.MonthsClosed++;
                    if (month.Net >= 0) input.MonthsInSurplus++;
                }
            }

            PoliticsWorld politics = PoliticsSession.Current;
            if (politics != null && politics.Started) input.ApprovalBp = politics.ApprovalBp;
            return input;
        }

        /// <summary>The page, as a modal panel; <paramref name="back"/> returns to the question.</summary>
        public static VisualElement Build(EntityManager em, Action back)
        {
            var panel = Ui.Box("os-panel", "os-modal", "os-col", "os-modal-wide");
            panel.Add(Ui.Box("os-row").With(new Icon(IconKind.Statistics).Classes("os-lead-lg"), Ui.Text("Debrief", "os-h2")));
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("os-grow");
            panel.Add(scroll);
            DebriefInput input = Read(em);
            if (input != null) Fill(scroll.contentContainer, ScenarioDebrief.Build(input), new Places());
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", back, "os-primary")));
            return panel;
        }

        /// <summary>Where the map's districts are, by name, read once when the page is built (a policy moment's place).</summary>
        sealed class Places
        {
            readonly Dictionary<string, float3> m_ByName = new Dictionary<string, float3>(StringComparer.OrdinalIgnoreCase);

            public Places()
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return;
                Dictionary<byte, DistrictLayer.Shape> shapes = DistrictLayer.Shapes(map.DistrictCells);
                foreach (District d in map.Districts.All)
                {
                    if (d.Name != null && shapes.TryGetValue(d.Id, out DistrictLayer.Shape shape))
                    {
                        // The district's cell nearest its middle: inside it, even when it is not convex.
                        m_ByName[d.Name] = new float3(shape.LabelAt.x, 0f, shape.LabelAt.y);
                    }
                }
            }

            public bool TryGet(string district, out float3 at)
            {
                at = default;
                return !string.IsNullOrEmpty(district) && m_ByName.TryGetValue(district, out at);
            }
        }

        /// <summary>Moves the camera to a place on the map (the debrief stays open over it).</summary>
        static void LookAt(float3 at) => UnityEngine.Object.FindAnyObjectByType<RtsCameraController>()?.JumpTo(at);

        static void Fill(VisualElement body, ScenarioDebrief debrief, Places places)
        {
            body.Add(Ui.Text("What went well", "os-h3"));
            Lines(body, debrief.WentWell, IconKind.CheckCircle);
            body.Add(Ui.Text("What failed", "os-h3"));
            Lines(body, debrief.Failed, IconKind.Warning);

            body.Add(Ui.Text("Key moments", "os-h3"));
            AddReplay(body, debrief.Moments, places);
            foreach (DebriefMoment m in debrief.Moments) body.Add(MomentRow(m, places));
            if (debrief.Omitted > 0) body.Add(Ui.Raw(Translations.N(debrief.Omitted, "and {0} more event", "and {0} more events"), "os-note"));
        }

        static void Lines(VisualElement body, List<string> lines, IconKind icon)
        {
            if (lines.Count == 0) body.Add(Ui.Text("Nothing to report.", "os-note"));
            foreach (string line in lines)
            {
                body.Add(Ui.Box("os-row", "os-debrief-row").With(new Icon(icon).Classes("os-lead-sm"), Ui.Raw(line, "os-wrap", "os-grow")));
            }
        }

        static string Line(in DebriefMoment m) => Translations.T("{0}: {1}", GameDates.Day(m.CalendarMs), m.Text);

        /// <summary>A moment in the list; one with a place is a button that moves the camera there.</summary>
        static VisualElement MomentRow(DebriefMoment m, Places places)
        {
            if (!places.TryGet(m.District, out float3 at)) return Ui.Raw(Line(m), "os-wrap");
            var row = new Button(() => LookAt(at)) { text = Line(m) };
            row.AddToClassList("os-wrap");
            row.tooltip = Translations.T("Click to look at the place it is about");
            return row;
        }

        /// <summary>The replay: one moment at a time, by itself or by hand.</summary>
        static void AddReplay(VisualElement body, List<DebriefMoment> moments, Places places)
        {
            if (moments.Count == 0) return;
            var box = Ui.Box("os-col", "os-debrief-now");
            var text = Ui.Raw(string.Empty, "os-wrap");
            var figures = Ui.Raw(string.Empty, "os-note");
            box.Add(text);
            box.Add(figures);
            box.SetShown(false);
            int at = -1;
            bool playing = false;
            IVisualElementScheduledItem timer = null;

            void Show(int index)
            {
                at = index;
                DebriefMoment m = moments[at];
                box.SetShown(true);
                text.text = Translations.T("{0} of {1} · {2}", at + 1, moments.Count, Line(m));
                if (places.TryGet(m.District, out float3 spot)) LookAt(spot);
                figures.text = m.Residents < 0 ? string.Empty : Translations.N(m.Residents, "{0} resident that month", "{0} residents that month");
            }

            void Stop()
            {
                playing = false;
                timer?.Pause();
            }

            void Step()
            {
                if (!playing) return;
                if (at + 1 >= moments.Count) Stop();
                else Show(at + 1);
            }

            var buttons = Ui.Box("os-row", "os-wrap-items");
            buttons.Add(Ui.Button("Replay", () =>
            {
                Stop();
                Show(0);
                playing = true;
                // The panel's clock runs while the game is paused behind the dialog.
                timer = box.schedule.Execute(Step).StartingIn(StepMs).Every(StepMs);
            }, "os-primary"));
            buttons.Add(Ui.Button("Previous moment", () => { Stop(); Show(Math.Max(0, at - 1)); }));
            buttons.Add(Ui.Button("Next moment", () => { Stop(); Show(Math.Min(moments.Count - 1, at + 1)); }));
            body.Add(buttons);
            body.Add(box);
        }
    }
}
