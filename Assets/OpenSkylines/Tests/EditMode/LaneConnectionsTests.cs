using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>The lane connector's rules at a junction (issue #160), on hand-made links. Plain .NET.</summary>
    public class LaneConnectionsTests
    {
        // Road 0 comes in with two lanes (0 on the left, 1 on the right); road 1 goes off to the
        // right with two lanes (2, 3), road 2 straight on with one (0). Arms: 0, 1, 2.
        const int A = 0, B = 1, C = 2;

        static LaneLink Link(int fromLane, float fromLateral, int to, int toLane, float toLateral, bool auto) => new LaneLink
        {
            FromSegment = A, FromLane = fromLane, ToSegment = to, ToLane = toLane,
            FromArm = A, ToArm = to, FromLateral = fromLateral, ToLateral = toLateral,
            Allowed = VehicleMask.Car | VehicleMask.Lorry, Auto = auto,
        };

        static List<LaneLink> Junction() => new List<LaneLink>
        {
            Link(0, -1.5f, C, 0, 0f, true),      // 0: left lane straight on
            Link(1, 1.5f, C, 0, 0f, true),       // 1: right lane straight on
            Link(1, 1.5f, B, 2, -1.5f, true),    // 2: right lane turns right, into the left lane
            Link(1, 1.5f, B, 3, 1.5f, true),     // 3: ... or the right lane
            Link(0, -1.5f, B, 2, -1.5f, false),  // 4: left lane turns right: the game leaves it out
            Link(0, -1.5f, B, 3, 1.5f, false),   // 5
        };

        static LaneConnectionProblem Apply(List<LaneLink> links, out bool[] kept, out VehicleMask[] allowed, params LaneRule[] rules)
        {
            kept = new bool[links.Count];
            allowed = new VehicleMask[links.Count];
            var added = new bool[links.Count];
            return LaneConnections.Apply(links, rules, kept, allowed, added);
        }

        [Test]
        public void WithoutRulesTheGamesConnectionsStand()
        {
            List<LaneLink> links = Junction();
            Assert.That(Apply(links, out bool[] kept, out _), Is.EqualTo(LaneConnectionProblem.None));
            Assert.That(kept, Is.EqualTo(new[] { true, true, true, true, false, false }));
        }

        [Test]
        public void TheLeftLaneCanTurnRightOnceTheRightLaneGivesUpThatLane()
        {
            List<LaneLink> links = Junction();
            LaneConnectionProblem problem = Apply(links, out bool[] kept, out _,
                LaneRule.Disconnect(A, 1, B, 2), LaneRule.Connect(A, 0, B, 2));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.None));
            Assert.That(kept, Is.EqualTo(new[] { true, true, false, true, true, false }));
        }

        [Test]
        public void TwoLanesRunningIntoOneIsRefused()
        {
            List<LaneLink> links = Junction();
            LaneConnectionProblem problem = Apply(links, out _, out _, LaneRule.Connect(A, 0, B, 2));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LanesMerge));
            Assert.That(LaneConnections.Refuses(problem), Is.True);
            Assert.That(LaneConnections.IsFatal(problem), Is.False);
        }

        [Test]
        public void LanesSwappingOverAreRefused()
        {
            List<LaneLink> links = Junction();
            LaneConnectionProblem problem = Apply(links, out _, out _,
                LaneRule.Disconnect(A, 1, B, 3), LaneRule.Connect(A, 0, B, 3));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LanesCross));
        }

        [Test]
        public void TheGamesOwnMergesAreNotTheConnectorsBusiness()
        {
            // Both lanes run into road 2's one lane by the game's choice: a rule that changes nothing finds no problem.
            List<LaneLink> links = Junction();
            Assert.That(Apply(links, out bool[] kept, out _, LaneRule.Connect(A, 1, B, 3)), Is.EqualTo(LaneConnectionProblem.None));
            Assert.That(kept, Is.EqualTo(new[] { true, true, true, true, false, false }));
        }

        [Test]
        public void ALaneLeftWithNowhereToGoIsFatal()
        {
            List<LaneLink> links = Junction();
            LaneConnectionProblem problem = Apply(links, out _, out _, LaneRule.Disconnect(A, 0, C, 0));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LaneStranded));
            Assert.That(LaneConnections.IsFatal(problem), Is.True);

            problem = Apply(links, out _, out _, LaneRule.Disconnect(A, 1, B, 2), LaneRule.Disconnect(A, 1, B, 3), LaneRule.Connect(A, 0, B, 3));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LaneUnreached), "road 1's left lane would be reached from nowhere");
        }

        [Test]
        public void RulesOnLanesThatAreGoneOrCannotJoinSaySo()
        {
            List<LaneLink> links = Junction();
            Assert.That(Apply(links, out _, out _, LaneRule.Connect(A, 7, B, 2)), Is.EqualTo(LaneConnectionProblem.NoSuchLane));
            Assert.That(Apply(links, out _, out _, LaneRule.Connect(A, 0, B, 9)), Is.EqualTo(LaneConnectionProblem.NoSuchLane));

            // Road 0 has no lane going out here.
            Assert.That(Apply(links, out _, out _, LaneRule.Connect(A, 1, A, 0)), Is.EqualTo(LaneConnectionProblem.NoSuchLane));

            var pruned = LaneConnections.Prune(new[] { LaneRule.Connect(A, 7, B, 2), LaneRule.Disconnect(A, 1, B, 3) }, links);
            Assert.That(pruned, Is.EqualTo(new[] { LaneRule.Disconnect(A, 1, B, 3) }));
        }

        [Test]
        public void ARuleForSomeVehiclesLeavesTheLinkToTheOthers()
        {
            List<LaneLink> links = Junction();
            var noLorries = LaneRule.Disconnect(A, 1, B, 3);
            noLorries.Vehicles = VehicleMask.Lorry;
            Assert.That(Apply(links, out bool[] kept, out VehicleMask[] allowed, noLorries), Is.EqualTo(LaneConnectionProblem.None));
            Assert.That(kept[3], Is.True);
            Assert.That(allowed[3], Is.EqualTo(VehicleMask.Car));
            Assert.That(noLorries.IsLaneConnection, Is.False);
        }

        [Test]
        public void ABanOnAMovementWinsOverAConnection()
        {
            // Issue #161's kind of rule: no turning from road 0 into road 1, whatever the lane.
            List<LaneLink> links = Junction();
            LaneConnectionProblem problem = Apply(links, out bool[] kept, out _,
                LaneRule.Connect(A, 0, B, 2), LaneRule.Disconnect(A, LaneRule.Any, B, LaneRule.Any));
            Assert.That(kept, Is.EqualTo(new[] { true, true, false, false, false, false }));
            Assert.That(problem, Is.EqualTo(LaneConnectionProblem.LaneUnreached));
        }

        [Test]
        public void SettingAConnectionKeepsOnlyWhatDiffersFromTheGame()
        {
            List<LaneLink> links = Junction();
            bool Joins(List<LaneRule> rules, int fromLane, int toLane)
            {
                var kept = new bool[links.Count];
                LaneConnections.Apply(links, rules, kept, new VehicleMask[links.Count], new bool[links.Count]);
                for (int i = 0; i < links.Count; i++)
                {
                    if (kept[i] && links[i].Joins(A, fromLane, B, toLane)) return true;
                }

                return false;
            }

            // Joining lanes the game already joins adds nothing.
            List<LaneRule> rules = LaneConnections.WithConnection(null, A, 1, B, 3, true, r => Joins(r, 1, 3));
            Assert.That(rules, Is.Empty);

            // Parting them adds a rule; joining them again takes it away.
            rules = LaneConnections.WithConnection(rules, A, 1, B, 3, false, r => Joins(r, 1, 3));
            Assert.That(rules, Is.EqualTo(new[] { LaneRule.Disconnect(A, 1, B, 3) }));
            rules = LaneConnections.WithConnection(rules, A, 1, B, 3, true, r => Joins(r, 1, 3));
            Assert.That(rules, Is.Empty);

            // A lane the game leaves out gets a rule; movement rules stay through a reset.
            rules = LaneConnections.WithConnection(rules, A, 0, B, 2, true, r => Joins(r, 0, 2));
            Assert.That(rules, Is.EqualTo(new[] { LaneRule.Connect(A, 0, B, 2) }));
            rules.Add(LaneRule.Disconnect(A, LaneRule.Any, C, LaneRule.Any));
            Assert.That(LaneConnections.WithoutLaneConnections(rules), Is.EqualTo(new[] { LaneRule.Disconnect(A, LaneRule.Any, C, LaneRule.Any) }));
        }

        [Test]
        public void TheSameRulesGiveTheSameConnections()
        {
            List<LaneLink> links = Junction();
            LaneRule[] rules = { LaneRule.Disconnect(A, 1, B, 2), LaneRule.Connect(A, 0, B, 2) };
            Apply(links, out bool[] first, out VehicleMask[] firstAllowed, rules);
            Apply(links, out bool[] second, out VehicleMask[] secondAllowed, rules);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(secondAllowed, Is.EqualTo(firstAllowed));
        }
    }
}
