using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Simulation.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Decks carried by another structure (issue #34): the barrier between a
    /// deck and the structure's own beside it, and the trusses joining the two
    /// levels of a double deck.
    /// </summary>
    public sealed partial class RoadMeshBuilder
    {
        const float TrussPanel = 8f, ChordHalf = 0.35f, WebHalf = 0.2f;

        /// <summary>
        /// What joins a carried deck (along <paramref name="path"/>, over
        /// <paramref name="spans"/>) to its structure: beside it, a barrier
        /// wall with a fence along the edge facing the structure's own deck;
        /// on another level, a truss each side from one deck to the other.
        /// <paramref name="offset"/> is <see cref="SharedStructure.Offset"/>.
        /// </summary>
        public void AddSharedDeck(BridgePath path, IReadOnlyList<BridgeSpan> spans, float halfWidth, StructureLevel level, float offset,
            float hostHalfWidth, int subMesh = PavementSubMesh)
        {
            if (spans == null || spans.Count == 0 || path.Points.Length < 2)
            {
                return;
            }

            float from = float.MaxValue, to = float.MinValue;
            foreach (BridgeSpan s in spans)
            {
                from = math.min(from, s.From);
                to = math.max(to, s.To);
            }

            int steps = math.max(1, (int)math.ceil((to - from) / TrussPanel));
            if (level == StructureLevel.Beside)
            {
                // The structure's deck is on the left of a deck to its right, and the other way round.
                float lateral = (offset > 0f ? -1f : 1f) * (halfWidth + SharedStructures.Barrier * 0.5f);
                float3 previous = default, previousRail = default;
                for (int k = 0; k <= steps; k++)
                {
                    float along = math.lerp(from, to, k / (float)steps);
                    float3 p = path.PositionAt(along) + Bezier3.RightOf(path.DirectionAt(along)) * lateral;
                    float3 wall = p + Up(-0.5f + 0.6f), rail = p + Up(1.4f);
                    if (k > 0)
                    {
                        AddBeam(subMesh, previous, wall, SharedStructures.Barrier * 0.5f);
                        AddBeam(subMesh, previousRail, rail, 0.05f);
                    }

                    previous = wall;
                    previousRail = rail;
                }

                return;
            }

            // Two levels: the lower deck's underside to the upper deck's underside, a truss each side.
            float lower = level == StructureLevel.Below ? 0f : -offset;
            float upper = level == StructureLevel.Below ? -offset : 0f;
            float reach = math.max(halfWidth, hostHalfWidth) + 0.4f;
            foreach (float side in new[] { -1f, 1f })
            {
                float3 previousBottom = default, previousTop = default;
                for (int k = 0; k <= steps; k++)
                {
                    float along = math.lerp(from, to, k / (float)steps);
                    float3 p = path.PositionAt(along) + Bezier3.RightOf(path.DirectionAt(along)) * (side * reach);
                    float3 bottom = p + Up(lower - RoadEngineering.DeckDepth), top = p + Up(upper - RoadEngineering.DeckDepth);
                    AddBeam(subMesh, bottom, top, WebHalf);
                    if (k > 0)
                    {
                        AddBeam(subMesh, previousBottom, bottom, ChordHalf);
                        AddBeam(subMesh, previousTop, top, ChordHalf);
                        // Diagonals leaning alternately, a Warren truss.
                        if (k % 2 == 1) AddBeam(subMesh, previousBottom, top, WebHalf);
                        else AddBeam(subMesh, previousTop, bottom, WebHalf);
                    }

                    previousBottom = bottom;
                    previousTop = top;
                }
            }
        }
    }
}
