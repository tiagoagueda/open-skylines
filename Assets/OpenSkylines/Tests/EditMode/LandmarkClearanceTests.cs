using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Roads.Bridges;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Building under landmark bridges (issue #571): asset.toml's
    /// [clearance] (solid parts and the deck's underside), placed in the
    /// world, and the overhead check reading them.
    /// </summary>
    public class LandmarkClearanceTests
    {
        const string Bridge = @"id = ""ponte""
name = ""A long bridge""
type = ""landmark""
model = ""model.glb""
width_m = 40.0
depth_m = 2000.0
height_m = 190.0

[clearance]
solids = [[0.0, -500.0, 20.0, 10.0, 190.0], [0.0, 500.0, 20.0, 10.0, 190.0]]
deck = [[-1000.0, 40.0], [0.0, 70.0], [1000.0, 40.0]]
deck_half_width_m = 12.0
deck_depth_m = 8.0
";

        static AssetDefinition Parse(string clearance) => AssetDefinition.Parse(Bridge.Substring(0, Bridge.IndexOf("[clearance]")) + clearance);

        [Test]
        public void TheTableIsReadAndWrittenBack()
        {
            ClearanceSpec c = AssetDefinition.Parse(Bridge).Clearance;
            Assert.That(c, Is.Not.Null);
            Assert.That(c.Solids.Count, Is.EqualTo(2));
            Assert.That(c.Deck.Count, Is.EqualTo(3));
            Assert.That(c.DeckHalfWidthM, Is.EqualTo(12.0));
            Assert.That(c.DeckDepthM, Is.EqualTo(8.0));

            AssetDefinition again = AssetDefinition.Parse(AssetDefinition.Parse(Bridge).ToToml());
            Assert.That(again.Clearance.Solids, Is.EqualTo(c.Solids));
            Assert.That(again.Clearance.Deck, Is.EqualTo(c.Deck));
            Assert.That(AssetDefinition.Parse(Bridge.Substring(0, Bridge.IndexOf("[clearance]"))).Clearance, Is.Null, "no table, no clearance");
        }

        [Test]
        public void ATableThatIsWrongIsRefused()
        {
            Assert.Throws<ModException>(() => Parse("[clearance]\nsolids = [[0.0, 0.0, 1.0]]\n"), "a box of three numbers");
            Assert.Throws<ModException>(() => Parse("[clearance]\nsolids = [[0.0, 0.0, -1.0, 1.0, 5.0]]\n"), "a negative half size");
            Assert.Throws<ModException>(() => Parse("[clearance]\ndeck = [[0.0, 10.0]]\n"), "one deck point");
            Assert.Throws<ModException>(() => Parse("[clearance]\ndeck = [[10.0, 10.0], [0.0, 10.0]]\n"), "points out of order");
            Assert.Throws<ModException>(() => Parse("[clearance]\ndeck_half_width_m = 0.0\n"));
            Assert.Throws<ModException>(() => Parse("[clearance]\nsolids = [[0.0, 1.0e9, 1.0, 1.0, 5.0]]\n"), "too far");
            Assert.Throws<ModException>(() => Parse("[clearance]\nwalls = 3\n"), "an unknown key");
        }

        [Test]
        public void PlacedItsPartsTurnWithIt()
        {
            ClearanceSpec c = AssetDefinition.Parse(Bridge).Clearance;
            var solids = new List<ClearanceSolid>();
            var deck = new List<ClearanceDeckPiece>();
            c.Place(100f, 200f, 90f, 5f, solids, deck); // its front (+z) turned east
            Assert.That(solids.Count, Is.EqualTo(2));
            Assert.That(solids[1].X, Is.EqualTo(600f).Within(0.01f), "500 m along its length is 500 m east");
            Assert.That(solids[1].Z, Is.EqualTo(200f).Within(0.01f));
            Assert.That(solids[1].Top, Is.EqualTo(195f).Within(0.01f), "above its base");
            Assert.That(solids[1].HalfAlong, Is.EqualTo(10f));
            Assert.That(deck.Count, Is.EqualTo(2 * 125), "cut into 8 m pieces");
            float lowest = float.MaxValue;
            foreach (ClearanceDeckPiece p in deck) lowest = System.Math.Min(lowest, p.Underside);
            Assert.That(lowest, Is.EqualTo(45f).Within(0.01f), "the underside at its ends, above the base");
        }

        [Test]
        public void UnderTheDeckThingsFitButNotOnATower()
        {
            ClearanceSpec c = AssetDefinition.Parse(Bridge).Clearance;
            var solids = new List<ClearanceSolid>();
            var pieces = new List<ClearanceDeckPiece>();
            c.Place(0f, 0f, 0f, 0f, solids, pieces);
            var decks = new List<OverheadDeck>();
            foreach (ClearanceDeckPiece p in pieces)
            {
                decks.Add(new OverheadDeck(PlanBox.Between(new Vector2(p.X0, p.Z0), new Vector2(p.X1, p.Z1), p.HalfWidth), p.Underside));
            }

            var supports = new List<PlanBox>();
            foreach (ClearanceSolid s in solids) supports.Add(new PlanBox(new Vector2(s.X, s.Z), new Vector2(s.AxisX, s.AxisZ), s.HalfAlong, s.HalfAcross));

            // Under the middle of the deck (70 m up), a 20 m building fits; a 70 m one does not.
            var site = new PlanBox(new Vector2(0f, 0f), new Vector2(0f, 1f), 10f, 10f);
            Assert.That(OverheadClearance.Check(decks, supports, site, 0f, 20f, 5f, 2f).Clear, Is.True);
            OverheadVerdict tall = OverheadClearance.Check(decks, supports, site, 0f, 70f, 5f, 2f);
            Assert.That(tall.Problem, Is.EqualTo(OverheadProblem.LowClearance));
            Assert.That(tall.Short, Is.EqualTo(5f).Within(0.5f));

            var onTower = new PlanBox(new Vector2(0f, 500f), new Vector2(0f, 1f), 5f, 5f);
            Assert.That(OverheadClearance.Check(decks, supports, onTower, 0f, 5f, 5f, 2f).Problem, Is.EqualTo(OverheadProblem.Support));

            var beside = new PlanBox(new Vector2(200f, 0f), new Vector2(0f, 1f), 10f, 10f);
            Assert.That(OverheadClearance.Check(decks, supports, beside, 0f, 200f, 5f, 2f).Clear, Is.True, "away from the bridge");
        }
    }
}
