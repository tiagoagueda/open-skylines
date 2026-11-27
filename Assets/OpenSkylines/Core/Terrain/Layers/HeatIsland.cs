using System;
using System.Collections.Generic;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The urban heat island (issue #116): how much warmer than the open
    /// country around it each patch of the city is, °C, worked out from what
    /// covers the ground. A derived number layer (<c>heat-island</c>, 32 m
    /// cells, 0 to <see cref="MaxDegrees"/>) for a still, clear day (the
    /// reference: where the island is strongest); <see cref="WeatherFactor"/>
    /// scales it to the weather now, and readers ask with
    /// <see cref="DegreesAt"/>. See docs/design/LAYERS.md.
    /// <list type="bullet">
    /// <item>Warms: sealed ground (roofs, roads, paved yards) in the cell and
    /// in the neighbourhood around it (about 200 m), and the mass of building
    /// (floor area over ground area: tall, close buildings trap heat).</item>
    /// <item>Cools: tree canopy in the cell (shade and evaporation), other
    /// green ground, green space nearby (a park cools the streets round it),
    /// water nearby; and water itself does not heat up.</item>
    /// </list>
    /// Plain C#: inputs come in as data, so it runs in .NET tests;
    /// <c>HeatIslandSession</c> (Simulation) gathers them. Deterministic:
    /// sources sorted by position before they are counted, coverage on a
    /// fixed grid of points, only + - x / on floats, sums in a fixed order.
    /// </summary>
    public static class HeatIsland
    {
        public const string LayerName = "heat-island";
        public const float CellMetres = 32f;

        /// <summary>The most the layer holds, °C (the strongest islands measured in big cities are about 10).</summary>
        public const float MaxDegrees = 12f;

        /// <summary>°C for a cell wholly sealed (roofs, asphalt, paving).</summary>
        public const float SealedHere = 3f;

        /// <summary>°C for a neighbourhood (about 200 m round) wholly sealed: the island is a district's, not a plot's.</summary>
        public const float SealedNearby = 4f;

        /// <summary>°C for each unit of floor area over ground area (stone that stores the day's heat, streets that cannot cool to the sky).</summary>
        public const float PerFloorAreaRatio = 0.6f;

        /// <summary>Floor area ratios past this count as this.</summary>
        public const float MaxFloorAreaRatio = 5f;

        /// <summary>°C taken off by a cell wholly under tree canopy.</summary>
        public const float CanopyCooling = 2.5f;

        /// <summary>°C taken off by a cell wholly green without trees (grass, gardens, fields).</summary>
        public const float GrassCooling = 1f;

        /// <summary>°C taken off by a neighbourhood wholly green (a park's cool island reaches the streets round it).</summary>
        public const float GreenNearbyCooling = 1.5f;

        /// <summary>°C taken off by a neighbourhood wholly water (river and sea breezes).</summary>
        public const float WaterNearbyCooling = 2.5f;

        /// <summary>Below this the cell counts as no warmer than the country, °C.</summary>
        public const float Negligible = 0.05f;

        /// <summary>The heat island layer of a map (made empty when missing). Always ask through this, so the settings agree.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, 0f, 0f, MaxDegrees, 1e-3f);

        /// <summary>
        /// A patch of sealed ground: a rectangle (a roof, a plot's yard, a
        /// stretch of road) with its centre, the unit direction of its depth
        /// (<paramref name="forwardX"/>, <paramref name="forwardZ"/>), half its
        /// width across that and half its depth along it, and the share of it
        /// that is sealed (1 a roof or a road, less a yard partly planted).
        /// </summary>
        public readonly struct Surface
        {
            public readonly float X, Z, ForwardX, ForwardZ, HalfWidth, HalfDepth, Share;

            public Surface(float x, float z, float forwardX, float forwardZ, float halfWidth, float halfDepth, float share)
            {
                X = x;
                Z = z;
                ForwardX = forwardX;
                ForwardZ = forwardZ;
                HalfWidth = halfWidth;
                HalfDepth = halfDepth;
                Share = share;
            }

            /// <summary>A straight piece of road from (ax, az) to (bx, bz), <paramref name="halfWidth"/> either side of its centre line.</summary>
            public static Surface Strip(float ax, float az, float bx, float bz, float halfWidth)
            {
                float dx = bx - ax, dz = bz - az;
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                if (!(length > 1e-4f)) return new Surface(ax, az, 0f, 1f, halfWidth, halfWidth, 1f);
                return new Surface((ax + bx) * 0.5f, (az + bz) * 0.5f, dx / length, dz / length, halfWidth, length * 0.5f, 1f);
            }
        }

        /// <summary>Floor area of a building at a point, m².</summary>
        public readonly struct Floors
        {
            public readonly float X, Z, Area;

            public Floors(float x, float z, float area)
            {
                X = x;
                Z = z;
                Area = area;
            }
        }

        /// <summary>
        /// Rebuilds the layer from scratch. <paramref name="treeCover"/> and
        /// <paramref name="greenSpace"/> are the map's layers (#115; null for
        /// none), <paramref name="isWater"/> whether a world point is water
        /// (null for none). Surfaces and floors may come in any order: they are
        /// sorted by position first.
        /// </summary>
        public static void Rebuild(
            NumberLayer heat, NumberLayer treeCover, NumberLayer greenSpace, Func<float, float, bool> isWater,
            IReadOnlyList<Surface> surfaces, IReadOnlyList<Floors> floors)
        {
            if (heat == null) throw new ArgumentNullException(nameof(heat));
            Surface[] sorted = Sorted(surfaces);
            Floors[] buildings = Sorted(floors);
            if (sorted.Length == 0 && buildings.Length == 0)
            {
                heat.Clear();
                return;
            }

            float cell = heat.CellSize;
            float half = cell * 0.5f;

            // Sealed share of each cell, counted on a grid of points.
            NumberLayer sealedHere = Scratch(heat, "heat-island.sealed", heat.CellShift, 1f);
            foreach (Surface s in sorted) Stamp(sealedHere, s);
            sealedHere.Flush();

            // Floor area per cell.
            NumberLayer floorArea = Scratch(heat, "heat-island.floors", heat.CellShift, float.PositiveInfinity);
            foreach (Floors f in buildings)
            {
                if (f.Area > 0f) floorArea.AddPoint(f.X, f.Z, f.Area);
            }

            float cellArea = cell * cell;

            // The neighbourhood: coarse cells (four times the size) spread a little.
            int farShift = Math.Min(NumberLayer.MaxCellShift, heat.CellShift + 2);
            NumberLayer sealedNearby = Nearby(heat, farShift, "heat-island.sealed-nearby", sealedHere);
            NumberLayer greenNearby = greenSpace != null && !greenSpace.IsEmpty
                ? Nearby(heat, farShift, "heat-island.green-nearby", greenSpace)
                : null;
            NumberLayer waterNearby = null;
            if (isWater != null)
            {
                NumberLayer waterShare = Scratch(heat, "heat-island.water", farShift, 1f);
                float farHalf = waterShare.CellSize * 0.5f;
                waterShare.Fill((x, z) => WaterShare(isWater, x, z, farHalf));
                Spread(waterShare);
                waterNearby = waterShare;
            }

            heat.Fill((x, z) =>
            {
                float sealedShare = sealedHere.Nearest(x, z);
                float ratio = Math.Min(MaxFloorAreaRatio, floorArea.Nearest(x, z) / cellArea);
                float warm = SealedHere * sealedShare + SealedNearby * sealedNearby.Sample(x, z) + PerFloorAreaRatio * ratio;
                if (!(warm > Negligible)) return 0f;

                // Areas a hair inside the cell, so each finer cell counts in one coarse one.
                var area = new LayerArea(x - half, z - half, x + half - 0.01f, z + half - 0.01f);
                float trees = treeCover != null && !treeCover.IsEmpty ? Math.Min(1f, treeCover.Mean(area)) : 0f;
                float green = greenSpace != null && !greenSpace.IsEmpty ? Math.Min(1f, greenSpace.Mean(area)) : 0f;
                float cool = CanopyCooling * trees + GrassCooling * Math.Max(0f, green - trees);
                if (greenNearby != null) cool += GreenNearbyCooling * greenNearby.Sample(x, z);
                if (waterNearby != null) cool += WaterNearbyCooling * waterNearby.Sample(x, z);
                float v = warm - cool;
                if (v > 0f && isWater != null) v *= 1f - WaterShare(isWater, x, z, half);
                return v > Negligible ? Math.Min(MaxDegrees, v) : 0f;
            });
        }

        /// <summary>
        /// How much of the island the weather lets through, 0.1 to 1: it is
        /// strongest on still, clear days and nights; wind mixes the city's air
        /// with the country's (gone at about 10 m/s), cloud keeps the country
        /// from cooling, and rain wets and cools everything alike.
        /// </summary>
        public static float WeatherFactor(float cloudCover, float windSpeed, bool raining)
        {
            float calm = Clamp(1f - (windSpeed - 2f) / 8f, 0.2f, 1f);
            float clear = 1f - 0.6f * Clamp(cloudCover, 0f, 1f);
            float f = calm * clear * (raining ? 0.6f : 1f);
            return Clamp(f, 0.1f, 1f);
        }

        /// <summary><see cref="WeatherFactor(float, float, bool)"/> of a weather state.</summary>
        public static float WeatherFactor(in WeatherState w) => WeatherFactor(w.CloudCover, w.WindSpeed, w.IsRaining);

        /// <summary>°C a point is warmer than the country now: the layer there times the weather's factor. 0 without a layer.</summary>
        public static float DegreesAt(NumberLayer layer, float x, float z, float weatherFactor) =>
            layer == null || layer.IsEmpty ? 0f : layer.Sample(x, z) * weatherFactor;

        /// <summary>The weather as felt <paramref name="degrees"/> warmer (a street in the island).</summary>
        public static WeatherState Warmer(in WeatherState w, float degrees)
        {
            WeatherState felt = w;
            felt.Temperature += degrees;
            return felt;
        }

        /// <summary>
        /// The mean of the layer at the given homes, weighted by their number
        /// of households (what the people living in the city feel on a still,
        /// clear day). 0 without homes.
        /// </summary>
        public static float MeanAtHomes(NumberLayer layer, IReadOnlyList<Floors> homes)
        {
            if (layer == null || layer.IsEmpty || homes == null) return 0f;
            double sum = 0, weight = 0;
            for (int k = 0; k < homes.Count; k++)
            {
                if (!(homes[k].Area > 0f)) continue;
                sum += (double)layer.Sample(homes[k].X, homes[k].Z) * homes[k].Area;
                weight += homes[k].Area;
            }

            return weight > 0 ? (float)(sum / weight) : 0f;
        }

        /// <summary>Points per cell side: a cell's sealed share is counted on an 8x8 grid (4 m apart in 32 m cells).</summary>
        const int Sub = 8;

        /// <summary>Adds a surface's share of each cell it covers. Call <see cref="NumberLayer.Flush"/> after.</summary>
        public static void Stamp(NumberLayer layer, Surface s)
        {
            if (!(s.HalfWidth > 0f) || !(s.HalfDepth > 0f) || !(s.Share > 0f)) return;
            float reach = (float)Math.Sqrt(s.HalfWidth * s.HalfWidth + s.HalfDepth * s.HalfDepth);
            float cell = layer.CellSize;
            int i0 = Math.Max(0, (int)Math.Floor((s.X - reach - layer.OriginX) / cell - 0.5f));
            int j0 = Math.Max(0, (int)Math.Floor((s.Z - reach - layer.OriginZ) / cell - 0.5f));
            int i1 = Math.Min(layer.CellsX - 1, (int)Math.Ceiling((s.X + reach - layer.OriginX) / cell + 0.5f));
            int j1 = Math.Min(layer.CellsZ - 1, (int)Math.Ceiling((s.Z + reach - layer.OriginZ) / cell + 0.5f));
            float step = cell / Sub;
            float perPoint = s.Share / (Sub * Sub);
            // Right of forward: (fz, -fx).
            float rx = s.ForwardZ, rz = -s.ForwardX;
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
                            float across = dx * rx + dz * rz;
                            float along = dx * s.ForwardX + dz * s.ForwardZ;
                            if (Math.Abs(across) <= s.HalfWidth && Math.Abs(along) <= s.HalfDepth) inside++;
                        }
                    }

                    if (inside > 0) layer.Add(i, j, inside * perPoint);
                }
            }
        }

        /// <summary>Share of a square round (x, z) that is water, on a 4x4 grid of points.</summary>
        static float WaterShare(Func<float, float, bool> isWater, float x, float z, float half)
        {
            const int n = 4;
            float step = half * 2f / n;
            int wet = 0;
            for (int b = 0; b < n; b++)
            {
                for (int a = 0; a < n; a++)
                {
                    if (isWater(x - half + (a + 0.5f) * step, z - half + (b + 0.5f) * step)) wet++;
                }
            }

            return wet / (float)(n * n);
        }

        /// <summary>A coarse copy of a share layer (each coarse cell the mean of the fine cells in it), spread over the neighbourhood.</summary>
        static NumberLayer Nearby(NumberLayer heat, int shift, string name, NumberLayer source)
        {
            NumberLayer far = Scratch(heat, name, shift, 1f);
            float half = far.CellSize * 0.5f;
            far.Fill((x, z) => source.Mean(new LayerArea(x - half, z - half, x + half - 0.01f, z + half - 0.01f)));
            Spread(far);
            return far;
        }

        /// <summary>Spreads a coarse layer over about one and a half of its cells (some 200 m at 128 m cells).</summary>
        static void Spread(NumberLayer far)
        {
            for (int k = 0; k < 6; k++) far.Diffuse(0.2f);
        }

        /// <summary>A working layer over the same map as <paramref name="heat"/>, cells 2^shift of the terrain's.</summary>
        static NumberLayer Scratch(NumberLayer heat, string name, int shift, float max)
        {
            float mapCell = heat.CellShift >= 0 ? heat.CellSize / (1 << heat.CellShift) : heat.CellSize * (1 << -heat.CellShift);
            return new NumberLayer(name, NumberLayerKind.Derived, heat.OriginX, heat.OriginZ, heat.Width, heat.Length, mapCell, shift, 0f, 0f, max, 1e-4f);
        }

        static Surface[] Sorted(IReadOnlyList<Surface> list)
        {
            if (list == null || list.Count == 0) return Array.Empty<Surface>();
            var a = new Surface[list.Count];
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

        static Floors[] Sorted(IReadOnlyList<Floors> list)
        {
            if (list == null || list.Count == 0) return Array.Empty<Floors>();
            var a = new Floors[list.Count];
            for (int k = 0; k < a.Length; k++) a[k] = list[k];
            Array.Sort(a, (p, q) =>
            {
                int c = p.X.CompareTo(q.X);
                if (c == 0) c = p.Z.CompareTo(q.Z);
                if (c == 0) c = p.Area.CompareTo(q.Area);
                return c;
            });
            return a;
        }

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
