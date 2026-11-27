using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>What a lane rule at a junction does. Part of the save format: append only.</summary>
    public enum LaneRuleKind : byte
    {
        /// <summary>The lanes are joined across the junction, whatever the game would have chosen.</summary>
        Connect,

        /// <summary>The lanes are not joined (for <see cref="LaneRule.Vehicles"/> only, when set).</summary>
        Disconnect,
    }

    /// <summary>
    /// What is wrong with a junction's lane rules, worst last. From
    /// <see cref="LaneConnectionProblem.LanesMerge"/> on, the lane connector refuses
    /// the change; from <see cref="LaneConnectionProblem.LaneStranded"/> on, the lane
    /// network ignores the junction's rules and keeps the game's connections.
    /// </summary>
    public enum LaneConnectionProblem : byte
    {
        None,

        /// <summary>A rule names a lane the junction does not have (the road was rebuilt with fewer lanes).</summary>
        NoSuchLane,

        /// <summary>A connection that cannot be made: lanes of kinds that do not join, a U-turn, a banned turn.</summary>
        CannotConnect,

        /// <summary>Two lanes from the same road would run into one lane inside the junction.</summary>
        LanesMerge,

        /// <summary>Two lanes from the same road to the same road would swap over inside the junction.</summary>
        LanesCross,

        /// <summary>A lane coming in would have nowhere to go.</summary>
        LaneStranded,

        /// <summary>A lane going out would be reached from nowhere.</summary>
        LaneUnreached,
    }

    /// <summary>
    /// One rule of the player's at a junction (issue #160, the lane connector; issue
    /// #161, turn bans, uses the same store): join or part the lanes it names. Lanes
    /// are named by road (index of the segment in <see cref="NetworkInput.Segments"/>)
    /// and the lane's index in that road's cross-section (<see cref="NetLane.Index"/>;
    /// a turn pocket has the index of the strip it takes its room from), either one
    /// <see cref="Any"/>. A rule with both lanes named is a lane connection; one with
    /// <see cref="Any"/> lane is a movement rule (all the lanes from one road to another).
    /// </summary>
    [Serializable]
    public struct LaneRule : IEquatable<LaneRule>
    {
        /// <summary>Any road, or any lane of the road.</summary>
        public const int Any = -1;

        public int FromSegment;
        public int FromLane;
        public int ToSegment;
        public int ToLane;
        public LaneRuleKind Kind;

        /// <summary>
        /// Who the rule is for; <see cref="VehicleMask.None"/> for every vehicle. A
        /// <see cref="LaneRuleKind.Disconnect"/> for some vehicles only takes them off
        /// the connection and leaves it to the others. Ignored by <see cref="LaneRuleKind.Connect"/>.
        /// </summary>
        public VehicleMask Vehicles;

        public static LaneRule Connect(int fromSegment, int fromLane, int toSegment, int toLane) =>
            new LaneRule { FromSegment = fromSegment, FromLane = fromLane, ToSegment = toSegment, ToLane = toLane, Kind = LaneRuleKind.Connect };

        public static LaneRule Disconnect(int fromSegment, int fromLane, int toSegment, int toLane) =>
            new LaneRule { FromSegment = fromSegment, FromLane = fromLane, ToSegment = toSegment, ToLane = toLane, Kind = LaneRuleKind.Disconnect };

        /// <summary>Both lanes named: a lane connection, the lane connector's kind of rule.</summary>
        public bool Exact => FromSegment >= 0 && FromLane >= 0 && ToSegment >= 0 && ToLane >= 0;

        /// <summary>A lane connector's rule: both lanes named and for every vehicle.</summary>
        public bool IsLaneConnection => Exact && Vehicles == VehicleMask.None;

        /// <summary>Whether the rule's from end takes in this lane.</summary>
        public bool MatchesFrom(int segment, int lane) => (FromSegment < 0 || FromSegment == segment) && (FromLane < 0 || FromLane == lane);

        /// <summary>Whether the rule's to end takes in this lane.</summary>
        public bool MatchesTo(int segment, int lane) => (ToSegment < 0 || ToSegment == segment) && (ToLane < 0 || ToLane == lane);

        public bool Matches(in LaneLink link) => MatchesFrom(link.FromSegment, link.FromLane) && MatchesTo(link.ToSegment, link.ToLane);

        /// <summary>The same two lanes (or roads), whatever the rule does.</summary>
        public bool SamePair(in LaneRule other) =>
            FromSegment == other.FromSegment && FromLane == other.FromLane && ToSegment == other.ToSegment && ToLane == other.ToLane;

        public bool Equals(LaneRule other) => SamePair(other) && Kind == other.Kind && Vehicles == other.Vehicles;

        public override bool Equals(object obj) => obj is LaneRule other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(FromSegment, FromLane, ToSegment, ToLane, (int)Kind, (int)Vehicles);

        public override string ToString() =>
            $"{Kind} {End(FromSegment, FromLane)} -> {End(ToSegment, ToLane)}" + (Vehicles != VehicleMask.None ? $" ({Vehicles})" : string.Empty);

        static string End(int segment, int lane) => (segment < 0 ? "*" : segment.ToString()) + ":" + (lane < 0 ? "*" : lane.ToString());
    }

    /// <summary>
    /// A way across a junction from one lane to another, as the lane connector sees
    /// it: a connection the junction has, or one it could have. Lanes are named as in
    /// <see cref="LaneRule"/>.
    /// </summary>
    public struct LaneLink
    {
        public int FromSegment;
        public int FromLane;
        public int ToSegment;
        public int ToLane;

        /// <summary>The roads, as arm indices inside the junction.</summary>
        public int FromArm;
        public int ToArm;

        /// <summary>Where the lanes are across their roads, left to right in travel direction, in metres.</summary>
        public float FromLateral;
        public float ToLateral;

        /// <summary>Who may use it.</summary>
        public VehicleMask Allowed;

        /// <summary>The game makes it by itself (from the lanes and their turn markings).</summary>
        public bool Auto;

        public bool Joins(int fromSegment, int fromLane, int toSegment, int toLane) =>
            FromSegment == fromSegment && FromLane == fromLane && ToSegment == toSegment && ToLane == toLane;

        public override string ToString() => $"{FromSegment}:{FromLane} -> {ToSegment}:{ToLane}" + (Auto ? " auto" : string.Empty);
    }

    /// <summary>
    /// The player's lane rules at a junction (issue #160): which connections they add
    /// to or take from the game's, and whether the result is sound. Plain .NET; the lane
    /// network builder hands it the junction's possible connections (<see cref="LaneLink"/>,
    /// the game's own marked <see cref="LaneLink.Auto"/>) and keeps the ones it says.
    /// Deterministic: the result depends only on the links and the rules, in order.
    /// </summary>
    public static class LaneConnections
    {
        /// <summary>Most rules a junction keeps.</summary>
        public const int MaxRules = 96;

        /// <summary>Whether the lane connector refuses a change that leads to this.</summary>
        public static bool Refuses(LaneConnectionProblem problem) => problem >= LaneConnectionProblem.LanesMerge;

        /// <summary>Whether the lane network ignores the junction's rules for this (and keeps the game's connections).</summary>
        public static bool IsFatal(LaneConnectionProblem problem) => problem >= LaneConnectionProblem.LaneStranded;

        static LaneConnectionProblem Worse(LaneConnectionProblem a, LaneConnectionProblem b) => a >= b ? a : b;

        /// <summary>
        /// Applies the rules to the junction's possible connections. Every
        /// <see cref="LaneRuleKind.Connect"/> first (adding the links it matches), then every
        /// <see cref="LaneRuleKind.Disconnect"/> (so a ban wins over a connection). Fills
        /// <paramref name="kept"/> (the link is used), <paramref name="allowed"/> (who may use
        /// it) and <paramref name="added"/> (used only because of a rule), and returns the
        /// worst problem found.
        /// </summary>
        public static LaneConnectionProblem Apply(IReadOnlyList<LaneLink> links, IReadOnlyList<LaneRule> rules,
            bool[] kept, VehicleMask[] allowed, bool[] added)
        {
            int n = links.Count;
            for (int i = 0; i < n; i++)
            {
                kept[i] = links[i].Auto;
                allowed[i] = links[i].Allowed;
                added[i] = false;
            }

            var problem = LaneConnectionProblem.None;
            if (rules == null || rules.Count == 0)
            {
                return problem;
            }

            foreach (LaneRule rule in rules)
            {
                if (rule.Kind != LaneRuleKind.Connect)
                {
                    continue;
                }

                bool matched = false;
                for (int i = 0; i < n; i++)
                {
                    if (!rule.Matches(links[i]))
                    {
                        continue;
                    }

                    matched = true;
                    if (!kept[i])
                    {
                        kept[i] = true;
                        added[i] = true;
                    }
                }

                if (!matched)
                {
                    problem = Worse(problem, Known(rule, links) ? LaneConnectionProblem.CannotConnect : LaneConnectionProblem.NoSuchLane);
                }
            }

            foreach (LaneRule rule in rules)
            {
                if (rule.Kind != LaneRuleKind.Disconnect)
                {
                    continue;
                }

                if (!Known(rule, links))
                {
                    problem = Worse(problem, LaneConnectionProblem.NoSuchLane);
                    continue;
                }

                for (int i = 0; i < n; i++)
                {
                    if (!kept[i] || !rule.Matches(links[i]))
                    {
                        continue;
                    }

                    if (rule.Vehicles == VehicleMask.None)
                    {
                        kept[i] = false;
                    }
                    else
                    {
                        allowed[i] &= ~rule.Vehicles;
                        kept[i] = allowed[i] != VehicleMask.None;
                    }
                }
            }

            return Worse(problem, Check(links, kept, added));
        }

        /// <summary>
        /// What is wrong with a set of connections: a lane the game connected left with no
        /// way on or in, and (where the player added a connection) lanes from one road
        /// merging into one lane or swapping over on their way to one road.
        /// </summary>
        public static LaneConnectionProblem Check(IReadOnlyList<LaneLink> links, bool[] kept, bool[] added)
        {
            var problem = LaneConnectionProblem.None;
            int n = links.Count;

            // Every lane the game gave a way on (or in) keeps one.
            for (int i = 0; i < n; i++)
            {
                if (!links[i].Auto)
                {
                    continue;
                }

                bool from = false, to = false;
                for (int k = 0; k < n && !(from && to); k++)
                {
                    if (!kept[k])
                    {
                        continue;
                    }

                    from |= links[k].FromSegment == links[i].FromSegment && links[k].FromLane == links[i].FromLane;
                    to |= links[k].ToSegment == links[i].ToSegment && links[k].ToLane == links[i].ToLane;
                }

                if (!from) problem = Worse(problem, LaneConnectionProblem.LaneStranded);
                if (!to) problem = Worse(problem, LaneConnectionProblem.LaneUnreached);
            }

            // Merges and crossings the player's own connections make.
            for (int i = 0; i < n; i++)
            {
                if (!kept[i])
                {
                    continue;
                }

                for (int k = i + 1; k < n; k++)
                {
                    if (!kept[k] || !(added[i] || added[k]) || links[i].FromArm != links[k].FromArm)
                    {
                        continue;
                    }

                    LaneLink a = links[i], b = links[k];
                    bool sameFrom = a.FromSegment == b.FromSegment && a.FromLane == b.FromLane;
                    bool sameTo = a.ToSegment == b.ToSegment && a.ToLane == b.ToLane;
                    if (sameFrom)
                    {
                        continue;
                    }

                    if (sameTo)
                    {
                        problem = Worse(problem, LaneConnectionProblem.LanesMerge);
                    }
                    else if (a.ToArm == b.ToArm && (a.FromLateral - b.FromLateral) * (a.ToLateral - b.ToLateral) < 0f)
                    {
                        problem = Worse(problem, LaneConnectionProblem.LanesCross);
                    }
                }
            }

            return problem;
        }

        /// <summary>Whether the lanes (or roads) a rule names are at the junction at all.</summary>
        public static bool Known(in LaneRule rule, IReadOnlyList<LaneLink> links)
        {
            bool from = false, to = false;
            foreach (LaneLink link in links)
            {
                from |= rule.MatchesFrom(link.FromSegment, link.FromLane);
                to |= rule.MatchesTo(link.ToSegment, link.ToLane);
                if (from && to)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The rules without those naming lanes or roads no longer at the junction (<paramref name="links"/>: every possible connection).</summary>
        public static List<LaneRule> Prune(IReadOnlyList<LaneRule> rules, IReadOnlyList<LaneLink> links)
        {
            var result = new List<LaneRule>();
            if (rules == null)
            {
                return result;
            }

            foreach (LaneRule rule in rules)
            {
                if (Known(rule, links))
                {
                    result.Add(rule);
                }
            }

            return result;
        }

        /// <summary>The rules without the lane connector's (<see cref="LaneRule.IsLaneConnection"/>): movement rules and bans stay.</summary>
        public static List<LaneRule> WithoutLaneConnections(IReadOnlyList<LaneRule> rules)
        {
            var result = new List<LaneRule>();
            if (rules == null)
            {
                return result;
            }

            foreach (LaneRule rule in rules)
            {
                if (!rule.IsLaneConnection)
                {
                    result.Add(rule);
                }
            }

            return result;
        }

        /// <summary>
        /// The rules with one lane connection joined or parted: any lane connector rule on
        /// those two lanes is dropped, and a new one added only when the rest would not
        /// already give what is wanted (<paramref name="joins"/> tells whether a set of
        /// rules joins the two lanes), so the store holds only what differs from the game.
        /// </summary>
        public static List<LaneRule> WithConnection(IReadOnlyList<LaneRule> rules, int fromSegment, int fromLane, int toSegment, int toLane,
            bool connected, Func<List<LaneRule>, bool> joins)
        {
            LaneRule pair = connected
                ? LaneRule.Connect(fromSegment, fromLane, toSegment, toLane)
                : LaneRule.Disconnect(fromSegment, fromLane, toSegment, toLane);
            var rest = new List<LaneRule>();
            if (rules != null)
            {
                foreach (LaneRule rule in rules)
                {
                    if (!(rule.IsLaneConnection && rule.SamePair(pair)))
                    {
                        rest.Add(rule);
                    }
                }
            }

            if (joins(rest) != connected)
            {
                rest.Add(pair);
            }

            return rest;
        }

        /// <summary>Whether a list of links has one joining these two lanes.</summary>
        public static bool Has(IReadOnlyList<LaneLink> links, int fromSegment, int fromLane, int toSegment, int toLane)
        {
            foreach (LaneLink link in links)
            {
                if (link.Joins(fromSegment, fromLane, toSegment, toLane))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
