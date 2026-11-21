using System.Globalization;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>The <c>traffic</c> console command: demo network, detail area, statistics.</summary>
    static class TrafficConsoleCommands
    {
        const float ViewHalfSize = 400f;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "traffic",
                Usage = "trips [count]|demo [size] [trips]|detail all|none|view|stats|clear",
                Help = "Traffic: random trips on your roads, a demo street grid, where traffic moves every tick, statistics.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "stats";
            switch (verb)
            {
                case "demo":
                {
                    int size = args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : 4;
                    int trips = args.Length > 2 && int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ? t : 400;
                    TrafficRules rules = Rules.Current?.Traffic;
                    PriorityRule priority = rules == null ? PriorityRule.YieldToRight : rules.JunctionPriority switch
                    {
                        JunctionPriority.Left => PriorityRule.YieldToLeft,
                        JunctionPriority.FirstToArrive => PriorityRule.FirstCome,
                        _ => PriorityRule.YieldToRight,
                    };
                    CommandQueue.Enqueue(new StartTrafficDemoCommand(ViewCentre(), size, trips, priority, rules?.PedestrianPriorityAtCrossings ?? true));
                    return Translations.T("Building a {0} by {0} street grid with {1} trips where the camera looks.", size, trips);
                }

                case "detail":
                {
                    string where = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;
                    switch (where)
                    {
                        case "all":
                            CommandQueue.Enqueue(new SetTrafficDetailCommand(DetailMode.Everything));
                            return Translations.T("Traffic moves every tick everywhere.");
                        case "none":
                            CommandQueue.Enqueue(new SetTrafficDetailCommand(DetailMode.Nothing));
                            return Translations.T("Traffic moves by events everywhere.");
                        case "view":
                        {
                            float3 c = ViewCentre();
                            CommandQueue.Enqueue(new SetTrafficDetailCommand(DetailMode.Area,
                                new float4(c.x - ViewHalfSize, c.z - ViewHalfSize, c.x + ViewHalfSize, c.z + ViewHalfSize)));
                            return Translations.T("Traffic moves every tick within {0} m of where the camera looks, by events elsewhere.", ViewHalfSize);
                        }

                        default:
                            return Translations.T("Use: traffic detail all, traffic detail none or traffic detail view.");
                    }
                }

                case "trips":
                {
                    int trips = args.Length > 1 && int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 200;
                    if (TrafficSystem.Of(World.DefaultGameObjectInjectionWorld) == null)
                    {
                        return Translations.T("No roads with lanes yet. Build some roads, or try: traffic demo");
                    }

                    CommandQueue.Enqueue(new AddRandomTripsCommand(trips));
                    return Translations.T("Adding {0} trips between random points of the roads, leaving over the next five minutes.", trips);
                }

                case "clear":
                    CommandQueue.Enqueue(new ClearTrafficCommand());
                    return Translations.T("Traffic cleared: it starts over on your roads.");

                case "stats":
                {
                    TrafficSim sim = TrafficSystem.Of(World.DefaultGameObjectInjectionWorld);
                    if (sim == null)
                    {
                        return Translations.T("No traffic. Try: traffic demo");
                    }

                    TrafficStats st = sim.Stats;
                    int ticked = 0;
                    foreach (int id in sim.Active)
                    {
                        ticked += sim.Agents[id].Ticked ? 1 : 0;
                    }

                    double mean = st.Arrived > 0 ? st.TripSeconds / st.Arrived : 0;
                    return Translations.T(
                        "{0} moving ({1} every tick, {2} by events), {3} waiting to leave · {4} arrived, mean trip {5:0} s · {6} without a route · gridlocks {7}: {8} rerouted, {9} removed · {10} removed when stuck",
                        sim.ActiveCount, ticked, sim.ActiveCount - ticked, sim.PendingCount, st.Arrived, mean, st.NoRoute,
                        st.GridlocksFound, st.Reroutes, st.GridlockRemovals, st.StuckRemovals);
                }

                default:
                    return Translations.T("Use: traffic trips, traffic demo, traffic detail view, traffic stats or traffic clear.");
            }
        }

        /// <summary>Where the camera looks, on the ground (sea level as a stand-in for the terrain).</summary>
        static float3 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float3.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? (float3)ray.GetPoint(distance) : new float3(camera.transform.position.x, 0f, camera.transform.position.z);
        }
    }
}
