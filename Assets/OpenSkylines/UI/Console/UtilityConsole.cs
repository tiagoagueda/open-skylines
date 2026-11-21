using System;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>Console commands of the electricity and water networks (see docs/COMMANDS.md).</summary>
    public static class UtilityConsole
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "power",
                Help = "Shows electricity use, supply and buildings without power, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No electricity network yet." : UtilityHud.PowerSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "water",
                Help = "Shows water use, supply and buildings with water problems, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No water network yet." : UtilityHud.WaterSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "utility",
                Usage = "operator [<layer> direct|concession] | demo",
                Help = "Lists who owns and runs each utility layer, hands a municipal layer to a concessionaire or back, or builds a small demo town with power and water.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (args.Length == 0)
            {
                return "Usage: utility operator [<layer> direct|concession] | demo";
            }

            switch (args[0].ToLowerInvariant())
            {
                case "operator":
                    return args.Length < 3 ? Operators() : SetOperator(args[1], args[2]);
                case "demo":
                    return Demo();
                default:
                    return $"Unknown: {args[0]}. Try 'utility operator' or 'utility demo'.";
            }
        }

        static string LayerName(UtilityLayer layer) =>
            string.Concat(layer.ToString().Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        static string Operators()
        {
            UtilityRules rules = UtilityRules.Current;
            World world = World.DefaultGameObjectInjectionWorld;
            var sb = new StringBuilder();
            foreach (UtilityLayer layer in Enum.GetValues(typeof(UtilityLayer)))
            {
                UtilityLayerRule r = rules.Layer(layer);
                sb.Append(LayerName(layer)).Append(": ").Append(r.Owner.ToString().ToLowerInvariant());
                if (r.Owner == UtilityOwner.Municipal)
                {
                    UtilityOperator op = world != null && world.IsCreated
                        ? UtilityEditor.OperatorOf(world.EntityManager, layer)
                        : r.DefaultOperator;
                    sb.Append(", run ").Append(op == UtilityOperator.Concession ? $"by a concessionaire (rent {r.ConcessionRentBp / 100.0:0.#} %)" : "directly");
                }
                else if (r.MunicipalMayBuild)
                {
                    sb.Append(", the municipality may also build its own");
                }

                sb.AppendLine();
            }

            return sb.ToString().TrimEnd();
        }

        static string SetOperator(string layerName, string operatorName)
        {
            UtilityLayer? layer = Enum.GetValues(typeof(UtilityLayer)).Cast<UtilityLayer>().Where(l => LayerName(l) == layerName.ToLowerInvariant()).Select(l => (UtilityLayer?)l).FirstOrDefault();
            if (layer == null)
            {
                return $"No layer '{layerName}'. Layers: {string.Join(", ", Enum.GetValues(typeof(UtilityLayer)).Cast<UtilityLayer>().Select(LayerName))}.";
            }

            if (!Enum.TryParse(operatorName, true, out UtilityOperator op) || operatorName.Any(char.IsDigit))
            {
                return "The operator is 'direct' or 'concession'.";
            }

            CommandQueue.Enqueue(new SetUtilityOperatorCommand(layer.Value, op));
            return $"{LayerName(layer.Value)}: {op.ToString().ToLowerInvariant()} from the next tick (refused if the rules do not allow it; see 'utility operator').";
        }

        /// <summary>
        /// A 3 by 3 block grid at the map centre with power cables and water
        /// mains under its roads, a 15 kV feeder from a grid connection to a
        /// transformer, a bulk water connection, and homes and shops.
        /// </summary>
        static string Demo()
        {
            const float block = 100f;
            const int blocks = 3;
            float half = blocks * block * 0.5f;
            CommandQueue.Enqueue(new BuildRoadGridCommand(float3.zero, blocks, block));

            for (int i = 0; i <= blocks; i++)
            {
                float line = -half + i * block;
                for (int j = 0; j < blocks; j++)
                {
                    float mid = -half + (j + 0.5f) * block;
                    foreach (float3 p in new[] { new float3(mid, 0f, line), new float3(line, 0f, mid) })
                    {
                        CommandQueue.Enqueue(new LayRoadUtilityCommand(p, UtilityKind.Power, 4));
                        CommandQueue.Enqueue(new LayRoadUtilityCommand(p, UtilityKind.Water, 150));
                    }
                }
            }

            float3 corner = new float3(-half, 0f, -half);
            float3 transformer = corner + new float3(-10f, 0f, -10f);
            CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("power.transformer", transformer, 0f, editor: true));
            float3 grid = new float3(-half - 150f, 0f, -half);
            CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("power.grid_mv", grid, 0f, editor: true));
            CommandQueue.Enqueue(new BuildUtilityLineCommand("power.mv_overhead", grid, transformer + new float3(-1.2f, 0f, 0f), editor: true));

            float3 bulk = new float3(-half - 150f, 0f, half);
            CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("water.bulk_connection", bulk, 0f, editor: true));
            CommandQueue.Enqueue(new BuildUtilityLineCommand("water.pipe_300", bulk, new float3(-half, 0f, half), editor: true));

            for (int x = 0; x < blocks; x++)
            {
                for (int z = 0; z < blocks; z++)
                {
                    float3 centre = new float3(-half + (x + 0.5f) * block, 0f, -half + (z + 0.5f) * block);
                    string type = x == 1 && z == 1 ? "demand.shops" : "demand.homes";
                    CommandQueue.Enqueue(new PlaceUtilityFacilityCommand(type, centre, 0f, editor: true));
                }
            }

            return "Building a demo town at the map centre: roads with cables and mains, a 15 kV feeder, a transformer, a bulk water connection, 8 blocks of homes and one of shops. Open the Electricity or Water map mode to see it.";
        }
    }
}
