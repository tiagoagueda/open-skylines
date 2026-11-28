using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What a peer cannot put in a command (issues #499, #500): flags only the
    /// rules may set never travel, and a command's own numbers must be finite.
    /// Stand-in command types, Unity-free so the .NET suite runs it;
    /// CommandTrustTests checks the game's real commands in Unity.
    /// </summary>
    public class CommandWireTrustTests
    {
        public interface ITrustTestCommand
        {
        }

        public enum Context : byte
        {
            Editor = 0,
            Game = 1,
        }

        public struct Vec
        {
            public float X;
            public float Z;
        }

        public struct Tagged
        {
            public float Value;
            public int Tag;
        }

        public sealed class Holder
        {
            public float Height;
        }

        /// <summary>A command whose constructor gives the privileged values a peer must not get.</summary>
        public sealed class FlaggedCommand : ITrustTestCommand
        {
            public readonly int Amount;
            [RulesOnly] public readonly bool Approved;
            [RulesOnly] public readonly bool Editor;
            [RulesOnly(Context.Game)] public readonly Context Where;
            [RulesOnly] public readonly long CapacityOverride;
            [RulesOnly] public bool Scripted { get; set; }

            public FlaggedCommand(int amount = 1, bool approved = true, bool editor = true, Context where = Context.Editor, long capacityOverride = 99)
            {
                Amount = amount;
                Approved = approved;
                Editor = editor;
                Where = where;
                CapacityOverride = capacityOverride;
                Scripted = true;
            }
        }

        public sealed class NumbersCommand : ITrustTestCommand
        {
            public float X;
            public double Y;
            public Vec At;
            public Vec[] Path;
            public List<float> Heights;
            public float? Maybe;
            [AllowNonFinite] public float Sentinel;
            public Holder Inner;
            public Tagged Mixed;
        }

        static WireSchema NewSchema() => new WireSchema(typeof(ITrustTestCommand));

        static WireCodec Strict(WireSchema schema = null) => new WireCodec(schema ?? NewSchema(), new WireLimits { FiniteNumbersOnly = true });

        static NumbersCommand Finite() => new NumbersCommand
        {
            X = 1f,
            Y = 2.0,
            At = new Vec { X = 3f, Z = 4f },
            Path = new[] { new Vec { X = 5f, Z = 6f } },
            Heights = new List<float> { 7f },
            Maybe = 8f,
            Sentinel = 9f,
            Inner = new Holder { Height = 10f },
            Mixed = new Tagged { Value = 11f, Tag = 12 },
        };

        // ---- issue #499: the rules' flags ----

        [Test]
        public void RulesOnlyFieldsAreNotSent()
        {
            WireShape shape = NewSchema().ShapeOf(typeof(FlaggedCommand));
            var flags = shape.Fields.Where(f => f.Name != nameof(FlaggedCommand.Amount)).ToList();
            Assert.That(flags.Select(f => f.Name), Is.EquivalentTo(new[] { "Approved", "Editor", "Where", "CapacityOverride", "Scripted" }));
            Assert.That(flags.Where(f => f.Sent).Select(f => f.Name), Is.Empty);
            Assert.That(flags.All(f => f.SkipReason.Contains("rules")), Is.True);
            Assert.That(shape.Fields.Single(f => f.Name == nameof(FlaggedCommand.Amount)).Sent, Is.True);
        }

        [Test]
        public void APeersCopyHasThePeerValuesNotTheSendersOrTheConstructors()
        {
            WireCodec codec = Strict();
            var sent = new FlaggedCommand(5, approved: true, editor: true, where: Context.Editor, capacityOverride: 1_000_000);
            var back = (FlaggedCommand)codec.Decode(codec.Encode(sent));

            Assert.That(back.Amount, Is.EqualTo(5));
            Assert.That(back.Approved, Is.False, "a peer cannot claim politics approved it");
            Assert.That(back.Editor, Is.False, "nor build as the scenario editor");
            Assert.That(back.Where, Is.EqualTo(Context.Game), "an enum whose default is the privileged value gets its peer value");
            Assert.That(back.CapacityOverride, Is.EqualTo(0L));
            Assert.That(back.Scripted, Is.False, "an auto-property marked RulesOnly does not travel either");
        }

        [Test]
        public void TheFlagsDoNotChangeTheBytes()
        {
            WireCodec codec = Strict();
            byte[] privileged = codec.Encode(new FlaggedCommand(5, true, true, Context.Editor, 7));
            byte[] plain = codec.Encode(new FlaggedCommand(5, false, false, Context.Game, 0));
            Assert.That(privileged, Is.EqualTo(plain));
        }

        // ---- issue #500: finite numbers ----

        [Test]
        public void FiniteNumbersRoundTrip()
        {
            WireCodec codec = Strict();
            var back = (NumbersCommand)codec.Decode(codec.Encode(Finite()));
            Assert.That(back.At.Z, Is.EqualTo(4f));
            Assert.That(back.Path.Single().X, Is.EqualTo(5f));
            Assert.That(back.Heights.Single(), Is.EqualTo(7f));
            Assert.That(back.Maybe, Is.EqualTo(8f));
        }

        [Test]
        public void TheCommandsOwnNumbersAreMarkedFinite()
        {
            WireShape shape = NewSchema().ShapeOf(typeof(NumbersCommand));
            var finite = shape.Fields.Where(f => f.Finite).Select(f => f.Name).ToList();
            Assert.That(finite, Is.EquivalentTo(new[] { "X", "Y", "At", "Path", "Heights", "Maybe" }),
                "a sentinel, a class of the game and a struct with other fields are left to the command");
        }

        static IEnumerable<NumbersCommand> Hostile()
        {
            NumbersCommand c;
            c = Finite(); c.X = float.NaN; yield return c;
            c = Finite(); c.Y = double.PositiveInfinity; yield return c;
            c = Finite(); c.At = new Vec { X = float.NaN, Z = 0f }; yield return c;
            c = Finite(); c.Path = new[] { new Vec(), new Vec { X = 0f, Z = float.NegativeInfinity } }; yield return c;
            c = Finite(); c.Heights = new List<float> { 1f, float.NaN }; yield return c;
            c = Finite(); c.Maybe = float.PositiveInfinity; yield return c;
        }

        [Test]
        public void NaNAndInfinitiesAreRefusedWhenDecodedAndWhenEncoded()
        {
            WireSchema schema = NewSchema();
            WireCodec strict = Strict(schema);
            var lax = new WireCodec(schema); // a peer's own build, or a hand-made message
            int refused = 0;
            foreach (NumbersCommand hostile in Hostile())
            {
                byte[] bytes = lax.Encode(hostile);
                Assert.That(() => strict.Decode(bytes), Throws.TypeOf<CommandCodecException>().With.Message.Contains("NaN or an infinity"));
                Assert.That(() => strict.Encode(hostile), Throws.TypeOf<CommandCodecException>().With.Message.Contains("NaN or an infinity"),
                    "a sender never makes what its peers refuse");
                refused++;
            }

            Assert.That(refused, Is.EqualTo(6));
        }

        [Test]
        public void SentinelsAndNestedClassesMayHoldNaN()
        {
            WireCodec strict = Strict();
            NumbersCommand c = Finite();
            c.Sentinel = float.NaN;
            c.Inner = new Holder { Height = float.NaN };
            c.Mixed = new Tagged { Value = float.PositiveInfinity, Tag = 1 };
            c.Maybe = null;
            c.Path = null;
            var back = (NumbersCommand)strict.Decode(strict.Encode(c));
            Assert.That(float.IsNaN(back.Sentinel), Is.True);
            Assert.That(float.IsNaN(back.Inner.Height), Is.True);
            Assert.That(back.Maybe, Is.Null);
            Assert.That(back.Path, Is.Null);
        }

        [Test]
        public void WithoutTheOptionNaNStillTravels()
        {
            WireCodec lax = NewCodecLax();
            NumbersCommand c = Finite();
            c.X = float.NaN;
            Assert.That(float.IsNaN(((NumbersCommand)lax.Decode(lax.Encode(c))).X), Is.True);
        }

        static WireCodec NewCodecLax() => new WireCodec(NewSchema());
    }
}
