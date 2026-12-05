using System.Collections.Generic;
using OpenSquare.Core.Roads.Bridges;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// What the pick key (issue #694) can find under the cursor, in the order
    /// it wins: things that stand at a point (a transport stop, depot or car
    /// park) before the lines, dams and roads that run past them, and the painted zone only where nothing is built.
    /// </summary>
    public enum PickKind
    {
        Prop,
        ServiceBuilding,
        TransportFacility,
        UtilityFacility,
        UtilityLine,
        Dam,
        Road,
        Zone,
    }

    /// <summary>One thing under the cursor: what it is and how far from the cursor, metres (0 on it).</summary>
    public readonly struct PickCandidate
    {
        public readonly PickKind Kind;
        public readonly float Distance;

        public PickCandidate(PickKind kind, float distance)
        {
            Kind = kind;
            Distance = distance;
        }
    }

    /// <summary>The Unity-free half of <c>PickTool</c>, so it can be tested.</summary>
    public static class PickChoice
    {
        /// <summary>The candidate to take: the first kind in <see cref="PickKind"/>'s order, the nearest of that kind; -1 for none.</summary>
        public static int Choose(IReadOnlyList<PickCandidate> candidates)
        {
            int best = -1;
            for (int i = 0; candidates != null && i < candidates.Count; i++)
            {
                if (best < 0 || candidates[i].Kind < candidates[best].Kind ||
                    candidates[i].Kind == candidates[best].Kind && candidates[i].Distance < candidates[best].Distance)
                {
                    best = i;
                }
            }

            return best;
        }

        /// <summary>The bridge choice that builds a span of this type again.</summary>
        public static BridgeStyle StyleOf(BridgeType type) => type switch
        {
            BridgeType.Viaduct => BridgeStyle.Viaduct,
            BridgeType.Girder => BridgeStyle.Girder,
            BridgeType.Arch => BridgeStyle.Arch,
            BridgeType.CableStayed => BridgeStyle.CableStayed,
            BridgeType.Suspension => BridgeStyle.Suspension,
            BridgeType.Bascule => BridgeStyle.Bascule,
            BridgeType.Swing => BridgeStyle.Swing,
            BridgeType.VerticalLift => BridgeStyle.VerticalLift,
            _ => BridgeStyle.Auto,
        };
    }
}
