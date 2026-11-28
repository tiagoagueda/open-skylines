using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Shipping;
using Unity.Entities;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The cruise ships on the water (issue #217, docs/ECONOMY.md "Cruise
    /// ships"): once a second, the day's calls in the tourism log
    /// (<see cref="TourismLog.Cruise"/>, drawn by <see cref="TourismSystem.PlanDay"/>)
    /// come in from the map's edge as boats (#214) before they are due, lie at
    /// their berths and sail out when their passengers are back aboard
    /// (<see cref="CruiseFleet"/>). The boats are saved with the others
    /// (<see cref="ShippingSession"/>), the calls with the log. Only drawn: the
    /// passengers' day ashore does not wait for the ship.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(OutsideVisitorSystem))]
    public partial class CruiseShipSystem : SystemBase
    {
        readonly CruiseFleet m_Fleet = new CruiseFleet();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (clock.Tick % SimConstants.TicksPerSecond != 0 || !MapSession.HasMap || !ShippingSession.HasNetwork) return;
            TourismLog log = TourismSystem.Log(EntityManager);
            int day = (int)clock.DayNumber;
            // Yesterday's calls (today not planned yet) have sailed: none due, those still lying at a berth go.
            m_Fleet.Step(ShippingSession.Traffic, log.LastDay == day ? log.Cruise.Today : null, day, clock.CalendarMs);
        }
    }
}
