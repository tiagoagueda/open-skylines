using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// One stretch of road that plots can face. The zoning code sees roads only
    /// through this, so it does not depend on how the road network stores
    /// them (road types, lanes, junction shapes are the road code's business).
    /// </summary>
    public readonly struct RoadEdge
    {
        /// <summary>Stable key of the stretch, the same on every machine (from its end points); orders the edges.</summary>
        public readonly ulong Key;

        /// <summary>Centre line, end to end (through the junctions).</summary>
        public readonly Bezier3 Curve;

        /// <summary>Half the width from kerb to kerb, pavements included: plots start here.</summary>
        public readonly float HalfWidth;

        /// <summary>Part of the curve, as curve parameters, where buildings may face the road (outside the junctions).</summary>
        public readonly float FrontageStartT;
        public readonly float FrontageEndT;

        public RoadEdge(Bezier3 curve, float halfWidth, float frontageStartT = 0f, float frontageEndT = 1f)
        {
            Curve = curve;
            HalfWidth = halfWidth;
            FrontageStartT = frontageStartT;
            FrontageEndT = frontageEndT;
            Key = KeyOf(curve);
        }

        /// <summary>A key from the end points rounded to 10 cm, the same for the curve in either direction.</summary>
        public static ulong KeyOf(in Bezier3 curve)
        {
            uint a = math.hash((int3)math.round(curve.A * 10f));
            uint d = math.hash((int3)math.round(curve.D * 10f));
            uint b = math.hash((int3)math.round((curve.B + curve.C) * 5f));
            uint lo = math.min(a, d), hi = math.max(a, d);
            return ((ulong)math.hash(new uint3(lo, hi, b)) << 32) | math.hash(new uint3(hi, lo, b));
        }
    }

    /// <summary>Where the zoning code gets the roads from.</summary>
    public interface IRoadFrontageSource
    {
        /// <summary>Changes whenever the roads change, so plots can be rebuilt only then.</summary>
        uint Version { get; }

        /// <summary>Adds every road stretch to the list, in any order.</summary>
        void CollectEdges(List<RoadEdge> edges);
    }

    /// <summary>
    /// A plain list of road stretches: the stand-in road network for tests and
    /// for anything that wants plots before the road network exists.
    /// </summary>
    public sealed class RoadEdgeList : IRoadFrontageSource
    {
        readonly List<RoadEdge> m_Edges = new List<RoadEdge>();

        public uint Version { get; private set; }

        public IReadOnlyList<RoadEdge> Edges => m_Edges;

        public void Add(RoadEdge edge)
        {
            m_Edges.Add(edge);
            Version++;
        }

        /// <summary>A straight road of the given width between two points.</summary>
        public void AddStraight(float3 from, float3 to, float width = RoadSpec.Width) =>
            Add(new RoadEdge(Bezier3.Line(from, to), width * 0.5f));

        public void Clear()
        {
            m_Edges.Clear();
            Version++;
        }

        public void CollectEdges(List<RoadEdge> edges) => edges.AddRange(m_Edges);
    }
}
