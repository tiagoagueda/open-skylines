using System;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain.Import
{
    /// <summary>
    /// Layer 0 from real elevation data: a mosaic of GeoTIFF tiles in longitude
    /// and latitude, read through a local projection centred on the map.
    ///
    /// The projection is equirectangular around the map centre, with longitude
    /// scaled by the cosine of each sample's own latitude: X is metres east, Z is
    /// metres north. Over 200 km that keeps distances within a fraction of a
    /// percent, which is plenty for a game.
    /// </summary>
    public sealed class GeoElevationSource : IHeightSource, IElevation
    {
        /// <summary>Metres per degree of latitude (WGS 84 mean).</summary>
        public const double MetresPerDegree = 111_320.0;

        readonly List<GeoTiff> m_Tiles = new List<GeoTiff>();
        GeoTiff m_LastHit;

        /// <summary>
        /// Elevation data marks the sea as 0 m. Anything at or below this is
        /// treated as water and lowered to <see cref="SeaFloor"/> so it sits under the sea surface.
        /// </summary>
        public float WaterAtOrBelow = 0.3f;
        public float SeaFloor = -4f;

        public GeoElevationSource(IEnumerable<string> files)
        {
            foreach (string file in files)
            {
                m_Tiles.Add(new GeoTiff(file));
            }

            if (m_Tiles.Count == 0)
            {
                throw new ArgumentException("No elevation files given.");
            }
        }

        /// <summary>Every .tif in a folder.</summary>
        public static GeoElevationSource FromFolder(string folder) =>
            new GeoElevationSource(Directory.GetFiles(folder, "*.tif"));

        public IReadOnlyList<GeoTiff> Tiles => m_Tiles;

        public static double2 ToGeographic(in MapDefinition map, float2 xz)
        {
            double lat = map.CentreLatitude + xz.y / MetresPerDegree;
            double lon = map.CentreLongitude + xz.x / (MetresPerDegree * Math.Cos(lat * Math.PI / 180.0));
            return new double2(lon, lat);
        }

        /// <summary>Whether the files cover the whole map (checked at its corners and edges).</summary>
        public bool Covers(in MapDefinition map)
        {
            for (int i = 0; i <= 8; i++)
            {
                for (int j = 0; j <= 8; j++)
                {
                    float2 p = map.Min + (map.Max - map.Min) * new float2(i / 8f, j / 8f);
                    double2 geo = ToGeographic(map, p);
                    if (Find(geo.x, geo.y) == null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public float HeightAt(in MapDefinition map, float2 xz)
        {
            double2 geo = ToGeographic(map, xz);
            GeoTiff tile = Find(geo.x, geo.y);
            if (tile == null)
            {
                return map.SeaLevel + SeaFloor;
            }

            float h = tile.Sample(geo.x, geo.y);
            if (float.IsNaN(h) || h <= WaterAtOrBelow)
            {
                return map.SeaLevel + SeaFloor;
            }

            return map.SeaLevel + h;
        }

        public void FillTile(in MapDefinition map, TileKey key, float[] heights)
        {
            int step = 1 << key.Level;
            for (int j = 0; j < HeightTile.Size; j++)
            {
                int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, map.SamplesZ - 1);
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    int gi = math.min(((key.X << HeightTile.Shift) + i) * step, map.SamplesX - 1);
                    float2 xz = map.Min + new float2(gi, gj) * map.CellSize;
                    heights[(j << HeightTile.Shift) + i] = HeightAt(map, xz);
                }
            }
        }

        GeoTiff Find(double lon, double lat)
        {
            if (m_LastHit != null && m_LastHit.Covers(lon, lat))
            {
                return m_LastHit;
            }

            foreach (GeoTiff tile in m_Tiles)
            {
                if (tile.Covers(lon, lat))
                {
                    m_LastHit = tile;
                    return tile;
                }
            }

            return null;
        }

        public void Dispose()
        {
            foreach (GeoTiff tile in m_Tiles)
            {
                tile.Dispose();
            }

            m_Tiles.Clear();
        }
    }

    /// <summary>
    /// Layer 0 and water for an imported map: real elevation with OpenStreetMap
    /// water carved into it. Both are computed together per tile and the water
    /// is kept for the matching water request.
    /// </summary>
    public sealed class ImportedTerrain : IHeightSource, IWaterSource
    {
        readonly IElevation m_Elevation;
        readonly WaterFeatures m_Water;
        TileKey m_LastKey = new TileKey(-1, 0, 0);
        readonly float[] m_LastWater = new float[HeightTile.Size * HeightTile.Size];

        public ImportedTerrain(IElevation elevation, WaterFeatures water)
        {
            m_Elevation = elevation;
            m_Water = water;
        }

        public void FillTile(in MapDefinition map, TileKey key, float[] heights)
        {
            int step = 1 << key.Level;
            float spacing = map.CellSize * step;
            float2 origin = map.Min + new float2(key.X, key.Z) * HeightTile.Size * spacing;
            MapDefinition m = map;

            float2 Position(int i, int j)
            {
                int gi = math.min(((key.X << HeightTile.Shift) + i) * step, m.SamplesX - 1);
                int gj = math.min(((key.Z << HeightTile.Shift) + j) * step, m.SamplesZ - 1);
                return m.Min + new float2(gi, gj) * m.CellSize;
            }

            for (int j = 0; j < HeightTile.Size; j++)
            {
                for (int i = 0; i < HeightTile.Size; i++)
                {
                    heights[(j << HeightTile.Shift) + i] = m_Elevation.HeightAt(map, Position(i, j));
                }
            }

            if (m_Water != null)
            {
                m_Water.FillTile(origin, spacing, HeightTile.Size, heights, m_LastWater, Position, map.CellSize);
            }
            else
            {
                Array.Fill(m_LastWater, float.NaN);
            }

            for (int k = 0; k < heights.Length; k++)
            {
                if (float.IsNaN(m_LastWater[k]) && heights[k] < map.SeaLevel)
                {
                    m_LastWater[k] = map.SeaLevel;
                }
            }

            m_LastKey = key;
        }

        public void FillTile(TerrainMap map, TileKey key, float[] surface)
        {
            if (!m_LastKey.Equals(key))
            {
                FillTile(map.Definition, key, new float[surface.Length]);
            }

            Array.Copy(m_LastWater, surface, surface.Length);
        }

        public void Dispose()
        {
            (m_Elevation as IDisposable)?.Dispose();
        }
    }

    /// <summary>Turns real elevation data (and optionally OpenStreetMap water) into a map folder.</summary>
    public static class MapImporter
    {
        public const string CopernicusAttribution =
            "Elevation: Copernicus DEM GLO-30. Produced using Copernicus WorldDEM-30 " +
            "(c) DLR e.V. 2010-2014 and (c) Airbus Defence and Space GmbH 2014-2018 provided under " +
            "COPERNICUS by the European Union and ESA; all rights reserved.";

        /// <summary>
        /// Cuts a width x length metre rectangle centred on (latitude, longitude)
        /// out of the elevation files, carves in the water from an OSM file if
        /// one is given, and writes it as a map with every pyramid level.
        /// </summary>
        public static string Import(string elevationFolder, string outputFolder, string name,
            double latitude, double longitude, float width, float length, float cellSize = 8f,
            Action<float> progress = null, string osmWaterFile = null, string osmLandUseFile = null) =>
            Import(Directory.GetFiles(elevationFolder, "*.tif"), outputFolder, name, latitude, longitude, width, length,
                cellSize, progress, osmWaterFile, osmLandUseFile);

        /// <summary>The same, from a list of elevation files.</summary>
        public static string Import(IEnumerable<string> elevationFiles, string outputFolder, string name,
            double latitude, double longitude, float width, float length, float cellSize = 8f,
            Action<float> progress = null, string osmWaterFile = null, string osmLandUseFile = null)
        {
            MapDefinition definition = MapDefinition.Create(width, length, cellSize);
            definition.CentreLatitude = latitude;
            definition.CentreLongitude = longitude;

            var elevation = new GeoElevationSource(elevationFiles);
            if (!elevation.Covers(definition))
            {
                UnityEngine.Debug.LogWarning($"OpenSkylines: the elevation files do not cover all of '{name}'; the gaps become sea.");
            }

            WaterFeatures water = null;
            string attribution = CopernicusAttribution;
            if (osmWaterFile != null)
            {
                water = WaterFeatures.LoadOsm(osmWaterFile, definition);
                water.ComputeLevels(elevation, definition);
                attribution += " " + WaterFeatures.Attribution;
                UnityEngine.Debug.Log($"OpenSkylines: {water.Lines.Count} rivers and streams, {water.Areas.Count} lakes and other water areas");
            }

            using var terrain = new ImportedTerrain(elevation, water);
            MapStorage.WriteTiles(outputFolder, name, definition, terrain, attribution, progress, terrain);
            if (water != null)
            {
                MapStorage.WriteWaterLines(outputFolder, water.Lines);
            }

            if (osmLandUseFile != null)
            {
                // The first land-use plan, from what the land is used for today.
                var landUse = LandUseFeatures.LoadOsm(osmLandUseFile, definition);
                UnityEngine.Debug.Log($"OpenSkylines: {landUse.AreaCount} land-use areas");
                using var plan = new Layers.CategoryLayer(Layers.LandUsePlan.LayerName, definition, Layers.LandUsePlan.CellFactor, landUse);
                MapStorage.WriteCategoryLayer(outputFolder, plan, LandUseFeatures.Attribution);
            }
            return outputFolder;
        }
    }
}
