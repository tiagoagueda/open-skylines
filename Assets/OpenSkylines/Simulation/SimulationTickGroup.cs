using OpenSkylines.Core;
using Unity.Entities;

namespace OpenSkylines.Simulation
{
    /// <summary>
    /// Runs every simulation system on a fixed tick, independent of frame rate.
    /// If a frame takes longer than one tick, the group catches up by running
    /// several ticks in that frame.
    ///
    /// Order inside the group:
    ///   1. <see cref="SimTickBeginGroup"/>: player commands are applied here.
    ///   2. Simulation systems (traffic, economy, ...), in their own sub-groups.
    ///   3. <see cref="SimClockSystem"/> (OrderLast): advances the tick counter.
    ///
    /// Systems that only need to run every few seconds should live in a sub-group
    /// that checks <see cref="SimClock.Tick"/>, not use their own timers.
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class SimulationTickGroup : ComponentSystemGroup
    {
        protected override void OnCreate()
        {
            base.OnCreate();
            RateManager = new RateUtils.FixedRateCatchUpManager(SimConstants.TickSeconds);
        }
    }

    /// <summary>First thing in every tick. Commands from the player are applied here.</summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderFirst = true)]
    public partial class SimTickBeginGroup : ComponentSystemGroup
    {
    }
}
