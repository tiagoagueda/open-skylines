using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Vehicles stopped by road incidents (issue #580, docs/design/DISASTERS.md
    /// "Road incidents"): a crashed one stands skewed across its lane (turned
    /// 12 to 28 degrees, its side by its id), and every stopped one, crashed or
    /// stalled in flood water, flashes its hazard lights at its four corners,
    /// twice a second. Reads the simulation only.
    /// </summary>
    public sealed partial class TrafficPresenter
    {
        static readonly Color HazardColor = new(1f, 0.55f, 0.05f);

        /// <summary>Hazard lights blink this many times a second.</summary>
        const float HazardBlinksPerSecond = 2f;

        readonly List<Matrix4x4> m_Hazards = new();

        /// <summary>The heading a stopped vehicle is drawn at, and its hazard lights queued.</summary>
        float3 Wrecked(TrafficSim sim, TrafficAgent agent, float3 position, float3 direction)
        {
            RoadIncident incident = sim.Incidents.Of(agent.Id);
            float2 forward = math.normalizesafe(direction.xz, new float2(0f, 1f));
            if (incident != null && incident.Kind == RoadIncidentKind.Crash)
            {
                uint h = math.hash(new int2(agent.Id, incident.Id));
                float degrees = (12f + h % 17u) * ((h & 0x100u) != 0 ? 1f : -1f);
                float a = math.radians(degrees), c = math.cos(a), s = math.sin(a);
                forward = new float2(forward.x * c - forward.y * s, forward.x * s + forward.y * c);
            }

            // The corners: the drawn position is the vehicle's front; it reaches its length behind.
            float2 side = new float2(forward.y, -forward.x) * 0.85f;
            float length = math.max(1f, agent.Profile.Length);
            var size = new Vector3(0.18f, 0.12f, 0.08f);
            Quaternion yaw = Quaternion.LookRotation(new Vector3(forward.x, 0f, forward.y));
            for (int corner = 0; corner < 4; corner++)
            {
                float2 along = corner < 2 ? float2.zero : -forward * length;
                float2 at = position.xz + along + (corner % 2 == 0 ? side : -side);
                m_Hazards.Add(Matrix4x4.TRS(new Vector3(at.x, position.y + 0.8f, at.y), yaw, size));
            }

            return new float3(forward.x, direction.y, forward.y);
        }

        void DrawHazardLights()
        {
            if (m_Hazards.Count > 0 && Mathf.Repeat(Time.time * HazardBlinksPerSecond, 1f) < 0.5f)
            {
                Draw(m_Hazards, Rendering.CityMaterials.Unlit(HazardColor));
            }

            m_Hazards.Clear();
        }
    }
}
