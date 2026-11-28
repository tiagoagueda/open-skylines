using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Osm;

namespace OpenSkylines.Tests
{
    /// <summary>Street names (issue #566): the rules a name keeps to, their save format, and the names the OSM import gives.</summary>
    public class StreetNamesTests
    {
        [Test]
        public void ANameIsCleanedOfControlCharactersAndCutToItsLimits()
        {
            Assert.That(StreetNames.Clean("  Rua   Augusta \n"), Is.EqualTo("Rua Augusta"));
            Assert.That(StreetNames.Clean("Avenida\u0000 da\u0007 Liberdade"), Is.EqualTo("Avenida da Liberdade"));
            Assert.That(StreetNames.Clean("Rua‮ evil"), Is.EqualTo("Rua evil"), "no direction overrides");
            Assert.That(StreetNames.Clean(null), Is.Empty);
            Assert.That(StreetNames.Clean(" \t "), Is.Empty);
            Assert.That(StreetNames.Clean(new string('a', 500)).Length, Is.EqualTo(StreetNames.MaxChars));

            // UTF-8 bytes are the component's limit: 60 three-byte characters would not fit, and a pair is never split.
            string cjk = StreetNames.Clean(new string('街', 100));
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(cjk), Is.LessThanOrEqualTo(StreetNames.MaxBytes));
            string emoji = StreetNames.Clean(string.Concat(Enumerable.Repeat("\U0001F6E3", 50)));
            Assert.That(emoji.Length % 2, Is.EqualTo(0), "whole surrogate pairs only");
            Assert.That(StreetNames.Clean("Rua \uD800 Nova"), Is.EqualTo("Rua"), "a lone half ends the name");
            Assert.That(StreetNames.Clean(StreetNames.Clean("Largo do Carmo")), Is.EqualTo("Largo do Carmo"), "cleaning twice changes nothing");
        }

        [Test]
        public void NamesAreSavedByRoadInIdOrderAndReadBack()
        {
            var names = new Dictionary<long, string> { [42] = "Rua Augusta", [7] = "Avenida da Liberdade", [9] = "  ", [3] = "Rua\u0001 Nova" };
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) StreetNames.Write(w, names);
            stream.Position = 0;
            List<KeyValuePair<long, string>> back;
            using (var r = new BinaryReader(stream)) back = StreetNames.Read(r);
            Assert.That(back.Select(n => n.Key), Is.EqualTo(new long[] { 3, 7, 42 }), "in id order, the empty name left out");
            Assert.That(back[0].Value, Is.EqualTo("Rua Nova"));
            Assert.That(back[2].Value, Is.EqualTo("Rua Augusta"));
        }

        [Test]
        public void AHostileSaveIsRefusedOrCleaned()
        {
            // A count the bytes cannot hold.
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) w.Write(int.MaxValue);
            stream.Position = 0;
            using (var r = new BinaryReader(stream)) Assert.Throws<InvalidDataException>(() => StreetNames.Read(r));

            // A name far too long, with control characters: kept, cleaned and cut.
            stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(1);
                w.Write(5L);
                w.Write("\u0007" + new string('x', 10_000));
            }

            stream.Position = 0;
            using (var r = new BinaryReader(stream))
            {
                List<KeyValuePair<long, string>> back = StreetNames.Read(r);
                Assert.That(back.Single().Value, Is.EqualTo(new string('x', StreetNames.MaxChars)));
            }
        }

        static OsmStreetProfile Street(params string[] tags)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i < tags.Length; i += 2) d[tags[i]] = tags[i + 1];
            return OsmStreetTags.Read(d);
        }

        [Test]
        public void TheImportCarriesEachStreetsName()
        {
            var positions = new Dictionary<long, Vector2>
            {
                [1] = new Vector2(-300, -8), [2] = new Vector2(300, -8), [3] = new Vector2(300, 8), [4] = new Vector2(-300, 8),
                [5] = new Vector2(0, -300), [6] = new Vector2(0, -8),
            };
            OsmStreetNetwork n = OsmStreetNetwork.FromWays(new[]
            {
                (100L, Street("highway", "primary", "oneway", "yes", "name", "Avenida da Liberdade"), new long[] { 1, 6, 2 }),
                (200L, Street("highway", "primary", "oneway", "yes", "name", "Avenida da Liberdade"), new long[] { 3, 4 }),
                (300L, Street("highway", "residential", "name", "Rua do Salitre"), new long[] { 5, 6 }),
                (400L, Street("highway", "residential"), new long[] { 5, 1 }),
            }, positions, new Vector2(-1000, -1000), new Vector2(1000, 1000));
            Assert.That(n.MergedCarriageways, Is.EqualTo(1));
            Assert.That(n.Pieces.Where(p => p.WayId == 100).All(p => p.Profile.Name == "Avenida da Liberdade"), Is.True, "the divided street keeps the kept way's name");
            Assert.That(n.Pieces.Where(p => p.WayId == 300).All(p => p.Profile.Name == "Rua do Salitre"), Is.True);
            Assert.That(n.Pieces.Where(p => p.WayId == 400).All(p => string.IsNullOrEmpty(p.Profile.Name)), Is.True, "no name, none given");
            Assert.That(StreetNames.Clean(n.Pieces.First(p => p.WayId == 300).Profile.Name), Is.EqualTo("Rua do Salitre"), "as the importer names the segments");
        }
    }
}
