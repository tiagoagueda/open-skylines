using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Inspects a ferry pier, a monorail, cable car or funicular station or a
    /// helipad a shuttle line calls at (issue #829): a click on it shows the
    /// lines calling there, each in its colour with its number and name, and
    /// their next departures as a stop's card does (issue #676). The
    /// departures follow from the line's cycle on the movement clock
    /// (<see cref="StationBoard"/>), so they are estimates, as a stop's are.
    /// </summary>
    public sealed class LineStationInspector : IInspector
    {
        public static readonly LineStationInspector Instance = new LineStationInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How near a click on the ground must be to a station to pick it, metres.</summary>
        const float PickRadius = 8f;

        /// <summary>Stations this near one another are one place: the lines calling there are listed together, metres.</summary>
        const float SamePlace = 6f;

        /// <summary>The most departures a card shows, and the most from one line, each way.</summary>
        const int BoardRows = 8, BoardRowsPerPlace = 2;

        /// <summary>A station, pier or pad of one line.</summary>
        struct Station
        {
            public NamedLineKind Kind;
            public Entity Line;
            public int Number;
            public int Colour;

            /// <summary>Its place among the line's stations (a helipad: 0 for the line's first pad, 1 for the second).</summary>
            public int Index;
            public float3 Position;

            /// <summary>A helipad's id, 0 for the other kinds.</summary>
            public long Pad;
        }

        static List<Station> Stations(EntityManager em)
        {
            var list = new List<Station>();
            foreach ((Entity e, FerryLine l) in FerryEditor.Lines(em))
            {
                FerryRoute route = FerryEditor.Route(em, e);
                for (int i = 0; i < route.PierPoints.Count; i++)
                {
                    (float x, float z) = route.Points[route.PierPoints[i]];
                    list.Add(new Station { Kind = NamedLineKind.Ferry, Line = e, Number = l.Number, Colour = l.ColourRgb, Index = i, Position = new float3(x, 0f, z) });
                }
            }

            foreach ((Entity e, MonorailLine l) in MonorailEditor.Lines(em))
            {
                int index = 0;
                foreach (MonorailSupport s in MonorailEditor.Supports(em, e))
                {
                    if (s.Station) list.Add(new Station { Kind = NamedLineKind.Monorail, Line = e, Number = l.Number, Colour = l.ColourRgb, Index = index++, Position = new float3(s.X, s.Y, s.Z) });
                }
            }

            foreach ((Entity e, CableCarLine l) in RopewayEditor.Lines(em))
            {
                int index = 0;
                foreach (RopewaySupport s in RopewayEditor.Supports(em, e))
                {
                    if (s.Station) list.Add(new Station { Kind = NamedLineKind.CableCar, Line = e, Number = l.Number, Colour = l.ColourRgb, Index = index++, Position = new float3(s.X, s.Y, s.Z) });
                }
            }

            foreach ((Entity e, Funicular f) in FunicularLines.All(em))
            {
                list.Add(new Station { Kind = NamedLineKind.Funicular, Line = e, Number = f.Number, Colour = f.ColourRgb, Index = 0, Position = f.Bottom });
                list.Add(new Station { Kind = NamedLineKind.Funicular, Line = e, Number = f.Number, Colour = f.ColourRgb, Index = 1, Position = f.Top });
            }

            HeliShuttleSystem helicopters = HeliShuttleSystem.Of(em.World);
            if (helicopters != null && helicopters.Lines.Count > 0)
            {
                Dictionary<long, HeliPad> pads = helicopters.Pads(em, out _);
                foreach (HeliLine l in helicopters.Lines.Lines)
                {
                    if (pads.TryGetValue(l.FromPad, out HeliPad from))
                    {
                        list.Add(new Station { Kind = NamedLineKind.Helicopter, Number = l.Number, Colour = l.ColourRgb, Index = 0, Position = new float3(from.X, from.HeightM, from.Z), Pad = l.FromPad });
                    }

                    if (pads.TryGetValue(l.ToPad, out HeliPad to))
                    {
                        list.Add(new Station { Kind = NamedLineKind.Helicopter, Number = l.Number, Colour = l.ColourRgb, Index = 1, Position = new float3(to.X, to.HeightM, to.Z), Pad = l.ToPad });
                    }
                }
            }

            return list;
        }

        static InspectTarget TargetOf(in Station s) =>
            s.Kind == NamedLineKind.Helicopter ? new InspectTarget(Entity.Null, s.Pad) : new InspectTarget(s.Line, ((long)s.Kind << 32) | (uint)s.Index);

        static bool Is(in Station s, in InspectTarget t) => TargetOf(s).Same(t);

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            float best = PickRadius;
            bool found = false;
            foreach (Station s in Stations(em))
            {
                float d = math.distance(s.Position.xz, new float2(p.x, p.z));
                if (d < best)
                {
                    best = d;
                    target = TargetOf(s);
                    found = true;
                }
            }

            // Before the ground, behind whatever stands in front of it.
            distance = groundDistance + 0.25f;
            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target)
        {
            if (target.Entity == Entity.Null)
            {
                HeliShuttleSystem helicopters = HeliShuttleSystem.Of(em.World);
                if (helicopters == null) return false;
                foreach (HeliLine l in helicopters.Lines.Lines)
                {
                    if (l.FromPad == target.Id || l.ToPad == target.Id) return true;
                }

                return false;
            }

            if (!em.Exists(target.Entity)) return false;
            return (NamedLineKind)(target.Id >> 32) switch
            {
                NamedLineKind.Ferry => em.HasComponent<FerryLine>(target.Entity),
                NamedLineKind.Monorail => em.HasComponent<MonorailLine>(target.Entity),
                NamedLineKind.CableCar => em.HasComponent<CableCarLine>(target.Entity),
                NamedLineKind.Funicular => em.HasComponent<Funicular>(target.Entity),
                _ => false,
            };
        }

        /// <summary>One row of the board: the station of a line, seconds to go, and the way it leaves when that matters.</summary>
        struct Item
        {
            public Station Station;
            public float Seconds;
            public string Way;
        }

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            List<Station> all = Stations(em);
            Station at = default;
            bool found = false;
            foreach (Station s in all)
            {
                if (Is(s, target))
                {
                    at = s;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                view.Title(IconKind.BusStop, Translations.T("Station"));
                return;
            }

            view.Title(IconOf(at.Kind), NameOf(at.Kind));
            view.GoTo(at.Position);

            // Every line with a station here (a pier or a station is shared by lines).
            var calling = new List<Station>();
            var seen = new HashSet<(NamedLineKind, int)>();
            foreach (Station s in all)
            {
                float d = math.distance(s.Position.xz, at.Position.xz);
                if ((d <= SamePlace || Is(s, target)) && seen.Add((s.Kind, s.Number)))
                {
                    calling.Add(s);
                }
            }

            calling.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Number.CompareTo(b.Number));
            view.Section(IconKind.BusLine, Translations.T("Lines calling here"));
            foreach (Station s in calling)
            {
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(Badge(em, s));
                view.Add(row);
            }

            Departures(em, calling, view);
        }

        static IconKind IconOf(NamedLineKind kind) => kind switch
        {
            NamedLineKind.Ferry => IconKind.Water,
            NamedLineKind.Funicular => IconKind.Mountain,
            NamedLineKind.Monorail => IconKind.Train,
            _ => IconKind.Transport,
        };

        static string NameOf(NamedLineKind kind) => kind switch
        {
            NamedLineKind.Ferry => Translations.T("Pier"),
            NamedLineKind.Helicopter => Translations.T("Helipad"),
            _ => Translations.T("Station"),
        };

        /// <summary>The number as it is written for the kind: M before a monorail's, as on its chip.</summary>
        static string BadgeOf(NamedLineKind kind, int number) =>
            (kind == NamedLineKind.Monorail ? "M" : string.Empty) + number.ToString(Translations.Culture);

        static VisualElement Badge(EntityManager em, in Station s)
        {
            (float r, float g, float b) = LineColours.Rgb(s.Colour);
            var chip = Ui.Raw(LineLabels.Of(BadgeOf(s.Kind, s.Number), TransitLineNames.Get(em, s.Kind, s.Number)), "os-line-badge");
            chip.enableRichText = false; // a player's text, shown as typed
            chip.style.backgroundColor = new Color(r, g, b);
            chip.style.color = LineColours.Dark(s.Colour) ? Color.black : Color.white;
            return chip;
        }

        static string HourMinute(int minute) => $"{minute / 60:00}:{minute % 60:00}";

        static void Departures(EntityManager em, List<Station> calling, InspectView view)
        {
            view.Section(IconKind.Clock, Translations.T("Next departures"));
            using EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (!clocks.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            long dayNumber = GameCalendar.DayNumber(clock.CalendarMs);
            ServiceDay day = Timetable.DayOf((int)dayNumber, Core.People.PublicHolidayCalendar.Current.IsHoliday((int)dayNumber));
            double minuteOfDay = (clock.CalendarMs - dayNumber * GameCalendar.MsPerDay) / (double)GameCalendar.MsPerMinute;
            var items = new List<Item>();
            var every = new List<(Station station, float seconds)>();
            var quiet = new List<(Station station, string why)>();
            foreach (Station s in calling)
            {
                string why = null;
                List<BoardDeparture> own = null;
                List<CycleDeparture> cycle = null;
                float spacing = 0f;
                switch (s.Kind)
                {
                    case NamedLineKind.Ferry:
                        own = FerryBoard(em, s, clock, day, (int)minuteOfDay, out cycle, out why);
                        break;
                    case NamedLineKind.Monorail:
                        own = MonorailBoard(em, s, clock, (int)minuteOfDay, out cycle, out why);
                        break;
                    case NamedLineKind.Funicular:
                        own = FunicularBoard(em, s, clock, (int)minuteOfDay, out why);
                        break;
                    case NamedLineKind.CableCar:
                        spacing = CableCarSpacing(em, s, out why);
                        break;
                    default:
                        own = HelicopterBoard(em, s, minuteOfDay, out why);
                        break;
                }

                if (spacing > 0f)
                {
                    every.Add((s, spacing));
                    continue;
                }

                if (own == null || own.Count == 0)
                {
                    quiet.Add((s, why ?? Translations.T("no vehicle on the way")));
                    continue;
                }

                // Say which way a departure goes from a station on the way, where a line there and back calls twice.
                int callsHere = 0;
                if (cycle != null)
                {
                    foreach (CycleDeparture d in cycle)
                    {
                        if (d.Station == s.Index) callsHere++;
                    }
                }

                foreach (BoardDeparture d in own)
                {
                    string way = callsHere > 1 && cycle != null ? (cycle[d.Place].Return ? Translations.T("return") : Translations.T("outbound")) : null;
                    items.Add(new Item { Station = s, Seconds = d.Seconds, Way = way });
                }
            }

            items.Sort((a, b) =>
            {
                int c = a.Seconds.CompareTo(b.Seconds);
                if (c != 0) return c;
                c = a.Station.Kind.CompareTo(b.Station.Kind);
                return c != 0 ? c : a.Station.Number.CompareTo(b.Station.Number);
            });
            for (int i = 0; i < items.Count && i < BoardRows; i++)
            {
                Item item = items[i];
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(Badge(em, item.Station));
                if (item.Way != null)
                {
                    row.Add(Ui.Raw(item.Way, "os-note"));
                }

                row.Add(Ui.Box("os-grow"));
                int minutes = (int)(item.Seconds / 60f);
                row.Add(Ui.Raw(minutes < 1 ? Translations.T("now") : Translations.T("{0} min", minutes), "os-inspect-value"));
                row.tooltip = Translations.T("An estimate from where the vehicles are, in the same minutes as the headways and waits");
                view.Add(row);
            }

            foreach ((Station s, float seconds) in every)
            {
                // A cable car's cabins run all the time round the rope: one passes about every so many minutes.
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(Badge(em, s));
                row.Add(Ui.Box("os-grow"));
                row.Add(Ui.Raw(Translations.T("every {0} min", Mathf.Max(1, Mathf.CeilToInt(seconds / 60f))), "os-inspect-value"));
                row.tooltip = Translations.T("The cabins are spread evenly round the rope; one comes by about this often");
                view.Add(row);
            }

            foreach ((Station s, string why) in quiet)
            {
                view.Note(Translations.T("Line {0}: {1}", LineLabels.Of(BadgeOf(s.Kind, s.Number), TransitLineNames.Get(em, s.Kind, s.Number)), why));
            }
        }

        static string ServiceWhy(int openMinute, int minute) =>
            openMinute > minute ? Translations.T("service from {0}", HourMinute(openMinute)) : Translations.T("no more service today");

        static List<BoardDeparture> FerryBoard(EntityManager em, in Station s, SimClock clock, ServiceDay day, int minute, out List<CycleDeparture> cycle, out string why)
        {
            cycle = null;
            why = null;
            FerryLine line = em.GetComponentData<FerryLine>(s.Line);
            FerryType type = FerryCatalog.Type(line.TypeId);
            FerryRoute route = FerryEditor.Route(em, s.Line);
            if (type == null || route.Piers < 2)
            {
                why = Translations.T("not running");
                return null;
            }

            Timetable timetable = FerryEditor.TimetableOf(em, s.Line, type);
            if (timetable.HeadwayAt(day, minute) <= 0)
            {
                int from = DepartureBoard.ServiceFrom(timetable, day, minute);
                why = from < 0 ? Translations.T("no more service today") : ServiceWhy(from, minute);
                return null;
            }

            int vessels = FerryService.Vessels(type, route.SectionMetres, timetable);
            ServicePlan plan = FerryService.Plan(type, route.SectionMetres);
            var sections = new List<double>();
            foreach (float metres in route.SectionMetres) sections.Add(FerryService.SectionSeconds(type, metres));
            cycle = StationBoard.OutAndBack(sections, 0, plan.LayoverSeconds);
            return StationBoard.Cyclic(line.Number, plan.CycleSeconds, vessels, clock.MovementSeconds, cycle, s.Index, BoardRowsPerPlace);
        }

        static List<BoardDeparture> MonorailBoard(EntityManager em, in Station s, SimClock clock, int minute, out List<CycleDeparture> cycle, out string why)
        {
            cycle = null;
            why = null;
            MonorailLine line = em.GetComponentData<MonorailLine>(s.Line);
            MonorailType type = MonorailCatalog.Type(line.TypeId);
            if (type == null)
            {
                why = Translations.T("not running");
                return null;
            }

            if (!type.OpenAt(minute))
            {
                why = ServiceWhy(type.OpenMinute, minute);
                return null;
            }

            List<MonorailSupport> supports = MonorailEditor.Supports(em, s.Line);
            MonorailRun run = MonorailEditor.Run(em, s.Line);
            if (run.Trains <= 0 || run.CycleSeconds <= 0)
            {
                why = Translations.T("not running");
                return null;
            }

            // Station to station along the beam's centre line; fitted to the cycle the trains really run.
            var sections = new List<double>();
            double metres = 0;
            bool first = true;
            for (int i = 0; i < supports.Count; i++)
            {
                if (i > 0)
                {
                    float dx = supports[i].X - supports[i - 1].X, dy = supports[i].Y - supports[i - 1].Y, dz = supports[i].Z - supports[i - 1].Z;
                    metres += Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                }

                if (supports[i].Station)
                {
                    if (!first) sections.Add(Monorails.TripSeconds(type, (float)metres));
                    first = false;
                    metres = 0;
                }
            }

            cycle = StationBoard.OutAndBack(sections, type.DwellSeconds, type.TurnbackSeconds);
            cycle = StationBoard.Scale(cycle, StationBoard.OutAndBackCycle(sections, type.DwellSeconds, type.TurnbackSeconds), run.CycleSeconds);
            return StationBoard.Cyclic(line.Number, run.CycleSeconds, run.Trains, clock.MovementSeconds, cycle, s.Index, BoardRowsPerPlace);
        }

        static List<BoardDeparture> FunicularBoard(EntityManager em, in Station s, SimClock clock, int minute, out string why)
        {
            why = null;
            Funicular line = em.GetComponentData<Funicular>(s.Line);
            FunicularType type = line.TypeInfo;
            if (type == null || line.LengthM <= 0f)
            {
                why = Translations.T("not running");
                return null;
            }

            if (!Funiculars.InService(minute / 60))
            {
                why = ServiceWhy(Funiculars.FirstHour * 60, minute);
                return null;
            }

            double seconds = clock.Tick >= line.OpenedTick ? (clock.Tick - line.OpenedTick) / (double)SimConstants.TicksPerSecond : 0;
            return StationBoard.Cyclic(line.Number, Funiculars.HalfCycleSeconds(type, line.LengthM), 1, seconds, StationBoard.Shuttle(type.DwellSeconds), s.Index, BoardRowsPerPlace);
        }

        /// <summary>Seconds between cabins passing a cable car's station; 0 with a reason in <paramref name="why"/> when it does not run.</summary>
        static float CableCarSpacing(EntityManager em, in Station s, out string why)
        {
            why = null;
            CableCarLine line = em.GetComponentData<CableCarLine>(s.Line);
            RopewayType type = RopewayCatalog.Type(line.TypeId);
            var run = new RopewayRun(type, RopewayEditor.Supports(em, s.Line));
            if (type == null || run.Cabins <= 0 || run.CycleSeconds <= 0f)
            {
                why = Translations.T("not running");
                return 0f;
            }

            return run.CycleSeconds / run.Cabins;
        }

        static List<BoardDeparture> HelicopterBoard(EntityManager em, in Station s, double minuteOfDay, out string why)
        {
            why = null;
            HeliShuttleSystem helicopters = HeliShuttleSystem.Of(em.World);
            HeliLine line = helicopters?.Lines.Line(s.Number);
            HelicopterServiceType type = line == null ? null : TransportContent.Current.Helicopters.Find(line.TypeId);
            if (type == null || type.Charter)
            {
                why = Translations.T("on request");
                return null;
            }

            List<BoardDeparture> board = StationBoard.Helicopter(line.Number, s.Index, type.OpenMinute, type.CloseMinute, type.HeadwayMinutes, minuteOfDay, BoardRowsPerPlace);
            if (board.Count == 0)
            {
                int opens = StationBoard.OpensAt(type.OpenMinute, type.CloseMinute, minuteOfDay);
                why = opens < 0 ? Translations.T("no more service today") : ServiceWhy(opens, (int)minuteOfDay);
            }

            return board;
        }
    }
}
