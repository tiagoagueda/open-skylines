using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>An asset's tourism role, declared beside its other roles ([attraction], #418).</summary>
    public class AssetRolesTests
    {
        const string Tower =
            "id = \"tower\"\nname = \"Tower\"\ntype = \"landmark\"\nmodel = \"model.glb\"\nwidth_m = 20\ndepth_m = 20\nheight_m = 120\n" +
            "[landmark]\nreal_name = \"Real Tower\"\n" +
            "[broadcast]\nantenna_height_m = 110\ntv_range_km = 60\n";

        [Test]
        public void ALandmarkThatSaysNothingKeepsTheSizeBasedGuess()
        {
            AssetDefinition a = AssetDefinition.Parse(Tower);
            Assert.That(a.Attraction, Is.Null);
            AttractionSpec s = AssetAttraction.Of(a);
            AttractionSpec guess = AttractionSpec.ForLandmark(120, 20, 20, true);
            Assert.That(s.Points, Is.EqualTo(guess.Points));
            Assert.That(s.TicketCents, Is.EqualTo(0));
        }

        [Test]
        public void ATowerClosedToVisitorsIsNoAttractionButStillATransmitter()
        {
            AssetDefinition a = AssetDefinition.Parse(Tower + "[attraction]\nnone = true\n");
            Assert.That(AssetAttraction.Of(a), Is.Null);
            Assert.That(a.Broadcast, Is.Not.Null, "its telecom role is its own");
        }

        [Test]
        public void APaidObservationDeckDeclaresItsTerms()
        {
            AssetDefinition a = AssetDefinition.Parse(Tower +
                "[attraction]\nkind = \"landmark\"\npoints = \"auto\"\ncapacity = 2500\nopen = 9.5\nclose = 23\ndays = \"tue-sun\"\nticket = 12.5\nstay = 75\noutdoor = false\n");
            AttractionSpec s = AssetAttraction.Of(a);
            Assert.That(s.Points, Is.EqualTo(AttractionSpec.ForLandmark(120, 20, 20, true).Points), "auto: from its size");
            Assert.That(s.CapacityPerDay, Is.EqualTo(2500));
            Assert.That(s.TicketCents, Is.EqualTo(1250));
            Assert.That(s.StayMinutes, Is.EqualTo(75));
            Assert.That(s.Outdoor, Is.False);
            Assert.That(s.Hours.OpenMinute, Is.EqualTo(9 * 60 + 30));
            Assert.That(s.Hours.CloseMinute, Is.EqualTo(23 * 60));
            Assert.That(s.Hours.OpensOn(0), Is.False, "closed on Mondays");
            Assert.That(s.Check("tower"), Is.Null);

            // It writes back the same.
            AssetDefinition again = AssetDefinition.Parse(a.ToToml());
            AttractionSpec t = AssetAttraction.Of(again);
            Assert.That(t.TicketCents, Is.EqualTo(1250));
            Assert.That(t.Hours, Is.EqualTo(s.Hours));
            Assert.That(again.Attraction.AutoPoints, Is.True);
        }

        [Test]
        public void AnyAssetTypeCanBeAnAttraction()
        {
            AssetDefinition shop = AssetDefinition.Parse("id = \"market\"\ntype = \"prop\"\nmodel = \"m.glb\"\n");
            Assert.That(AssetAttraction.Of(shop), Is.Null, "nothing declared: not an attraction");
            AssetDefinition hall = AssetDefinition.Parse("id = \"market\"\ntype = \"prop\"\nmodel = \"m.glb\"\n[attraction]\nkind = \"other\"\npoints = 40\n");
            Assert.That(AssetAttraction.Of(hall).Points, Is.EqualTo(40));
        }

        [Test]
        public void ABusinessInsideIsItsOwnRoleWithItsOwner()
        {
            AssetDefinition a = AssetDefinition.Parse(Tower +
                "[attraction]\npoints = 50\nowner = \"private\"\nstorm_closes = true\n" +
                "[commerce]\nkinds = [\"restaurant\", \"shop\"]\nfloor_area_m2 = [400, 150]\nowner = \"municipal\"\n");
            Assert.That(a.Commerce.Units.Count, Is.EqualTo(2));
            Assert.That(a.Commerce.Units[0].Kind, Is.EqualTo(CommerceKind.Restaurant));
            Assert.That(a.Commerce.Units[1].FloorAreaM2, Is.EqualTo(150));
            Assert.That(a.Commerce.Owner, Is.EqualTo(AttractionOwner.Municipal));
            AttractionSpec s = AssetAttraction.Of(a);
            Assert.That(s.Owner, Is.EqualTo(AttractionOwner.Private));
            Assert.That(s.ClosesInStorms, Is.True);

            AssetDefinition again = AssetDefinition.Parse(a.ToToml());
            Assert.That(again.Commerce.Units.Count, Is.EqualTo(2));
            Assert.That(again.Commerce.Owner, Is.EqualTo(AttractionOwner.Municipal));
            Assert.That(AssetAttraction.Of(again).Owner, Is.EqualTo(AttractionOwner.Private));
            Assert.That(AssetAttraction.Of(again).ClosesInStorms, Is.True);
        }

        [Test]
        public void OnlyTheCitysOwnAttractionsTicketsReachItsBudget()
        {
            var city = new OpenSkylines.Core.People.Attraction { Source = OpenSkylines.Core.People.AttractionSource.Landmark, Id = 1, Spec = new AttractionSpec { Points = 10 } };
            var deck = new OpenSkylines.Core.People.Attraction { Source = OpenSkylines.Core.People.AttractionSource.Landmark, Id = 2, Spec = new AttractionSpec { Points = 10, Owner = AttractionOwner.Private } };
            var tickets = new System.Collections.Generic.Dictionary<long, long> { [city.Key] = 500, [deck.Key] = 2000 };
            Assert.That(AssetAttraction.CityTicketCents(tickets, new[] { city, deck }), Is.EqualTo(500));
        }

        [Test]
        public void KnowsWhatLiesOnAFootprint()
        {
            // 20 m wide (across), 100 m deep (along its front), turned to face east.
            Assert.That(AssetAttraction.OnFootprint(0, 0, 20, 100, 90, 45, 5), Is.True);
            Assert.That(AssetAttraction.OnFootprint(0, 0, 20, 100, 90, 5, 45), Is.False);
            Assert.That(AssetAttraction.OnFootprint(0, 0, 20, 100, 0, 5, 45), Is.True);
        }

        [TestCase("[commerce]\nkinds = [\"casino\"]\nfloor_area_m2 = [100]\n")]
        [TestCase("[commerce]\nkinds = [\"shop\", \"bar\"]\nfloor_area_m2 = [100]\n")]
        [TestCase("[commerce]\nkinds = [\"shop\"]\nfloor_area_m2 = [1]\n")]
        [TestCase("[commerce]\nkinds = [\"shop\"]\nfloor_area_m2 = [100]\nowner = \"nobody\"\n")]
        public void RefusesBadCommerce(string section)
        {
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Tower + section));
        }

        [TestCase("[attraction]\nkind = \"zoo\"\npoints = 5\n")]
        [TestCase("[attraction]\npoints = 0\n")]
        [TestCase("[attraction]\npoints = \"lots\"\n")]
        [TestCase("[attraction]\nkind = \"museum\"\n")]
        [TestCase("[attraction]\npoints = 10\nticket = -1\n")]
        [TestCase("[attraction]\npoints = 10\nopen = 10\nclose = 10\n")]
        [TestCase("[attraction]\nnone = true\npoints = 10\n")]
        public void RefusesBadAttractions(string section)
        {
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Tower + section));
        }
    }
}
