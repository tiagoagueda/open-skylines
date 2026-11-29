using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Ageing, renovation, dereliction and abandonment (Core.Zoning.BuildingAgeing, issue #269), Unity-free.</summary>
    public class BuildingAgeingTests
    {
        static AgeingCase Kept(int condition) => new AgeingCase
        {
            ConditionPermille = condition,
            AgeYears = 10,
            OccupiedPermille = 1000,
            LandValuePermille = 1000,
            DemandPermille = 1000,
            IncentivePermille = 1000,
        };

        /// <summary>Wears a building month by month with no renovation (a roll that never wins) until it is abandoned; returns the months.</summary>
        static int MonthsToAbandon(AgeingCase c, int limit = 2000)
        {
            for (int month = 1; month <= limit; month++)
            {
                AgeingOutcome outcome = BuildingAgeing.Step(c, 0.9999f, out int after, out bool abandoned);
                c.ConditionPermille = after;
                if (outcome == AgeingOutcome.Abandoned)
                {
                    Assert.That(abandoned, Is.True);
                    return month;
                }
            }

            return -1;
        }

        [Test]
        public void ABuildingWearsEveryMonth()
        {
            AgeingCase c = Kept(BuildingAgeing.Full);
            AgeingOutcome outcome = BuildingAgeing.Step(c, 0.9999f, out int after, out bool abandoned);
            Assert.That(outcome, Is.EqualTo(AgeingOutcome.Wore));
            Assert.That(after, Is.EqualTo(BuildingAgeing.Full - BuildingAgeing.BaseDecayPerMonth));
            Assert.That(abandoned, Is.False);
        }

        [Test]
        public void NeglectAndBlightWearItFaster()
        {
            AgeingCase kept = Kept(800);
            AgeingCase empty = kept;
            empty.OccupiedPermille = 200;
            AgeingCase blighted = kept;
            blighted.LandValuePermille = 300;
            AgeingCase old = kept;
            old.AgeYears = 90;
            int baseDecay = BuildingAgeing.MonthlyDecay(kept);
            Assert.That(BuildingAgeing.MonthlyDecay(empty), Is.GreaterThan(baseDecay));
            Assert.That(BuildingAgeing.MonthlyDecay(blighted), Is.GreaterThan(baseDecay));
            Assert.That(BuildingAgeing.MonthlyDecay(old), Is.EqualTo(baseDecay + BuildingAgeing.MaxAgeDecay));
        }

        [Test]
        public void AnUnrenovatedBuildingIsEventuallyAbandoned()
        {
            int kept = MonthsToAbandon(Kept(BuildingAgeing.Full));
            Assert.That(kept, Is.GreaterThan(25 * 12), "a lived-in building lasts decades");

            AgeingCase empty = Kept(BuildingAgeing.Full);
            empty.OccupiedPermille = 0;
            int neglected = MonthsToAbandon(empty);
            Assert.That(neglected, Is.GreaterThan(0));
            Assert.That(neglected, Is.LessThan(kept), "an empty one goes sooner");
        }

        [Test]
        public void DerelictAndEmptyIsAbandonedButDerelictAndLivedInHoldsOn()
        {
            Assert.That(BuildingAgeing.ShouldAbandon(BuildingAgeing.DerelictBelow - 1, 0), Is.True);
            Assert.That(BuildingAgeing.ShouldAbandon(BuildingAgeing.DerelictBelow - 1, 500), Is.False);
            Assert.That(BuildingAgeing.ShouldAbandon(BuildingAgeing.AbandonBelow - 1, 1000), Is.True);
            Assert.That(BuildingAgeing.ShouldAbandon(BuildingAgeing.DerelictBelow, 0), Is.False);
        }

        [Test]
        public void OnlyWornBuildingsAreRenovatedAndOnlyWhereItPays()
        {
            Assert.That(BuildingAgeing.RenovateChancePer10000(Kept(BuildingAgeing.WornBelow)), Is.EqualTo(0), "good condition: nothing to do");
            int worn = BuildingAgeing.RenovateChancePer10000(Kept(BuildingAgeing.WornBelow - 1));
            int derelict = BuildingAgeing.RenovateChancePer10000(Kept(100));
            Assert.That(worn, Is.GreaterThan(0));
            Assert.That(derelict, Is.GreaterThan(worn), "the worse it is, the likelier");

            AgeingCase blighted = Kept(400);
            blighted.LandValuePermille = BuildingAgeing.RenovateMinLandValuePermille - 1;
            Assert.That(BuildingAgeing.RenovateChancePer10000(blighted), Is.EqualTo(0));

            AgeingCase unwanted = Kept(400);
            unwanted.DemandPermille = 0;
            Assert.That(BuildingAgeing.RenovateChancePer10000(unwanted), Is.EqualTo(0));
        }

        [Test]
        public void IncentivesMakeRenovationLikelier()
        {
            AgeingCase c = Kept(400);
            int none = BuildingAgeing.RenovateChancePer10000(c);
            c.IncentivePermille = 2000;
            Assert.That(BuildingAgeing.RenovateChancePer10000(c), Is.EqualTo(none * 2).Within(1));
        }

        [Test]
        public void RenovationMakesItAsNew()
        {
            AgeingCase c = Kept(400);
            AgeingOutcome outcome = BuildingAgeing.Step(c, 0f, out int after, out bool abandoned);
            Assert.That(outcome, Is.EqualTo(AgeingOutcome.Renovated));
            Assert.That(after, Is.EqualTo(BuildingAgeing.Full));
            Assert.That(abandoned, Is.False);
        }

        [Test]
        public void AnAbandonedBuildingComesBackOnlyWhereTheSpaceIsWanted()
        {
            AgeingCase c = Kept(50);
            c.Abandoned = true;
            c.OccupiedPermille = 0;
            Assert.That(BuildingAgeing.Step(c, 0f, out int after, out bool abandoned), Is.EqualTo(AgeingOutcome.Rehabilitated));
            Assert.That(after, Is.EqualTo(BuildingAgeing.Full));
            Assert.That(abandoned, Is.False);

            c.DemandPermille = BuildingAgeing.RehabilitateMinDemandPermille - 1;
            Assert.That(BuildingAgeing.Step(c, 0f, out after, out abandoned), Is.EqualTo(AgeingOutcome.Wore));
            Assert.That(abandoned, Is.True, "stays abandoned");
            Assert.That(after, Is.LessThan(50));
        }

        [Test]
        public void ConditionNeverGoesBelowNothing()
        {
            AgeingCase c = Kept(1);
            c.Abandoned = true;
            c.DemandPermille = 0;
            BuildingAgeing.Step(c, 0.5f, out int after, out _);
            Assert.That(after, Is.EqualTo(0));
        }

        [Test]
        public void BuildingsFoundWithoutAConditionStartFromTheirAge()
        {
            Assert.That(BuildingAgeing.InitialCondition(0), Is.EqualTo(BuildingAgeing.Full));
            Assert.That(BuildingAgeing.InitialCondition(10), Is.EqualTo(BuildingAgeing.Full - 10 * 12 * BuildingAgeing.BaseDecayPerMonth));
            Assert.That(BuildingAgeing.InitialCondition(200), Is.EqualTo(BuildingAgeing.LowestStartCondition), "loading never abandons buildings");
            Assert.That(BuildingAgeing.InitialCondition(-1), Is.EqualTo(BuildingAgeing.UnknownAgeCondition));
        }

        [Test]
        public void RuinsToClearAreTheAbandonedTheBurntOutAndTheDestroyed()
        {
            static bool Clears(bool abandoned = false, bool burntOut = false, bool burning = false, bool underRepair = false, bool destroyed = false, bool heritage = false) =>
                RuinRules.ShouldClear(abandoned, burntOut, burning, underRepair, destroyed, heritage);

            Assert.That(Clears(), Is.False);
            Assert.That(Clears(abandoned: true), Is.True);
            Assert.That(Clears(burntOut: true), Is.True);
            Assert.That(Clears(abandoned: true, burning: true), Is.False, "the fire is let finish");
            Assert.That(Clears(abandoned: true, underRepair: true), Is.False, "emptied only while it is repaired");
            Assert.That(Clears(abandoned: true, underRepair: true, destroyed: true), Is.True);
            Assert.That(Clears(abandoned: true, heritage: true), Is.False);
            Assert.That(Clears(underRepair: true, destroyed: true, heritage: true), Is.False);
        }

        [Test]
        public void LevelsAndAttraction()
        {
            Assert.That(BuildingAgeing.LevelOf(BuildingAgeing.Full, false), Is.EqualTo(ConditionLevel.Good));
            Assert.That(BuildingAgeing.LevelOf(BuildingAgeing.WornBelow - 1, false), Is.EqualTo(ConditionLevel.Worn));
            Assert.That(BuildingAgeing.LevelOf(BuildingAgeing.DerelictBelow - 1, false), Is.EqualTo(ConditionLevel.Derelict));
            Assert.That(BuildingAgeing.LevelOf(BuildingAgeing.Full, true), Is.EqualTo(ConditionLevel.Abandoned));

            Assert.That(BuildingAgeing.AttractionPermille(BuildingAgeing.Full, false), Is.EqualTo(1000));
            Assert.That(BuildingAgeing.AttractionPermille(BuildingAgeing.WornBelow, false), Is.EqualTo(1000));
            Assert.That(BuildingAgeing.AttractionPermille(0, false), Is.EqualTo(400));
            Assert.That(BuildingAgeing.AttractionPermille(BuildingAgeing.Full, true), Is.EqualTo(0));

            Assert.That(BuildingAgeing.HomeQuality(BuildingAgeing.Full), Is.EqualTo(70));
            Assert.That(BuildingAgeing.HomeQuality(0), Is.EqualTo(30));
        }
    }
}
