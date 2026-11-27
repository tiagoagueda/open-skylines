using System.Collections.Generic;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Turn bans (issue #161): a movement at a junction, from one road to another (the
    /// same road for a U-turn), closed to every vehicle or to some only ("no left turn
    /// for lorries", buses exempt). Kept in the lane connector's store (issue #160) as a
    /// <see cref="LaneRuleKind.Disconnect"/> <see cref="LaneRule"/> with any lane at both
    /// ends, so a ban always wins over a lane connection. Plain .NET and deterministic.
    /// <para>
    /// A ban for every vehicle takes the movement away before the lane markings are
    /// read (<see cref="LaneNetworkBuilder"/>): a lane marked only for banned movements
    /// is treated as unmarked, so it carries on straight instead of going nowhere. A ban
    /// for some vehicles closes the movement's turns to them
    /// (<c>Core.Traffic.Turn.ClosedTo</c>) and the pathfinder keeps them off.
    /// </para>
    /// <para>
    /// For other code (policies such as heavy-traffic bans, M7): build the rule with
    /// <see cref="Ban"/>, change a junction's rules with <see cref="WithBan"/> (or, in the
    /// simulation, <c>LaneConnectionEditor.SetTurnBan</c>, which checks it with
    /// <see cref="LaneNetworkBuilder.SetTurnBan"/>), read them with <see cref="BannedFor"/>.
    /// </para>
    /// </summary>
    public static class TurnBans
    {
        /// <summary>What <see cref="BannedFor"/> returns for a movement banned for every vehicle.</summary>
        public const VehicleMask Everyone = (VehicleMask)0xFF;

        /// <summary>Kinds of road vehicle a ban can be for (taxis route as cars).</summary>
        public const VehicleMask Classes = VehicleMask.Car | VehicleMask.Lorry | VehicleMask.Bus | VehicleMask.Bike;

        /// <summary>A ban for every road vehicle but buses ("buses excepted").</summary>
        public const VehicleMask ExceptBuses = VehicleMask.RoadVehicles & ~VehicleMask.Bus;

        /// <summary>The ban of the movement from road <paramref name="fromSegment"/> to <paramref name="toSegment"/>; <paramref name="vehicles"/> none for every vehicle.</summary>
        public static LaneRule Ban(int fromSegment, int toSegment, VehicleMask vehicles = VehicleMask.None)
        {
            LaneRule rule = LaneRule.Disconnect(fromSegment, LaneRule.Any, toSegment, LaneRule.Any);
            rule.Vehicles = vehicles == Everyone ? VehicleMask.None : vehicles;
            return rule;
        }

        /// <summary>Whether a rule is a turn ban: parts every lane of one road from every lane of another.</summary>
        public static bool IsBan(in LaneRule rule) =>
            rule.Kind == LaneRuleKind.Disconnect && rule.FromLane == LaneRule.Any && rule.ToLane == LaneRule.Any &&
            rule.FromSegment >= 0 && rule.ToSegment >= 0;

        /// <summary>
        /// Whether a rule takes whole movements away for every vehicle (a turn ban, or any
        /// movement rule parting all lanes of a road, or of any road): what the lane network
        /// builder applies before the lane markings.
        /// </summary>
        public static bool RemovesMovement(in LaneRule rule) =>
            rule.Kind == LaneRuleKind.Disconnect && rule.FromLane == LaneRule.Any && rule.ToLane == LaneRule.Any &&
            rule.Vehicles == VehicleMask.None;

        /// <summary>
        /// Who the movement is banned for: <see cref="Everyone"/>, the vehicles some bans
        /// name, or none when it is not banned.
        /// </summary>
        public static VehicleMask BannedFor(IReadOnlyList<LaneRule> rules, int fromSegment, int toSegment)
        {
            var mask = VehicleMask.None;
            if (rules == null)
            {
                return mask;
            }

            foreach (LaneRule rule in rules)
            {
                if (rule.Kind != LaneRuleKind.Disconnect || rule.FromLane != LaneRule.Any || rule.ToLane != LaneRule.Any ||
                    !rule.MatchesFrom(fromSegment, 0) || !rule.MatchesTo(toSegment, 0))
                {
                    continue;
                }

                if (rule.Vehicles == VehicleMask.None)
                {
                    return Everyone;
                }

                mask |= rule.Vehicles;
            }

            return mask;
        }

        /// <summary>
        /// The rules with the movement banned for <paramref name="vehicles"/> (none or
        /// <see cref="Everyone"/>: every vehicle), or no longer banned: the movement's own bans
        /// are replaced. A ban for every vehicle also drops the lane connector's joins on that
        /// movement, which it would override anyway. Other rules keep their order.
        /// </summary>
        public static List<LaneRule> WithBan(IReadOnlyList<LaneRule> rules, int fromSegment, int toSegment, VehicleMask vehicles, bool banned)
        {
            LaneRule ban = Ban(fromSegment, toSegment, vehicles);
            bool everyone = ban.Vehicles == VehicleMask.None;
            var result = new List<LaneRule>();
            if (rules != null)
            {
                foreach (LaneRule rule in rules)
                {
                    if (IsBan(rule) && rule.FromSegment == fromSegment && rule.ToSegment == toSegment)
                    {
                        continue;
                    }

                    if (banned && everyone && rule.Kind == LaneRuleKind.Connect && rule.FromSegment == fromSegment && rule.ToSegment == toSegment)
                    {
                        continue;
                    }

                    result.Add(rule);
                }
            }

            if (banned)
            {
                result.Add(ban);
            }

            return result;
        }

        /// <summary>The movements among <paramref name="links"/> (from road, to road), each once, in the order first met.</summary>
        public static List<(int From, int To)> Movements(IReadOnlyList<LaneLink> links)
        {
            var result = new List<(int, int)>();
            var seen = new HashSet<(int, int)>();
            foreach (LaneLink link in links)
            {
                if (seen.Add((link.FromSegment, link.ToSegment)))
                {
                    result.Add((link.FromSegment, link.ToSegment));
                }
            }

            return result;
        }

        /// <summary>Whether a list of links has any from road <paramref name="fromSegment"/> to <paramref name="toSegment"/>.</summary>
        public static bool HasMovement(IReadOnlyList<LaneLink> links, int fromSegment, int toSegment)
        {
            foreach (LaneLink link in links)
            {
                if (link.FromSegment == fromSegment && link.ToSegment == toSegment)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// What bans did to a junction: a lane with a way on (or in) among <paramref name="before"/>
        /// (the game's connections) that has none in <paramref name="after"/> is stranded (or
        /// unreached). Bans may close a movement, not a road: for that, make it one-way.
        /// </summary>
        public static LaneConnectionProblem Check(IReadOnlyList<LaneLink> before, IReadOnlyList<LaneLink> after)
        {
            var from = new HashSet<(int, int)>();
            var to = new HashSet<(int, int)>();
            foreach (LaneLink link in after)
            {
                from.Add((link.FromSegment, link.FromLane));
                to.Add((link.ToSegment, link.ToLane));
            }

            var problem = LaneConnectionProblem.None;
            foreach (LaneLink link in before)
            {
                if (!from.Contains((link.FromSegment, link.FromLane)) && problem < LaneConnectionProblem.LaneStranded)
                {
                    problem = LaneConnectionProblem.LaneStranded;
                }

                if (!to.Contains((link.ToSegment, link.ToLane)))
                {
                    problem = LaneConnectionProblem.LaneUnreached;
                }
            }

            return problem;
        }
    }
}
