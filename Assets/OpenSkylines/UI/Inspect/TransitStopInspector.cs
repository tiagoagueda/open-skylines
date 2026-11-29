using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a stop or station (issue #721): a click on it shows the lines
    /// calling there, each in its colour with its number and the name the
    /// player gave it, and the next departures (issue #676).
    /// </summary>
    public sealed class TransitStopInspector : IInspector
    {
        public static readonly TransitStopInspector Instance = new TransitStopInspector();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install() => InspectPanel.Register(Instance);

        /// <summary>How near a click on the ground must be to a stop to pick it, metres.</summary>
        const float PickRadius = 5f;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            if (float.IsInfinity(groundDistance) || groundDistance <= 0f) return false;
            Vector3 p = ray.GetPoint(groundDistance);
            float best = PickRadius;
            Entity found = Entity.Null;
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                float d = math.distance(f.Position.xz, new float2(p.x, p.z));
                if (type != null && type.IsStop && d < best)
                {
                    best = d;
                    found = e;
                }
            }

            if (found == Entity.Null) return false;
            target = new InspectTarget(found);
            // Before the road it stands beside, behind whatever stands in front of the ground.
            distance = groundDistance + 0.25f;
            return true;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            target.Entity != Entity.Null && em.Exists(target.Entity) && em.HasComponent<TransportFacility>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Entity stop = target.Entity;
            TransportFacility facility = em.GetComponentData<TransportFacility>(stop);
            TransportFacilityType type = TransportCatalog.Type(facility.Type.ToString());
            view.Title(IconKind.BusStop, type != null ? Translations.T(type.Name) : facility.Type.ToString());
            view.GoTo(facility.Position);
            view.Lens("transit.lines");
            NeedsChecklist.Transport(em, stop, facility, type, view);   // issue #609

            view.Section(IconKind.BusLine, Translations.T("Lines calling here"));
            List<(Entity e, BusLine line)> lines = TransportEditor.Lines(em);
            lines.Sort((a, b) => a.line.Number.CompareTo(b.line.Number));
            int calling = 0;
            foreach ((Entity e, BusLine line) in lines)
            {
                bool here = false;
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) here |= s.Stop == stop;
                if (!here) continue;
                calling++;
                (float r, float g, float b) = LineColours.Rgb(line.ColourRgb);
                string label = LineLabels.Of(line.Number.ToString(Translations.Culture), TransitLineNames.Get(em, e));
                var chip = Ui.Raw(label, "os-line-badge");
                chip.enableRichText = false; // a player's text, shown as typed
                chip.style.backgroundColor = new Color(r, g, b);
                chip.style.color = LineColours.Dark(line.ColourRgb) ? Color.black : Color.white;
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(chip);
                view.Add(row);
            }

            if (calling == 0)
            {
                view.Note(Translations.T("No line calls here yet."));
                return;
            }

            Departures(em, stop, lines, view);
        }

        /// <summary>The most departures a card shows, and the most from one line each way.</summary>
        const int BoardRows = 8, BoardRowsPerPlace = 2;

        /// <summary>The next departures from this stop (issue #676, <see cref="DepartureBoard"/>), and the lines with none and why.</summary>
        static void Departures(EntityManager em, Entity stop, List<(Entity e, BusLine line)> lines, InspectView view)
        {
            view.Section(IconKind.Clock, Translations.T("Next departures"));
            BusService service = TransportSystem.Of(em.World)?.Buses;
            using EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (service == null || !clocks.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            long key = (long)PersistentIds.Of(em, stop);
            long dayNumber = GameCalendar.DayNumber(clock.CalendarMs);
            ServiceDay day = Timetable.DayOf((int)dayNumber, Core.People.PublicHolidayCalendar.Current.IsHoliday((int)dayNumber));
            int minute = (int)((clock.CalendarMs - dayNumber * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            var departures = new List<BoardDeparture>();
            var quiet = new List<(BusLine line, string why)>();
            var shown = new Dictionary<int, (Entity e, BusLine line, BusService.Line running)>();
            foreach ((Entity e, BusLine line) in lines)
            {
                bool here = false;
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) here |= s.Stop == stop;
                if (!here) continue;
                BusService.Line running = service.LineByNumber(line.Number);
                if (running == null || running.Suspended)
                {
                    quiet.Add((line, running?.CutReason ?? Translations.T("not running")));
                    continue;
                }

                var places = new List<int>();
                for (int i = 0; i < running.Round.Count; i++)
                {
                    if (running.Round[i].Key == key) places.Add(i);
                }

                List<BoardDeparture> own = DepartureBoard.Estimate(line.Number, running.LegSeconds, running.Termini, running.Plan.LayoverSeconds,
                    running.HeadwayNow, at => SinceLast(running, at, clock.Tick), Vehicles(running, clock.Tick), places, BoardRowsPerPlace);
                if (own.Count == 0)
                {
                    int from = DepartureBoard.ServiceFrom(running.Def?.Timetable, day, minute);
                    quiet.Add((line, from < 0 ? Translations.T("no more service today")
                        : from > minute ? Translations.T("service from {0}", $"{from / 60:00}:{from % 60:00}")
                        : Translations.T("no vehicle on the way")));
                    continue;
                }

                departures.AddRange(own);
                shown[line.Number] = (e, line, running);
            }

            departures.Sort(DepartureBoard.Compare);
            for (int i = 0; i < departures.Count && i < BoardRows; i++)
            {
                BoardDeparture d = departures[i];
                (Entity e, BusLine line, BusService.Line running) = shown[d.Line];
                var row = Ui.Box("os-row", "os-inspect-row");
                row.Add(LineBadge(em, e, line));
                // A line there and back calls at most stops twice: say which way this one goes.
                if (running.Def != null && running.Def.Shape == LineShape.TwoWay && running.Termini.Count > 1)
                {
                    row.Add(Ui.Raw(d.Place < running.Termini[1] ? Translations.T("outbound") : Translations.T("return"), "os-note"));
                }

                row.Add(Ui.Box("os-grow"));
                int minutes = (int)(d.Seconds / 60f);
                row.Add(Ui.Raw(minutes < 1 ? Translations.T("now") : Translations.T("{0} min", minutes), "os-inspect-value"));
                row.tooltip = Translations.T("An estimate from where the vehicles are, in the same minutes as the headways and waits");
                view.Add(row);
            }

            foreach ((BusLine line, string why) in quiet)
            {
                view.Note(Translations.T("Line {0}: {1}", line.Number, why));
            }
        }

        static VisualElement LineBadge(EntityManager em, Entity e, BusLine line)
        {
            (float r, float g, float b) = LineColours.Rgb(line.ColourRgb);
            var chip = Ui.Raw(LineLabels.Of(line.Number.ToString(Translations.Culture), TransitLineNames.Get(em, e)), "os-line-badge");
            chip.enableRichText = false; // a player's text, shown as typed
            chip.style.backgroundColor = new Color(r, g, b);
            chip.style.color = LineColours.Dark(line.ColourRgb) ? Color.black : Color.white;
            return chip;
        }

        static float SinceLast(BusService.Line line, int place, ulong tick) =>
            line.LastDeparture.TryGetValue(place, out ulong last) && tick >= last ? (tick - last) / (float)SimConstants.TicksPerSecond : -1f;

        static List<BoardVehicle> Vehicles(BusService.Line line, ulong tick)
        {
            var vehicles = new List<BoardVehicle>();
            foreach (BusService.Run run in line.Runs)
            {
                var v = new BoardVehicle { At = run.At };
                if (run.At >= 0 && run.At < line.LegSeconds.Count)
                {
                    if (run.Agent >= 0)
                    {
                        v.OnLeg = true;
                        v.LegElapsedSeconds = tick >= run.LegStart ? (tick - run.LegStart) / (float)SimConstants.TicksPerSecond : 0f;
                    }
                    else if (run.ShortLeg)
                    {
                        // Waiting at a passing place on the way to its next stop: about half the leg to go.
                        v.OnLeg = true;
                        v.LegElapsedSeconds = line.LegSeconds[run.At] * 0.5f;
                    }
                    else
                    {
                        v.WaitSeconds = run.ReadyTick > tick ? (run.ReadyTick - tick) / (float)SimConstants.TicksPerSecond : 0f;
                    }
                }

                vehicles.Add(v);
            }

            return vehicles;
        }
    }
}
