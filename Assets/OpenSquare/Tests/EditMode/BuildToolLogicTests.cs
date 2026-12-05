using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Roads;

namespace OpenSquare.Tests
{
    /// <summary>
    /// The Unity-free parts of the refusal at the pointer (issue #632), the
    /// grid tool (issue #686) and the area bulldoze (issue #689).
    /// </summary>
    public class BuildToolLogicTests
    {
        sealed class Brush
        {
            public string Reason { get; private set; }
            public Brush(string reason = null) => Reason = reason;
        }

        sealed class Junction
        {
            public string Refusal { get; private set; } = "No junction.";
        }

        sealed class Budget
        {
            public string Error { get; private set; } = "No money.";
        }

        sealed class Order
        {
            // An input of the command, not its refusal.
            public string Reason { get; set; } = "a storm";
        }

        [Test]
        public void ARefusalIsReadFromTheResultACommandWrites()
        {
            Assert.That(CommandRefusalText.Of(new Brush("Not here.")), Is.EqualTo("Not here."));
            Assert.That(CommandRefusalText.Of(new Brush()), Is.Null);
            Assert.That(CommandRefusalText.Of(new Brush(string.Empty)), Is.Null);
            Assert.That(CommandRefusalText.Of(new Junction()), Is.EqualTo("No junction."));
            Assert.That(CommandRefusalText.Of(new Budget()), Is.EqualTo("No money."));
            Assert.That(CommandRefusalText.Of(new Order()), Is.Null, "a property anyone may set is an input");
            Assert.That(CommandRefusalText.Of(null), Is.Null);
        }

        [Test]
        public void TheMessageStaysAFewSecondsAndTheSameOneStartsOver()
        {
            var message = new CursorMessage();
            Assert.That(message.TextAt(0), Is.Null);
            message.Show("Not here.", 10);
            Assert.That(message.TextAt(10 + CursorMessage.MinSeconds - 0.1), Is.EqualTo("Not here."));
            message.Show("Not here.", 12);
            Assert.That(message.TextAt(12 + CursorMessage.MinSeconds - 0.1), Is.EqualTo("Not here."));
            Assert.That(message.TextAt(12 + CursorMessage.MinSeconds), Is.Null);
            message.Show(null, 30);
            message.Show(string.Empty, 30);
            Assert.That(message.TextAt(30), Is.Null);
            Assert.That(CursorMessage.SecondsFor(new string('x', 100)), Is.GreaterThan(CursorMessage.MinSeconds));
            Assert.That(CursorMessage.SecondsFor(new string('x', 10_000)), Is.EqualTo(CursorMessage.MaxSeconds));
        }

        [Test]
        public void AGridTakesWholeBlocksFromItsCornerTowardsTheThirdPoint()
        {
            Assert.That(StreetGrid.FromCorners(0, 0, 310, 0, 50, 190, 100f, out StreetGrid grid), Is.True);
            Assert.That(grid.Columns, Is.EqualTo(3));
            Assert.That(grid.Rows, Is.EqualTo(2));
            Assert.That(grid.CentreX, Is.EqualTo(150f).Within(0.01f));
            Assert.That(grid.CentreZ, Is.EqualTo(100f).Within(0.01f));

            // To the other side of the first line, it reaches that way.
            Assert.That(StreetGrid.FromCorners(0, 0, 300, 0, 0, -200, 100f, out StreetGrid other), Is.True);
            Assert.That(other.CentreZ, Is.EqualTo(-100f).Within(0.01f));

            // Turned: along +z.
            Assert.That(StreetGrid.FromCorners(0, 0, 0, 200, -100, 0, 100f, out StreetGrid turned), Is.True);
            Assert.That(turned.CentreX, Is.EqualTo(-50f).Within(0.01f));
            Assert.That(turned.CentreZ, Is.EqualTo(100f).Within(0.01f));

            Assert.That(StreetGrid.FromCorners(0, 0, 0, 0, 10, 10, 100f, out _), Is.False);
            Assert.That(StreetGrid.BlocksFor(1f, 100f), Is.EqualTo(1));
            Assert.That(StreetGrid.BlocksFor(1e9f, 100f), Is.EqualTo(StreetGrid.MaxBlocks));
        }

