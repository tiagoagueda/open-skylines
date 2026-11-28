using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>robotaxi</c> console command (issue #423; docs/TRANSIT.md
    /// "On-demand mobility"): each robotaxi service's service area (the whole
    /// municipality, or its km²) and the rides refused for starting or ending
    /// outside it; <c>robotaxi whole &lt;type&gt;</c> gives a service the whole
    /// municipality again.
    /// </summary>
    static class RobotaxiConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "robotaxi",
                Usage = "[whole <type>]",
                Help = "Lists each robotaxi service's service area and the rides refused outside it, or gives a service the whole municipality again.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            OnDemandSystem system = OnDemandSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (system == null) return Translations.T("No city is open.");
            if (args.Length > 0 && args[0].ToLowerInvariant() == "whole")
            {
                if (args.Length != 2) return Translations.T("Use: robotaxi whole <type>.");
                CommandQueue.Enqueue(new SetServiceAreaCommand(args[1], ServiceAreaEdit.WholeMunicipality, null));
                return Translations.T("{0} will serve the whole municipality.", args[1]);
            }

            var sb = new StringBuilder();
            foreach (MobilityServiceType t in MobilityCatalog.Types)
            {
                if (t == null || t.Kind != MobilityKind.Robotaxi) continue;
                ServiceArea area = system.Mobility.Area(t.Id);
                long refused = system.Mobility.Service(t.Id)?.Stats.OutsideArea ?? 0;
                sb.Append(area == null
                    ? Translations.T("{0} ({1}): the whole municipality", Translations.T(t.Name), t.Id)
                    : Translations.T("{0} ({1}): {2} km², {3} rides refused outside it", Translations.T(t.Name), t.Id,
                        area.SquareKm.ToString("0.0", CultureInfo.InvariantCulture), refused)).Append('\n');
            }

            return sb.Length == 0 ? Translations.T("There is no robotaxi service in the loaded content.") : sb.ToString().TrimEnd();
        }
    }
}
