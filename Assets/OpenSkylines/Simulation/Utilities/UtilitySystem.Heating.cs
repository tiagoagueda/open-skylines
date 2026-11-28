using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// District heating in the utility solve (issue #251, <see cref="DistrictHeating"/>):
    /// the pipes' losses join the heating network as consumers, the heating
    /// network is solved before the gas network, the gas boiler plants then
    /// burn what their heat took from the gas network, and a boiler the gas
    /// did not reach is taken out and the heating solved again without it.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>
        /// Solves the heating network and the gas network in that order, with
        /// the boilers' gas between them; then, if a boiler's gas was cut, the
        /// heating again without it. The other flow networks are left to the caller.
        /// </summary>
        static void SolveHeatAndGas(List<FacilityRef> facilities, Dictionary<Entity, (UtilityKind kind, int source)> flowSource,
            Builder heating, Builder gas, int rotation, int outdoorDeci, Dictionary<UtilityKind, PowerResult> flowResult)
        {
            // Every pipe is in by now: their losses, by the weather now.
            List<int> losses = DistrictHeating.AddPipeLosses(heating.Graph, outdoorDeci);
            PowerResult heat = PowerSolver.Solve(heating.Graph, rotation);

            // Boilers on the gas network for what their heat takes (at least a token, so an idle one still learns whether gas reaches it).
            var boilerGas = new List<(int source, int consumer)>();
            foreach (FacilityRef f in facilities)
            {
                if (!DistrictHeating.BurnsNetworkGas(f.Type) || !flowSource.TryGetValue(f.Entity, out (UtilityKind kind, int source) fs) || fs.kind != UtilityKind.Heating)
                {
                    continue;
                }

                int node = gas.Attach(f.Data.Position, f.Type.Size * 0.5f + DistrictHeating.GasReach, e => !e.Enclosed);
                int consumer = node < 0 ? -1 : gas.Graph.AddConsumer(node, math.max(1L, DistrictHeating.BoilerGasWatts(f.Type, heat.SourceOutput[fs.source])),
                    DistrictHeating.BoilerGasPriority, tag: f.Entity.Index);
                boilerGas.Add((fs.source, consumer));
            }

            PowerResult gasResult = PowerSolver.Solve(gas.Graph, rotation);

            // No gas, no heat: those boilers give nothing, and the others (waste heat, biomass, boilers with gas) carry the network.
            bool cut = false;
            foreach ((int source, int consumer) in boilerGas)
            {
                if (consumer < 0 || gasResult.Consumer[consumer] != PowerService.On)
                {
                    cut |= DistrictHeating.CutSource(heating.Graph, source);
                }
            }

            if (cut)
            {
                heat = PowerSolver.Solve(heating.Graph, rotation);
            }

            flowResult[UtilityKind.Heating] = heat;
            flowResult[UtilityKind.Gas] = gasResult;
            UtilityStatus.HeatLoss = DistrictHeating.ServedLosses(heating.Graph, heat, losses);
        }
    }
}
