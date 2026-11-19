using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Debugging;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Presentation.Tools;
using UnityEngine;

namespace OpenSkylines.Presentation
{
    /// <summary>
    /// Adds the city views and tools to any scene that has the RTS camera, so the
    /// sandbox scene does not need editing for each new view. A scene that places
    /// these components itself keeps its own copies.
    /// </summary>
    public sealed class CityBootstrap : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<CityBootstrap>() != null)
            {
                return;
            }

            var city = new GameObject("City");
            city.AddComponent<CityBootstrap>();
            AddIfMissing<MapBootstrap>(city);
            AddIfMissing<TerrainRenderer>(city);
            AddIfMissing<WaterLineRenderer>(city);
            AddIfMissing<RoadMeshPresenter>(city);
            AddIfMissing<RoadTool>(city);
            AddIfMissing<TerraformTool>(city);
            AddIfMissing<LandUseTool>(city);
            AddIfMissing<DevCommandLine>(city);
            AddIfMissing<GameSpeedControls>(city);
        }

        static void AddIfMissing<T>(GameObject host) where T : Component
        {
            if (FindAnyObjectByType<T>() == null)
            {
                host.AddComponent<T>();
            }
        }
    }
}
