using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>The <c>ferry</c> console command: ferry lines (see docs/COMMANDS.md and docs/TRANSIT.md, "Ferry lines").</summary>
    static class FerryConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "ferry",
                Usage = "[passenger | ropax <x1> <z1> <x2> <z2> [<x3> <z3>...] | remove <number> | every <number> <peak minutes> <other minutes> | every <number> default]",
                Help = "Lists the ferry lines, opens one through piers at the points given (in order), closes one, or sets how often its ferries sail.",
                Run = Run,
            });
        }

        static EntityManager Em => World.DefaultGameObjectInjectionWorld.EntityManager;

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No city is open.");
            }

            string word = args.Length > 0 ? args[0].ToLowerInvariant() : null;
            switch (word)
            {
                case null:
                case "list":
                    return List(world);
                case "remove":
                    if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    {
                        return Translations.T("Use: ferry remove <number>.");
                    }

                    if (FerryEditor.FindLine(Em, number) == Entity.Null)
                    {
                        return Translations.T("There is no ferry line {0}.", number);
                    }

                    CommandQueue.Enqueue(new RemoveFerryLineCommand(number));
                    return Translations.T("Closing ferry line {0}.", number);
                case "every":
                    return Every(args);
                case "passenger":
                case "ropax":
                {
                    if (args.Length < 5 || (args.Length - 1) % 2 != 0)
                    {
                        return Translations.T("Use: ferry passenger|ropax <x1> <z1> <x2> <z2> [<x3> <z3>...].");
                    }

                    var piers = new List<float3>();
                    for (int i = 1; i + 1 < args.Length; i += 2)
                    {
                        if (!float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                            || !float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        {
                            return Translations.T("'{0}' is not a number.", args[i] + " " + args[i + 1]);
                        }

                        piers.Add(new float3(x, 0f, z));
                    }

                    FerryType type = FerryCatalog.Type("ferry." + word);
                    string check = FerryEditor.Check(Em, type, piers, Core.GameSession.IsScenarioEditor, out FerryRoute route);
                    if (check != null)
                    {
                        return Translations.T(check);
                    }

                    CommandQueue.Enqueue(new AddFerryLineCommand(type.Id, piers));
                    int minutes = (int)math.ceil(FerryService.Plan(type, route.SectionMetres).RunningSeconds / 2f / 60f);
                    return Translations.T("Opening a {0} line: {1:0} m over the water, {2} min end to end, for {3}.",
                        Translations.T(type.Name), route.Metres, minutes, MunicipalBudget.Money(FerryEditor.BuildCents(Em, type, piers)));
                }

                default:
                    return Translations.T("Use: ferry, ferry passenger|ropax <x1> <z1> <x2> <z2> [<x3> <z3>...], ferry remove <number> or ferry every <number> <peak minutes> <other minutes>.");
            }
        }

        // ferry every <number> <peak> <other> | default: a timetable from 6 (7 at weekends) to midnight.
        static string Every(string[] args)
        {
            if (args.Length < 3 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                return Translations.T("Use: ferry every <number> <peak minutes> <other minutes>, or ferry every <number> default.");
            }

            if (FerryEditor.FindLine(Em, number) == Entity.Null)
            {
                return Translations.T("There is no ferry line {0}.", number);
            }

            if (args[2].ToLowerInvariant() == "default")
            {
                CommandQueue.Enqueue(new SetFerryTimetableCommand(number, null));
                return Translations.T("Ferry line {0} goes back to its standard timetable.", number);
            }

            if (args.Length != 4 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int peak)
                || !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int other) || peak < 5 || other < 5)
            {
                return Translations.T("Use: ferry every <number> <peak minutes> <other minutes> (5 minutes or more).");
            }

            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, other * 60),
                new ServicePeriod(7 * 60, 10 * 60, peak * 60),
                new ServicePeriod(10 * 60, 17 * 60, other * 60),
                new ServicePeriod(17 * 60, 20 * 60, peak * 60),
                new ServicePeriod(20 * 60, 24 * 60, other * 60),
            });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(7 * 60, 24 * 60, other * 60) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(7 * 60, 24 * 60, other * 60) });
            CommandQueue.Enqueue(new SetFerryTimetableCommand(number, t));
            return Translations.T("Ferry line {0}: every {1} min in the peaks, {2} min otherwise.", number, peak, other);
        }

        static string List(World world)
        {
            var sb = new StringBuilder();
            FerrySystem ferries = FerrySystem.Of(world);
            foreach ((Entity e, FerryLine line) in FerryEditor.Lines(Em))
            {
                FerryType type = FerryCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                FerryRoute route = FerryEditor.Route(Em, e);
                (int vessels, int headway) = ferries?.Service(line.Number) ?? (0, 0);
                string now = headway > 0 ? Translations.T("every {0} min now", (headway + 59) / 60) : Translations.T("not sailing now");
                sb.Append(Translations.T("Ferry line {0}, {1}: {2} piers, {3:0} m, {4} vessels, {5}; {6} riders this month ({7} last month), fares {8} this month.",
                    line.Number, Translations.T(type.Name), route.Piers, route.Metres, vessels, now, line.RidersThisMonth, line.RidersLastMonth,
                    MunicipalBudget.Money(line.FaresThisMonthCents)));
                if (type.CarriesCars)
                {
                    sb.Append(' ');
                    sb.Append(Translations.T("{0} cars this month ({1} last month), {2}.", line.CarsThisMonth, line.CarsLastMonth, MunicipalBudget.Money(line.CarFaresThisMonthCents)));
                }

                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No ferry lines yet.") : sb.ToString().TrimEnd();
        }
    }
}
