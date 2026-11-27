using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// The traffic on one road or rail segment, as the mean number of each kind
    /// of vehicle on it at a time (a density: divided by the segment's length
    /// it gives vehicles per metre, which with the speed gives the flow).
    /// </summary>
    public struct SegmentTraffic : IEquatable<SegmentTraffic>
    {
        /// <summary>Cars, vans, bikes.</summary>
        public float Light;

        /// <summary>Lorries and buses.</summary>
        public float Heavy;

        /// <summary>Trains (metro, light rail, commuter, main line).</summary>
        public float Trains;

        public float Trams;

        public SegmentTraffic(float light, float heavy, float trains, float trams)
        {
            Light = light;
            Heavy = heavy;
            Trains = trains;
            Trams = trams;
        }

        public bool IsEmpty => Light <= 0f && Heavy <= 0f && Trains <= 0f && Trams <= 0f;

        public static SegmentTraffic operator +(SegmentTraffic a, SegmentTraffic b) =>
            new SegmentTraffic(a.Light + b.Light, a.Heavy + b.Heavy, a.Trains + b.Trains, a.Trams + b.Trams);

        public static SegmentTraffic operator *(SegmentTraffic a, float k) =>
            new SegmentTraffic(a.Light * k, a.Heavy * k, a.Trains * k, a.Trams * k);

        /// <summary>Moves <paramref name="average"/> towards <paramref name="now"/>, keeping <paramref name="keep"/> of it (an exponential moving average).</summary>
        public static SegmentTraffic Blend(SegmentTraffic average, SegmentTraffic now, float keep) =>
            average * keep + now * (1f - keep);

        public bool Equals(SegmentTraffic other) => Light == other.Light && Heavy == other.Heavy && Trains == other.Trains && Trams == other.Trams;

        public override bool Equals(object obj) => obj is SegmentTraffic other && Equals(other);

        public override int GetHashCode() => ((Light.GetHashCode() * 31 + Heavy.GetHashCode()) * 31 + Trains.GetHashCode()) * 31 + Trams.GetHashCode();

        public override string ToString() => $"light {Light}, heavy {Heavy}, trains {Trains}, trams {Trams}";
    }

    /// <summary>
    /// A straight piece of a noisy road or railway: from (X0, Z0) to (X1, Z1),
    /// giving off <see cref="PowerDb"/> of sound power per metre (dB(A) re 1 pW/m).
    /// Curved segments are cut into several. With <see cref="HasHeights"/>, Y0
    /// and Y1 are the road's (or track's) surface at its ends, metres, so a
    /// road on a viaduct or in a cutting is heard from where it is
    /// (<see cref="NoiseScreening"/>); without, it lies on the ground.
    /// </summary>
    public struct NoiseLine
    {
        public float X0, Z0, X1, Z1;
        public float PowerDb;
        public float Y0, Y1;
        public bool HasHeights;

        public NoiseLine(float x0, float z0, float x1, float z1, float powerDb)
        {
            X0 = x0;
            Z0 = z0;
            X1 = x1;
            Z1 = z1;
            PowerDb = powerDb;
            Y0 = Y1 = 0f;
            HasHeights = false;
        }

        public NoiseLine(float x0, float y0, float z0, float x1, float y1, float z1, float powerDb)
            : this(x0, z0, x1, z1, powerDb)
        {
            Y0 = y0;
            Y1 = y1;
            HasHeights = true;
        }
    }

    /// <summary>
    /// What stands between a source and a listener and takes sound away:
    /// noise barriers, cuttings, embankments, hills, buildings (issue #111).
    /// Given the point of a noise line nearest the listener and the listener,
    /// returns the decibels lost on the way (0 for nothing). Must be
    /// deterministic: a pure function of its arguments and the city's state.
    /// </summary>
    public interface INoiseAttenuation
    {
        float Db(float sourceX, float sourceZ, float listenerX, float listenerZ);
    }

    /// <summary>
    /// An attenuation that prepares itself for each noise line before the
    /// cells around it are asked about (<see cref="TrafficNoise.Build"/> calls
    /// <see cref="BeginLine"/>, then <see cref="INoiseAttenuation.Db"/> for
    /// that line's cells only): the place to cull obstacles to the line's
    /// reach and remember its height, so each cell costs little.
    /// </summary>
    public interface INoiseLineAttenuation : INoiseAttenuation
    {
        void BeginLine(in NoiseLine line, float reach);
    }

    /// <summary>
    /// Noise from traffic (issue #110): road vehicles by kind and speed and
    /// trains and trams give off sound; each road and railway is a line source
    /// whose level falls off with distance; levels from several add up as
    /// energies (decibel summing). The result is the number layer
    /// <see cref="LayerName"/> ("noise", dB(A), about 8 m cells, the whole
    /// city) and, in a strip <see cref="StripHalfWidth"/> either side of every
    /// noisy road and railway, the finer <see cref="NearLayerName"/>
    /// ("noise-near", about 2 m cells). Read both together with
    /// <see cref="LevelAt"/>. Both are derived layers (never saved): the
    /// simulation rebuilds them from the traffic it keeps. See docs/design/LAYERS.md ("Noise").
    ///
    /// The model is a simplified CNOSSOS-EU: per-vehicle sound power from
    /// rolling and propulsion noise by speed; a stream of vehicles as a line
    /// source with power per metre = vehicle power x vehicles per metre; a
    /// finite line seen from a point over half a sphere (the ground reflects);
    /// a flat excess attenuation per metre for air, ground and the scattering
    /// by what is in the way; and a hook (<see cref="INoiseAttenuation"/>)
    /// for barriers and terrain.
    ///
    /// Plain C#. Deterministic on a platform (fixed visiting order, double
    /// sums); it uses Math.Log10, Math.Pow and Math.Atan, which are not
    /// guaranteed bit-identical across platforms, so the values are read
    /// through whole-number penalties (<see cref="QualityPenalty"/>).
    /// </summary>
    public static class TrafficNoise
    {
        /// <summary>The city-wide noise layer's name (dB(A), about 8 m cells). Land value (#109) and wellbeing read it by this name.</summary>
        public const string LayerName = "noise";

        /// <summary>The fine layer along roads and rail (dB(A), about 2 m cells, only in the strips). Prefer <see cref="LevelAt"/>, which reads it where it has cells.</summary>
        public const string NearLayerName = "noise-near";

        public const float CellMetres = 8f, NearCellMetres = 2f;

        /// <summary>How far either side of a road or railway the fine layer reaches, metres.</summary>
        public const float StripHalfWidth = 24f;

        /// <summary>Levels under this are not kept (they are background), dB(A).</summary>
        public const float FloorDb = 40f;

        /// <summary>Highest level the layers hold, dB(A).</summary>
        public const float MaxDb = 140f;

        /// <summary>No listener is nearer a line than this (half a carriageway), metres.</summary>
        public const float MinDistance = 3f;

        /// <summary>Farthest any line is heard, metres.</summary>
        public const float MaxReach = 500f;

        /// <summary>Air and ground absorption and scattering by what is in the way, dB per metre.</summary>
        public const float ExcessDbPerMetre = 0.04f;

        /// <summary>Slowest speed the emission is worked out for (idling and crawling make about this much), km/h.</summary>
        public const float MinKmh = 10f;

        /// <summary>Lorries and buses are taken at no more than this, km/h.</summary>
        public const float HeavyMaxKmh = 90f;

        /// <summary>Homes quieter than this (the WHO guideline for road traffic, Lden) lose nothing, dB(A).</summary>
        public const float QuietDb = 50f;

        /// <summary>Most quality of life (0..100 points) noise takes from a home.</summary>
        public const int MaxQualityPenalty = 25;

        // ---- Emission ------------------------------------------------------

        /// <summary>Two levels added as energies: 60 dB + 60 dB is 63 dB.</summary>
        public static float Sum(float a, float b)
        {
            if (float.IsNegativeInfinity(a)) return b;
            if (float.IsNegativeInfinity(b)) return a;
            return (float)(10.0 * Math.Log10(Math.Pow(10.0, a / 10.0) + Math.Pow(10.0, b / 10.0)));
        }

        /// <summary>Sound power of one car, van or bike at a speed, dB(A): tyres on the road plus the engine.</summary>
        public static float LightVehicleDb(float kmh)
        {
            double v = Math.Max(kmh, MinKmh) / 70.0;
            return Sum((float)(99.0 + 30.0 * Math.Log10(v)), (float)(94.0 + 10.0 * Math.Log10(v)));
        }

        /// <summary>Sound power of one lorry or bus at a speed, dB(A).</summary>
        public static float HeavyVehicleDb(float kmh)
        {
            double v = Math.Min(Math.Max(kmh, MinKmh), HeavyMaxKmh) / 70.0;
            return Sum((float)(104.0 + 30.0 * Math.Log10(v)), (float)(104.0 + 10.0 * Math.Log10(v)));
        }

        /// <summary>Sound power of one train at a speed, dB(A): wheels on the rail plus traction.</summary>
        public static float TrainDb(float kmh)
        {
            double v = Math.Max(kmh, MinKmh) / 80.0;
            return Sum((float)(108.0 + 30.0 * Math.Log10(v)), (float)(102.0 + 10.0 * Math.Log10(v)));
        }

        /// <summary>Sound power of one tram at a speed, dB(A).</summary>
        public static float TramDb(float kmh)
        {
            double v = Math.Max(kmh, MinKmh) / 50.0;
            return Sum((float)(98.0 + 30.0 * Math.Log10(v)), (float)(95.0 + 10.0 * Math.Log10(v)));
        }

        /// <summary>
        /// Sound power per metre of a segment's traffic, dB(A) re 1 pW/m:
        /// each kind's vehicle power times its vehicles per metre, summed.
        /// Negative infinity when nothing moves on it.
        /// </summary>
        public static float LinePowerDb(SegmentTraffic traffic, float lengthMetres, float kmh)
        {
            if (!(lengthMetres > 0f)) return float.NegativeInfinity;
            double sum = 0.0;
            if (traffic.Light > 0f) sum += traffic.Light / lengthMetres * Math.Pow(10.0, LightVehicleDb(kmh) / 10.0);
            if (traffic.Heavy > 0f) sum += traffic.Heavy / lengthMetres * Math.Pow(10.0, HeavyVehicleDb(kmh) / 10.0);
            if (traffic.Trains > 0f) sum += traffic.Trains / lengthMetres * Math.Pow(10.0, TrainDb(kmh) / 10.0);
            if (traffic.Trams > 0f) sum += traffic.Trams / lengthMetres * Math.Pow(10.0, TramDb(kmh) / 10.0);
            return sum > 0.0 ? (float)(10.0 * Math.Log10(sum)) : float.NegativeInfinity;
        }

        // ---- Propagation ---------------------------------------------------

        /// <summary>Level beside a long straight line of <paramref name="powerDb"/> per metre at <paramref name="distance"/> metres, nothing in the way.</summary>
        public static float LevelBeside(float powerDb, float distance)
        {
            double d = Math.Max(distance, MinDistance);
            return (float)(powerDb - 10.0 * Math.Log10(2.0 * d) - ExcessDbPerMetre * d);
        }

        /// <summary>How far a line of <paramref name="powerDb"/> per metre is heard above <see cref="FloorDb"/>, metres (0: nowhere).</summary>
        public static float Reach(float powerDb)
        {
            if (float.IsNaN(powerDb) || LevelBeside(powerDb, MinDistance) < FloorDb) return 0f;
            if (LevelBeside(powerDb, MaxReach) >= FloorDb) return MaxReach;
            float low = MinDistance, high = MaxReach;
            for (int n = 0; n < 24; n++)
            {
                float mid = (low + high) * 0.5f;
                if (LevelBeside(powerDb, mid) >= FloorDb) low = mid;
                else high = mid;
            }

            return high;
        }

        /// <summary>Level at a point from one line, dB(A) (negative infinity past its reach or for a line of no length).</summary>
        public static float LevelFrom(in NoiseLine line, float x, float z, INoiseAttenuation attenuation = null)
        {
            (attenuation as INoiseLineAttenuation)?.BeginLine(line, MaxReach);
            double e = Energy(line, Math.Pow(10.0, line.PowerDb / 10.0), MaxReach, x, z, attenuation);
            return e > 0.0 ? (float)(10.0 * Math.Log10(e)) : float.NegativeInfinity;
        }

        /// <summary>
        /// Sound energy (10^(L/10)) a line of linear power <paramref name="power"/>
        /// per metre leaves at (x, z): a finite line seen over the angle it
        /// spans, I = W' x angle / (2 pi d), less the excess attenuation over
        /// the distance to its nearest point and whatever is in the way. 0 past <paramref name="reach"/>.
        /// </summary>
        static double Energy(in NoiseLine line, double power, float reach, float x, float z, INoiseAttenuation attenuation)
        {
            double dx = line.X1 - line.X0, dz = line.Z1 - line.Z0;
            double length = Math.Sqrt(dx * dx + dz * dz);
            if (length < 1e-3) return 0.0;
            double ux = dx / length, uz = dz / length;
            double ax = line.X0 - x, az = line.Z0 - z;
            double t0 = ax * ux + az * uz;            // along the line, from the foot of the perpendicular to the start
            double t1 = t0 + length;
            double perpendicular = Math.Abs(ax * uz - az * ux);
            double s = Math.Min(Math.Max(-t0, 0.0), length);
            double cx = line.X0 + ux * s, cz = line.Z0 + uz * s;
            double nearest = Math.Sqrt((cx - x) * (cx - x) + (cz - z) * (cz - z));
            if (nearest > reach) return 0.0;

            double d = Math.Max(perpendicular, MinDistance);
            double angle = Math.Atan(t1 / d) - Math.Atan(t0 / d);
            if (!(angle > 0.0)) return 0.0;
            double lost = ExcessDbPerMetre * Math.Max(nearest, MinDistance);
            if (attenuation != null) lost += Math.Max(0f, attenuation.Db((float)cx, (float)cz, x, z));
            return power * angle / (2.0 * Math.PI * d) * Math.Pow(10.0, -lost / 10.0);
        }

        // ---- The layers ----------------------------------------------------

        /// <summary>The city-wide layer (made empty if there is none). Same settings every time.</summary>
        public static NumberLayer Field(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: MaxDb, negligible: 0.01f);

        /// <summary>The fine layer along roads and rail (made empty if there is none).</summary>
        public static NumberLayer Near(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(NearLayerName, NumberLayerKind.Derived, NearCellMetres, baseline: 0f, min: 0f, max: MaxDb, negligible: 0.01f);

        /// <summary>
        /// Rebuilds both layers from the noise lines (in a fixed order: by the
        /// segments' persistent ids). The field gets every line's energy out to
        /// its <see cref="Reach"/>; the near layer, in each line's strip, the
        /// exact sum of the lines whose strips cover the cell, or the field
        /// there when that is louder (the far roads). Levels under
        /// <see cref="FloorDb"/> stay at 0. <paramref name="near"/> may be null.
        /// </summary>
        public static void Build(IReadOnlyList<NoiseLine> lines, NumberLayer field, NumberLayer near, INoiseAttenuation attenuation = null)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (field == null) throw new ArgumentNullException(nameof(field));

            var energy = new Dictionary<int, double[]>();
            for (int n = 0; n < lines.Count; n++)
            {
                NoiseLine line = lines[n];
                float reach = Reach(line.PowerDb);
                if (reach > 0f) Accumulate(field, energy, line, reach, attenuation);
            }

            field.Clear();
            WriteLevels(field, energy, null);
            if (near == null) return;

            var nearEnergy = new Dictionary<int, double[]>();
            for (int n = 0; n < lines.Count; n++)
            {
                NoiseLine line = lines[n];
                float reach = Math.Min(Reach(line.PowerDb), StripHalfWidth);
                if (reach > 0f) Accumulate(near, nearEnergy, line, reach, attenuation);
            }

            near.Clear();
            WriteLevels(near, nearEnergy, field);
        }

        /// <summary>Adds a line's energy to every cell of <paramref name="layer"/>'s grid within <paramref name="reach"/> of it.</summary>
        static void Accumulate(NumberLayer layer, Dictionary<int, double[]> energy, in NoiseLine line, float reach, INoiseAttenuation attenuation)
        {
            double power = Math.Pow(10.0, line.PowerDb / 10.0);
            (attenuation as INoiseLineAttenuation)?.BeginLine(line, reach);
            float minX = Math.Min(line.X0, line.X1) - reach, maxX = Math.Max(line.X0, line.X1) + reach;
            float minZ = Math.Min(line.Z0, line.Z1) - reach, maxZ = Math.Max(line.Z0, line.Z1) + reach;
            int i0 = Math.Max(0, (int)Math.Ceiling((minX - layer.OriginX) / layer.CellSize));
            int j0 = Math.Max(0, (int)Math.Ceiling((minZ - layer.OriginZ) / layer.CellSize));
            int i1 = Math.Min(layer.CellsX - 1, (int)Math.Floor((maxX - layer.OriginX) / layer.CellSize));
            int j1 = Math.Min(layer.CellsZ - 1, (int)Math.Floor((maxZ - layer.OriginZ) / layer.CellSize));
            for (int j = j0; j <= j1; j++)
            {
                float z = layer.CellZ(j);
                for (int i = i0; i <= i1; i++)
                {
                    double e = Energy(line, power, reach, layer.CellX(i), z, attenuation);
                    if (e <= 0.0) continue;
                    int t = (j >> NumberLayer.TileShift) * layer.TilesX + (i >> NumberLayer.TileShift);
                    if (!energy.TryGetValue(t, out double[] tile))
                    {
                        tile = new double[NumberLayer.TileCells];
                        energy[t] = tile;
                    }

                    tile[((j & NumberLayer.TileMask) << NumberLayer.TileShift) + (i & NumberLayer.TileMask)] += e;
                }
            }
        }

        /// <summary>Writes the summed energies as levels, tiles in index order; with <paramref name="under"/>, no cell is quieter than it there.</summary>
        static void WriteLevels(NumberLayer layer, Dictionary<int, double[]> energy, NumberLayer under)
        {
            var tiles = new List<int>(energy.Keys);
            tiles.Sort();
            foreach (int t in tiles)
            {
                double[] tile = energy[t];
                int ti = t % layer.TilesX, tj = t / layer.TilesX;
                for (int c = 0; c < NumberLayer.TileCells; c++)
                {
                    if (!(tile[c] > 0.0)) continue;
                    int i = (ti << NumberLayer.TileShift) + (c & NumberLayer.TileMask);
                    int j = (tj << NumberLayer.TileShift) + (c >> NumberLayer.TileShift);
                    float db = (float)(10.0 * Math.Log10(tile[c]));
                    if (under != null) db = Math.Max(db, under.Sample(layer.CellX(i), layer.CellZ(j)));
                    if (db >= FloorDb) layer.Set(i, j, db);
                }
            }

            layer.Flush();
        }

        /// <summary>
        /// The noise at a point, dB(A) (0 where it is under <see cref="FloorDb"/>):
        /// the fine layer where all four of its cells around the point are
        /// set (along roads and rail), the city-wide layer elsewhere. Reads only;
        /// 0 before the layers are built.
        /// </summary>
        public static float LevelAt(NumberLayerSet layers, float x, float z)
        {
            if (layers == null) return 0f;
            NumberLayer near = layers.Get(NearLayerName);
            if (near != null && !near.IsEmpty)
            {
                float fx = (x - near.OriginX) / near.CellSize, fz = (z - near.OriginZ) / near.CellSize;
                int i = (int)Math.Floor(fx), j = (int)Math.Floor(fz);
                if (near.Get(i, j) > 0f && near.Get(i + 1, j) > 0f && near.Get(i, j + 1) > 0f && near.Get(i + 1, j + 1) > 0f)
                {
                    return near.Sample(x, z);
                }
            }

            NumberLayer field = layers.Get(LayerName);
            return field == null ? 0f : field.Sample(x, z);
        }

        /// <summary>Quality of life (points of 100) noise of <paramref name="db"/> takes from a home: one a decibel over <see cref="QuietDb"/>, at most <see cref="MaxQualityPenalty"/>.</summary>
        public static int QualityPenalty(float db)
        {
            if (!(db > QuietDb)) return 0;
            return Math.Min(MaxQualityPenalty, (int)(db - QuietDb));
        }

        /// <summary>Noise at a home as politics reads it (<c>VoterHousehold.NoiseBp</c>, 0 quiet to 10 000): 0 at <see cref="FloorDb"/>, 10 000 at 75 dB(A).</summary>
        public static int NoiseBp(float db)
        {
            if (!(db > FloorDb)) return 0;
            return Math.Min(10_000, (int)((db - FloorDb) * (10_000f / (75f - FloorDb))));
        }

        /// <summary>The share of land value (thousandths) noise of <paramref name="db"/> leaves: 1000 at <see cref="QuietDb"/> and under, 1 % less a decibel over, at least 700. For land value (#109).</summary>
        public static int LandValuePermille(float db)
        {
            if (!(db > QuietDb)) return 1000;
            return Math.Max(700, 1000 - (int)((db - QuietDb) * 10f));
        }
    }
}
