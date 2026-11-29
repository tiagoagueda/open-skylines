using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>Where a tunnel's construction has got to.</summary>
    public enum TunnelConstructionPhase : byte
    {
        /// <summary>Site set up: launch shaft and machine assembly, blasting gear, a casting basin for tube elements.</summary>
        SettingUp,

        /// <summary>The faces advance from the portals (or the trench is dug and the box cast).</summary>
        Digging,

        /// <summary>Dug through: lining, deck, lighting, fans, safety systems.</summary>
        FittingOut,

        /// <summary>Open to traffic.</summary>
        Open,
    }

    /// <summary>A tunnel's construction on one day.</summary>
    public struct TunnelConstructionState
    {
        public TunnelConstructionPhase Phase;

        /// <summary>Share of the whole works done, by time, 0 to 1.</summary>
        public float Progress;

        /// <summary>Share of the length dug from the start portal (where a machine is launched), 0 to 1.</summary>
        public float FromStart;

        /// <summary>Share of the length dug from the end portal (a second blasting face), 0 to 1.</summary>
        public float FromEnd;

        /// <summary>How fast each face advances, metres a day (the dig method in the tunnel's ground).</summary>
        public float MetresPerDay;

        /// <summary>Whole days until it opens.</summary>
        public int DaysLeft;

        /// <summary>Share of the length dug, 0 to 1.</summary>
        public readonly float Dug => Math.Min(1f, FromStart + FromEnd);
    }

    /// <summary>
    /// Tunnel construction over time. A tunnel's works take the days its
    /// design gives (<see cref="TunnelDesigner"/>: the dig method's days in
    /// its ground, plus the fit-out), in three phases: setting up (the
    /// method's set-up days, <see cref="DigRates"/>), digging, and fitting out.
    /// A boring machine is launched from the start portal and bores to the
    /// other; drill and blast attacks from both portals; tube elements are
    /// sunk from the start shore one after the other; cut and cover digs its
    /// trench from the surface, which is closed above the tunnel until the
    /// works are done. The tunnel opens to traffic only at the end. Pure and
    /// deterministic: the state is a function of the elapsed days.
    /// </summary>
    public static class TunnelConstruction
    {
        /// <summary>Least fit-out after digging, days.</summary>
        public const int MinFitOutDays = 60;

        /// <summary>The surface closed beside a cut and cover box, each side, for the trench's walls and the site, metres.</summary>
        public const float SiteMargin = 3f;

        /// <summary>A surface counts as over the works when it is at least this far above the tunnel's road, metres.</summary>
        public const float MinRise = 3f;

        /// <summary>Fit-out after <paramref name="digDays"/> of digging: a quarter of it again, at least <see cref="MinFitOutDays"/>.</summary>
        public static int FitOutDays(int digDays) => Math.Max(MinFitOutDays, Math.Max(0, digDays) / 4);

        /// <summary>The whole works for <paramref name="digDays"/> of digging.</summary>
        public static int TotalDays(int digDays) => Math.Max(0, digDays) + FitOutDays(digDays);

        /// <summary>Of <paramref name="totalDays"/> of works, the days spent digging (the inverse of <see cref="TotalDays"/>).</summary>
        public static int DigDaysOf(int totalDays)
        {
            if (totalDays <= 0)
            {
                return 0;
            }

            int d = totalDays >= MinFitOutDays * 5 ? totalDays * 4 / 5 : Math.Max(0, totalDays - MinFitOutDays);
            while (d > 0 && TotalDays(d) > totalDays) d--;
            while (TotalDays(d + 1) <= totalDays) d++;
            return d;
        }

        /// <summary>Set-up days before a method starts digging.</summary>
        public static int SetupDays(DigMethod method, DigRates rates = null)
        {
            rates ??= DigRates.Current;
            return method switch
            {
                DigMethod.TunnelBoring => rates.TunnelBoringSetupDays,
                DigMethod.DrillAndBlast => rates.DrillAndBlastSetupDays,
                DigMethod.ImmersedTube => rates.ImmersedSetupDays,
                _ => 0,
            };
        }

        /// <summary>How many faces a method digs from at once: two for drill and blast (one from each portal), else one.</summary>
        public static int Faces(DigMethod method) => method == DigMethod.DrillAndBlast ? 2 : 1;

        /// <summary>Whether a method closes the surface above the tunnel while it is built.</summary>
        public static bool ClosesSurface(DigMethod method) => method == DigMethod.CutAndCover;

        /// <summary>
        /// The state of a tunnel <paramref name="length"/> metres long, dug with
        /// <paramref name="method"/> in works of <paramref name="totalDays"/>,
        /// <paramref name="elapsedDays"/> after they started. Works of 0 days
        /// (built at once, or before construction took time) are open.
        /// </summary>
        public static TunnelConstructionState At(DigMethod method, float length, int totalDays, double elapsedDays, DigRates rates = null)
        {
            var state = new TunnelConstructionState();
            if (totalDays <= 0 || elapsedDays >= totalDays)
            {
                state.Phase = TunnelConstructionPhase.Open;
                state.Progress = 1f;
                state.FromStart = Faces(method) == 2 ? 0.5f : 1f;
                state.FromEnd = Faces(method) == 2 ? 0.5f : 0f;
                return state;
            }

            double elapsed = Math.Max(0.0, elapsedDays);
            int digDays = DigDaysOf(totalDays);
            int setup = Math.Min(SetupDays(method, rates), digDays);
            int driving = digDays - setup;
            state.Progress = (float)(elapsed / totalDays);
            state.DaysLeft = (int)Math.Ceiling(totalDays - elapsed - 1e-9);
            state.MetresPerDay = driving > 0 ? Math.Max(0f, length) / Faces(method) / driving : 0f;

            if (elapsed < setup)
            {
                state.Phase = TunnelConstructionPhase.SettingUp;
                return state;
            }

            float dug = driving > 0 ? (float)Math.Min(1.0, (elapsed - setup) / driving) : 1f;
            state.Phase = elapsed < digDays ? TunnelConstructionPhase.Digging : TunnelConstructionPhase.FittingOut;
            if (Faces(method) == 2)
            {
                state.FromStart = state.FromEnd = dug * 0.5f;
            }
            else
            {
                state.FromStart = dug;
            }

            return state;
        }

        /// <summary>
        /// <see cref="At(DigMethod, float, int, double, DigRates)"/> for works
        /// timed at a construction speed (#633): the phases are worked out on
        /// the realistic timeline (set-up and fit-out keep their shares), the
        /// days left and the metres a day are the game's own.
        /// </summary>
        public static TunnelConstructionState At(DigMethod method, float length, int totalDays, double elapsedDays, Setup.ConstructionSpeed speed)
        {
            double stretch = 1000.0 / Setup.ConstructionSpeeds.Permille(speed);
            TunnelConstructionState state = At(method, length, (int)Math.Round(totalDays * stretch), elapsedDays * stretch);
            if (state.Phase != TunnelConstructionPhase.Open)
            {
                state.DaysLeft = (int)Math.Ceiling(totalDays - Math.Max(0.0, elapsedDays) - 1e-9);
                state.MetresPerDay = (float)(state.MetresPerDay * stretch);
            }

            return state;
        }

        /// <summary>
        /// Whether a point <paramref name="p"/> on the surface lies over works
        /// along <paramref name="line"/> (the tunnel's road, absolute heights):
        /// within <paramref name="halfWidth"/> of it on the ground plane, and at
        /// least <see cref="MinRise"/> above it there (so the tunnel's own
        /// approaches, at its level, are not).
        /// </summary>
        public static bool Over(IReadOnlyList<Vector3> line, float halfWidth, Vector3 p)
        {
            if (line == null || line.Count == 0)
            {
                return false;
            }

            float best = float.PositiveInfinity, height = 0f;
            var q = new Vector2(p.X, p.Z);
            for (int i = 0; i < line.Count; i++)
            {
                Vector3 a = line[i], b = i + 1 < line.Count ? line[i + 1] : line[i];
                var a2 = new Vector2(a.X, a.Z);
                Vector2 ab = new Vector2(b.X, b.Z) - a2;
                float lsq = ab.LengthSquared();
                float t = lsq > 1e-8f ? Math.Clamp(Vector2.Dot(q - a2, ab) / lsq, 0f, 1f) : 0f;
                float d = (a2 + ab * t - q).LengthSquared();
                if (d < best)
                {
                    best = d;
                    height = a.Y + (b.Y - a.Y) * t;
                }
            }

            return best <= halfWidth * halfWidth && p.Y >= height + MinRise;
        }

        /// <summary>The name of a phase, in English, marked for translation.</summary>
        public static string PhaseName(TunnelConstructionPhase phase) => phase switch
        {
            TunnelConstructionPhase.SettingUp => Translations.Mark("setting up"),
            TunnelConstructionPhase.Digging => Translations.Mark("digging"),
            TunnelConstructionPhase.FittingOut => Translations.Mark("fitting out"),
            _ => Translations.Mark("open"),
        };
    }
}
