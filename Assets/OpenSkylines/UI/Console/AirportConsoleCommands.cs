using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>airport</c> console command: airports (see docs/COMMANDS.md and docs/AVIATION.md).</summary>
    static class AirportConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "airport",
                Usage = "[regional | international [heading] [length] [left | right] | remove]",
                Help = "Lists the airports, builds one with its runway's middle where the camera looks (a heading in degrees, a length in metres, the terminal to the left or right of the heading), or closes the one there.",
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
                    float3 at = ViewCentre();
                    if (AirportEditor.Book(Em).FindAt(at.x, at.z) == null)
                    {
                        return Translations.T("No airport where the camera looks.");
                    }

                    CommandQueue.Enqueue(new RemoveAirportCommand(at.xz));
                    return Translations.T("Closing the airport where the camera looks.");
                }

                case "regional":
                case "international":
                {
                    AirportType type = Airports.Type("airport." + word);
                    float heading = 0f, length = 0f;
                    int side = 1;
                    if (args.Length > 1 && !float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out heading))
                    {
                        return Translations.T("'{0}' is not a number.", args[1]);
                    }

                    if (args.Length > 2 && !float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out length))
                    {
                        return Translations.T("'{0}' is not a number.", args[2]);
                    }

                    if (args.Length > 3)
                    {
                        side = args[3].ToLowerInvariant() == "left" ? -1 : 1;
                    }

                    return Place(type, ViewCentre().xz, heading, length, side);
                }

                default:
                    return Translations.T("Use: airport, airport regional|international [heading] [length] [left|right], or airport remove.");
            }
        }

        static string Place(AirportType type, float2 at, float heading, float length, int side)
        {
            string check = AirportEditor.Check(Em, type, at, heading, length, side, Core.GameSession.IsScenarioEditor, out AirportLayout layout);
            if (check != null)
            {
                return Translations.T(check);
            }

            CommandQueue.Enqueue(new PlaceAirportCommand(type.Id, at, heading, length, side));
            AirportCapacity c = Airports.Capacity(type, (int)layout.Runway.LengthM, layout.Runway.Elevation);
            return Translations.T("Building a {0}: runway {1}, {2:0} m, {3} stands, about {4} passengers a year, for {5}.",
                Translations.T(type.Name), layout.Runway.Name, layout.Runway.LengthM, type.Stands, c.PassengersPerYear,
                MunicipalBudget.Money(Airports.BuildCostCents(type, (int)layout.Runway.LengthM)));
        }

        static string List()
        {
            var sb = new StringBuilder();
            foreach (Airport a in AirportEditor.Book(Em).All)
            {
                AirportType type = a.Type;
                if (type == null)
                {
                    continue;
                }

                AirportCapacity c = a.Capacity;
                sb.Append(Translations.T("{0} {1}: runway {2}, {3:0} m at {4:0}, {5:0}; {6} stands; {7} passengers an hour, {8} a year (limited by the {9}).",
                    Translations.T(type.Name), a.Number, a.Runway.Name, a.Runway.LengthM, a.Runway.CentreX, a.Runway.CentreZ, type.Stands,
                    c.PassengersPerHour, c.PassengersPerYear, LimitName(c.Limit)));
                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No airports yet.") : sb.ToString().TrimEnd();
        }

        static string LimitName(AirportLimit limit) => limit switch
        {
            AirportLimit.Runway => Translations.T("runway"),
            AirportLimit.Stands => Translations.T("stands"),
            _ => Translations.T("terminal"),
        };

        static float3 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float3.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (MapSession.HasMap && MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return new float3(hit.x, 0f, hit.z);
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? (float3)ray.GetPoint(distance) : new float3(camera.transform.position.x, 0f, camera.transform.position.z);
        }
    }
}
