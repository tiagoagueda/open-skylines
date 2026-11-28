using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Disasters
{
    /// <summary>
    /// Draws tornadoes (issue #349, docs/design/DISASTERS.md "Tornado"): each
    /// active tornado's funnel and debris cloud (<see cref="TornadoFunnel"/>)
    /// as soft camera-facing puffs of the chimney smoke's shader
    /// (Shaders/Plume, the same matrix layout as <c>PlumeView</c>), standing
    /// on the ground where it is, moving smoothly between the simulation's
    /// seconds. Reads the simulation only; nothing is kept between frames.
    /// </summary>
    public sealed class TornadoPresenter : MonoBehaviour
    {
        const int Batch = 1023;

        readonly List<FunnelPuff> m_Puffs = new List<FunnelPuff>();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];
        World m_World;
        EntityQuery m_Clock;
        Material m_Material;
        Mesh m_Quad;

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || !MapSession.HasMap) return;
            DisasterScheduler scheduler = DisasterSession.Scheduler;
            if (scheduler == null || scheduler.Active.Count == 0) return;
            if (world != m_World)
            {
                m_World = world;
                m_Clock = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            }

            if (!m_Clock.TryGetSingleton(out SimClock clock)) return;
            double now = clock.MovementSeconds;

            m_Puffs.Clear();
            foreach (Disaster d in scheduler.Active)
            {
                if (d.KindId == DisasterIds.Tornado && d.Phase == DisasterPhase.Impact && d.Data is Tornado t) TornadoFunnel.Puffs(t, now, m_Puffs);
            }

            if (m_Puffs.Count == 0 || !EnsureResources()) return;

            var parameters = new RenderParams(m_Material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
            int n = 0;
            float groundX = float.NaN, groundZ = float.NaN, ground = 0f;
            foreach (FunnelPuff p in m_Puffs)
            {
                // One ground height per tornado: the puffs of one come together.
                if (float.IsNaN(groundX) || Mathf.Abs(p.X - groundX) + Mathf.Abs(p.Z - groundZ) > 400f)
                {
                    groundX = p.X;
                    groundZ = p.Z;
                    ground = MapSession.GroundHeight(p.X, p.Z);
                }

                // The shader reads the puff from its matrix: radius along X, opacity along Y, shade along Z.
                var m = Matrix4x4.identity;
                m.m00 = p.Radius;
                m.m11 = p.Opacity;
                m.m22 = Mathf.Max(0.02f, p.Shade);
                m.m03 = p.X;
                m.m13 = ground + p.Y;
                m.m23 = p.Z;
                m_Buffer[n++] = m;
                if (n == Batch)
                {
                    Draw(parameters, n);
                    n = 0;
                }
            }

            if (n > 0) Draw(parameters, n);
        }

        void Draw(RenderParams parameters, int count)
        {
            parameters.worldBounds = Rendering.InstanceBounds.Of(m_Quad, m_Buffer, 0, count);
            GraphicsGuard.RenderMeshInstanced(parameters, m_Quad, 0, m_Buffer, count);
        }

        bool EnsureResources()
        {
            if (m_Material != null && m_Quad != null) return true;
            Shader shader = Resources.Load<Shader>("Shaders/Plume");
            if (shader == null) return false;
            m_Material = new Material(shader) { name = "Tornado puff", enableInstancing = true };
            m_Quad = new Mesh { name = "Tornado puff" };
            m_Quad.SetVertices(new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) });
            m_Quad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            m_Quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            m_Quad.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return true;
        }

        void OnDestroy()
        {
            if (m_Material != null) Destroy(m_Material);
            if (m_Quad != null) Destroy(m_Quad);
        }
    }
}
