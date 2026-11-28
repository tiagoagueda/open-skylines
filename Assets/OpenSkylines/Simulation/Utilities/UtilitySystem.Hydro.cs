using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Hydropower at dams in the utility solve (issue #396, <see cref="HydroSession"/>):
    /// before the power is set up each hydro plant is linked to its dam (run-of-river
    /// plants read what the dam lets down the river; large hydro and pumped storage
    /// read the reservoir through their hooks); after the power solve what each gave
    /// and took sets the dam's turbine and pump draws for the dams' next step.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>Links the hydro plants to their dams for this solve; run-of-river plants at a dam get their share in <paramref name="riverAt"/>.</summary>
        static void PrepareHydro(List<FacilityRef> facilities, Dictionary<Entity, int> riverAt)
        {
            HydroSession.Begin();
            foreach (FacilityRef f in facilities)
            {
                if (!HydroPower.IsHydro(f.Type)) continue;
                if (!HydroSession.Link(f.Data.Position.x, f.Data.Position.z, f.Data.Position.y, f.Type, out Dam _, out HydroSite site)) continue;
                if (f.Type.Output == OutputProfile.RiverFlow)
                {
                    int permille = HydroPower.RunOfRiverPermille(site, f.Type);
                    if (permille >= 0) riverAt[f.Entity] = permille;
                }
            }
        }

        /// <summary>What each linked hydro plant gave and took at this solve becomes its dam's draws (before the rivers' exchanges are set).</summary>
        static void KeepHydro(List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr, long nowMs, long elapsedMs)
        {
            foreach (FacilityRef f in facilities)
            {
                if (!HydroPower.IsHydro(f.Type)) continue;
                bool solved = powerSource.TryGetValue(f.Entity, out int ps);
                long output = solved ? pr.SourceOutput[ps] : 0;
                long charge = solved && pr.SourceCharge != null ? pr.SourceCharge[ps] : 0;
                HydroSession.Dispatched(f.Data.Position.x, f.Data.Position.z, output, charge, nowMs, elapsedMs);
            }

            HydroSession.End();
        }
    }
}
