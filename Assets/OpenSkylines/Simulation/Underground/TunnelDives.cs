using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// The road planner's side of tunnel stretches: where a tunnelled road
    /// dives under water (<see cref="TunnelDive"/>), and, once its profile is
    /// known, where its portals are, so that the build splits each tunnel from
    /// its approaches (<see cref="RoadPlan.TunnelStretches"/>, <see cref="RoadPlan.Breaks"/>).
    /// </summary>
    public static class TunnelDives
    {
        /// <summary>Extra depth under the deepest of the bed, metres.</summary>
        const float Margin = 1f;

        /// <summary>The ramps keep this share of the steepest grade allowed, for rounding along curves.</summary>
        const float GradeShare = 0.9f;

        /// <summary>
        /// Adds the bends (curve parameter, height) that take the piece of the road
        /// between two stops under the water it would otherwise run through.
        /// </summary>
        public static void Plan(TerrainMap map, in Bezier3 curve, (float t, float height) a, (float t, float height) b, CrossSection section,
            float maxGrade, List<(float t, float height)> into)
        {
            if (map == null || b.t - a.t < 1e-4f)
            {
                return;
            }

            Bezier3 piece = curve.Sub(a.t, b.t);
            float3[] profile = RoadGrading.ConstantProfile(piece, a.height, b.height);
            var samples = new List<TunnelDive.Sample>(profile.Length);
            float s = 0f;
            for (int k = 0; k < profile.Length; k++)
            {
                if (k > 0) s += math.distance(profile[k - 1].xz, profile[k].xz);
                bool wet = map.IsWater(profile[k].xz);
                samples.Add(new TunnelDive.Sample
                {
                    S = s,
                    Road = profile[k].y,
                    Ground = map.HeightAt(profile[k].xz),
                    Wet = wet,
                    Surface = wet ? map.WaterSurfaceAt(profile[k].xz) : float.NaN,
                });
            }

            float grade = section.Network == TrackNetwork.Road ? math.min(maxGrade, TunnelRules.Current.RoadMaxGrade) : maxGrade;
            var bends = new List<(float s, float height)>();
            if (!TunnelDive.Bends(samples, a.height, b.height, RoadEngineering.TunnelFrom(section.Class), RoadEngineering.ViaductFrom,
                    grade * GradeShare, Margin, RoadSpec.MinSegmentLength, bends))
            {
                return;
            }

            foreach ((float along, float height) in bends)
            {
                into.Add((math.lerp(a.t, b.t, ParameterAt(samples, along)), height));
            }
        }

        /// <summary>The piece's own parameter (0..1) at a distance along it, from its evenly spaced samples.</summary>
        static float ParameterAt(List<TunnelDive.Sample> samples, float s)
        {
            int n = samples.Count;
            for (int k = 1; k < n; k++)
            {
                if (s <= samples[k].S || k == n - 1)
                {
                    float span = samples[k].S - samples[k - 1].S;
                    float f = span > 1e-6f ? math.saturate((s - samples[k - 1].S) / span) : 0f;
                    return (k - 1 + f) / (n - 1);
                }
            }

            return 1f;
        }

        /// <summary>
        /// The profile of consecutive pieces of a road between two junctions, which
        /// a tunnel runs through as one (a dive's bends are not junctions): assessed
        /// together, each tunnel found becomes a stretch of the plan, and each end
        /// of it short of the group's ends a portal, where the build puts a node.
        /// </summary>
        public sealed class Group
        {
            readonly List<float3> m_Points = new List<float3>();
            readonly List<bool> m_Tunnel = new List<bool>();
            readonly List<float> m_T = new List<float>();

            /// <summary>Adds a piece's profile, between curve parameters t0 and t1, joining the previous piece at its first point.</summary>
            public void Add(float3[] profile, bool[] tunnel, float t0, float t1)
            {
                int first = m_Points.Count > 0 ? 1 : 0;
                for (int k = first; k < profile.Length; k++)
                {
                    m_Points.Add(profile[k]);
                    m_Tunnel.Add(tunnel[k]);
                    m_T.Add(math.lerp(t0, t1, profile.Length > 1 ? k / (float)(profile.Length - 1) : 0f));
                }
            }

            /// <summary>Assesses the group's tunnels into the plan, records their stretches and portals, and empties it.</summary>
            public void Assess(TerrainMap map, RoadPlan plan, CrossSection section, DigMethod? dig, TunnelLayout layout,
                IReadOnlyList<UndergroundVolume> underground, HashSet<int> exempt, bool priced)
            {
                if (m_Points.Count < 2 || map == null)
                {
                    Clear();
                    return;
                }

                float3[] profile = m_Points.ToArray();
                bool[] tunnel = m_Tunnel.ToArray();
                var runs = new List<UndergroundTunnels.Result>();
                plan.Tunnel += UndergroundTunnels.Assess(profile, tunnel, section, dig, layout, underground, exempt, priced, runs);
                float from = RoadEngineering.TunnelFrom(section.Class);
                List<(int first, int last)> found = UndergroundTunnels.Runs(tunnel);
                for (int j = 0; j < found.Count && j < runs.Count; j++)
                {
                    (int first, int last) = found[j];
                    var stretch = new RoadPlan.TunnelStretch { From = m_T[first], To = m_T[last], Run = runs[j] };
                    if (first > 0)
                    {
                        (float t, float height) portal = Portal(map, first - 1, first, from);
                        stretch.From = portal.t;
                        plan.Breaks.Add(portal);
                    }

                    if (last < profile.Length - 1)
                    {
                        (float t, float height) portal = Portal(map, last + 1, last, from);
                        stretch.To = portal.t;
                        plan.Breaks.Add(portal);
                    }

                    plan.TunnelStretches.Add(stretch);
                }

                Clear();
            }

            /// <summary>Where, between a point outside and one inside, the road is exactly deep enough for the tunnel.</summary>
            (float t, float height) Portal(TerrainMap map, int outside, int inside, float from)
            {
                float3 a = m_Points[outside], b = m_Points[inside];
                float da = map.HeightAt(a.xz) - a.y - from;
                float db = map.HeightAt(b.xz) - b.y - from;
                float f = db - da > 1e-6f ? math.saturate(-da / (db - da)) : 1f;
                return (math.lerp(m_T[outside], m_T[inside], f), math.lerp(a.y, b.y, f));
            }

            void Clear()
            {
                m_Points.Clear();
                m_Tunnel.Clear();
                m_T.Clear();
            }
        }
    }
}
