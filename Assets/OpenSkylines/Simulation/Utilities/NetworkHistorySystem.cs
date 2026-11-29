using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>The running game's traffic and utility history (issue #590), for the statistics window.</summary>
    public static class NetworkHistorySession
    {
        public static readonly NetworkHistory Current = new NetworkHistory();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current.Clear();
    }

    /// <summary>
    /// Keeps <see cref="NetworkHistorySession"/>: each tick it adds what the
    /// traffic totals grew by, each new solve of the networks its demand,
    /// supply and outages, and at the start of a month it closes the month
    /// before. Only the game's own world: a second world (the before and after
    /// replay) leaves the history alone.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup), OrderLast = true)]
    public partial class NetworkHistorySystem : SystemBase
    {
        uint m_RevisionSeen;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            if (World == World.DefaultGameObjectInjectionWorld)
            {
                NetworkHistorySession.Current.Clear();
            }

            m_RevisionSeen = UtilityStatus.Revision;
        }

        protected override void OnUpdate()
        {
            if (World != World.DefaultGameObjectInjectionWorld)
            {
                return;
            }

            NetworkHistory history = NetworkHistorySession.Current;
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (clock.StartedNewMonth)
            {
                history.CloseMonth((int)GameCalendar.MonthNumber(clock.PreviousCalendarMs));
            }

            TrafficSim sim = TrafficSystem.Of(World);
            if (sim != null)
            {
                TrafficStats st = sim.Stats;
                BusStats buses = TransportSystem.Of(World)?.Buses?.Stats;
                history.ObserveTraffic(new TrafficTotals
                {
                    Arrived = st.Arrived,
                    Bikes = st.BikesArrived,
                    Riders = buses?.RidersArrived ?? 0,
                    GivenUp = (long)st.NoRoute + st.GridlockRemovals + st.StuckRemovals + st.FloodRemovals + st.EditRemovals,
                    Gridlocks = st.GridlocksFound,
                    TripSeconds = st.TripSeconds,
                    SpeedShareSum = st.SpeedShareSum, // speed against the limit (#590)
                    SpeedSamples = st.SpeedSamples,
                    Walks = HouseholdTrafficSystem.Of(World)?.Stats.WalksArrived ?? 0, // household trips on foot (#590)
                });
            }

            if (UtilityStatus.Revision != m_RevisionSeen)
            {
                m_RevisionSeen = UtilityStatus.Revision;
                if (UtilityStatus.SolvedAtMs != 0)
                {
                    history.ObserveUtilities(Sample());
                }
            }
        }

        static UtilitySample Sample() => new UtilitySample
        {
            Demand = new[]
            {
                UtilityStatus.Power.Demand, UtilityStatus.Water.Demand, UtilityStatus.Sewage.Demand,
                UtilityStatus.Gas.Demand, UtilityStatus.Heat.Demand, UtilityStatus.Fibre.Demand,
            },
            Served = new[]
            {
                UtilityStatus.Power.Served, UtilityStatus.Water.Served, UtilityStatus.Sewage.Served,
                UtilityStatus.Gas.Served, UtilityStatus.Heat.Served, UtilityStatus.Fibre.Served,
            },
            Capacity = new[]
            {
                UtilityStatus.Power.Capacity, UtilityStatus.Water.Capacity, UtilityStatus.Sewage.Capacity,
                UtilityStatus.Gas.Capacity, UtilityStatus.Heat.Capacity, UtilityStatus.Fibre.Capacity,
            },
            Tripped = UtilityStatus.Tripped,
            Shed = UtilityStatus.Shed,
            Dry = UtilityStatus.Dry,
            Problems = UtilityStatus.Power.Problems + UtilityStatus.Water.Problems + UtilityStatus.Sewage.Problems,
        };
    }

    /// <summary>
    /// Saves <see cref="NetworkHistorySession"/>. One machine's own figures
    /// (each machine's traffic totals restart when it loads), so a
    /// multiplayer game never hashes it (<c>DesyncHashPlan.LocalOnly</c>). A
    /// save from before starts with no history.
    /// </summary>
    [SaveSection]
    public sealed class NetworkHistorySaveSection : SaveSection
    {
        public const string SectionId = "statistics.networks";

        public override string Id => SectionId;

        /// <summary>1; 2 (#590): speed against the limit; 3 (#590): trips on foot; 4 (#746): capacity and peak demand (the history's own layout says which, <see cref="NetworkHistory.Version"/>).</summary>
        public override int Version => 4;

        public override void Write(SaveWriter w) => NetworkHistorySession.Current.Write(w.Out);

        public override void Read(SaveReader r) => NetworkHistorySession.Current.Read(r.In);

        public override void ReadMissing(SaveReader reader) => NetworkHistorySession.Current.Clear();
    }
}
