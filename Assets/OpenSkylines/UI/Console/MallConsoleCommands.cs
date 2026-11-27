using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>mall</c> console command: underground shopping malls (see docs/COMMANDS.md).</summary>
    static class MallConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "mall",
                Usage = "[arcade | centre [levels] [heading] | remove]",
                Help = "Lists the underground shopping malls, builds one under where the camera looks (its levels, and the heading of its main entrance in degrees), or fills in the one there.",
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
                case "arcade":
                case "centre":
                {
                    int levels = args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int l) ? l : 0;
                    float heading = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float h) ? h : 0f;
                    return Place("mall." + word, levels, math.radians(heading));
                }

                default:
                    return Translations.T("Use: mall, mall arcade [levels] [heading], mall centre [levels] [heading] or mall remove.");
            }
        }

        static string Place(string typeId, int levels, float yaw)
        {
            MallType type = UndergroundMalls.Type(typeId);
            if (type == null)
            {
                return Translations.T("There is no '{0}'.", typeId);
            }

            float3 at = ViewCentre();
            if (MapSession.HasMap)
            {
                at.y = MapSession.GroundHeight(at.x, at.z);
            }

            string check = UndergroundMallEditor.Check(Em, type, at, yaw, levels, out long relocate);
            if (check != null)
            {
                return Translations.T(check);
            }

            CommandQueue.Enqueue(new PlaceUndergroundMallCommand(type.Id, at, yaw, levels));
            return Translations.T("Building {0} under where the camera looks, {1} shops, for {2}.", Translations.T(type.Name), type.Units(levels),
                MunicipalBudget.Money(UndergroundMallEditor.CostCents(type, at, levels) + relocate));
        }

        static string Remove()
        {
            float3 at = ViewCentre();
            if (UndergroundMallEditor.Find(Em, at, 20f) == Entity.Null)
            {
                return Translations.T("No underground mall where the camera looks.");
            }

            CommandQueue.Enqueue(new RemoveUndergroundMallCommand(at, 20f));
            return Translations.T("Filling in the underground mall where the camera looks.");
        }

        static string List()
        {
            var sb = new StringBuilder();
            foreach ((Entity e, UndergroundMall m) in UndergroundMallEditor.Malls(Em))
            {
                MallType type = UndergroundMalls.Type(m.Type.ToString());
                if (type == null)
                {
                    continue;
                }

                (int units, int let) = UndergroundMallEditor.Occupancy(Em, e);
                sb.Append(Translations.T("{0} at {1:0}, {2:0}: {3} levels, {4} of {5} shops let", Translations.T(type.Name), m.Position.x, m.Position.z, m.Levels, let, units));
                sb.Append(UndergroundMallEditor.IsLinked(Em, type, m)
                    ? Translations.T(", linked to a station.")
                    : Translations.T(", reached from the street only."));
                sb.Append('\n');
            }

            return sb.Length == 0 ? Translations.T("No underground malls yet.") : sb.ToString().TrimEnd();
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
