// The player's lane connections at junctions (issue #160). OpenSkylines' own (MIT); not from A/B Street.

using System.Collections.Generic;

namespace OpenSkylines.Core.Roads.Lanes
{
    public static partial class LaneNetworkBuilder
    {
        /// <summary>
        /// The junction's vehicle turns with the player's lane rules applied
        /// (<see cref="JunctionInput.LaneRules"/>, <see cref="LaneConnections.Apply"/>):
        /// connections added from <paramref name="all"/> (every turn the lanes allow, before
        /// markings and the merging filters) and taken from <paramref name="chosen"/> (the
        /// game's). Where the rules would leave a lane with no way on or in, the game's
        /// turns are kept. <paramref name="problem"/> is the worst problem found.
        /// </summary>
        static List<(NetTurn turn, int srcArm, int dstArm)> ApplyLaneRules(
            List<(NetTurn turn, int srcArm, int dstArm)> all, List<(NetTurn turn, int srcArm, int dstArm)> chosen,
            List<LaneRule> rules, List<NetLane> lanes, List<ArmInfo> armList, out LaneConnectionProblem problem)
        {
            problem = LaneConnectionProblem.None;
            if (rules == null || rules.Count == 0)
            {
                return chosen;
            }

            var auto = new HashSet<(int, int)>();
            foreach (var t in chosen)
            {
                auto.Add((t.turn.From, t.turn.To));
            }

            // Every turn the lanes allow, plus any the game chose that is not among them (none today).
            var pool = new List<(NetTurn turn, int srcArm, int dstArm)>(all);
            var inPool = new HashSet<(int, int)>();
            foreach (var t in all)
            {
                inPool.Add((t.turn.From, t.turn.To));
            }

            foreach (var t in chosen)
            {
                if (inPool.Add((t.turn.From, t.turn.To)))
                {
                    pool.Add(t);
                }
            }

            var links = new List<LaneLink>(pool.Count);
            foreach (var t in pool)
            {
                links.Add(Link(t, lanes, armList, auto.Contains((t.turn.From, t.turn.To))));
            }

            var kept = new bool[links.Count];
            var allowed = new VehicleMask[links.Count];
            var added = new bool[links.Count];
            problem = LaneConnections.Apply(links, rules, kept, allowed, added);
            if (LaneConnections.IsFatal(problem))
            {
                return chosen;
            }

            var result = new List<(NetTurn turn, int srcArm, int dstArm)>();
            for (int i = 0; i < pool.Count; i++)
            {
                if (kept[i])
                {
                    var t = pool[i];
                    t.turn.Allowed = allowed[i];
                    result.Add(t);
                }
            }

            return result;
        }

        /// <summary>
        /// Takes away the movements the junction's rules ban for every vehicle (issue #161,
        /// <see cref="TurnBans.RemovesMovement"/>) from <paramref name="all"/>, before the lane
        /// markings are read. A lane (in or out) whose every turn is banned keeps its turns, so
        /// a ban never strands one (the turn ban command refuses those; this guards old saves
        /// and rebuilt roads). Returns the lanes whose marked movements were all banned, to be
        /// treated as unmarked; null when nothing was banned.
        /// </summary>
        static HashSet<int> RemoveBannedMovements(List<(NetTurn turn, int srcArm, int dstArm)> all, List<LaneRule> rules, List<NetLane> lanes)
        {
            if (rules == null || rules.Count == 0)
            {
                return null;
            }

            var banned = new bool[all.Count];
            bool any = false;
            for (int i = 0; i < all.Count; i++)
            {
                NetLane from = lanes[all[i].turn.From];
                NetLane to = lanes[all[i].turn.To];
                foreach (LaneRule rule in rules)
                {
                    if (TurnBans.RemovesMovement(rule) && rule.MatchesFrom(from.Segment, from.Index) && rule.MatchesTo(to.Segment, to.Index))
                    {
                        banned[i] = any = true;
                        break;
                    }
                }
            }

            if (!any)
            {
                return null;
            }

            // Never strand a lane: where every turn from (then into) a lane is banned, keep them.
            KeepLanesServed(all, banned, true);
            KeepLanesServed(all, banned, false);

            var markedBefore = new HashSet<int>();
            var markedAfter = new HashSet<int>();
            var result = new List<(NetTurn turn, int srcArm, int dstArm)>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                bool marked = PermittedByLane(lanes[t.turn.From], t.turn.Type);
                if (marked)
                {
                    markedBefore.Add(t.turn.From);
                }

                if (!banned[i])
                {
                    result.Add(t);
                    if (marked)
                    {
                        markedAfter.Add(t.turn.From);
                    }
                }
            }

            all.Clear();
            all.AddRange(result);
            markedBefore.ExceptWith(markedAfter);
            return markedBefore;
        }

