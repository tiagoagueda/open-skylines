using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The utilities' end of the tanker trade (issue #428; docs/TRANSIT.md
    /// "Tankers and their terminals"): an LNG regasification terminal feeds the
    /// gas network only with an LNG jetty in reach (<see cref="Regasification"/>),
    /// and the gas it sent out at each solve came in by tanker, booked on the
    /// trade; an oil-fired plant on an oil products pipeline from a tank farm
    /// burns piped fuel (cheaper in the merit order and its bill), which takes
    /// its share of the pipeline's day.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>The most an LNG regasification terminal can send out at this solve, watts.</summary>
        static long RegasCapacity(in FacilityRef f) =>
            Regasification.Capacity(f.Type, TankerSession.LngJettyNear(f.Data.Position.x, f.Data.Position.z) != null);

        /// <summary>Whether an oil-fired plant takes its fuel through a pipeline from a tank farm, not by road.</summary>
        static bool OilPiped(in FacilityRef f) =>
            f.Type.Fuel == PlantFuel.Oil && TankerSession.OilPlantNetwork(f.Data.Position.x, f.Data.Position.z, f.Type) >= 0;

        /// <summary>
        /// After the solve: the LNG each terminal sent out is booked on the tanker trade at its jetty,
        /// and the fuel oil each piped plant burnt on its pipeline's day (as much as the day still has room for;
        /// the rest comes by road). Facilities in persistent-id order, so the bookings replay the same.
        /// </summary>
        static void KeepTankerFuel(List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr,
            Dictionary<Entity, (UtilityKind kind, int source)> flowSource, PowerResult gasResult, long elapsedMs, long nowMs)
        {
            if (elapsedMs <= 0) return;
            long day = GameCalendar.DayNumber(nowMs);
            foreach (FacilityRef f in facilities)
            {
                if (Regasification.IsTerminal(f.Type))
                {
                    long output = gasResult != null && flowSource.TryGetValue(f.Entity, out (UtilityKind kind, int source) fs) && fs.kind == UtilityKind.Gas
                        ? gasResult.SourceOutput[fs.source] : 0;
                    TankerSession.ShipLng(f.Data.Position.x, f.Data.Position.z, Regasification.LngKg(output, elapsedMs), nowMs);
                    continue;
                }

                if (f.Type.Fuel != PlantFuel.Oil || !PowerPlants.IsDispatched(f.Type)) continue;
                int network = TankerSession.OilPlantNetwork(f.Data.Position.x, f.Data.Position.z, f.Type);
                if (network < 0) continue;
                long watts = powerSource.TryGetValue(f.Entity, out int ps) ? pr.SourceOutput[ps] : 0;
                long kg = PowerPlants.OilKgPerDay(f.Type, watts) * elapsedMs / GameCalendar.MsPerDay;
                Core.Economy.OilPipelines pipes = Economy.OilPipelineSession.Current;
                long piped = System.Math.Min(kg, pipes.RoomKg(network, day));
                if (piped > 0) pipes.Carry(network, piped, day);
            }
        }
    }
}
