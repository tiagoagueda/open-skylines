using System;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Presentation.Tools;

namespace OpenSkylines.Tests
{
    /// <summary>The pick key's choice between what is under the cursor (issue #694).</summary>
    public class PickChoiceTests
    {
        [Test]
        public void PointThingsWinOverLinesRoadsAndZones()
        {
            var under = new[]
            {
                new PickCandidate(PickKind.Zone, 0f), new PickCandidate(PickKind.Road, 0.2f),
                new PickCandidate(PickKind.UtilityLine, 2f), new PickCandidate(PickKind.Prop, 1.4f),
            };
            Assert.That(PickChoice.Choose(under), Is.EqualTo(3));
            Assert.That(PickChoice.Choose(new[] { under[0], under[1] }), Is.EqualTo(1));
            Assert.That(PickChoice.Choose(new[] { under[0] }), Is.EqualTo(0));
        }

        [Test]
        public void OfOneKindTheNearestWins()
        {
            var props = new[] { new PickCandidate(PickKind.Prop, 1.2f), new PickCandidate(PickKind.Prop, 0.3f), new PickCandidate(PickKind.Prop, 0.9f) };
            Assert.That(PickChoice.Choose(props), Is.EqualTo(1));
            Assert.That(PickChoice.Choose(Array.Empty<PickCandidate>()), Is.EqualTo(-1));
            Assert.That(PickChoice.Choose(null), Is.EqualTo(-1));
        }

        [Test]
        public void EverySpanTypeHasItsBridgeChoice()
        {
            foreach (BridgeType type in (BridgeType[])Enum.GetValues(typeof(BridgeType)))
            {
                Assert.That(PickChoice.StyleOf(type).ToString(), Is.EqualTo(type.ToString()));
            }
        }
    }
}
