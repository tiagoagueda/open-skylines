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
    /// <summary>Console commands of the electricity, water, sewage and storm drain networks and the groundwater (see docs/COMMANDS.md).</summary>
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
                Name = "sewage",
                Help = "Shows sewage collected, treated and spilled, and buildings whose sewage backs up or has nowhere to go, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No sewers yet." : UtilityHud.SewageSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "storm",
                Help = "Shows the rain now, what runs off into the drains, and flooded streets and buildings, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No storm drains yet." : UtilityHud.StormSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "groundwater",
                Usage = "[<x> <z>]",
                Help = "Shows the wells and how far pumping has lowered and sewage has polluted the groundwater; with a point, the water table and pollution there.",
                Run = Groundwater,
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "utility",
                Usage = "operator [<layer> direct|concession] | demo",
                Help = "Lists who owns and runs each utility layer, hands a municipal layer to a concessionaire or back, or builds a small demo town with power, water, sewers and storm drains.",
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

        static string Groundwater(string[] args)
        {
            GroundwaterField field = GroundwaterSession.Field;
            if (args.Length >= 2)
            {
                if (!float.TryParse(args[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                {
                    return "Usage: groundwater [<x> <z>] (metres)";
                }

                int cell = field.CellOf(x, z);
                return $"Water table {field.TableMm(cell) / 1000.0:0.0} m above the sea, {field.DepthMm(cell) / 1000.0:0.0} m down "
                    + $"({(field.ChangeMm(cell) >= 0 ? "+" : "")}{field.ChangeMm(cell) / 1000.0:0.00} m against natural); "
                    + $"wastewater {field.PollutionPpb(cell) / 10_000_000.0:0.###} % (wells need extra treatment above {GroundwaterField.PollutionLimitPpb / 10_000_000.0:0.#} %, close at {GroundwaterField.PollutionClosePpb / 10_000_000.0:0.#} %).";
            }

            long lowest = 0, worst = 0;
            int lowered = 0, polluted = 0;
            for (int i = 0; i < field.Cells; i++)
            {
                lowest = Math.Min(lowest, field.ChangeMm(i));
                worst = Math.Max(worst, field.PollutionPpb(i));
                if (field.ChangeMm(i) < -1_000) lowered++;
                if (field.PollutionPpb(i) > GroundwaterField.PollutionLimitPpb) polluted++;
            }

            int cells = field.Cells;
            return $"Groundwater over {cells} cells of {GroundwaterField.CellSizeM} m: {lowered} lowered more than 1 m (deepest {-lowest / 1000.0:0.0} m), "
                + $"{polluted} polluted past what wells treat (worst {worst / 10_000_000.0:0.###} % wastewater). "
                + $"Wells: {UtilityStatus.WellsLow} low, {UtilityStatus.WellsPolluted} polluted, {UtilityStatus.WellsClosed} closed, {UtilityStatus.WellsDry} dry. "
                + $"Sewage soaking in: {UtilityHud.LitresPerSecond(UtilityStatus.SewageLeaking)}.";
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
                        CommandQueue.Enqueue(new LayRoadUtilityCommand(p, UtilityKind.Sewage, 300));
                        CommandQueue.Enqueue(new LayRoadUtilityCommand(p, UtilityKind.Storm, 400));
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

            // Sewage leaves by the south-east corner for the regional interceptor; rain for a retention basin.
            float3 interceptor = new float3(half + 60f, 0f, -half - 60f);
            CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("sewage.connection", interceptor, 0f, editor: true));
            CommandQueue.Enqueue(new BuildUtilityLineCommand("sewage.pipe_600", new float3(half, 0f, -half), interceptor, editor: true));
            float3 basin = new float3(half + 120f, 0f, half + 120f);
            CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("storm.basin", basin, 0f, editor: true));
            CommandQueue.Enqueue(new BuildUtilityLineCommand("storm.pipe_800", new float3(half, 0f, half), basin, editor: true));

            for (int x = 0; x < blocks; x++)
            {
                for (int z = 0; z < blocks; z++)
                {
                    float3 centre = new float3(-half + (x + 0.5f) * block, 0f, -half + (z + 0.5f) * block);
                    string type = x == 1 && z == 1 ? "demand.shops" : "demand.homes";
                    CommandQueue.Enqueue(new PlaceUtilityFacilityCommand(type, centre, 0f, editor: true));
                }
            }

            return "Building a demo town at the map centre: roads with cables, mains, sewers and storm drains, a 15 kV feeder, a transformer, a bulk water connection, "
                + "a connection to the regional sewage interceptor, a retention basin, 8 blocks of homes and one of shops. Open the Electricity, Water, Sewage or Storm drains map mode to see it.";
        }
    }
}
