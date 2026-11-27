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
    /// <summary>The <c>lift</c> console command: public street lifts (see docs/COMMANDS.md and docs/TRANSIT.md, "Street lifts").</summary>
    static class StreetLiftConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "lift",
                Usage = "[tower | panoramic [x z] x z | remove]",
                Help = "Lists the street lifts, builds one between two points (or from where the camera looks to a point; the lower end is the foot of the shaft, the upper where its footbridge lands), or takes down the one where the camera looks.",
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
                case "tower":
                case "panoramic":
                {
                    var numbers = new float[args.Length - 1];
                    for (int i = 1; i < args.Length; i++)
                    {
                        if (!float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i - 1]))
                        {
                            return Usage();
                        }
                    }

                    if (numbers.Length == 2)
                    {
                        return Place("lift." + word, ViewCentre(), new float3(numbers[0], 0f, numbers[1]));
                    }

                    if (numbers.Length == 4)
                    {
                        return Place("lift." + word, new float3(numbers[0], 0f, numbers[1]), new float3(numbers[2], 0f, numbers[3]));
                    }

                    return Usage();
                }

                default:
                    return Usage();
            }
        }

        static string Usage() => Translations.T("Use: lift, lift tower [x z] x z, lift panoramic [x z] x z or lift remove.");

        static string Place(string typeId, float3 a, float3 b)
        {
            StreetLiftType type = StreetLifts.Type(typeId);
            if (type == null)
            {
                return Translations.T("There is no '{0}'.", typeId);
            }

            string check = StreetLiftEditor.Check(Em, type, a, b);
            if (check != null)
            {
                return Translations.T(check);
            }

            (float3 bottom, float3 top) = StreetLiftEditor.Ends(a, b);
            float rise = top.y - bottom.y;
            float bridge = math.distance(bottom.xz, top.xz);
            CommandQueue.Enqueue(new PlaceStreetLiftCommand(type.Id, a, b));
            return Translations.T("Building {0}: {1:0} m up, {2:0} m of footbridge, about {3:0} s across, for {4}.", Translations.T(type.Name), rise, bridge,
                StreetLifts.CrossingSeconds(type, rise, bridge), MunicipalBudget.Money(StreetLiftEditor.CostCents(type, a, b)));
        }

        static string Remove()
        {
            float3 at = ViewCentre();
            if (StreetLiftEditor.Find(Em, at, 20f) == Entity.Null)
            {
                return Translations.T("No street lift where the camera looks.");
            }

            CommandQueue.Enqueue(new RemoveStreetLiftCommand(at, 20f));
            return Translations.T("Taking down the street lift where the camera looks.");
        }

        static string List()
        {
            var sb = new StringBuilder();
            foreach ((Entity _, StreetLift l) in StreetLiftEditor.Lifts(Em))
            {
                StreetLiftType type = StreetLifts.Type(l.Type.ToString());
                if (type == null)
                {
                    continue;
                }

                sb.Append(Translations.T("{0} from {1:0}, {2:0} up {3:0} m to {4:0}, {5:0}: a cabin every {6:0} s, {7} people an hour each way, {8:0} s across (stairs: {9:0} s)",
                    Translations.T(type.Name), l.Bottom.x, l.Bottom.z, l.Rise, l.Top.x, l.Top.z, StreetLifts.HeadwaySeconds(type, l.Rise),
                    StreetLifts.CapacityPerHour(type, l.Rise), StreetLifts.CrossingSeconds(type, l.Rise, l.Bridge), StreetLifts.StairsSeconds(l.Rise)));
                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No street lifts yet.") : sb.ToString().TrimEnd();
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
