using System;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>A solid part of a placed structure in world space (issue #571): nothing may stand in it.</summary>
    public readonly struct ClearanceSolid
    {
        /// <summary>Its middle (x, z), the direction of its length (unit), its half sizes along and across that, and its top (world Y).</summary>
        public readonly float X, Z, AxisX, AxisZ, HalfAlong, HalfAcross, Top;

        public ClearanceSolid(float x, float z, float axisX, float axisZ, float halfAlong, float halfAcross, float top)
        {
            X = x;
            Z = z;
            AxisX = axisX;
            AxisZ = axisZ;
            HalfAlong = halfAlong;
            HalfAcross = halfAcross;
            Top = top;
        }
    }

    /// <summary>A short piece of a placed structure's deck in world space (issue #571): from one point to the next, its half width, its underside and top (world Y).</summary>
    public readonly struct ClearanceDeckPiece
    {
        public readonly float X0, Z0, X1, Z1, HalfWidth, Underside, Top;

        public ClearanceDeckPiece(float x0, float z0, float x1, float z1, float halfWidth, float underside, float top)
        {
            X0 = x0;
            Z0 = z0;
            X1 = x1;
            Z1 = z1;
            HalfWidth = halfWidth;
            Underside = underside;
            Top = top;
        }
    }

    /// <summary>
    /// What a landmark structure (a bridge, a viaduct, an aqueduct) keeps
    /// clear (issue #571): asset.toml's <c>[clearance]</c> table. Its solid
    /// parts (towers, piers, anchorages) are boxes nothing may be built in;
    /// under its deck things may stand if they keep the building clearance
    /// below its underside; a new bridge over it keeps its clearance over
    /// the deck's top. Without the table a landmark's whole footprint is
    /// taken as solid, as before. Coordinates are the model's own axes (as
    /// <c>[lights]</c>: glTF's, x to the model's left as seen from its front),
    /// heights above the asset's base (the ground, or sea level with
    /// <c>[structure] datum = "sea"</c>).
    /// <code>
    /// [clearance]
    /// # boxes [x, z, half_x, half_z, top_m]: towers, piers, anchorages
    /// solids = [[0.0, -506.0, 22.0, 9.0, 190.0], [0.0, 506.0, 22.0, 9.0, 190.0]]
    /// # the deck's underside along the model's z axis: [z, underside_m] points, in order
    /// deck = [[-1100.0, 60.0], [0.0, 70.0], [1100.0, 60.0]]
    /// deck_half_width_m = 12.0  # each side of deck_x
    /// deck_x = 0.0
    /// deck_depth_m = 8.0        # underside to the top of the deck (and what stands on it)
    /// </code>
    /// A deck that curves (a viaduct) gives its points as [x, z, underside_m] in
    /// its own order (issue #591), and deck_x is unused.
    /// </summary>
    public sealed class ClearanceSpec
    {
        public const string Table = "clearance";

        /// <summary>Most solids and deck points a table may give (an asset file is untrusted content).</summary>
        public const int MaxSolids = 256, MaxDeckPoints = 512;

        /// <summary>Longest a deck piece is cut to in world space, metres (as bridges' decks are, <c>OverheadClearance.PieceLength</c> is 4 m; landmarks are long).</summary>
        public const float PieceLength = 8f;

        public readonly List<(double X, double Z, double HalfX, double HalfZ, double Top)> Solids = new List<(double, double, double, double, double)>();
        public readonly List<(double Z, double Underside)> Deck = new List<(double, double)>();

        /// <summary>The x of each deck point when the deck curves (points given as [x, z, underside]); empty when it runs along <see cref="DeckX"/>.</summary>
        public readonly List<double> DeckXs = new List<double>();
        public double DeckHalfWidthM = 6.0;
        public double DeckX;
        public double DeckDepthM = 3.0;

        public bool HasDeck => Deck.Count >= 2;

        /// <summary>Reads an asset's <c>[clearance]</c> table; null when it has none. Throws <see cref="ModException"/> when it is wrong.</summary>
        public static ClearanceSpec Read(string id, Dictionary<string, object> asset)
        {
            if (asset == null || !asset.TryGetValue(Table, out object o)) return null;
            if (!(o is Dictionary<string, object> t)) throw new ModException($"{id}: [clearance] must be a table");
            var s = new ClearanceSpec();
            foreach (KeyValuePair<string, object> kv in t)
            {
                switch (kv.Key)
                {
                    case "solids":
                        foreach (List<object> box in Lists(id, kv, 5, MaxSolids))
                        {
                            double hx = N(box[2]), hz = N(box[3]), top = N(box[4]);
                            if (hx <= 0 || hz <= 0 || top <= 0) throw new ModException($"{id}: [clearance] solids need positive half sizes and a top above the base");
                            s.Solids.Add((N(box[0]), N(box[1]), hx, hz, top));
                        }

                        break;
                    case "deck":
                        // [z, underside] along deck_x, z in order; or [x, z, underside] along a curving deck (#591: a viaduct), in the deck's order.
                        bool curved = kv.Value is List<object> first && first.Count > 0 && first[0] is List<object> p0 && p0.Count == 3;
                        foreach (List<object> point in Lists(id, kv, curved ? 3 : 2, MaxDeckPoints))
                        {
                            double px = curved ? N(point[0]) : 0, z = N(point[curved ? 1 : 0]);
                            if (!curved && s.Deck.Count > 0 && z <= s.Deck[s.Deck.Count - 1].Z) throw new ModException($"{id}: [clearance] deck points must run along z in order");
                            if (curved && s.Deck.Count > 0 && Math.Abs(px - s.DeckXs[s.DeckXs.Count - 1]) + Math.Abs(z - s.Deck[s.Deck.Count - 1].Z) < 0.01)
                            {
                                throw new ModException($"{id}: [clearance] deck points must not repeat");
                            }

                            if (curved) s.DeckXs.Add(px);
                            s.Deck.Add((z, N(point[curved ? 2 : 1])));
                        }

                        break;
                    case "deck_half_width_m": s.DeckHalfWidthM = Num(id, kv); break;
                    case "deck_x": s.DeckX = Num(id, kv); break;
                    case "deck_depth_m": s.DeckDepthM = Num(id, kv); break;
                    default: throw new ModException($"{id}: [clearance] has no key '{kv.Key}' (solids, deck, deck_half_width_m, deck_x, deck_depth_m)");
                }
            }

            if (s.Deck.Count == 1) throw new ModException($"{id}: [clearance] deck needs two points or more");
            if (s.DeckHalfWidthM <= 0 || s.DeckHalfWidthM > 200) throw new ModException($"{id}: [clearance] deck_half_width_m must be above 0 and at most 200");
            if (s.DeckDepthM < 0 || s.DeckDepthM > 200) throw new ModException($"{id}: [clearance] deck_depth_m must be 0 to 200");
            return s;
        }

        static IEnumerable<List<object>> Lists(string id, KeyValuePair<string, object> kv, int size, int max)
        {
            if (!(kv.Value is List<object> items)) throw new ModException($"{id}: [clearance] {kv.Key} must be a list");
            if (items.Count > max) throw new ModException($"{id}: [clearance] {kv.Key} has more than {max} entries");
            foreach (object item in items)
            {
                if (!(item is List<object> l) || l.Count != size || !l.TrueForAll(v => v is long || v is double))
                {
                    throw new ModException($"{id}: [clearance] {kv.Key} entries are lists of {size} numbers");
                }

                foreach (object v in l)
                {
                    double d = N(v);
                    if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > 100_000) throw new ModException($"{id}: [clearance] {kv.Key} numbers must be finite and within 100 km");
                }

                yield return l;
            }
        }

        static double N(object v) => Convert.ToDouble(v, CultureInfo.InvariantCulture);

        static double Num(string id, KeyValuePair<string, object> kv) => kv.Value switch
        {
            long l => l,
            double d => d,
            _ => throw new ModException($"{id}: [clearance] {kv.Key} must be a number"),
        };

        /// <summary>Writes the table back (the asset editor's <see cref="AssetDefinition.ToToml"/>).</summary>
        public void Write(TomlWriter w)
        {
            w.Table(Table);
            if (Solids.Count > 0)
            {
                w.Set("solids", Solids.ConvertAll(b => new[] { b.X, b.Z, b.HalfX, b.HalfZ, b.Top }));
            }

            if (HasDeck)
            {
                if (DeckXs.Count == Deck.Count)
                {
                    var points = new List<(double, double, double)>(Deck.Count);
                    for (int i = 0; i < Deck.Count; i++) points.Add((DeckXs[i], Deck[i].Z, Deck[i].Underside));
                    w.Set("deck", points);
                }
                else
                {
                    w.Set("deck", Deck.ConvertAll(p => (p.Z, p.Underside)));
                }

                w.Set("deck_half_width_m", DeckHalfWidthM);
                w.Set("deck_x", DeckX);
                w.Set("deck_depth_m", DeckDepthM);
            }
        }

        /// <summary>
        /// The solids and deck pieces of the asset placed at (x, z), its front
        /// turned <paramref name="yawDegrees"/> clockwise from north, its base at
        /// world Y <paramref name="baseY"/>. The model's x is mirrored as the
        /// game draws glTF models (x negated).
        /// </summary>
        public void Place(float x, float z, float yawDegrees, float baseY, List<ClearanceSolid> solids, List<ClearanceDeckPiece> deck)
        {
            double a = yawDegrees * Math.PI / 180.0;
            float fx = (float)Math.Sin(a), fz = (float)Math.Cos(a);
            float rx = fz, rz = -fx; // the model's game-space +x (glTF -x)
            (float, float) World(double mx, double mz) => (x + rx * (float)-mx + fx * (float)mz, z + rz * (float)-mx + fz * (float)mz);
            if (solids != null)
            {
                foreach ((double sx, double sz, double hx, double hz, double top) in Solids)
                {
                    (float wx, float wz) = World(sx, sz);
                    solids.Add(new ClearanceSolid(wx, wz, fx, fz, (float)hz, (float)hx, baseY + (float)top));
                }
            }

            if (deck == null || !HasDeck) return;
            for (int i = 1; i < Deck.Count; i++)
            {
                (double z0, double u0) = Deck[i - 1];
                (double z1, double u1) = Deck[i];
                bool curved = DeckXs.Count == Deck.Count;
                double x0 = curved ? DeckXs[i - 1] : DeckX, x1 = curved ? DeckXs[i] : DeckX;
                double run = Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
                int pieces = Math.Max(1, Math.Min(4096, (int)Math.Ceiling(run / PieceLength)));
                for (int p = 0; p < pieces; p++)
                {
                    double t0 = p / (double)pieces, t1 = (p + 1) / (double)pieces;
                    (float ax, float az) = World(x0 + (x1 - x0) * t0, z0 + (z1 - z0) * t0);
                    (float bx, float bz) = World(x0 + (x1 - x0) * t1, z0 + (z1 - z0) * t1);
                    double under = Math.Min(u0 + (u1 - u0) * t0, u0 + (u1 - u0) * t1);
                    double over = Math.Max(u0 + (u1 - u0) * t0, u0 + (u1 - u0) * t1) + DeckDepthM;
                    deck.Add(new ClearanceDeckPiece(ax, az, bx, bz, (float)DeckHalfWidthM, baseY + (float)under, baseY + (float)over));
                }
            }
        }
    }
}
