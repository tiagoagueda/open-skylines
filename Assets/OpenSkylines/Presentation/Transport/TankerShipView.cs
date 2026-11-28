using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the tankers of the tanker trade (issue #428, <see cref="TankerTrade.Calls"/>):
    /// each port call's ship comes in from the open sea straight off the jetty's
    /// front (<see cref="TankerTrade.ShipAt"/>), lies alongside at the head of the
    /// trestle while it pumps (<see cref="TankerTerminals.BerthHours"/>), and goes
    /// out again, as its class's model (an oil tanker, an LNG carrier). Only reads
    /// the saved calls: nothing here moves the simulation.
    /// </summary>
    public sealed class TankerShipView : MonoBehaviour
    {
        /// <summary>Metres beyond the jetty's front edge a tanker lies alongside.</summary>
        const float AlongsideM = 25f;

        EntityQuery m_Clock;
        World m_World;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap)
            {
                return;
            }

            if (world != m_World)
            {
                m_World = world;
                m_Clock = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            }

            PortFacilities ports = PortSession.Current;
            var calls = TankerSession.Trade.Calls;
            if (ports == null || calls.Count == 0 || !m_Clock.TryGetSingleton(out SimClock clock))
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            float sea = TideClock.SeaLevelNow(map.Definition);
            for (int i = 0; i < calls.Count; i++)
            {
                TankerPortCall call = calls[i];
                PortFacility jetty = ports.Get(call.JettyId);
                TankerType type = TankerTerminals.Type(call.TypeId);
                PortLine line = jetty == null ? null : ports.LineOf(call.JettyId);
                if (jetty == null || type == null || line == null || string.IsNullOrEmpty(type.AssetId))
                {
                    continue;
                }

                double berthHours = TankerTerminals.BerthHours(type, type.CargoTonnes, line.PerHour[(int)PortUnit.Tonnes]);
                if (!TankerTrade.ShipAt(call, berthHours, clock.CalendarMs, out double along, out bool leaving))
                {
                    continue;
                }

                (double fx, double fz) = jetty.Front;
                var front = new float2((float)fx, (float)fz);
                float2 berth = new float2(jetty.X, jetty.Z) + front * (float)(jetty.DepthMetres * 0.5 + AlongsideM);
                float2 p = berth + front * (float)along;
                // Alongside, the ship lies along the berth; coming in it heads for the jetty, going out away from it.
                float2 heading = along <= 0.0 ? new float2(front.y, -front.x) : leaving ? front : -front;
                float surface = map.WaterSurfaceAt(p);
                float y = float.IsNaN(surface) || map.Definition.IsTidal(surface) ? sea : surface;
                AssetModels.Draw(type.AssetId, new Vector3(p.x, y, p.y), AssetModels.YawOf(heading));
            }
        }
    }
}
