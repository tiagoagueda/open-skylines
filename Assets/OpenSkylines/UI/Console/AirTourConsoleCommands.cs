using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>The <c>airtour</c> console command: balloon fields and airship masts (see docs/COMMANDS.md and docs/TRANSIT.md, "Balloons and airships").</summary>
    static class AirTourConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "airtour",
                Usage = "[balloon | airship | helicopter <x> <z> [<heading>] | remove <number>]",
                Help = "Lists the balloon fields and airship masts, builds one with its middle at the point given (its long side facing the heading, degrees from north), or takes one down.",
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
                    if (args.Length != 2 || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    {
                        return Translations.T("Use: airtour remove <number>.");
                    }

                    if (AirTourEditor.FindSite(Em, number) == Entity.Null)
                    {
                        return Translations.T("There is no launch site {0}.", number);
                    }

                    CommandQueue.Enqueue(new RemoveAirTourSiteCommand(number));
                    return Translations.T("Taking down launch site {0}.", number);
                case "balloon":
                case "airship":
                case "helicopter":
                {
                    if (args.Length < 3 || args.Length > 4
                        || !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        || !float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        return Translations.T("Use: airtour balloon|airship|helicopter <x> <z> [<heading>].");
                    }

                    float heading = 0f;
                    if (args.Length == 4 && !float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out heading))
                    {
                        return Translations.T("'{0}' is not a number.", args[3]);
                    }

                    AirTourType type = AirTourCatalog.Type(word == "balloon" ? AirTourCatalog.BalloonField : word == "helicopter" ? AirTourCatalog.HelicopterTours : AirTourCatalog.AirshipMast);
                    if (type == null)
                    {
                        return Translations.T("There is no launch site of that kind in the transport types.");
                    }

                    var at = new float3(x, 0f, z);
                    float radians = math.radians(heading);
                    string check = AirTourEditor.Check(Em, type, at, radians, GameSession.IsScenarioEditor);
                    if (check != null)
                    {
                        return Translations.T(check);
                    }

                    CommandQueue.Enqueue(new AddAirTourSiteCommand(type.Id, at, radians));
                    return Translations.T("Building a {0}: {1} passengers a day at most, {2} a ticket, for {3}.",
                        Translations.T(type.Name), type.CapacityPerDay, MunicipalBudget.Money(type.TicketCents), MunicipalBudget.Money(type.BuildCents));
                }

                default:
                    return Translations.T("Use: airtour, airtour balloon|airship <x> <z> [<heading>] or airtour remove <number>.");
            }
        }

        static string List()
        {
            var sb = new StringBuilder();
            using EntityQuery clockQuery = Em.CreateEntityQuery(typeof(SimClock));
            bool hasClock = clockQuery.TryGetSingleton(out SimClock clock);
            foreach ((Entity e, AirTourSite site) in AirTourEditor.Sites(Em))
            {
                AirTourType type = AirTourCatalog.Type(site.TypeId);
                if (type == null)
                {
                    continue;
                }

                int up = 0;
                if (hasClock)
                {
                    foreach (AirTourFlight f in AirTourEditor.Flights(Em, e))
                    {
                        if (f.Airborne(type, clock.CalendarMs)) up++;
                    }
                }

                string last = site.LastSlotMs == 0 ? Translations.T("no flights yet") : Translations.T(AirTourWeather.Describe((FlightVerdict)site.LastVerdict));
                sb.Append(Translations.T("Launch site {0}, {1} at {2:0}, {3:0}: {4} in the air; last round {5}. This month {6} flights, {7} passengers, {8} grounded rounds, {9} turned away, tickets {10} ({11} passengers last month).",
                    site.Number, Translations.T(type.Name), site.Position.x, site.Position.z, up, last, site.FlightsThisMonth, site.PassengersThisMonth,
                    site.GroundedThisMonth, site.TurnedAwayThisMonth, MunicipalBudget.Money(site.TicketsThisMonthCents), site.PassengersLastMonth));
                if (hasClock)
                {
                    long next = AirTourSchedule.Next(type, clock.CalendarMs + 1);
                    if (next != long.MaxValue)
                    {
                        long minute = (next - GameCalendar.DayNumber(next) * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute;
                        sb.Append(' ').Append(Translations.T("Next round at {0:00}:{1:00}.", minute / 60, minute % 60));
                    }
                }

                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No balloon fields or airship masts yet.") : sb.ToString().TrimEnd();
        }
    }
}
