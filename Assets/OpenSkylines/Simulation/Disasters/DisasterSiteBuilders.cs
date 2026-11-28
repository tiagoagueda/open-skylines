using System;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Disasters
{
    /// <summary>
    /// The built-in map features of <see cref="DisasterSite"/> (docs/design/DISASTERS.md
    /// "Map features"): coast and steep slopes from the terrain on a coarse
    /// grid, river reaches by flow, finished dams by the water they hold, and
    /// people where the city has buildings. All from saved state, in a fixed order.
    /// </summary>
    public static class DisasterSiteBuilders
    {
        /// <summary>Cells a side of the coarse grid the terrain features are found on.</summary>
        public const int Grid = 48;

        /// <summary>Grade above which a cell counts as a steep slope (25 %).</summary>
        public const float SteepGrade = 0.25f;

        /// <summary>Whether the city has any building (set by <see cref="DisasterSystem"/> each step).</summary>
        public static bool HasBuildings;

        /// <summary>Registers the built-in builders (idempotent).</summary>
        public static void Register()
        {
            DisasterSite.RegisterBuilder("core.terrain", Terrain);
            DisasterSite.RegisterBuilder("core.rivers", Rivers);
            DisasterSite.RegisterBuilder("core.dams", Dams);
            DisasterSite.RegisterBuilder("core.people", People);
        }

        /// <summary>Coast (land beside sea) and steep slopes, on a <see cref="Grid"/>² grid of the map.</summary>
        static void Terrain(DisasterSite site)
        {
            TerrainMap map = MapSession.Current;
            if (map == null) return;
            float sea = map.Definition.SeaLevel;
            float w = site.MaxX - site.MinX, l = site.MaxZ - site.MinZ;
            if (!(w > 0) || !(l > 0)) return;
            float dx = w / Grid, dz = l / Grid;
            var h = new float[Grid + 1, Grid + 1];
            for (int i = 0; i <= Grid; i++)
            {
                for (int j = 0; j <= Grid; j++) h[i, j] = map.HeightAt(new float2(site.MinX + i * dx, site.MinZ + j * dz));
            }

            const float probe = 16f;
            for (int i = 0; i <= Grid; i++)
            {
                for (int j = 0; j <= Grid; j++)
                {
                    float x = site.MinX + i * dx, z = site.MinZ + j * dz;
                    if (h[i, j] < sea) continue;
                    bool coast = (i > 0 && h[i - 1, j] < sea) || (i < Grid && h[i + 1, j] < sea) || (j > 0 && h[i, j - 1] < sea) || (j < Grid && h[i, j + 1] < sea);
                    if (coast) site.Add(DisasterFeatures.Coast, x, z, 1f);

                    float gx = Math.Abs(map.HeightAt(new float2(x + probe, z)) - h[i, j]) / probe;
                    float gz = Math.Abs(map.HeightAt(new float2(x, z + probe)) - h[i, j]) / probe;
                    float grade = Math.Max(gx, gz);
                    if (grade > SteepGrade) site.Add(DisasterFeatures.Slope, x, z, grade);
                }
            }
        }

        /// <summary>Each river reach at its middle, weighted by its mean flow.</summary>
        static void Rivers(DisasterSite site)
        {
            RiverFlow flow = RiverFlowSession.Current;
            if (flow == null) return;
            foreach (RiverReach r in flow.Reaches)
            {
                double m3s = r.YearlyMeanM3s;
                if (double.IsNaN(m3s) || m3s <= 0) m3s = 0.1;
                site.Add(DisasterFeatures.River, (r.StartX + r.EndX) * 0.5f, (r.StartZ + r.EndZ) * 0.5f, (float)Math.Min(1e6, m3s), r.Index);
            }
        }

        /// <summary>Finished dams at their wall, weighted by the water they hold (millions of m³, at least 1).</summary>
        static void Dams(DisasterSite site)
        {
            DamWorks works = DamSession.Current;
            if (works == null) return;
            foreach (Dam d in works.Dams)
            {
                if (!d.Built || d.Xs == null || d.Xs.Length == 0) continue;
                float x = 0, z = 0;
                for (int k = 0; k < d.Xs.Length; k++)
                {
                    x += d.Xs[k];
                    z += d.Zs[k];
                }

                site.Add(DisasterFeatures.Dam, x / d.Xs.Length, z / d.Xs.Length, (float)Math.Max(1d, d.VolumeM3 / 1e6), d.Id);
            }
        }

        /// <summary>The map's centre while the city has buildings (an epidemic adds its own).</summary>
        static void People(DisasterSite site)
        {
            if (!HasBuildings) return;
            site.Add(DisasterFeatures.People, (site.MinX + site.MaxX) * 0.5f, (site.MinZ + site.MaxZ) * 0.5f, 1f);
        }
    }
}