        [Test]
        public void AGridsStreetsCloseItsBlocksAndTheOuterFourAreItsEdge()
        {
            var grid = new StreetGrid(10, 20, 0, 3, 2, 100);
            List<StreetGrid.Street> streets = grid.Streets();
            Assert.That(streets.Count, Is.EqualTo(3 + 2 + 2));
            Assert.That(streets.Count(s => s.Edge), Is.EqualTo(4));
            Assert.That(streets.Min(s => s.X0), Is.EqualTo(-140f).Within(0.01f));
            Assert.That(streets.Max(s => s.X1), Is.EqualTo(160f).Within(0.01f));
            Assert.That(streets.Min(s => s.Z0), Is.EqualTo(-80f).Within(0.01f));
            Assert.That(streets.Max(s => s.Z1), Is.EqualTo(120f).Within(0.01f));
        }

        [Test]
        public void OblongBlocksAreLongAlongTheFirstSideAndDeepAcrossIt()
        {
            // Three blocks of 100 m along, two of 60 m across: 300 m by 120 m.
            var grid = new StreetGrid(0f, 0f, 0f, 3, 2, 100f, 60f);
            Assert.That(grid.Width, Is.EqualTo(300f));
            Assert.That(grid.Depth, Is.EqualTo(120f));
            List<StreetGrid.Street> streets = grid.Streets();
            Assert.That(streets.Count, Is.EqualTo(3 + 4), "three across, four along");

            var across = streets.Where(s => System.Math.Abs(s.Z1 - s.Z0) < 0.01f).ToList();
            Assert.That(across.Count, Is.EqualTo(3));
            Assert.That(across.Min(s => s.Z0), Is.EqualTo(-60f).Within(0.01f));
            Assert.That(across.Max(s => s.Z0), Is.EqualTo(60f).Within(0.01f), "60 m apart, not 100");

            var along = streets.Where(s => System.Math.Abs(s.X1 - s.X0) < 0.01f).ToList();
            Assert.That(along.Count, Is.EqualTo(4));
            Assert.That(along.Min(s => s.X0), Is.EqualTo(-150f).Within(0.01f));
            Assert.That(along.Max(s => s.X0), Is.EqualTo(150f).Within(0.01f));

            // Drawn corners: 310 m along, 120 m across, blocks of 100 by 50: three by two.
            Assert.That(StreetGrid.FromCorners(0, 0, 310, 0, 0, -120, 100f, 50f, out StreetGrid drawn), Is.True);
            Assert.That(drawn.Columns, Is.EqualTo(3));
            Assert.That(drawn.Rows, Is.EqualTo(2));
            Assert.That(drawn.BlockDepth, Is.EqualTo(50f));
            Assert.That(drawn.Depth, Is.EqualTo(100f));
            Assert.That(StreetGrid.FromCorners(0, 0, 310, 0, 0, -120, 100f, 5f, out _), Is.False, "a depth below the smallest block");
        }

        [Test]
        public void TheBlockSizeStepsThroughTheOfferedOnes()
        {
            Assert.That(StreetGrid.StepBlockSize(100f, true), Is.EqualTo(120f));
            Assert.That(StreetGrid.StepBlockSize(100f, false), Is.EqualTo(80f));
            Assert.That(StreetGrid.StepBlockSize(300f, true), Is.EqualTo(300f));
            Assert.That(StreetGrid.StepBlockSize(40f, false), Is.EqualTo(40f));
        }

        [Test]
        public void ADraggedAreaIsOrderedAndBounded()
        {
            AreaSelection area = AreaSelection.Drag(10, 10, -20, 50);
            Assert.That(area.Contains(0, 30), Is.True);
            Assert.That(area.Contains(11, 30), Is.False);
            Assert.That(area.Width, Is.EqualTo(30f));
            Assert.That(area.Depth, Is.EqualTo(40f));

            AreaSelection far = AreaSelection.Drag(0, 0, 50_000, -50_000);
            Assert.That(far.Width, Is.EqualTo(AreaSelection.MaxSide));
            Assert.That(far.Depth, Is.EqualTo(AreaSelection.MaxSide));
        }

        [Test]
        public void OneGoRemovesABoundedNumberOfThings()
        {
            var items = Enumerable.Range(0, AreaSelection.MaxItems + 7).ToList();
            Assert.That(AreaSelection.Bound(items), Is.EqualTo(7));
            Assert.That(items.Count, Is.EqualTo(AreaSelection.MaxItems));
            Assert.That(AreaSelection.Bound(items), Is.EqualTo(0));
        }
    }
}
