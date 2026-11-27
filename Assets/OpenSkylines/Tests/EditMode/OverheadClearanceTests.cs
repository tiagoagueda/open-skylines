using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Bridges;

namespace OpenSkylines.Tests
{
    /// <summary>Building under bridges and viaducts (issue #35): the one rule for what fits under a deck. Unity-free.</summary>
    public class OverheadClearanceTests
    {
        static BridgeRules Rules => BridgeRules.Default();

        /// <summary>A level viaduct along X from -100 to 100, 12 m wide, its underside 18 m up, on piers every 30 m from -90.</summary>
        static void Viaduct(out List<OverheadDeck> decks, out List<PlanBox> piers)
        {
            decks = new List<OverheadDeck>();
            piers = new List<PlanBox>();
            for (float x = -100f; x < 100f; x += OverheadClearance.PieceLength)
            {
                decks.Add(new OverheadDeck(PlanBox.Between(new Vector2(x, 0f), new Vector2(x + OverheadClearance.PieceLength, 0f), 6f), 18f));
            }

            for (float x = -90f; x <= 90f; x += 30f)
            {
                piers.Add(new PlanBox(new Vector2(x, 0f), new Vector2(1f, 0f), 1f, 6f));
            }
        }

        static PlanBox Square(float x, float z, float half) => new PlanBox(new Vector2(x, z), new Vector2(0f, 1f), half, half);

        [Test]
        public void BoxesOverlapOnlyWhenTheyMeet()
        {
            PlanBox a = Square(0f, 0f, 5f);
            Assert.That(PlanBox.Overlap(a, Square(9f, 0f, 5f)), Is.True);
            Assert.That(PlanBox.Overlap(a, Square(11f, 0f, 5f)), Is.False);
            Assert.That(PlanBox.Overlap(a, Square(11f, 0f, 5f), margin: 1f), Is.True, "a margin grows both");
            var diagonal = new PlanBox(new Vector2(9f, 9f), new Vector2(1f, 1f), 2f, 2f);
            Assert.That(PlanBox.Overlap(a, diagonal), Is.False, "a turned box off the corner");
        }

        [Test]
        public void SomethingLowEnoughFitsUnderTheDeck()
        {
            Viaduct(out List<OverheadDeck> decks, out List<PlanBox> piers);
            // Between two piers, on ground at 0: 18 m less 2.5 m of clearance leaves 15.5 m.
            PlanBox site = Square(-75f, 0f, 5f);
            OverheadVerdict v = OverheadClearance.Check(decks, piers, site, 0f, 12f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(v.Clear, Is.True);
            Assert.That(v.Headroom, Is.EqualTo(15.5f).Within(1e-4f));
        }

        [Test]
        public void SomethingTooTallIsRefusedSayingByHowMuch()
        {
            Viaduct(out List<OverheadDeck> decks, out List<PlanBox> piers);
            OverheadVerdict v = OverheadClearance.Check(decks, piers, Square(-75f, 0f, 5f), 0f, 20f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(v.Problem, Is.EqualTo(OverheadProblem.LowClearance));
            Assert.That(v.Short, Is.EqualTo(4.5f).Within(1e-4f));

            OverheadVerdict higherGround = OverheadClearance.Check(decks, piers, Square(-75f, 0f, 5f), 5f, 12f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(higherGround.Short, Is.EqualTo(1.5f).Within(1e-4f), "rising ground leaves less room");
        }

        [Test]
        public void NothingStandsOnAPier()
        {
            Viaduct(out List<OverheadDeck> decks, out List<PlanBox> piers);
            OverheadVerdict v = OverheadClearance.Check(decks, piers, Square(-60f, 0f, 3f), 0f, 3f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(v.Problem, Is.EqualTo(OverheadProblem.Support));

            // Just clear of the pier and its margin: 1 m of pier, 2 m of margin, then the footprint.
            OverheadVerdict beside = OverheadClearance.Check(decks, piers, Square(-60f + 1f + 2f + 3.2f, 0f, 3f), 0f, 3f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(beside.Clear, Is.True);
        }

        [Test]
        public void AwayFromTheDeckThereIsNoLimit()
        {
            Viaduct(out List<OverheadDeck> decks, out List<PlanBox> piers);
            OverheadVerdict v = OverheadClearance.Check(decks, piers, Square(-75f, 30f, 5f), 0f, 200f, Rules.BuildingClearance, Rules.PierMargin);
            Assert.That(v.Clear, Is.True);
            Assert.That(float.IsPositiveInfinity(v.Headroom), Is.True);
            Assert.That(float.IsPositiveInfinity(OverheadClearance.LowestUnderside(null, Square(0f, 0f, 1f))), Is.True);
        }

        [Test]
        public void TheLowestDeckOverAFootprintCounts()
        {
            var decks = new List<OverheadDeck>
            {
                new OverheadDeck(PlanBox.Between(new Vector2(-50f, 0f), new Vector2(50f, 0f), 5f), 30f),
                new OverheadDeck(PlanBox.Between(new Vector2(0f, -50f), new Vector2(0f, 50f), 5f), 12f), // a lower viaduct across
            };
            Assert.That(OverheadClearance.LowestUnderside(decks, Square(0f, 0f, 4f)), Is.EqualTo(12f));
            Assert.That(OverheadClearance.LowestUnderside(decks, Square(30f, 0f, 4f)), Is.EqualTo(30f));
        }

        [Test]
        public void DecksAreDeeperOverPiersAndArchesFillTheirEnds()
        {
            BridgeRules rules = Rules;
            float girderMid = OverheadClearance.DepthUnder(BridgeType.Girder, 200f, 0.5f, false, rules);
            float girderPier = OverheadClearance.DepthUnder(BridgeType.Girder, 200f, 0f, false, rules);
            Assert.That(girderMid, Is.EqualTo(rules.DepthAt(BridgeType.Girder, 200f)).Within(1e-4f));
            Assert.That(girderPier, Is.EqualTo(rules.DepthOverPier(BridgeType.Girder, 200f)).Within(1e-4f));

            // An arch under the deck: its crown meets the deck, its springings are a rise lower.
            float crown = OverheadClearance.DepthUnder(BridgeType.Arch, 120f, 0.5f, false, rules);
            float springing = OverheadClearance.DepthUnder(BridgeType.Arch, 120f, 0f, false, rules);
            Assert.That(crown, Is.EqualTo(rules.DepthAt(BridgeType.Arch, 120f)).Within(1e-4f));
            Assert.That(springing, Is.EqualTo(rules.DepthAt(BridgeType.Arch, 120f) + rules.ArchRise(120f)).Within(1e-4f));
            Assert.That(OverheadClearance.DepthUnder(BridgeType.Arch, 120f, 0f, true, rules), Is.EqualTo(rules.DepthAt(BridgeType.Arch, 120f)).Within(1e-4f),
                "a tied arch stands over the deck, not under it");
        }
    }
}
