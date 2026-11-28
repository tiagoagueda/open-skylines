using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Localization;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>The <c>irrigation</c> console command (issue #398): the irrigation schemes, building and removing one (see docs/COMMANDS.md).</summary>
    static class IrrigationConsole
    {
        const string UsageText = "Usage: irrigation [<id> | add dam <dam id> <x> <z> [<x> <z>...] [reach <m>] | add river <x> <z> <x> <z> [<x> <z>...] [reach <m>] | remove <id>]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "irrigation",
                Usage = "[<id> | add dam <dam id> <x> <z>... | add river <x> <z> <x> <z>... [reach <m>] | remove <id>]",
                Help = "Lists the irrigation schemes (canal, fields served, water asked and given); one scheme; builds one: an outlet at a dam, or an intake on a river at the first point, with its main canal through the points (metres east and north) watering the farm fields within reach of it (300 m unless given); or removes one.",
                Run = Run,
            });
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            IrrigationWorks works = IrrigationSession.Current;
            if (args.Length == 0)
            {
                if (works.Schemes.Count == 0) return Translations.T("No irrigation schemes.");
                var list = new StringBuilder();
                foreach (IrrigationScheme s in works.Schemes)
                {
                    if (list.Length > 0) list.Append('\n');
                    list.Append(IrrigationSession.Describe(s));
                }

                return list.ToString();
            }

            string what = args[0].ToLowerInvariant();
            if (what == "remove" && args.Length == 2 && int.TryParse(args[1], NumberStyles.Integer, Inv, out int gone))
            {
                CommandQueue.Enqueue(new RemoveIrrigationCommand(gone));
                return Translations.T("Removing irrigation scheme {0}.", gone.ToString(Inv));
            }

            if (what == "add" && args.Length >= 3)
            {
                IrrigationSource source;
                int damId = 0, next;
                switch (args[1].ToLowerInvariant())
                {
                    case "dam":
                        if (!int.TryParse(args[2], NumberStyles.Integer, Inv, out damId)) return UsageText;
                        source = IrrigationSource.Reservoir;
                        next = 3;
                        break;
                    case "river":
                        source = IrrigationSource.River;
                        next = 2;
                        break;
                    default:
                        return UsageText;
                }

                float reach = 0f;
                var points = new List<float2>();
                for (int k = next; k < args.Length; k += 2)
                {
                    if (k + 1 >= args.Length) return UsageText;
                    if (args[k].Equals("reach", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!float.TryParse(args[k + 1], NumberStyles.Float, Inv, out reach) || reach <= 0f) return UsageText;
                        continue;
                    }

                    if (!float.TryParse(args[k], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[k + 1], NumberStyles.Float, Inv, out float z)) return UsageText;
                    points.Add(new float2(x, z));
                }

                IrrigationScheme planned = IrrigationSession.Plan(source, damId, points.ToArray(), reach, out string reason);
                if (reason != null) return Translations.T(reason);
                CommandQueue.Enqueue(new BuildIrrigationCommand(source, damId, points.ToArray(), reach));
                return Translations.T("Building an irrigation canal of {0} for {1}.", Core.Setup.DisplayUnits.Length(planned.LengthM),
                    Core.Economy.MunicipalBudget.Money(planned.CostCents));
            }

            if (args.Length == 1 && int.TryParse(args[0], NumberStyles.Integer, Inv, out int id))
            {
                IrrigationScheme s = works.Get(id);
                return s == null ? Translations.T("No irrigation scheme {0}.", id.ToString(Inv)) : IrrigationSession.Describe(s);
            }

            return UsageText;
        }
    }
}
