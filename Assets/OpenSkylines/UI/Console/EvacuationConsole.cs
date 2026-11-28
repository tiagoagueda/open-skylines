using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>evacuate</c> console command (issue #358): the evacuation orders and where their people are; ordering an area evacuated and lifting an order (see docs/COMMANDS.md).</summary>
    static class EvacuationConsole
    {
        const string UsageText = "Usage: evacuate [<x> <z> <radius> [hours] | lift <id>]";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "evacuate",
                Usage = "[<x> <z> <radius> [hours] | lift <id>]",
                Help = "Lists the evacuation orders with the people away, in shelters and who stayed; orders the homes within a radius (metres) of a point evacuated, for some hours or until lifted; or lifts an order, and its people go home.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            EvacuationLedger ledger = EvacuationSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (ledger == null) return Translations.T("No game is running.");

            if (args.Length == 0)
            {
                var text = new StringBuilder();
                (int away, int sheltered, int elsewhere, int stayed) = ledger.Count();
                text.Append(Translations.T("{0} people away from home: {1} in shelters, {2} with family or out of town; {3} stayed.",
                    DisplayUnits.Count(away), DisplayUnits.Count(sheltered), DisplayUnits.Count(elsewhere), DisplayUnits.Count(stayed)));
                foreach (EvacuationZone z in ledger.Zones)
                {
                    text.Append('\n');
                    string why = string.IsNullOrEmpty(z.Reason) ? Translations.T("Evacuation") : Translations.T(z.Reason);
                    text.Append(Translations.T("{0}: {1}, {2}; {3} households, {4} people: {5} to shelters, {6} elsewhere, {7} stayed.",
                        z.Id.ToString(Inv), why, z.InForce ? Translations.T("in force") : Translations.T("lifted"),
                        DisplayUnits.Count(z.Households), DisplayUnits.Count(z.People), DisplayUnits.Count(z.Sheltered),
                        DisplayUnits.Count(z.Elsewhere), DisplayUnits.Count(z.Stayed)));
                }

                return text.ToString();
            }

            if (args[0].ToLowerInvariant() == "lift")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return UsageText;
                CommandQueue.Enqueue(new LiftEvacuationCommand(id));
                return Translations.T("Evacuation {0} is lifted at the next step.", id.ToString(Inv));
            }

            if (args.Length < 3
                || !float.TryParse(args[0], NumberStyles.Float, Inv, out float x)
                || !float.TryParse(args[1], NumberStyles.Float, Inv, out float zz)
                || !float.TryParse(args[2], NumberStyles.Float, Inv, out float radius))
            {
                return UsageText;
            }

            int hours = 0;
            if (args.Length >= 4 && !int.TryParse(args[3], NumberStyles.Integer, Inv, out hours)) return UsageText;
            CommandQueue.Enqueue(new OrderEvacuationCommand(x, zz, radius, hours));
            return hours > 0
                ? Translations.T("The homes within {0} are evacuated from the next step, for {1} hours.", DisplayUnits.Length(radius), hours.ToString(Inv))
                : Translations.T("The homes within {0} are evacuated from the next step, until the order is lifted.", DisplayUnits.Length(radius));
        }
    }
}
