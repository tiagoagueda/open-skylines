using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>heli</c> console command (issue #425; docs/COMMANDS.md, docs/TRANSIT.md
    /// "Passenger helicopters"): the pads, the shuttle lines and their days, and
    /// opening and closing a line between two pads.
    /// </summary>
    static class HeliConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "heli",
                Usage = "[pads | corridors | line <from pad> <to pad> [<type>] | remove <number>]",
                Help = "Lists the helicopter shuttle lines, the pads they may use (heliports, rooftop helipads, airports) or the flight corridors drawn, opens a line between two pads, or closes one.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            HeliShuttleSystem system = HeliShuttleSystem.Of(world);
            if (system == null)
            {
                return Translations.T("No city is open.");
            }

            string word = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            switch (word)
            {
                case "pads":
                {
                    Dictionary<long, HeliPad> pads = system.Pads(world.EntityManager, out int airport);
                    if (pads.Count == 0) return Translations.T("No helipads: place a heliport (props, core.europe-airports) or a building with a rooftop helipad.");
                    var sb = new StringBuilder();
                    foreach (HeliPad p in pads.Values.OrderBy(p => p.Id))
                    {
                        sb.Append(Translations.T("Pad {0} at {1}, {2}{3}{4}", p.Id, ((int)p.X).ToString(CultureInfo.InvariantCulture), ((int)p.Z).ToString(CultureInfo.InvariantCulture),
                            p.Airport ? Translations.T(" (the airport)") : string.Empty, p.Passengers ? string.Empty : Translations.T(" (emergency services only)"))).Append('\n');
                    }

                    return sb.ToString().TrimEnd();
                }

                case "line":
                {
                    if (args.Length < 3 || !long.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long from)
                        || !long.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long to))
                    {
                        return Translations.T("Use: heli line <from pad> <to pad> [<type>].");
                    }

                    string type = args.Length > 3 ? args[3] : TransportContent.Current.Helicopters.All.FirstOrDefault()?.Id;
                    CommandQueue.Enqueue(new AddHeliLineCommand(type, from, to));
                    return Translations.T("Opening a helicopter shuttle between pads {0} and {1}.", from, to);
                }

                case "corridors":
                {
                    // The flight corridors the player drew (#425).
                    if (system.Lines.Corridors.Count == 0) return Translations.T("No flight corridors drawn: the lines follow the water and the main roads.");
                    var sb = new StringBuilder();
                    foreach (KeyValuePair<int, List<(float x, float z)>> c in system.Lines.Corridors.All)
                    {
                        sb.Append(Translations.T("Corridor {0}: {1} points from {2}, {3}", c.Key, c.Value.Count,
                            ((int)c.Value[0].x).ToString(CultureInfo.InvariantCulture), ((int)c.Value[0].z).ToString(CultureInfo.InvariantCulture))).Append('\n');
                    }

                    return sb.ToString().TrimEnd();
                }

                case "remove":
                    if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    {
                        return Translations.T("Use: heli remove <number>.");
                    }

                    CommandQueue.Enqueue(new RemoveHeliLineCommand(number));
                    return Translations.T("Closing helicopter line {0}.", number);

                default:
                {
                    if (system.Lines.Count == 0) return Translations.T("No helicopter shuttle lines. Use: heli line <from pad> <to pad>.");
                    var sb = new StringBuilder();
                    foreach (HeliLine l in system.Lines.Lines)
                    {
                        HelicopterServiceType t = TransportContent.Current.Helicopters.Find(l.TypeId);
                        HeliShuttleDay d = l.Stats.LastDay;
                        sb.Append(Translations.T("Line {0}: {1}, pads {2} to {3}{4} · last day {5} flights, {6} passengers ({7} to or from planes), {8} in fares, {9} in costs",
                            l.Number, t != null ? Translations.T(t.Name) : l.TypeId, l.FromPad, l.ToPad, l.Flying ? string.Empty : Translations.T(" (not flying)"),
                            d.Departures, d.Passengers, d.AirportPassengers, MunicipalBudget.Money(d.FareCents), MunicipalBudget.Money(d.CostCents)));
                        // Its way over the town (#425).
                        HeliRoute r = l.Route;
                        if (r != null && r.Ok && r.ViaCorridor) sb.Append(Translations.T(" · round the dense town by a corridor"));
                        else if (r != null && r.Ok && r.High) sb.Append(Translations.T(" · over the dense town at {0} m", (int)r.CruiseM));
                        else if (r != null && !r.Ok) sb.Append(Translations.T(" · no corridor round the dense town"));
                        sb.Append('\n');
                    }

                    return sb.ToString().TrimEnd();
                }
            }
        }
    }
}
