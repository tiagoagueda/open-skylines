using System;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// What parking costs by place (issue #176; docs/design/ROUTING.md, "Parking
    /// charges and tolls"): the hourly fee of the public parking place nearest
    /// a car node of the <see cref="RouteGraph"/> (a kerb stretch or a car park
    /// of the <see cref="ParkingSupply"/>, within <see cref="ReachMetres"/>;
    /// none there: free). Fees are read live, so a new price counts at once;
    /// which place is nearest each node is cached per graph. Occupancy is not
    /// looked at, so the price is the same whoever asks (deterministic).
    /// Not thread-safe: one per owner.
    /// </summary>
    public sealed class ParkingPrices
    {
        /// <summary>How far from where the car is left a parking place counts, metres (as far as drivers look for a bay); none that near: free.</summary>
        public const float ReachMetres = 400f;

        const int Unknown = -2, None = -1;

        readonly ParkingSupply m_Supply;
        RouteGraph m_Graph;
        int[] m_Place;
        uint m_ZoneRevision;

        public ParkingPrices(ParkingSupply supply)
        {
            m_Supply = supply;
        }

        public ParkingSupply Supply => m_Supply;

        /// <summary>Whether any public place charges: when none does, parking is free everywhere.</summary>
        public bool AnyCharge
        {
            get
            {
                if (m_Supply == null)
                {
                    return false;
                }

                foreach (ParkingPlace p in m_Supply.Places)
                {
                    if (p.HourlyFee(resident: false) > 0 && Public(p))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>The hourly fee where a car parks at this point, cents.</summary>
        public float CentsPerHourAt(float x, float z) => Fee(m_Supply?.Nearest(x, z, ReachMetres, Public));

        /// <summary>The hourly fee where a car parks at a node of <paramref name="graph"/>, cents.</summary>
        public float CentsPerHourAt(RouteGraph graph, int node)
        {
            if (m_Supply == null || graph == null || (uint)node >= (uint)graph.NodeCount)
            {
                return 0f;
            }

            // A district's parking rules changed (issue #183): which places a visitor may use may have too.
            if (graph != m_Graph || m_Place == null || m_Place.Length != graph.NodeCount || m_ZoneRevision != m_Supply.ZoneRevision)
            {
                m_Graph = graph;
                m_ZoneRevision = m_Supply.ZoneRevision;
                m_Place = new int[graph.NodeCount];
                Array.Fill(m_Place, Unknown);
            }

            if (m_Place[node] == Unknown)
            {
                m_Place[node] = m_Supply.Nearest(graph.X(node), graph.Z(node), ReachMetres, Public)?.Index ?? None;
            }

            int index = m_Place[node];
            return index < 0 ? 0f : Fee(m_Supply.Places[index]);
        }

        /// <summary>
        /// Places anyone may park in: a road reaches them, ordinary bays, not a
        /// building's own, nor a kerb kept for its district's residents (issue
        /// #183). Prices are a visitor's: residents' permits and time limits are
        /// left to the driver's choice of bay.
        /// </summary>
        static bool Public(ParkingPlace p) => p.Reachable && p.Use == BayUse.General && !p.Private && !(p.Zoned && p.Zone.Permits == ParkingPermits.ResidentsOnly);

        static float Fee(ParkingPlace p) => p == null ? 0f : p.HourlyFee(resident: false);
    }

    /// <summary>
    /// The charges of a car trip for mode choice (issue #176): tolls on the
    /// route and parking where it ends, from a <c>Walk | Car</c> search on the
    /// <see cref="RouteGraph"/> with <see cref="RouteCosts.Parking"/> set, so
    /// drivers may park a little further off to park cheaper.
    /// </summary>
    public static class CarCharges
    {
        /// <summary>Hours the car stays where it is parked, by why the trip is made (the paid time).</summary>
        public const float WorkStayHours = 8.5f;
        public const float SchoolStayHours = 7f;
        public const float ShoppingStayHours = 1f;
        public const float LeisureStayHours = 2f;
        public const float EscortStayHours = 0.25f;

        /// <summary>
        /// The tolls and parking charges of a route, cents: its money less the
        /// car's running costs (mode choice counts those itself). Null, or a
        /// route that does not drive: <paramref name="fallbackParkingCents"/>
        /// (the price at the door), since the car would still have to park.
        /// </summary>
        public static long Of(RouteResult route, RouteCosts costs, float fallbackParkingCents = 0f)
        {
            if (route == null || !route.UsesCar)
            {
                return Round(fallbackParkingCents);
            }

            float running = (costs?.CarCentsPerKm ?? 0f) * route.MetresOf(RouteEdgeKind.Drive) * 0.001f;
            return Round(route.Cents - running);
        }

        /// <summary>Parking at a point for the costs' <see cref="RouteCosts.ParkingHours"/>, cents (0 with free parking).</summary>
        public static float ParkingAt(RouteCosts costs, float x, float z) =>
            costs == null || costs.FreeParking || costs.Parking == null ? 0f : costs.Parking.CentsPerHourAt(x, z) * Math.Max(0f, costs.ParkingHours);

        static long Round(float cents) => float.IsNaN(cents) || cents <= 0.5f ? 0L : (long)Math.Round(cents);
    }
}
