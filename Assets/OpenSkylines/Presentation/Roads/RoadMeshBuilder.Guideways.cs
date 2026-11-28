using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Mathematics;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// The track of future rail (issue #420), drawn by its kind's
    /// <see cref="TrackLook"/>: a maglev's raised concrete guideway beam, which
    /// the train wraps round, with its stators along the top edges; a vacuum
    /// tube's closed steel tube with its pods inside. Ballasted track keeps its
    /// rails and sleepers.
    /// </summary>
    public sealed partial class RoadMeshBuilder
    {
        /// <summary>A maglev guideway's beam: width and height over the formation, metres.</summary>
        const float GuidewayHalfWidth = 1.4f, GuidewayHeight = 1.3f;

        /// <summary>A vacuum tube's outside: half width and height over the formation, metres (a 4 m tube on its saddles).</summary>
        const float TubeHalfWidth = 2.0f, TubeHeight = 4.3f, TubeSaddle = 0.3f;

        /// <summary>How a railway section's track is drawn: its kind's look in the rules in force; ballasted for anything else.</summary>
        static TrackLook TrackLookOf(CrossSection section) =>
            section != null && section.Network == TrackNetwork.Rail && RailSections.RailOf(section) is RailCrossSection rail
                ? RailRules.Current.LookOf(rail.Kind) : TrackLook.Ballasted;

        /// <summary>One track's guideway or tube along a section, centred <paramref name="middle"/> to the right of its centre line.</summary>
        void AddGuidewayTrack(in Bezier3 centre, float length, float middle, TrackLook look)
        {
            // The profile across the track, outside first (x to the right, y up over the formation).
            float2[] profile = look == TrackLook.Tube
                ? new[]
                {
                    new float2(-TubeHalfWidth * 0.6f, TubeSaddle), new float2(-TubeHalfWidth, TubeSaddle + 1.0f), new float2(-TubeHalfWidth, TubeHeight - 1.0f),
                    new float2(-TubeHalfWidth * 0.6f, TubeHeight), new float2(TubeHalfWidth * 0.6f, TubeHeight), new float2(TubeHalfWidth, TubeHeight - 1.0f),
                    new float2(TubeHalfWidth, TubeSaddle + 1.0f), new float2(TubeHalfWidth * 0.6f, TubeSaddle),
                }
                : new[]
                {
                    new float2(-GuidewayHalfWidth * 0.55f, 0f), new float2(-GuidewayHalfWidth, GuidewayHeight * 0.6f), new float2(-GuidewayHalfWidth, GuidewayHeight),
                    new float2(GuidewayHalfWidth, GuidewayHeight), new float2(GuidewayHalfWidth, GuidewayHeight * 0.6f), new float2(GuidewayHalfWidth * 0.55f, 0f),
                };
            int subMesh = look == TrackLook.Tube ? RailSubMesh : ConcreteSubMesh;
            int steps = math.max(1, (int)math.ceil(length / 3f));
            float3 previousP = default, previousR = default;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float3 p = centre.Position(t);
                p.y = m_OnDeck ? p.y : 0f;
                float3 r = centre.Right(t);
                if (i > 0)
                {
                    for (int k = 0; k + 1 < profile.Length; k++)
                    {
                        float2 a = profile[k], b = profile[k + 1];
                        float2 n2 = math.normalizesafe(new float2(-(b.y - a.y), b.x - a.x));   // outward: the profile runs clockwise (up the left side, over, down the right)
                        float3 normal = math.normalizesafe(r * n2.x + new float3(0f, n2.y, 0f));
                        AddQuadFacing(subMesh,
                            previousP + previousR * (middle + a.x) + Up(AsphaltY + a.y), p + r * (middle + a.x) + Up(AsphaltY + a.y),
                            p + r * (middle + b.x) + Up(AsphaltY + b.y), previousP + previousR * (middle + b.x) + Up(AsphaltY + b.y), normal);
                    }
                }

                previousP = p;
                previousR = r;
            }

            if (look == TrackLook.Guideway)
            {
                // The long stators along the beam's top edges.
                foreach (float side in new[] { -1f, 1f })
                {
                    AddOffsetStrip(centre, 0f, 1f, middle + side * (GuidewayHalfWidth - 0.15f), 0.12f, AsphaltY + GuidewayHeight + 0.01f, RailSubMesh, length);
                }
            }
            else
            {
                // The tube's saddles on their footings, every 25 m.
                for (float d = 12.5f; d < length; d += 25f)
                {
                    AddOffsetStrip(centre, (d - 0.4f) / length, (d + 0.4f) / length, middle, TubeHalfWidth * 0.7f, AsphaltY + TubeSaddle, ConcreteSubMesh);
                }
            }
        }
    }
}
