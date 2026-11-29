using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Ferry, cable car, helicopter and funicular lines in the lines panel
    /// (issues #613 and #828): a chip each beside the others, and, picked, the
    /// line's name and colour, its figures, its settings (a ferry's timetable)
    /// and closing it, through their commands.
    /// </summary>
    public sealed partial class LinesPanel
    {
        /// <summary>The ferry, cable car, funicular or helicopter line picked, or null (a bus, rail or monorail line is shown).</summary>
        (NamedLineKind kind, int number)? m_Other;

        (NamedLineKind kind, int number)? m_ShownOther;
        (uint ferries, uint ropeways, uint funiculars, uint helicopters) m_ShownOthers;

        /// <summary>A line of one of these kinds, as its chip needs it.</summary>
        struct OtherLine
        {
            public NamedLineKind Kind;
            public int Number;
            public int Colour;
        }

        /// <summary>True when these lines changed (or another was picked) since the panel was drawn; notes the new state.</summary>
        bool OthersChanged(EntityManager em)
        {
            (uint, uint, uint, uint) versions = (FerryEditor.Version(em), RopewayEditor.Version(em), FunicularLines.Version,
                HeliShuttleSystem.Of(em.World)?.Lines.Version ?? 0u);
            bool linesChanged = !versions.Equals(m_ShownOthers);
            if (!linesChanged && m_Other.Equals(m_ShownOther))
            {
                return false;
            }

            // An edit sent for a ferry's timetable has been answered.
            if (linesChanged) m_Pending = null;
            m_ShownOthers = versions;
            m_ShownOther = m_Other;
            return true;
        }

        static List<OtherLine> OtherLines(EntityManager em)
        {
            var result = new List<OtherLine>();
            foreach ((Entity _, FerryLine l) in FerryEditor.Lines(em))
            {
                result.Add(new OtherLine { Kind = NamedLineKind.Ferry, Number = l.Number, Colour = l.ColourRgb });
            }

            foreach ((Entity _, CableCarLine l) in RopewayEditor.Lines(em))
            {
                result.Add(new OtherLine { Kind = NamedLineKind.CableCar, Number = l.Number, Colour = l.ColourRgb });
            }

            foreach ((Entity _, Funicular l) in FunicularLines.All(em))
            {
                result.Add(new OtherLine { Kind = NamedLineKind.Funicular, Number = l.Number, Colour = l.ColourRgb });
            }

            HeliShuttleSystem helicopters = HeliShuttleSystem.Of(em.World);
            if (helicopters != null)
            {
                foreach (HeliLine l in helicopters.Lines.Lines)
                {
                    result.Add(new OtherLine { Kind = NamedLineKind.Helicopter, Number = l.Number, Colour = l.ColourRgb });
                }
            }

            result.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Number.CompareTo(b.Number));
            return result;
        }

        static Icon OtherIcon(NamedLineKind kind) => kind switch
        {
            NamedLineKind.Ferry => new Icon(IconKind.Water),
            NamedLineKind.CableCar => new Icon("cable-car"),
            NamedLineKind.Funicular => new Icon(IconKind.Mountain),
            _ => new Icon("wind"),
        };

        static string OtherTitle(NamedLineKind kind, string label) => kind switch
        {
            NamedLineKind.Ferry => Translations.T("Ferry line {0}", label),
            NamedLineKind.CableCar => Translations.T("Cable car {0}", label),
            NamedLineKind.Funicular => Translations.T("Funicular {0}", label),
            _ => Translations.T("Helicopter shuttle {0}", label),
        };

        /// <summary>Adds a chip per ferry, cable car, funicular and helicopter line; returns the lines.</summary>
        List<OtherLine> AddOtherChips(EntityManager em)
        {
            List<OtherLine> lines = OtherLines(em);
            if (m_Other is (NamedLineKind kind, int picked) && !lines.Exists(l => l.Kind == kind && l.Number == picked))
            {
                m_Other = null;
            }

            foreach (OtherLine line in lines)
            {
                (NamedLineKind kind, int number) key = (line.Kind, line.Number);
                var chip = new Button(() =>
                {
                    m_Other = key;
                    m_SelectedMonorail = 0;
                });
                chip.AddToClassList("os-line-chip");
                chip.SetSelected(m_Other.Equals(key));
                chip.style.backgroundColor = ToColor(line.Colour);
                Icon icon = OtherIcon(line.Kind);
                icon.AddToClassList("os-icon-sm");
                icon.AddToClassList("os-lead-sm");
                chip.Add(icon);
                chip.Add(Ui.Raw(line.Number.ToString(Translations.Culture), "os-line-chip-number"));
                chip.tooltip = OtherTitle(line.Kind, LineLabels.Of(line.Number.ToString(Translations.Culture), TransitLineNames.Get(em, line.Kind, line.Number)));
                m_List.Add(chip);
            }

            return lines;
        }

        /// <summary>What a picked line's head row needs, and what closing it sends.</summary>
        sealed class OtherDetail
        {
            public string TypeName;
            public int Colour;
            public int ColourRgb;
            public Action<int> SetColour;
            public Action Remove;
            public float3? At;
        }

        /// <summary>The picked line's head, name, colour, settings and figures. False when it is gone.</summary>
        bool BuildOtherDetail(EntityManager em)
        {
            if (!(m_Other is (NamedLineKind kind, int number)))
            {
                return false;
            }

            OtherDetail d = Describe(em, kind, number);
            if (d == null)
            {
                return false;
            }

            var head = Ui.Box("os-row", "os-lines-section");
            var badge = Ui.Box("os-row", "os-line-badge");
            badge.style.backgroundColor = ToColor(d.ColourRgb);
            Icon icon = OtherIcon(kind);
            icon.AddToClassList("os-lead-sm");
            badge.Add(icon);
            badge.Add(Ui.Raw(number.ToString(Translations.Culture), "os-line-badge-number"));
            badge.tooltip = OtherTitle(kind, number.ToString(Translations.Culture));
            head.Add(badge);

            int nextColour = LineColours.Next(d.Colour, number);
            var swatch = new Button(() => d.SetColour(nextColour));
            swatch.AddToClassList("os-icon-button");
            swatch.style.backgroundColor = ToColor(d.ColourRgb);
            swatch.Add(new Icon("paintbrush"));
            swatch.tooltip = Translations.T("Line colour on the map: click for the next one");
            head.Add(swatch);
            head.Add(Ui.Raw(d.TypeName, "os-grow"));
            if (d.At is float3 at)
            {
                head.Add(Small(IconKind.Follow, "Show this line", () => FlyTo(at)));
            }

            head.Add(Ui.IconButton(IconKind.Remove, "Close this line", () =>
            {
                d.Remove();
                m_Other = null;
            }));
            m_Detail.Add(head);
            BuildNameAndColour(kind, number, TransitLineNames.Get(em, kind, number), d.ColourRgb, d.SetColour);

            // The figures change while the panel is open: they are drawn again each second.
            m_Stats = Ui.Box("os-col");
            m_Detail.Add(m_Stats);

            if (kind == NamedLineKind.Ferry)
            {
                Entity e = FerryEditor.FindLine(em, number);
                FerryType type = FerryCatalog.Type(em.GetComponentData<FerryLine>(e).TypeId);
                if (type != null)
                {
                    m_Detail.Add(SectionTitle(IconKind.Calendar, "Timetable: how often ferries sail; the fleet follows it (5 minutes or more apart)"));
                    var standard = Ui.Box("os-row", "os-lines-section");
                    standard.Add(Ui.Button("Back to the standard timetable", () => CommandQueue.Enqueue(new SetFerryTimetableCommand(number, null))));
                    m_Detail.Add(standard);
                    BuildTimetable(number, m_Pending != null && m_PendingLine == TimetableKey(number) ? m_Pending : FerryEditor.TimetableOf(em, e, type));
                }
            }

            return true;
        }

        static OtherDetail Describe(EntityManager em, NamedLineKind kind, int number)
        {
            switch (kind)
            {
                case NamedLineKind.Ferry:
                {
                    Entity e = FerryEditor.FindLine(em, number);
                    if (e == Entity.Null) return null;
                    FerryLine line = em.GetComponentData<FerryLine>(e);
                    FerryType type = FerryCatalog.Type(line.TypeId);
                    FerryRoute route = FerryEditor.Route(em, e);
                    return new OtherDetail
                    {
                        TypeName = type != null ? Translations.T(type.Name) : line.TypeId,
                        Colour = line.Colour,
                        ColourRgb = line.ColourRgb,
                        SetColour = c => CommandQueue.Enqueue(new SetFerryColourCommand(number, c)),
                        Remove = () => CommandQueue.Enqueue(new RemoveFerryLineCommand(number)),
                        At = route.Points.Count > 0 ? new float3(route.Points[0].x, 0f, route.Points[0].z) : (float3?)null,
                    };
                }

                case NamedLineKind.CableCar:
                {
                    Entity e = RopewayEditor.FindLine(em, number);
                    if (e == Entity.Null) return null;
                    CableCarLine line = em.GetComponentData<CableCarLine>(e);
                    RopewayType type = RopewayCatalog.Type(line.TypeId);
                    List<RopewaySupport> supports = RopewayEditor.Supports(em, e);
                    return new OtherDetail
                    {
                        TypeName = type != null ? Translations.T(type.Name) : line.Type.ToString(),
                        Colour = line.Colour,
                        ColourRgb = line.ColourRgb,
                        SetColour = c => CommandQueue.Enqueue(new SetCableCarColourCommand(number, c)),
                        Remove = () => CommandQueue.Enqueue(new RemoveCableCarLineCommand(number)),
                        At = supports.Count > 0 ? new float3(supports[0].X, supports[0].Y, supports[0].Z) : (float3?)null,
                    };
                }

                case NamedLineKind.Funicular:
                {
                    Entity e = FunicularLines.FindLine(em, number);
                    if (e == Entity.Null) return null;
                    Funicular line = em.GetComponentData<Funicular>(e);
                    // Taken up by a point of its own track, which no other funicular's comes near.
                    float3 middle = (line.Bottom + line.Top) * 0.5f;
                    return new OtherDetail
                    {
                        TypeName = line.TypeInfo != null ? Translations.T(line.TypeInfo.Name) : line.Type.ToString(),
                        Colour = line.Colour,
                        ColourRgb = line.ColourRgb,
                        SetColour = c => CommandQueue.Enqueue(new SetFunicularColourCommand(number, c)),
                        Remove = () => CommandQueue.Enqueue(new RemoveFunicularCommand(middle, 1f)),
                        At = line.Bottom,
                    };
                }

                case NamedLineKind.Helicopter:
                {
                    HeliShuttleSystem system = HeliShuttleSystem.Of(em.World);
                    HeliLine line = system?.Lines.Line(number);
                    if (line == null) return null;
                    HelicopterServiceType type = TransportContent.Current.Helicopters.Find(line.TypeId);
                    return new OtherDetail
                    {
                        TypeName = type != null ? Translations.T(type.Name) : line.TypeId,
                        Colour = line.Colour,
                        ColourRgb = line.ColourRgb,
                        SetColour = c => CommandQueue.Enqueue(new SetHeliLineColourCommand(number, c)),
                        Remove = () => CommandQueue.Enqueue(new RemoveHeliLineCommand(number)),
                        At = system.Pads(em, out _).TryGetValue(line.FromPad, out HeliPad pad) ? new float3(pad.X, 0f, pad.Z) : (float3?)null,
                    };
                }

                default:
                    return null;
            }
        }

        void RefreshOtherStats(EntityManager em)
        {
            if (m_Stats == null || !(m_Other is (NamedLineKind kind, int number)))
            {
                return;
            }

            m_Stats.Clear();
            foreach (string figure in OtherFigures(em, kind, number))
            {
                m_Stats.Add(Ui.Raw(figure, "os-note"));
            }
        }

        static List<string> OtherFigures(EntityManager em, NamedLineKind kind, int number)
        {
            var figures = new List<string>();
            switch (kind)
            {
                case NamedLineKind.Ferry:
                {
                    Entity e = FerryEditor.FindLine(em, number);
                    if (e == Entity.Null) break;
                    FerryLine line = em.GetComponentData<FerryLine>(e);
                    FerryRoute route = FerryEditor.Route(em, e);
                    (int vessels, int headway) = FerrySystem.Of(em.World)?.Service(number) ?? (0, 0);
                    figures.Add(Translations.T("{0} piers, {1} over the water, {2} vessels.", route.Piers, DisplayUnits.Length(route.Metres), vessels));
                    figures.Add(headway > 0 ? Translations.T("Sailing every {0} min now.", (headway + 59) / 60) : Translations.T("Not sailing now."));
                    figures.Add(Translations.T("Riders: {0} this month, {1} last month. Fares {2} this month.",
                        DisplayUnits.Count(line.RidersThisMonth), DisplayUnits.Count(line.RidersLastMonth), MunicipalBudget.Money(line.FaresThisMonthCents)));
                    if (FerryCatalog.Type(line.TypeId)?.CarriesCars == true)
                    {
                        figures.Add(Translations.T("{0} cars this month ({1} last month), {2}.", line.CarsThisMonth, line.CarsLastMonth,
                            MunicipalBudget.Money(line.CarFaresThisMonthCents)));
                    }

                    break;
                }

                case NamedLineKind.CableCar:
                {
                    Entity e = RopewayEditor.FindLine(em, number);
                    if (e == Entity.Null) break;
                    CableCarLine line = em.GetComponentData<CableCarLine>(e);
                    RopewayType type = RopewayCatalog.Type(line.TypeId);
                    RopewayLayout built = RopewayLayout.Of(RopewayEditor.Supports(em, e));
                    figures.Add(Translations.T("{0} stations, {1} of rope, {2} towers, {3} people an hour each way.",
                        built.Stations, DisplayUnits.Length(built.RopeMetres), built.Towers, type?.CapacityPerHour ?? 0));
                    figures.Add(Translations.T("Riders: {0} this month, {1} last month. Fares {2} this month.",
                        DisplayUnits.Count(line.RidersThisMonth), DisplayUnits.Count(line.RidersLastMonth), MunicipalBudget.Money(line.FaresThisMonthCents)));
                    if (type != null && type.IsSkiLift)
                    {
                        // Whether the lift runs now: the wind, and the snow for one on it (#426).
                        figures.Add(Translations.T("The lift is {0}.", Translations.T(RopewayOperation.Describe(RopewaySystem.StatusNow(em, type, e)))));
                    }

                    break;
                }

                case NamedLineKind.Funicular:
                {
                    Entity e = FunicularLines.FindLine(em, number);
                    if (e == Entity.Null) break;
                    Funicular f = em.GetComponentData<Funicular>(e);
                    figures.Add(Translations.T("{0} of track climbing {1}, {2} riders an hour.", DisplayUnits.Length(f.LengthM), DisplayUnits.Height(f.RiseM),
                        f.TypeInfo != null ? Funiculars.CapacityPerHour(f.TypeInfo, f.LengthM) : 0));
                    figures.Add(Translations.T("Yesterday: {0} riders, fares {1}, costs {2}. Today so far {3} riders.",
                        DisplayUnits.Count(f.RidersYesterday), MunicipalBudget.Money(f.FaresYesterday), MunicipalBudget.Money(f.CostYesterday),
                        DisplayUnits.Count(f.RidersToday)));
                    break;
                }

                case NamedLineKind.Helicopter:
                {
                    HeliLine line = HeliShuttleSystem.Of(em.World)?.Lines.Line(number);
                    if (line == null) break;
                    HeliShuttleDay day = line.Stats.LastDay;
                    if (!line.Flying) figures.Add(Translations.T("Not flying: a pad is gone, its craft is not yet on the market, or its way is refused."));
                    figures.Add(Translations.T("Last day: {0} flights, {1} passengers ({2} to or from planes), fares {3}, costs {4}.",
                        day.Departures, DisplayUnits.Count(day.Passengers), DisplayUnits.Count(day.AirportPassengers),
                        MunicipalBudget.Money(day.FareCents), MunicipalBudget.Money(day.CostCents)));
                    figures.Add(Translations.T("Since it opened: {0} flights, {1} passengers.", DisplayUnits.Count(line.Stats.Flights), DisplayUnits.Count(line.Stats.Passengers)));
                    break;
                }
            }

            return figures;
        }

        /// <summary>Whether the timetable on show is a ferry's.</summary>
        bool FerryTimetableShown => m_Other is (NamedLineKind kind, int _) && kind == NamedLineKind.Ferry;

        /// <summary>The key an edit waiting to apply is kept under: a ferry's number and a bus line's may be the same.</summary>
        int TimetableKey(int number) => FerryTimetableShown ? -number : number;

        /// <summary>Whether the timetable on show may be sent: ferries sail 5 minutes or more apart.</summary>
        bool TimetableFits(Timetable t)
        {
            if (!FerryTimetableShown) return true;
            foreach (ServiceDay day in new[] { ServiceDay.Weekday, ServiceDay.Saturday, ServiceDay.Sunday })
            {
                foreach (ServicePeriod p in t.Periods(day))
                {
                    if (p.HeadwaySeconds > 0 && p.HeadwaySeconds < 5 * 60) return false;
                }
            }

            return true;
        }

        /// <summary>Sends the timetable on show to its line.</summary>
        void SendTimetable(int number, Timetable t) =>
            CommandQueue.Enqueue(FerryTimetableShown ? new SetFerryTimetableCommand(number, t) : (ISimCommand)new SetBusLineTimetableCommand(number, t));
    }
}
