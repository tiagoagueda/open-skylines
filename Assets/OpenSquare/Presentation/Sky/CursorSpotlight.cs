using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Presentation.Tools;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace OpenSquare.Presentation.Sky
{
    /// <summary>
    /// The option "Spotlight under the cursor at night" (issue #596): while a
    /// tool is in hand after dark, a soft pool of cool light 100 to 200 m
    /// across (wider from higher up) follows the pointer on the ground. It is
    /// one of the street lamps' light volumes (LampPool.shader), so it lights
    /// the terrain, roads and buildings alike and fades with the lamps.
    /// </summary>
    public sealed class CursorSpotlight : MonoBehaviour
    {
        Mesh m_Box;
        Material m_Material;

        void Awake()
        {
            m_Box = StreetLampPresenter.BuildBox();
            m_Material = new Material(Resources.Load<Shader>("Shaders/LampPool")) { name = "Cursor spotlight" };
            m_Material.SetColor("_Color", new Color(0.82f, 0.88f, 1f));
            m_Material.SetFloat("_Intensity", 0.16f);
            m_Material.SetFloat("_Falloff", 1.3f);
        }

        void OnDestroy()
        {
            SceneDepth.Use(this, false);
            Destroy(m_Box);
            Destroy(m_Material);
        }

        void LateUpdate()
        {
            Vector3 ground = default;
            float height = 0f;
            bool shown = NightWork.ShowsSpotlight(NightWork.Spotlight, ToolCoordinator.ToolInHand, SkyPresenter.StreetLights)
                         && TryPointerGround(out ground, out height);
            SceneDepth.Use(this, shown);
            if (!shown)
            {
                return;
            }

            float radius = NightWork.SpotRadius(height);
            Matrix4x4 box = Matrix4x4.TRS(ground, Quaternion.identity, new Vector3(radius, radius, radius));
            var rp = new RenderParams(m_Material)
            {
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                worldBounds = new Bounds(ground, Vector3.one * radius * 2f),
            };
            Graphics.RenderMesh(rp, m_Box, 0, box);
        }

        static bool TryPointerGround(out Vector3 ground, out float height)
        {
            ground = default;
            height = 0f;
            Camera camera = Camera.main;
            Mouse mouse = Mouse.current;
            if (camera == null || mouse == null || !MapSession.HasMap)
            {
                return false;
            }

            Vector2 screen = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(screen))
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return false;
            }

            ground = new Vector3(hit.x, hit.y, hit.z);
            height = camera.transform.position.y - hit.y;
            return true;
        }
    }
}
