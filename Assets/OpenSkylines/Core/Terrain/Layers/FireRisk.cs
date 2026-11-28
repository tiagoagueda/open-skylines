using System;
using System.Collections.Generic;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>How dangerous the weather makes fire today (<see cref="FireRisk.ClassOf"/>), as fire services rate it.</summary>
    public enum FireDanger : byte
    {
        Low,
        Moderate,
        High,
        VeryHigh,
        Extreme,
    }

    /// <summary>
    /// Fire spread risk (issue #125): how readily fire carries through each
    /// patch of ground, from what grows there and how close the buildings
    /// stand. Two derived number layers, 16 m cells, 0 to 1:
    /// <list type="bullet">
    /// <item><see cref="FuelLayer"/> (<c>fire-fuel</c>): the vegetation that
    /// burns: tree canopy (<see cref="TreeFuel"/>) and other green ground
    /// (<see cref="GrassFuel"/>), less the ground roofs and roads seal (they
    /// are firebreaks). What a wildfire (#347, <c>Services.Wildfires</c>)
    /// spreads through; it counts its own burnt ground on top.</item>
    /// <item><see cref="LayerName"/> (<c>fire-risk</c>): the fuel, less what a
    /// wildfire burnt and has not grown back, combined with the
    /// density of buildings round the cell (roofs over ground in the 48 m
    /// square round it: buildings wall to wall carry fire roof to roof): the
    /// map mode, and what building fires read
    /// (<see cref="SpreadExtraPercent"/>: a fire next door catches more easily).</item>
    /// </list>
    /// The weather is not in the layers: <see cref="Danger(in WeatherState, float)"/>
    /// gives today's danger (heat, dry air, wind, dry ground, drought), which
    /// scales how fast a wildfire runs. Plain C#: inputs come in as data, so it
    /// runs in .NET tests; <c>FireRiskSession</c> (Simulation) gathers them.
    /// Deterministic: roofs and roads sorted by position before they are
    /// counted, coverage on a fixed grid of points, only + - x /.
    /// See docs/design/LAYERS.md "Fire spread risk".
    /// </summary>
    public static class FireRisk
    {
        public const string LayerName = "fire-risk";
        public const string FuelLayer = "fire-fuel";
        public const float CellMetres = 16f;

        /// <summary>Fuel of a cell wholly under tree canopy (litter, shrubs, crowns: the most).</summary>
        public const float TreeFuel = 1f;

        /// <summary>Fuel of a cell wholly green without trees: grass, crops, gardens (quick to catch, little to burn).</summary>
        public const float GrassFuel = 0.6f;

        /// <summary>Risk of buildings wall to wall, without any vegetation (roofs, timber, contents).</summary>
        public const float DensityWeight = 0.7f;

        /// <summary>Share of the ground under roofs at which the buildings count as wall to wall.</summary>
        public const float DenseRoofShare = 0.5f;

        /// <summary>Below this the cell holds nothing that carries fire.</summary>
        public const float Negligible = 0.01f;

        /// <summary>The fire spread risk layer of a map (made empty when missing). Always ask through this, so the settings agree.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, 0f, 0f, 1f, 1e-3f);

        /// <summary>The vegetation fuel layer of a map (made empty when missing).</summary>
        public static NumberLayer Fuel(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(FuelLayer, NumberLayerKind.Derived, CellMetres, 0f, 0f, 1f, 1e-3f);

        /// <summary>The wildfires' layer, for the map mode (#347): 1 where one burns, burnt ground up to 0.5 while it grows back. Derived from the saved fires.</summary>
        public const string WildfireLayer = "wildfire";

        /// <summary>The wildfires' layer of a map (made empty when missing), on the fuel layer's cells.</summary>
        public static NumberLayer Wildfire(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(WildfireLayer, NumberLayerKind.Derived, CellMetres, 0f, 0f, 1f, 1e-3f);

        /// <summary>Fuel of ground with this tree canopy and green share (green never below canopy), 0 to 1.</summary>
        public static float FuelOf(float trees, float green)
        {
            trees = Clamp(trees, 0f, 1f);
            green = Clamp(green, trees, 1f);
            return Math.Min(1f, TreeFuel * trees + GrassFuel * (green - trees));
        }

        /// <summary>The risk of a cell from its fuel and its roof share nearby: either carries fire (1 - (1 - fuel)(1 - density)).</summary>
        public static float Combine(float fuel, float roofShareNearby)
        {
            float density = DensityWeight * Math.Min(1f, Clamp(roofShareNearby, 0f, 1f) / DenseRoofShare);
            float v = 1f - (1f - Clamp(fuel, 0f, 1f)) * (1f - density);
            return v > Negligible ? Math.Min(1f, v) : 0f;
        }

        /// <summary>Extra chance, per cent, that a building fire spreads to a building where the risk is this (0 to 100).</summary>
        public static int SpreadExtraPercent(float risk) => (int)Math.Round(Clamp(risk, 0f, 1f) * 100f);

        /// <summary>
        /// Rebuilds both layers from scratch. <paramref name="treeCover"/> and
        /// <paramref name="greenSpace"/> are the map's layers (#115; null for
        /// none), <paramref name="roofs"/> the buildings' footprints,
        /// <paramref name="breaks"/> the other sealed ground (roads on the
        /// ground), <paramref name="isWater"/> whether a world point is water
        /// (null for none), <paramref name="fuelLeft"/> the share of the fuel
        /// a wildfire left at a point, 0 to 1 (null: all of it), counted in the
        /// risk only (the fuel layer is the vegetation as it grows). Roofs and
        /// breaks may come in any order: they are sorted first.
        /// </summary>
        public static void Rebuild(
            NumberLayer risk, NumberLayer fuel, NumberLayer treeCover, NumberLayer greenSpace,
            IReadOnlyList<HeatIsland.Surface> roofs, IReadOnlyList<HeatIsland.Surface> breaks,
            Func<float, float, bool> isWater, Func<float, float, float> fuelLeft)
        {
            if (risk == null) throw new ArgumentNullException(nameof(risk));
            if (fuel == null) throw new ArgumentNullException(nameof(fuel));
            HeatIsland.Surface[] roofList = Sorted(roofs);
            HeatIsland.Surface[] breakList = Sorted(breaks);
            bool green = (treeCover != null && !treeCover.IsEmpty) || (greenSpace != null && !greenSpace.IsEmpty);
            if (!green && roofList.Length == 0)
            {
                risk.Clear();
                fuel.Clear();
                return;
            }

            // Roof share of each cell, then the share sealed by roofs and roads.
            NumberLayer roofShare = Scratch(risk, "fire-risk.roofs");
            foreach (HeatIsland.Surface s in roofList) HeatIsland.Stamp(roofShare, s);
            roofShare.Flush();
            NumberLayer sealedShare = Scratch(risk, "fire-risk.sealed");
            sealedShare.CopyFrom(roofShare);
            foreach (HeatIsland.Surface s in breakList) HeatIsland.Stamp(sealedShare, s);
            sealedShare.Flush();

            float half = fuel.CellSize * 0.5f;
            if (!green)
            {
                fuel.Clear();
            }
            else
            {
                fuel.Fill((x, z) =>
                {
                    if (isWater != null && isWater(x, z)) return 0f;
                    // Areas a hair inside the cell, so each finer cell counts in one.
                    var area = new LayerArea(x - half, z - half, x + half - 0.01f, z + half - 0.01f);
                    float trees = treeCover != null && !treeCover.IsEmpty ? Math.Min(1f, treeCover.Mean(area)) : 0f;
                    float greenShare = greenSpace != null && !greenSpace.IsEmpty ? Math.Min(1f, greenSpace.Mean(area)) : 0f;
                    float v = FuelOf(trees, Math.Max(trees, greenShare));
                    if (!(v > Negligible)) return 0f;
                    v *= 1f - Math.Min(1f, sealedShare.Nearest(x, z));
                    return v > Negligible ? v : 0f;
                });
            }

            risk.Fill((x, z) =>
            {
                if (isWater != null && isWater(x, z)) return 0f;
                float f = fuel.Nearest(x, z);
                if (f > 0f && fuelLeft != null) f *= Clamp(fuelLeft(x, z), 0f, 1f);
                float nearby = roofList.Length == 0 ? 0f : NeighbourhoodMean(roofShare, x, z);
                return Combine(f, nearby);
            });
        }

        /// <summary>The mean of a layer over the cell nearest a point and its eight neighbours (the 48 m square round it).</summary>
        static float NeighbourhoodMean(NumberLayer layer, float x, float z)
        {
            layer.CellOf(x, z, out int i, out int j);
            float sum = 0f;
            for (int b = -1; b <= 1; b++)
            {
                for (int a = -1; a <= 1; a++) sum += layer.Get(i + a, j + b);
            }

            return sum / 9f;
        }

        // ---------- The weather's part ----------

        /// <summary>
        /// Fire danger today, 0 (soaked, frozen) to 1 (extreme): heat (from
        /// 5 °C, the whole at 35), dry air (from 90 % humidity, the whole at
        /// 20 %) and wind (the whole at 15 m/s) make the base; wet ground or a
        /// day's rain damp it (most at 10 mm), rain falling now all but stops
        /// it, lying snow stops it; <paramref name="drought"/> (0 to 1, the
        /// drought's strength, issue #351) dries the fuel and closes half the
        /// gap to 1 at its worst.
        /// </summary>
        public static float Danger(float temperature, float humidity, float windSpeed, float groundWetness, float recentRainMm,
            float rainingMmPerHour, float snowWater, float drought)
        {
            if (snowWater > 1f) return 0f;
            float heat = Clamp((temperature - 5f) / 30f, 0f, 1f);
            float dryAir = Clamp((0.9f - humidity) / 0.7f, 0f, 1f);
            float windy = Clamp(windSpeed / 15f, 0f, 1f);
            float d = 0.4f * heat + 0.4f * dryAir + 0.2f * windy;
            float moisture = Math.Max(Clamp(groundWetness, 0f, 1f), Clamp(recentRainMm / 10f, 0f, 1f));
            d *= 1f - 0.9f * moisture;
            d += (1f - d) * 0.5f * Clamp(drought, 0f, 1f);
            if (rainingMmPerHour > 0.5f) d *= 0.1f;
            return Clamp(d, 0f, 1f);
        }

        /// <summary><see cref="Danger(float, float, float, float, float, float, float, float)"/> of a weather state (rain counted only as rain, not snow).</summary>
        public static float Danger(in WeatherState w, float drought) =>
            Danger(w.Temperature, w.Humidity, w.WindSpeed, w.GroundWetness, w.RecentPrecipitation,
                w.PrecipitationKind == PrecipitationKind.Rain || w.PrecipitationKind == PrecipitationKind.Sleet ? w.PrecipitationRate : 0f,
                w.SnowWater, drought);

        /// <summary>The rating of a danger: low below 0.2, moderate, high from 0.4, very high from 0.6, extreme from 0.8.</summary>
        public static FireDanger ClassOf(float danger) =>
            danger >= 0.8f ? FireDanger.Extreme : danger >= 0.6f ? FireDanger.VeryHigh : danger >= 0.4f ? FireDanger.High
            : danger >= 0.2f ? FireDanger.Moderate : FireDanger.Low;

        /// <summary>A working layer over the same cells as <paramref name="like"/>.</summary>
        static NumberLayer Scratch(NumberLayer like, string name)
        {
            float mapCell = like.CellShift >= 0 ? like.CellSize / (1 << like.CellShift) : like.CellSize * (1 << -like.CellShift);
            return new NumberLayer(name, NumberLayerKind.Derived, like.OriginX, like.OriginZ, like.Width, like.Length, mapCell, like.CellShift, 0f, 0f, 1f, 1e-4f);
        }

        static HeatIsland.Surface[] Sorted(IReadOnlyList<HeatIsland.Surface> list)
        {
            if (list == null || list.Count == 0) return Array.Empty<HeatIsland.Surface>();
            var a = new HeatIsland.Surface[list.Count];
            for (int k = 0; k < a.Length; k++) a[k] = list[k];
            Array.Sort(a, (p, q) =>
            {
                int c = p.X.CompareTo(q.X);
                if (c == 0) c = p.Z.CompareTo(q.Z);
                if (c == 0) c = p.ForwardX.CompareTo(q.ForwardX);
                if (c == 0) c = p.ForwardZ.CompareTo(q.ForwardZ);
                if (c == 0) c = p.HalfWidth.CompareTo(q.HalfWidth);
                if (c == 0) c = p.HalfDepth.CompareTo(q.HalfDepth);
                if (c == 0) c = p.Share.CompareTo(q.Share);
                return c;
            });
            return a;
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