        static void KeepLanesServed(List<(NetTurn turn, int srcArm, int dstArm)> all, bool[] banned, bool from)
        {
            var served = new HashSet<int>();
            for (int i = 0; i < all.Count; i++)
            {
                if (!banned[i])
                {
                    served.Add(from ? all[i].turn.From : all[i].turn.To);
                }
            }

            for (int i = 0; i < all.Count; i++)
            {
                if (banned[i] && !served.Contains(from ? all[i].turn.From : all[i].turn.To))
                {
                    banned[i] = false;
                }
            }
        }

        static LaneLink Link((NetTurn turn, int srcArm, int dstArm) t, List<NetLane> lanes, List<ArmInfo> armList, bool auto)
        {
            NetLane from = lanes[t.turn.From];
            NetLane to = lanes[t.turn.To];
            return new LaneLink
            {
                FromSegment = from.Segment,
                FromLane = from.Index,
                ToSegment = to.Segment,
                ToLane = to.Index,
                FromArm = t.srcArm,
                ToArm = t.dstArm,
                FromLateral = Lateral(from, armList[t.srcArm], true),
                ToLateral = Lateral(to, armList[t.dstArm], false),
                Allowed = t.turn.Allowed,
                Auto = auto,
            };
        }

        /// <summary>
        /// The part of a network round one node: the node (index 0), the roads meeting it,
        /// and their far ends (nothing else meets those), with <paramref name="rules"/> as the
        /// node's lane rules. Its vehicle turns at node 0 are the same as in the whole
        /// network, so the lane connector can try changes on it cheaply.
        /// <paramref name="segments"/> maps its segment indices back to <paramref name="input"/>'s.
        /// </summary>
        public static NetworkInput JunctionOnly(NetworkInput input, int node, IReadOnlyList<LaneRule> rules, out int[] segments)
        {
            var local = new NetworkInput { Side = input.Side, TramSide = input.TramSide, RoadVersion = input.RoadVersion };
            var nodeMap = new Dictionary<int, int>();
            int MapNode(int n)
            {
                if (!nodeMap.TryGetValue(n, out int m))
                {
                    m = local.Nodes.Count;
                    nodeMap[n] = m;
                    local.Nodes.Add(new NetworkInput.Node { Position = input.Nodes[n].Position, Outline = input.Nodes[n].Outline });
                }

                return m;
            }

            MapNode(node);
            var map = new List<int>();
            var segmentMap = new Dictionary<int, int>();
            for (int s = 0; s < input.Segments.Count; s++)
            {
                NetworkInput.Segment seg = input.Segments[s];
                if (seg.Start != node && seg.End != node)
                {
                    continue;
                }

                segmentMap[s] = local.Segments.Count;
                map.Add(s);
                local.Segments.Add(new NetworkInput.Segment
                {
                    Key = seg.Key,
                    Start = MapNode(seg.Start),
                    End = MapNode(seg.End),
                    Curve = seg.Curve,
                    StartTrim = seg.StartTrim,
                    EndTrim = seg.EndTrim,
                    Section = seg.Section,
                    Tunnel = seg.Tunnel,
                    Lorries = seg.Lorries, // issue #167
                    DangerousGoods = seg.DangerousGoods, // issue #235
                    FilterAtStart = seg.FilterAtStart,
                    FilterAtEnd = seg.FilterAtEnd,
                });
            }

            JunctionInput source = input.Nodes[node].Junction;
            var junction = new JunctionInput { Settings = source != null ? source.Settings : JunctionSettings.Auto };
            if (source != null)
            {
                foreach (KeyValuePair<int, ArmSettings> arm in source.Arms)
                {
                    if (segmentMap.TryGetValue(arm.Key, out int local0))
                    {
                        junction.Arms[local0] = arm.Value;
                    }
                }
            }

            if (rules != null && rules.Count > 0)
            {
                junction.LaneRules = new List<LaneRule>(rules.Count);
                foreach (LaneRule rule in rules)
                {
                    LaneRule r = rule;
                    if (!MapRuleSegment(ref r.FromSegment, segmentMap) || !MapRuleSegment(ref r.ToSegment, segmentMap))
                    {
                        continue; // a road that does not meet the node
                    }

                    junction.LaneRules.Add(r);
                }
            }

            local.Nodes[0].Junction = junction;
            segments = map.ToArray();
            return local;
        }

        static bool MapRuleSegment(ref int segment, Dictionary<int, int> segmentMap)
        {
            if (segment < 0)
            {
                return true;
            }

            if (!segmentMap.TryGetValue(segment, out int local))
            {
                return false;
            }

            segment = local;
            return true;
        }

