using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The dam command's spillway choices (issue #584): validated, kept in a proposal's payload, and older payloads read with the defaults.</summary>
    public class DamCommandsTests
    {
        static readonly float2[] Wall = { new float2(0f, 0f), new float2(100f, 0f) };

        static byte[] Payload(BuildDamCommand c)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) c.WritePayload(w);
            return ms.ToArray();
        }

        static BuildDamCommand Read(byte[] bytes)
        {
            Func<BinaryReader, object> reader = ProposalPayloads.Reader("utilities.dam");
            Assert.That(reader, Is.Not.Null);
            using var r = new BinaryReader(new MemoryStream(bytes));
            return (BuildDamCommand)reader(r);
        }

        [Test]
        public void TheSpillwayChoicesAreCheckedAndKept()
        {
            var plain = new BuildDamCommand(Wall, 20f, DamType.Gravity, false);
            Assert.That(plain.ReturnYears, Is.Zero, "the type's default, as before");
            Assert.That(plain.Gated, Is.False);
            Assert.That(plain.Validate(), Is.Null);
            Assert.That(new BuildDamCommand(Wall, 20f, null, false, false, 777).Validate(), Is.Not.Null, "not a rarity offered");
            Assert.That(new BuildDamCommand(Wall, 20f, null, false, false, 1000, true, (DamGateMode)9).Validate(), Is.Not.Null, "an unknown gate mode");

            var chosen = new BuildDamCommand(Wall, 20f, DamType.Arch, false, false, 10000, true, DamGateMode.AheadOfFlood);
            Assert.That(chosen.Validate(), Is.Null);
            BuildDamCommand back = Read(Payload(chosen));
            Assert.That(back.ReturnYears, Is.EqualTo(10000));
            Assert.That(back.Gated, Is.True);
            Assert.That(back.GateMode, Is.EqualTo(DamGateMode.AheadOfFlood));
            Assert.That(back.Approved, Is.True);
            Assert.That(chosen.AsApproved().ReturnYears, Is.EqualTo(10000), "the approved copy keeps the choice");

            // A payload saved before the choice (without its last six bytes): the defaults.
            byte[] full = Payload(chosen);
            byte[] old = new byte[full.Length - 6];
            Array.Copy(full, old, old.Length);
            BuildDamCommand before = Read(old);
            Assert.That(before.ReturnYears, Is.Zero);
            Assert.That(before.Gated, Is.False);
            Assert.That(before.Crest, Is.EqualTo(20f));

            // A damaged one is refused, not built.
            byte[] bad = (byte[])full.Clone();
            bad[full.Length - 6] = 0x09;   // 10 000 years becomes 9 993: not a rarity offered
            Exception refused = Assert.Catch(() => Read(bad));
            Assert.That(refused.InnerException ?? refused, Is.InstanceOf<InvalidDataException>(), "the reader is called by reflection");
        }
    }
}
