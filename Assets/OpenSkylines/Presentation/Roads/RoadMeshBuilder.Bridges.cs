using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Bridges under a road deck, at true scale: piers and abutments, haunched
    /// girders, arches under or over the deck with their columns or hangers,
    /// cable-stayed pylons with their fans of stays, and suspension towers with
    /// their main cables and hangers. Concrete and steel in one submesh,
    /// cables in another.
    /// </summary>
    public sealed partial class RoadMeshBuilder
    {
        const float LegHalf = 0.75f;
        const float StayHalf = 0.12f;
        const float MainCableHalf = 0.35f;
        const float HangerHalf = 0.06f;
        const float RibHalf = 0.8f;

        /// <summary>
        /// The bridges of a road along <paramref name="path"/> (its deck), span by
        /// span in metres along it. Piers stand where one span meets the next;
        /// a gap between spans is road on the ground.
        /// </summary>
        public void AddBridges(BridgePath path, IReadOnlyList<BridgeSpan> spans, float halfWidth,
            int solidSubMesh = PavementSubMesh, int cableSubMesh = MarkingSubMesh)
        {
            if (spans == null || spans.Count == 0 || path.Points.Length < 2)
            {
                return;
            }

            BridgeRules rules = BridgeRules.Current;
            bool onDeck = m_OnDeck;
            m_OnDeck = true;
            try
            {
                for (int i = 0; i < spans.Count; i++)
                {
                    BridgeSpan span = spans[i];
                    bool joinedBefore = i > 0 && math.abs(spans[i - 1].To - span.From) < 0.01f;
                    bool joinedAfter = i < spans.Count - 1 && math.abs(spans[i + 1].From - span.To) < 0.01f;

                    // Structure from and to (for back stays and anchorages).
                    int first = i, last = i;
                    while (first > 0 && math.abs(spans[first - 1].To - spans[first].From) < 0.01f) first--;
                    while (last < spans.Count - 1 && math.abs(spans[last + 1].From - spans[last].To) < 0.01f) last++;
                    float structureFrom = spans[first].From, structureTo = spans[last].To;

                    if (joinedBefore)
                    {
                        float depth = math.max(rules.DepthOverPier(spans[i - 1].Type, spans[i - 1].Length), rules.DepthOverPier(span.Type, span.Length));
                        AddPier(path, span.From, depth, halfWidth, solidSubMesh);
                    }
                    else
                    {
                        AddEnd(path, span.From, rules.DepthOverPier(span.Type, span.Length), halfWidth, solidSubMesh, rules);
                    }

                    if (!joinedAfter)
                    {
                        AddEnd(path, span.To, rules.DepthOverPier(span.Type, span.Length), halfWidth, solidSubMesh, rules);
                    }

                    switch (span.Type)
                    {
                        case BridgeType.Girder:
                            AddGirder(path, span, halfWidth, rules, solidSubMesh);
                            break;
                        case BridgeType.Arch when span.Above:
                            AddArchOver(path, span, halfWidth, rules, solidSubMesh, cableSubMesh);
                            break;
                        case BridgeType.Arch:
                            AddArchUnder(path, span, halfWidth, rules, solidSubMesh);
                            break;
                        case BridgeType.CableStayed:
                            AddCableStayed(path, span, structureFrom, structureTo, halfWidth, rules, solidSubMesh, cableSubMesh);
                            break;
                        case BridgeType.Suspension:
                            AddSuspension(path, span, structureFrom, structureTo, halfWidth, rules, solidSubMesh, cableSubMesh);
                            break;
                        case BridgeType.VerticalLift:
                            // The lift span's towers (#39); the span itself moves (MovableBridgePresenter).
                            AddTower(path, span.From, rules.TowerHeight(BridgeType.VerticalLift, span.Length), halfWidth, solidSubMesh);
                            AddTower(path, span.To, rules.TowerHeight(BridgeType.VerticalLift, span.Length), halfWidth, solidSubMesh);
                            break;
                    }
                }
            }
            finally
            {
                m_OnDeck = onDeck;
            }
        }

        // ------------------------------------------------------------------ supports

        /// <summary>A pier from the ground (or river bed) to the deck's underside: one wall, or two columns under a wide deck.</summary>
        void AddPier(BridgePath path, float along, float depth, float halfWidth, int subMesh)
        {
            float3 p = path.PositionAt(along);
            float top = p.y - depth;
            float ground = MapSession.GroundHeight(p.x, p.z);
            if (top - ground < 0.5f)
            {
                return;
            }

            float3 dir = path.DirectionAt(along), right = Bezier3.RightOf(dir);
            float3 halfAlong = dir * (BridgeRules.Current.PierMargin * 0.4f);
            if (halfWidth > 9f)
            {
                foreach (float side in new[] { -1f, 1f })
                {
                    float3 c = p + right * (side * halfWidth * 0.55f);
                    AddBox(subMesh, new float3(c.x, 0f, c.z), halfAlong, right * 1.25f, ground - 0.5f, top);
                }

                // A cap beam across the columns.
                AddBox(subMesh, new float3(p.x, 0f, p.z), halfAlong * 1.2f, right * (halfWidth * 0.8f), top - 1.6f, top);
            }
            else
            {
                AddBox(subMesh, new float3(p.x, 0f, p.z), halfAlong, right * (halfWidth * 0.6f), ground - 0.5f, top);
            }
        }

        /// <summary>
        /// Where a span ends with no span after it: an abutment against the bank,
        /// or, in the air (a junction or ramp on a viaduct, #164, where the deck
        /// goes on in another segment), a pier under the deck.
        /// </summary>
        void AddEnd(BridgePath path, float along, float depth, float halfWidth, int subMesh, BridgeRules rules)
        {
            float3 p = path.PositionAt(along);
            if (ViaductRamps.Aloft(p.y, MapSession.GroundHeight(p.x, p.z), rules))
            {
                AddPier(path, along, depth, halfWidth, subMesh);
            }
            else
            {
                AddAbutment(path, along, depth, halfWidth, subMesh);
            }
        }

        /// <summary>An abutment: a wall where the bridge meets the bank, down to the ground.</summary>
        void AddAbutment(BridgePath path, float along, float depth, float halfWidth, int subMesh)
        {
            float3 p = path.PositionAt(along);
            float ground = MapSession.GroundHeight(p.x, p.z);
            float top = p.y - 0.2f;
            if (top - ground < 0.5f)
            {
                return;
            }

            float3 dir = path.DirectionAt(along), right = Bezier3.RightOf(dir);
            AddBox(subMesh, new float3(p.x, 0f, p.z), dir * 1.5f, right * halfWidth, ground - 0.5f, top);
        }

        // ------------------------------------------------------------------ girders and arches

        /// <summary>A box girder under the deck, deeper over its piers.</summary>
        void AddGirder(BridgePath path, in BridgeSpan span, float halfWidth, BridgeRules rules, int subMesh)
        {
            float mid = rules.DepthAt(BridgeType.Girder, span.Length), pier = rules.DepthOverPier(BridgeType.Girder, span.Length);
            if (pier <= RoadEngineering.DeckDepth + 0.1f)
            {
                return;
            }

            int steps = math.max(4, (int)math.ceil(span.Length / 6f));
            float half = halfWidth * 0.7f;
            float3 previousL = default, previousR = default, previousLb = default, previousRb = default;
            for (int k = 0; k <= steps; k++)
            {
                float along = math.lerp(span.From, span.To, k / (float)steps);
                float v = 2f * k / steps - 1f;
                float depth = mid + (pier - mid) * v * v;
                float3 p = path.PositionAt(along), right = Bezier3.RightOf(path.DirectionAt(along));
                float3 l = p - right * half + Up(-RoadEngineering.DeckDepth), r = p + right * half + Up(-RoadEngineering.DeckDepth);
                float3 lb = p - right * half + Up(-depth), rb = p + right * half + Up(-depth);
                if (k > 0)
                {
                    AddQuadFacing(subMesh, previousL, l, lb, previousLb, -right);
                    AddQuadFacing(subMesh, previousR, r, rb, previousRb, right);
                    AddQuadFacing(subMesh, previousLb, lb, rb, previousRb, new float3(0f, -1f, 0f));
                }

                previousL = l;
                previousR = r;
                previousLb = lb;
                previousRb = rb;
            }
        }

        /// <summary>Two arch ribs under the deck, springing from the ground at the span's ends, with columns up to the deck.</summary>
        void AddArchUnder(BridgePath path, in BridgeSpan span, float halfWidth, BridgeRules rules, int subMesh)
        {
            float rise = rules.ArchRise(span.Length), depth = rules.DepthAt(BridgeType.Arch, span.Length);
            int steps = math.max(8, (int)math.ceil(span.Length / 8f));
            int columnEvery = math.max(1, steps / 10);
            foreach (float side in new[] { -1f, 1f })
            {
                float3 previous = default;
                for (int k = 0; k <= steps; k++)
                {
                    float along = math.lerp(span.From, span.To, k / (float)steps);
                    float v = 2f * k / steps - 1f;
                    float3 p = path.PositionAt(along), right = Bezier3.RightOf(path.DirectionAt(along));
                    float3 deck = p + right * (side * halfWidth * 0.6f) + Up(-depth);
                    float3 rib = deck + Up(-rise * v * v);
                    if (k > 0)
                    {
                        AddBeam(subMesh, previous, rib, RibHalf);
                    }

                    if (k > 0 && k < steps && k % columnEvery == 0 && deck.y - rib.y > 1f)
                    {
                        AddBeam(subMesh, rib, deck, 0.45f);
                    }

                    previous = rib;
                }
            }
        }

        /// <summary>A tied arch over the deck: two ribs from the deck's edges at the span's ends, hangers down to the deck.</summary>
        void AddArchOver(BridgePath path, in BridgeSpan span, float halfWidth, BridgeRules rules, int subMesh, int cableSubMesh)
        {
            float rise = rules.ArchRise(span.Length);
            int steps = math.max(8, (int)math.ceil(span.Length / 8f));
            float3[] crownLeft = null;
            foreach (float side in new[] { -1f, 1f })
            {
                float3 previous = default;
                var points = new float3[steps + 1];
                for (int k = 0; k <= steps; k++)
                {
                    float along = math.lerp(span.From, span.To, k / (float)steps);
                    float v = 2f * k / steps - 1f;
                    float3 p = path.PositionAt(along), right = Bezier3.RightOf(path.DirectionAt(along));
                    float3 edge = p + right * (side * (halfWidth + 0.6f));
                    float3 rib = edge + Up(rise * (1f - v * v));
                    points[k] = rib;
                    if (k > 0)
                    {
                        AddBeam(subMesh, previous, rib, RibHalf);
                    }

                    if (k > 0 && k < steps)
                    {
                        AddBeam(cableSubMesh, rib, edge, HangerHalf * 1.5f);
                    }

                    previous = rib;
                }

                if (crownLeft == null)
                {
                    crownLeft = points;
                }
                else
                {
                    // Wind bracing between the ribs over the middle half of the span.
                    for (int k = steps / 4; k <= steps * 3 / 4; k += math.max(1, steps / 8))
                    {
                        AddBeam(subMesh, crownLeft[k], points[k], 0.35f);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ cable bridges

        /// <summary>Two pylons at the span's ends, each with a fan of stays to the deck on both sides.</summary>
        void AddCableStayed(BridgePath path, in BridgeSpan span, float structureFrom, float structureTo, float halfWidth, BridgeRules rules,
            int subMesh, int cableSubMesh)
        {
            float height = rules.TowerHeight(BridgeType.CableStayed, span.Length);
            float reach = span.Length * 0.5f * 0.95f;
            int stays = math.clamp((int)(reach / 12f), 3, 16);
            foreach (float end in new[] { span.From, span.To })
            {
                float toward = end == span.From ? 1f : -1f;
                (float3 left, float3 right) = AddTower(path, end, height, halfWidth, subMesh);
                for (int s = 1; s <= stays; s++)
                {
                    float d = reach * s / stays;
                    float anchor = math.lerp(0.7f, 0.98f, s / (float)stays);
                    foreach (float direction in new[] { toward, -toward })
                    {
                        float along = end + direction * d;
                        if (along < structureFrom || along > structureTo)
                        {
                            continue;
                        }

                        float3 p = path.PositionAt(along), r = Bezier3.RightOf(path.DirectionAt(along));
                        float3 baseL = path.PositionAt(end) - Bezier3.RightOf(path.DirectionAt(end)) * (halfWidth + 1f);
                        float3 baseR = path.PositionAt(end) + Bezier3.RightOf(path.DirectionAt(end)) * (halfWidth + 1f);
                        AddBeam(cableSubMesh, math.lerp(baseL, left, anchor), p - r * halfWidth, StayHalf);
                        AddBeam(cableSubMesh, math.lerp(baseR, right, anchor), p + r * halfWidth, StayHalf);
                    }
                }
            }
        }

        /// <summary>Two towers at the span's ends, main cables over them anchored at the bridge's ends, hangers to the deck.</summary>
        void AddSuspension(BridgePath path, in BridgeSpan span, float structureFrom, float structureTo, float halfWidth, BridgeRules rules,
            int subMesh, int cableSubMesh)
        {
            float height = rules.TowerHeight(BridgeType.Suspension, span.Length);
            float sag = math.min(rules.CableSag(span.Length), height - 2f);
            (float3 aLeft, float3 aRight) = AddTower(path, span.From, height, halfWidth, subMesh);
            (float3 bLeft, float3 bRight) = AddTower(path, span.To, height, halfWidth, subMesh);

            int steps = math.max(8, (int)math.ceil(span.Length / 10f));
            foreach ((float3 top0, float3 top1, float side) in new[] { (aLeft, bLeft, -1f), (aRight, bRight, 1f) })
            {
                float3 previous = top0;
                for (int k = 1; k <= steps; k++)
                {
                    float u = k / (float)steps, v = 2f * u - 1f;
                    float3 cable = math.lerp(top0, top1, u) + Up(-sag * (1f - v * v));
                    AddBeam(cableSubMesh, previous, cable, MainCableHalf);
                    if (k < steps)
                    {
                        float along = math.lerp(span.From, span.To, u);
                        float3 deck = path.PositionAt(along) + Bezier3.RightOf(path.DirectionAt(along)) * (side * (halfWidth + 1f));
                        AddBeam(cableSubMesh, cable, deck, HangerHalf);
                    }

                    previous = cable;
                }

                // Back stays down to anchorages at the bridge's ends (or a third of the span out).
                float backFrom = math.max(structureFrom, span.From - span.Length * 0.35f);
                float backTo = math.min(structureTo, span.To + span.Length * 0.35f);
                float3 anchorA = path.PositionAt(backFrom) + Bezier3.RightOf(path.DirectionAt(backFrom)) * (side * (halfWidth + 1f));
                float3 anchorB = path.PositionAt(backTo) + Bezier3.RightOf(path.DirectionAt(backTo)) * (side * (halfWidth + 1f));
                AddBeam(cableSubMesh, top0, anchorA, MainCableHalf);
                AddBeam(cableSubMesh, top1, anchorB, MainCableHalf);
            }
        }

        /// <summary>
        /// A pylon or tower: two legs beside the deck from the ground to
        /// <paramref name="height"/> above it, with cross beams under the deck and
        /// at the top. Returns the tops of the legs.
        /// </summary>
        (float3 left, float3 right) AddTower(BridgePath path, float along, float height, float halfWidth, int subMesh)
        {
            float3 p = path.PositionAt(along);
            float3 dir = path.DirectionAt(along), right = Bezier3.RightOf(dir);
            float ground = MapSession.GroundHeight(p.x, p.z);
            float top = p.y + height;
            float3 left = p - right * (halfWidth + 1f), rightLeg = p + right * (halfWidth + 1f);
            AddBox(subMesh, new float3(left.x, 0f, left.z), dir * LegHalf * 1.6f, right * LegHalf, ground - 0.5f, top);
            AddBox(subMesh, new float3(rightLeg.x, 0f, rightLeg.z), dir * LegHalf * 1.6f, right * LegHalf, ground - 0.5f, top);
            AddBeam(subMesh, new float3(left.x, p.y - 2.5f, left.z), new float3(rightLeg.x, p.y - 2.5f, rightLeg.z), 0.9f);
            AddBeam(subMesh, new float3(left.x, top - 1.5f, left.z), new float3(rightLeg.x, top - 1.5f, rightLeg.z), 0.7f);
            return (new float3(left.x, top, left.z), new float3(rightLeg.x, top, rightLeg.z));
        }

        // ------------------------------------------------------------------ primitives

        /// <summary>A square beam between two points, <paramref name="half"/> metres from its axis to each face.</summary>
        void AddBeam(int subMesh, float3 a, float3 b, float half)
        {
            float3 d = b - a;
            if (math.lengthsq(d) < 1e-6f)
            {
                return;
            }

            d = math.normalize(d);
            float3 side = math.cross(d, new float3(0f, 1f, 0f));
            side = math.lengthsq(side) < 1e-6f ? new float3(1f, 0f, 0f) : math.normalize(side);
            float3 up = math.cross(side, d);
            float3[] offsets = { (side + up) * half, (-side + up) * half, (-side - up) * half, (side - up) * half };
            for (int i = 0; i < 4; i++)
            {
                float3 o0 = offsets[i], o1 = offsets[(i + 1) % 4];
                float3 normal = math.normalizesafe(o0 + o1);
                AddQuadFacing(subMesh, a + o0, b + o0, b + o1, a + o1, normal);
            }
        }

        /// <summary>A quad facing <paramref name="normal"/>, whatever order its corners come in (around its edge).</summary>
        void AddQuadFacing(int subMesh, float3 p0, float3 p1, float3 p2, float3 p3, float3 normal)
        {
            // Unity's front faces wind clockwise, which makes cross(p1-p0, p2-p0) the outward normal.
            if (math.dot(math.cross(p1 - p0, p2 - p0), normal) < 0f)
            {
                (p1, p3) = (p3, p1);
            }

            AddTriangle(subMesh, p0, p1, p2, normal);
            AddTriangle(subMesh, p0, p2, p3, normal);
        }
    }
}
