using System;
using System.Collections.Generic;
using OpenSquare.Core.Terrain.Layers;

namespace OpenSquare.Core.Economy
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

    /// <summary>What raises or lowers land value (issue #750), in the order they are listed when they weigh the same.</summary>
    public enum LandValueFactorKind : byte
    {
        Access,
        Services,
        Parks,
        Water,
        View,
        Trees,
        Noise,
        Air,
        Crime,
        Demand,

        /// <summary>Sewage backing up, spills and floods (<c>SanitationSession.LandValuePermille</c>).</summary>
        Sewage,

        /// <summary>Uncollected waste at the building (issue #283).</summary>
        Waste,

        /// <summary>The smell and noise of a waste facility nearby (issue #284).</summary>
        WasteFacility,

        /// <summary>Inside a tanker jetty's or tank farm's safety distance (issue #428).</summary>
        Hazard,
    }

    /// <summary>
    /// What a plot loses on top of the land value layer (issue #750), each a
    /// multiplier in thousandths (1000 takes nothing off), as
    /// <c>LandValueSession.PlotPermille</c> applies them.
    /// </summary>
    public struct LandValuePenalties
    {
        public int SewagePermille, WastePermille, WasteFacilityPermille, HazardPermille;

        public static LandValuePenalties None => new LandValuePenalties
        {
            SewagePermille = 1000, WastePermille = 1000, WasteFacilityPermille = 1000, HazardPermille = 1000,
        };
    }

    /// <summary>One factor's effect on a place's value, thousandths, positive raising it: for what adds up, a share of an ordinary plot; for what multiplies, how far from 1.</summary>
    public readonly struct LandValueFactor
    {
        public readonly LandValueFactorKind Kind;
        public readonly int Permille;

        public LandValueFactor(LandValueFactorKind kind, int permille)
        {
            Kind = kind;
            Permille = permille;
        }
    }

    /// <summary>Why an area is worth what it is (<see cref="LandValue.Explain"/>).</summary>
    public sealed class LandValueExplanation
    {
        /// <summary>The places looked at that are building land; 0: no road near, and there is nothing to explain.</summary>
        public int Places;

        /// <summary>Their mean value against an ordinary plot, thousandths, as things stand now.</summary>
        public int IndexPermille;

        /// <summary>Every factor's mean effect over the places, in <see cref="LandValueFactorKind"/> order.</summary>
        public readonly List<LandValueFactor> Factors = new List<LandValueFactor>();

        /// <summary>The <paramref name="most"/> factors that weigh most, heaviest first; those under <paramref name="atLeastPermille"/> either way are left out.</summary>
        public List<LandValueFactor> Main(int most = 4, int atLeastPermille = 10)
        {
            var main = new List<LandValueFactor>();
            foreach (LandValueFactor f in Factors)
            {
                if (Math.Abs(f.Permille) >= atLeastPermille) main.Add(f);
            }

            main.Sort((a, b) =>
            {
                int by = Math.Abs(b.Permille).CompareTo(Math.Abs(a.Permille));
                return by != 0 ? by : a.Kind.CompareTo(b.Kind);
            });
            if (main.Count > most) main.RemoveRange(most, main.Count - most);
            return main;
        }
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

        /// <summary>What a plot at a point loses on top of the layer (sewage, waste, tankers); null: nothing. Read by <see cref="LandValue.Explain"/> only, not by <see cref="LandValue.Build"/>.</summary>
        public Func<float, float, LandValuePenalties> Penalties;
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
            Parts p = PartsOf(x);
            float bonus = 1f + p.Services + p.Parks + p.Water + p.View + p.Trees;
            float index = p.Access * bonus * p.Noise * p.Air * p.Crime * p.Demand;
            return index < MinIndex ? MinIndex : index > MaxIndex ? MaxIndex : index;
        }

        /// <summary>The terms of <see cref="Index"/>: multipliers (1 changes nothing) and, for what adds up, shares (0 adds nothing).</summary>
        struct Parts
        {
            public float Access, Services, Parks, Water, View, Trees, Noise, Air, Crime, Demand;
        }

        static Parts PartsOf(in LandValueInputs x) => new Parts
        {
            Access = float.IsNaN(x.Accessibility) ? 1f : AccessLow + (AccessHigh - AccessLow) * Clamp01(x.Accessibility),
            Services = AmenityShare * Clamp01(x.Amenity / 100f),
            Parks = GreenShare * Clamp01(x.Green),
            Water = WaterShare * Clamp01(x.Water),
            View = ViewShare * Clamp01(x.View),
            Trees = float.IsNaN(x.TreeCover) ? 0f : TreeShare * Clamp01(x.TreeCover),
            Noise = float.IsNaN(x.NoiseDb) ? 1f : 1f - NoiseLoss * Clamp01((x.NoiseDb - QuietDb) / (LoudDb - QuietDb)),
            Air = float.IsNaN(x.AirMicrograms) ? 1f : 1f - AirLoss * Clamp01((x.AirMicrograms - CleanAir) / (FoulAir - CleanAir)),
            Crime = float.IsNaN(x.CrimeIndex) ? 1f : 1f - CrimeLoss * Clamp01((x.CrimeIndex - SafeCrime) / (BadCrime - SafeCrime)),
            Demand = DemandLow + (DemandHigh - DemandLow) * Clamp01(x.DemandPermille / 1000f),
        };

        /// <summary>
        /// What each factor does to a place's value (issue #750), added to
        /// <paramref name="sums"/> (one slot a <see cref="LandValueFactorKind"/>)
        /// as shares: an addition against an ordinary plot's 1, a multiplier by how far it is from 1.
        /// </summary>
        static void AddEffects(in LandValueInputs x, float[] sums)
        {
            Parts p = PartsOf(x);
            sums[(int)LandValueFactorKind.Access] += p.Access - 1f;
            sums[(int)LandValueFactorKind.Services] += p.Services;
            sums[(int)LandValueFactorKind.Parks] += p.Parks;
            sums[(int)LandValueFactorKind.Water] += p.Water;
            sums[(int)LandValueFactorKind.View] += p.View;
            sums[(int)LandValueFactorKind.Trees] += p.Trees;
            sums[(int)LandValueFactorKind.Noise] += p.Noise - 1f;
            sums[(int)LandValueFactorKind.Air] += p.Air - 1f;
            sums[(int)LandValueFactorKind.Crime] += p.Crime - 1f;
            sums[(int)LandValueFactorKind.Demand] += p.Demand - 1f;
        }

        /// <summary>The number of <see cref="LandValueFactorKind"/>s.</summary>
        const int FactorKinds = (int)LandValueFactorKind.Hazard + 1;

        /// <summary>What the penalties at a place take off (issue #750), added to <paramref name="sums"/>; returns their product, the multiplier on the place's index.</summary>
        static float AddPenalties(in LandValuePenalties x, float[] sums)
        {
            float sewage = x.SewagePermille / 1000f, waste = x.WastePermille / 1000f, facility = x.WasteFacilityPermille / 1000f, hazard = x.HazardPermille / 1000f;
            sums[(int)LandValueFactorKind.Sewage] += sewage - 1f;
            sums[(int)LandValueFactorKind.Waste] += waste - 1f;
            sums[(int)LandValueFactorKind.WasteFacility] += facility - 1f;
            sums[(int)LandValueFactorKind.Hazard] += hazard - 1f;
            return sewage * waste * facility * hazard;
        }

        /// <summary>One factor's effect at a single place (as <see cref="Explain"/> averages them over many).</summary>
        public static LandValueExplanation ExplainPlace(in LandValueInputs inputs)
        {
            var sums = new float[FactorKinds];
            AddEffects(inputs, sums);
            return Explanation(sums, Index(inputs), 1);
        }

        static LandValueExplanation Explanation(float[] sums, float indexSum, int places)
        {
            var e = new LandValueExplanation { Places = places };
            if (places == 0) return e;
            e.IndexPermille = (int)Math.Round(indexSum / places * 1000f);
            for (int k = 0; k < sums.Length; k++) e.Factors.Add(new LandValueFactor((LandValueFactorKind)k, (int)Math.Round(sums[k] / places * 1000f)));
            return e;
        }

        /// <summary>The most sample places along a side of an explained area.</summary>
        const int ExplainSteps = 6;

        /// <summary>
        /// Why the square of half side <paramref name="halfMetres"/> about
        /// (<paramref name="x"/>, <paramref name="z"/>) is worth what it is
        /// (issue #750): the factors at a grid of places in it that are within
        /// reach of a road, averaged, read as <see cref="Build"/> reads them,
        /// with what a plot loses on top of the layer there
        /// (<see cref="LandValueSources.Penalties"/>: sewage, waste, tankers).
        /// Only the sources near the square are worked through, and nothing
        /// in <paramref name="set"/> is changed.
        /// </summary>
        public static LandValueExplanation Explain(NumberLayerSet set, LandValueSources sources, float x, float z, float halfMetres)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            halfMetres = Math.Max(0f, halfMetres);
            // The fields are read between their cells, so what lies a couple of cells past the square still counts.
            float margin = halfMetres + 2f * FieldCellMetres;
            bool Near(float px, float pz, float reach) => Math.Abs(px - x) <= margin + reach && Math.Abs(pz - z) <= margin + reach;

            var near = new LandValueSources { Ground = sources.Ground, Height = sources.Height, DemandPermille = sources.DemandPermille, Penalties = sources.Penalties };
            foreach ((float px, float pz) in sources.RoadPoints)
            {
                if (Near(px, pz, ReachMetres)) near.RoadPoints.Add((px, pz));
            }

            foreach (LandValueAmenity a in sources.Amenities)
            {
                if (Near(a.X, a.Z, a.RadiusMetres)) near.Amenities.Add(a);
            }

            foreach ((float px, float pz) in sources.GreenPoints)
            {
                if (Near(px, pz, WalkMetres)) near.GreenPoints.Add((px, pz));
            }

            var sums = new float[FactorKinds];
            float indexSum = 0f;
            int places = 0;
            if (near.RoadPoints.Count > 0)
            {
                var reader = new Reader(set, near);
                int steps = halfMetres <= CellMetres ? 1 : ExplainSteps;
                for (int j = 0; j < steps; j++)
                {
                    float pz = z + (steps == 1 ? 0f : ((j + 0.5f) / steps * 2f - 1f) * halfMetres);
                    for (int i = 0; i < steps; i++)
                    {
                        float px = x + (steps == 1 ? 0f : ((i + 0.5f) / steps * 2f - 1f) * halfMetres);
                        if (!InReach(near.RoadPoints, px, pz)) continue;
                        LandValueInputs inputs = reader.At(px, pz);
                        AddEffects(inputs, sums);
                        float penalties = near.Penalties == null ? 1f : AddPenalties(near.Penalties(px, pz), sums);
                        indexSum += Index(inputs) * penalties;
                        places++;
                    }
                }
            }

            return Explanation(sums, indexSum, places);
        }

        static bool InReach(List<(float X, float Z)> roads, float x, float z)
        {
            foreach ((float px, float pz) in roads)
            {
                float dx = x - px, dz = z - pz;
                if (dx * dx + dz * dz <= ReachMetres * ReachMetres) return true;
            }

            return false;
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

            var reader = new Reader(set, sources);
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

                        layer.Set(i, j, Index(reader.At(x, z)) * ReferenceEurosPerM2);
                    }
                }
            }

            layer.Flush();
            return layer;
        }

        /// <summary>What <see cref="Index"/> is given at a point: the scratch fields made from the sources, and the other systems' layers.</summary>
        sealed class Reader
        {
            readonly LandValueSources m_Sources;
            readonly NumberLayer m_Amenity, m_Green, m_Water, m_Access, m_Noise, m_Trees, m_Crime;
            readonly List<NumberLayer> m_Air = new List<NumberLayer>();
            readonly Dictionary<long, float> m_Views = new Dictionary<long, float>();

            public Reader(NumberLayerSet set, LandValueSources sources)
            {
                m_Sources = sources;
                int fieldShift = NumberLayer.CellShiftFor(set.MapCellSize, FieldCellMetres);
                NumberLayer Scratch(string name) => new NumberLayer(name, NumberLayerKind.Derived, set.OriginX, set.OriginZ, set.Width, set.Length, set.MapCellSize, fieldShift, 0f, 0f);
                m_Amenity = Scratch("land-value-amenity");
                m_Green = Scratch("land-value-green");
                m_Water = Scratch("land-value-water");

                foreach (LandValueAmenity a in sources.Amenities)
                {
                    if (a.Points > 0f && a.RadiusMetres > 0f) m_Amenity.Splat(a.X, a.Z, a.RadiusMetres, a.Points, NumberFalloff.Smooth);
                }

                if (sources.Ground != null) ScanGround(sources, m_Amenity, m_Green, m_Water);
                foreach ((float gx, float gz) in sources.GreenPoints) m_Green.Splat(gx, gz, WalkMetres, 1f, NumberFalloff.Smooth, NumberCombine.Max);

                m_Access = set.Get(AccessibilityLayer);
                m_Noise = set.Get(NoiseLayer);
                m_Trees = set.Get(TreeCoverLayer);
                m_Crime = set.Get(CrimeLayer);
                foreach (string name in AirLayers)
                {
                    NumberLayer l = set.Get(name);
                    if (l != null) m_Air.Add(l);
                }
            }

            public LandValueInputs At(float x, float z)
            {
                var inputs = new LandValueInputs
                {
                    Accessibility = m_Access != null ? m_Access.Sample(x, z) : float.NaN,
                    Amenity = m_Amenity.Sample(x, z),
                    Green = m_Green.Sample(x, z),
                    Water = m_Water.Sample(x, z),
                    View = View(m_Sources.Height, m_Amenity, m_Views, x, z),
                    TreeCover = m_Trees != null ? m_Trees.Sample(x, z) : float.NaN,
                    // Whole decibels: the noise model is exact only per platform (TrafficNoise).
                    NoiseDb = m_Noise != null ? (float)Math.Round(m_Noise.Sample(x, z)) : float.NaN,
                    AirMicrograms = float.NaN,
                    CrimeIndex = m_Crime != null ? m_Crime.Sample(x, z) : float.NaN,
                    DemandPermille = m_Sources.DemandPermille,
                };
                foreach (NumberLayer l in m_Air)
                {
                    float v = l.Sample(x, z);
                    if (float.IsNaN(inputs.AirMicrograms) || v > inputs.AirMicrograms) inputs.AirMicrograms = v;
                }

                return inputs;
            }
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
