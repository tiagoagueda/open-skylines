using System;
using System.Collections.Generic;
using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    public enum ChartKind
    {
        /// <summary>One line per series, a point per column.</summary>
        Line,

        /// <summary>Bars from zero, the series side by side in each column.</summary>
        Bar,
    }

    /// <summary>One series of a <see cref="Chart"/>: an English name (translated when shown) and a value per column; NaN leaves a gap.</summary>
    public sealed class ChartSeries
    {
        public readonly string Name;
        public readonly double[] Values;

        public ChartSeries([Localised] string name, double[] values)
        {
            Name = name;
            Values = values ?? Array.Empty<double>();
        }
    }

    /// <summary>
    /// A line or bar chart in UI Toolkit, for the statistics window and any
    /// panel that wants one. The value axis has round ticks
    /// (<see cref="ChartMaths"/>), columns are labelled below (a few, the last
    /// always), the series have a legend, and hovering a column shows its
    /// values in a tooltip. Sizes and the series' colours live in
    /// <c>Common.uss</c> (<c>.os-chart</c>, <c>--os-chart-1</c> to <c>-6</c>,
    /// <c>--os-chart-grid</c>); the plot is drawn with <see cref="Painter2D"/>.
    /// <code>
    /// var chart = new Chart { Format = v => DisplayUnits.Money(v) };
    /// chart.SetData(ChartKind.Line, monthLabels, monthTooltips,
    ///     new ChartSeries("Income", income), new ChartSeries("Spending", spending));
    /// </code>
    /// </summary>
    public sealed class Chart : VisualElement
    {
        const int MaxXLabels = 6;

        static readonly CustomStyleProperty<Color>[] s_SeriesColours =
        {
            new CustomStyleProperty<Color>("--os-chart-1"), new CustomStyleProperty<Color>("--os-chart-2"),
            new CustomStyleProperty<Color>("--os-chart-3"), new CustomStyleProperty<Color>("--os-chart-4"),
            new CustomStyleProperty<Color>("--os-chart-5"), new CustomStyleProperty<Color>("--os-chart-6"),
        };

        static readonly CustomStyleProperty<Color> s_GridColour = new CustomStyleProperty<Color>("--os-chart-grid");
        static readonly CustomStyleProperty<Color> s_ZeroColour = new CustomStyleProperty<Color>("--os-chart-zero");
        static readonly CustomStyleProperty<Color> s_MarkColour = new CustomStyleProperty<Color>("--os-chart-mark");

        // Used until the stylesheet is resolved (the same values as Common.uss).
        readonly Color[] m_Colours =
        {
            new Color32(0x4F, 0xC3, 0xA1, 0xFF), new Color32(0xF2, 0xB5, 0x44, 0xFF), new Color32(0x5A, 0xA9, 0xE6, 0xFF),
            new Color32(0xE5, 0x60, 0x4F, 0xFF), new Color32(0xB3, 0x8B, 0xE0, 0xFF), new Color32(0x93, 0xA8, 0xB8, 0xFF),
        };

        Color m_Grid = new Color32(0x2F, 0x46, 0x58, 0xFF);
        Color m_Zero = new Color32(0x5F, 0x78, 0x89, 0xFF);
        Color m_Mark = new Color32(0xD8, 0xE2, 0xE9, 0x99);

        // What is marked on each column (null or empty: nothing).
        IReadOnlyList<string> m_Marks;

        readonly VisualElement m_YLabels;
        readonly VisualElement m_Plot;
        readonly VisualElement m_Columns;
        readonly VisualElement m_XLabels;
        readonly VisualElement m_Legend;

        ChartKind m_Kind;
        ChartSeries[] m_Series = Array.Empty<ChartSeries>();
        int m_Count;
        ChartAxis m_Axis = ChartMaths.Axis(0, 0);

        /// <summary>How values are written on the axis and in tooltips; by default a number in the language's style.</summary>
        public Func<double, string> Format = v => DisplayUnits.Number(v, "#,0.##");

        /// <summary>How values are written on the axis, where room is short; null uses <see cref="Format"/>.</summary>
        public Func<double, string> AxisFormat;

        /// <summary>Whether the value axis must reach zero (on by default; bars always do).</summary>
        public bool IncludeZero = true;

        public Chart()
        {
            AddToClassList("os-chart");

            var body = Ui.Box("os-chart-body");
            m_YLabels = Ui.Box("os-chart-y");
            body.Add(m_YLabels);
            m_Plot = Ui.Box("os-chart-plot");
            m_Plot.generateVisualContent += Draw;
            m_Columns = Ui.Box("os-chart-columns");
            m_Plot.Add(m_Columns);
            body.Add(m_Plot);
            Add(body);

            m_XLabels = Ui.Box("os-chart-x");
            Add(m_XLabels);
            m_Legend = Ui.Box("os-chart-legend");
            Add(m_Legend);

            RegisterCallback<CustomStyleResolvedEvent>(OnStyle);
        }

        void OnStyle(CustomStyleResolvedEvent e)
        {
            for (int i = 0; i < s_SeriesColours.Length; i++)
            {
                if (e.customStyle.TryGetValue(s_SeriesColours[i], out Color c)) m_Colours[i] = c;
            }

            if (e.customStyle.TryGetValue(s_GridColour, out Color grid)) m_Grid = grid;
            if (e.customStyle.TryGetValue(s_ZeroColour, out Color zero)) m_Zero = zero;
            if (e.customStyle.TryGetValue(s_MarkColour, out Color mark)) m_Mark = mark;
            RebuildLegend();
            m_Plot.MarkDirtyRepaint();
        }

        /// <summary>The colour of series <paramref name="index"/>, as drawn.</summary>
        public Color SeriesColour(int index) => m_Colours[index % m_Colours.Length];

        /// <summary>
        /// Shows <paramref name="series"/> over the columns named by
        /// <paramref name="labels"/> (short, under the axis). <paramref name="titles"/>
        /// head each column's tooltip; null uses the labels.
        /// </summary>
        public void SetData(ChartKind kind, IReadOnlyList<string> labels, IReadOnlyList<string> titles, params ChartSeries[] series)
        {
            m_Kind = kind;
            m_Marks = null;
            m_Series = series ?? Array.Empty<ChartSeries>();
            m_Count = labels?.Count ?? 0;
            foreach (ChartSeries s in m_Series) m_Count = Math.Max(m_Count, s.Values.Length);

            var values = new List<IReadOnlyList<double>>();
            foreach (ChartSeries s in m_Series) values.Add(s.Values);
            ChartMaths.Range(values, out double min, out double max);
            m_Axis = ChartMaths.Axis(min, max, 4, IncludeZero || kind == ChartKind.Bar);

            // Value labels, on the ticks.
            m_YLabels.Clear();
            for (int t = 0; t < m_Axis.TickCount; t++)
            {
                double v = m_Axis.Tick(t);
                Label label = Ui.Raw((AxisFormat ?? Format)(v), "os-chart-tick");
                label.style.top = Length.Percent((float)(100 * (1 - m_Axis.Fraction(v))));
                m_YLabels.Add(label);
            }

            // Column labels, a few, the last always.
            m_XLabels.Clear();
            foreach (int i in ChartMaths.LabelIndices(m_Count, MaxXLabels))
            {
                if (labels == null || i >= labels.Count) continue;
                Label label = Ui.Raw(labels[i], "os-chart-tick");
                label.style.left = Length.Percent((float)(100 * ChartMaths.ColumnCentre(i, m_Count)));
                m_XLabels.Add(label);
            }

            // One invisible column per value, carrying its tooltip.
            m_Columns.Clear();
            for (int i = 0; i < m_Count; i++)
            {
                var column = Ui.Box("os-chart-column");
                string title = titles != null && i < titles.Count ? titles[i] : labels != null && i < labels.Count ? labels[i] : null;
                column.tooltip = ColumnTooltip(i, title);
                m_Columns.Add(column);
            }

            RebuildLegend();
            m_Plot.MarkDirtyRepaint();
        }

        /// <summary>
        /// Marks columns (issue #672): <paramref name="notes"/> holds, per column,
        /// what happened there (translated, one line each) or null. A marked
        /// column gets a thin line with a flag, and its tooltip ends with the
        /// note. Call after <see cref="SetData"/>.
        /// </summary>
        public void SetMarks(IReadOnlyList<string> notes)
        {
            m_Marks = null;
            if (notes == null) return;
            for (int i = 0; i < notes.Count && i < m_Columns.childCount; i++)
            {
                if (string.IsNullOrEmpty(notes[i])) continue;
                m_Marks = notes;
                VisualElement column = m_Columns[i];
                column.tooltip = string.IsNullOrEmpty(column.tooltip) ? notes[i] : column.tooltip + "\n" + notes[i];
            }

            RebuildLegend();
            m_Plot.MarkDirtyRepaint();
        }

        string ColumnTooltip(int column, string title)
        {
            var text = new StringBuilder();
            if (!string.IsNullOrEmpty(title)) text.Append(title);
            foreach (ChartSeries s in m_Series)
            {
                double v = column < s.Values.Length ? s.Values[column] : double.NaN;
                if (double.IsNaN(v)) continue;
                if (text.Length > 0) text.Append('\n');
                text.Append(Translations.T("{0}: {1}", Translations.T(s.Name), Format(v)));
            }

            return text.ToString();
        }

        void RebuildLegend()
        {
            m_Legend.Clear();
            for (int i = 0; m_Series.Length > 1 && i < m_Series.Length; i++)
            {
                var item = Ui.Box("os-row", "os-chart-key");
                var swatch = Ui.Box("os-chart-swatch");
                swatch.style.backgroundColor = SeriesColour(i);
                item.Add(swatch);
                item.Add(Ui.Text(m_Series[i].Name, "os-chart-key-name"));
                m_Legend.Add(item);
            }

            if (m_Marks == null) return;
            var key = Ui.Box("os-row", "os-chart-key");
            var line = Ui.Box("os-chart-mark-swatch");
            line.style.backgroundColor = m_Mark;
            key.Add(line);
            key.Add(Ui.Text("Events (point at a mark)", "os-chart-key-name"));
            m_Legend.Add(key);
        }

        // ---------- Drawing ----------

        float Y(Rect r, double value) => r.yMax - (float)m_Axis.Fraction(value) * r.height;

        void Draw(MeshGenerationContext context)
        {
            Rect r = m_Plot.contentRect;
            if (r.width <= 0f || r.height <= 0f) return;
            Painter2D p = context.painter2D;

            // Grid on the ticks, zero stronger.
            p.lineWidth = 1f;
            for (int t = 0; t < m_Axis.TickCount; t++)
            {
                double v = m_Axis.Tick(t);
                p.strokeColor = Math.Abs(v) < m_Axis.Step * 1e-6 ? m_Zero : m_Grid;
                float y = Y(r, v);
                p.BeginPath();
                p.MoveTo(new Vector2(r.xMin, y));
                p.LineTo(new Vector2(r.xMax, y));
                p.Stroke();
            }

            if (m_Count == 0 || m_Series.Length == 0) return;
            if (m_Marks != null) DrawMarks(p, r);
            if (m_Kind == ChartKind.Bar) DrawBars(p, r);
            else DrawLines(p, r);
        }

        // Under the data: a line down each marked column, with a flag at its top.
        void DrawMarks(Painter2D p, Rect r)
        {
            p.lineWidth = 1f;
            p.strokeColor = m_Mark;
            p.fillColor = m_Mark;
            for (int i = 0; i < m_Marks.Count && i < m_Count; i++)
            {
                if (string.IsNullOrEmpty(m_Marks[i])) continue;
                float x = r.xMin + (float)ChartMaths.ColumnCentre(i, m_Count) * r.width;
                p.BeginPath();
                p.MoveTo(new Vector2(x, r.yMin));
                p.LineTo(new Vector2(x, r.yMax));
                p.Stroke();
                p.BeginPath();
                p.MoveTo(new Vector2(x - 4f, r.yMin));
                p.LineTo(new Vector2(x + 4f, r.yMin));
                p.LineTo(new Vector2(x, r.yMin + 6f));
                p.ClosePath();
                p.Fill();
            }
        }

        void DrawBars(Painter2D p, Rect r)
        {
            float column = r.width / m_Count;
            float group = column * 0.8f;
            float bar = group / m_Series.Length;
            float zero = Y(r, Math.Max(m_Axis.Min, Math.Min(m_Axis.Max, 0)));
            for (int s = 0; s < m_Series.Length; s++)
            {
                p.fillColor = SeriesColour(s);
                double[] values = m_Series[s].Values;
                for (int i = 0; i < values.Length && i < m_Count; i++)
                {
                    if (double.IsNaN(values[i]) || values[i] == 0) continue;
                    float x = r.xMin + i * column + (column - group) * 0.5f + s * bar;
                    float y = Y(r, values[i]);
                    float top = Mathf.Min(y, zero), bottom = Mathf.Max(y, zero);
                    if (bottom - top < 1f) bottom = top + 1f;
                    p.BeginPath();
                    p.MoveTo(new Vector2(x, top));
                    p.LineTo(new Vector2(x + Mathf.Max(1f, bar - 1f), top));
                    p.LineTo(new Vector2(x + Mathf.Max(1f, bar - 1f), bottom));
                    p.LineTo(new Vector2(x, bottom));
                    p.ClosePath();
                    p.Fill();
                }
            }
        }

        void DrawLines(Painter2D p, Rect r)
        {
            p.lineWidth = 2f;
            p.lineJoin = LineJoin.Round;
            p.lineCap = LineCap.Round;
            for (int s = 0; s < m_Series.Length; s++)
            {
                Color colour = SeriesColour(s);
                p.strokeColor = colour;
                p.fillColor = colour;
                double[] values = m_Series[s].Values;
                bool drawing = false;
                for (int i = 0; i < values.Length && i < m_Count; i++)
                {
                    if (double.IsNaN(values[i]))
                    {
                        if (drawing) p.Stroke();
                        drawing = false;
                        continue;
                    }

                    var point = new Vector2(r.xMin + (float)ChartMaths.ColumnCentre(i, m_Count) * r.width, Y(r, values[i]));
                    bool alone = (i == 0 || double.IsNaN(values[i - 1])) && (i + 1 >= values.Length || double.IsNaN(values[i + 1]));
                    if (alone)
                    {
                        // A single value between gaps: a dot, or it would not show.
                        if (drawing) p.Stroke();
                        drawing = false;
                        p.BeginPath();
                        p.Arc(point, 2.5f, Angle.Degrees(0f), Angle.Degrees(360f));
                        p.Fill();
                        continue;
                    }

                    if (!drawing)
                    {
                        p.BeginPath();
                        p.MoveTo(point);
                        drawing = true;
                    }
                    else
                    {
                        p.LineTo(point);
                    }
                }

                if (drawing) p.Stroke();
            }
        }
    }
}
