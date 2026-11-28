using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Traffic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The statistics window's "Before and after" tab: marks the city, starts
    /// a comparison and shows its result (<see cref="BeforeAfterSession"/>).
    /// </summary>
    public sealed partial class StatisticsWindow
    {
        void RefreshCompare()
        {
            if (m_Open && m_Area == Area.Compare) Fill(false);
        }

        static string CompareSignature()
        {
            BeforeAfterSession.Result last = BeforeAfterSession.Last;
            return BeforeAfterSession.HasMark + "/" + (BeforeAfterSession.Unavailable != null) + "/" + BeforeAfterSession.Running + "/" + BeforeAfterSession.RunningWithChanges + "/" +
                   (int)(BeforeAfterSession.Progress * 100) + "/" + BeforeAfterSession.ActionCount + "/" + BeforeAfterSession.Unreplayable + "/" +
                   (last == null ? 0 : last.GetHashCode());
        }

        void FillCompare(VisualElement body)
        {
            Note(body, "Mark the city, change it, then compare: the day after the mark is played twice, without and with your changes, and its figures are set side by side.");

            if (BeforeAfterSession.Running)
            {
                int percent = (int)(BeforeAfterSession.Progress * 100);
                body.Add(Ui.Raw(BeforeAfterSession.RunningWithChanges
                    ? Translations.T("Playing the day with your changes: {0}%", percent)
                    : Translations.T("Playing the day without your changes: {0}%", percent), "os-econ-strong"));
                Note(body, "The city is paused while the comparison runs, and opens again when it is done.");
                Actions(body).Add(Ui.Button("Stop", BeforeAfterSession.Cancel));
                return;
            }

            if (BeforeAfterSession.Unavailable is string unavailable)
            {
                // Issue #545: a replay in a multiplayer game would make this machine diverge and leave.
                body.Add(Ui.Raw(unavailable, "os-note"));
                return;
            }

            VisualElement buttons = Actions(body);
            if (!BeforeAfterSession.HasMark)
            {
                buttons.Add(Ui.Button("Mark the city as it is now", () => Run(errors => BeforeAfterSession.Mark(errors))));
            }
            else
            {
                body.Add(Ui.Raw(Translations.T("Marked on {0}, at {1}. Changes since: {2}.", GameDates.Day(BeforeAfterSession.MarkCalendarMs),
                    GameDates.Time(BeforeAfterSession.MarkCalendarMs), DisplayUnits.Count(BeforeAfterSession.ActionCount)), "os-note"));
                if (BeforeAfterSession.Unreplayable > 0)
                {
                    body.Add(Ui.Raw(Translations.T("{0} of your changes act on things built after the mark and cannot be played again.",
                        DisplayUnits.Count(BeforeAfterSession.Unreplayable)), "os-note"));
                }

                buttons.Add(Ui.Button("Compare the day after the mark", () => Run(errors => BeforeAfterSession.Start(BeforeAfterSession.DayTicks(), errors))));
                buttons.Add(Ui.Button("Mark again", () => Run(errors => BeforeAfterSession.Mark(errors))));
                buttons.Add(Ui.Button("Forget the mark", BeforeAfterSession.Forget));
            }

            BeforeAfterSession.Result last = BeforeAfterSession.Last;
            if (last == null)
            {
                return;
            }

            Heading(body, IconKind.Statistics, "Without and with your changes");
            body.Add(Ui.Raw(Translations.T("From {0}, {1}: {2} of your changes played again.", GameDates.Day(last.MarkCalendarMs),
                GameDates.Time(last.MarkCalendarMs), DisplayUnits.Count(last.Actions)), "os-note"));
            if (last.Skipped > 0)
            {
                body.Add(Ui.Raw(Translations.T("{0} could not be played again.", DisplayUnits.Count(last.Skipped)), "os-note"));
            }

            VisualElement header = Line(body);
            header.Add(Ui.Box("os-econ-right"));
            header.Add(Ui.Text("Without", "os-econ-cell", "os-econ-strong"));
            header.Add(Ui.Text("With", "os-econ-cell", "os-econ-strong"));
            header.Add(Ui.Text("Change", "os-econ-cell", "os-econ-strong"));

            foreach (ComparisonRow row in last.Rows)
            {
                VisualElement line = Line(body);
                line.Add(Ui.Raw(Translations.T(row.Measure.Name), "os-econ-right"));
                line.Add(Ui.Raw(Value(row.Measure.Unit, row.Before), "os-econ-cell"));
                line.Add(Ui.Raw(Value(row.Measure.Unit, row.After), "os-econ-cell"));
                Label change = Ui.Raw(Change(row), "os-econ-cell");
                if (row.Verdict == Verdict.Better) change.AddToClassList("os-econ-good");
                if (row.Verdict == Verdict.Worse) change.AddToClassList("os-econ-bad");
                line.Add(change);
            }
        }

        void Run(Func<List<string>, bool> action)
        {
            var errors = new List<string>();
            if (!action(errors))
            {
                foreach (string e in errors) Debug.LogWarning("OpenSkylines: " + e);
            }

            Fill(true);
        }

        static VisualElement Actions(VisualElement body)
        {
            var row = Ui.Box("os-row", "os-wrap-items");
            body.Add(row);
            return row;
        }

        static VisualElement Line(VisualElement body)
        {
            var row = Ui.Box("os-row", "os-econ-line");
            body.Add(row);
            return row;
        }

        static string Value(MeasureUnit unit, double value)
        {
            switch (unit)
            {
                case MeasureUnit.Seconds: return Translations.T("{0} min", DisplayUnits.Number(value / 60.0, "0.#"));
                case MeasureUnit.Money: return Money(value);
                case MeasureUnit.Permille: return DisplayUnits.Permille((int)Math.Round(value));
                default: return DisplayUnits.Count((long)Math.Round(value));
            }
        }

        static string Change(ComparisonRow row)
        {
            if (row.Verdict == Verdict.Same) return Translations.T("no change");
            double delta = row.Delta;
            string sign = delta > 0 ? "+" : delta < 0 ? "-" : string.Empty;
            string amount = sign + Value(row.Measure.Unit, Math.Abs(delta));
            double? percent = row.Percent;
            return percent == null || row.Measure.Unit == MeasureUnit.Permille
                ? amount
                // TRANSLATORS: a change and the same change as a share of the figure before it: "+12 (+5%)".
                : Translations.T("{0} ({1}%)", amount, (percent.Value > 0 ? "+" : string.Empty) + DisplayUnits.Number(percent.Value, "0.#"));
        }
    }
}
