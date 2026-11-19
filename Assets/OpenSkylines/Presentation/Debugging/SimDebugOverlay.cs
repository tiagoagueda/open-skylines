using OpenSkylines.Core;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Debugging
{
    /// <summary>
    /// Developer overlay: frame time, simulation tick and in-game clock. Toggle with F3.
    /// Uses IMGUI on purpose: it is a debugging aid, not game UI (game UI is UI Toolkit).
    /// </summary>
    public sealed class SimDebugOverlay : MonoBehaviour
    {
        [SerializeField] bool m_Visible = true;

        EntityQuery m_ClockQuery;
        World m_QueryWorld;
        float m_SmoothedDelta;

        void Update()
        {
            m_SmoothedDelta = Mathf.Lerp(m_SmoothedDelta <= 0f ? Time.unscaledDeltaTime : m_SmoothedDelta, Time.unscaledDeltaTime, 0.05f);

            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null && keyboard.f3Key.wasPressedThisFrame)
            {
                m_Visible = !m_Visible;
            }
        }

        void OnGUI()
        {
            if (!m_Visible)
            {
                return;
            }

            string text = $"{m_SmoothedDelta * 1000f:0.0} ms  ({1f / Mathf.Max(m_SmoothedDelta, 1e-5f):0} fps)";
            if (TryGetClock(out SimClock clock))
            {
                int minute = clock.MinuteOfDay;
                text += $"\ntick {clock.Tick}   day {clock.GameDays + 1}  {minute / 60:00}:{minute % 60:00}";
            }
            else
            {
                text += "\nsimulation not running";
            }

            if (OpenSkylines.Core.Terrain.MapSession.HasMap)
            {
                var d = OpenSkylines.Core.Terrain.MapSession.Current.Definition;
                text += $"\nmap {OpenSkylines.Core.Terrain.MapSession.Name}  {d.Width / 1000f:0.#} x {d.Length / 1000f:0.#} km";
                var terrain = FindAnyObjectByType<OpenSkylines.Presentation.Terrain.TerrainRenderer>();
                if (terrain != null)
                {
                    text += $"\nterrain chunks {terrain.DrawnChunks} drawn, {terrain.CachedChunks} cached, {terrain.PendingChunks} pending";
                }
            }

            GUI.Label(new Rect(10f, 10f, 500f, 80f), text);
        }

        bool TryGetClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            if (m_QueryWorld != world)
            {
                m_ClockQuery = world.EntityManager.CreateEntityQuery(typeof(SimClock));
                m_QueryWorld = world;
            }

            return m_ClockQuery.TryGetSingleton(out clock);
        }
    }
}
