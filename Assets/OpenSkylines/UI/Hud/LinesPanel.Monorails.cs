using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Monorails in the lines panel (issue #569): a chip in the line's colour
    /// beside the bus, tram and train lines, and, picked, the line's figures
    /// with its colour, trains and taking it down, through the monorail
    /// commands.
    /// </summary>
    public sealed partial class LinesPanel
    {
        /// <summary>The monorail picked in the panel, or 0 for none (a bus or rail line is shown).</summary>
        int m_SelectedMonorail;
        int m_ShownSelectedMonorail = -1;
        uint m_ShownMonorails = uint.MaxValue;

        /// <summary>True when the monorails changed (or another was picked) since the panel was drawn; notes the new state.</summary>
        bool MonorailsChanged(EntityManager em)
        {
            uint version = MonorailEditor.Version(em);
            if (version == m_ShownMonorails && m_SelectedMonorail == m_ShownSelectedMonorail)
            {
                return false;
            }

            m_ShownMonorails = version;
            m_ShownSelectedMonorail = m_SelectedMonorail;
            return true;
        }

        /// <summary>Adds a chip per monorail to the list; returns how many there are.</summary>
        int AddMonorailChips(EntityManager em)
        {
            List<(Entity entity, MonorailLine line)> lines = MonorailEditor.Lines(em);
            lines.Sort((a, b) => a.line.Number.CompareTo(b.line.Number));
            if (m_SelectedMonorail != 0 && !lines.Exists(l => l.line.Number == m_SelectedMonorail))
            {
                m_SelectedMonorail = 0;
            }

            foreach ((Entity _, MonorailLine line) in lines)
            {
                int number = line.Number;
                var chip = new Button(() =>
                {
                    m_SelectedMonorail = number;
                    m_Other = null;
                });
                chip.AddToClassList("os-line-chip");
                chip.SetSelected(number == m_SelectedMonorail && m_Other == null);
                chip.style.backgroundColor = ToColor(line.ColourRgb);
                chip.Add(new Icon(IconKind.Train).Classes("os-icon-sm", "os-lead-sm"));
                chip.Add(Ui.Raw("M" + number.ToString(Translations.Culture), "os-line-chip-number"));
                MonorailType type = MonorailCatalog.Type(line.TypeId);
                string label = LineLabels.Of(number.ToString(Translations.Culture), TransitLineNames.Get(em, NamedLineKind.Monorail, number));
                chip.tooltip = Translations.T("Monorail {0}: {1}", label, type != null ? Translations.T(type.Name) : line.TypeId);
                m_List.Add(chip);
            }

            return lines.Count;
        }

        /// <summary>The picked monorail's figures and controls. False when it is gone.</summary>
        bool BuildMonorailDetail(EntityManager em)
        {
            Entity e = MonorailEditor.FindLine(em, m_SelectedMonorail);
            if (e == Entity.Null)
            {
                return false;
            }

            MonorailLine line = em.GetComponentData<MonorailLine>(e);
            MonorailType type = MonorailCatalog.Type(line.TypeId);
            int number = line.Number;

            var head = Ui.Box("os-row", "os-lines-section");
            var badge = Ui.Box("os-row", "os-line-badge");
            badge.style.backgroundColor = ToColor(line.ColourRgb);
            badge.Add(new Icon(IconKind.Train).Classes("os-lead-sm"));
            badge.Add(Ui.Raw("M" + number.ToString(Translations.Culture), "os-line-badge-number"));
            badge.tooltip = Translations.T("Monorail {0}", number);
            head.Add(badge);

            // The line's colour on the map: each click the next of the palette.
            int nextColour = LineColours.Next(line.Colour, number);
            var swatch = new Button(() => CommandQueue.Enqueue(new SetMonorailColourCommand(number, nextColour)));
            swatch.AddToClassList("os-icon-button");
            swatch.style.backgroundColor = ToColor(line.ColourRgb);
            swatch.Add(new Icon("paintbrush"));
            swatch.tooltip = Translations.T("Line colour on the map: click for the next one");
            head.Add(swatch);
            head.Add(Ui.Raw(type != null ? Translations.T(type.Name) : line.TypeId, "os-grow"));
            head.Add(Ui.IconButton(IconKind.Remove, "Take this monorail down", () =>
            {
                CommandQueue.Enqueue(new RemoveMonorailLineCommand(number));
                m_SelectedMonorail = 0;
            }));
            m_Detail.Add(head);
            BuildNameAndColour(NamedLineKind.Monorail, number, TransitLineNames.Get(em, e), line.ColourRgb,
                colour => CommandQueue.Enqueue(new SetMonorailColourCommand(number, colour)));

            if (type != null)
            {
                MonorailLayout built = MonorailLayout.Of(MonorailEditor.Supports(em, e));
                double cycle = Monorails.CycleSeconds(type, built.SectionMetres);
                int trains = Monorails.ClampTrains(type, cycle, line.Trains);
                m_Detail.Add(Ui.Raw(Translations.T("{0} stations, {1} of beam, {2} trains, one every {3} s, {4} people an hour each way.",
                    built.Stations, DisplayUnits.Length(built.BeamMetres), trains, Monorails.HeadwaySeconds(cycle, trains),
                    Monorails.CapacityPerHour(type, Monorails.HeadwaySeconds(cycle, trains))), "os-note"));

                var fleet = Ui.Box("os-row", "os-lines-section");
                fleet.Add(Ui.Text("Trains", "os-grow"));
                fleet.Add(Ui.IconButton(IconKind.Minus, "One train fewer", () => CommandQueue.Enqueue(new SetMonorailTrainsCommand(number, System.Math.Max(1, line.Trains - 1)))));
                fleet.Add(Ui.Raw(line.Trains.ToString(Translations.Culture), "os-econ-strong"));
                fleet.Add(Ui.IconButton(IconKind.Plus, "One train more (as many as its signalling allows)", () => CommandQueue.Enqueue(new SetMonorailTrainsCommand(number, line.Trains + 1))));
                m_Detail.Add(fleet);
            }

            m_Detail.Add(Ui.Raw(Translations.T("Riders: {0} this month, {1} last month. Fares {2}, running costs {3} this month.",
                DisplayUnits.Count(line.RidersThisMonth), DisplayUnits.Count(line.RidersLastMonth),
                DisplayUnits.Money(line.FaresThisMonthCents / 100.0), DisplayUnits.Money(line.RunningThisMonthCents / 100.0)), "os-note"));
            return true;
        }
    }
}
