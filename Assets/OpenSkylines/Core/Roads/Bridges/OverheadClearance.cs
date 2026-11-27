using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// An oriented rectangle on the ground plane (X, Z), for footprints, pieces
    /// of deck and piers. <see cref="Axis"/> is a unit vector; the rectangle
    /// reaches <see cref="HalfAlong"/> metres along it and <see cref="HalfAcross"/>
    /// metres across it, each way from <see cref="Centre"/>.
    /// </summary>
    public struct PlanBox
    {
        public Vector2 Centre;
        public Vector2 Axis;
        public float HalfAlong;
        public float HalfAcross;

        public PlanBox(Vector2 centre, Vector2 axis, float halfAlong, float halfAcross)
        {
            Centre = centre;
            float length = axis.Length();
            Axis = length > 1e-6f ? axis / length : new Vector2(1f, 0f);
            HalfAlong = Math.Max(0f, halfAlong);
            HalfAcross = Math.Max(0f, halfAcross);
        }

        /// <summary>The box round a straight piece from <paramref name="a"/> to <paramref name="b"/>, <paramref name="halfWidth"/> each side.</summary>
        public static PlanBox Between(Vector2 a, Vector2 b, float halfWidth) =>
            new PlanBox((a + b) * 0.5f, b - a, (b - a).Length() * 0.5f, halfWidth);

        public readonly Vector2 Across => new Vector2(Axis.Y, -Axis.X);

        /// <summary>Whether two boxes overlap by more than <paramref name="tolerance"/> metres (separating axis test); a positive <paramref name="margin"/> grows both first.</summary>
        public static bool Overlap(in PlanBox a, in PlanBox b, float margin = 0f, float tolerance = 0.05f)
        {
            return !Separated(a, b, a.Axis, margin, tolerance) && !Separated(a, b, a.Across, margin, tolerance) &&
                   !Separated(a, b, b.Axis, margin, tolerance) && !Separated(a, b, b.Across, margin, tolerance);
        }

        static bool Separated(in PlanBox a, in PlanBox b, Vector2 axis, float margin, float tolerance)
        {
            float ra = Math.Abs(Vector2.Dot(a.Axis, axis)) * a.HalfAlong + Math.Abs(Vector2.Dot(a.Across, axis)) * a.HalfAcross;
            float rb = Math.Abs(Vector2.Dot(b.Axis, axis)) * b.HalfAlong + Math.Abs(Vector2.Dot(b.Across, axis)) * b.HalfAcross;
            return Math.Abs(Vector2.Dot(b.Centre - a.Centre, axis)) >= ra + rb + 2f * margin - tolerance;
        }
    }

    /// <summary>
    /// A short straight piece of a structure overhead (a bridge or viaduct
    /// deck): where it is in plan and the height of its underside, the lowest
    /// over the piece (so the check errs on the safe side).
    /// </summary>
    public struct OverheadDeck
    {
        public PlanBox Plan;
        public float Underside;

        public OverheadDeck(in PlanBox plan, float underside)
        {
            Plan = plan;
            Underside = underside;
        }
    }

    /// <summary>What may not stand under a structure (<see cref="OverheadClearance.Check"/>).</summary>
    public enum OverheadProblem : byte
    {
        /// <summary>It fits, or there is nothing overhead.</summary>
        None,

        /// <summary>It stands on a pier, tower, abutment or anchorage.</summary>
        Support,

        /// <summary>It is too tall for the room under the deck: <see cref="OverheadVerdict.Short"/> metres too tall.</summary>
        LowClearance,
    }

    /// <summary>The outcome of checking something against the structures over it.</summary>
    public struct OverheadVerdict
    {
        public OverheadProblem Problem;

        /// <summary>Metres too tall, for <see cref="OverheadProblem.LowClearance"/>.</summary>
        public float Short;

        /// <summary>
        /// How tall a thing standing at the base height may be under the lowest
        /// deck over it, its clearance kept; infinite with nothing overhead.
        /// </summary>
        public float Headroom;

        public readonly bool Clear => Problem == OverheadProblem.None;
    }

    /// <summary>
    /// The one rule for anything placed under a structure (issue #35): it may
    /// stand where it fits below the underside of every deck over it less the
    /// clearance its kind needs (vehicles: the road or rail class's clearance;
    /// buildings: <see cref="BridgeRules.BuildingClearance"/>), and never on
    /// the structure's supports (piers, towers, abutments), which keep
    /// <see cref="BridgeRules.PierMargin"/> clear round them. Roads and railways
    /// passing under a bridge are checked where they cross it by the road
    /// editor; facilities, placed assets and growing buildings use this.
    /// Plain arithmetic in a fixed order, so every machine gets the same answer.
    /// Unity-free.
    /// </summary>
    public static class OverheadClearance
    {
        /// <summary>Shortfalls this small (metres) are rounding, not a problem.</summary>
        public const float Tolerance = 0.05f;

        /// <summary>Longest piece a deck is cut into for the check, metres.</summary>
        public const float PieceLength = 4f;

        /// <summary>The lowest underside of the decks over a footprint; +infinity when none is over it.</summary>
        public static float LowestUnderside(IReadOnlyList<OverheadDeck> decks, in PlanBox footprint)
        {
            float lowest = float.PositiveInfinity;
            if (decks == null)
            {
                return lowest;
            }

            for (int i = 0; i < decks.Count; i++)
            {
                if (decks[i].Underside < lowest && PlanBox.Overlap(footprint, decks[i].Plan))
                {
                    lowest = decks[i].Underside;
                }
            }

            return lowest;
        }

        /// <summary>Whether a footprint stands on a support, keeping <paramref name="margin"/> metres from it.</summary>
        public static bool OnSupport(IReadOnlyList<PlanBox> supports, in PlanBox footprint, float margin)
        {
            if (supports == null)
            {
                return false;
            }

            for (int i = 0; i < supports.Count; i++)
            {
                if (PlanBox.Overlap(footprint, supports[i], margin * 0.5f))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// How tall something standing at <paramref name="baseHeight"/> may be
        /// under the decks over its footprint with <paramref name="clearance"/>
        /// kept above it: infinite with nothing overhead, at most 0 where no room is left.
        /// </summary>
        public static float Headroom(IReadOnlyList<OverheadDeck> decks, in PlanBox footprint, float baseHeight, float clearance)
        {
            float under = LowestUnderside(decks, footprint);
            return float.IsPositiveInfinity(under) ? under : under - baseHeight - clearance;
        }

        /// <summary>
        /// Whether something <paramref name="height"/> metres tall standing at
        /// <paramref name="baseHeight"/> on <paramref name="footprint"/> fits
        /// under the structures there with <paramref name="clearance"/> above
        /// it, and keeps <paramref name="margin"/> metres from their supports.
        /// </summary>
        public static OverheadVerdict Check(IReadOnlyList<OverheadDeck> decks, IReadOnlyList<PlanBox> supports, in PlanBox footprint,
            float baseHeight, float height, float clearance, float margin)
        {
            var verdict = new OverheadVerdict { Headroom = Headroom(decks, footprint, baseHeight, clearance) };
            if (OnSupport(supports, footprint, margin))
            {
                verdict.Problem = OverheadProblem.Support;
                return verdict;
            }

            float shortBy = height - verdict.Headroom;
            if (shortBy > Tolerance)
            {
                verdict.Problem = OverheadProblem.LowClearance;
                verdict.Short = shortBy;
            }

            return verdict;
        }

        /// <summary>
        /// Depth from the road surface to the underside of a span's deck at
        /// <paramref name="u"/> (0 at one support, 1 at the next): haunched
        /// girders are deeper over their piers, and an arch under the deck
        /// (<paramref name="archAbove"/> false) fills the room down to its
        /// springings near the supports. Matches <see cref="BridgeDesigner.Underside"/>
        /// and <see cref="BridgeDesigner.ArchFitsUnder"/>.
        /// </summary>
        public static float DepthUnder(BridgeType type, float span, float u, bool archAbove, BridgeRules rules)
        {
            float mid = rules.DepthAt(type, span), pier = rules.DepthOverPier(type, span);
            float v = 2f * Math.Max(0f, Math.Min(1f, u)) - 1f;
            float depth = mid + (pier - mid) * v * v;
            if (type == BridgeType.Arch && !archAbove)
            {
                depth = Math.Max(depth, rules.DepthAt(type, span) + rules.ArchRise(span) * v * v);
            }

            return depth;
        }
    }
}
