using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Battery and pumped-storage plants in the utility solve (issue #248,
    /// <see cref="PowerStorage"/>): each one gives back at its place in the
    /// merit order as far as its charge and rating allow, and charges from the
    /// cheap sources' surplus once every consumer is served; what it gave and
    /// took moves its state of charge (<see cref="PowerStorageState"/>, saved).
    /// </summary>
    public partial class UtilitySystem
    {
        static PowerStorageState StorageStateOf(EntityManager em, in FacilityRef f)
        {
            PowerStorageState state = em.HasComponent<PowerStorageState>(f.Entity) ? em.GetComponentData<PowerStorageState>(f.Entity) : default;
            // Pumped storage at a dam (issue #396): the energy is the water above it.
            state.StoredWh = PowerStorage.StoredWhAt(f.Data.Position.x, f.Data.Position.z, f.Type, state.StoredWh);
            return state;
        }

        static long StorageEnergyWh(in FacilityRef f) => PowerStorage.EnergyRatingWh(f.Data.Position.x, f.Data.Position.z, f.Type);

        /// <summary>Makes a storage plant's power source what it can give and take at this solve, at its place in the merit order.</summary>
        static void SetUpStorage(EntityManager em, in FacilityRef f, UtilityGraph graph, int source, long elapsedMs)
        {
            PowerStorageState state = StorageStateOf(em, f);
            long energy = StorageEnergyWh(f);
            long stored = System.Math.Min(state.StoredWh, energy);
            graph.SetStorage(source,
                System.Math.Min(PowerStorage.DischargeAvailable(f.Type, stored, elapsedMs), PowerStorage.DischargeLimitW(f.Data.Position.x, f.Data.Position.z, f.Type)),
                PowerStorage.ChargeAvailable(f.Type, stored, energy, elapsedMs),
                PowerStorage.DischargeMeritCentsPerMwh(f.Type, RoadCostRules.Current),
                PowerStorage.ChargeBelowCentsPerMwh(f.Type, RoadCostRules.Current));
        }

        /// <summary>
        /// Moves each storage plant's charge by what it gave and took at this
        /// solve over <paramref name="elapsedMs"/> (<see cref="PowerStorageState"/>,
        /// saved). Run last in the solve: it may add the component.
        /// </summary>
        static void KeepStorageStates(EntityManager em, List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr, long elapsedMs)
        {
            foreach (FacilityRef f in facilities)
            {
                if (!PowerStorage.IsStorage(f.Type) || !em.Exists(f.Entity))
                {
                    continue;
                }

                PowerStorageState state = StorageStateOf(em, f);
                long energy = StorageEnergyWh(f);
                bool solved = powerSource.TryGetValue(f.Entity, out int ps);
                long output = solved ? pr.SourceOutput[ps] : 0;
                long charge = solved && pr.SourceCharge != null ? pr.SourceCharge[ps] : 0;
                var next = new PowerStorageState
                {
                    StoredWh = PowerStorage.Step(f.Type, System.Math.Min(state.StoredWh, energy), energy, charge, output, elapsedMs),
                    EnergyWh = energy,
                    OutputW = output,
                    ChargeW = charge,
                };

                if (em.HasComponent<PowerStorageState>(f.Entity)) em.SetComponentData(f.Entity, next);
                else em.AddComponentData(f.Entity, next);
            }
        }
    }
}
