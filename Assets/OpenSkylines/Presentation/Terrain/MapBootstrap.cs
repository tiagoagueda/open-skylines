using OpenSkylines.Core.Localization;
using System.Globalization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Debugging;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Terrain
{
    /// <summary>
    /// Opens a map when the scene starts, until there is a main menu:
    ///
    ///   -osmap folder                  a map folder written by MapStorage or the importer
    ///   -osnewmap width,length[,seed]  a new invented map, sizes in metres
    ///   -osrealmap lat,lon,width,length[,name[,cell]]  a real place, downloaded and built on first use (cell: grid spacing, 8 m by default)
    ///
    /// With neither, an invented 24 km by 16 km map. Puts the camera over land
    /// near the middle and hides the scene's flat placeholder ground.
    /// </summary>
    public sealed class MapBootstrap : MonoBehaviour
    {
        public const float DefaultWidth = 24_000f;
        public const float DefaultLength = 16_000f;
        public const uint DefaultSeed = 2026;

        /// <summary>Where the camera started: a dry, fairly level spot near the middle of the map.</summary>
        public static float3 StartPoint { get; private set; }

        void Awake()
        {
            if (!MapSession.HasMap)
            {
                OpenFromCommandLine();
            }

            GameObject placeholder = GameObject.Find("Ground");
            if (placeholder != null)
            {
                placeholder.SetActive(false);
            }

            StartPoint = FindStartPoint(MapSession.Current);
            FindAnyObjectByType<RtsCameraController>()?.SetView(StartPoint, 20f, 900f);
        }

        static void OpenFromCommandLine()
        {
            // -osrealmap lat,lon,width,length[,name[,cell]]: download and build a real place, then open it.
            string real = DevCommandLine.Value("-osrealmap");
            if (real != null)
            {
                string[] p = real.Split(',');
                string name = p.Length > 4 && p[4].Length > 0 ? p[4] : "Real place";
                // Grid spacing in metres, 8 by default; other spacings get their own folder ("Lisbon 4 m"), as from the menu.
                float cell = p.Length > 5 ? float.Parse(p[5], CultureInfo.InvariantCulture) : OpenSkylines.Core.Terrain.Import.GridSpacing.Default;
                string output = System.IO.Path.Combine(MapStorage.DefaultMapsFolder, OpenSkylines.Core.Terrain.Import.GridSpacing.FolderName(name, cell));
                // map.json is written last (the builder stages the map, issue #530), so its presence means a whole map.
                if (!System.IO.File.Exists(System.IO.Path.Combine(output, MapStorage.MapFileName)))
                {
                    var builder = new OpenSkylines.Core.Terrain.Import.RealMapBuilder(
                        System.IO.Path.Combine(Application.persistentDataPath, "Cache"));
                    builder.Status += message => Debug.Log("OpenSkylines: " + message);
                    // Blocks the first frame; a loading screen comes with the main menu.
                    builder.Build(name,
                        double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture),
                        float.Parse(p[2], CultureInfo.InvariantCulture), float.Parse(p[3], CultureInfo.InvariantCulture),
                        output, cell);
                }

                MapSession.Open(MapStorage.Load(output, out string loadedName), loadedName, output);
                int placed = OpenSkylines.Commands.PlaceAssetsCommand.EnqueueRealWorld();
                if (placed > 0) Debug.Log($"OpenSkylines: placing {placed} real-world landmark(s) on '{loadedName}'");
                return;
            }

            string folder = DevCommandLine.Value("-osmap");
            if (folder != null)
            {
                TerrainMap loaded = MapStorage.Load(folder, out string name);
                MapSession.Open(loaded, name, folder);
                Debug.Log($"OpenSkylines: opened map '{name}' ({loaded.Definition.Width / 1000f:0.#} x {loaded.Definition.Length / 1000f:0.#} km)");
                // A new game on this map, as from the menu: its real landmarks stand where they stand in reality.
                int landmarks = OpenSkylines.Commands.PlaceAssetsCommand.EnqueueRealWorld();
                if (landmarks > 0) Debug.Log($"OpenSkylines: placing {landmarks} real-world landmark(s) on '{name}'");
                return;
            }

            float width = DefaultWidth, length = DefaultLength;
            uint seed = DefaultSeed;
            string spec = DevCommandLine.Value("-osnewmap");
            if (spec != null)
            {
                string[] parts = spec.Split(',');
                width = float.Parse(parts[0], CultureInfo.InvariantCulture);
                length = float.Parse(parts[1], CultureInfo.InvariantCulture);
                if (parts.Length > 2)
                {
                    seed = uint.Parse(parts[2], CultureInfo.InvariantCulture);
                }
            }

            MapDefinition definition = MapDefinition.Create(width, length);
            definition.Tide = Tide.WithRange(2f);
            var map = new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(seed)))
            {
                Territory = Core.Territory.TerritorySet.Default(definition.Width, definition.Length),
            };
            // Named for the year the city starts; the seed is in the map's settings, not its name.
            int year = Core.Calendar.GameCalendar.YearOf(Core.Setup.GameSetup.Current.StartCalendarMs);
            MapSession.Open(map, Translations.T("Established {0}", year));
            // The city itself gets a proper name (#626), when the packages' styles are loaded by now.
            Core.Setup.GameSetup setup = Core.Setup.GameSetup.Current;
            if (string.IsNullOrEmpty(setup.CityName))
            {
                setup.CityName = Core.Naming.CityNameCatalog.Current.Generate(Core.Naming.CityNameCatalog.RulesetCountry, seed);
            }
        }

        /// <summary>Spirals out from the centre until it finds dry land that is not steep.</summary>
        static float3 FindStartPoint(TerrainMap map)
        {
            float step = math.max(map.Definition.CellSize * 8f, math.min(map.Definition.Width, map.Definition.Length) / 200f);
            float2 best = float2.zero;
            float bestScore = float.MaxValue;
            for (int ring = 0; ring < 60; ring++)
            {
                int samples = math.max(1, ring * 8);
                for (int k = 0; k < samples; k++)
                {
                    float angle = 2f * math.PI * k / samples;
                    float2 p = map.Definition.Clamp(new float2(math.cos(angle), math.sin(angle)) * ring * step);
                    float height = map.HeightAt(p) - map.Definition.SeaLevel;
                    float slope = 1f - map.NormalAt(p).y;
                    if (height < 12f)
                    {
                        continue;
                    }

                    float score = slope * 1000f + ring;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        best = p;
                    }
                }

                if (bestScore < ring + 5f)
                {
                    break;
                }
            }

            return new float3(best.x, map.HeightAt(best), best.y);
        }
    }
}
