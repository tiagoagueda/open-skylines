using NUnit.Framework;
using OpenSkylines.Core.Geology;

namespace OpenSkylines.Tests
{
    /// <summary>The scenario editor's geology brush: ids, sizes and the undo record (pure; runs in .NET too).</summary>
    public class GeologyBrushTests
    {
        [Test]
        public void EveryUnitHasAnIdThatParsesBack()
        {
            foreach (GeologyUnit unit in GeologyUnits.All)
            {
                string id = GeologyBrush.Id(unit);
                Assert.That(id, Is.EqualTo(id.ToLowerInvariant()), unit.ToString());
                Assert.That(GeologyBrush.TryParse(id, out GeologyUnit parsed), Is.True, id);
                Assert.That(parsed, Is.EqualTo(unit));
                Assert.That(GeologyBrush.TryParse(id.ToUpperInvariant(), out parsed), Is.True, id);
                Assert.That(parsed, Is.EqualTo(unit));
            }

            Assert.That(GeologyBrush.Id(GeologyUnit.CoastalMarsh), Is.EqualTo("coastal_marsh"));
            Assert.That(GeologyBrush.TryParse("unknown", out _), Is.False, "no data is not a unit to paint");
            Assert.That(GeologyBrush.TryParse("lava", out _), Is.False);
        }

        [Test]
        public void BrushSizeStaysWithinItsLimits()
        {
            float r = GeologyBrush.DefaultRadius;
            for (int i = 0; i < 100; i++) r = GeologyBrush.Resize(r, larger: false);
            Assert.That(r, Is.EqualTo(GeologyBrush.MinRadius));
            for (int i = 0; i < 100; i++) r = GeologyBrush.Resize(r, larger: true);
            Assert.That(r, Is.EqualTo(GeologyBrush.MaxRadius));
            Assert.That(GeologyBrush.Resize(GeologyBrush.DefaultRadius, true), Is.GreaterThan(GeologyBrush.DefaultRadius));
        }

        [Test]
        public void AStrokeKeepsWhatEachCellWasBeforeItFirstChanged()
        {
            var first = new GeologyStroke();
            first.Record(3, 4, GeologyUnit.Chalk);
            first.Record(5, 4, GeologyUnit.Granite);
            first.Record(3, 4, GeologyUnit.Alluvium); // painted again in the same command: ignored

            var second = new GeologyStroke();
            second.Record(3, 4, GeologyUnit.Alluvium); // what the first command left
            second.Record(6, 4, GeologyUnit.Schist);

            var stroke = new GeologyStroke();
            stroke.Merge(first);
            stroke.Merge(second);
            stroke.Merge(null);

            Assert.That(stroke.Count, Is.EqualTo(3));
            Assert.That(stroke.Before, Has.Member(new GeologyCell(3, 4, GeologyUnit.Chalk)));
            Assert.That(stroke.Before, Has.Member(new GeologyCell(5, 4, GeologyUnit.Granite)));
            Assert.That(stroke.Before, Has.Member(new GeologyCell(6, 4, GeologyUnit.Schist)));
            Assert.That(stroke.Before, Has.No.Member(new GeologyCell(3, 4, GeologyUnit.Alluvium)));

            // Cells with swapped or large indices do not collide.
            var wide = new GeologyStroke();
            wide.Record(1, 0, GeologyUnit.Chalk);
            wide.Record(0, 1, GeologyUnit.Chalk);
            wide.Record(70000, 70000, GeologyUnit.Chalk);
            Assert.That(wide.Count, Is.EqualTo(3));
        }
    }
}
