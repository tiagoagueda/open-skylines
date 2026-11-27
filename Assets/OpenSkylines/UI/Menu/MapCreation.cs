using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>A map folder on disk, as listed by the "existing map" tab.</summary>
    public sealed class MapListing
    {
        public string Folder;
        public string Name;
        public MapDefinition Definition;
        public string Source;
        public string Attribution;
        public DateTime Modified;
    }

    /// <summary>
    /// The three ways a new game gets its ground: a real place built from
    /// downloaded data (in the background, with progress), an invented map
    /// from a seed, or a map folder already on disk.
    /// </summary>
    public static class MapCreation
    {
        public static readonly float[] CellSizes = { 4f, 8f, 16f, 32f };

        [Serializable]
        class MapFileHeader
        {
            public int Version;
            public string Name;
            public MapDefinition Definition;
            public string Source;
            public string Attribution;
        }

        /// <summary>Map folders under the game's maps folder, newest first.</summary>
        public static List<MapListing> ListExisting(string mapsFolder = null)
        {
            mapsFolder ??= MapStorage.DefaultMapsFolder;
            var result = new List<MapListing>();
            if (!Directory.Exists(mapsFolder))
            {
                return result;
            }

            foreach (string folder in Directory.GetDirectories(mapsFolder))
            {
                string file = Path.Combine(folder, MapStorage.MapFileName);
                if (!File.Exists(file))
                {
                    continue;
                }

                try
                {
                    MapFileHeader header = JsonUtility.FromJson<MapFileHeader>(File.ReadAllText(file));
                    result.Add(new MapListing
                    {
                        Folder = folder,
                        Name = string.IsNullOrEmpty(header.Name) ? Path.GetFileName(folder) : header.Name,
                        Definition = header.Definition,
                        Source = header.Source,
                        Attribution = header.Attribution,
                        Modified = File.GetLastWriteTime(file),
                    });
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"OpenSkylines: skipping map {folder} ({e.Message})");
                }
            }

            result.Sort((a, b) => b.Modified.CompareTo(a.Modified));
            return result;
        }

        /// <summary>An invented map; <paramref name="climateName"/> is the shipped station whose climate it takes (null: Lisbon's).</summary>
        public static TerrainMap Generate(float width, float length, float cellSize, uint seed, string climateName = null)
        {
            MapDefinition definition = MapDefinition.Create(width, length, cellSize);
            return new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(seed)))
            {
                // Invented maps sit in Lisbon, so they keep its clocks; the climate is the one chosen.
                TimeZoneId = Core.Sky.TimeZones.DefaultId,
                ClimateName = string.IsNullOrEmpty(climateName) ? null : climateName,
                // A municipality in the middle, neighbours around it (saves keep it through the map's description).
                Territory = Core.Territory.TerritorySet.Default(definition.Width, definition.Length),
            };
        }

        /// <summary>
        /// A small shaded-relief picture of an invented map, for the new-game
        /// screen. Cheap: samples the generator directly, no tiles.
        /// </summary>
        public static Texture2D Preview(float width, float length, uint seed, int maxSide = 256)
        {
            MapDefinition definition = MapDefinition.Create(width, length);
            var source = new ProceduralHeightSource(ProceduralSettings.Default(seed));
            float aspect = definition.Width / definition.Length;
            int w = aspect >= 1f ? maxSide : Mathf.Max(8, Mathf.RoundToInt(maxSide * aspect));
            int h = aspect >= 1f ? Mathf.Max(8, Mathf.RoundToInt(maxSide / aspect)) : maxSide;
            var heights = new float[w * h];
            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    float2 xz = definition.Min + new float2((i + 0.5f) / w * definition.Width, (j + 0.5f) / h * definition.Length);
                    heights[j * w + i] = source.HeightAt(definition, xz);
                }
            }

            var texture = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Map preview" };
            var pixels = new Color32[w * h];
            float metresPerPixel = definition.Width / w;
            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    float height = heights[j * w + i];
                    float dx = heights[j * w + Mathf.Min(i + 1, w - 1)] - heights[j * w + Mathf.Max(i - 1, 0)];
                    float dz = heights[Mathf.Min(j + 1, h - 1) * w + i] - heights[Mathf.Max(j - 1, 0) * w + i];
                    float shade = Mathf.Clamp01(0.75f + (-dx + dz) / (4f * metresPerPixel));
                    pixels[j * w + i] = ReliefColour(height - definition.SeaLevel, shade);
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            source.Dispose();
            return texture;
        }

        static Color32 ReliefColour(float height, float shade)
        {
            Color c;
            if (height < 0f)
            {
                c = Color.Lerp(new Color(0.16f, 0.36f, 0.5f), new Color(0.32f, 0.58f, 0.7f), Mathf.Clamp01(1f + height / 60f));
                shade = 1f;
            }
            else if (height < 120f) c = Color.Lerp(new Color(0.55f, 0.7f, 0.45f), new Color(0.48f, 0.62f, 0.38f), height / 120f);
            else if (height < 450f) c = Color.Lerp(new Color(0.48f, 0.62f, 0.38f), new Color(0.62f, 0.58f, 0.44f), (height - 120f) / 330f);
            else c = Color.Lerp(new Color(0.62f, 0.58f, 0.44f), new Color(0.92f, 0.92f, 0.9f), Mathf.Clamp01((height - 450f) / 900f));
            return c * shade;
        }

        /// <summary>
        /// Builds a real place in the background: downloads elevation (and
        /// water and land use from OpenStreetMap) the first time, then imports.
        /// Poll <see cref="Done"/> from the main thread and call <see cref="Open"/>.
        /// </summary>
        public sealed class RealPlaceJob
        {
            readonly CancellationTokenSource m_Cancel = new CancellationTokenSource();
            readonly ConcurrentQueue<string> m_Messages = new ConcurrentQueue<string>();
            Task m_Task;
            volatile float m_Progress;

            public string Name { get; }
            public string OutputFolder { get; }
            public float Progress => m_Progress;
            public bool Done => m_Task == null || m_Task.IsCompleted;
            public bool Cancelled => m_Cancel.IsCancellationRequested;
            public Exception Error => m_Task?.Exception?.GetBaseException();
            public string LastMessage { get; private set; } = string.Empty;

            public RealPlaceJob(string name, double latitude, double longitude, float width, float length, float cellSize,
                bool water, bool landUse)
            {
                Name = SafeName(name);
                // Unity paths must be read on the main thread, before the worker starts.
                // A non-default grid gets its own folder ("Lisboa 4 m"), so it neither reuses nor replaces the 8 m map.
                OutputFolder = Path.Combine(MapStorage.DefaultMapsFolder, GridSpacing.FolderName(Name, cellSize));
                string cache = Path.Combine(Application.persistentDataPath, "Cache");
                string output = OutputFolder;
                CancellationToken token = m_Cancel.Token;
                if (File.Exists(Path.Combine(output, MapStorage.MapFileName)))
                {
                    m_Progress = 1f;
                    return;
                }

                m_Task = Task.Run(() =>
                {
                    var builder = new RealMapBuilder(cache);
                    builder.Status += m => m_Messages.Enqueue(m);
                    builder.Build(Name, latitude, longitude, width, length, output, cellSize,
                        includeWater: water, includeLandUse: landUse, progress: p => m_Progress = p, cancel: token);
                }, token);
            }

            /// <summary>Drains status messages; call every frame from the main thread.</summary>
            public void Pump(Action<string> onMessage)
            {
                while (m_Messages.TryDequeue(out string message))
                {
                    LastMessage = message;
                    onMessage?.Invoke(message);
                }
            }

            public void Cancel() => m_Cancel.Cancel();

            public TerrainMap Open(out string name) => MapStorage.Load(OutputFolder, out name);
        }

        /// <summary>A folder-safe version of a place name.</summary>
        public static string SafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "Real place";
            }

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return name.Trim();
        }
    }
}
