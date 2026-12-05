using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Debugging;
using OpenSquare.Presentation.Roads;
using OpenSquare.Presentation.Sky;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Presentation.Tools;
using OpenSquare.Presentation.Traffic;
using OpenSquare.Presentation.Transport;
using OpenSquare.Presentation.Utilities;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSquare.Presentation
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
            // Also on later scene loads: the game can start from the menu scene
            // and come back to the city scene more than once.
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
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
            AddIfMissing<OverheadWirePresenter>(city);
            AddIfMissing<NoiseWallPresenter>(city);
            AddIfMissing<LevelCrossingPresenter>(city);
            AddIfMissing<JunctionFurniturePresenter>(city);   // turn-on-red signs and modal filters (#563, #564)
            AddIfMissing<MovableBridgePresenter>(city);   // movable bridges' barriers, lights and moving spans (#39)
            AddIfMissing<TrafficPresenter>(city);
            AddIfMissing<ServiceFlightPresenter>(city);   // service helicopters in the air (#221)
            AddIfMissing<Disasters.MonsterPresenter>(city);   // god mode's giant monster (#356)
            AddIfMissing<Disasters.TornadoPresenter>(city);   // tornadoes' funnels (#349)
            AddIfMissing<Disasters.DisasterMarksPresenter>(city);   // molten lava, wildfire flames, trees across blocked roads (#580)
            AddIfMissing<TrafficFlowView>(city);
            AddIfMissing<ExternalLinkMarkers>(city);
            AddIfMissing<RailSignalPresenter>(city);
            AddIfMissing<RoadTool>(city);
            AddIfMissing<TerraformTool>(city);
            AddIfMissing<LandUseTool>(city);
            AddIfMissing<GeologyTool>(city);
            AddIfMissing<DistrictTool>(city);
            AddIfMissing<DisasterTool>(city);   // god mode's disaster trigger (#343)
            AddIfMissing<MallTool>(city);   // underground malls (#572)
            AddIfMissing<ProtectedViewTool>(city); // drawing protected views (#573)
            AddIfMissing<AnnexTool>(city); // annexing a neighbour's land from the map (#576)
            AddIfMissing<ScriptedTool>(city);   // Lua plugins' tools (#366)
            AddIfMissing<UtilityView>(city);
            AddIfMissing<SolarPlantView>(city);
            AddIfMissing<RooftopSolarView>(city);
            AddIfMissing<Underground.UndergroundView>(city);
            AddIfMissing<Underground.TunnelPresenter>(city);
            AddIfMissing<Underground.MallPresenter>(city);   // malls' stair pavilions (#572)
            AddIfMissing<UtilityTool>(city);
            AddIfMissing<DamView>(city);   // dams and the dam tool's preview (#394)
            AddIfMissing<DamTool>(city);
            AddIfMissing<TransportView>(city);
            AddIfMissing<FunicularView>(city);
            AddIfMissing<BoatView>(city);   // boats on the water network (#214)
            AddIfMissing<CargoShipView>(city);   // the sea services' cargo ships on it (#216)
            AddIfMissing<TankerShipView>(city);   // tankers coming in to the jetties and lying alongside (#428)
            AddIfMissing<AirportView>(city);
            AddIfMissing<AircraftView>(city);   // planes landing, taxiing, parked and taking off (#220)
            AddIfMissing<HeliShuttleView>(city);   // passenger helicopters flying their shuttle lines (#425)
            AddIfMissing<FishingFleetView>(city);   // trawlers going out and back (#218)
            AddIfMissing<StreetLiftView>(city);
            AddIfMissing<TransportTool>(city);
            AddIfMissing<RopewayView>(city);
            AddIfMissing<RopewayTool>(city);
            AddIfMissing<SkiRunTool>(city); // ski runs (#426)
            AddIfMissing<FerryView>(city);   // ferry lines and their vessels (#215)
            AddIfMissing<FerryTool>(city);
            AddIfMissing<AirTourView>(city);   // balloon fields, airship masts and their flights (#222)
            AddIfMissing<AirTourTool>(city);
            AddIfMissing<Tools.PathTool>(city);   // click tools for what only the console built (#569)
            AddIfMissing<NetworkLinesView>(city);   // oil pipelines, walls, canals and irrigation canals on the map (#569)
            AddIfMissing<MonorailView>(city);   // monorails (#199)
            AddIfMissing<ZoningTool>(city);
            AddIfMissing<AreaBulldozeTool>(city); // rectangle demolition with filters (#689)
            AddIfMissing<EvacuationTool>(city);   // drawing and ordering evacuation zones (#615)
            AddIfMissing<Buildings.BuildingPresenter>(city);
            AddIfMissing<Buildings.FieldPresenter>(city);   // farm fields and their crops (#310)
            AddIfMissing<Assets.PlacedAssetPresenter>(city);
            AddIfMissing<Assets.ServiceBuildingPresenter>(city);
            AddIfMissing<PropTool>(city);
            AddIfMissing<ServiceTool>(city);
            AddIfMissing<ParallelTool>(city);
            AddIfMissing<PickTool>(city);   // the pick key: the tool for what is under the cursor (#694)
            AddIfMissing<MeasureTool>(city);   // distances, heights and areas (#705)
            AddIfMissing<DevCommandLine>(city);
            AddIfMissing<GameSpeedControls>(city);
            AddIfMissing<SkyPresenter>(city);
            AddIfMissing<StreetLampPresenter>(city);
            AddIfMissing<CursorSpotlight>(city);   // the option to light the ground under the pointer at night (#596)
            AddIfMissing<WeatherParticles>(city);
            AddIfMissing<SkyLayersPresenter>(city);
            AddIfMissing<CameraBookmarks>(city);
            AddIfMissing<CinematicCamera>(city);
            AddIfMissing<ScreenshotKey>(city);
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
