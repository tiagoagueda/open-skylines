using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// While the inspect panel shows a vehicle on the road, draws the way it
    /// still has to go: a ribbon over the streets (along the deck on a bridge)
    /// from the vehicle to the end of its route, with a disc where it ends; in
    /// its line's colour for a line's vehicle. Nothing while it stands at a
    /// stop (its next leg is not routed yet). Reads the simulation only.
    /// </summary>
    public sealed class VehicleRouteView : MonoBehaviour
    {
        const float HalfWidth = 1.1f, Lift = 1.7f, EndRadius = 4f;

        /// <summary>Metres between the points sampled along the route, and the most points drawn.</summary>
        const float Spacing = 6f;
        const int MaxPoints = 6000;

        /// <summary>Seconds between rebuilds, so the ribbon shortens behind the vehicle.</summary>
        const float RebuildSeconds = 0.5f;

        static readonly Color RouteColour = new(0.2f, 0.75f, 1f);

        static VehicleRouteView s_Instance;

        InspectPanel m_Panel;
        Mesh m_Mesh;
        Material[] m_Materials;
        long m_For = long.MinValue;
        int m_Agent = -1;
        int m_Step = -1;
        float m_RebuildAt;
        readonly List<float3> m_Points = new List<float3>();

        /// <summary>Puts the view in the scene once (the vehicle inspector calls it when it opens).</summary>
        public static void Ensure()
        {
            if (s_Instance == null)
            {
                s_Instance = new GameObject("Vehicle route").AddComponent<VehicleRouteView>();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Instance = null;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Vehicle route" };
        }

        void OnDestroy()
        {
            Destroy(m_Mesh);
            if (s_Instance == this) s_Instance = null;
        }

        void LateUpdate()
        {
            if (m_Panel == null)
            {
                m_Panel = FindAnyObjectByType<InspectPanel>();
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (m_Panel == null || !m_Panel.IsOpen || m_Panel.Inspector != VehicleInspector.Instance || world == null || !world.IsCreated)
            {
                m_For = long.MinValue;
                return;
            }

            long id = m_Panel.Target.Id;
            if (!VehicleInspector.Locate(world, id, out VehicleInspector.Spot spot) || spot.Agent == null || spot.Sim == null)
            {
                return;
            }

            if (id != m_For || spot.Agent.Id != m_Agent || spot.Agent.Step != m_Step || Time.unscaledTime >= m_RebuildAt)
            {
                m_For = id;
                m_Agent = spot.Agent.Id;
                m_Step = spot.Agent.Step;
                m_RebuildAt = Time.unscaledTime + RebuildSeconds;
                Rebuild(spot);
            }

            if (m_Materials == null)
            {
                return;
            }

            for (int i = 0; i < m_Materials.Length && i < m_Mesh.subMeshCount; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Rebuild(in VehicleInspector.Spot spot)
        {
            Sample(spot.Sim, spot.Agent, m_Points);
            Color colour = RouteColour;
            if (spot.Line?.Def != null)
            {
                (float r, float g, float b) = LineColours.Rgb(spot.Line.Def.Colour);
                colour = new Color(r, g, b);
            }

            // Bucket 0: a white rim round the end; 1: the route.
            m_Materials = new[] { CityMaterials.Unlit(Color.white), CityMaterials.Unlit(colour) };
            var builder = new UtilityMeshBuilder(2);
            for (int k = 0; k + 1 < m_Points.Count; k++)
            {
                float3 a = m_Points[k], b = m_Points[k + 1];
                if (a.y > MapSession.GroundHeight(a.x, a.z) + 2f && b.y > MapSession.GroundHeight(b.x, b.z) + 2f)
                {
                    // On a bridge or viaduct: along the deck, not the ground under it.
                    builder.AddSpan(1, a + new float3(0f, Lift, 0f), b + new float3(0f, Lift, 0f), HalfWidth, false);
                }
                else
                {
                    builder.AddRibbon(1, a, b, HalfWidth, Lift);
                }
            }

            if (m_Points.Count > 0)
            {
                float3 end = m_Points[m_Points.Count - 1];
                builder.AddDisc(0, end, EndRadius, Lift + 0.05f);
                builder.AddDisc(1, end, EndRadius * 0.6f, Lift + 0.1f);
            }

            builder.ToMesh(m_Mesh);
        }

        /// <summary>Points along the rest of an agent's route, from where it is to where it ends.</summary>
        static void Sample(TrafficSim sim, TrafficAgent agent, List<float3> points)
        {
            points.Clear();
            Route route = agent.Route;
            if (route == null || route.Steps.Count == 0)
            {
                return;
            }

            TrafficNetwork network = sim.Network;
            float spacing = math.max(Spacing, VehicleInspector.RemainingMetres(sim, agent) / MaxPoints);
            int last = route.Steps.Count - 1;
            for (int i = agent.Step; i <= last; i++)
            {
                RouteStep step = route.Steps[i];
                Polyline path = network.PathOf(step.Traversable);
                float start = i == agent.Step ? sim.CurrentDistance(agent) : 0f;
                float end = i == last ? math.min(route.EndOffset, path.Length) : path.Length;
                for (float s = start; s < end; s += spacing)
                {
                    points.Add(At(path, step.Forward, s));
                }

                points.Add(At(path, step.Forward, math.max(start, end)));
            }
        }

        static float3 At(Polyline path, bool forward, float along) =>
            path.PointAt(forward ? along : path.Length - along);
    }
}
