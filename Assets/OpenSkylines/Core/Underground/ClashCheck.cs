using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenSkylines.Core.Underground
{
    /// <summary>One existing volume that new works run into.</summary>
    public struct Clash
    {
        /// <summary>Index of the existing volume in the list checked against.</summary>
        public int Index;

        public UndergroundOwner Owner;

        /// <summary>Metres the new works would have to go down for their top to pass under it.</summary>
        public float LowerBy;

        /// <summary>Metres the new works would have to go up for their bottom to pass over it.</summary>
        public float RaiseBy;

        /// <summary>Metres of the existing volume inside the new works' envelope, measured along its axis.</summary>
        public float Length;

        public override string ToString() => $"{Owner}: lower {LowerBy:0.0} m or raise {RaiseBy:0.0} m, {Length:0} m affected";
    }

    /// <summary>What a route that clashes could do instead.</summary>
    public struct ClashResolution
    {
        /// <summary>True when nothing is in the way.</summary>
        public bool Clear;

        /// <summary>Metres deeper that clears every clash (NaN when none within the search range).</summary>
        public float Deeper;

        /// <summary>Metres shallower that clears every clash and keeps the cover asked for (NaN when none).</summary>
        public float Shallower;

        /// <summary>True when everything in the way is a utility line that could be moved.</summary>
        public bool CanRelocate;

        /// <summary>Price of moving those lines out of the way, cents.</summary>
        public long RelocateCents;

        /// <summary>Metres of line to move.</summary>
        public float RelocateLength;
    }

    /// <summary>What new works do about something of a given kind in their way (<see cref="ClashCheck.Action"/>).</summary>
    public enum ClashAction : byte
    {
        /// <summary>Not a clash: they pass each other (lines crossing lines, say).</summary>
        Ignore,

        /// <summary>It is moved out of the way at a price (<see cref="ClashCheck.RelocatePerMetreCents"/>).</summary>
        Relocate,

        /// <summary>The works cannot go there.</summary>
        Block,
    }

    /// <summary>The outcome of checking new works of one kind against the city's underground (<see cref="ClashCheck.Judge"/>).</summary>
    public struct ClashVerdict
    {
        /// <summary>True when something that cannot be moved is in the way.</summary>
        public bool Blocked;

        /// <summary>The first thing in the way that cannot be moved (when <see cref="Blocked"/>).</summary>
        public UndergroundOwner BlockedBy;

        /// <summary>How many utility lines (volumes) have to be moved.</summary>
        public int Relocated;

        /// <summary>Metres of line to move, transitions included.</summary>
        public float RelocateLength;

        /// <summary>Price of moving them, cents.</summary>
        public long RelocateCents;

        /// <summary>True when nothing at all is in the way.</summary>
        public readonly bool Clear => !Blocked && Relocated == 0;
    }

    /// <summary>
    /// Checks new underground works against what is already there. Every volume
    /// is cut into straight pieces at most <see cref="PieceLength"/> long; two
    /// pieces clash when their footprints overlap on the ground plane and their
    /// height ranges overlap. Conservative for sloping pieces (the whole height
    /// range of a piece counts), exact for level ones. Plain arithmetic in a
    /// fixed order, so every machine gets the same answer.
    /// </summary>
    public static class ClashCheck
    {
        /// <summary>Longest piece a volume is cut into, metres.</summary>
        public const float PieceLength = 5f;

        /// <summary>Price of diverting a metre of utility line, cents (trench, new pipe or cable, joints, reinstatement).</summary>
        public const long RelocatePerMetreCents = 150_000;

        /// <summary>Line added at each end of a diversion to swing round the works, metres.</summary>
        public const float RelocateTransition = 10f;

        struct Piece
        {
            public Vector2 Centre;
            public Vector2 Along;
            public float HalfLength;
            public float HalfWidth;
            public float Top;
            public float Bottom;
            public float Length;
        }

        /// <summary>
        /// Every existing volume the candidate runs into, at most one entry per
        /// volume, in the order of <paramref name="existing"/>. Volumes of the
        /// candidate's own owner are skipped. <paramref name="margin"/> widens
        /// the candidate's envelope on every side.
        /// </summary>
        public static List<Clash> Find(IReadOnlyList<UndergroundVolume> candidate, IReadOnlyList<UndergroundVolume> existing, float margin = 0f)
        {
            var result = new List<Clash>();
            if (candidate == null || candidate.Count == 0 || existing == null)
            {
                return result;
            }

            var mine = new List<Piece>();
            foreach (UndergroundVolume v in candidate)
            {
                Cut(v, margin, mine);
            }

            Bounds(mine, out Vector2 min, out Vector2 max, out float top, out float bottom);
            var theirs = new List<Piece>();
            for (int i = 0; i < existing.Count; i++)
            {
                UndergroundVolume e = existing[i];
                if (IsOwn(e.Owner, candidate))
                {
                    continue;
                }

                // Broad phase on the whole volume.
                float reach = e.HalfWidth;
                if (Math.Min(e.A.X, e.B.X) - reach > max.X || Math.Max(e.A.X, e.B.X) + reach < min.X
                    || Math.Min(e.A.Z, e.B.Z) - reach > max.Y || Math.Max(e.A.Z, e.B.Z) + reach < min.Y
                    || e.Bottom >= top || e.Top <= bottom)
                {
                    continue;
                }

                theirs.Clear();
                Cut(e, 0f, theirs);
                bool any = false;
                var clash = new Clash { Index = i, Owner = e.Owner };
                foreach (Piece t in theirs)
                {
                    bool hit = false;
                    foreach (Piece m in mine)
                    {
                        if (m.Bottom >= t.Top || m.Top <= t.Bottom || !Overlap(m, t))
                        {
                            continue;
                        }

                        hit = true;
                        clash.LowerBy = Math.Max(clash.LowerBy, m.Top - t.Bottom);
                        clash.RaiseBy = Math.Max(clash.RaiseBy, t.Top - m.Bottom);
                    }

                    if (hit)
                    {
                        any = true;
                        clash.Length += t.Length;
                    }
                }

                if (any)
                {
                    result.Add(clash);
                }
            }

            return result;
        }

        /// <summary>One candidate volume against the existing ones.</summary>
        public static List<Clash> Find(UndergroundVolume candidate, IReadOnlyList<UndergroundVolume> existing, float margin = 0f) =>
            Find(new[] { candidate }, existing, margin);

        /// <summary>
        /// What would clear the clashes: the smallest shift down, the smallest shift
        /// up that keeps the top at least <paramref name="minCover"/> below the
        /// surface (<paramref name="surface"/> gives its height at x, z; null skips
        /// that rule), each searched up to <paramref name="maxShift"/> metres, and
        /// the price of moving the lines in the way when they are all utility lines.
        /// </summary>
        public static ClashResolution Resolve(IReadOnlyList<UndergroundVolume> candidate, IReadOnlyList<UndergroundVolume> existing,
            Func<float, float, float> surface, float minCover, float maxShift = 60f, float margin = 0f)
        {
            List<Clash> clashes = Find(candidate, existing, margin);
            var r = new ClashResolution { Clear = clashes.Count == 0, Deeper = float.NaN, Shallower = float.NaN };
            if (r.Clear)
            {
                r.Deeper = 0f;
                r.Shallower = 0f;
                return r;
            }

            r.Deeper = SearchShift(candidate, existing, clashes, -1, surface, minCover, maxShift, margin);
            r.Shallower = SearchShift(candidate, existing, clashes, +1, surface, minCover, maxShift, margin);

            r.CanRelocate = true;
            foreach (Clash c in clashes)
            {
                if (c.Owner.Kind != UndergroundKind.UtilityLine)
                {
                    r.CanRelocate = false;
                    break;
                }

                r.RelocateLength += c.Length + 2f * RelocateTransition;
            }

            if (r.CanRelocate)
            {
                r.RelocateCents = (long)Math.Round(r.RelocateLength) * RelocatePerMetreCents;
            }
            else
            {
                r.RelocateLength = 0f;
            }

            return r;
        }

        /// <summary>Every kind, as a mask for <see cref="Mask"/>.</summary>
        public const uint AllKinds = uint.MaxValue;

        /// <summary>The bit of one kind in a kind mask (kinds past 31 share the top bit).</summary>
        public static uint Mask(UndergroundKind kind) => 1u << Math.Min(31, (int)kind);

        /// <summary>
        /// What new works of kind <paramref name="works"/> do about an existing
        /// volume of kind <paramref name="inWay"/>. Utility lines cross other
        /// lines at their own depths; a basement ignores the service lines its
        /// developer diverts and the neighbours' basements (plots keep those
        /// apart on the surface); car parks, tunnels and stations move the lines
        /// in their way at a price. Anything else is in the way: a line, car park
        /// or basement never cuts into a tunnel, a car park, a station or a
        /// basement, and kinds added later block by default.
        /// </summary>
        public static ClashAction Action(UndergroundKind works, UndergroundKind inWay)
        {
            switch (works)
            {
                case UndergroundKind.UtilityLine:
                    return inWay == UndergroundKind.UtilityLine ? ClashAction.Ignore : ClashAction.Block;
                case UndergroundKind.Foundation:
                    return inWay == UndergroundKind.UtilityLine || inWay == UndergroundKind.Foundation ? ClashAction.Ignore : ClashAction.Block;
                default:
                    return inWay == UndergroundKind.UtilityLine ? ClashAction.Relocate : ClashAction.Block;
            }
        }

        /// <summary>The kinds that matter to works of kind <paramref name="works"/> (everything not ignored), as a mask.</summary>
        public static uint Relevant(UndergroundKind works)
        {
            uint mask = AllKinds;
            for (int k = 0; k < 31; k++)
            {
                if (Action(works, (UndergroundKind)k) == ClashAction.Ignore)
                {
                    mask &= ~Mask((UndergroundKind)k);
                }
            }

            return mask;
        }

        /// <summary>
        /// Checks new works of kind <paramref name="works"/> against the existing
        /// volumes by the rules of <see cref="Action"/>: the first thing in the
        /// way that cannot be moved, and the length and price of the lines that
        /// can. Same order and arithmetic as <see cref="Find(IReadOnlyList{UndergroundVolume}, IReadOnlyList{UndergroundVolume}, float)"/>.
        /// </summary>
        public static ClashVerdict Judge(IReadOnlyList<UndergroundVolume> candidate, IReadOnlyList<UndergroundVolume> existing, UndergroundKind works,
            float margin = 0f)
        {
            var verdict = new ClashVerdict();
            foreach (Clash c in Find(candidate, existing, margin))
            {
                switch (Action(works, c.Owner.Kind))
                {
                    case ClashAction.Block:
                        if (!verdict.Blocked)
                        {
                            verdict.Blocked = true;
                            verdict.BlockedBy = c.Owner;
                        }

                        break;
                    case ClashAction.Relocate:
                        verdict.Relocated++;
                        verdict.RelocateLength += c.Length + 2f * RelocateTransition;
                        break;
                }
            }

            verdict.RelocateCents = (long)Math.Round(verdict.RelocateLength) * RelocatePerMetreCents;
            return verdict;
        }

        /// <summary>Lowest point of the candidate's top below the surface (positive: underground), or +inf without a surface.</summary>
        public static float Cover(IReadOnlyList<UndergroundVolume> candidate, Func<float, float, float> surface)
        {
            if (surface == null)
            {
                return float.PositiveInfinity;
            }

            float cover = float.PositiveInfinity;
            foreach (UndergroundVolume v in candidate)
            {
                int n = Math.Max(1, (int)Math.Ceiling(v.Length / PieceLength));
                for (int s = 0; s <= n; s++)
                {
                    Vector3 p = Vector3.Lerp(v.A, v.B, s / (float)n);
                    cover = Math.Min(cover, surface(p.X, p.Z) - (p.Y + v.HalfHeight));
                }
            }

            return cover;
        }

        static float SearchShift(IReadOnlyList<UndergroundVolume> candidate, IReadOnlyList<UndergroundVolume> existing, List<Clash> first,
            int sign, Func<float, float, float> surface, float minCover, float maxShift, float margin)
        {
            const float step = 0.1f;
            float shift = 0f;
            List<Clash> clashes = first;
            var moved = new UndergroundVolume[candidate.Count];
            for (int guard = 0; guard < 64; guard++)
            {
                float need = 0f;
                foreach (Clash c in clashes)
                {
                    need = Math.Max(need, sign < 0 ? c.LowerBy : c.RaiseBy);
                }

                // Round up to the step so that touching envelopes are left behind.
                shift += (float)Math.Ceiling((need + 1e-4f) / step) * step;
                if (shift > maxShift)
                {
                    return float.NaN;
                }

                for (int i = 0; i < candidate.Count; i++)
                {
                    moved[i] = candidate[i].Raised(sign * shift);
                }

                if (sign > 0 && Cover(moved, surface) < minCover)
                {
                    return float.NaN;
                }

                clashes = Find(moved, existing, margin);
                if (clashes.Count == 0)
                {
                    return (float)Math.Round(shift, 1);
                }
            }

            return float.NaN;
        }

        static bool IsOwn(UndergroundOwner owner, IReadOnlyList<UndergroundVolume> candidate)
        {
            foreach (UndergroundVolume v in candidate)
            {
                if (v.Owner.Equals(owner))
                {
                    return true;
                }
            }

            return false;
        }

        static void Cut(UndergroundVolume v, float margin, List<Piece> into)
        {
            var a = new Vector2(v.A.X, v.A.Z);
            var b = new Vector2(v.B.X, v.B.Z);
            float length = Vector2.Distance(a, b);
            Vector2 along = length > 1e-4f ? (b - a) / length : Vector2.UnitY;
            int n = Math.Max(1, (int)Math.Ceiling(length / PieceLength));
            for (int s = 0; s < n; s++)
            {
                float t0 = s / (float)n, t1 = (s + 1) / (float)n;
                float y0 = v.A.Y + (v.B.Y - v.A.Y) * t0;
                float y1 = v.A.Y + (v.B.Y - v.A.Y) * t1;
                float pieceLength = length / n;
                into.Add(new Piece
                {
                    Centre = a + along * (length * (t0 + t1) * 0.5f),
                    Along = along,
                    HalfLength = pieceLength * 0.5f + (s == 0 || s == n - 1 ? margin : 0f),
                    HalfWidth = v.HalfWidth + margin,
                    Top = Math.Max(y0, y1) + v.HalfHeight + margin,
                    Bottom = Math.Min(y0, y1) - v.HalfHeight - margin,
                    Length = pieceLength,
                });
            }
        }

        static void Bounds(List<Piece> pieces, out Vector2 min, out Vector2 max, out float top, out float bottom)
        {
            min = new Vector2(float.MaxValue);
            max = new Vector2(float.MinValue);
            top = float.MinValue;
            bottom = float.MaxValue;
            foreach (Piece p in pieces)
            {
                float r = p.HalfLength + p.HalfWidth;
                min = Vector2.Min(min, p.Centre - new Vector2(r));
                max = Vector2.Max(max, p.Centre + new Vector2(r));
                top = Math.Max(top, p.Top);
                bottom = Math.Min(bottom, p.Bottom);
            }
        }

        /// <summary>Separating axis test of two rectangles on the ground plane. Touching is not overlapping.</summary>
        static bool Overlap(in Piece p, in Piece q)
        {
            var pn = new Vector2(-p.Along.Y, p.Along.X);
            var qn = new Vector2(-q.Along.Y, q.Along.X);
            Vector2 d = q.Centre - p.Centre;
            return Within(p.Along, d, p.HalfLength, q, qn)
                && Within(pn, d, p.HalfWidth, q, qn)
                && Within(q.Along, d, q.HalfLength, p, pn)
                && Within(qn, d, q.HalfWidth, p, pn);
        }

        static bool Within(Vector2 axis, Vector2 d, float ownHalf, in Piece other, Vector2 otherNormal)
        {
            float otherHalf = Math.Abs(Vector2.Dot(other.Along, axis)) * other.HalfLength + Math.Abs(Vector2.Dot(otherNormal, axis)) * other.HalfWidth;
            return Math.Abs(Vector2.Dot(d, axis)) < ownHalf + otherHalf - 1e-4f;
        }
    }
}
