using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>expropriate</c> console command: expropriating a private building, and pulling it down (issue #324; see docs/COMMANDS.md).</summary>
    public static class ExpropriationConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "expropriate",
            Usage = "[demolish] [x z]",
            Help = "Proposes expropriating the private building where the camera looks (or at x z) for its compensation; with demolish, pulling it down afterwards. Politics decides as the ruleset says.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No game is running.");
            }

            int next = 0;
            bool demolish = args.Length > 0 && args[0].ToLowerInvariant() == "demolish";
            if (demolish) next = 1;

            float2 at;
            if (args.Length >= next + 2)
            {
                if (!float.TryParse(args[next], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(args[next + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    return Translations.T("Use: expropriate [demolish] [x z].");
                }

                at = new float2(x, z);
            }
            else if (args.Length > next)
            {
                return Translations.T("Use: expropriate [demolish] [x z].");
            }
            else
            {
                at = ViewCentre();
            }

            EntityManager em = world.EntityManager;
            Entity building = SocialHousingOps.BuildingAt(em, at);
            if (building == Entity.Null || !em.HasComponent<Building>(building))
            {
                return Translations.T("There is no building there.");
            }

            string refusal = Expropriation.Refusal(ExpropriationOps.OwnerOf(em, building));
            if (refusal != null)
            {
                return Translations.T(refusal);
            }

            Building b = em.GetComponentData<Building>(building);
            string money = MunicipalBudget.Money(Expropriation.CompensationCents(b.FloorArea, b.Plot.Area));
            CommandQueue.Enqueue(new ExpropriateBuildingCommand(at, demolish));
            return demolish
                ? Translations.T("Expropriating the building to pull it down, for {0}: politics decides (see the proposals).", money)
                : Translations.T("Expropriating the building, for {0}: politics decides (see the proposals).", money);
        }

        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float2.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (MapSession.HasMap && MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return hit.xz;
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? ((float3)ray.GetPoint(distance)).xz : new float2(camera.transform.position.x, camera.transform.position.z);
        }
    }
}
