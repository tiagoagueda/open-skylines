using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Economy
{
    /// <summary>What a place offers, read where land value is worked out (<see cref="LandValue.Index"/>). NaN means the city has no such layer: neutral.</summary>
    public struct LandValueInputs
    {
        /// <summary>Walkability (issue #117 layer <c>walkability</c>: the share of daily needs within a walk), 0 to 1, 0.5 neutral; NaN when there is none (being in reach of a road is then enough).</summary>
        public float Accessibility;

        /// <summary>Services that make life better near here (quality and leisure points), 0 to 100.</summary>
        public float Amenity;

        /// <summary>Parks and open nature within a short walk, 0 to 1.</summary>
        public float Green;

        /// <summary>Open water within a short walk (a view of it), 0 to 1.</summary>
        public float Water;

        /// <summary>How far the place stands above its surroundings (a view), 0 to 1.</summary>
        public float View;

        /// <summary>Tree cover (issue #115 layer <c>tree-cover</c>), 0 to 1; NaN when there is none.</summary>
        public float TreeCover;

        /// <summary>Noise (issue #110 layer <c>noise</c>), dB; NaN when there is none.</summary>
        public float NoiseDb;

        /// <summary>Air pollution (issue #112 layer <c>air-pollution</c>), µg/m³ of fine particles above the background; NaN when there is none.</summary>
        public float AirMicrograms;

        /// <summary>Crime (issue #287 layer <c>crime</c>), index 0 to 100; NaN (or 0) when there is none.</summary>
        public float CrimeIndex;

        /// <summary>How short the city is of space, thousandths (<c>Redevelopment.DemandFromVacancy</c>); 500 is neutral.</summary>
        public int DemandPermille;

        public static LandValueInputs Neutral => new LandValueInputs
        {
            Accessibility = float.NaN, TreeCover = float.NaN, NoiseDb = float.NaN, AirMicrograms = float.NaN, CrimeIndex = float.NaN, DemandPermille = 500,
        };
    }

    /// <summary>A service building's pull on land values: its quality and leisure points, spread over its reach.</summary>
    public struct LandValueAmenity
    {
        public float X, Z, RadiusMetres, Points;
    }

    /// <summary>What the ground is at a point, for the views and walks land value counts.</summary>
    public enum LandValueGround : byte
    {
        Other = 0,
        Green = 1,
        Water = 2,
    }

    /// <summary>
    /// Everything a rebuild of the land value layer reads, gathered by the
    /// simulation (<c>Simulation/Zoning/LandValueSession.cs</c>). Lists are in
    /// a fixed order (amenities by building id), so a rebuild is deterministic.
    /// </summary>
    public sealed class LandValueSources
    {
        /// <summary>Points along every road, at most <see cref="LandValue.RoadStepMetres"/> apart: land within <see cref="LandValue.ReachMetres"/> of one has a value.</summary>
        public readonly List<(float X, float Z)> RoadPoints = new List<(float X, float Z)>();

        public readonly List<LandValueAmenity> Amenities = new List<LandValueAmenity>();

        /// <summary>Parks and squares placed as buildings: green within a walk, as park land is.</summary>
        public readonly List<(float X, float Z)> GreenPoints = new List<(float X, float Z)>();

        /// <summary>The ground at a point (park, water, other); null: all other.</summary>
        public Func<float, float, LandValueGround> Ground;

        /// <summary>Ground height at a point, metres; null: flat.</summary>
        public Func<float, float, float> Height;

        public int DemandPermille = 500;
    }

    /// <summary>
    /// Land value per plot (issue #109; docs/design/LAYERS.md, docs/design/LAND.md):
    /// a derived number layer, <see cref="LayerName"/>, in € per m² of land, on
    /// 8 m cells, that exists only within <see cref="ReachMetres"/> of a road.
    /// It is an index (<see cref="Index"/>, 1 for an ordinary street with
    /// nothing near) times <see cref="ReferenceEurosPerM2"/>: up for
    /// accessibility, services, parks, water, views, trees and demand; down
    /// for noise, air pollution and crime. Rents and assessed values of homes and
    /// premises, and developers, read it per plot (<see cref="PlotPermille"/>).
    /// </summary>
    public static class LandValue
    {
        public const string LayerName = "land-value";

        /// <summary>The layer's cell: a plot's width.</summary>
        public const float CellMetres = 8f;

        /// <summary>The cell of the scratch fields (services, parks, water, views): they vary over a neighbourhood.</summary>
        public const float FieldCellMetres = 32f;

        /// <summary>Land this close to a road has a value; further away it is not building land (the layer is empty there).</summary>
        public const float ReachMetres = 64f;

        /// <summary>Road points are at most this far apart.</summary>
        public const float RoadStepMetres = 16f;

        /// <summary>An ordinary plot (index 1), € per m² of land.</summary>
        public const float ReferenceEurosPerM2 = 250f;

        public const float MinIndex = 0.3f, MaxIndex = 3f;

        /// <summary>Parks and water count within this walk.</summary>
        public const float WalkMetres = 250f;

        /// <summary>A view: height over the ground this far away all round, full bonus at <see cref="ViewFullMetres"/>.</summary>
        public const float ViewRingMetres = 300f, ViewFullMetres = 40f;

        // Shares of the index each input moves at its fullest.
        public const float AccessLow = 0.85f, AccessHigh = 1.15f;
        public const float AmenityShare = 0.4f, GreenShare = 0.15f, WaterShare = 0.25f, ViewShare = 0.1f, TreeShare = 0.1f;
        public const float QuietDb = 45f, LoudDb = 75f, NoiseLoss = 0.35f;
        public const float CleanAir = 2f, FoulAir = 30f, AirLoss = 0.3f;

        /// <summary>Crime (index, <c>Core.People.Crime</c>): nothing off at or under <see cref="SafeCrime"/>, <see cref="CrimeLoss"/> off at <see cref="BadCrime"/> and over.</summary>
        public const float SafeCrime = 10f, BadCrime = 60f, CrimeLoss = 0.25f;
        public const float DemandLow = 0.9f, DemandHigh = 1.1f;

        /// <summary>Layers of other systems read by name when they exist (else neutral).</summary>
        public const string AccessibilityLayer = "walkability", NoiseLayer = "noise", TreeCoverLayer = "tree-cover", CrimeLayer = "crime";

        /// <summary>Air pollution layers; the worst of those present counts.</summary>
        public static readonly string[] AirLayers = { "air-pollution" };

        /// <summary>The value of a place against an ordinary one (1), from what it offers; <see cref="MinIndex"/> to <see cref="MaxIndex"/>.</summary>
        public static float Index(in LandValueInputs x)
        {
            float access = float.IsNaN(x.Accessibility) ? 1f : AccessLow + (AccessHigh - AccessLow) * Clamp01(x.Accessibility);
            float bonus = 1f
                + AmenityShare * Clamp01(x.Amenity / 100f)
                + GreenShare * Clamp01(x.Green)
                + WaterShare * Clamp01(x.Water)
                + ViewShare * Clamp01(x.View)
                + (float.IsNaN(x.TreeCover) ? 0f : TreeShare * Clamp01(x.TreeCover));
            float noise = float.IsNaN(x.NoiseDb) ? 1f : 1f - NoiseLoss * Clamp01((x.NoiseDb - QuietDb) / (LoudDb - QuietDb));
            float air = float.IsNaN(x.AirMicrograms) ? 1f : 1f - AirLoss * Clamp01((x.AirMicrograms - CleanAir) / (FoulAir - CleanAir));
            float crime = float.IsNaN(x.CrimeIndex) ? 1f : 1f - CrimeLoss * Clamp01((x.CrimeIndex - SafeCrime) / (BadCrime - SafeCrime));
            float demand = DemandLow + (DemandHigh - DemandLow) * Clamp01(x.DemandPermille / 1000f);
            float index = access * bonus * noise * air * crime * demand;
            return index < MinIndex ? MinIndex : index > MaxIndex ? MaxIndex : index;
        }

        /// <summary>The land value layer of a map (made empty the first time).</summary>
        public static NumberLayer Layer(NumberLayerSet set) =>
            set.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: MaxIndex * ReferenceEurosPerM2);

        /// <summary>
        /// A plot's value against an ordinary one, thousandths (1000 is
        /// ordinary), from the mean of the layer over it; 1000 where the layer
        /// has nothing (no road near, or not built yet).
        /// </summary>
        public static int PlotPermille(NumberLayer layer, LayerArea plot)
        {
            if (layer == null) return 1000;
            float euros = layer.Mean(plot);
            if (!(euros > 0f)) return 1000;
            return (int)Math.Round(euros / ReferenceEurosPerM2 * 1000f);
        }

        /// <summary>An amount scaled by thousandths, rounded half away from zero.</summary>
        public static long Scale(long amount, int permille) => (amount * permille + (amount >= 0 ? 500 : -500)) / 1000;

        /// <summary>
        /// Works the layer out again from scratch: every cell within reach of a
        /// road gets <see cref="Index"/> x <see cref="ReferenceEurosPerM2"/>,
        /// the rest is empty. Reads the other systems' layers in the same set
        /// by name. Deterministic: each cell depends only on its position and
        /// the inputs, and the service fields are added in the sources' order.
        /// </summary>
        public static NumberLayer Build(NumberLayerSet set, LandValueSources sources)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            NumberLayer layer = Layer(set);
            layer.Clear();
            if (sources.RoadPoints.Count == 0)
            {
                return layer;
            }

            int fieldShift = NumberLayer.CellShiftFor(set.MapCellSize, FieldCellMetres);
            NumberLayer Scratch(string name) => new NumberLayer(name, NumberLayerKind.Derived, set.OriginX, set.OriginZ, set.Width, set.Length, set.MapCellSize, fieldShift, 0f, 0f);
            NumberLayer amenity = Scratch("land-value-amenity");
            NumberLayer green = Scratch("land-value-green");
            NumberLayer water = Scratch("land-value-water");

            foreach (LandValueAmenity a in sources.Amenities)
            {
                if (a.Points > 0f && a.RadiusMetres > 0f) amenity.Splat(a.X, a.Z, a.RadiusMetres, a.Points, NumberFalloff.Smooth);
            }

            if (sources.Ground != null) ScanGround(sources, amenity, green, water);
            foreach ((float gx, float gz) in sources.GreenPoints) green.Splat(gx, gz, WalkMetres, 1f, NumberFalloff.Smooth, NumberCombine.Max);

            NumberLayer access = set.Get(AccessibilityLayer);
            NumberLayer noise = set.Get(NoiseLayer);
            NumberLayer trees = set.Get(TreeCoverLayer);
            NumberLayer crimes = set.Get(CrimeLayer);
            var air = new List<NumberLayer>();
            foreach (string name in AirLayers)
            {
                NumberLayer l = set.Get(name);
                if (l != null) air.Add(l);
            }

            var views = new Dictionary<long, float>();
            var done = new HashSet<long>();
            int reach = (int)Math.Ceiling(ReachMetres / layer.CellSize);
            float reachSq = ReachMetres * ReachMetres;
            foreach ((float px, float pz) in sources.RoadPoints)
            {
                layer.CellOf(px, pz, out int ci, out int cj);
                for (int j = Math.Max(0, cj - reach); j <= Math.Min(layer.CellsZ - 1, cj + reach); j++)
                {
                    float z = layer.CellZ(j);
                    for (int i = Math.Max(0, ci - reach); i <= Math.Min(layer.CellsX - 1, ci + reach); i++)
                    {
                        float x = layer.CellX(i);
                        float dx = x - px, dz = z - pz;
                        if (dx * dx + dz * dz > reachSq) continue;
                        if (!done.Add((long)j * layer.CellsX + i)) continue;

                        var inputs = new LandValueInputs
                        {
                            Accessibility = access != null ? access.Sample(x, z) : float.NaN,
                            Amenity = amenity.Sample(x, z),
                            Green = green.Sample(x, z),
                            Water = water.Sample(x, z),
                            View = View(sources.Height, amenity, views, x, z),
                            TreeCover = trees != null ? trees.Sample(x, z) : float.NaN,
                            // Whole decibels: the noise model is exact only per platform (TrafficNoise).
                            NoiseDb = noise != null ? (float)Math.Round(noise.Sample(x, z)) : float.NaN,
                            AirMicrograms = float.NaN,
                            CrimeIndex = crimes != null ? crimes.Sample(x, z) : float.NaN,
                            DemandPermille = sources.DemandPermille,
                        };
                        foreach (NumberLayer l in air)
                        {
                            float v = l.Sample(x, z);
                            if (float.IsNaN(inputs.AirMicrograms) || v > inputs.AirMicrograms) inputs.AirMicrograms = v;
                        }

                        layer.Set(i, j, Index(inputs) * ReferenceEurosPerM2);
                    }
                }
            }

            layer.Flush();
            return layer;
        }

        /// <summary>Parks and water near the roads, as fields that fade over a walk (the strongest counts).</summary>
        static void ScanGround(LandValueSources sources, NumberLayer grid, NumberLayer green, NumberLayer water)
        {
            // Blocks of 4x4 field cells around the roads, out to a walk past the reach.
            float cell = grid.CellSize;
            float block = cell * 4f;
            int around = (int)Math.Ceiling((ReachMetres + WalkMetres) / block);
            var roads = new HashSet<(int, int)>();
            foreach ((float x, float z) in sources.RoadPoints)
            {
                roads.Add(((int)Math.Floor((x - grid.OriginX) / block), (int)Math.Floor((z - grid.OriginZ) / block)));
            }

            var blocks = new HashSet<(int, int)>();
            foreach ((int bx, int bz) in roads)
            {
                for (int dz = -around; dz <= around; dz++)
                {
                    for (int dx = -around; dx <= around; dx++) blocks.Add((bx + dx, bz + dz));
                }
            }

            foreach ((int bx, int bz) in blocks)
            {
                for (int k = 0; k < 16; k++)
                {
                    float x = grid.OriginX + bx * block + (k % 4 + 0.5f) * cell;
                    float z = grid.OriginZ + bz * block + (k / 4 + 0.5f) * cell;
                    if (x < grid.OriginX || z < grid.OriginZ || x > grid.OriginX + grid.Width || z > grid.OriginZ + grid.Length) continue;
                    switch (sources.Ground(x, z))
                    {
                        case LandValueGround.Green:
                            green.Splat(x, z, WalkMetres, 1f, NumberFalloff.Smooth, NumberCombine.Max);
                            break;
                        case LandValueGround.Water:
                            water.Splat(x, z, WalkMetres, 1f, NumberFalloff.Smooth, NumberCombine.Max);
                            break;
                    }
                }
            }
        }

        /// <summary>How far a place stands above the ground all round, 0 to 1, worked out once per field cell.</summary>
        static float View(Func<float, float, float> height, NumberLayer grid, Dictionary<long, float> cache, float x, float z)
        {
            if (height == null) return 0f;
            grid.CellOf(x, z, out int i, out int j);
            long key = (long)j * grid.CellsX + i;
            if (cache.TryGetValue(key, out float view)) return view;
            float cx = grid.CellX(i), cz = grid.CellZ(j);
            float r = ViewRingMetres;
            float around = (height(cx + r, cz) + height(cx - r, cz) + height(cx, cz + r) + height(cx, cz - r)) / 4f;
            view = Clamp01((height(cx, cz) - around) / ViewFullMetres);
            cache[key] = view;
            return view;
        }

        static float Clamp01(float v) => float.IsNaN(v) ? 0f : v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
