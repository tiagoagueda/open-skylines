using System.Collections.Generic;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Drinking water from the dams' reservoirs in the utility solve (issue
    /// #397, <see cref="ReservoirWaterSession"/>): an intake at a reservoir
    /// gives what stands above its lowest offtake (set up with the other
    /// producers), and what it gave becomes its draw on the dam's water
    /// account for the next step.
    /// </summary>
    public partial class UtilitySystem
    {
        static readonly List<ReservoirWaterSession.Intake> s_ReservoirIntakes = new List<ReservoirWaterSession.Intake>();

        /// <summary>Each intake on a reservoir asks its dam for what it gave at this solve; the rationing stage follows the reservoirs.</summary>
        static void SetReservoirDraws(List<FacilityRef> facilities, Dictionary<Entity, int> waterSource, long[] sourceOutput)
        {
            s_ReservoirIntakes.Clear();
            foreach (FacilityRef f in facilities)
            {
                if (!ReservoirIntakes.DrawsOnReservoir(f.Type)) continue;
                long output = waterSource.TryGetValue(f.Entity, out int si) ? sourceOutput[si] : 0;
                s_ReservoirIntakes.Add(new ReservoirWaterSession.Intake { Type = f.Type, Position = f.Data.Position, OutputMlPerS = output });
            }

            ReservoirWaterSession.SetDraws(s_ReservoirIntakes);
        }
    }
}
