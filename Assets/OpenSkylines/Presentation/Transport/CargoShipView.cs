using OpenSkylines.Core;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Shipping;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the cargo ships of the sea services (issue #216, <see cref="SeaFreightFleet"/>)
    /// on the water network (issue #214): inbound and outbound along the
    /// container feeder's route between the sea link and the quay
    /// (<see cref="ShippingSession.RouteBetween"/>; a straight line when the
    /// water does not join them), as far through the voyage as
    /// <see cref="CargoShip.Progress"/> says; at anchor in line off the port;
    /// alongside at the quay. The ships' rounds stay the fleet's own; this only
    /// reads them.
    /// </summary>
    public sealed class CargoShipView : MonoBehaviour
    {
        /// <summary>Metres off the quay the first ship at anchor lies, and between ships at anchor.</summary>
        const float AnchorOffM = 400f;
        const float AnchorGapM = 200f;

        /// <summary>Metres between ships alongside, side by side.</summary>
        const float BerthGapM = 35f;

        EntityQuery m_Clock;
        World m_World;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap || !ShippingSession.HasNetwork)
            {
                return;
            }

            if (world != m_World)
            {
                m_World = world;
                m_Clock = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            }

            SeaFreightFleet fleet = world.GetExistingSystemManaged<TrafficSystem>()?.Freight?.Sea;
            if (fleet == null || fleet.Ships.Count == 0 || !m_Clock.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            BoatType feeder = BoatTypes.Get("container-feeder");
            if (feeder == null)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            float sea = TideClock.SeaLevelNow(map.Definition);
            foreach (CargoShip ship in fleet.Ships)
            {
                if (ship.Phase == ShipPhase.Away || !fleet.TryService(ship.Line, out SeaService service))
                {
                    continue;
                }

                var link = new Vector2(service.Link.X, service.Link.Z);
                var quay = new Vector2(service.Port.Quay.X, service.Port.Quay.Z);
                WaterwayRoute route = ShippingSession.RouteBetween(link, quay, feeder.Fit);
                if (route == null)
                {
                    route = new WaterwayRoute();
                    route.Points.Add(link);
                    route.Points.Add(quay);
                }

                float length = route.Length;
                float along;
                float side = 0f;
                bool reverse = false;
                switch (ship.Phase)
                {
                    case ShipPhase.Inbound:
                        along = ship.Progress(clock.Tick) * length;
                        break;
                    case ShipPhase.Outbound:
                        along = (1f - ship.Progress(clock.Tick)) * length;
                        reverse = true;
                        break;
                    case ShipPhase.AtAnchor:
                        along = math.max(0f, length - AnchorOffM - AnchorGapM * ship.Index);
                        break;
                    default: // berthed
                        along = length;
                        side = BerthGapM * ship.Index;
                        break;
                }

                Vector2 p = route.PointAt(along, out Vector2 heading);
                if (reverse)
                {
                    heading = -heading;
                }

                p += new Vector2(heading.Y, -heading.X) * side;
                var xz = new float2(p.X, p.Y);
                float surface = map.WaterSurfaceAt(xz);
                float y = float.IsNaN(surface) || map.Definition.IsTidal(surface) ? sea : surface;
                AssetModels.Draw(SeaFreight.AssetId, new Vector3(p.X, y, p.Y), AssetModels.YawOf(new float2(heading.X, heading.Y)));
            }
        }
    }
}
