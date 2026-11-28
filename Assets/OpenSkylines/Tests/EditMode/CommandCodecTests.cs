using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The game's real commands on the wire (CommandCodec): every ISimCommand
    /// found by reflection is known, its fields supported, and sample values
    /// round-trip to identical bytes. CommandWireTests covers the format itself.
    /// </summary>
    public class CommandCodecTests
    {
        /// <summary>Every concrete ISimCommand class in the game's assemblies, found independently of the codec.</summary>
        static List<Type> GameCommands()
        {
            var list = new List<Type>();
            foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.IsDynamic || !CommandCodec.IsGameAssembly(a.GetName().Name))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = a.GetTypes();
                }
                catch (System.Reflection.ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                list.AddRange(types.Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && typeof(ISimCommand).IsAssignableFrom(t)));
            }

            return list.Distinct().OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();
        }

        [Test]
        public void EveryGameCommandIsKnownToTheCodec()
        {
            List<Type> commands = GameCommands();
            Assert.That(commands.Count, Is.GreaterThan(50), "the reflection search found the game's commands");
            IReadOnlyList<Type> known = CommandCodec.Schema.CommandTypes;
            foreach (Type t in commands)
            {
                Assert.That(known, Has.Member(t), t.FullName);
            }
        }

        /// <summary>
        /// Lists the fields the codec cannot send, in commands and in every
        /// type they reach (they must be empty when a command is encoded), and
        /// fails for any that is a command's input: a readonly field or a
        /// get-only auto-property, which a constructor fills.
        /// </summary>
        [Test]
        public void EveryInputFieldOfEveryCommandIsSupported()
        {
            var report = new StringBuilder();
            var inputs = new List<string>();
            var seen = new HashSet<WireShape>();
            var queue = new Queue<WireShape>();
            var commands = new HashSet<Type>(CommandCodec.Schema.CommandTypes);
            foreach (Type t in commands)
            {
                queue.Enqueue(CommandCodec.Schema.LayoutOf(t));
            }

            while (queue.Count > 0)
            {
                WireShape shape = queue.Dequeue();
                if (shape == null || !seen.Add(shape))
                {
                    continue;
                }

                queue.Enqueue(shape.Element);
                queue.Enqueue(shape.Key);
                foreach (Type t in shape.Allowed)
                {
                    queue.Enqueue(CommandCodec.Schema.LayoutOf(t));
                }

                foreach (WireField f in shape.Fields)
                {
                    if (f.Sent)
                    {
                        queue.Enqueue(f.Shape);
                        continue;
                    }

                    if (f.Shape == null || f.Shape.Kind != WireKind.Unsupported)
                    {
                        continue;
                    }

                    string line = $"{shape.Type.FullName}.{f.Name}: {f.SkipReason}";
                    report.AppendLine(line);
                    if (commands.Contains(shape.Type) && f.Field.IsInitOnly)
                    {
                        inputs.Add(line);
                    }
                }
            }

            TestContext.WriteLine($"{seen.Count} shapes reachable from {commands.Count} commands. Fields the codec does not send (must be empty when encoded):");
            TestContext.WriteLine(report.Length == 0 ? "(none)" : report.ToString());
            Assert.That(inputs, Is.Empty, "inputs the codec cannot send:\n" + string.Join("\n", inputs));
        }

        [Test]
        public void SampleValuesOfEveryCommandRoundTripToTheSameBytes()
        {
            var failures = new List<string>();
            int checkedCount = 0;
            // The wire alone: the game's layout and limits (finite numbers), not the commands' own bounds
            // (IValidatedCommand, issue #500), which arbitrary sample values need not keep; CommandTrustTests checks those.
            var wire = new WireCodec(CommandCodec.Schema, CommandCodec.Limits);
            foreach (Type t in CommandCodec.Schema.CommandTypes)
            {
                for (int seed = 0; seed < 2; seed++)
                {
                    try
                    {
                        object command = WireSamples.Make(CommandCodec.Schema, t, seed);
                        byte[] bytes = wire.Encode(command);
                        var back = (ISimCommand)wire.Decode(bytes);
                        Assert.That(back.GetType(), Is.EqualTo(t));
                        byte[] again = wire.Encode(back);
                        if (!again.SequenceEqual(bytes))
                        {
                            failures.Add($"{t.FullName} seed {seed}: re-encoded bytes differ");
                        }

                        checkedCount++;
                    }
                    catch (CommandCodecException e)
                    {
                        failures.Add($"{t.FullName} seed {seed}: {e.Message}");
                    }
                }
            }

            Assert.That(checkedCount, Is.EqualTo(2 * CommandCodec.Schema.CommandTypes.Count));
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        [Test]
        public void ARoadCommandTravelsWithItsCurveAndSection()
        {
            var curve = Bezier3.Line(new float3(10f, 2f, -4f), new float3(110f, 3f, 60f));
            var section = new CrossSection("road.test", "Test road", RoadClass.Local, 50f, new[]
            {
                new LaneSpec(LaneType.Driving, LaneDirection.Backward, 3.5f),
                new LaneSpec(LaneType.Driving, LaneDirection.Forward, 3.25f),
            });
            var shape = new RoadShape(default, 1.5f, 4f) { Walls = true };
            var command = new BuildRoadCommand(curve, TerraformContext.Game, section, RoadVerticalMode.ConstantSlopeGraded, DigMethod.CutAndCover, TunnelLayout.Auto, shape)
            {
                Issuer = 5, // not sent: ApplyCommandsSystem sets it from the frame for every issuer but the rules
            };
            byte[] bytes = CommandCodec.Encode(command);
            Assert.That(bytes[0], Is.EqualTo(CommandCodec.Format));

            var back = (BuildRoadCommand)CommandCodec.Decode(bytes);
            Assert.That(back.Curve.A, Is.EqualTo(curve.A));
            Assert.That(back.Curve.D, Is.EqualTo(curve.D));
            Assert.That(back.Section.Id, Is.EqualTo("road.test"));
            Assert.That(back.Section.Lanes.Count, Is.EqualTo(2));
            Assert.That(back.Section.Lanes[1].Width, Is.EqualTo(3.25f));
            Assert.That(back.Section.Lanes[1].Direction, Is.EqualTo(LaneDirection.Forward));
            Assert.That(back.Vertical, Is.EqualTo(RoadVerticalMode.ConstantSlopeGraded));
            Assert.That(back.Shape.EndElevation, Is.EqualTo(4f));
            Assert.That(back.Shape.Walls, Is.True, "retaining walls instead of slopes travel with the road (#571)");
            Assert.That(back.Dig, Is.EqualTo(DigMethod.CutAndCover));
            Assert.That(back.Context, Is.EqualTo(TerraformContext.Game));
            Assert.That(back.Reason, Is.Null);
            Assert.That(back.Issuer, Is.EqualTo(OpenSkylines.Core.Politics.GovernanceActors.LocalPlayer), "the issuer is the frame's, never the bytes' (issue #546)");
            Assert.That(CommandCodec.Encode(back), Is.EqualTo(bytes));
        }

        [Test]
        public void ADecodedCommandIsReadyToApply()
        {
            // HubCommands keeps what it placed in a readonly List<Entity>: not sent, but a fresh empty list after decoding.
            foreach (Type t in CommandCodec.Schema.CommandTypes)
            {
                foreach (WireField f in CommandCodec.Schema.LayoutOf(t).Fields)
                {
                    Type ft = f.Field.FieldType;
                    if (f.Sent || !ft.IsGenericType || ft.GetGenericTypeDefinition() != typeof(List<>))
                    {
                        continue;
                    }

                    object command = WireSamples.Make(CommandCodec.Schema, t, 0);
                    ISimCommand back = CommandCodec.Decode(CommandCodec.Encode((ISimCommand)command));
                    Assert.That(f.Field.GetValue(back), Is.Not.Null, $"{t.Name}.{f.Name}");
                }
            }
        }

        [Test]
        public void APresenceCommandKeepsItsRulesIssuer()
        {
            // Issued by the rules, so ApplyCommandsSystem leaves its Issuer alone: it must arrive as the rules'.
            var command = new PlayerDroppedCommand(2);
            var back = (PlayerDroppedCommand)CommandCodec.Decode(CommandCodec.Encode(command));
            Assert.That(back.Player, Is.EqualTo(2));
            Assert.That(back.Issuer, Is.EqualTo(OpenSkylines.Core.Politics.GovernanceActors.Rules));
            Assert.That(back.Changed, Is.False);
        }

        [Test]
        public void AnUnknownCommandNameIsRefused()
        {
            byte[] name = Encoding.UTF8.GetBytes("OpenSkylines.Commands.NoSuchCommand");
            var bytes = new List<byte> { CommandCodec.Format, (byte)name.Length };
            bytes.AddRange(name);
            Assert.That(() => CommandCodec.Decode(bytes.ToArray()), Throws.TypeOf<CommandCodecException>().With.Message.Contains("Unknown command type"));
        }

        [Test]
        public void TheEditorHasNoBuildProblem()
        {
            // The check runs in players only; the manifest a build would write agrees with the editor's own.
            Assert.That(CommandCodec.BuildProblem, Is.Null);
            Assert.That(WireSchema.CompareManifests(CommandCodec.GameManifest(), CommandCodec.GameManifest()), Is.Empty);
            Assert.That(CommandCodec.GameManifest(), Does.Contain("command " + CommandCodec.NameOf(typeof(BuildRoadCommand)) + " "));
        }

        [Test]
        public void TheFingerprintIsStable()
        {
            Assert.That(CommandCodec.Schema.Fingerprint(), Is.EqualTo(CommandCodec.Schema.Fingerprint()));
            Assert.That(CommandCodec.Schema.Fingerprint().Length, Is.EqualTo(16));
        }
    }
}
