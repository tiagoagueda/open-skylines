using OpenSkylines.Core;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Debugging
{
    /// <summary>
    /// Developer overlay: frame time, simulation tick, game speed and calendar.
    /// Hidden until F3 or the console's <c>debug on</c> shows it; it lasts for the session.
    /// Uses IMGUI on purpose: it is a debugging aid, not game UI (game UI is UI Toolkit).
    /// </summary>
    public sealed class SimDebugOverlay : MonoBehaviour
    {
        /// <summary>Whether the overlay is drawn. Off by default: players never see it unless they ask.</summary>
        public static bool Visible { get; set; }

        EntityQuery m_ClockQuery;
        World m_QueryWorld;
        float m_SmoothedDelta;

        void Update()
        {
            m_SmoothedDelta = Mathf.Lerp(m_SmoothedDelta <= 0f ? Time.unscaledDeltaTime : m_SmoothedDelta, Time.unscaledDeltaTime, 0.05f);

            var keyboard = Tools.ToolCoordinator.TextInputActive ? null : UnityEngine.InputSystem.Keyboard.current;
            if (keyboard != null && keyboard.f3Key.wasPressedThisFrame)
            {
                Visible = !Visible;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Visible = false;

        void OnGUI()
        {
            if (!Visible)
            {
                return;
            }

            string text = $"{m_SmoothedDelta * 1000f:0.0} ms  ({1f / Mathf.Max(m_SmoothedDelta, 1e-5f):0} fps)";
            if (TryGetClock(out SimClock clock))
            {
                string speed = GameSpeed.Paused ? "paused" : $"{GameSpeed.Multiplier}x";
                text += $"\ntick {clock.Tick}   {speed}   {clock.Date}   ({(int)clock.Pace} d/h)";
            }
            else
            {
                text += "\nsimulation not running";
            }

            if (OpenSkylines.Core.Terrain.MapSession.HasMap)
            {
                var d = OpenSkylines.Core.Terrain.MapSession.Current.Definition;
                text += $"\nmap {OpenSkylines.Core.Terrain.MapSession.Name}  {d.Width / 1000f:0.#} x {d.Length / 1000f:0.#} km";
                if (d.Tide.SpringRange > 0f)
                {
                    float sea = OpenSkylines.Presentation.Terrain.TideClock.SeaLevelNow(d) - d.SeaLevel;
                    text += $"  tide {sea:+0.00;-0.00} m (spring range {d.Tide.SpringRange:0.#} m)";
                }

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
