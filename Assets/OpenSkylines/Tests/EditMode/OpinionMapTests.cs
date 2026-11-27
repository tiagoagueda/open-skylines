using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>The opinion map mode's blend of households' opinions (<see cref="OpinionMap"/>).</summary>
    public class OpinionMapTests
    {
        static VoterHousehold Voter(int id, int x, int z, int electors = 2) =>
            new VoterHousehold { Id = id, Home = new MapPoint(x, z), Electors = electors };

        static HouseholdOpinion Opinion(int approvalBp, int commuteBp = 5_000)
        {
            var o = new HouseholdOpinion { ApprovalBp = approvalBp };
            for (int t = 0; t < Topics.Count; t++) o.Satisfaction[t] = 5_000;
            o.Satisfaction[(int)Topic.Commute] = commuteBp;
            return o;
        }

        [Test]
        public void NoHouseholdsMeansNoValueAnywhere()
        {
            OpinionMap map = OpinionMap.Build(new List<VoterHousehold>(), new List<HouseholdOpinion>(), OpinionMap.Approval);
            Assert.That(map.Households, Is.EqualTo(0));
            Assert.That(map.TrySample(0, 0, out _), Is.False);
            Assert.That(OpinionMap.Build(null, OpinionMap.Approval).Households, Is.EqualTo(0));
        }

        [Test]
        public void EachNeighbourhoodShowsItsOwnViewAndTheyBlendBetween()
        {
            var voters = new List<VoterHousehold>();
            var opinions = new List<HouseholdOpinion>();
            // A happy west end and an unhappy east end, 2 km apart.
            for (int k = 0; k < 20; k++)
            {
                voters.Add(Voter(k, k % 5 * 10, k / 5 * 10));
                opinions.Add(Opinion(9_000));
                voters.Add(Voter(100 + k, 2_000 + k % 5 * 10, k / 5 * 10));
                opinions.Add(Opinion(1_000));
            }

            OpinionMap map = OpinionMap.Build(voters, opinions, OpinionMap.Approval);
            Assert.That(map.Households, Is.EqualTo(40));
            Assert.That(map.Average, Is.EqualTo(0).Within(1e-9));

            Assert.That(map.TrySample(20, 15, out double west), Is.True);
            Assert.That(map.TrySample(2_020, 15, out double east), Is.True);
            Assert.That(west, Is.EqualTo(0.8).Within(0.01));
            Assert.That(east, Is.EqualTo(-0.8).Within(0.01));

            // Nobody lives halfway between them, so nothing is shown there.
            Assert.That(map.TrySample(1_000, 15, out _), Is.False);

            // Smooth: the view near the edge of a neighbourhood is still its own, not a step.
            Assert.That(map.TrySample(120, 15, out double edge), Is.True);
            Assert.That(edge, Is.EqualTo(0.8).Within(0.01));
        }

        [Test]
        public void MixedNeighbourhoodsAverageByElectors()
        {
            var voters = new List<VoterHousehold> { Voter(1, 500, 500, electors: 3), Voter(2, 500, 500, electors: 1) };
            var opinions = new List<HouseholdOpinion> { Opinion(10_000), Opinion(0) };
            OpinionMap map = OpinionMap.Build(voters, opinions, OpinionMap.Approval);
            Assert.That(map.TrySample(500, 500, out double v), Is.True);
            Assert.That(v, Is.EqualTo(0.5).Within(1e-6));
        }

        [Test]
        public void ATopicShowsSatisfactionInsteadOfApproval()
        {
            var voters = new List<VoterHousehold> { Voter(1, 0, 0) };
            var opinions = new List<HouseholdOpinion> { Opinion(9_000, commuteBp: 2_500) };
            Assert.That(OpinionMap.Build(voters, opinions, (int)Topic.Commute).TrySample(0, 0, out double commute), Is.True);
            Assert.That(commute, Is.EqualTo(-0.5).Within(1e-6));
            Assert.That(OpinionMap.Build(voters, opinions, (int)Topic.Taxes).TrySample(0, 0, out double taxes), Is.True);
            Assert.That(taxes, Is.EqualTo(0).Within(1e-6));
        }

        [Test]
        public void HouseholdsWithoutElectorsAreLeftOut()
        {
            var voters = new List<VoterHousehold> { Voter(1, 0, 0, electors: 0) };
            var opinions = new List<HouseholdOpinion> { Opinion(10_000) };
            Assert.That(OpinionMap.Build(voters, opinions, OpinionMap.Approval).Households, Is.EqualTo(0));
        }

        [Test]
        public void ALargeTownFitsTheGrid()
        {
            var voters = new List<VoterHousehold> { Voter(1, -15_000, -15_000), Voter(2, 15_000, 15_000) };
            var opinions = new List<HouseholdOpinion> { Opinion(8_000), Opinion(3_000) };
            OpinionMap map = OpinionMap.Build(voters, opinions, OpinionMap.Approval);
            Assert.That(map.Width, Is.LessThanOrEqualTo(OpinionMap.MaxCells));
            Assert.That(map.Height, Is.LessThanOrEqualTo(OpinionMap.MaxCells));
            Assert.That(map.TrySample(-15_000, -15_000, out double a) && a > 0.5, Is.True);
            Assert.That(map.TrySample(15_000, 15_000, out double b) && b < -0.3, Is.True);
        }

        [Test]
        public void CellsAndColoursRoundTrip()
        {
            Assert.That(OpinionMap.Decode(0), Is.Null);
            Assert.That(OpinionMap.Encode(-1), Is.EqualTo(1));
            Assert.That(OpinionMap.Encode(1), Is.EqualTo(255));
            Assert.That(OpinionMap.Encode(5), Is.EqualTo(255));
            foreach (double v in new[] { -1.0, -0.37, 0.0, 0.5, 1.0 })
            {
                Assert.That(OpinionMap.Decode(OpinionMap.Encode(v)).Value, Is.EqualTo(v).Within(0.5 / 127 + 1e-9));
            }

            Assert.That(OpinionMap.Colour(-1), Is.EqualTo(0xC02A24));
            Assert.That(OpinionMap.Colour(0), Is.EqualTo(0xF2ECD2));
            Assert.That(OpinionMap.Colour(1), Is.EqualTo(0x1F6FC4));
        }

        [Test]
        public void BuildsFromARunningElectorateWithoutChangingIt()
        {
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 300, Seed = 4 } };
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            var world = new PoliticsWorld(new SimpleRules(), services, 4, start, new PoliticsSetup());
            world.StepDay(start);
            int approval = world.Electorate.ApprovalBp;
            int first = world.Electorate.Opinions[0].ApprovalBp;

            OpinionMap map = OpinionMap.Build(world.Electorate, OpinionMap.Approval);
            Assert.That(map.Households, Is.GreaterThan(0));
            Assert.That(map.Average, Is.InRange(-1.0, 1.0));
            VoterHousehold v = world.Electorate.Voters[0];
            Assert.That(map.TrySample(v.Home.X, v.Home.Z, out _), Is.True);
            Assert.That(world.Electorate.ApprovalBp, Is.EqualTo(approval));
            Assert.That(world.Electorate.Opinions[0].ApprovalBp, Is.EqualTo(first));
        }
    }
}
