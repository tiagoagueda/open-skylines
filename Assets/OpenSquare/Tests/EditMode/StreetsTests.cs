using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using OpenSquare.Core.Naming;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;

namespace OpenSquare.Tests
{
    /// <summary>
    /// Streets (issue #627): which segment continues which, how streets form
    /// from a network and take new segments, their names (deterministic, not
    /// repeated), their order, splitting and their save format. Pure: runs in
    /// .NET too.
    /// </summary>
    public class StreetsTests
    {
        static StreetNetwork.Piece Piece(long id, long start, long end, Vector2 a, Vector2 b, RoadClass roadClass = RoadClass.Local, string name = "", uint street = 0) =>
            new StreetNetwork.Piece
            {
                Id = id, Start = start, End = end, StartOut = b - a, EndOut = a - b, Class = roadClass, Name = name, Street = street,
                Length = Vector2.Distance(a, b),
            };

        static readonly Dictionary<long, Vector2> s_Nodes = new Dictionary<long, Vector2>();

        /// <summary>A straight segment between two nodes placed in <see cref="s_Nodes"/>.</summary>
        static StreetNetwork.Piece Seg(long id, long from, long to, RoadClass roadClass = RoadClass.Local, string name = "", uint street = 0) =>
            Piece(id, from, to, s_Nodes[from], s_Nodes[to], roadClass, name, street);

        static string Namer(uint street, StreetNetwork.Piece first, ICollection<string> inUse) => "Street " + street;

        [SetUp]
        public void Nodes()
        {
            s_Nodes.Clear();
            // A grid of nodes 100 m apart: node 10*x + y at (100x, 100y).
            for (int x = 0; x < 6; x++)
            {
                for (int y = 0; y < 6; y++) s_Nodes[10 * x + y] = new Vector2(100 * x, 100 * y);
            }

            s_Nodes[100] = new Vector2(250, 130);   // a fork's branch off node 20 at about 40 degrees from straight on
            s_Nodes[101] = new Vector2(200, 50);    // a slight bend from 10
        }

