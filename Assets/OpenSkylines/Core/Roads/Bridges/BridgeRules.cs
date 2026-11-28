using System;

namespace OpenSkylines.Core.Roads.Bridges
{
    /// <summary>
    /// What bridges can do and cost: the longest span of each type, prices per
    /// square metre of deck, how deep each deck is, how high pylons and towers
    /// rise, and how much headroom boats get. European defaults; a ruleset's
    /// <c>bridges</c> table overrides them (see docs/RULESETS.md). All metres
    /// and euros, at true scale.
    /// </summary>
    public sealed class BridgeRules
    {
        /// <summary>The rules in force; the defaults until a ruleset sets them.</summary>
        public static BridgeRules Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        static BridgeRules s_Current;

        /// <summary>A road at least this high above the ground goes on a bridge; lower down an embankment is cheaper.</summary>
        public float ViaductFrom = 6f;

        /// <summary>Shortest span: piers closer than this are merged.</summary>
        public float MinSpan = 12f;

        /// <summary>Distance between piers of a low viaduct, metres.</summary>
        public float ViaductSpacing = 30f;

        /// <summary>A pier keeps at least this far from a road, rail, building or channel it may not stand on.</summary>
        public float PierMargin = 2f;

        /// <summary>Headroom over a roof, so a deck never rests on a building.</summary>
        public float BuildingClearance = 2.5f;

        /// <summary>Least gap between still water and the deck's underside where boats do not pass.</summary>
        public float Freeboard = 1f;

        /// <summary>Added to a square metre's price for each metre the deck stands above the ground (taller piers).</summary>
        public double PerMetreHigh = 60.0;

        /// <summary>Price of a foundation for one pier standing in water (cofferdam, piles).</summary>
        public double WaterPierCost = 900_000.0;

        /// <summary>Longest span of each type, metres.</summary>
        public float[] MaxSpan = { 50f, 260f, 550f, 1_100f, 2_000f, 100f, 160f, 170f };

        /// <summary>Main span a player-chosen type is drawn with where nothing forces a longer one, metres.</summary>
        public float[] PreferredMain = { 30f, 80f, 150f, 300f, 600f, 60f, 80f, 100f };

        /// <summary>Price of a square metre of deck of each type at a short span, euros; longer spans cost up to half as much again.</summary>
        public double[] CostPerSquareMetre = { 2_500.0, 3_800.0, 5_500.0, 7_000.0, 9_500.0, 12_000.0, 10_000.0, 13_000.0 };

        /// <summary>
        /// Movable bridges (#39): the least gap between still water and a closed
        /// movable span's underside. Boats taller than that ask it to open; the
        /// channel's own headroom is not needed under it, so it can stay low and cheap.
        /// </summary>
        public float MovableClosedClearance = 4f;

        /// <summary>A vertical lift span's rise from closed to open, metres (its towers stand this much higher); bascules and swings open to the sky.</summary>
        public float LiftRise = 40f;

        /// <summary>Price of the machinery of one movable span (motors, counterweights, controls, barriers and lights), euros.</summary>
        public double MovableMachineryCost = 4_000_000.0;

        /// <summary>
        /// Navigation classes by width of water crossed, narrowest first: water at
        /// least <see cref="NavigationClass.Width"/> wide keeps a channel that wide
        /// free of piers, with that headroom above the water.
        /// </summary>
        public NavigationClass[] Navigation =
        {
            new NavigationClass(25f, 5f, 0.6f, 40f),    // canals and small rivers: pleasure boats
            new NavigationClass(80f, 9.1f, 0.5f, 80f),  // rivers: barges (Rhine headroom)
            new NavigationClass(300f, 25f, 0.4f, 200f), // big rivers and estuaries: coasters
            new NavigationClass(1_000f, 45f, 0.3f, 300f), // estuaries and the sea: ships
        };

        /// <summary>One navigation class: the narrowest water it applies to, its headroom, and its channel.</summary>
        public struct NavigationClass
        {
            public float Width;
            public float Clearance;

            /// <summary>Share of the water's width kept free of piers...</summary>
            public float ChannelShare;

            /// <summary>...up to this many metres.</summary>
            public float MaxChannel;

            public NavigationClass(float width, float clearance, float channelShare, float maxChannel)
            {
                Width = width;
                Clearance = clearance;
                ChannelShare = channelShare;
                MaxChannel = maxChannel;
            }
        }

        public static BridgeRules Default() => new BridgeRules();

        public BridgeRules Clone()
        {
            var c = (BridgeRules)MemberwiseClone();
            c.MaxSpan = (float[])MaxSpan.Clone();
            c.PreferredMain = (float[])PreferredMain.Clone();
            c.CostPerSquareMetre = (double[])CostPerSquareMetre.Clone();
            c.Navigation = (NavigationClass[])Navigation.Clone();
            return c;
        }

