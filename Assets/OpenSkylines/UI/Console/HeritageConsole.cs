using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>heritage</c> console command: listed buildings, and listing or delisting one (issue #277; see docs/COMMANDS.md).</summary>
    public static class HeritageConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "heritage",
            Usage = "[<x> <z>] | list|delist [<x> <z>]",
            Help = "Shows whether the building where the camera looks (or at a map point) is protected heritage, and how many are listed; list or delist proposes listing it or lifting its listing (free in the scenario editor).",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string Run(string[] args)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return Translations.T("No game is running.");
            }

            EntityManager em = world.EntityManager;
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            bool change = verb == "list" || verb == "delist";
            int first = change ? 1 : 0;
            float2 at;
            if (args.Length >= first + 2)
            {
                if (!float.TryParse(args[first], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[first + 1], NumberStyles.Float, Inv, out float z))
                {
                    return Translations.T("Use: heritage [x z], heritage list [x z] or heritage delist [x z].");
                }

                at = new float2(x, z);
            }
            else if (args.Length > first)
            {
                return Translations.T("Use: heritage [x z], heritage list [x z] or heritage delist [x z].");
            }
            else
            {
                at = ViewCentre();
            }

            if (change)
            {
                CommandQueue.Enqueue(new SetHeritageListingCommand(at, verb == "list"));
                if (GameSession.IsScenarioEditor)
                {
                    return verb == "list"
                        ? Translations.T("Listing the building at {0}, {1}.", at.x.ToString("0", Inv), at.y.ToString("0", Inv))
                        : Translations.T("Lifting the listing of the building at {0}, {1}.", at.x.ToString("0", Inv), at.y.ToString("0", Inv));
                }

                return verb == "list"
                    ? Translations.T("Proposing to list the building at {0}, {1}: the urban plan changes through politics.", at.x.ToString("0", Inv), at.y.ToString("0", Inv))
                    : Translations.T("Proposing to lift the listing of the building at {0}, {1}: decided like a heritage demolition.", at.x.ToString("0", Inv), at.y.ToString("0", Inv));
            }

            string count = Translations.N(HeritageProtection.ListedCount(em), "{0} listed building.", "{0} listed buildings.");
            Entity e = HeritageProtection.BuildingAt(em, at);
            if (e == Entity.Null)
            {
                return Translations.T("{0} No building at {1}, {2}.", count, at.x.ToString("0", Inv), at.y.ToString("0", Inv));
            }

            bool listed = HeritageProtection.IsListed(em, e);
            bool area = HeritageProtection.InHeritageArea(em, e);
            if (!listed && !area)
            {
                return Translations.T("{0} The building at {1}, {2} is not protected.", count, at.x.ToString("0", Inv), at.y.ToString("0", Inv));
            }

            string why = listed && area
                ? Translations.T("listed, and in a protected heritage area")
                : listed ? Translations.T("listed") : Translations.T("in a protected heritage area");
            return Translations.T("{0} The building at {1}, {2} is protected heritage ({3}).", count, at.x.ToString("0", Inv), at.y.ToString("0", Inv), why)
                   + "\n" + Translations.T(HeritageListing.DemolitionRefusal(listed));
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