        [Test]
        public void AStraightRunIsOneStreetAndASideRoadAnother()
        {
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10));
            net.Add(Seg(2, 10, 20));
            net.Add(Seg(3, 20, 30));
            net.Add(Seg(4, 10, 11));   // a T at node 10
            net.Assign(Namer);
            uint main = net.Pieces[0].Street;
            Assert.That(net.Pieces.Take(3).Select(p => p.Street), Is.All.EqualTo(main));
            Assert.That(net.Pieces[3].Street, Is.Not.EqualTo(main), "the side road at a T is its own street");
            Assert.That(net.Pieces[0].Name, Is.EqualTo(net.Pieces[2].Name), "one name along the street");
            Assert.That(net.LengthOf(main), Is.EqualTo(300f).Within(0.01f));
        }

        [Test]
        public void AtAForkTheStraighterBranchGoesOn()
        {
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10));
            net.Add(Seg(2, 10, 101));   // bends 27 degrees
            net.Add(Seg(3, 10, 11));    // turns 90 degrees
            net.Add(Seg(4, 10, 1));     // turns back sharply
            net.Assign(Namer);
            Assert.That(net.Pieces[1].Street, Is.EqualTo(net.Pieces[0].Street));
            Assert.That(net.Pieces[2].Street, Is.Not.EqualTo(net.Pieces[0].Street));
            Assert.That(net.Pieces[3].Street, Is.Not.EqualTo(net.Pieces[0].Street));
        }

        [Test]
        public void AClassChangeAtAJunctionStartsANewStreetButNotAtABend()
        {
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10, RoadClass.Local));
            net.Add(Seg(2, 10, 20, RoadClass.Arterial));
            net.Add(Seg(3, 10, 11, RoadClass.Local));   // a third arm: node 10 is a junction
            net.Assign(Namer);
            Assert.That(net.Pieces[1].Street, Is.Not.EqualTo(net.Pieces[0].Street), "an avenue going on from a street at a junction is another street");

            net = new StreetNetwork();
            net.Add(Seg(1, 0, 10, RoadClass.Local));
            net.Add(Seg(2, 10, 21, RoadClass.Collector));   // only two meet: a bend, whatever the class
            net.Assign(Namer);
            Assert.That(net.Pieces[1].Street, Is.EqualTo(net.Pieces[0].Street));
        }

        [Test]
        public void ARingIsNeverTheStreetOfTheRoadsThatMeetIt()
        {
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10));
            StreetNetwork.Piece ring = Seg(2, 10, 20);
            ring.Ring = true;
            net.Add(ring);
            net.Assign(Namer);
            Assert.That(net.Pieces[1].Street, Is.Not.EqualTo(net.Pieces[0].Street));
            Assert.That(StreetNameCatalog.KindOf(RoadClass.Arterial, ring: true), Is.EqualTo(StreetNameCatalog.Square));
            Assert.That(StreetNameCatalog.KindOf(RoadClass.Arterial, ring: false), Is.EqualTo(StreetNameCatalog.Arterial));
        }

        [Test]
        public void AnExtensionJoinsTheStreetAndASegmentAloneStartsANewOne()
        {
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10, name: "Rua Direita", street: 5));
            net.Add(Seg(2, 10, 20, name: "Rua Direita", street: 5));
            net.Add(Seg(3, 20, 31));    // drawn on from the end, bending
            net.Add(Seg(4, 44, 55));    // drawn alone
            List<int> changed = net.Assign(Namer);
            Assert.That(changed, Is.EquivalentTo(new[] { 2, 3 }));
            Assert.That(net.Pieces[2].Street, Is.EqualTo(5u));
            Assert.That(net.Pieces[2].Name, Is.EqualTo("Rua Direita"), "it takes the street's name");
            Assert.That(net.Pieces[3].Street, Is.EqualTo(6u), "the next id after the highest");
            Assert.That(net.Pieces[3].Name, Is.EqualTo("Street 6"));
        }

        [Test]
        public void ASplitKeepsTheStreetAndACrossingRoadIsItsOwn()
        {
            // A street of one segment, split at node 11 (both pieces keep its street, as the road editor does),
            // and a new road crossing there.
            var net = new StreetNetwork();
            net.Add(Seg(1, 1, 11, name: "High Street", street: 3));
            net.Add(Seg(2, 11, 21, name: "High Street", street: 3));
            net.Add(Seg(7, 10, 11));
            net.Add(Seg(8, 11, 12));
            net.Assign(Namer);
            Assert.That(net.Pieces[0].Street, Is.EqualTo(3u));
            Assert.That(net.Pieces[1].Street, Is.EqualTo(3u));
            Assert.That(net.Pieces[2].Street, Is.EqualTo(net.Pieces[3].Street), "the crossing road runs on through the junction");
            Assert.That(net.Pieces[2].Street, Is.Not.EqualTo(3u));
        }

        [Test]
        public void ANewSegmentDoesNotJoinAStreetThatGoesOnElsewhere()
        {
            // The street runs 0-10-20 straight; a new segment from 10 almost straight on from 0-10, as straight as 10-20 is not.
            s_Nodes[102] = new Vector2(200, 2);
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10, name: "A", street: 1));
            net.Add(Seg(2, 10, 101, name: "A", street: 1));
            net.Add(Seg(3, 10, 102));
            net.Assign(Namer);
            Assert.That(net.Pieces[2].Street, Is.Not.EqualTo(1u), "a street does not branch");
        }

        [Test]
        public void OlderSavesGroupTouchingSegmentsThatShareAName()
        {
            // A save from before streets: names by segment, no streets.
            var net = new StreetNetwork();
            net.Add(Seg(1, 0, 10, name: "Avenida Central"));
            net.Add(Seg(2, 10, 20, name: "Avenida Central"));
            net.Add(Seg(3, 20, 30, name: "Rua Nova"));          // straight on, but another name
            net.Add(Seg(4, 10, 11, name: "Avenida Central"));   // the same name turning off at a junction: the name decides
            net.Add(Seg(5, 30, 40));                            // unnamed, drawn on from Rua Nova's end
            net.Add(Seg(6, 44, 45));                            // unnamed, alone
            net.Assign(Namer);
            uint avenue = net.Pieces[0].Street;
            Assert.That(net.Pieces[1].Street, Is.EqualTo(avenue));
            Assert.That(net.Pieces[2].Street, Is.Not.EqualTo(avenue));
            Assert.That(net.Pieces[3].Street, Is.EqualTo(avenue), "touching, of the same name: the same street");
            Assert.That(net.Pieces[2].Name, Is.EqualTo("Rua Nova"));
            Assert.That(net.Pieces[4].Street, Is.EqualTo(net.Pieces[2].Street));
            Assert.That(net.Pieces[4].Name, Is.EqualTo("Rua Nova"));
            Assert.That(net.Pieces[5].Name, Does.StartWith("Street "), "every street named");
            Assert.That(net.Pieces[0].Name, Is.EqualTo("Avenida Central"), "an imported name stays");
        }

        [Test]
        public void AStreetIsOrderedFromAnEndAndSplitsAtANode()
        {
            var net = new StreetNetwork();
            net.Add(Seg(3, 20, 30, street: 1));
            net.Add(Seg(1, 10, 0, street: 1));   // drawn the other way
            net.Add(Seg(2, 10, 20, street: 1));
            List<(int piece, bool forward)> order = net.Ordered(1);
            Assert.That(order.Select(o => net.Pieces[o.piece].Id), Is.EqualTo(new long[] { 1, 2, 3 }).Or.EqualTo(new long[] { 3, 2, 1 }));
            Assert.That(order.Count, Is.EqualTo(3));
            if (net.Pieces[order[0].piece].Id == 1) Assert.That(order[0].forward, Is.False, "1 runs 10 to 0, so from 0 it runs backwards");

            List<int> side = net.SideOf(0, 20);   // segment 3's side of node 20
            Assert.That(side.Select(i => net.Pieces[i].Id), Is.EquivalentTo(new long[] { 3 }));
            side = net.SideOf(2, 20);              // segment 2's side of node 20
            Assert.That(side.Select(i => net.Pieces[i].Id), Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(net.Touch(1, 1), Is.True);
        }

        [Test]
        public void HousesAreNumberedAlongTheStreetOddOnTheLeft()
        {
            Assert.That(StreetNetwork.HouseNumber(0f, left: true), Is.EqualTo(1));
            Assert.That(StreetNetwork.HouseNumber(5f, left: false), Is.EqualTo(2));
            Assert.That(StreetNetwork.HouseNumber(45f, left: true), Is.EqualTo(5));
            Assert.That(StreetNetwork.HouseNumber(-3f, left: false), Is.EqualTo(2));

            var net = new StreetNetwork();
            net.Add(Seg(3, 20, 30, street: 1));
            net.Add(Seg(1, 10, 0, street: 1));
            net.Add(Seg(2, 10, 20, street: 1));
            Dictionary<int, (float from, bool forward)> along = net.Along(1);
            Assert.That(along.Values.Select(a => a.from).OrderBy(f => f), Is.EqualTo(new[] { 0f, 100f, 200f }));
            Assert.That(along[2].from, Is.EqualTo(100f), "the middle segment begins 100 m along");
        }

        [Test]
        public void StreetsAreSavedAndReadBack()
        {
            var streets = new Dictionary<uint, string> { [4] = "Rua Augusta", [2] = "Ring\u0001 Road", [0] = "none" };
            var segments = new Dictionary<long, uint> { [42] = 4, [7] = 2, [9] = 0, [3] = 2, [5] = 9 };
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) StreetNetwork.Write(w, streets, segments);
            stream.Position = 0;
            Dictionary<uint, string> backStreets;
            List<KeyValuePair<long, uint>> backSegments;
            using (var r = new BinaryReader(stream)) StreetNetwork.Read(r, out backStreets, out backSegments);
            Assert.That(backStreets.Keys, Is.EquivalentTo(new uint[] { 2, 4 }), "street 0 is no street");
            Assert.That(backStreets[2], Is.EqualTo("Ring Road"), "names cleaned");
            Assert.That(backSegments.Select(s => s.Key), Is.EqualTo(new long[] { 3, 7, 42 }), "in key order; none of street 0 or of a street not listed");

            stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) w.Write(int.MaxValue);
            stream.Position = 0;
            using (var r = new BinaryReader(stream)) Assert.Throws<InvalidDataException>(() => StreetNetwork.Read(r, out _, out _));
        }

        // ---------- Generated names ----------

        static StreetNameCatalog Neutral()
        {
            string path = Path.Combine(CityNamesTestsPackages(), "core.rules", "street-names", "neutral.toml");
            var errors = new List<string>();
            StreetNameStyle style = StreetNameStyle.Parse("neutral", File.ReadAllText(path), errors);
            Assert.That(errors, Is.Empty);
            var catalog = new StreetNameCatalog();
            catalog.Add(style);
            return catalog;
        }

        static string CityNamesTestsPackages()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string packages = Path.Combine(d, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(packages)) return packages;
                }
            }

            Assert.Fail("the repository's packages were not found");
            return null;
        }

        [Test]
        public void TheNeutralStyleNamesEveryKind()
        {
            StreetNameCatalog catalog = Neutral();
            StreetNameStyle style = catalog.StyleFor("JP");
            Assert.That(style, Is.Not.Null, "every country falls back on the neutral style");
            foreach (string kind in new[] { StreetNameCatalog.Local, StreetNameCatalog.Collector, StreetNameCatalog.Arterial, StreetNameCatalog.Rural,
                         StreetNameCatalog.Motorway, StreetNameCatalog.Trunk, StreetNameCatalog.Footway, StreetNameCatalog.Square })
            {
                string name = catalog.Generate("JP", kind, 7u, 1u, null);
                Assert.That(name, Is.Not.Empty, kind);
                Assert.That(StreetNames.Clean(name), Is.EqualTo(name), kind);
            }

            Assert.That(catalog.Generate("JP", StreetNameCatalog.Square, 7u, 1u, null), Does.EndWith("Square").Or.EndWith("Circle").Or.EndWith("Circus"));
            Assert.That(catalog.Generate("JP", "no-such-kind", 7u, 1u, null), Is.Not.Empty, "an unknown kind takes local's patterns");
        }

        [TestCase("core.rules-portugal", "portugal.toml", "PT", "Rua ", "Avenida ", "Largo |Praça |Rotunda ")]
        [TestCase("core.rules-france", "france.toml", "FR", "Rue |Impasse ", "Avenue |Boulevard ", "Place |Rond-point ")]
        public void ACountryStyleNamesEveryKindInItsWords(string package, string file, string country, string local, string arterial, string square)
        {
            string path = Path.Combine(CityNamesTestsPackages(), package, "street-names", file);
            var errors = new List<string>();
            StreetNameStyle style = StreetNameStyle.Parse(file, File.ReadAllText(path), errors);
            Assert.That(errors, Is.Empty);
            Assert.That(style.Country, Is.EqualTo(country));
            StreetNameCatalog catalog = Neutral();
            catalog.Add(style);
            foreach (string kind in new[] { StreetNameCatalog.Local, StreetNameCatalog.Collector, StreetNameCatalog.Arterial, StreetNameCatalog.Rural,
                         StreetNameCatalog.Motorway, StreetNameCatalog.Trunk, StreetNameCatalog.Footway, StreetNameCatalog.Square })
            {
                Assert.That(style.Kinds, Does.Contain(kind), "the style has its own words for every kind");
                for (uint id = 1; id <= 20; id++)
                {
                    string name = catalog.Generate(country, kind, 5u, id, null);
                    Assert.That(StreetNames.Clean(name), Is.EqualTo(name).And.Not.Empty, kind);
                    if (kind == StreetNameCatalog.Local) Assert.That(name, Does.Match("^(" + local + ")"), name);
                    if (kind == StreetNameCatalog.Arterial) Assert.That(name, Does.Match("^(" + arterial + ")"), name);
                    if (kind == StreetNameCatalog.Square) Assert.That(name, Does.Match("^(" + square + ")"), name);
                }
            }

            var inUse = new HashSet<string>();
            for (uint id = 1; id <= 200; id++) Assert.That(inUse.Add(catalog.Generate(country, StreetNameCatalog.Local, 5u, id, inUse)), Is.True);
            Assert.That(catalog.Generate("JP", StreetNameCatalog.Local, 5u, 1u, null), Does.Not.StartWith(local.Split('|')[0]), "other countries keep the neutral style");
        }

        [Test]
        public void NamesAreDeterministicAndNotRepeatedInACity()
        {
            StreetNameCatalog catalog = Neutral();
            var inUse = new HashSet<string>();
            var first = new List<string>();
            for (uint id = 1; id <= 300; id++)
            {
                string name = catalog.Generate(string.Empty, StreetNameCatalog.Local, 1234u, id, inUse);
                Assert.That(inUse.Add(name), Is.True, $"street {id} got {name}, already in use");
                first.Add(name);
            }

            inUse.Clear();
            for (uint id = 1; id <= 300; id++)
            {
                string name = catalog.Generate(string.Empty, StreetNameCatalog.Local, 1234u, id, inUse);
                inUse.Add(name);
                Assert.That(name, Is.EqualTo(first[(int)id - 1]), "the same seed, id and names in use give the same name");
            }

            var other = new List<string>();
            for (uint id = 1; id <= 20; id++) other.Add(catalog.Generate(string.Empty, StreetNameCatalog.Local, 99u, id, null));
            Assert.That(other, Is.Not.EqualTo(first.Take(20)), "another seed walks another order");
        }

        [Test]
        public void ABrokenStyleIsRefused()
        {
            var errors = new List<string>();
            Assert.That(StreetNameStyle.Parse("x", "country = \"XX\"\n[patterns]\ncollector = [\"{a} Road\"]\n[parts]\na = [\"B\"]\n", errors), Is.Null);
            Assert.That(errors.Single(), Does.Contain("local"));
            errors.Clear();
            Assert.That(StreetNameStyle.Parse("x", "[patterns]\nlocal = [\"{missing} Street\"]\n", errors), Is.Null);
            Assert.That(errors.Single(), Does.Contain("missing"));
        }
    }
}
