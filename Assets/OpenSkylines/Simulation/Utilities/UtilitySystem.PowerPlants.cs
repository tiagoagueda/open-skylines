using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Dispatched power plants in the utility solve (issue #247, <see cref="PowerPlants"/>):
    /// each one's output this solve is capped by its ramp from the last
    /// (<see cref="PowerPlantState"/>), its fuel and, for large hydro, its
    /// reservoir; the power solver takes them in merit order; gas plants then
    /// burn their gas from the gas network, and what each gave is kept for
    /// the next solve.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>How far from the edge of a plant's site the gas pipeline may run to feed it, metres (a gas power plant needs the pipeline's pressure, issue #254).</summary>
        public const float PlantGasReach = 150f;

        /// <summary>The most a dispatched plant can give at this solve, watts.</summary>
        static long DispatchedCapacity(EntityManager em, in FacilityRef f, long elapsedMs, int riverPermille)
        {
            PowerPlantState state = em.HasComponent<PowerPlantState>(f.Entity) ? em.GetComponentData<PowerPlantState>(f.Entity) : default;
            int water = f.Type.Fuel == PlantFuel.Water ? PowerPlants.ReservoirWater(f.Data.Position.x, f.Data.Position.z, riverPermille) : 1000;
            return PowerPlants.Available(f.Type, state.OutputW, elapsedMs, water, state.FuelShort);
        }

        /// <summary>
        /// Gas plants as consumers on the gas network, burning what their output
        /// at this solve takes (at least a token, so an idle plant still learns
        /// whether gas reaches it). Returns each plant's consumer, -1 where no
        /// gas main runs within reach.
        /// </summary>
        static Dictionary<Entity, int> AddPlantGas(List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr, Builder gas)
        {
            var result = new Dictionary<Entity, int>();
            foreach (FacilityRef f in facilities)
            {
                if (!PowerPlants.IsDispatched(f.Type) || f.Type.Fuel != PlantFuel.Gas)
                {
                    continue;
                }

                long output = powerSource.TryGetValue(f.Entity, out int ps) ? pr.SourceOutput[ps] : 0;
                // Gas turbines need the pipeline's pressure (issue #254): a plant that only a main reaches gets no gas.
                FacilityType type = f.Type;
                int node = gas.Attach(f.Data.Position, f.Type.Size * 0.5f + PlantGasReach,
                    e => !e.Enclosed && GasPressure.MayTake(type, e.HighPressure ? GasPressureTier.Transmission : GasPressureTier.Distribution));
                result[f.Entity] = node < 0 ? -1 : gas.Graph.AddConsumer(node, math.max(1L, PowerPlants.FuelWatts(f.Type, output)), priority: -1, tag: f.Entity.Index);
            }

            return result;
        }

        /// <summary>
        /// Keeps what each dispatched plant gave at this solve and whether its
        /// gas came, for its ramp and fuel at the next (<see cref="PowerPlantState"/>,
        /// saved). Run last in the solve: it may add the component.
        /// </summary>
        static void KeepPlantStates(EntityManager em, List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr,
            Dictionary<Entity, int> plantGas, PowerResult gasResult)
        {
            foreach (FacilityRef f in facilities)
            {
                if (!PowerPlants.IsDispatched(f.Type) || !em.Exists(f.Entity))
                {
                    continue;
                }

                var state = new PowerPlantState
                {
                    OutputW = powerSource.TryGetValue(f.Entity, out int ps) ? pr.SourceOutput[ps] : 0,
                    FuelShort = plantGas.TryGetValue(f.Entity, out int gc) && (gc < 0 || gasResult == null || gasResult.Consumer[gc] != PowerService.On),
                };

                if (em.HasComponent<PowerPlantState>(f.Entity)) em.SetComponentData(f.Entity, state);
                else em.AddComponentData(f.Entity, state);
            }
        }
    }
}
