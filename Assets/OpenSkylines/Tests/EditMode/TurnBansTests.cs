using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Turn bans' rules (issue #161), on hand-made links. Plain .NET.</summary>
    public class TurnBansTests
    {
        const int A = 0, B = 1, C = 2;

        static LaneLink Link(int from, int fromLane, int to, int toLane, bool auto = true) => new LaneLink
        {
            FromSegment = from, FromLane = fromLane, ToSegment = to, ToLane = toLane, FromArm = from, ToArm = to,
            Allowed = VehicleMask.RoadVehicles, Auto = auto,
        };

        // Road A comes in with lanes 0 and 1: lane 0 goes on to C, lane 1 to C and B. B comes in to A, C to A and B.
        static List<LaneLink> Junction() => new List<LaneLink>
        {
            Link(A, 0, C, 0),
            Link(A, 1, C, 0),
            Link(A, 1, B, 0),
            Link(B, 1, A, 2),
            Link(C, 1, A, 2),
            Link(C, 1, B, 0),
        };

        [Test]
        public void ABanIsAMovementRuleForAnyLane()
        {
            LaneRule ban = TurnBans.Ban(A, B);
            Assert.That(ban.Kind, Is.EqualTo(LaneRuleKind.Disconnect));
            Assert.That(ban.FromLane, Is.EqualTo(LaneRule.Any));
            Assert.That(ban.ToLane, Is.EqualTo(LaneRule.Any));
            Assert.That(ban.IsLaneConnection, Is.False);
            Assert.That(TurnBans.IsBan(ban), Is.True);
            Assert.That(TurnBans.RemovesMovement(ban), Is.True);
            Assert.That(TurnBans.RemovesMovement(TurnBans.Ban(A, B, VehicleMask.Lorry)), Is.False);
            Assert.That(TurnBans.IsBan(LaneRule.Disconnect(A, 0, B, 0)), Is.False);
            Assert.That(TurnBans.Ban(A, B, TurnBans.Everyone).Vehicles, Is.EqualTo(VehicleMask.None));
        }

        [Test]
        public void WhoAMovementIsBannedFor()
        {
            var rules = new List<LaneRule> { TurnBans.Ban(A, B, VehicleMask.Lorry), TurnBans.Ban(A, B, VehicleMask.Bike), TurnBans.Ban(B, A) };
            Assert.That(TurnBans.BannedFor(rules, A, B), Is.EqualTo(VehicleMask.Lorry | VehicleMask.Bike));
            Assert.That(TurnBans.BannedFor(rules, B, A), Is.EqualTo(TurnBans.Everyone));
            Assert.That(TurnBans.BannedFor(rules, A, C), Is.EqualTo(VehicleMask.None));
            Assert.That(TurnBans.BannedFor(null, A, C), Is.EqualTo(VehicleMask.None));
        }

        [Test]
        public void SettingABanReplacesTheMovementsOwnAndKeepsTheRest()
        {
            var rules = new List<LaneRule> { LaneRule.Connect(A, 0, B, 0), TurnBans.Ban(A, B, VehicleMask.Lorry), LaneRule.Disconnect(C, 1, A, 2) };

            List<LaneRule> lorriesAndBuses = TurnBans.WithBan(rules, A, B, VehicleMask.Lorry | VehicleMask.Bus, true);
            Assert.That(lorriesAndBuses, Is.EqualTo(new[] { rules[0], rules[2], TurnBans.Ban(A, B, VehicleMask.Lorry | VehicleMask.Bus) }));

            // A ban for everyone also drops the lane connector's joins on that movement.
            List<LaneRule> everyone = TurnBans.WithBan(rules, A, B, VehicleMask.None, true);
            Assert.That(everyone, Is.EqualTo(new[] { rules[2], TurnBans.Ban(A, B) }));

            List<LaneRule> lifted = TurnBans.WithBan(rules, A, B, VehicleMask.None, false);
            Assert.That(lifted, Is.EqualTo(new[] { rules[0], rules[2] }));
        }

        [Test]
        public void ABanWinsOverALaneConnection()
        {
            List<LaneLink> links = Junction();
            var kept = new bool[links.Count];
            var allowed = new VehicleMask[links.Count];
            var added = new bool[links.Count];
            LaneConnections.Apply(links, new[] { LaneRule.Connect(A, 1, B, 0), TurnBans.Ban(A, B, VehicleMask.Lorry) }, kept, allowed, added);
            Assert.That(kept[2], Is.True);
            Assert.That(allowed[2] & VehicleMask.Lorry, Is.EqualTo(VehicleMask.None));
            Assert.That(allowed[2] & VehicleMask.Car, Is.EqualTo(VehicleMask.Car));

            LaneConnections.Apply(links, new[] { LaneRule.Connect(A, 1, B, 0), TurnBans.Ban(A, B) }, kept, allowed, added);
            Assert.That(kept[2], Is.False);
        }

        [Test]
        public void MovementsAreListedOnceInOrder()
        {
            Assert.That(TurnBans.Movements(Junction()), Is.EqualTo(new[] { (A, C), (A, B), (B, A), (C, A), (C, B) }));
            Assert.That(TurnBans.HasMovement(Junction(), A, B), Is.True);
            Assert.That(TurnBans.HasMovement(Junction(), B, C), Is.False);
        }

        [Test]
        public void ABanMayCloseAMovementNotALane()
        {
            List<LaneLink> before = Junction();
            List<LaneLink> withoutAB = before.FindAll(l => !(l.FromSegment == A && l.ToSegment == B));
            Assert.That(TurnBans.Check(before, withoutAB), Is.EqualTo(LaneConnectionProblem.None));

            List<LaneLink> withoutA0 = before.FindAll(l => !(l.FromSegment == A && l.FromLane == 0));
            Assert.That(TurnBans.Check(before, withoutA0), Is.EqualTo(LaneConnectionProblem.LaneStranded), "lane A:0 only went to C");

            List<LaneLink> nothingIntoA = before.FindAll(l => l.ToSegment != A);
            Assert.That(TurnBans.Check(before, nothingIntoA), Is.EqualTo(LaneConnectionProblem.LaneUnreached));
        }
    }
}
