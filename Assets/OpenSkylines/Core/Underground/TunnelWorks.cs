using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>What a piece of a tunnel's safety works is.</summary>
    public enum TunnelWorkKind : byte
    {
        /// <summary>A ventilation shaft from the crown to a fan house on the surface.</summary>
        VentilationShaft,

        /// <summary>A walk-through passage between twin bores.</summary>
        CrossPassage,

        /// <summary>A stair shaft from beside a single bore up to an exit house on the surface.</summary>
        ExitShaft,

        /// <summary>A lay-by niche widening the bore on one side.</summary>
        LayBy,
    }

    /// <summary>One piece of safety works placed along a tunnel.</summary>
    public struct TunnelWork
    {
        public TunnelWorkKind Kind;

        /// <summary>Metres from the start of the route, on the ground plane.</summary>
        public float Along;

        /// <summary>The road surface (or rail level) on the tunnel's axis there.</summary>
        public Vector3 Point;

        /// <summary>The tunnel's direction there, a unit vector on the ground plane (x, z).</summary>
        public Vector2 Forward;

        /// <summary>Which side a lay-by is on: +1 to the right of <see cref="Forward"/>, -1 to the left; 0 otherwise.</summary>
        public int Side;

        /// <summary>The ground over it (absolute elevation), for shafts.</summary>
        public float Surface;

        /// <summary>Right of <see cref="Forward"/> on the ground plane (x, z).</summary>
        public Vector2 Across => new Vector2(Forward.Y, -Forward.X);
    }

    /// <summary>
    /// Places a tunnel's safety works along its route, the number of each as
    /// <see cref="TunnelSafety"/> equips it: ventilation shafts on dry ground,
    /// cross-passages between twin bores and stair shafts from a single bore
    /// spread evenly between the portals, lay-bys in pairs. Gives their sizes
    /// and their clearance envelopes for the underground index. Pure and
    /// deterministic; the presenter draws them and the index holds them.
    /// </summary>
    public static class TunnelWorks
    {
        /// <summary>Ventilation shaft, outside diameter, and the fan house over it (along, across, height).</summary>
        public const float VentilationShaftSize = 8f;
        public const float FanHouseLength = 16f, FanHouseWidth = 12f, FanHouseHeight = 7f;

        /// <summary>Stair shaft, outside, and the exit house over it.</summary>
        public const float ExitShaftSize = 6f;
        public const float ExitHouseSize = 7f, ExitHouseHeight = 3.5f;

        /// <summary>Ground between a single bore's wall and its stair shaft.</summary>
        public const float ExitShaftGap = 2f;

        /// <summary>Cross-passage, outside: width and height (inside about 2 m by 2.5 m, the directive asks 1.5 by 2.25).</summary>
        public const float CrossPassageWidth = 3f, CrossPassageHeight = 3.5f;

        /// <summary>Lay-by niche: length, depth beyond the bore wall and height.</summary>
        public const float LayByLength = 40f, LayByDepth = 3.5f, LayByHeight = 5.5f;

        /// <summary>The owner detail of works volumes: this plus the <see cref="TunnelWorkKind"/> (bores use 0 and their number).</summary>
        public const int Detail = 100;

        /// <summary>Whether an owner detail of a tunnel volume is one of its works, and which.</summary>
        public static bool IsWork(int detail, out TunnelWorkKind kind)
        {
            kind = (TunnelWorkKind)Math.Max(0, detail - Detail);
            return detail >= Detail && detail <= Detail + (int)TunnelWorkKind.LayBy;
        }

        /// <summary>The name of a kind of works, in English, marked for translation.</summary>
        public static string Name(TunnelWorkKind kind) => kind switch
        {
            TunnelWorkKind.VentilationShaft => Translations.Mark("Tunnel ventilation shaft"),
            TunnelWorkKind.CrossPassage => Translations.Mark("Tunnel cross-passage"),
            TunnelWorkKind.ExitShaft => Translations.Mark("Tunnel emergency exit shaft"),
            _ => Translations.Mark("Tunnel lay-by"),
        };

        /// <summary>
        /// The brief the equipment rules read for a tunnel along
        /// <paramref name="route"/> (road surface or rails, absolute heights),
        /// as <see cref="TunnelDesigner.Design"/> builds it.
        /// </summary>
        public static TunnelBrief Brief(IReadOnlyList<Vector3> route, in TunnelSection section, bool rail, bool twoWayBore, bool hardShoulder,
            Func<float, float, float> surface, Func<float, float, float> water)
        {
            var brief = new TunnelBrief
            {
                Section = section,
                Rail = rail,
                TwoWayBore = twoWayBore && section.Bores < 2,
                HardShoulder = hardShoulder,
                Grade = TunnelDesigner.SteepestGrade(route),
            };

            for (int i = 1; i < route.Count; i++)
            {
                float piece = Flat(route[i - 1], route[i]);
                brief.Length += piece;
                Vector3 mid = (route[i - 1] + route[i]) * 0.5f;
                if (UnderWater(mid.X, mid.Z, surface, water))
                {
                    brief.UnderWater += piece;
                }
            }

            float mean = 0f, max = 0f;
            int n = 0;
            foreach (Vector3 p in route)
            {
                if (UnderWater(p.X, p.Z, surface, water))
                {
                    continue;
                }

                float d = Math.Max(0f, Top(p, surface) - p.Y);
                mean += d;
                max = Math.Max(max, d);
                n++;
            }

            brief.MeanDepth = n > 0 ? mean / n : 0f;
            brief.MaxDepth = max;
            return brief;
        }

        /// <summary>
        /// Places the works <paramref name="equipment"/> counts along
        /// <paramref name="route"/>: cross-passages and stair shafts evenly
        /// between the portals (never more than the exit spacing apart);
        /// ventilation shafts likewise but moved to the nearest dry ground
        /// when their spot is under open water; lay-bys in pairs, one each
        /// side, evenly. In order along the route, kind by kind.
        /// </summary>
        public static List<TunnelWork> Place(IReadOnlyList<Vector3> route, in TunnelEquipment equipment,
            Func<float, float, float> surface, Func<float, float, float> water, List<TunnelWork> into = null)
        {
            into ??= new List<TunnelWork>();
            if (route == null || route.Count < 2)
            {
                return into;
            }

            var along = new float[route.Count];
            for (int i = 1; i < route.Count; i++) along[i] = along[i - 1] + Flat(route[i - 1], route[i]);
            float length = along[route.Count - 1];
            if (length <= 1f)
            {
                return into;
            }

            // Ventilation shafts: evenly, on dry ground.
            int shafts = equipment.VentilationShafts;
            var taken = new List<float>();
            for (int i = 1; i <= shafts; i++)
            {
                float d = DryNear(route, along, length * i / (shafts + 1), surface, water, taken);
                if (float.IsNaN(d))
                {
                    continue;
                }

                taken.Add(d);
                into.Add(At(route, along, d, TunnelWorkKind.VentilationShaft, 0, surface));
            }

            Even(route, along, length, equipment.CrossPassages, TunnelWorkKind.CrossPassage, surface, into);
            Even(route, along, length, equipment.ExitShafts, TunnelWorkKind.ExitShaft, surface, into);

            int pairs = equipment.LayBys / 2;
            for (int i = 1; i <= pairs; i++)
            {
                float d = length * i / (pairs + 1);
                into.Add(At(route, along, d, TunnelWorkKind.LayBy, 1, surface));
                into.Add(At(route, along, d, TunnelWorkKind.LayBy, -1, surface));
            }

            return into;
        }

        /// <summary>
        /// The clearance envelopes of one piece of works on a tunnel with these
        /// bores: a shaft from the crown up to the surface (a stair shaft beside
        /// the bore, with its adit), a passage between each pair of round or
        /// horseshoe bores (a box's cells share a wall, so none), a niche beside
        /// the bore. Owner detail <see cref="Detail"/> plus the kind.
        /// </summary>
        public static void Volumes(UndergroundOwner tunnel, in TunnelSection section, in TunnelWork w, List<UndergroundVolume> into)
        {
            var owner = new UndergroundOwner(UndergroundKind.Tunnel, tunnel.Index, Detail + (int)w.Kind);
            Vector2 f = w.Forward, x = w.Across;
            float crown = w.Point.Y + section.CentreAbove + section.OuterHeight * 0.5f;
            float halfWidth = section.TotalWidth * 0.5f;
            switch (w.Kind)
            {
                case TunnelWorkKind.VentilationShaft:
                    if (w.Surface > crown + 0.5f)
                    {
                        into.Add(UndergroundVolume.Box(owner, w.Point.X, w.Point.Z, f, VentilationShaftSize, VentilationShaftSize, w.Surface, crown));
                    }

                    break;

                case TunnelWorkKind.ExitShaft:
                {
                    float off = ExitShaftOffset(section);
                    float bottom = w.Point.Y - 0.5f;
                    if (w.Surface > bottom + 1f)
                    {
                        into.Add(UndergroundVolume.Box(owner, w.Point.X + x.X * off, w.Point.Z + x.Y * off,
                            f, ExitShaftSize, ExitShaftSize, w.Surface, bottom));
                    }

                    // The adit from the bore's wall to the shaft.
                    float y = w.Point.Y + CrossPassageHeight * 0.5f - 0.3f;
                    var a = new Vector3(w.Point.X + x.X * halfWidth, y, w.Point.Z + x.Y * halfWidth);
                    var b = new Vector3(w.Point.X + x.X * (halfWidth + ExitShaftGap), y, w.Point.Z + x.Y * (halfWidth + ExitShaftGap));
                    into.Add(new UndergroundVolume(owner, a, b, CrossPassageWidth * 0.5f, CrossPassageHeight * 0.5f));
                    break;
                }

                case TunnelWorkKind.CrossPassage:
                    if (section.Shape == TunnelShape.Box)
                    {
                        break;
                    }

                    for (int bore = 0; bore + 1 < section.Bores; bore++)
                    {
                        float from = section.BoreOffset(bore) + section.OuterWidth * 0.5f;
                        float to = section.BoreOffset(bore + 1) - section.OuterWidth * 0.5f;
                        if (to - from < 0.1f)
                        {
                            continue;
                        }

                        float y = w.Point.Y + CrossPassageHeight * 0.5f - 0.3f;
                        var a = new Vector3(w.Point.X + x.X * from, y, w.Point.Z + x.Y * from);
                        var b = new Vector3(w.Point.X + x.X * to, y, w.Point.Z + x.Y * to);
                        into.Add(new UndergroundVolume(owner, a, b, CrossPassageWidth * 0.5f, CrossPassageHeight * 0.5f));
                    }

                    break;

                case TunnelWorkKind.LayBy:
                {
                    float off = w.Side * (halfWidth + LayByDepth * 0.5f);
                    into.Add(UndergroundVolume.Box(owner, w.Point.X + x.X * off, w.Point.Z + x.Y * off, f, LayByLength, LayByDepth,
                        w.Point.Y + LayByHeight - 0.5f, w.Point.Y - 0.5f));
                    break;
                }
            }
        }

        /// <summary>Where a stair shaft's centre is, across from the tunnel's axis (to the right).</summary>
        public static float ExitShaftOffset(in TunnelSection section) => section.TotalWidth * 0.5f + ExitShaftGap + ExitShaftSize * 0.5f;

        static void Even(IReadOnlyList<Vector3> route, float[] along, float length, int count, TunnelWorkKind kind,
            Func<float, float, float> surface, List<TunnelWork> into)
        {
            for (int i = 1; i <= count; i++)
            {
                into.Add(At(route, along, length * i / (count + 1), kind, 0, surface));
            }
        }

        /// <summary>The nearest distance to <paramref name="wanted"/> over dry ground, at least a shaft's size from those taken; NaN when none.</summary>
        static float DryNear(IReadOnlyList<Vector3> route, float[] along, float wanted, Func<float, float, float> surface,
            Func<float, float, float> water, List<float> taken)
        {
            const float Step = 10f;
            float length = along[along.Length - 1];
            int steps = (int)Math.Ceiling(length / Step) + 1;
            for (int s = 0; s <= steps; s++)
            {
                for (int sign = 1; sign >= -1; sign -= 2)
                {
                    float d = wanted + sign * s * Step;
                    if (d < 0f || d > length || (s == 0 && sign < 0))
                    {
                        continue;
                    }

                    Vector3 p = PointAt(route, along, d, out _);
                    if (UnderWater(p.X, p.Z, surface, water) || Near(taken, d, FanHouseLength * 2f))
                    {
                        continue;
                    }

                    return d;
                }
            }

            return float.NaN;
        }

        static bool Near(List<float> taken, float d, float within)
        {
            foreach (float t in taken)
            {
                if (Math.Abs(t - d) < within) return true;
            }

            return false;
        }

        static TunnelWork At(IReadOnlyList<Vector3> route, float[] along, float d, TunnelWorkKind kind, int side, Func<float, float, float> surface)
        {
            Vector3 p = PointAt(route, along, d, out Vector2 forward);
            return new TunnelWork { Kind = kind, Along = d, Point = p, Forward = forward, Side = side, Surface = Top(p, surface) };
        }

        /// <summary>The route's point <paramref name="d"/> metres along it, and its direction there.</summary>
        static Vector3 PointAt(IReadOnlyList<Vector3> route, float[] along, float d, out Vector2 forward)
        {
            int i = 1;
            while (i < route.Count - 1 && along[i] < d) i++;
            Vector3 a = route[i - 1], b = route[i];
            float span = along[i] - along[i - 1];
            float t = span > 1e-4f ? Math.Clamp((d - along[i - 1]) / span, 0f, 1f) : 0f;
            var dir = new Vector2(b.X - a.X, b.Z - a.Z);
            forward = dir.LengthSquared() > 1e-8f ? Vector2.Normalize(dir) : Vector2.UnitY;
            return Vector3.Lerp(a, b, t);
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(b.X - a.X, b.Z - a.Z).Length();

        static float Top(Vector3 p, Func<float, float, float> surface) => surface != null ? surface(p.X, p.Z) : p.Y;

        /// <summary>Under open water there, as the dig planner counts it (more than half a metre deep).</summary>
        static bool UnderWater(float x, float z, Func<float, float, float> surface, Func<float, float, float> water)
        {
            if (water == null)
            {
                return false;
            }

            float w = water(x, z);
            float top = surface != null ? surface(x, z) : 0f;
            return !float.IsNaN(w) && w - top > 0.5f;
        }
    }
}
