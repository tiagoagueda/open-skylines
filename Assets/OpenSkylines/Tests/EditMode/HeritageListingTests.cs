using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain.Import;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Heritage protection's rules (issue #277): what is protected, OpenStreetMap's listed buildings, the proposals.</summary>
    public class HeritageListingTests
    {
        static bool Listed(params string[] pairs)
        {
            var tags = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) tags[pairs[i]] = pairs[i + 1];
            return HeritageListing.ListedByTags(tags);
        }

        [Test]
        public void ListedOrInAHeritageAreaIsProtected()
        {
            Assert.That(HeritageListing.IsProtected(false, ProtectedKind.None), Is.False);
            Assert.That(HeritageListing.IsProtected(true, ProtectedKind.None), Is.True, "a listed building is protected wherever it stands");
            Assert.That(HeritageListing.IsProtected(false, ProtectedKind.Heritage | ProtectedKind.FloodPlain), Is.True, "a heritage area protects what stands in it");
            Assert.That(HeritageListing.IsProtected(false, ProtectedKind.Nature | ProtectedKind.FloodPlain), Is.False, "nature and flood plains protect land, not buildings");
        }

        [Test]
        public void HeritageAndListedStatusTagsList()
        {
            Assert.That(Listed("building", "church", "heritage", "2"), Is.True);
            Assert.That(Listed("building", "house", "listed_status", "Grade II"), Is.True);
            Assert.That(Listed("building", "house", "heritage", "no"), Is.False);
            Assert.That(Listed("building", "house", "listed_status", "None"), Is.False);
            Assert.That(Listed("building", "house", "historic", "building"), Is.False, "old is not the same as protected");
            Assert.That(Listed("building", "house"), Is.False);
            Assert.That(HeritageListing.ListedByTags(null), Is.False);
        }

        [Test]
        public void ListingRefusesWhatHasNothingToChange()
        {
            Assert.That(HeritageListing.ListingRefusal(false, false, false, true), Is.Not.Null, "no building");
            Assert.That(HeritageListing.ListingRefusal(true, true, false, true), Is.Not.Null, "coming down");
            Assert.That(HeritageListing.ListingRefusal(true, false, true, true), Is.Not.Null, "already listed");
            Assert.That(HeritageListing.ListingRefusal(true, false, false, false), Is.Not.Null, "not listed");
            Assert.That(HeritageListing.ListingRefusal(true, false, false, true), Is.Null);
            Assert.That(HeritageListing.ListingRefusal(true, false, true, false), Is.Null);
            Assert.That(HeritageListing.DemolitionRefusal(true), Is.Not.EqualTo(HeritageListing.DemolitionRefusal(false)));
        }

        [Test]
        public void ListingIsAPlanChangeAndDelistingIsDecidedLikeADemolition()
        {
            var at = new MapPoint(120, -40);
            object payload = new object();
            ProposalRequest list = HeritageListing.ListRequest(3, 1890, at, payload);
            Assert.That(list.Kind, Is.EqualTo(Decisions.LandUsePlanChange));
            Assert.That(list.Contested, Is.False);
            Assert.That(list.TitleArgs, Is.EqualTo(new object[] { 1890 }));
            Assert.That(list.HasLocation && list.Location.X == 120 && list.Location.Z == -40);
            Assert.That(list.Payload, Is.SameAs(payload));
            Assert.That(list.SponsorParty, Is.EqualTo(3));
            Assert.That(list.LocalImpactBp[(int)Topic.Pollution], Is.GreaterThan(0), "neighbours keep their townscape");
            Assert.That(list.Stance.Growth, Is.LessThan(0));

            ProposalRequest delist = HeritageListing.DelistRequest(-1, 0, at, payload);
            Assert.That(delist.Kind, Is.EqualTo(Decisions.HeritageDemolition));
            Assert.That(Decisions.Challengeable(delist.Kind), Is.True, "a court can hear a challenge");
            Assert.That(delist.Contested, Is.True);
            Assert.That(delist.TitleArgs, Is.Empty, "an unknown year is left out of the title");
            Assert.That(delist.LocalImpactBp[(int)Topic.Pollution], Is.LessThan(0));
            Assert.That(delist.Stance.Growth, Is.GreaterThan(0));
        }

        const string Xml = @"<?xml version='1.0' encoding='UTF-8'?>
<osm version='0.6'>
  <way id='30'>
    <nd lat='38.72' lon='-9.14'/><nd lat='38.72' lon='-9.1397'/><nd lat='38.7202' lon='-9.1397'/><nd lat='38.7202' lon='-9.14'/><nd lat='38.72' lon='-9.14'/>
    <tag k='building' v='church'/><tag k='heritage' v='2'/><tag k='start_date' v='1755'/>
  </way>
  <way id='31'>
    <nd lat='38.721' lon='-9.14'/><nd lat='38.721' lon='-9.1397'/><nd lat='38.7212' lon='-9.1397'/><nd lat='38.7212' lon='-9.14'/><nd lat='38.721' lon='-9.14'/>
    <tag k='building' v='apartments'/><tag k='historic' v='building'/>
  </way>
</osm>";

        [Test]
        public void RealListedBuildingsAreReadAndKeptWithTheMap()
        {
            var found = new Dictionary<long, OsmBuilding>();
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(Xml)))
            {
                OsmBuildings.Read(stream, 38.72, -9.14, -5000f, -5000f, 5000f, 5000f, found);
            }

            Assert.That(found.Keys, Has.Member(30L));
            Assert.That(found.Keys, Has.Member(31L));
            Assert.That(found[30].Heritage, Is.True);
            Assert.That(found[31].Heritage, Is.False);

            string folder = Path.Combine(Path.GetTempPath(), "HeritageListingTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var list = new List<OsmBuilding> { found[30], found[31] };
                OsmBuildings.Write(Path.Combine(folder, OsmBuildings.FileName), list);
                List<OsmBuilding> back = OsmBuildings.Load(folder);
                Assert.That(back.Count, Is.EqualTo(2));
                Assert.That(back[0].Heritage, Is.True);
                Assert.That(back[1].Heritage, Is.False);
                Assert.That(back[0].StartYear, Is.EqualTo(1755));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }
    }
}
