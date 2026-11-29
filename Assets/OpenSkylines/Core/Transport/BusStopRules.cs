using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Transport
{
    /// <summary>Which of the two rules of a bus stop a spot fails (docs/TRANSIT.md, "Where a bus stop may go").</summary>
    [Flags]
    public enum StopRefusal : byte
    {
        None = 0,

        /// <summary>Rule 1: stopping is not permitted on the road.</summary>
        NoStopping = 1,

        /// <summary>Rule 2: pedestrians cannot reach the stop's side of the road.</summary>
        NoPedestrians = 2,
    }

    /// <summary>
    /// The two rules of a bus stop, and nothing else about the place (issue
    /// #824): stopping is permitted on the road, and pedestrians can reach the
    /// stop. Rule 1 comes from the road preset (<c>bus_stops</c> in a presets
    /// file) or else the ruleset's road class (<c>bus_stops</c>; left out,
    /// everywhere but motorways and their slip roads). Pure data and sums: the
    /// game's roads are read by the transport editor.
    /// </summary>
    public sealed partial class BusStopRules
    {
        const int ClassCount = 8;

        /// <summary>How far from its road's height a stop or a cursor may be before the road counts as another level, metres.</summary>
        public const float HeightSlack = 2f;

        /// <summary>What a metre of height beyond <see cref="HeightSlack"/> counts as, in metres across, when picking a stop's road.</summary>
        public const float HeightWeight = 3f;

        /// <summary>A road this far above the ground is on its deck, and one this far below it in a tunnel, metres.</summary>
        public const float DeckAbove = 1.5f, TunnelBelow = 2f;

        /// <summary>A walkway within this of the ground can be walked onto from it, metres.</summary>
        public const float GroundContact = 2f;

        readonly bool[] m_Forbidden = new bool[ClassCount];

        BusStopRules()
        {
            for (int i = 0; i < ClassCount; i++)
            {
                m_Forbidden[i] = !DefaultAllows((RoadClass)i);
            }
        }

        /// <summary>The rules of the ruleset in force; null when none is (tests, before a game starts): the defaults.</summary>
        public static BusStopRules Current { get; set; }

        /// <summary>With no ruleset saying otherwise: everywhere but motorways (their slip roads are motorway too).</summary>
        public static bool DefaultAllows(RoadClass roadClass) => roadClass != RoadClass.Motorway;

        /// <summary>Rules from a ruleset: <paramref name="classes"/> says whether buses may stop on a kind of road, or null to keep the default.</summary>
        public static BusStopRules From(Func<RoadClass, bool?> classes)
        {
            var rules = new BusStopRules();
            for (int i = 0; classes != null && i < ClassCount; i++)
            {
                if (classes((RoadClass)i) is bool allowed)
                {
                    rules.m_Forbidden[i] = !allowed;
                }
            }

            return rules;
        }

        static bool ClassAllows(RoadClass roadClass) =>
            Current == null || (int)roadClass >= ClassCount ? DefaultAllows(roadClass) : !Current.m_Forbidden[(int)roadClass];

        /// <summary>
        /// Rule 1: whether stopping is permitted on a road. Never where no bus
        /// runs (a footway, a cycle track, a railway: <paramref name="carriesBuses"/>
        /// false); else the preset's own say (<paramref name="preset"/>), else the
        /// ruleset's for its class.
        /// </summary>
        public static bool StoppingAllowed(bool carriesBuses, RoadClass roadClass, BusStoppingRule preset) =>
            carriesBuses && (preset == BusStoppingRule.ByClass ? ClassAllows(roadClass) : preset == BusStoppingRule.Allowed);

        /// <summary>Whether people may not walk along a road of this kind at all, shoulders or not.</summary>
        public static bool PedestriansBarred(RoadClass roadClass) => roadClass == RoadClass.Motorway;

        /// <summary>
        /// How good a road is for a stop or cursor <paramref name="across"/> metres
        /// from its centre line and <paramref name="heightGap"/> metres above or
        /// below it (lowest wins): how far off the road it is, with every metre of
        /// height beyond <see cref="HeightSlack"/> counting for
        /// <see cref="HeightWeight"/> across, then the nearer centre line.
        /// </summary>
        public static float PickScore(float across, float halfWidth, float heightGap) =>
            Math.Max(0f, across - halfWidth) + HeightWeight * Math.Max(0f, Math.Abs(heightGap) - HeightSlack) + 0.01f * across;

        /// <summary>
        /// Whether a road at <paramref name="roadY"/> is off the ground there (on a
        /// deck or in a tunnel), so a stop beside it stands at the road's height.
        /// Over water any road above the bed is on a deck.
        /// </summary>
        public static bool OffGround(float roadY, float groundY, bool water) =>
            water ? Math.Abs(roadY - groundY) > 0.1f : roadY - groundY > DeckAbove || groundY - roadY > TunnelBelow;

        /// <summary>The refusal naming the rule or rules failed (English, marked for translation), or null.</summary>
        public static string Message(StopRefusal refusal) => refusal switch
        {
            StopRefusal.NoStopping => Translations.Mark("Stopping is not allowed on this road."),
            StopRefusal.NoPedestrians => Translations.Mark("No way for pedestrians to reach a stop on this side of the road."),
            StopRefusal.NoStopping | StopRefusal.NoPedestrians =>
                Translations.Mark("Stopping is not allowed on this road, and there is no way for pedestrians to reach it."),
            _ => null,
        };

        /// <summary>
        /// Whether walking from <paramref name="start"/> along joined walkways
        /// reaches one that meets the ground: the way to a stop on a deck or in a
        /// tunnel. Each is asked once, in the order they are found.
        /// </summary>
        public static bool ReachesGround<T>(T start, Func<T, bool> meetsGround, Func<T, IEnumerable<T>> joined)
        {
            var seen = new HashSet<T> { start };
            var queue = new Queue<T>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                T at = queue.Dequeue();
                if (meetsGround(at))
                {
                    return true;
                }

                foreach (T next in joined(at))
                {
                    if (seen.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Whether people can walk between a place at <paramref name="stopY"/> and a
        /// street node <paramref name="metres"/> away at <paramref name="nodeY"/>
        /// without going through the air: a stop on a deck or in a tunnel links to
        /// the walking network at its own level (a slope of 12 % and 4 m allowed).
        /// True when either height is unknown (NaN).
        /// </summary>
        public static bool SameWalkingLevel(float stopY, float nodeY, float metres) =>
            float.IsNaN(stopY) || float.IsNaN(nodeY) || Math.Abs(stopY - nodeY) <= 4f + 0.12f * metres;
    }

    /// <summary>What a road preset says about bus stops on it (<c>bus_stops</c>), over its class's rule.</summary>
    public enum BusStoppingRule : byte
    {
        ByClass,
        Allowed,
        Forbidden,
    }
}
