using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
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
        public void RemovingADamAsksByItsOwner()
        {
            // Issue #827: a large dam of a ruleset that gives the state generation and water sources, and a weir.
            UtilityRules before = UtilityRules.Current;
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => UtilityOwner.State);
            MapSession.Open(new TerrainMap(MapDefinition.Create(1024f, 1024f, 8f), new FlatHeightSource(0f)), "Dams");
            try
            {
                Dam large = DamSession.Current.Add(Plan(300f, 22f, DamType.Embankment), 0);
                Dam weir = DamSession.Current.Add(Plan(700f, 19f, DamType.Weir), 0);
                Assert.That(large.Large, Is.True);
                Assert.That(weir.Large, Is.False);

                var onLarge = new RemoveDamCommand(new float2(500f, 300f), 30f, editor: false);
                var onWeir = new RemoveDamCommand(new float2(500f, 700f), 30f, editor: false);
                Assert.That(CommandPermissions.For(onLarge, default), Is.EqualTo(Permissions.StateGrid));
                Assert.That(CommandPermissions.For(onWeir, default), Is.EqualTo(Permissions.UtilitiesRemove));
                Assert.That(CommandPermissions.For(new RemoveDamCommand(new float2(500f, 300f), 30f, editor: true), default), Is.EqualTo(Permissions.UtilitiesRemove));

                // A wide search from far off finds the same dam the removal would take, so it asks the same.
                Assert.That(CommandPermissions.For(new RemoveDamCommand(new float2(500f, 360f), 100f, editor: false), default), Is.EqualTo(Permissions.StateGrid));
                Assert.That(new RemoveDamCommand(new float2(500f, 300f), float.PositiveInfinity, false).Validate(), Is.Not.Null);

                // A peer cannot say it is the scenario editor.
                var sent = (RemoveDamCommand)Commands.Net.CommandCodec.Decode(
                    Commands.Net.CommandCodec.Encode(new RemoveDamCommand(new float2(500f, 300f), 30f, editor: true)));
                Assert.That(sent.Editor, Is.False);
            }
            finally
            {
                DamSession.Reset();
                MapSession.Close();
                UtilityRules.Current = before;
            }
        }

        // A wall across a V-shaped valley at z, its crest at the level given (as DamTests' valley).
        static DamPlan Plan(float z, float crest, DamType type) =>
            DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { z, z }, CrestLevel = crest, Type = type, Year = int.MaxValue },
                101, 101, 0f, 0f, 10f, (i, j) => Math.Abs(i - 50) * 0.5f + j * 0.2f, new StandInGround());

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