        /// <summary>
        /// The vehicle connections the node would have with these lane rules (in place of
        /// the node's own), named by <paramref name="input"/>'s segment indices, and the
        /// worst problem the rules have. <see cref="LaneLink.Auto"/> is not set.
        /// </summary>
        public static List<LaneLink> ConnectionsAt(NetworkInput input, int node, IReadOnlyList<LaneRule> rules, out LaneConnectionProblem problem)
        {
            NetworkInput local = JunctionOnly(input, node, rules, out int[] segments);
            LaneNetwork network = Build(local);
            NetJunction junction = network.Junctions[0];
            problem = junction.LaneProblem;
            var result = new List<LaneLink>();
            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                NetTurn turn = network.Turns[t];
                if (turn.Type.IsPedestrian())
                {
                    continue;
                }

                NetLane from = network.Lanes[turn.From];
                NetLane to = network.Lanes[turn.To];
                result.Add(new LaneLink
                {
                    FromSegment = segments[from.Segment],
                    FromLane = from.Index,
                    ToSegment = segments[to.Segment],
                    ToLane = to.Index,
                    Allowed = turn.Allowed,
                });
            }

            return result;
        }

        /// <summary>
        /// A turn ban changed (issue #161): the node's lane rules with the movement from road
        /// <paramref name="fromSegment"/> to road <paramref name="toSegment"/> (the same road for a
        /// U-turn) banned for <paramref name="vehicles"/> (none: every vehicle) or no longer banned
        /// (<see cref="TurnBans.WithBan"/>). Rules on lanes no longer there are dropped first.
        /// Returns null, with the reason in <paramref name="problem"/>, when the junction has no
        /// such movement or the ban would leave a lane with no way on or in (a road closed off:
        /// make it one-way instead).
        /// </summary>
        public static List<LaneRule> SetTurnBan(NetworkInput input, int node, IReadOnlyList<LaneRule> rules,
            int fromSegment, int toSegment, VehicleMask vehicles, bool banned, out LaneConnectionProblem problem)
        {
            List<LaneLink> possible = PossibleConnectionsAt(input, node);
            if (!TurnBans.HasMovement(possible, fromSegment, toSegment))
            {
                problem = LaneConnections.Known(TurnBans.Ban(fromSegment, toSegment), possible)
                    ? LaneConnectionProblem.CannotConnect
                    : LaneConnectionProblem.NoSuchLane;
                return null;
            }

            List<LaneRule> next = TurnBans.WithBan(LaneConnections.Prune(rules, possible), fromSegment, toSegment, vehicles, banned);
            if (next.Count > LaneConnections.MaxRules)
            {
                problem = LaneConnectionProblem.CannotConnect;
                return null;
            }

            List<LaneLink> after = ConnectionsAt(input, node, next, out problem);
            LaneConnectionProblem lost = TurnBans.Check(ConnectionsAt(input, node, null, out _), after);
            if (lost > problem)
            {
                problem = lost;
            }

            return banned && LaneConnections.Refuses(problem) ? null : next; // lifting a ban is never refused
        }

        /// <summary>Every connection the lane connector can make at the node: each one the lanes allow.</summary>
        public static List<LaneLink> PossibleConnectionsAt(NetworkInput input, int node) =>
            ConnectionsAt(input, node, new[] { LaneRule.Connect(LaneRule.Any, LaneRule.Any, LaneRule.Any, LaneRule.Any) }, out _);

        /// <summary>
        /// The lane connector's change (issue #160): the node's lane rules with one
        /// connection joined or parted. Rules on lanes no longer there are dropped first.
        /// Returns null, with the reason in <paramref name="problem"/>, when the lanes
        /// cannot be joined (or parted: a turn banned by a movement rule stays banned) or
        /// the result would merge, cross or strand lanes (<see cref="LaneConnections.Refuses"/>).
        /// </summary>
        public static List<LaneRule> SetLaneConnection(NetworkInput input, int node, IReadOnlyList<LaneRule> rules,
            int fromSegment, int fromLane, int toSegment, int toLane, bool connected, out LaneConnectionProblem problem)
        {
            List<LaneLink> possible = PossibleConnectionsAt(input, node);
            if (!LaneConnections.Has(possible, fromSegment, fromLane, toSegment, toLane))
            {
                problem = LaneConnections.Known(LaneRule.Connect(fromSegment, fromLane, toSegment, toLane), possible)
                    ? LaneConnectionProblem.CannotConnect
                    : LaneConnectionProblem.NoSuchLane;
                return null;
            }

            List<LaneRule> current = LaneConnections.Prune(rules, possible);
            List<LaneRule> next = LaneConnections.WithConnection(current, fromSegment, fromLane, toSegment, toLane, connected,
                r => LaneConnections.Has(ConnectionsAt(input, node, r, out _), fromSegment, fromLane, toSegment, toLane));
            if (next.Count > LaneConnections.MaxRules)
            {
                problem = LaneConnectionProblem.CannotConnect;
                return null;
            }

            List<LaneLink> after = ConnectionsAt(input, node, next, out problem);
            if (LaneConnections.Refuses(problem))
            {
                return null;
            }

            if (LaneConnections.Has(after, fromSegment, fromLane, toSegment, toLane) != connected)
            {
                problem = LaneConnectionProblem.CannotConnect;
                return null;
            }

            return next;
        }
    }
}
