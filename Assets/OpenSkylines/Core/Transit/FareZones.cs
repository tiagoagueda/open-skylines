using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Fare zones as rings round a centre (Lisbon's old Carris coroas, the
    /// Paris and London zones): zone 1 inside the first ring, zone 2 between
    /// the first and the second, and so on; everything beyond the last ring
    /// is the outermost zone. A stop belongs to the zone it stands in.
    /// </summary>
    public sealed class FareZones
    {
        /// <summary>Most rings a town may draw.</summary>
        public const int MaxRings = 8;

        /// <summary>Narrowest a ring may be, metres.</summary>
        public const float MinRingMetres = 200f;

        public float CentreX;
        public float CentreZ;

        /// <summary>Outer radius of each ring, metres, strictly increasing.</summary>
        public readonly List<float> Rings = new List<float>();

        /// <summary>Zones on the map: one more than the rings (the land beyond the last).</summary>
        public int Count => Rings.Count + 1;

        /// <summary>The zone of a point, 1 for the centre.</summary>
        public int ZoneOf(float x, float z)
        {
            double dx = x - CentreX, dz = z - CentreZ;
            double d = Math.Sqrt(dx * dx + dz * dz);
            for (int i = 0; i < Rings.Count; i++)
            {
                if (d <= Rings[i])
                {
                    return i + 1;
                }
            }

            return Rings.Count + 1;
        }

        /// <summary>
        /// Zones a ride or journey covers between the stops it touches: from
        /// the innermost to the outermost, so a ride from zone 3 to zone 1
        /// covers three. Stops the graph does not know count as zone 1.
        /// </summary>
        public int ZonesCovered(TransitGraph graph, IEnumerable<long> stops)
        {
            int min = int.MaxValue, max = 0;
            foreach (long key in stops)
            {
                TransitGraph.Stop s = graph?.StopOf(key);
                int zone = s == null ? 1 : ZoneOf(s.X, s.Z);
                min = Math.Min(min, zone);
                max = Math.Max(max, zone);
            }

            return max == 0 ? 1 : max - min + 1;
        }

        /// <summary>
        /// The points of ring <paramref name="ring"/>'s circle on the ground (x, z), closed (the
        /// first point again at the end), <paramref name="segments"/> pieces; for the lines map (#567).
        /// </summary>
        public List<(float x, float z)> Outline(int ring, int segments = 96)
        {
            var points = new List<(float x, float z)>();
            if (ring < 0 || ring >= Rings.Count) return points;
            segments = Math.Max(8, segments);
            double r = Rings[ring];
            for (int i = 0; i <= segments; i++)
            {
                double a = 2 * Math.PI * (i % segments) / segments;
                points.Add(((float)(CentreX + r * Math.Cos(a)), (float)(CentreZ + r * Math.Sin(a))));
            }

            return points;
        }

        /// <summary>
        /// Where each zone's number is drawn on the lines map (#567): zone 1 at the centre, each
        /// further zone halfway across its band to the south of the centre (south: -z), the
        /// outermost zone half a band beyond the last ring. In zone order.
        /// </summary>
        public List<(float x, float z, int zone)> LabelPoints()
        {
            var labels = new List<(float x, float z, int zone)> { (CentreX, CentreZ, 1) };
            for (int i = 0; i < Rings.Count; i++)
            {
                float inner = Rings[i];
                float outer = i + 1 < Rings.Count ? Rings[i + 1] : inner + (i > 0 ? inner - Rings[i - 1] : inner) * 0.5f;
                float mid = i + 1 < Rings.Count ? (inner + outer) / 2f : outer;
                labels.Add((CentreX, CentreZ - mid, i + 2));
            }

            return labels;
        }

        public FareZones Clone()
        {
            var c = new FareZones { CentreX = CentreX, CentreZ = CentreZ };
            c.Rings.AddRange(Rings);
            return c;
        }

        /// <summary>Why these rings are not allowed (English, marked for translation), or null.</summary>
        public static string Check(IReadOnlyList<float> rings)
        {
            if (rings == null)
            {
                return null;
            }

            if (rings.Count > MaxRings)
            {
                return Translations.Mark("Too many fare zones.");
            }

            float last = 0f;
            foreach (float r in rings)
            {
                if (float.IsNaN(r) || float.IsInfinity(r) || r < last + MinRingMetres)
                {
                    return Translations.T("Each fare zone ring must be at least {0} wider than the one inside it.", Setup.DisplayUnits.Length(MinRingMetres));
                }

                last = r;
            }

            return null;
        }
    }

    /// <summary>
    /// The fares the player (or whoever runs the buses, by the ruleset's
    /// <c>networks.transit</c>) set over the ruleset's: a single ticket, a
    /// monthly pass, a price for each zone beyond the first, and the zones.
    /// Without <see cref="Custom"/> prices are the ruleset's; the zones and
    /// their price apply either way. Saved with the transport network.
    /// </summary>
    public sealed class FarePolicy
    {
        public const long MaxSingleCents = 2_000;
        public const long MaxMonthlyPassCents = 30_000;
        public const long MaxPerZoneCents = 1_000;

        /// <summary>The single ticket and the pass are the player's, not the ruleset's.</summary>
        public bool Custom;

        public long SingleCents;
        public long MonthlyPassCents;

        /// <summary>What each zone beyond the first adds to a ticket, cents.</summary>
        public long PerZoneCents;

        /// <summary>The rings, or null for one zone over the whole map.</summary>
        public FareZones Zones;

        /// <summary>Why these prices are not allowed (English, marked for translation), or null.</summary>
        public string Check()
        {
            if (SingleCents < 0 || SingleCents > MaxSingleCents)
            {
                return Translations.Mark("That single ticket price is out of range.");
            }

            if (MonthlyPassCents < 0 || MonthlyPassCents > MaxMonthlyPassCents)
            {
                return Translations.Mark("That monthly pass price is out of range.");
            }

            if (PerZoneCents < 0 || PerZoneCents > MaxPerZoneCents)
            {
                return Translations.Mark("That price per extra zone is out of range.");
            }

            return FareZones.Check(Zones?.Rings);
        }

        /// <summary>
        /// The fares in force: the ruleset's, with this policy's prices when
        /// <see cref="Custom"/>, and its zones. A free ruleset with a price
        /// set charges a flat fare; a policy with no price at all is free.
        /// </summary>
        public FareRules Apply(FareRules ruleset)
        {
            FareRules f = (ruleset ?? new FareRules()).Clone();
            if (Custom)
            {
                f.SingleCents = SingleCents;
                f.MonthlyPassCents = MonthlyPassCents;
                if (SingleCents == 0 && PerZoneCents == 0 && f.PerKmCents == 0)
                {
                    f.Kind = FareKind.Free;
                }
                else if (f.Kind == FareKind.Free)
                {
                    f.Kind = FareKind.Flat;
                }
            }

            if (Zones != null && Zones.Rings.Count > 0)
            {
                f.Zones = Zones.Clone();
                f.PerZoneCents = PerZoneCents;
            }

            return f;
        }

        /// <summary>A policy that starts from the fares in force: what the fares panel edits.</summary>
        public static FarePolicy From(FareRules current, FarePolicy now)
        {
            var p = new FarePolicy
            {
                Custom = true,
                SingleCents = current.Kind == FareKind.Free ? 0 : current.SingleCents,
                MonthlyPassCents = current.MonthlyPassCents,
                PerZoneCents = now?.PerZoneCents ?? current.PerZoneCents,
                Zones = now?.Zones?.Clone(),
            };
            return p;
        }

        public bool SameAs(FarePolicy o) =>
            o != null && Custom == o.Custom && SingleCents == o.SingleCents && MonthlyPassCents == o.MonthlyPassCents && PerZoneCents == o.PerZoneCents
            && SameZones(Zones, o.Zones);

        static bool SameZones(FareZones a, FareZones b)
        {
            int na = a?.Rings.Count ?? 0, nb = b?.Rings.Count ?? 0;
            if (na != nb)
            {
                return false;
            }

            if (na == 0)
            {
                return true;
            }

            if (a.CentreX != b.CentreX || a.CentreZ != b.CentreZ)
            {
                return false;
            }

            for (int i = 0; i < na; i++)
            {
                if (a.Rings[i] != b.Rings[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