        public float MaxSpanOf(BridgeType type) => MaxSpan[(int)type];
        public float PreferredMainOf(BridgeType type) => PreferredMain[(int)type];
        public double CostOf(BridgeType type) => CostPerSquareMetre[(int)type];

        /// <summary>Distance between piers of a viaduct whose deck stands this high: 30 m low down, longer for tall piers.</summary>
        public float SpacingAt(float height) => Math.Max(ViaductSpacing, Math.Min(70f, ViaductSpacing + (height - 15f)));

        /// <summary>
        /// Depth from the road surface to the underside of the deck at mid-span,
        /// where boats and lorries pass under it.
        /// </summary>
        public float DepthAt(BridgeType type, float span) => type switch
        {
            BridgeType.Girder => Math.Max(1.5f, span / 40f),
            BridgeType.Bascule or BridgeType.Swing or BridgeType.VerticalLift => Math.Max(1.5f, span / 35f),
            BridgeType.CableStayed => 2.5f,
            BridgeType.Suspension => Math.Max(3f, Math.Min(8f, span / 120f)),
            _ => 1.5f,
        };

        /// <summary>Depth of a girder over its piers (haunched), metres.</summary>
        public float DepthOverPier(BridgeType type, float span) =>
            type == BridgeType.Girder ? Math.Max(1.5f, span / 20f) : DepthAt(type, span);

        /// <summary>Rise of an arch from its springings to its crown.</summary>
        public float ArchRise(float span) => span / 6f;

        /// <summary>Height of a pylon or tower above the deck.</summary>
        public float TowerHeight(BridgeType type, float span) => type switch
        {
            BridgeType.CableStayed => span * 0.22f,
            BridgeType.Suspension => span * 0.11f,
            BridgeType.VerticalLift => LiftRise + 6f,
            _ => 0f,
        };

        /// <summary>Sag of a suspension bridge's main cable below its tower tops.</summary>
        public float CableSag(float span) => span * 0.1f;

        /// <summary>Half the length of deck a tower stands over at each end of its span, metres (for <see cref="SuperstructureAt"/>).</summary>
        public const float TowerReach = 15f;

        /// <summary>
        /// How far a span's structure rises over its deck at a point
        /// <paramref name="along"/> metres from the span's start, metres
        /// (issue #573, for height limits): the towers of a cable-stayed,
        /// suspension or lift span near its ends, the stays falling to the
        /// deck mid-span, a suspension bridge's main cable, a tied arch's
        /// crown; 0 for spans with nothing over the deck.
        /// </summary>
        public float SuperstructureAt(in BridgeSpan span, float along)
        {
            float length = span.Length;
            if (length <= 0f) return 0f;
            float u = Math.Max(0f, Math.Min(1f, along / length));
            bool atTower = along <= TowerReach || along >= length - TowerReach;
            float tower = TowerHeight(span.Type, length);
            switch (span.Type)
            {
                case BridgeType.Arch:
                    return span.Above ? ArchRise(length) * 4f * u * (1f - u) : 0f;
                case BridgeType.CableStayed:
                    return atTower ? tower : tower * Math.Abs(2f * u - 1f);
                case BridgeType.Suspension:
                    float w = 2f * u - 1f;
                    return atTower ? tower : Math.Max(0f, tower - CableSag(length) * (1f - w * w));
                case BridgeType.VerticalLift:
                    return atTower ? tower : 0f;
                default:
                    return 0f;
            }
        }

        /// <summary>
        /// Headroom over still water under a movable span when open (#39):
        /// unlimited (+infinity) for a bascule or a swing, the closed headroom
        /// plus the lift's rise for a vertical lift. Fixed spans do not open: their closed headroom.
        /// </summary>
        public float OpenClearance(BridgeType type, float closedClearance) => type switch
        {
            BridgeType.Bascule or BridgeType.Swing => float.PositiveInfinity,
            BridgeType.VerticalLift => closedClearance + LiftRise,
            _ => closedClearance,
        };

        /// <summary>The navigation class of water this wide, or null for water too narrow for boats.</summary>
        public NavigationClass? NavigationFor(float width)
        {
            NavigationClass? found = null;
            foreach (NavigationClass c in Navigation)
            {
                if (width >= c.Width && (found == null || c.Width >= found.Value.Width)) found = c;
            }

            return found;
        }

        /// <summary>Price of one span in a game: deck area by type and span, more the taller its piers.</summary>
        public double SpanCost(BridgeType type, float span, float width, float meanHeight)
        {
            double perSquareMetre = CostOf(type);
            if (type != BridgeType.Viaduct)
            {
                perSquareMetre *= 1.0 + 0.5 * Math.Min(1.0, span / Math.Max(1f, MaxSpanOf(type)));
            }

            return span * (double)width * (perSquareMetre + PerMetreHigh * Math.Max(0f, meanHeight));
        }
    }
}
