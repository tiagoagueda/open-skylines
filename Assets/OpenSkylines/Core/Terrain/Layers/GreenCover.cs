using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Tree cover and green space (issue #115): two derived number layers
    /// worked out from the land cover (the land-use plan, seeded on real maps
    /// from OpenStreetMap's woods, parks and fields) and from the trees and
    /// green props placed in the city. Read by the heat island (#116), land
    /// value (#109) and wellbeing (#126); see docs/design/LAYERS.md.
    /// <list type="bullet">
    /// <item><see cref="TreeCoverLayer"/> (<c>tree-cover</c>, 8 m cells): the share of
    /// the ground under tree canopy, 0 to 1.</item>
    /// <item><see cref="GreenSpaceLayer"/> (<c>green-space</c>, 16 m cells): the share of
    /// the ground that is vegetated (grass, beds, fields, woods, and the
    /// canopy over them), 0 to 1. Never less than the tree cover there.</item>
    /// </list>
    /// Plain C#: the inputs come in as data, so it runs in .NET tests;
    /// <c>GreenCoverSession</c> (Simulation) gathers them and rebuilds the
    /// layers whenever they change. Deterministic: sources in the caller's
    /// order (placed assets by id), coverage by a fixed 4x4 sample grid per
    /// cell, rotation by a series using only + and x.
    /// </summary>
    public static class GreenCover
    {
        public const string TreeCoverLayer = "tree-cover";
        public const string GreenSpaceLayer = "green-space";
        public const float TreeCoverCellMetres = 8f;
        public const float GreenSpaceCellMetres = 16f;

        /// <summary>The tree cover layer of a map (made empty when missing). Always ask through this, so the settings agree.</summary>
        public static NumberLayer TreeCover(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(TreeCoverLayer, NumberLayerKind.Derived, TreeCoverCellMetres, 0f, 0f, 1f, 1e-3f);

        /// <summary>The green space layer of a map (made empty when missing).</summary>
        public static NumberLayer GreenSpace(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(GreenSpaceLayer, NumberLayerKind.Derived, GreenSpaceCellMetres, 0f, 0f, 1f, 1e-3f);

        // Land-use plan classes (OpenSkylines.Core.Terrain.Layers.LandUse, part of
        // the save format, so stable). Repeated here because LandUse.cs needs Unity.
        const byte Agricultural = 5, Natural = 6, Protected = 7, Park = 8;

        /// <summary>Canopy share of land of a land-use class with no trees placed on it: woods and heath, reserves, parks.</summary>
        public static float LandTreeCover(byte landUse) => landUse switch
        {
            Natural => 0.45f,
            Protected => 0.55f,
            Park => 0.25f,
            Agricultural => 0.05f,
            _ => 0f,
        };

        /// <summary>Vegetated share of land of a land-use class.</summary>
        public static float LandGreenSpace(byte landUse) => landUse switch
        {
            Natural => 0.9f,
            Protected => 0.95f,
            Park => 0.85f,
            Agricultural => 0.6f,
            _ => 0f,
        };

        /// <summary>Shape of a placed source on the ground.</summary>
        public enum Shape : byte
        {
            /// <summary>The ellipse inside the footprint: a tree's crown, a row of cypresses.</summary>
            Ellipse,
            /// <summary>The whole footprint: a pitch, an allotment, a hedge.</summary>
            Rectangle,
        }

        /// <summary>One tree or green prop: its centre, footprint (width along its own X, depth along Z), heading and how green it is.</summary>
        public readonly struct Source
        {
            public readonly float X, Z, Width, Depth, YawDegrees, Share;
            public readonly Shape Shape;

            public Source(float x, float z, float width, float depth, float yawDegrees, float share, Shape shape)
            {
                X = x;
                Z = z;
                Width = width;
                Depth = depth;
                YawDegrees = yawDegrees;
                Share = share;
                Shape = shape;
            }
        }

        /// <summary>
        /// Whether a placed asset is a tree: a prop whose id or icon says so
        /// ("tree-lime", "palm", icon "trees"). Mods name theirs the same way.
        /// </summary>
        public static bool IsTree(AssetDefinition d)
        {
            if (d == null || d.Type != BuildingType.Prop) return false;
            string id = d.Id ?? string.Empty;
            string icon = d.Icon ?? string.Empty;
            return id.Contains("tree") || id.Contains("palm") || icon.StartsWith("tree", StringComparison.Ordinal) || icon == "palmtree";
        }

        /// <summary>
        /// Vegetated share of a green prop's footprint (0 for one that is not):
        /// allotments, gardens, lawns, grass pitches, hedges and planters.
        /// Trees are not green props; their canopy counts through the tree cover.
        /// </summary>
        public static float GreenShareOf(AssetDefinition d)
        {
            if (d == null || d.Type != BuildingType.Prop || IsTree(d)) return 0f;
            string id = d.Id ?? string.Empty;
            if (id.Contains("allotment") || id.Contains("garden") || id.Contains("lawn") || id.Contains("meadow") || id.Contains("grass") || id.Contains("hedge")) return 1f;
            if (id.Contains("plaza-planter")) return 0.3f;
            if (id.Contains("planter")) return 1f;
            if (id.Contains("five-a-side")) return 0.5f; // often artificial turf
            if (id.Contains("pitch")) return 1f;
            if (id.Contains("playground")) return 0.3f;
            string icon = d.Icon ?? string.Empty;
            return icon == "sprout" || icon == "flower" || icon == "leaf" ? 1f : 0f;
        }

        /// <summary>The source a placed tree or green prop makes, or null when it is neither.</summary>
        public static Source? SourceOf(AssetDefinition d, float x, float z, float yawDegrees)
        {
            if (d == null) return null;
            float w = (float)Math.Max(0.5, d.WidthMetres);
            float depth = (float)Math.Max(0.5, d.DepthMetres);
            if (IsTree(d)) return new Source(x, z, w, depth, yawDegrees, 1f, Shape.Ellipse);
            float share = GreenShareOf(d);
            return share > 0f ? new Source(x, z, w, depth, yawDegrees, share, Shape.Rectangle) : (Source?)null;
        }

        /// <summary>
        /// The source a public service building makes (a park, a square, a
        /// playground: issue #294): its asset's whole footprint, green by the
        /// per cent its type declares (the <c>green-space</c> effect,
        /// <c>ServiceEffects.GreenSpace</c>); a type that declares none counts
        /// as its asset would placed as a prop (<see cref="SourceOf"/>).
        /// </summary>
        public static Source? ServiceSource(AssetDefinition d, float x, float z, float yawDegrees, int greenSpacePercent)
        {
            if (d == null) return null;
            if (greenSpacePercent <= 0) return SourceOf(d, x, z, yawDegrees);
            float w = (float)Math.Max(0.5, d.WidthMetres);
            float depth = (float)Math.Max(0.5, d.DepthMetres);
            return new Source(x, z, w, depth, yawDegrees, Math.Min(100, greenSpacePercent) / 100f, Shape.Rectangle);
        }

        /// <summary>
        /// Rebuilds both layers from scratch: the land cover first
        /// (<paramref name="landUseAt"/>: the land-use class at a world point;
        /// null for none), then each tree's canopy and each green prop added on
        /// top (overlaps summed, capped at the whole cell). Green space is the
        /// land's green share, at least the mean tree cover of its cell, plus
        /// the green props. Sources in a fixed order (placed assets by id).
        /// <paramref name="standCanopyAt"/> (issue #311): the canopy of the forest
        /// stand at a point, or below 0 where there is none; on natural and
        /// protected land it stands in for the class's default, so the cover
        /// follows the trees as they grow and are felled. Null: the defaults.
        /// </summary>
        public static void Rebuild(NumberLayer treeCover, NumberLayer greenSpace, Func<float, float, byte> landUseAt, IReadOnlyList<Source> sources,
            Func<float, float, float> standCanopyAt = null)
        {
            if (treeCover == null) throw new ArgumentNullException(nameof(treeCover));
            if (greenSpace == null) throw new ArgumentNullException(nameof(greenSpace));
            sources ??= Array.Empty<Source>();

            if (landUseAt != null) treeCover.Fill((x, z) => LandCanopy(landUseAt(x, z), x, z, standCanopyAt));
            else treeCover.Clear();
            for (int k = 0; k < sources.Count; k++)
            {
                if (sources[k].Shape == Shape.Ellipse) Stamp(treeCover, sources[k]);
            }

            treeCover.Flush();

            float half = greenSpace.CellSize * 0.5f;
            greenSpace.Fill((x, z) =>
            {
                float land = landUseAt != null ? LandGreenSpace(landUseAt(x, z)) : 0f;
                float trees = treeCover.IsEmpty ? 0f : treeCover.Mean(new LayerArea(x - half, z - half, x + half, z + half));
                return Math.Max(land, trees);
            });
            for (int k = 0; k < sources.Count; k++)
            {
                if (sources[k].Shape == Shape.Rectangle) Stamp(greenSpace, sources[k]);
            }

            greenSpace.Flush();
        }

        /// <summary>The canopy of land at a point: the forest stand's on natural and protected land where there is one, else the class's default.</summary>
        static float LandCanopy(byte landUse, float x, float z, Func<float, float, float> standCanopyAt)
        {
            if (standCanopyAt != null && (landUse == Natural || landUse == Protected))
            {
                float c = standCanopyAt(x, z);
                if (c >= 0f) return Math.Min(1f, c);
            }

            return LandTreeCover(landUse);
        }

        /// <summary>Samples per cell side: each cell's share of a footprint is counted on a 4x4 grid.</summary>
        const int Sub = 4;

        /// <summary>Adds a source's share of each cell it covers (counted on a fixed grid of points in the cell). Call <see cref="NumberLayer.Flush"/> after.</summary>
        public static void Stamp(NumberLayer layer, Source s)
        {
            if (!(s.Width > 0f) || !(s.Depth > 0f) || !(s.Share > 0f)) return;
            SinCosDegrees(s.YawDegrees, out float sin, out float cos);
            float hw = s.Width * 0.5f, hd = s.Depth * 0.5f;
            // Bounding radius of the footprint, whatever its heading.
            float reach = (float)Math.Sqrt(hw * hw + hd * hd);
            float cell = layer.CellSize;
            int i0 = Math.Max(0, (int)Math.Floor((s.X - reach - layer.OriginX) / cell - 0.5f));
            int j0 = Math.Max(0, (int)Math.Floor((s.Z - reach - layer.OriginZ) / cell - 0.5f));
            int i1 = Math.Min(layer.CellsX - 1, (int)Math.Ceiling((s.X + reach - layer.OriginX) / cell + 0.5f));
            int j1 = Math.Min(layer.CellsZ - 1, (int)Math.Ceiling((s.Z + reach - layer.OriginZ) / cell + 0.5f));
            float step = cell / Sub;
            float perPoint = s.Share / (Sub * Sub);
            for (int j = j0; j <= j1; j++)
            {
                float cz = layer.OriginZ + j * cell;
                for (int i = i0; i <= i1; i++)
                {
                    float cx = layer.OriginX + i * cell;
                    int inside = 0;
                    for (int b = 0; b < Sub; b++)
                    {
                        float dz = cz + (b + 0.5f) * step - cell * 0.5f - s.Z;
                        for (int a = 0; a < Sub; a++)
                        {
                            float dx = cx + (a + 0.5f) * step - cell * 0.5f - s.X;
                            // Into the source's own axes: yaw turns +Z (its front) clockwise towards +X.
                            float u = dx * cos - dz * sin;
                            float v = dx * sin + dz * cos;
                            if (s.Shape == Shape.Rectangle)
                            {
                                if (Math.Abs(u) <= hw && Math.Abs(v) <= hd) inside++;
                            }
                            else
                            {
                                float eu = u / hw, ev = v / hd;
                                if (eu * eu + ev * ev <= 1f) inside++;
                            }
                        }
                    }

                    if (inside > 0) layer.Add(i, j, inside * perPoint);
                }
            }
        }

        /// <summary>Sine and cosine of an angle in degrees by a Taylor series (only + and x, so the same bits everywhere).</summary>
        public static void SinCosDegrees(float degrees, out float sin, out float cos)
        {
            double d = degrees % 360.0;
            if (d < 0) d += 360.0;
            // Exact at the right angles, the usual headings.
            if (d == 0.0) { sin = 0f; cos = 1f; return; }
            if (d == 90.0) { sin = 1f; cos = 0f; return; }
            if (d == 180.0) { sin = 0f; cos = -1f; return; }
            if (d == 270.0) { sin = -1f; cos = 0f; return; }
            if (d > 180.0) d -= 360.0; // -180..180
            double x = d * (Math.PI / 180.0);
            double x2 = x * x;
            double s = 0, c = 0, ts = x, tc = 1;
            for (int n = 0; n < 14; n++)
            {
                s += ts;
                c += tc;
                ts = -ts * x2 / ((2 * n + 2) * (2 * n + 3));
                tc = -tc * x2 / ((2 * n + 1) * (2 * n + 2));
            }

            sin = (float)s;
            cos = (float)c;
        }
    }
}
