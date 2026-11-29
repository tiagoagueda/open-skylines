using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>The city's viewpoints (issue #790).</summary>
    public class ViewpointsTests
    {
        static Viewpoint At(float x, float z, string name = "") => new Viewpoint { Name = name, X = x, Z = z, Yaw = 30f, Distance = 400f, Tilt = 5f };

        static byte[] Bytes(Viewpoints v)
        {
            var stream = new MemoryStream();
            v.Write(new BinaryWriter(stream));
            return stream.ToArray();
        }

        static Viewpoints Read(byte[] bytes)
        {
            var v = new Viewpoints();
            v.Read(new BinaryReader(new MemoryStream(bytes)));
            return v;
        }

        [Test]
        public void NumbersAreNeverUsedAgainAndNamesAreCleaned()
        {
            var views = new Viewpoints();
            int first = views.Add(At(0, 0, "  Miradouro\n da   Serra "));
            int second = views.Add(At(10, 0));
            Assert.That(views.All[0].Name, Is.EqualTo("Miradouro da Serra"));
            Assert.That(views.Remove(second), Is.True);
            Assert.That(views.Remove(second), Is.False);
            Assert.That(views.Add(At(20, 0)), Is.GreaterThan(second));
            Assert.That(views.TryGet(first, out Viewpoint v), Is.True);
            Assert.That(v.Distance, Is.EqualTo(400f));
        }

        [Test]
        public void ACityKeepsOnlySoMany()
        {
            var views = new Viewpoints();
            for (int i = 0; i < Viewpoints.MaxCount; i++) Assert.That(views.Add(At(i, 0)), Is.GreaterThan(0));
            Assert.That(views.IsFull, Is.True);
            Assert.That(views.Add(At(0, 1)), Is.EqualTo(0));
            Assert.That(views.All.Count, Is.EqualTo(Viewpoints.MaxCount));
        }

        [Test]
        public void SavedAndReadBackTheSame()
        {
            var views = new Viewpoints();
            views.Add(At(1.5f, -2f, "Old fort"));
            views.Add(At(3, 4));
            views.Remove(2);
            Viewpoints read = Read(Bytes(views));
            Assert.That(read.All.Select(v => v.Name), Is.EqualTo(new[] { "Old fort" }));
            Assert.That(read.All[0].X, Is.EqualTo(1.5f));
            Assert.That(read.Add(At(0, 0)), Is.EqualTo(3), "the next number is saved too");
            Assert.That(Bytes(Read(Bytes(views))), Is.EqualTo(Bytes(views)));
        }

        [Test]
        public void ADamagedSaveIsRefused()
        {
            var views = new Viewpoints();
            views.Add(At(float.NaN, 0));
            Assert.Throws<InvalidDataException>(() => Read(Bytes(views)));
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1);
            w.Write(int.MaxValue);
            Assert.Throws<InvalidDataException>(() => Read(stream.ToArray()));
        }

        [Test]
        public void ACarReachesFartherThanAWalk()
        {
            var among = new List<Viewpoint> { At(Viewpoints.WalkReachMetres, 0), At(Viewpoints.WalkReachMetres + 1, 0), At(0, Viewpoints.CarReachMetres + 1) };
            var into = new List<int>();
            Viewpoints.WithinReach(among, 0, 0, false, into);
            Assert.That(into, Is.EqualTo(new[] { 0 }));
            Viewpoints.WithinReach(among, 0, 0, true, into);
            Assert.That(into, Is.EqualTo(new[] { 0, 1 }));
        }
    }
}
