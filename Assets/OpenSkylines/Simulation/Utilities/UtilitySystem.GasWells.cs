using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Gas wells in the utility solve (issue #256, <see cref="GasWells"/>):
    /// each one gives the gas network as much as the gas left in its reach
    /// allows (<see cref="GasWellState"/>, measured when it last took from
    /// the deposits), before the city gate's; what it gave is then taken out
    /// of the map's deposits, a few tens of tonnes at a time.
    /// </summary>
    public partial class UtilitySystem
    {
        static bool UnlimitedGas => GameSetup.Current?.Has(Cheats.UnlimitedResources) ?? false;

        /// <summary>The most a gas well can give at this solve, watts.</summary>
        static long GasWellCapacity(EntityManager em, in FacilityRef f)
        {
            // The unlimited-resources cheat: every well at its full rate, nothing taken out.
            if (UnlimitedGas) return f.Type.Capacity;
            GasWellState s = em.HasComponent<GasWellState>(f.Entity) ? em.GetComponentData<GasWellState>(f.Entity) : default;
            double remaining = s.Measured ? s.RemainingTonnes
                : GasWells.RemainingTonnes(Economy.ResourceSurveySession.Deposits, f.Type, GasWells.PointAt(f.Data.Position.x, f.Data.Position.z));
            return GasWells.Capacity(f.Type, remaining);
        }

        /// <summary>
        /// What each gas well gave at this solve joins what it owes the
        /// deposits, which it takes from them once it adds up (<see cref="GasWells.Step"/>).
        /// Run last in the solve: it may add the component.
        /// </summary>
        static void KeepGasWells(EntityManager em, List<FacilityRef> facilities, Dictionary<Entity, (UtilityKind kind, int source)> flowSource,
            PowerResult gasResult, long elapsedMs)
        {
            if (UnlimitedGas) return;
            ResourceDeposits deposits = null;
            bool looked = false;
            foreach (FacilityRef f in facilities)
            {
                if (!GasWells.IsWell(f.Type))
                {
                    continue;
                }

                if (!looked)
                {
                    deposits = Economy.ResourceSurveySession.Deposits;
                    looked = true;
                }

                long output = flowSource.TryGetValue(f.Entity, out (UtilityKind kind, int source) fs) && fs.kind == UtilityKind.Gas
                    ? gasResult.SourceOutput[fs.source] : 0;
                bool has = em.HasComponent<GasWellState>(f.Entity);
                GasWellState s = has ? em.GetComponentData<GasWellState>(f.Entity) : default;
                GasWells.Step(deposits, f.Type, GasWells.PointAt(f.Data.Position.x, f.Data.Position.z), output, elapsedMs,
                    ref s.PendingTonnes, ref s.RemainingTonnes, !s.Measured);
                s.Measured = true;
                if (has) em.SetComponentData(f.Entity, s);
                else em.AddComponentData(f.Entity, s);
            }
        }
    }
}
