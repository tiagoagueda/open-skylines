using System;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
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
                Name = "unconnected",
                Help = "Counts the buildings that electricity, water or sewers the city has never reached (an outage later does not count), from the last check of the networks.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No utility networks yet." : UtilityHud.UnconnectedSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "gas",
                Help = "Shows gas burned and available, and buildings whose gas is cut, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No gas network yet." : UtilityHud.GasSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "heating",
                Help = "Shows district heat delivered, buildings it heats and buildings left cold, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No district heating yet." : UtilityHud.HeatSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "telecom",
                Help = "Shows telecommunications as a whole: what people expect of their internet this year, who falls short, who is on fibre, a telephone line or a mobile cell, the telephone exchanges' pairs, and television.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No telecommunications yet." : UtilityHud.TelecomSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "fibre",
                Help = "Shows premises on fibre, what the exchanges serve and buildings without a line, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No fibre network yet." : UtilityHud.FibreSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "storm",
                Help = "Shows the rain now, what runs off into the drains, and flooded streets and buildings, from the last check of the network.",
                Run = _ => UtilityStatus.SolvedAtMs == 0 ? "No storm drains yet." : UtilityHud.StormSummary(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "flood",
                Help = "Lists the streets with water standing on them, deepest first, and who can still use each; how many trips went round flooded streets or gave up; and what floods have damaged and who paid the repairs.",
                Run = _ => Flood(),
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "sanitation",
                Usage = "[<x> <z>]",
                Help = "Shows how sewage backing up, cesspits, untreated spills, floods and dirty wells have been treating the town lately, and what that costs homes in happiness, health and land value; with a point, the levels there.",
                Run = Sanitation,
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
                Usage = "operator [<layer> direct|concession] | costs | demo",
                Help = "Lists who owns and runs each utility layer, hands a municipal layer to a concessionaire or back, shows what the networks cost the city a month (upkeep, staff, energy, fuel, and electricity, water and gas bought through outside connections), or builds a small demo town with power, water, sewers and storm drains.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (args.Length == 0)
            {
                return "Usage: utility operator [<layer> direct|concession] | costs | demo";
            }

            switch (args[0].ToLowerInvariant())
            {
                case "operator":
                    return args.Length < 3 ? Operators() : SetOperator(args[1], args[2]);
                case "costs":
                    return UtilityHud.CostsSummary();
                case "demo":
                    return Demo();
                default:
                    return $"Unknown: {args[0]}. Try 'utility operator' or 'utility demo'.";
            }
        }

        static string Flood()
        {
            var streets = StreetWater.DepthsUm
                .Select(kv => (segment: kv.Key, mm: (int)(kv.Value / 1000)))
                .Where(x => x.mm >= StreetFlooding.DampMm)
                .OrderByDescending(x => x.mm).ThenBy(x => x.segment.Index)
                .ToList();
            var text = new StringBuilder();
            text.Append(streets.Count == 0
                ? Translations.T("No streets under water.")
                : Translations.T("{0} streets under water, {1} closed to cars:", streets.Count, UtilityStatus.ClosedSegments));
            foreach ((Entity segment, int mm) in streets.Take(12))
            {
                string who = !StreetFlooding.Passable(Wader.Bus, mm) ? Translations.T("closed to everyone")
                    : !StreetFlooding.Passable(Wader.Car, mm) ? Translations.T("buses only")
                    : !StreetFlooding.Passable(Wader.Walk, mm) ? Translations.T("buses and cars, slowly")
                    : !StreetFlooding.Passable(Wader.Bike, mm) ? Translations.T("no bicycles, everyone else slowly")
                    : Translations.T("everyone, slowly");
                text.Append('\n').Append(Translations.T("  road {0}: {1}, {2}", segment.Index, UtilityHud.WaterDepth(mm), who));
            }

            if (streets.Count > 12)
            {
                text.Append('\n').Append(Translations.T("  and {0} more", streets.Count - 12));
            }

            Simulation.Traffic.TrafficSim sim = Simulation.Traffic.TrafficSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (sim != null)
            {
                text.Append('\n').Append(Translations.T("Traffic: {0} trips went round flooded streets, {1} gave up.", sim.Stats.FloodReroutes, sim.Stats.FloodRemovals));
            }

            // Flood damage (issue #241): the flood under way or the last one, and every flood so far.
            FloodLosses flood = FloodDamageSession.Event, total = FloodDamageSession.Total;
            if (total.TotalCents > 0)
            {
                text.Append('\n').Append(FloodDamageSession.Active
                    ? Translations.T("This flood so far: {0} buildings, {1} streets and {2} cars damaged, {3}", flood.Buildings, flood.Streets, flood.Vehicles, LossesText(flood))
                    : Translations.T("The last flood: {0} buildings, {1} streets and {2} cars damaged, {3}", flood.Buildings, flood.Streets, flood.Vehicles, LossesText(flood)));
                text.Append('\n').Append(Translations.T("Every flood since the game began: {0}", LossesText(total)));
                text.Append('\n').Append(Translations.T("Being repaired: {0} buildings and {1} streets.", FloodDamageSession.Buildings.Count, FloodDamageSession.Roads.Count));
            }

            return text.ToString();
        }

        /// <summary>What floods cost and who paid it, for the <c>flood</c> command.</summary>
        static string LossesText(in FloodLosses l) =>
            Translations.T("{0} in all: the city {1}, households {2}, firms {3}, owners not in the game {4}",
                Core.Economy.MunicipalBudget.Money(l.TotalCents), Core.Economy.MunicipalBudget.Money(l.CityCents),
                Core.Economy.MunicipalBudget.Money(l.HouseholdCents), Core.Economy.MunicipalBudget.Money(l.FirmCents),
                Core.Economy.MunicipalBudget.Money(l.UnpaidCents));

        static string Sanitation(string[] args)
        {
            SanitationField field = SanitationSession.Field;
            string[] names =
            {
                Translations.T("sewage backing up"), Translations.T("cesspits"), Translations.T("untreated spills"),
                Translations.T("floods"), Translations.T("dirty wells"), Translations.T("power cuts"), Translations.T("water cuts"),
                Translations.T("cold homes"), Translations.T("slow or no internet"), Translations.T("no television"),
            };

            if (args.Length >= 2)
            {
                if (!float.TryParse(args[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                    || !float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float z))
                {
                    return "Usage: sanitation [<x> <z>] (metres)";
                }

                var at = new StringBuilder();
                for (int n = 0; n < SanitationField.NuisanceCount; n++)
                {
                    at.Append(n == 0 ? "" : ", ").Append(names[n]).Append(' ').Append(field.Level(x, z, (Nuisance)n) / 10).Append('%');
                }

                HomeHazards h = field.HazardsAt(x, z);
                return Translations.T("Here: {0}. Homes lose {1} points of quality of life and {2} of health; land is worth {3}% of a clean, dry place.",
                    at, h.QualityPenalty, h.HealthPenalty, h.LandValuePermille / 10);
            }

            var cells = new int[SanitationField.NuisanceCount];
            int worstValue = 1000;
            foreach (var kv in field.Cells)
            {
                for (int n = 0; n < SanitationField.NuisanceCount; n++)
                {
                    if (kv.Value[n] >= 100) cells[n]++;
                }

                worstValue = Math.Min(worstValue, SanitationField.HazardsOf(kv.Value).LandValuePermille);
            }

            var text = new StringBuilder(Translations.T("Areas of {0} m hit lately:", SanitationField.CellSizeM));
            for (int n = 0; n < SanitationField.NuisanceCount; n++)
            {
                text.Append(n == 0 ? " " : ", ").Append(names[n]).Append(' ').Append(cells[n]);
            }

            text.Append(". ").Append(Translations.T("Lowest land value {0}% of clean and dry.", worstValue / 10));
            return text.ToString();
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
            // Only the stored tiles can be lowered or polluted; the rest of the map is at its natural table.
            foreach (int i in field.ChangedCells)
            {
                long change = field.ChangeMm(i);
                long pollution = field.PollutionPpb(i);
                lowest = Math.Min(lowest, change);
                worst = Math.Max(worst, pollution);
                if (change < -1_000) lowered++;
                if (pollution > GroundwaterField.PollutionLimitPpb) polluted++;
            }

            int cells = field.Cells;
            return $"Groundwater over {cells} cells of {field.CellSizeM} m ({field.ActiveTiles} tiles of {GroundwaterField.TileCells}x{GroundwaterField.TileCells} changed by play): {lowered} lowered more than 1 m (deepest {-lowest / 1000.0:0.0} m), "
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
                    sb.Append(", run ").Append(op == UtilityOperator.Concession ? "by a concessionaire" : "directly");
                    if (op == UtilityOperator.Concession && world != null && world.IsCreated &&
                        ConcessionContracts.TryGet(world.EntityManager, layer, out ConcessionContract c))
                    {
                        // Contract terms and how it has gone (issue #243).
                        long now = ConcessionContracts.Now(world.EntityManager) ?? 0;
                        sb.Append($" until {1970 + c.EndsMonth / 12}-{c.EndsMonth % 12 + 1:00} ({c.TermYears}-year term, renewed {c.Renewals}x, {(c.Renew ? "renews" : "returns to the city")}); ")
                            .Append($"rent {c.RentBp / 100.0:0.#} % of billing, service standard {c.ServiceTargetBp / 100.0:0.#} % (last {c.LastServedBp / 100.0:0.#} %), ")
                            .Append($"penalty {c.PenaltyBp / 100.0:0.#} %, {c.BreachMonths} months below{(c.InDefault ? ", IN DEFAULT" : string.Empty)}; ")
                            .Append($"paid {Core.Economy.MunicipalBudget.Money(c.RentPaidCents)} rent, {Core.Economy.MunicipalBudget.Money(c.PenaltiesPaidCents)} penalties; ")
                            .Append($"buy-out now {Core.Economy.MunicipalBudget.Money(UtilityConcessions.Compensation(c, now))}");
                    }
                    else if (op == UtilityOperator.Concession)
                    {
                        sb.Append($" (rent {rules.ConcessionRentFor(layer) / 100.0:0.#} %)");
                    }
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

        /// <summary>Whether the free demo town may be built: in the scenario editor, or under the unlimited-money cheat.</summary>
        public static bool DemoAllowed(bool scenarioEditor, bool unlimitedMoney) => scenarioEditor || unlimitedMoney;

        /// <summary>
        /// A 3 by 3 block grid at the map centre with power cables and water
        /// mains under its roads, a 15 kV feeder from a grid connection to a
        /// transformer, a bulk water connection, and homes and shops.
        /// </summary>
        static string Demo()
        {
            // Everything here is built free: in a normal game only with the unlimited-money cheat (issue #543).
            if (!DemoAllowed(OpenSkylines.Core.GameSession.IsScenarioEditor, OpenSkylines.Core.Setup.GameSetup.Current.Has(OpenSkylines.Core.Setup.Cheats.UnlimitedMoney)))
            {
                return "The demo town is built free, so it is only for the scenario editor or a game with the unlimited money cheat.";
            }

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
