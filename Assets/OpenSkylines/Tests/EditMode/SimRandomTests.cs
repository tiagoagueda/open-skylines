using NUnit.Framework;
using OpenSkylines.Core;

namespace OpenSkylines.Tests
{
    public class SimRandomTests
    {
        [Test]
        public void SameInputsGiveSameSequence()
        {
            var a = SimRandom.ForTick(42u, 7u, 1000ul);
            var b = SimRandom.ForTick(42u, 7u, 1000ul);
            for (int i = 0; i < 16; i++)
            {
                Assert.That(a.NextUInt(), Is.EqualTo(b.NextUInt()));
            }
        }

        [Test]
        public void DifferentStreamsOrTicksDiffer()
        {
            uint baseline = SimRandom.ForTick(42u, 7u, 1000ul).NextUInt();
            Assert.That(SimRandom.ForTick(42u, 8u, 1000ul).NextUInt(), Is.Not.EqualTo(baseline));
            Assert.That(SimRandom.ForTick(42u, 7u, 1001ul).NextUInt(), Is.Not.EqualTo(baseline));
            Assert.That(SimRandom.ForTick(43u, 7u, 1000ul).NextUInt(), Is.Not.EqualTo(baseline));
            Assert.That(SimRandom.ForTick(42u, 7u, 1000ul + (1ul << 32)).NextUInt(), Is.Not.EqualTo(baseline));
        }

        [Test]
        public void ZeroInputsStillGiveAValidGenerator()
        {
            Assert.DoesNotThrow(() => SimRandom.ForTick(0u, 0u, 0ul).NextFloat());
            Assert.DoesNotThrow(() => SimRandom.ForEntity(0u, 0u, 0ul, 0).NextFloat());
        }
    }
}
