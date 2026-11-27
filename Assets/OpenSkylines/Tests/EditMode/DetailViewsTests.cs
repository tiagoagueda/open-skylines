using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The players' views that the traffic's detail area follows (issue #145).</summary>
    public class DetailViewsTests
    {
        [Test]
        public void TrafficIsDetailedInsideAnyPlayersView()
        {
            var views = new DetailViews();
            Assert.That(views.Set(1, new[] { new DetailRect(0, 0, 100, 100) }), Is.True);
            Assert.That(views.Set(2, new[] { new DetailRect(500, 500, 600, 600), new DetailRect(-300, -300, -200, -200) }), Is.True);
            Assert.That(views.Contains(50, 50), Is.True);
            Assert.That(views.Contains(550, 550), Is.True);
            Assert.That(views.Contains(-250, -250), Is.True);
            Assert.That(views.Contains(300, 300), Is.False, "between the views, not in their bounding box");
        }

        [Test]
        public void SettingTheSameViewsChangesNothingAndNoneRemovesThem()
        {
            var views = new DetailViews();
            var rects = new[] { new DetailRect(0, 0, 64, 64) };
            Assert.That(views.Set(0, rects), Is.True);
            Assert.That(views.Set(0, new[] { new DetailRect(0, 0, 64, 64) }), Is.False);
            Assert.That(views.Set(0, null), Is.True);
            Assert.That(views.Count, Is.EqualTo(0));
            Assert.That(views.Contains(10, 10), Is.False);
        }

        [Test]
        public void BadOrTooManyRectanglesAreDropped()
        {
            var views = new DetailViews();
            views.Set(0, new[]
            {
                new DetailRect(float.NaN, 0, 1, 1),
                new DetailRect(10, 10, 0, 0),
                new DetailRect(0, 0, 1, 1), new DetailRect(0, 0, 2, 2), new DetailRect(0, 0, 3, 3),
                new DetailRect(0, 0, 4, 4), new DetailRect(0, 0, 5, 5),
            });
            Assert.That(views.Of(0).Count, Is.EqualTo(DetailViews.MaxRectsPerViewer));
            Assert.That(views.Of(0)[0], Is.EqualTo(new DetailRect(0, 0, 1, 1)));
        }

        [Test]
        public void SnappingIsCoarseSoSmallPansSendNothing()
        {
            DetailRect a = DetailViews.Snap(new float[] { -100, 100, -100, 100 }, new float[] { -80, -80, 120, 120 }, 0, 20);
            DetailRect b = DetailViews.Snap(new float[] { -98, 102, -98, 102 }, new float[] { -79, -79, 121, 121 }, 2, 21);
            Assert.That(b, Is.EqualTo(a));
            Assert.That(a.MinX % DetailViews.CellMetres, Is.EqualTo(0f));
            Assert.That(a.MaxZ % DetailViews.CellMetres, Is.EqualTo(0f));
            Assert.That(a.Contains(-100 - DetailViews.CellMetres, 120 + DetailViews.CellMetres), Is.True, "grown by a square");
        }

        [Test]
        public void AViewToTheHorizonIsCutShort()
        {
            DetailRect r = DetailViews.Snap(new float[] { 0, 1e7f, float.PositiveInfinity }, new float[] { 0, 1e7f, 0 }, 0, 0);
            Assert.That(r.MaxX, Is.LessThanOrEqualTo(DetailViews.MaxReach + 2 * DetailViews.CellMetres));
            Assert.That(r.MaxZ, Is.LessThanOrEqualTo(DetailViews.MaxReach + 2 * DetailViews.CellMetres));
        }

        [Test]
        public void ViewsSurviveASave()
        {
            var views = new DetailViews();
            views.Set(3, new[] { new DetailRect(-64, -64, 128, 192) });
            views.Set(1, new[] { new DetailRect(0, 0, 64, 64), new DetailRect(640, 0, 704, 64) });
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) views.Write(w);
            ms.Position = 0;
            DetailViews loaded;
            using (var r = new BinaryReader(ms)) loaded = DetailViews.Read(r);
            Assert.That(loaded.Count, Is.EqualTo(2));
            Assert.That(loaded.Of(1), Is.EqualTo(views.Of(1)));
            Assert.That(loaded.Of(3), Is.EqualTo(views.Of(3)));
        }
    }
}
