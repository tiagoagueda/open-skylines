using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// A junction's lane connections as the lane connector shows them: the roads (by
    /// segment index, <see cref="Segments"/> gives their entities), the connections the
    /// junction has, every one it could have, and the player's rules.
    /// </summary>
    public sealed class LaneConnectorView
    {
        /// <summary>Road entity of each segment index the links and rules use.</summary>
        public Entity[] Segments;

        /// <summary>The connections the junction has now, with the player's rules.</summary>
        public List<LaneLink> Current;

        /// <summary>Every connection the lanes allow.</summary>
        public List<LaneLink> Possible;

        /// <summary>The game's own connections, without the player's rules.</summary>
        public List<LaneLink> Game;

        public List<LaneRule> Rules;
        public LaneConnectionProblem Problem;

        public int IndexOf(Entity segment) => System.Array.IndexOf(Segments, segment);
    }

    /// <summary>
    /// Reads and changes the player's lane rules at junctions (<see cref="JunctionLaneRule"/>):
    /// the lane connector's connections (issue #160) and, through <see cref="SetRules"/>,
    /// movement rules such as turn bans (issue #161). Every change bumps the road
    /// network version, so the lane network and traffic rebuild with it.
    /// </summary>
    public static class LaneConnectionEditor
    {
        /// <summary>Whether the player set lane rules at the node.</summary>
        public static bool HasRules(EntityManager em, Entity node) =>
            em.HasBuffer<JunctionLaneRule>(node) && em.GetBuffer<JunctionLaneRule>(node, isReadOnly: true).Length > 0;

        /// <summary>The node's lane rules on roads still there, in order.</summary>
        public static void GetRules(EntityManager em, Entity node, List<JunctionLaneRule> rules)
        {
            rules.Clear();
            if (!HasRules(em, node))
            {
                return;
            }

            foreach (JunctionLaneRule r in em.GetBuffer<JunctionLaneRule>(node, isReadOnly: true))
            {
                if (Alive(em, r.FromSegment) && Alive(em, r.ToSegment))
                {
                    rules.Add(r);
                }
            }
        }

        /// <summary>
        /// Replaces the node's lane rules (at most <see cref="LaneConnections.MaxRules"/>, on
        /// roads meeting it); none goes back to the game's connections. Returns false when the
        /// node does not exist or a rule does not fit it. For tools that check their rules
        /// first (turn bans, issue #161); the lane connector uses <see cref="SetConnection"/>.
        /// </summary>
        public static bool SetRules(EntityManager em, Entity node, IReadOnlyList<JunctionLaneRule> rules)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return false;
            }

            int count = rules?.Count ?? 0;
            if (count > LaneConnections.MaxRules)
            {
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (!MeetsOrAny(em, node, rules[i].FromSegment) || !MeetsOrAny(em, node, rules[i].ToSegment))
                {
                    return false;
                }
            }

            Remove(em, node);
            if (count > 0)
            {
                DynamicBuffer<JunctionLaneRule> buffer = em.AddBuffer<JunctionLaneRule>(node);
                for (int i = 0; i < count; i++)
                {
                    buffer.Add(rules[i]);
                }
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>Drops the node's lane rules, without touching the road network (the caller does).</summary>
        public static void Remove(EntityManager em, Entity node)
        {
            if (em.HasBuffer<JunctionLaneRule>(node))
            {
                em.RemoveComponent<JunctionLaneRule>(node);
            }
        }

        /// <summary>The node's lane rules in the lane network builder's form, by segment index; null when there are none.</summary>
        public static List<LaneRule> ReadInput(EntityManager em, Entity node, Dictionary<Entity, int> segmentIndex)
        {
            if (!HasRules(em, node))
            {
                return null;
            }

            var result = new List<LaneRule>();
            foreach (JunctionLaneRule r in em.GetBuffer<JunctionLaneRule>(node, isReadOnly: true))
            {
                if (ToIndex(r.FromSegment, segmentIndex, out int from) && ToIndex(r.ToSegment, segmentIndex, out int to))
                {
                    result.Add(new LaneRule
                    {
                        FromSegment = from,
                        FromLane = r.FromLane == JunctionLaneRule.AnyLane ? LaneRule.Any : r.FromLane,
                        ToSegment = to,
                        ToLane = r.ToLane == JunctionLaneRule.AnyLane ? LaneRule.Any : r.ToLane,
                        Kind = r.Kind,
                        Vehicles = r.Vehicles,
                    });
                }
            }

            return result.Count > 0 ? result : null;
        }

        /// <summary>A builder rule back as the node's buffer element, with the roads' entities.</summary>
        public static JunctionLaneRule ToElement(in LaneRule rule, Entity[] segments) => new JunctionLaneRule
        {
            FromSegment = rule.FromSegment >= 0 ? segments[rule.FromSegment] : Entity.Null,
            FromLane = rule.FromLane >= 0 ? (byte)rule.FromLane : JunctionLaneRule.AnyLane,
            ToSegment = rule.ToSegment >= 0 ? segments[rule.ToSegment] : Entity.Null,
            ToLane = rule.ToLane >= 0 ? (byte)rule.ToLane : JunctionLaneRule.AnyLane,
            Kind = rule.Kind,
            Vehicles = rule.Vehicles,
        };

        /// <summary>What the lane connector shows at the node; null when it is not a node of the network.</summary>
        public static LaneConnectorView View(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return null;
            }

            NetworkInput input = LaneNetworkSystem.ReadInput(em, out Entity[] segments, out Entity[] nodes);
            int n = System.Array.IndexOf(nodes, node);
            if (n < 0)
            {
                return null;
            }

            List<LaneRule> rules = input.Nodes[n].Junction?.LaneRules ?? new List<LaneRule>();
            var view = new LaneConnectorView
            {
                Segments = segments,
                Rules = rules,
                Possible = LaneNetworkBuilder.PossibleConnectionsAt(input, n),
                Game = LaneNetworkBuilder.ConnectionsAt(input, n, null, out _),
            };
            view.Current = LaneNetworkBuilder.ConnectionsAt(input, n, rules, out view.Problem);
            if (LaneConnections.IsFatal(view.Problem))
            {
                view.Current = view.Game; // the network ignores rules that strand a lane
            }

            return view;
        }

        /// <summary>
        /// Joins or parts two lanes across the node (the lane connector, issue #160): lane
        /// <paramref name="fromLane"/> of <paramref name="from"/> coming in, lane
        /// <paramref name="toLane"/> of <paramref name="to"/> going out (indices in the roads'
        /// cross-sections). Returns false, with the reason, when the node or a road is not
        /// there, or the change is refused (<see cref="LaneNetworkBuilder.SetLaneConnection"/>).
        /// </summary>
        public static bool SetConnection(EntityManager em, Entity node, Entity from, int fromLane, Entity to, int toLane, bool connected,
            out LaneConnectionProblem problem)
        {
            problem = LaneConnectionProblem.NoSuchLane;
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node) || fromLane < 0 || toLane < 0 ||
                fromLane >= JunctionLaneRule.AnyLane || toLane >= JunctionLaneRule.AnyLane)
            {
                return false;
            }

            NetworkInput input = LaneNetworkSystem.ReadInput(em, out Entity[] segments, out Entity[] nodes);
            int n = System.Array.IndexOf(nodes, node);
            int f = System.Array.IndexOf(segments, from);
            int t = System.Array.IndexOf(segments, to);
            if (n < 0 || f < 0 || t < 0)
            {
                return false;
            }

            List<LaneRule> rules = input.Nodes[n].Junction?.LaneRules;
            List<LaneRule> next = LaneNetworkBuilder.SetLaneConnection(input, n, rules, f, fromLane, t, toLane, connected, out problem);
            if (next == null)
            {
                return false;
            }

            Write(em, node, next, segments);
            return true;
        }

        /// <summary>
        /// Bans the movement across the node from road <paramref name="from"/> to road
        /// <paramref name="to"/> (the same road for a U-turn) for <paramref name="vehicles"/>
        /// (none: every vehicle), or lifts its ban (issue #161, <see cref="TurnBans"/>): the
        /// movement's ban is replaced. Returns false, with the reason, when the node or a road
        /// is not there, the junction has no such movement, or the ban would leave a lane with
        /// no way on or in (<see cref="LaneNetworkBuilder.SetTurnBan"/>). The API for other
        /// code too: policies such as heavy-traffic bans (M7) call this.
        /// </summary>
        public static bool SetTurnBan(EntityManager em, Entity node, Entity from, Entity to, VehicleMask vehicles, bool banned,
            out LaneConnectionProblem problem)
        {
            problem = LaneConnectionProblem.NoSuchLane;
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return false;
            }

            NetworkInput input = LaneNetworkSystem.ReadInput(em, out Entity[] segments, out Entity[] nodes);
            int n = System.Array.IndexOf(nodes, node);
            int f = System.Array.IndexOf(segments, from);
            int t = System.Array.IndexOf(segments, to);
            if (n < 0 || f < 0 || t < 0)
            {
                return false;
            }

            List<LaneRule> rules = input.Nodes[n].Junction?.LaneRules;
            List<LaneRule> next = LaneNetworkBuilder.SetTurnBan(input, n, rules, f, t, vehicles, banned, out problem);
            if (next == null)
            {
                return false;
            }

            Write(em, node, next, segments);
            return true;
        }

        /// <summary>
        /// The movements across the node (from road, to road: every one its lanes allow,
        /// U-turns where there are any) and whom each is banned for
        /// (<see cref="TurnBans.BannedFor"/>: none, some vehicles, or <see cref="TurnBans.Everyone"/>).
        /// Empty when the node is not a junction of the network.
        /// </summary>
        public static List<(Entity From, Entity To, VehicleMask BannedFor)> TurnMovements(EntityManager em, Entity node)
        {
            var result = new List<(Entity, Entity, VehicleMask)>();
            LaneConnectorView view = View(em, node);
            if (view == null)
            {
                return result;
            }

            foreach ((int from, int to) in TurnBans.Movements(view.Possible))
            {
                result.Add((view.Segments[from], view.Segments[to], TurnBans.BannedFor(view.Rules, from, to)));
            }

            return result;
        }

        /// <summary>Back to the game's connections at the node: drops the lane connector's rules, keeps movement rules (turn bans).</summary>
        public static bool ClearConnections(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return false;
            }

            var keep = new List<JunctionLaneRule>();
            GetRules(em, node, keep);
            keep.RemoveAll(r => r.FromLane != JunctionLaneRule.AnyLane && r.ToLane != JunctionLaneRule.AnyLane &&
                r.FromSegment != Entity.Null && r.ToSegment != Entity.Null && r.Vehicles == VehicleMask.None);
            Remove(em, node);
            if (keep.Count > 0)
            {
                DynamicBuffer<JunctionLaneRule> buffer = em.AddBuffer<JunctionLaneRule>(node);
                foreach (JunctionLaneRule r in keep)
                {
                    buffer.Add(r);
                }
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        static void Write(EntityManager em, Entity node, List<LaneRule> rules, Entity[] segments)
        {
            Remove(em, node);
            if (rules.Count > 0)
            {
                DynamicBuffer<JunctionLaneRule> buffer = em.AddBuffer<JunctionLaneRule>(node);
                foreach (LaneRule rule in rules)
                {
                    buffer.Add(ToElement(rule, segments));
                }
            }

            RoadNetworkEditor.Touch(em, node);
        }

        static bool ToIndex(Entity segment, Dictionary<Entity, int> segmentIndex, out int index)
        {
            if (segment == Entity.Null)
            {
                index = LaneRule.Any;
                return true;
            }

            return segmentIndex.TryGetValue(segment, out index);
        }

        static bool Alive(EntityManager em, Entity segment) =>
            segment == Entity.Null || em.Exists(segment) && em.HasComponent<RoadSegment>(segment);

        static bool MeetsOrAny(EntityManager em, Entity node, Entity segment)
        {
            if (segment == Entity.Null)
            {
                return true;
            }

            if (!em.HasBuffer<NodeSegment>(node))
            {
                return false;
            }

            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                if (s.Segment == segment)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
