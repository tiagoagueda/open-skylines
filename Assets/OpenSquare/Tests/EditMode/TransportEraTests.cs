using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Transport;

namespace OpenSquare.Tests
{
    /// <summary>Transport types have a first year, and the tools grey before it (issue #829).</summary>
    public class TransportEraTests
    {
        [Test]
        public void ZeroIsAlwaysOpen()
        {
            Assert.That(TransportEra.Open(0, 1700), Is.True);
            Assert.That(TransportEra.Refusal(0, 1700), Is.Null);
        }

        [Test]
        public void ClosedBeforeItsFirstYearAndOpenFromIt()
        {
            Assert.That(TransportEra.Open(1880, 1879), Is.False);
            Assert.That(TransportEra.Open(1880, 1880), Is.True);
            Assert.That(TransportEra.Refusal(1880, 1879), Is.Not.Null);
            Assert.That(TransportEra.Refusal(1880, 1900), Is.Null);
        }

        [Test]
        public void NoClockRefusesNothing()
        {
            Assert.That(TransportEra.Refusal(2030, null), Is.Null);
        }

        [Test]
        public void ADryMapRefusesSailing()
        {
            Assert.That(TransportEra.WaterRefusal(false), Is.Not.Null);
            Assert.That(TransportEra.WaterRefusal(true), Is.Null);
        }

        [Test]
        public void BaseTypesCarryTheirYears()
        {
            TransportContent content = TransportContent.Current;
            Assert.That(content.Facilities.Find("tram.depot").FirstYear, Is.EqualTo(1880));
            Assert.That(content.Facilities.Find("rail.station").FirstYear, Is.EqualTo(1840));
            Assert.That(content.Facilities.Find("bus.depot").FirstYear, Is.EqualTo(1920));
            Assert.That(content.Facilities.Find("parking.surface").FirstYear, Is.EqualTo(1920));
            Assert.That(content.Funiculars.Find("funicular.hill").FirstYear, Is.EqualTo(1870));
            Assert.That(content.Facilities.All.All(t => t.FirstYear > 0), Is.True, "every facility has a year");
        }
    }
}
