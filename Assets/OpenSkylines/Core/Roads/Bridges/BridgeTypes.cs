using System.Collections.Generic;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// How a span of a bridge carries its deck. Ordered from the cheapest and
    /// shortest to the dearest and longest. Part of the save format.
    /// </summary>
    public enum BridgeType : byte
    {
        /// <summary>Concrete beams on piers about every 30 m: the plain viaduct.</summary>
        Viaduct,

        /// <summary>A continuous steel or concrete box girder, deeper over its piers; spans up to about 260 m.</summary>
        Girder,

        /// <summary>
        /// An arch: under the deck where there is room under it (a valley or a
        /// gorge), or over it as a tied arch where there is not; up to about 550 m.
        /// </summary>
        Arch,

        /// <summary>Pylons with stays fanning down to the deck; up to about 1,100 m.</summary>
        CableStayed,

        /// <summary>Two towers, main cables anchored at the ends and hangers down to the deck; up to about 2,000 m.</summary>
        Suspension,
    }

    /// <summary>What kind of bridge the player asked for. Auto picks the cheapest type that does each span.</summary>
    public enum BridgeStyle : byte
    {
        Auto,
        Viaduct,
        Girder,
        Arch,
        CableStayed,
        Suspension,
    }

    /// <summary>What a bridge passes over.</summary>
    public enum ObstacleKind : byte
    {
        /// <summary>Open water; piers may stand in it, at a price.</summary>
        Water,

        /// <summary>The navigation channel of a river, estuary or the sea: no piers, and boats need headroom.</summary>
        Channel,

        Road,
        Rail,
        Building,

        /// <summary>Anything else built that a pier may not stand on.</summary>
        Structure,
    }

    /// <summary>
    /// Something under the road, as a stretch of its length: from and to in
    /// metres along the road, the height (world Y) the deck's underside must stay
    /// above there, and whether a pier may stand on it.
    /// </summary>
    public struct BridgeObstacle
    {
        public float From;
        public float To;
        public float Top;
        public ObstacleKind Kind;
        public bool NoPiers;

        public BridgeObstacle(ObstacleKind kind, float from, float to, float top, bool noPiers)
        {
            Kind = kind;
            From = from < to ? from : to;
            To = from < to ? to : from;
            Top = top;
            NoPiers = noPiers;
        }
    }

    /// <summary>
    /// One point of a road's profile: metres along the road, the road surface
    /// height, the ground height (the bed, under water) and the water surface
    /// (NaN where dry). World Y, metres.
    /// </summary>
    public struct BridgeStation
    {
        public float Along;
        public float Deck;
        public float Ground;
        public float Water;

        public BridgeStation(float along, float deck, float ground, float water = float.NaN)
        {
            Along = along;
            Deck = deck;
            Ground = ground;
            Water = water;
        }

        public readonly bool Wet => !float.IsNaN(Water) && Water > Ground + 0.05f;
    }

    /// <summary>One span of a bridge, between two supports (piers or abutments), in metres along the road.</summary>
    public struct BridgeSpan
    {
        public float From;
        public float To;
        public BridgeType Type;

        /// <summary>For an arch: the arch rises over the deck (a tied arch) because there is no room under it.</summary>
        public bool Above;

        public readonly float Length => To - From;

        public BridgeSpan(float from, float to, BridgeType type, bool above = false)
        {
            From = from;
            To = to;
            Type = type;
            Above = above;
        }
    }

    /// <summary>One bridge: a stretch of road on structures between two abutments, cut into spans.</summary>
    public sealed class BridgeStructure
    {
        public float From;
        public float To;
        public readonly List<BridgeSpan> Spans = new List<BridgeSpan>();

        /// <summary>Piers standing in water (each needs a foundation in the river or sea bed).</summary>
        public int PiersInWater;

        /// <summary>Price in a game.</summary>
        public double Cost;

        /// <summary>Deck, square metres (every span times the deck's width), for its build time and upkeep (#153).</summary>
        public double DeckArea;

        /// <summary>Of <see cref="DeckArea"/>, the spans longer than a plain viaduct's (girder, arch, cable-stayed, suspension).</summary>
        public double LongSpanDeckArea;

        /// <summary>Height of all its piers together, deck to ground (to the bed under water), metres.</summary>
        public double PierMetres;

        public float Length => To - From;

        /// <summary>The longest span.</summary>
        public BridgeSpan Main
        {
            get
            {
                BridgeSpan main = Spans.Count > 0 ? Spans[0] : default;
                foreach (BridgeSpan s in Spans)
                {
                    if (s.Length > main.Length + 1e-3f || (s.Length > main.Length - 1e-3f && s.Type > main.Type))
                    {
                        main = s;
                    }
                }

                return main;
            }
        }

        /// <summary>Supports between the abutments, in metres along the road.</summary>
        public IEnumerable<float> Piers
        {
            get
            {
                for (int i = 1; i < Spans.Count; i++)
                {
                    yield return Spans[i].From;
                }
            }
        }
    }

    public enum BridgeIssueKind : byte
    {
        /// <summary>The deck is too low over something: boats, a road, a roof.</summary>
        LowClearance,

        /// <summary>A gap no pier can stand in is longer than any bridge type spans.</summary>
        SpanTooLong,

        /// <summary>The bridge type the player chose cannot span the gap.</summary>
        StyleCannotSpan,
    }

    /// <summary>Why a bridge cannot be built as drawn, and by how much.</summary>
    public struct BridgeIssue
    {
        public BridgeIssueKind Kind;

        /// <summary>Metres along the road.</summary>
        public float At;

        /// <summary>LowClearance: metres the deck must rise. Span issues: metres too long.</summary>
        public float Short;

        /// <summary>LowClearance: what it is too low over.</summary>
        public ObstacleKind Over;

        /// <summary>Span issues: the type that fell short.</summary>
        public BridgeType Type;
    }

    /// <summary>Every bridge along a road, what they cost and anything wrong with them.</summary>
    public sealed class BridgeDesign
    {
        public readonly List<BridgeStructure> Structures = new List<BridgeStructure>();
        public readonly List<BridgeIssue> Issues = new List<BridgeIssue>();

        public bool Valid => Issues.Count == 0;

        public double Length
        {
            get
            {
                double total = 0.0;
                foreach (BridgeStructure s in Structures) total += s.Length;
                return total;
            }
        }

        public double Cost
        {
            get
            {
                double total = 0.0;
                foreach (BridgeStructure s in Structures) total += s.Cost;
                return total;
            }
        }

        /// <summary>The longest span of all the bridges (default when there are none).</summary>
        public BridgeSpan Main
        {
            get
            {
                BridgeSpan main = default;
                foreach (BridgeStructure s in Structures)
                {
                    BridgeSpan m = s.Main;
                    if (m.Length > main.Length + 1e-3f || (m.Length > main.Length - 1e-3f && m.Type > main.Type)) main = m;
                }

                return main;
            }
        }

        /// <summary>What building these bridges involves (#153): deck, piers, foundations in water, the longest span.</summary>
        public BridgeQuantities Quantities
        {
            get
            {
                var q = new BridgeQuantities();
                foreach (BridgeStructure s in Structures) q += BridgeQuantities.Of(s);
                return q;
            }
        }

        /// <summary>True where the road is on a bridge, metres along it.</summary>
        public bool OnStructure(float along)
        {
            foreach (BridgeStructure s in Structures)
            {
                if (along >= s.From - 1e-3f && along <= s.To + 1e-3f) return true;
            }

            return false;
        }
    }
}
