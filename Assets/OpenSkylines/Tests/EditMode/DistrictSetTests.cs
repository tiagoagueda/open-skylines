using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Districts;

namespace OpenSkylines.Tests
{
    /// <summary>The districts' names and colours, and statistics by district (Unity-free; also run in .NET).</summary>
    public class DistrictSetTests
    {
        [Test]
        public void NumbersAreTheLowestFreeAndReused()
        {
            var set = new DistrictSet();
            Assert.That(set.Create("Baixa", null, out byte a), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Create("Alfama", null, out byte b), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Create("Belém", 0x123456, out byte c), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(new[] { a, b, c }, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(set.Find(a).Colour, Is.EqualTo(DistrictSet.DefaultColour(1)));
            Assert.That(set.Find(c).Colour, Is.EqualTo(0x123456u));

            Assert.That(set.Remove(b), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Create("Graça", null, out byte d), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(d, Is.EqualTo(2), "a freed number is handed out again");
            Assert.That(set.All.Select(x => x.Id), Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        [Test]
        public void NamesAreCleanedAndMustDiffer()
        {
            var set = new DistrictSet();
            Assert.That(DistrictSet.CleanName("  Campo \t de   Ourique \n"), Is.EqualTo("Campo de Ourique"));
            Assert.That(DistrictSet.CleanName(new string('x', 100)).Length, Is.EqualTo(DistrictSet.MaxNameLength));
            Assert.That(set.Create("   ", null, out _), Is.EqualTo(DistrictEdit.EmptyName));
            Assert.That(set.Create("Lapa", null, out byte lapa), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Create(" LAPA ", null, out _), Is.EqualTo(DistrictEdit.NameTaken));
            Assert.That(set.Create("Estrela", null, out byte estrela), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Rename(estrela, "lapa"), Is.EqualTo(DistrictEdit.NameTaken));
            Assert.That(set.Rename(lapa, "Lapa"), Is.EqualTo(DistrictEdit.Ok), "a district may keep its own name");
            Assert.That(set.Rename(lapa, "Madragoa "), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.Find(lapa).Name, Is.EqualTo("Madragoa"));
            Assert.That(set.Rename(99, "Nowhere"), Is.EqualTo(DistrictEdit.Unknown));
            Assert.That(set.SetColour(99, 0xFFFFFF), Is.EqualTo(DistrictEdit.Unknown));
            Assert.That(set.Remove(99), Is.EqualTo(DistrictEdit.Unknown));
        }

        [Test]
        public void AMapHoldsAtMost254Districts()
        {
            var set = new DistrictSet();
            for (int i = 0; i < DistrictSet.MaxDistricts; i++)
            {
                Assert.That(set.Create("D" + i, null, out _), Is.EqualTo(DistrictEdit.Ok));
            }

            Assert.That(set.Create("One too many", null, out byte id), Is.EqualTo(DistrictEdit.Full));
            Assert.That(id, Is.EqualTo(DistrictSet.None));
            Assert.That(set.NextId(), Is.EqualTo(DistrictSet.None));
        }

        [Test]
        public void ChangesMoveTheRevision()
        {
            var set = new DistrictSet();
            uint r0 = set.Revision;
            set.Create("Baixa", null, out byte id);
            uint r1 = set.Revision;
            set.SetColour(id, 0x00FF00);
            uint r2 = set.Revision;
            set.Rename(id, "Chiado");
            Assert.That(new[] { r0, r1, r2, set.Revision }, Is.Ordered.Ascending.And.Unique);
        }

        [Test]
        public void SavesAndReadsBack()
        {
            var set = new DistrictSet();
            set.Create("Baixa", null, out _);
            set.Create("Alfama", 0xABCDEF, out byte alfama);
            set.Create("Belém", null, out _);
            set.Remove(alfama);

            var stream = new MemoryStream();
            set.Write(new BinaryWriter(stream));
            byte[] bytes = stream.ToArray();

            var read = new DistrictSet();
            read.Create("Stale", null, out _);
            read.Read(new BinaryReader(new MemoryStream(bytes)));
            Assert.That(read.All.Select(d => (d.Id, d.Name, d.Colour)),
                Is.EqualTo(set.All.Select(d => (d.Id, d.Name, d.Colour))));
            Assert.That(read.NextId(), Is.EqualTo(2));

            var again = new MemoryStream();
            read.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(bytes), "the same districts always save to the same bytes");
        }

        [Test]
        public void BadSavesAreRefused()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(2);
            w.Write((byte)1); w.Write("A"); w.Write(0u);
            w.Write((byte)1); w.Write("B"); w.Write(0u);
            var set = new DistrictSet();
            set.Create("Kept", null, out _);
            Assert.Throws<InvalidDataException>(() => set.Read(new BinaryReader(new MemoryStream(stream.ToArray()))));
            Assert.That(set.Find(1).Name, Is.EqualTo("Kept"), "a refused save leaves the districts as they were");
        }

        [Test]
        public void TalliesAddUpByDistrict()
        {
            var tally = new DistrictTally();
            tally.AddHousehold(1, 3);
            tally.AddHousehold(1, 2);
            tally.AddHousehold(2, 4);
            tally.AddHousehold(DistrictSet.None, 1);
            tally.AddBuilding(1, 10, 0, false);
            tally.AddBuilding(2, 0, 25, true);
            tally.AddBuilding(DistrictSet.None, 2, 3, false);
            tally.AddCells(1, 40);

            Assert.That(tally[1].Households, Is.EqualTo(2));
            Assert.That(tally[1].Residents, Is.EqualTo(5));
            Assert.That(tally[1].Homes, Is.EqualTo(10));
            Assert.That(tally[1].Cells, Is.EqualTo(40));
            Assert.That(tally[2].Jobs, Is.EqualTo(25));
            Assert.That(tally[2].BuildingSites, Is.EqualTo(1));
            Assert.That(tally[3].Buildings, Is.EqualTo(0));

            DistrictFigures total = tally.Total;
            Assert.That(total.Residents, Is.EqualTo(10));
            Assert.That(total.Households, Is.EqualTo(4));
            Assert.That(total.Buildings, Is.EqualTo(3));
            Assert.That(total.Jobs, Is.EqualTo(28));
            Assert.That(tally.ResidentShare(1), Is.EqualTo(0.5).Within(1e-9));
            Assert.That(new DistrictTally().ResidentShare(1), Is.EqualTo(0.0));
        }
    }
}
