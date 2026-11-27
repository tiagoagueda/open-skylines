using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>funicular</c> console command: funiculars (see docs/COMMANDS.md and docs/TRANSIT.md, "Funiculars").</summary>
    static class FunicularConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "funicular",
                Usage = "[street | hill <heading> <length> | street | hill <x1> <z1> <x2> <z2> | remove]",
                Help = "Lists the funiculars, builds one from where the camera looks (a heading in degrees and a length in metres across the map, or two points), or takes up the one there.",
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
                    return Remove();
                case "street":
                case "hill":
                {
                    float[] n = new float[args.Length - 1];
                    for (int i = 1; i < args.Length; i++)
                    {
                        if (!float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i - 1]))
                        {
                            return Translations.T("'{0}' is not a number.", args[i]);
                        }
                    }

                    float3 from, to;
                    if (n.Length == 4)
                    {
                        from = new float3(n[0], 0f, n[1]);
                        to = new float3(n[2], 0f, n[3]);
                    }
                    else if (n.Length == 2)
                    {
                        from = ViewCentre();
                        float yaw = math.radians(n[0]);
                        to = from + new float3(math.sin(yaw), 0f, math.cos(yaw)) * n[1];
                    }
                    else
                    {
                        return Translations.T("Use: funicular street|hill <heading> <length>, or funicular street|hill <x1> <z1> <x2> <z2>.");
                    }

                    return Place("funicular." + word, from, to);
                }

                default:
                    return Translations.T("Use: funicular, funicular street|hill <heading> <length>, funicular street|hill <x1> <z1> <x2> <z2> or funicular remove.");
            }
        }

        static string Place(string typeId, float3 from, float3 to)
        {
            FunicularType type = Funiculars.Type(typeId);
            if (type == null)
            {
                return Translations.T("There is no '{0}'.", typeId);
            }

            string check = FunicularLines.Check(Em, type, from, to, Core.GameSession.IsScenarioEditor, out FunicularProfile p, out float3 _, out float3 _);
            if (check != null)
            {
                return Translations.T(check);
            }

            CommandQueue.Enqueue(new PlaceFunicularCommand(type.Id, from, to));
            return Translations.T("Building a {0}: {1:0} m of track climbing {2:0} m ({3:0.#} %, steepest {4:0.#} %), {5} riders an hour, for {6}.",
                Translations.T(type.Name), p.LengthM, p.RiseM, p.AverageGradientPct, p.SteepestGradientPct,
                Funiculars.CapacityPerHour(type, p.LengthM), MunicipalBudget.Money(Funiculars.BuildCostCents(type, p)));
        }

        static string Remove()
        {
            float3 at = ViewCentre();
            if (FunicularLines.Find(Em, at, 30f) == Entity.Null)
            {
                return Translations.T("No funicular where the camera looks.");
            }

            CommandQueue.Enqueue(new RemoveFunicularCommand(at, 30f));
            return Translations.T("Taking up the funicular where the camera looks.");
        }

        static string List()
        {
            var sb = new StringBuilder();
            foreach ((Entity _, Funicular f) in FunicularLines.All(Em))
            {
                FunicularType type = f.TypeInfo;
                if (type == null)
                {
                    continue;
                }

                sb.Append(Translations.T("{0} {1} from {2:0}, {3:0} up to {4:0}, {5:0}: {6:0} m climbing {7:0} m; yesterday {8} riders, fares {9}, costs {10}; today so far {11} riders.",
                    Translations.T(type.Name), f.Number, f.Bottom.x, f.Bottom.z, f.Top.x, f.Top.z, f.LengthM, f.RiseM,
                    f.RidersYesterday, MunicipalBudget.Money(f.FaresYesterday), MunicipalBudget.Money(f.CostYesterday), f.RidersToday));
                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No funiculars yet.") : sb.ToString().TrimEnd();
        }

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
