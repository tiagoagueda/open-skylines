using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Roads near capacity and the upgrade suggested for them (issue #729).</summary>
    public class RoadCapacityTests
    {
        static RoadLoad Load(float vehicles, float share, int lanes = 2, float length = 200f) =>
            RoadCapacity.LoadOf(new RoadPeak(8, vehicles, share), lanes, length);

        [Test]
        public void ARoadIsNearCapacityWhenFullOrSlowWithTrafficEnough()
        {
            // 200 m of two lanes is 0.4 lane-km.
            Assert.That(Load(4f, 0.9f), Is.EqualTo(RoadLoad.Fine));
            Assert.That(Load(7f, 0.5f), Is.EqualTo(RoadLoad.Near), "17 a lane-km and slow");
            Assert.That(Load(7f, 0.8f), Is.EqualTo(RoadLoad.Fine), "as many, moving well");
            Assert.That(Load(15f, 0.8f), Is.EqualTo(RoadLoad.Near), "37 a lane-km at any speed");
            Assert.That(Load(11f, 0.3f), Is.EqualTo(RoadLoad.Over), "27 a lane-km and crawling");
            Assert.That(Load(26f, 0.8f), Is.EqualTo(RoadLoad.Over), "65 a lane-km");
        }

        [Test]
        public void ACarOrTwoAtARedLightIsNotCapacity()
        {
            Assert.That(Load(2f, 0.1f, lanes: 1, length: 20f), Is.EqualTo(RoadLoad.Fine));
            Assert.That(Load(5f, 0.2f, lanes: 2, length: 2000f), Is.EqualTo(RoadLoad.Fine), "slow but nearly empty");
            Assert.That(RoadCapacity.LoadOf(new RoadPeak(-1, 0f, 1f), 2, 100f), Is.EqualTo(RoadLoad.Fine));
        }

        static RoadShapeFacts Road(string id, RoadClass roadClass, int forward, int backward, float width, bool walkways = true, bool tram = false,
            bool bus = false, bool paved = true) => new RoadShapeFacts(id, roadClass, forward, backward, walkways, tram, bus, paved, width);

        static readonly List<RoadShapeFacts> Menu = new List<RoadShapeFacts>
        {
            Road("local", RoadClass.Local, 1, 1, 12f),
            Road("one-way", RoadClass.Local, 1, 0, 10.7f),
            Road("collector", RoadClass.Collector, 1, 1, 18f),
            Road("avenue", RoadClass.Arterial, 2, 2, 28f),
            Road("wide", RoadClass.Arterial, 2, 2, 24.4f),
            Road("rural", RoadClass.Rural, 1, 1, 9f, walkways: false),
            Road("gravel", RoadClass.Rural, 1, 1, 7.5f, walkways: false, paved: false),
            Road("trunk", RoadClass.Trunk, 1, 1, 12.5f, walkways: false),
            Road("expressway", RoadClass.Trunk, 2, 2, 28f, walkways: false),
            Road("motorway", RoadClass.Motorway, 2, 2, 32f, walkways: false),
            Road("footway", RoadClass.Footway, 0, 0, 6f),
        };

        static string Suggest(string id) => RoadCapacity.SuggestUpgrade(Menu.Find(r => r.Id == id), Menu);

        [Test]
        public void TheUpgradeIsTheSmallestRoadLikeItThatCarriesClearlyMore()
        {
            Assert.That(Suggest("local"), Is.EqualTo("collector"));
            Assert.That(Suggest("collector"), Is.EqualTo("wide"), "of the two avenues the narrower");
            Assert.That(Suggest("rural"), Is.EqualTo("trunk"), "a paved road between towns");
        }

        [Test]
        public void NoneIsSuggestedWhereNoRoadLikeItCarriesMore()
        {
            Assert.That(Suggest("one-way"), Is.Null, "no wider one-way street in the menu");
            Assert.That(Suggest("wide"), Is.Null, "an avenue keeps its pavements: the expressway has none");
            Assert.That(Suggest("motorway"), Is.Null);
            Assert.That(RoadCapacity.SuggestUpgrade(Road("tram-street", RoadClass.Collector, 1, 1, 12f, tram: true), Menu), Is.Null, "the tram track stays");
        }
    }
}
