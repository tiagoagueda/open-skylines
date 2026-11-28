using System;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Roads.Bridges;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// A structure asset whose span opens for boats (#39, <c>[movable]</c>):
    /// Tower Bridge's bascules. The game finds it on the map as a movable
    /// bridge (<see cref="MovableBridges"/>): boats that do not fit under it
    /// shut ask it to open, the traffic across it stops at barriers while it is
    /// open, and its moving parts (nodes named <c>bascule+z</c>, <c>bascule-z</c>,
    /// <c>swingspan</c>, <c>liftspan</c>, driven by <c>bridge</c>) follow it.
    /// <code>
    /// [movable]
    /// kind = "bascule"            # bascule, swing or lift
    /// span_m = 61.0               # the opening, along the road (the model's Z)
    /// width_m = 18.0              # the deck's width
    /// closed_clearance_m = 8.6    # headroom over high water, shut
    /// open_clearance_m = 42.5     # open (0: unlimited, the sky)
    /// motion = 86.0               # a bascule's leaf angle or a swing's turn, degrees; a lift's rise, metres
    /// warning_s = 60              # lights and barriers before it moves
    /// raise_s = 90                # opening and shutting, seconds
    /// lower_s = 90
    /// centre = [0.0, 13.5, 0.0]   # the middle of the opening on the road, model axes
    /// </code>
    /// </summary>
    public sealed class MovableSpec
    {
        public const string Table = "movable";

        public MovableKind Kind = MovableKind.Bascule;
        public double SpanMetres;
        public double WidthMetres;
        public double ClosedClearanceMetres;

        /// <summary>Headroom open; 0 for unlimited.</summary>
        public double OpenClearanceMetres;

        public double Motion;
        public int WarningSeconds = 60;
        public int RaiseSeconds = 90;
        public int LowerSeconds = 90;
        public double CentreX, CentreY, CentreZ;

        public static string KindName(MovableKind kind) => kind switch
        {
            MovableKind.Bascule => "bascule",
            MovableKind.Swing => "swing",
            MovableKind.VerticalLift => "lift",
            _ => "none",
        };

        public static bool TryParseKind(string name, out MovableKind kind)
        {
            foreach (MovableKind k in new[] { MovableKind.Bascule, MovableKind.Swing, MovableKind.VerticalLift })
            {
                if (string.Equals(KindName(k), name, StringComparison.OrdinalIgnoreCase))
                {
                    kind = k;
                    return true;
                }
            }

            kind = MovableKind.None;
            return false;
        }

        /// <summary>Headroom open, metres: +infinity when unlimited.</summary>
        public float OpenClearance => OpenClearanceMetres > 0 ? (float)OpenClearanceMetres : float.PositiveInfinity;

        /// <summary>
        /// The movable bridge this asset makes, standing at (x, y, z) turned by
        /// <paramref name="yawDegrees"/> (clockwise from +Z). glTF is
        /// right-handed and the importer negates X, so the centre's X does too.
        /// </summary>
        public MovableBridgeSite SiteAt(string key, float x, float y, float z, float yawDegrees)
        {
            double a = yawDegrees * Math.PI / 180.0;
            double lx = -CentreX, lz = CentreZ;
            float cx = (float)(x + lx * Math.Cos(a) + lz * Math.Sin(a));
            float cz = (float)(z - lx * Math.Sin(a) + lz * Math.Cos(a));
            MovableBridgeSite s = MovableBridgeSite.Of(Kind, key, cx, (float)(y + CentreY), cz, yawDegrees, (float)SpanMetres, (float)WidthMetres,
                (float)ClosedClearanceMetres, OpenClearance);
            if (Motion > 0) s.Motion = (float)Motion;
            s.WarningSeconds = WarningSeconds;
            s.RaiseSeconds = RaiseSeconds;
            s.LowerSeconds = LowerSeconds;
            return s;
        }

        internal void Write(TomlWriter w)
        {
            w.Table(Table);
            w.Set("kind", KindName(Kind));
            w.Set("span_m", SpanMetres);
            w.Set("width_m", WidthMetres);
            w.Set("closed_clearance_m", ClosedClearanceMetres);
            w.Set("open_clearance_m", OpenClearanceMetres);
            if (Motion > 0) w.Set("motion", Motion);
            w.Set("warning_s", WarningSeconds);
            w.Set("raise_s", RaiseSeconds);
            w.Set("lower_s", LowerSeconds);
            w.Set("centre", (CentreX, CentreY, CentreZ));
        }

        /// <summary>Reads the <c>[movable]</c> table; throws <see cref="ModException"/> with the reason when it is wrong.</summary>
        internal static MovableSpec Read(string id, Dictionary<string, object> t)
        {
            var m = new MovableSpec();
            string kind = t.TryGetValue("kind", out object k) ? Convert.ToString(k, CultureInfo.InvariantCulture) : "bascule";
            if (!TryParseKind(kind, out m.Kind))
            {
                throw new ModException($"{id}: [movable] kind is bascule, swing or lift, not \"{kind}\"");
            }

            double Number(string key, double fallback, double min, double max)
            {
                if (!t.TryGetValue(key, out object v)) return fallback;
                if (!(v is long || v is double || v is int))
                {
                    throw new ModException($"{id}: [movable] {key} must be a number");
                }

                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || d < min || d > max)
                {
                    throw new ModException($"{id}: [movable] {key} must be from {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}");
                }

                return d;
            }

            m.SpanMetres = Number("span_m", 0, 1, 1_000);
            if (!t.ContainsKey("span_m")) throw new ModException($"{id}: [movable] needs span_m, the opening's length");
            m.WidthMetres = Number("width_m", 12, 1, 200);
            m.ClosedClearanceMetres = Number("closed_clearance_m", 4, 0, 200);
            m.OpenClearanceMetres = Number("open_clearance_m", 0, 0, 1_000);
            if (m.OpenClearanceMetres > 0 && m.OpenClearanceMetres < m.ClosedClearanceMetres)
            {
                throw new ModException($"{id}: [movable] open_clearance_m is below closed_clearance_m");
            }

            m.Motion = Number("motion", 0, 0, m.Kind == MovableKind.VerticalLift ? 1_000 : 180);
            m.WarningSeconds = (int)Number("warning_s", 60, 0, 3_600);
            m.RaiseSeconds = (int)Number("raise_s", 90, 1, 3_600);
            m.LowerSeconds = (int)Number("lower_s", 90, 1, 3_600);
            if (t.TryGetValue("centre", out object c))
            {
                if (!(c is List<object> xyz) || xyz.Count != 3 || !xyz.TrueForAll(v => v is long || v is double || v is int))
                {
                    throw new ModException($"{id}: [movable] centre must be [x, y, z]");
                }

                m.CentreX = Convert.ToDouble(xyz[0], CultureInfo.InvariantCulture);
                m.CentreY = Convert.ToDouble(xyz[1], CultureInfo.InvariantCulture);
                m.CentreZ = Convert.ToDouble(xyz[2], CultureInfo.InvariantCulture);
            }

            return m;
        }
    }
}
