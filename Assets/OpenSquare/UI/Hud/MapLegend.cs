using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The key to a map mode: a small panel at the bottom right, above the
    /// toolbar, with a colour swatch and a name per class, and a note. The
    /// pictogram in the header names the map mode (its tooltip says which);
    /// the cross hides the map mode. Rows can be pickable (a brush to paint
    /// with), or plain. Any map mode can use one; the land-use plan does
    /// (<see cref="LandUseLegend"/>).
    /// </summary>
    public sealed class MapLegend
    {
        /// <summary>One class: its colour, its name (already translated), and optionally how to pick it.</summary>
        public sealed class Entry
        {
            public Color Colour;
            public string Name;

            /// <summary>The row's element name, for scripts (issue #619); null for none.</summary>
            public string Id;

            /// <summary>Whether the row is the one picked; null for a plain row.</summary>
            public Func<bool> IsPicked;

            /// <summary>Picks the row (or, when it is already picked, unpicks it); null for a plain row.</summary>
            public Action Pick;
        }

        readonly VisualElement m_Rows;
        readonly Label m_Note;
        readonly List<(VisualElement row, Entry entry)> m_Entries = new List<(VisualElement, Entry)>();

        /// <param name="lens">The map mode's id: its line in <see cref="LensHelp"/> ends the legend (issue #685).</param>
        public MapLegend(IconKind icon, [Localised] string englishName, Action close, string lens = null)
        {
            Root = Ui.Box("os-panel", "os-legend", "os-col");
            var header = Ui.Box("os-row", "os-legend-header");
            var title = new Icon(icon);
            Ui.LocaliseTooltip(title, englishName);
            header.Add(title);
            header.Add(Ui.Text(englishName, "os-legend-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide", close, "os-quiet"));
            Root.Add(header);

            m_Rows = Ui.Box("os-col");
            Root.Add(m_Rows);
            m_Note = Ui.Raw(string.Empty, "os-note", "os-legend-note");
            Root.Add(m_Note);
            m_Help = HelpLine(lens);
            if (m_Help != null) Root.Add(m_Help);
        }

        public VisualElement Root { get; }

        readonly Label m_Help;

        /// <summary>The line that ends a lens's legend, how to improve what it shows (<see cref="LensHelp"/>); null for a lens with none.</summary>
        public static Label HelpLine(string lens)
        {
            string help = LensHelp.For(lens);
            return help == null ? null : Ui.Text(help, "os-note", "os-legend-help");
        }

        /// <summary>Adds a map mode's own controls under the note; the help line stays last. Use this rather than <c>Root.Add</c>.</summary>
        public void AddBelow(VisualElement element)
        {
            if (m_Help != null) Root.Insert(Root.IndexOf(m_Help), element);
            else Root.Add(element);
        }

        Label m_Headline;

        /// <summary>One line that stands out between the rows and the note (the demand's main reason); hidden when empty.</summary>
        public void SetHeadline(string text)
        {
            if (m_Headline == null)
            {
                if (string.IsNullOrEmpty(text)) return;
                m_Headline = Ui.Raw(string.Empty, "os-legend-headline");
                Root.Insert(Root.IndexOf(m_Note), m_Headline);
            }

            m_Headline.text = text ?? string.Empty;
            m_Headline.SetShown(!string.IsNullOrEmpty(text));
        }

        public void SetEntries(IEnumerable<Entry> entries)
        {
            m_Rows.Clear();
            m_Entries.Clear();
            foreach (Entry entry in entries)
            {
                VisualElement row;
                if (entry.Pick != null)
                {
                    Entry e = entry;
                    row = new Button(() => { e.Pick(); Refresh(); });
                    if (e.Id != null) row.name = e.Id;
                    row.AddToClassList("os-legend-row");
                    row.AddToClassList("os-legend-pickable");
                }
                else
                {
                    row = Ui.Box("os-legend-row");
                }

                var swatch = Ui.Box("os-legend-swatch");
                if (entry.Colour.a < 0.01f)
                {
                    // A class with no colour (unplanned land) is shown as an empty frame.
                    swatch.AddToClassList("os-legend-swatch-empty");
                }
                else
                {
                    swatch.style.backgroundColor = new Color(entry.Colour.r, entry.Colour.g, entry.Colour.b, 1f);
                }

                row.Add(swatch);
                row.Add(Ui.Raw(entry.Name, "os-legend-name"));
                m_Rows.Add(row);
                m_Entries.Add((row, entry));
            }

            Refresh();
        }

        public void SetNote(string text)
        {
            m_Note.text = text ?? string.Empty;
            m_Note.SetShown(!string.IsNullOrEmpty(text));
        }

        /// <summary>Marks the picked row.</summary>
        public void Refresh()
        {
            foreach ((VisualElement row, Entry entry) in m_Entries)
            {
                row.SetSelected(entry.IsPicked != null && entry.IsPicked());
            }
        }
    }
}
