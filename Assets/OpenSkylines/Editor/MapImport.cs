using System;
using System.Globalization;
using System.IO;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Import;
using UnityEditor;
using UnityEngine;

namespace OpenSkylines.Editor
{
    /// <summary>
    /// Imports real elevation data into a map folder.
    ///
    /// Menu: OpenSkylines > Maps > Import Elevation Data... asks for the folder of
    /// GeoTIFFs and imports with the settings below.
    ///
    /// Batch:
    ///   Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.MapImport.ImportBatch
    ///     -osimport-dem   folder of .tif files (e.g. Copernicus GLO-30 tiles); leave out to download
    ///                     elevation and OpenStreetMap water automatically (cached)
    ///     -osimport-out   output map folder
    ///     -osimport-name  "Lisbon"
    ///     -osimport-centre 38.72,-9.14      latitude,longitude
    ///     -osimport-size   40000,30000      width,length in metres
    ///     -osimport-cell   8                metres between samples (optional)
    ///     -osimport-osm    file.osm         OpenStreetMap water to carve in (optional; Overpass XML with geometry)
    ///     -osimport-landuse file.osm        OpenStreetMap land use to seed the land-use plan and the geology hints (optional)
    ///     -osimport-boundary file.osm       OpenStreetMap administrative boundaries for the municipality and its
    ///                                       neighbours (optional; Overpass XML with geometry, see AdminBoundaries.OverpassQuery)
    ///     -osimport-buildings a.osm,b.osm   OpenStreetMap buildings to stand on the map in a new game (optional;
    ///                                       Overpass XML with geometry, see OsmBuildings.OverpassQuery)
    ///     -osimport-plots a.osm,b.json      land parcels to lay plots on (optional; OSM files from RealPlots.OverpassQuery,
    ///                                       or cadastre GeoJSON such as an Etalab cadastre-*-parcelles.json)
    ///     -osimport-plots-licence "Plots: ..." the attribution the cadastre's licence asks for (optional)
    ///     -osimport-tide   3.6             spring tide range in metres (optional; by default the
    ///                                       tide comes from the shipped EOT20 table for the nearest coast)
    /// </summary>
    public static class MapImport
    {
        [MenuItem("OpenSkylines/Maps/Import Elevation Data (Lisbon 40 x 30 km)...")]
        static void ImportFromMenu()
        {
            string dem = EditorUtility.OpenFolderPanel("Folder with elevation GeoTIFFs", "", "");
            if (string.IsNullOrEmpty(dem))
            {
                return;
            }

            string output = Path.Combine(MapStorage.DefaultMapsFolder, "Lisbon");
            try
            {
                MapImporter.Import(dem, output, "Lisbon", 38.72, -9.14, 40_000f, 30_000f, 8f,
                    p => EditorUtility.DisplayProgressBar("Importing map", "Writing terrain tiles", p));
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Debug.Log($"OpenSkylines: map written to {output}. Open it with -osmap \"{output}\".");
            EditorUtility.RevealInFinder(output);
        }

        public static void ImportBatch()
        {
            try
            {
                string dem = Arg("-osimport-dem");
                string output = Arg("-osimport-out") ?? throw new ArgumentException("-osimport-out is required");
                string name = Arg("-osimport-name") ?? Path.GetFileName(output);
                double[] centre = Numbers(Arg("-osimport-centre") ?? throw new ArgumentException("-osimport-centre is required"));
                double[] size = Numbers(Arg("-osimport-size") ?? "40000,30000");
                float cell = (float)Numbers(Arg("-osimport-cell") ?? "8")[0];

                var watch = System.Diagnostics.Stopwatch.StartNew();
                int lastPercent = -10;
                string osm = Arg("-osimport-osm");
                float? tide = Arg("-osimport-tide") != null ? (float)Numbers(Arg("-osimport-tide"))[0] : (float?)null;
                if (dem == null)
                {
                    // No local data: download what the place needs (cached) and build.
                    var builder = new RealMapBuilder(Path.Combine(MapStorage.DefaultMapsFolder, "..", "Cache"));
                    builder.Status += message => Debug.Log("OpenSkylines: " + message);
                    builder.Build(name, centre[0], centre[1], (float)size[0], (float)size[1], output, cell, tideRange: tide);
                    Debug.Log($"OpenSkylines: imported '{name}' to {output} in {watch.Elapsed.TotalSeconds:0.0} s");
                    return;
                }

                MapImporter.Import(dem, output, name, centre[0], centre[1], (float)size[0], (float)size[1], cell, p =>
                {
                    int percent = (int)(p * 100f);
                    if (percent >= lastPercent + 10)
                    {
                        lastPercent = percent;
                        Debug.Log($"OpenSkylines: import {percent}%");
                    }
                }, osm, Arg("-osimport-landuse"), tide, Arg("-osimport-boundary"));
                if (Arg("-osimport-buildings") is string buildings)
                {
                    var definition = Core.Terrain.MapDefinition.Create((float)size[0], (float)size[1], cell);
                    int count = Core.Terrain.Import.OsmBuildings.Convert(buildings.Split(','), output, centre[0], centre[1],
                        definition.Min.x, definition.Min.y, definition.Max.x, definition.Max.y);
                    Debug.Log($"OpenSkylines: {count} buildings");
                }

                if (Arg("-osimport-plots") is string plots)
                {
                    var definition = Core.Terrain.MapDefinition.Create((float)size[0], (float)size[1], cell);
                    int count = Core.Terrain.Import.RealPlots.Convert(plots.Split(','), output, centre[0], centre[1],
                        definition.Min.x, definition.Min.y, definition.Max.x, definition.Max.y, Arg("-osimport-plots-licence") is string licence ? new[] { licence } : null);
                    Debug.Log($"OpenSkylines: {count} plots");
                }

                Debug.Log($"OpenSkylines: imported '{name}' to {output} in {watch.Elapsed.TotalSeconds:0.0} s");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorApplication.Exit(1);
            }
        }

        static string Arg(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static double[] Numbers(string text) =>
            Array.ConvertAll(text.Split(','), s => double.Parse(s, CultureInfo.InvariantCulture));
    }
}
