using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Accessibility;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The money a car trip costs besides fuel (issue #176; docs/design/ROUTING.md,
    /// "Parking charges and tolls"): tolls on the way and parking where it
    /// ends, found by a <c>Walk | Car</c> search on a route graph of the streets
    /// as walked and driven (the tolls on its driving edges, the parking
    /// prices on its parking edges), so drivers may park a little further off
    /// to park cheaper or drive round a toll. Mode choice weighs them at the
    /// value of time (<see cref="TripOptions.CarChargesCents"/>). Everything
    /// it reads is rebuilt from the saved network and car parks, so a loaded
    /// game charges the same; with no tolls and no paid parking no search runs.
    /// </summary>
    public sealed partial class TransitDemandSystem
    {
        readonly RouteNetwork m_CarRoutes = new RouteNetwork();
        Core.Traffic.TrafficNetwork m_CarStreets;
        TravelGraph m_CarWalk, m_CarDrive;
        uint m_CarTollRevision;
        bool m_AnyToll;
        ParkingPrices m_ParkingPrices;
        RouteCosts m_CarCosts;
        bool m_CarChargesOn;

        /// <summary>Brings the car route graph, its tolls and the parking prices up to date; once a tick, before the trips choose.</summary>
        void BeginCarCharges(TransitRules rules)
        {
            m_CarChargesOn = false;
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            Core.Traffic.TrafficNetwork streets = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            if (streets == null)
            {
                return;
            }

            if (streets != m_CarStreets)
            {
                m_CarStreets = streets;
                m_CarWalk = AccessGraphBuilder.Build(streets, AccessMode.Walk);
                m_CarDrive = AccessGraphBuilder.Build(streets, AccessMode.Car);
                m_CarTollRevision = streets.ControlRevision;
                SetTolls(streets);
            }
            else if (streets.ControlRevision != m_CarTollRevision)
            {
                m_CarTollRevision = streets.ControlRevision;
                SetTolls(streets);
            }

            ParkingSupply supply = TransportSystem.Of(World)?.Parking?.Supply;
            if (m_ParkingPrices == null || m_ParkingPrices.Supply != supply)
            {
                m_ParkingPrices = supply == null ? null : new ParkingPrices(supply);
            }

            bool paidParking = m_ParkingPrices != null && m_ParkingPrices.AnyCharge;
            if (m_CarDrive == null || (!m_AnyToll && !paidParking))
            {
                return;
            }

            m_CarRoutes.Update(m_CarWalk, null, m_CarDrive, null);
            m_CarCosts = RouteCosts.From(rules.ModeChoice);
            m_CarCosts.Parking = paidParking ? m_ParkingPrices : null;
            m_CarChargesOn = true;
        }

        /// <summary>
        /// The tolls at the network's toll barriers and gantries, by node of the
        /// driving travel graph (whose first nodes are the intersections, in order).
        /// </summary>
        void SetTolls(Core.Traffic.TrafficNetwork streets)
        {
            float[] tolls = null;
            int count = streets.Intersections.Count;
            for (int i = 0; i < count; i++)
            {
                int cents = streets.Intersections[i].TollCents;
                if (cents > 0)
                {
                    tolls ??= new float[count];
                    tolls[i] = cents;
                }
            }

            m_AnyToll = tolls != null;
            m_CarRoutes.SetCarTolls(tolls);
        }

        /// <summary>Tolls and parking charges if this trip goes by car, cents (0 without a car, or with nothing to pay).</summary>
        long CarChargesFor(in TripRequest t, float3 from, float3 to)
        {
            if (!m_CarChargesOn || t.CarAvailable == 0)
            {
                return 0;
            }

            m_CarCosts.ParkingHours = StayHours(t);
            m_CarCosts.FreeParking = m_CarCosts.ParkingHours <= 0f || ParksFree(to);
            if (!m_AnyToll && (m_CarCosts.FreeParking || m_CarCosts.Parking == null))
            {
                return 0;
            }

            RouteResult route = m_CarRoutes.Find(new RouteQuery(from.x, from.z, to.x, to.z, RouteModes.Walk | RouteModes.Car), m_CarCosts);
            return CarCharges.Of(route, m_CarCosts, CarCharges.ParkingAt(m_CarCosts, to.x, to.z));
        }

        /// <summary>Hours the car stays parked at the trip's end, by why it is made; going home it is in its own bay.</summary>
        static float StayHours(in TripRequest t)
        {
            if (t.To.Kind == PlaceKind.Home)
            {
                return 0f;
            }

            return t.Purpose switch
            {
                TripPurpose.Work => CarCharges.WorkStayHours,
                TripPurpose.School => CarCharges.SchoolStayHours,
                TripPurpose.Shopping => CarCharges.ShoppingStayHours,
                TripPurpose.Leisure => CarCharges.LeisureStayHours,
                TripPurpose.Escort => CarCharges.EscortStayHours,
                _ => 0f,
            };
        }

        /// <summary>Whether the driver parks free at the end: in a building with its own bays (for those who live, work or call there).</summary>
        bool ParksFree(float3 to)
        {
            ParkingSupply supply = m_ParkingPrices?.Supply;
            return supply != null && supply.BuildingAt(to.x, to.z) != 0UL;
        }
    }
}
