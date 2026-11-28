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
    /// <summary>The <c>monorail</c> console command: monorails (see docs/COMMANDS.md and docs/TRANSIT.md, "Monorails").</summary>
    static class MonorailConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "monorail",
                Usage = "[straddle | suspended <x1> <z1> [via] <x2> <z2>... | trains <number> <count> | remove <number>]",
                Help = "Lists the monorails, builds one through stations at the points given (in order; a point after 'via' is a bend, not a station), sets a line's trains, or takes one down.",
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
                    return List();
                case "remove":
                {
                    if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    {
                        return Translations.T("Use: monorail remove <number>.");
                    }

                    if (MonorailEditor.FindLine(Em, number) == Entity.Null)
                    {
                        return Translations.T("There is no monorail {0}.", number);
                    }

                    CommandQueue.Enqueue(new RemoveMonorailLineCommand(number));
                    return Translations.T("Taking down monorail {0}.", number);
                }

                case "trains":
                {
                    if (args.Length != 3 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
                        || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int trains) || trains < 1)
                    {
                        return Translations.T("Use: monorail trains <number> <count>.");
                    }

                    if (MonorailEditor.FindLine(Em, number) == Entity.Null)
                    {
                        return Translations.T("There is no monorail {0}.", number);
                    }

                    CommandQueue.Enqueue(new SetMonorailTrainsCommand(number, trains));
                    return Translations.T("Monorail {0} is to run {1} trains (as many as its signalling allows).", number, trains);
                }

                case "straddle":
                case "suspended":
                    return Build("monorail." + word, args);
                default:
                    return Translations.T("Use: monorail, monorail straddle|suspended <x1> <z1> [via] <x2> <z2>..., monorail trains <number> <count> or monorail remove <number>.");
            }
        }

        static string Build(string typeId, string[] args)
        {
            var points = new List<float3>();
            var stations = new List<bool>();
            bool bend = false;
            for (int i = 1; i < args.Length; i++)
            {
                if (string.Equals(args[i], "via", System.StringComparison.OrdinalIgnoreCase))
                {
                    bend = true;
                    continue;
                }

                if (i + 1 >= args.Length
                    || !float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    return Translations.T("'{0}' is not a point (two numbers).", args[i]);
                }

                points.Add(new float3(x, 0f, z));
                stations.Add(!bend);
                bend = false;
                i++;
            }

            MonorailType type = MonorailCatalog.Type(typeId);
            string check = MonorailEditor.Check(Em, type, points, stations, Core.GameSession.IsScenarioEditor, out MonorailLayout layout);
            if (check != null)
            {
                return Translations.T(check);
            }

            double cycle = Monorails.CycleSeconds(type, layout.SectionMetres);
            int trains = Monorails.DefaultTrains(type, cycle);
            int headway = Monorails.HeadwaySeconds(cycle, trains);
            CommandQueue.Enqueue(new AddMonorailLineCommand(type.Id, points, stations));
            return Translations.T("Building a {0}: {1:0} m of beam on {2} piers, {3} stations, {4} trains every {5} s ({6} people an hour each way), {7:0} min end to end, for {8}.",
                Translations.T(type.Name), layout.BeamMetres, layout.Piers, layout.Stations, trains, headway,
                Monorails.CapacityPerHour(type, headway), (cycle / 2.0 - type.TurnbackSeconds) / 60.0, MunicipalBudget.Money(layout.BuildCents(type, trains)));
        }

        static string List()
        {
            var sb = new StringBuilder();
            foreach ((Entity e, MonorailLine line) in MonorailEditor.Lines(Em))
            {
                MonorailType type = MonorailCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                MonorailLayout built = MonorailLayout.Of(MonorailEditor.Supports(Em, e));
                double cycle = Monorails.CycleSeconds(type, built.SectionMetres);
                int trains = Monorails.ClampTrains(type, cycle, line.Trains);
                sb.Append(Translations.T("Monorail {0}, {1}: {2} stations, {3:0} m, {4} trains every {5} s; {6} riders this month ({7} last month), fares {8}, running costs {9} this month.",
                    line.Number, Translations.T(type.Name), built.Stations, built.BeamMetres, trains, Monorails.HeadwaySeconds(cycle, trains),
                    line.RidersThisMonth, line.RidersLastMonth, MunicipalBudget.Money(line.FaresThisMonthCents), MunicipalBudget.Money(line.RunningThisMonthCents)));
                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No monorails yet.") : sb.ToString().TrimEnd();
        }
    }
}
