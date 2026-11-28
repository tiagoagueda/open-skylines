using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// The kind of a line, chosen when it is made: a <see cref="TransitMode"/>
    /// (bus, tram, metro, commuter rail, intercity, high-speed...). It decides
    /// which depot the line runs from, the first vehicle it gets (the
    /// catalog's first of the mode on the market) and its starting timetable;
    /// afterwards the line's kind is its vehicle's mode, so choosing a vehicle
    /// of another kind in the lines panel changes it. Left unchosen
    /// ("automatic"), a line takes its depot's usual kind; a train line the
    /// first rail kind whose trains fit every station and reach every leg, so
    /// a line on metro track becomes a metro line. See docs/TRANSIT.md.
    /// </summary>
    public static class LineKinds
    {
        /// <summary>Every kind a line can be made as, in the order the line tool offers them.</summary>
        public static readonly IReadOnlyList<TransitMode> All = new[]
        {
            TransitMode.Bus, TransitMode.Trolleybus, TransitMode.Coach, TransitMode.Tram,
            TransitMode.LightRail, TransitMode.Metro, TransitMode.CommuterRail, TransitMode.HeavyRail, TransitMode.HighSpeedRail,
            TransitMode.RackRailway, TransitMode.Maglev, TransitMode.VacuumTube,
        };

        /// <summary>The kinds an automatic train line tries, in order: commuter first (it was the only one), then the rest.</summary>
        static readonly TransitMode[] s_AutoRail =
        {
            TransitMode.CommuterRail, TransitMode.Metro, TransitMode.HeavyRail, TransitMode.HighSpeedRail, TransitMode.LightRail,
            TransitMode.RackRailway, TransitMode.Maglev, TransitMode.VacuumTube,
        };

        /// <summary>The kind a line from this depot gets when none is chosen and nothing else fits.</summary>
        public static TransitMode DefaultFor(TransportFacilityKind depot) => depot switch
        {
            TransportFacilityKind.RailDepot => TransitMode.CommuterRail,
            TransportFacilityKind.TramDepot => TransitMode.Tram,
            TransportFacilityKind.CoachTerminal => TransitMode.Coach,
            _ => TransitMode.Bus,
        };

        /// <summary>The kinds an automatic line from this depot tries, best first.</summary>
        public static IReadOnlyList<TransitMode> AutomaticFor(TransportFacilityKind depot) =>
            depot == TransportFacilityKind.RailDepot ? s_AutoRail : new[] { DefaultFor(depot) };

        /// <summary>
        /// Whether a line of this kind runs from this depot: trams from a tram
        /// depot, trains (light rail, metro and main-line kinds) from a train
        /// depot, road vehicles from a bus depot, coaches from a coach terminal.
        /// </summary>
        public static bool RunsFrom(TransitMode mode, TransportFacilityKind depot) => depot switch
        {
            TransportFacilityKind.TramDepot => mode == TransitMode.Tram,
            TransportFacilityKind.RailDepot => TrainRoutes.KindOf(mode) != null,
            TransportFacilityKind.BusDepot => TransitModes.GuidewayOf(mode) == Guideway.Road,
            TransportFacilityKind.CoachTerminal => mode == TransitMode.Coach,
            _ => false,
        };

        /// <summary>Why a line of this kind cannot run from this depot, or null when it can. Untranslated.</summary>
        public static string DepotReason(TransitMode mode, TransportFacilityKind depot)
        {
            if (RunsFrom(mode, depot))
            {
                return null;
            }

            if (mode == TransitMode.Tram)
            {
                return Translations.Mark("A tram line runs from a tram depot.");
            }

            if (depot == TransportFacilityKind.CoachTerminal)
            {
                return Translations.Mark("A coach terminal's lines run coaches.");
            }

            return TrainRoutes.KindOf(mode) != null
                ? Translations.Mark("A train line runs from a train depot.")
                : TransitModes.GuidewayOf(mode) == Guideway.Road
                    ? Translations.Mark("A bus, trolleybus or coach line runs from a bus depot.")
                    : Translations.Mark("No depot runs this kind of line yet.");
        }

        /// <summary>
        /// Whether a line of this kind runs from a depot of this type: a depot
        /// with yards (<see cref="TransportFacilityType.Yards"/>, issue #433)
        /// runs only the kinds of its yards (metro trains from a metro depot,
        /// main-line trains from a train depot, each yard of a combined site
        /// its own system); one without runs what its kind does
        /// (<see cref="RunsFrom(TransitMode, TransportFacilityKind)"/>).
        /// </summary>
        public static bool RunsFrom(TransitMode mode, TransportFacilityType depot) =>
            depot != null && (depot.Yards == null ? RunsFrom(mode, depot.Kind) : DepotYards.IndexOf(depot, mode) >= 0);

        /// <summary>Why a line of this kind cannot run from a depot of this type, or null when it can. Untranslated.</summary>
        public static string DepotReason(TransitMode mode, TransportFacilityType depot)
        {
            if (depot == null || RunsFrom(mode, depot))
            {
                return null;
            }

            if (depot.Yards == null || TrainRoutes.KindOf(mode) == null)
            {
                return DepotReason(mode, depot.Kind);
            }

            return mode switch
            {
                TransitMode.Metro => Translations.Mark("A metro line runs from a metro depot."),
                TransitMode.LightRail => Translations.Mark("A light rail line runs from a light rail depot."),
                TransitMode.Maglev => Translations.Mark("A maglev line runs from a maglev depot."),
                TransitMode.VacuumTube => Translations.Mark("A vacuum tube line runs from a vacuum tube depot."),
                _ => Translations.Mark("This depot has no yard for this kind of train."),
            };
        }

        /// <summary>The kinds an automatic line from a depot of this type tries, best first: its kind's, kept to those its yards take.</summary>
        public static IReadOnlyList<TransitMode> AutomaticFor(TransportFacilityType depot)
        {
            if (depot == null)
            {
                return new[] { TransitMode.Bus };
            }

            if (depot.Yards == null)
            {
                return AutomaticFor(depot.Kind);
            }

            var kinds = new List<TransitMode>();
            foreach (TransitMode m in AutomaticFor(depot.Kind))
            {
                if (RunsFrom(m, depot)) kinds.Add(m);
            }

            // A yard's kind the depot's kind does not try (a rack yard): after them, in the yards' order.
            for (int i = 0; i < depot.Yards.Length; i++)
            {
                if (TryParse(depot.Yards[i], out TransitMode m) && !kinds.Contains(m)) kinds.Add(m);
            }

            return kinds.Count > 0 ? kinds : AutomaticFor(depot.Kind);
        }

        /// <summary>
        /// The timetable a new line of this kind starts with, or null for the
        /// standard urban timetable (<see cref="Timetable.UrbanDefault"/>):
        /// metros run often, commuter trains every quarter of an hour in the
        /// peaks, intercity and high-speed trains at clock-face times, coaches hourly.
        /// </summary>
        public static Timetable DefaultTimetable(TransitMode mode) => mode switch
        {
            TransitMode.Metro => Timetable.Frequent(),
            TransitMode.CommuterRail => Timetable.Suburban(),
            TransitMode.HeavyRail or TransitMode.Coach => Intercity(),
            TransitMode.HighSpeedRail or TransitMode.Maglev or TransitMode.VacuumTube => HighSpeed(),
            TransitMode.RackRailway => Timetable.Suburban(),
            _ => null,
        };

        /// <summary>A train an hour on weekdays from 6 to 22, every two hours at weekends, at the same minutes past the hour.</summary>
        public static Timetable Intercity()
        {
            var t = new Timetable { Kind = TimetableKind.ClockFace };
            t.SetPeriods(ServiceDay.Weekday, new[] { new ServicePeriod(6 * 60, 22 * 60, 60 * 60) });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(7 * 60, 22 * 60, 120 * 60) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(7 * 60, 22 * 60, 120 * 60) });
            return t;
        }

        /// <summary>A train an hour in the weekday peaks (7-10, 16-20), every two hours otherwise from 6 to 22 and at weekends.</summary>
        public static Timetable HighSpeed()
        {
            var t = new Timetable { Kind = TimetableKind.ClockFace };
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, 120 * 60),
                new ServicePeriod(7 * 60, 10 * 60, 60 * 60),
                new ServicePeriod(10 * 60, 16 * 60, 120 * 60),
                new ServicePeriod(16 * 60, 20 * 60, 60 * 60),
                new ServicePeriod(20 * 60, 22 * 60, 120 * 60),
            });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(7 * 60, 22 * 60, 120 * 60) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(7 * 60, 22 * 60, 120 * 60) });
            return t;
        }

        /// <summary>The kind's name in the line tool, untranslated.</summary>
        public static string Name(TransitMode mode) => mode switch
        {
            TransitMode.Bus => Translations.Mark("Bus line"),
            TransitMode.Trolleybus => Translations.Mark("Trolleybus line"),
            TransitMode.Coach => Translations.Mark("Coach line"),
            TransitMode.Tram => Translations.Mark("Tram line"),
            TransitMode.LightRail => Translations.Mark("Light rail line"),
            TransitMode.Metro => Translations.Mark("Metro line"),
            TransitMode.CommuterRail => Translations.Mark("Commuter rail line"),
            TransitMode.HeavyRail => Translations.Mark("Intercity line"),
            TransitMode.HighSpeedRail => Translations.Mark("High-speed line"),
            TransitMode.Ferry => Translations.Mark("Ferry line"),
            TransitMode.Funicular => Translations.Mark("Funicular"),
            TransitMode.Freight => Translations.Mark("Freight train service"),
            TransitMode.Monorail => Translations.Mark("Monorail line"),
            TransitMode.RackRailway => Translations.Mark("Rack railway line"),
            TransitMode.Maglev => Translations.Mark("Maglev line"),
            TransitMode.VacuumTube => Translations.Mark("Vacuum tube line"),
            _ => Translations.Mark("Cable car line"),
        };

        /// <summary>
        /// The kind from a word, as the console and scripts write it ("metro",
        /// "commuter", "intercity", "high_speed"...); false when it names none.
        /// </summary>
        public static bool TryParse(string text, out TransitMode mode)
        {
            mode = TransitMode.Bus;
            switch (text?.Trim().ToLowerInvariant().Replace('-', '_'))
            {
                case "bus": mode = TransitMode.Bus; return true;
                case "trolleybus": case "trolley": mode = TransitMode.Trolleybus; return true;
                case "coach": mode = TransitMode.Coach; return true;
                case "tram": mode = TransitMode.Tram; return true;
                case "light_rail": case "lightrail": case "lrt": mode = TransitMode.LightRail; return true;
                case "metro": case "subway": case "underground": mode = TransitMode.Metro; return true;
                case "commuter": case "commuter_rail": case "suburban": case "regional": mode = TransitMode.CommuterRail; return true;
                case "intercity": case "heavy": case "main_line": case "mainline": case "ic": mode = TransitMode.HeavyRail; return true;
                case "high_speed": case "highspeed": case "hs": case "hsr": mode = TransitMode.HighSpeedRail; return true;
                case "rack": case "cog": case "rack_railway": case "cog_railway": mode = TransitMode.RackRailway; return true;
                case "maglev": mode = TransitMode.Maglev; return true;
                case "vacuum_tube": case "vacuumtube": case "hyperloop": mode = TransitMode.VacuumTube; return true;
                default: return false;
            }
        }
    }
}
