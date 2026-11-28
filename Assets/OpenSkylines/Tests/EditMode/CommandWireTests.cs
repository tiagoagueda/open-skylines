using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands.Net;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The command wire format (WireSchema, WireCodec) on stand-in command
    /// types, Unity-free so the .NET suite runs it. CommandCodecTests checks
    /// the game's real commands in Unity.
    /// </summary>
    public class CommandWireTests
    {
        // ---- stand-ins ----

        public interface IWireTestCommand
        {
        }

        public interface IWireTestShape
        {
        }

        /// <summary>Plays the ECS's Entity: never sent.</summary>
        public struct FakeEntity
        {
            public int Index;
            public int Version;
        }

        public struct Point
        {
            public float X;
            public float Y;
            public FakeEntity Owner; // skipped inside a struct too
        }

        public sealed class Circle : IWireTestShape
        {
            public Point Centre;
            public float Radius;
        }

        public sealed class Square : IWireTestShape
        {
            public Point Corner;
            public double Side;
        }

        public enum Colour : byte
        {
            Red,
            Green,
            Blue = 200,
        }

        public sealed class Section
        {
            public string Id;
            public readonly List<Lane> Lanes = new List<Lane>();
        }

        public sealed class Lane
        {
            public float Width;
            public Colour Paint;
        }

        public sealed class Node
        {
            public int Value;
            public Node Next;
        }

        public sealed class EverythingCommand : IWireTestCommand
        {
            public readonly bool Flag;
            public readonly sbyte S8;
            public readonly byte U8;
            public readonly short S16;
            public readonly ushort U16;
            public readonly char Letter;
            public readonly int S32;
            public readonly uint U32;
            public readonly long S64;
            public readonly ulong U64;
            public readonly float F32;
            public readonly double F64;
            public readonly decimal Money;
            public readonly string Text;
            public readonly Colour Colour;
            public readonly int? MaybeInt;
            public readonly Point? MaybePoint;
            public readonly Point Where;
            public readonly float[] Floats;
            public readonly List<string> Names;
            public readonly HashSet<int> Ids;
            public readonly Dictionary<string, int> Counts;
            public readonly IReadOnlyList<Lane> Lanes;
            public readonly IReadOnlyDictionary<int, string> Labels;
            public readonly Section Section;
            public readonly IWireTestShape Shape;
            public readonly IWireTestCommand Payload;
            public readonly (int, string) Pair;
            public readonly System.Numerics.Vector2 Flat;
            int m_Private;

            public EverythingCommand()
            {
            }

            public EverythingCommand(int seed)
            {
                Flag = true;
                S8 = -5;
                U8 = 250;
                S16 = -30000;
                U16 = 65000;
                Letter = 'é';
                S32 = -seed;
                U32 = 4000000000;
                S64 = long.MinValue;
                U64 = ulong.MaxValue;
                F32 = -0.1f;
                F64 = Math.PI;
                Money = 12.34m;
                Text = "Ponte 25 de Abril, Lisboa — ação";
                Colour = Colour.Blue;
                MaybeInt = 7;
                MaybePoint = null;
                Where = new Point { X = 1.5f, Y = -2f, Owner = new FakeEntity { Index = 9 } };
                Floats = new[] { 0f, float.NaN, float.NegativeInfinity, -0f };
                Names = new List<string> { "a", null, "" };
                Ids = new HashSet<int> { 3, 1, 2 };
                Counts = new Dictionary<string, int> { { "b", 2 }, { "a", 1 } };
                Lanes = new[] { new Lane { Width = 3.5f, Paint = Colour.Green } };
                Labels = new Dictionary<int, string> { { 1, "one" } };
                Section = new Section { Id = "road.2lane" };
                Section.Lanes.Add(new Lane { Width = 3f });
                Shape = new Circle { Radius = 4f, Centre = new Point { X = 1f } };
                Payload = new SmallCommand(42);
                Pair = (5, "five");
                Flat = new System.Numerics.Vector2(3f, -4f);
                m_Private = seed;
            }

            public int Private => m_Private;
        }

        public sealed class SmallCommand : IWireTestCommand
        {
            public readonly int Value;

            public SmallCommand(int value) => Value = value;
        }

        public sealed class FloatCommand : IWireTestCommand
        {
            public readonly float Value;

            public FloatCommand(float value) => Value = value;
        }

        /// <summary>The things not sent: entities, results, marked fields; and what stays when unsupported.</summary>
        public sealed class ResultsCommand : IWireTestCommand
        {
            public readonly int Input;
            public readonly FakeEntity Target;
            public readonly List<FakeEntity> Placed = new List<FakeEntity>();
            public string Reason { get; private set; }
            public bool AsState { get; set; }
            public int Echo { get; }
            [NonSerialized] public int Cache;
            [NotSent] public int Marked;
            public Func<int> Callback;
            public object Anything;

            public ResultsCommand(int input)
            {
                Input = input;
                Echo = input;
                Target = new FakeEntity { Index = 3 };
            }

            public void Run()
            {
                Reason = "done";
                Placed.Add(new FakeEntity { Index = 1 });
            }
        }

        /// <summary>Results with initializers, and a constructor that refuses default arguments.</summary>
        public sealed class InitializedCommand : IWireTestCommand
        {
            public readonly string Name;
            public int Found { get; private set; } = -1;
            public string Refusal { get; private set; } = "Not applied yet.";
            public Colour Paint { get; private set; } = Colour.Blue;
            public readonly List<FakeEntity> Made = new List<FakeEntity>();

            public InitializedCommand(string name, int unused = 3)
            {
                Name = name;
            }

            public void Run()
            {
                Found = 7;
                Refusal = null;
                Paint = Colour.Red;
            }
        }

        public sealed class PickyCommand : IWireTestCommand
        {
            public readonly string Name;
            public int Found { get; private set; } = -1;
            public readonly List<FakeEntity> Made = new List<FakeEntity>();

            public PickyCommand(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));
        }

        public sealed class ListCommand : IWireTestCommand
        {
            public List<int> Values;
            public List<List<byte>> Nested;
            public Node Chain;
            public string Text;
        }

        static WireSchema NewSchema() => new WireSchema(typeof(IWireTestCommand), t => t == typeof(FakeEntity));

        static WireCodec NewCodec(WireLimits limits = null) => new WireCodec(NewSchema(), limits);

        // ---- round trips ----

        [Test]
        public void EveryKindOfFieldRoundTripsToTheSameBytes()
        {
            WireCodec codec = NewCodec();
            var command = new EverythingCommand(11);
            byte[] bytes = codec.Encode(command);
            var back = (EverythingCommand)codec.Decode(bytes);
            Assert.That(codec.Encode(back), Is.EqualTo(bytes));

            Assert.That(back.Flag, Is.True);
            Assert.That(back.S8, Is.EqualTo(-5));
            Assert.That(back.U16, Is.EqualTo(65000));
            Assert.That(back.Letter, Is.EqualTo('é'));
            Assert.That(back.S32, Is.EqualTo(-11));
            Assert.That(back.S64, Is.EqualTo(long.MinValue));
            Assert.That(back.U64, Is.EqualTo(ulong.MaxValue));
            Assert.That(back.F32, Is.EqualTo(-0.1f));
            Assert.That(back.F64, Is.EqualTo(Math.PI));
            Assert.That(back.Money, Is.EqualTo(12.34m));
            Assert.That(back.Text, Is.EqualTo(command.Text));
            Assert.That(back.Colour, Is.EqualTo(Colour.Blue));
            Assert.That(back.MaybeInt, Is.EqualTo(7));
            Assert.That(back.MaybePoint, Is.Null);
            Assert.That(back.Where.X, Is.EqualTo(1.5f));
            Assert.That(back.Where.Owner.Index, Is.EqualTo(0), "an entity inside a struct is not sent");
            Assert.That(float.IsNaN(back.Floats[1]), Is.True);
            Assert.That(BitConverter.SingleToInt32Bits(back.Floats[3]), Is.EqualTo(BitConverter.SingleToInt32Bits(-0f)), "negative zero keeps its sign");
            Assert.That(back.Names, Is.EqualTo(new List<string> { "a", null, "" }));
            Assert.That(back.Ids.OrderBy(i => i), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(back.Counts["b"], Is.EqualTo(2));
            Assert.That(back.Lanes.Count, Is.EqualTo(1));
            Assert.That(back.Lanes[0].Paint, Is.EqualTo(Colour.Green));
            Assert.That(back.Labels[1], Is.EqualTo("one"));
            Assert.That(back.Section.Lanes[0].Width, Is.EqualTo(3f));
            Assert.That(back.Shape, Is.TypeOf<Circle>());
            Assert.That(((Circle)back.Shape).Radius, Is.EqualTo(4f));
            Assert.That(((SmallCommand)back.Payload).Value, Is.EqualTo(42));
            Assert.That(back.Pair, Is.EqualTo((5, "five")));
            Assert.That(back.Flat, Is.EqualTo(new System.Numerics.Vector2(3f, -4f)));
            Assert.That(back.Private, Is.EqualTo(11), "private fields travel");
        }

        [Test]
        public void TheSameCommandGivesTheSameBytesFromTwoCodecs()
        {
            byte[] a = NewCodec().Encode(new EverythingCommand(3));
            byte[] b = NewCodec().Encode(new EverythingCommand(3));
            Assert.That(a, Is.EqualTo(b));
            Assert.That(a[0], Is.EqualTo(WireCodec.Format));
            Assert.That(NewSchema().Fingerprint(), Is.EqualTo(NewSchema().Fingerprint()));
        }

        [Test]
        public void ASmallCommandIsSmall()
        {
            byte[] bytes = NewCodec().Encode(new SmallCommand(5));
            // Format, name length, name, one varint.
            Assert.That(bytes.Length, Is.EqualTo(1 + 1 + WireSchema.NameOf(typeof(SmallCommand)).Length + 1));
        }

        [Test]
        public void ResultsEntitiesAndMarkedFieldsAreNotSent()
        {
            WireCodec codec = NewCodec();
            var command = new ResultsCommand(4) { AsState = true, Cache = 5, Marked = 6 };
            command.Run();
            var back = (ResultsCommand)codec.Decode(codec.Encode(command));
            Assert.That(back.Input, Is.EqualTo(4));
            Assert.That(back.Echo, Is.EqualTo(4), "a get-only auto-property is an input");
            Assert.That(back.AsState, Is.True, "a public setter is an input");
            Assert.That(back.Reason, Is.Null, "a private setter is a result");
            Assert.That(back.Target.Index, Is.EqualTo(0));
            Assert.That(back.Placed, Is.Not.Null, "a skipped list starts empty, as its initializer had it");
            Assert.That(back.Placed.Count, Is.EqualTo(0));
            Assert.That(back.Cache, Is.EqualTo(0));
            Assert.That(back.Marked, Is.EqualTo(0));

            WireShape shape = codec.Schema.ShapeOf(typeof(ResultsCommand));
            string[] notSent = shape.Fields.Where(f => !f.Sent).Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.That(notSent, Is.EqualTo(new[] { "Anything", "Cache", "Callback", "Marked", "Placed", "Reason", "Target" }));
        }

        [Test]
        public void FieldsNotSentStartAsTheirInitializersHaveThem()
        {
            WireCodec codec = NewCodec();
            var command = new InitializedCommand("x");
            command.Run(); // results set, as after applying
            var back = (InitializedCommand)codec.Decode(codec.Encode(command));
            Assert.That(back.Name, Is.EqualTo("x"));
            Assert.That(back.Found, Is.EqualTo(-1));
            Assert.That(back.Refusal, Is.EqualTo("Not applied yet."));
            Assert.That(back.Paint, Is.EqualTo(Colour.Blue));
            Assert.That(back.Made, Is.Not.Null.And.Empty);

            // No constructor takes default arguments: plain fields keep their type's default, lists are new.
            var picky = (PickyCommand)codec.Decode(codec.Encode(new PickyCommand("y")));
            Assert.That(picky.Name, Is.EqualTo("y"));
            Assert.That(picky.Found, Is.EqualTo(0));
            Assert.That(picky.Made, Is.Not.Null.And.Empty);
        }

        [Test]
        public void AnUnsupportedFieldMustBeEmptyToBeSent()
        {
            WireCodec codec = NewCodec();
            Assert.That(() => codec.Encode(new ResultsCommand(1) { Callback = () => 1 }),
                Throws.TypeOf<CommandCodecException>().With.Message.Contains("Callback"));
            Assert.That(() => codec.Encode(new ResultsCommand(1) { Anything = "x" }),
                Throws.TypeOf<CommandCodecException>().With.Message.Contains("Anything"));
        }

        [Test]
        public void CollectionsAndNullsRoundTrip()
        {
            WireCodec codec = NewCodec();
            var command = new ListCommand
            {
                Values = new List<int> { int.MinValue, -1, 0, 1, int.MaxValue },
                Nested = new List<List<byte>> { null, new List<byte>(), new List<byte> { 1, 2 } },
                Chain = new Node { Value = 1, Next = new Node { Value = 2 } },
            };
            byte[] bytes = codec.Encode(command);
            var back = (ListCommand)codec.Decode(bytes);
            Assert.That(back.Values, Is.EqualTo(command.Values));
            Assert.That(back.Nested[0], Is.Null);
            Assert.That(back.Nested[1], Is.Empty);
            Assert.That(back.Nested[2], Is.EqualTo(new List<byte> { 1, 2 }));
            Assert.That(back.Chain.Next.Value, Is.EqualTo(2));
            Assert.That(back.Chain.Next.Next, Is.Null);
            Assert.That(back.Text, Is.Null);
            Assert.That(codec.Encode(back), Is.EqualTo(bytes));
        }

        [Test]
        public void ACycleIsRefusedNotLooped()
        {
            var node = new Node { Value = 1 };
            node.Next = node;
            Assert.That(() => NewCodec().Encode(new ListCommand { Chain = node }),
                Throws.TypeOf<CommandCodecException>().With.Message.Contains("deeper"));
        }

        [Test]
        public void TheWhitelistHoldsTheCommandsAndWhatTheyReach()
        {
            WireSchema schema = NewSchema();
            Assert.That(schema.CommandTypes, Has.Member(typeof(EverythingCommand)));
            Assert.That(schema.CommandTypes, Has.Member(typeof(SmallCommand)));
            WireShape shape = schema.ShapeOf(typeof(IWireTestShape));
            Assert.That(shape.Kind, Is.EqualTo(WireKind.Polymorphic));
            Assert.That(shape.Allowed, Is.EquivalentTo(new[] { typeof(Circle), typeof(Square) }));
            Assert.That(schema.ShapeOf(typeof(object)).Kind, Is.EqualTo(WireKind.Unsupported));
            Assert.That(schema.ShapeOf(typeof(System.Text.StringBuilder)).Kind, Is.EqualTo(WireKind.Unsupported));
        }

        [Test]
        public void RegisterTakesOnlyConcreteCommands()
        {
            WireSchema schema = NewSchema();
            Assert.That(() => schema.Register(typeof(Lane)), Throws.ArgumentException);
            Assert.That(() => schema.Register(typeof(IWireTestCommand)), Throws.ArgumentException);
            schema.Register(typeof(SmallCommand));
            Assert.That(schema.CommandTypes, Has.Member(typeof(SmallCommand)));
        }

        [Test]
        public void TheManifestNamesWhatStrippingWouldTake()
        {
            string built = NewSchema().Manifest();
            Assert.That(WireSchema.CompareManifests(built, NewSchema().Manifest()), Is.Empty);

            string small = WireSchema.NameOf(typeof(SmallCommand));
            Assert.That(built, Does.Contain("command " + small + " 1 1\n"));

            // A field gone, a command gone.
            string fieldLost = built.Replace("command " + small + " 1 1", "command " + small + " 0 0");
            Assert.That(WireSchema.CompareManifests(built, fieldLost), Has.Member(small + " has 0 fields sent of 0 here, 1 fields sent of 1 when built"));
            string typeLost = string.Join("\n", built.Split('\n').Where(l => !l.Contains(small)));
            Assert.That(WireSchema.CompareManifests(built, typeLost), Has.Member(small + " is missing"));

            // A nested type's layout changed: only the fingerprint tells.
            string other = "fingerprint 0000000000000000\n" + string.Join("\n", built.Split('\n').Skip(1));
            Assert.That(WireSchema.CompareManifests(built, other).Single(), Does.Contain("another layout"));
        }

        // ---- malformed input ----

        static byte[] Message(string typeName, params byte[] body)
        {
            byte[] name = System.Text.Encoding.UTF8.GetBytes(typeName);
            var bytes = new List<byte> { WireCodec.Format, (byte)name.Length };
            bytes.AddRange(name);
            bytes.AddRange(body);
            return bytes.ToArray();
        }

        [Test]
        public void EveryTruncationIsRefused()
        {
            WireCodec codec = NewCodec();
            byte[] bytes = codec.Encode(new EverythingCommand(2));
            for (int length = 0; length < bytes.Length; length++)
            {
                byte[] cut = bytes.Take(length).ToArray();
                Assert.That(() => codec.Decode(cut), Throws.TypeOf<CommandCodecException>(), "cut to " + length);
            }
        }

        [Test]
        public void FlippedBytesNeverThrowAnythingElse()
        {
            WireCodec codec = NewCodec();
            byte[] bytes = codec.Encode(new EverythingCommand(2));
            var random = new Random(1234);
            for (int i = 0; i < 2000; i++)
            {
                byte[] bad = (byte[])bytes.Clone();
                bad[random.Next(1, bad.Length)] = (byte)random.Next(256);
                try
                {
                    object back = codec.Decode(bad);
                    Assert.That(codec.Encode(back), Is.EqualTo(bad), "what decodes re-encodes to the same bytes");
                }
                catch (CommandCodecException)
                {
                }
            }
        }

        [Test]
        public void TrailingBytesAreRefused()
        {
            WireCodec codec = NewCodec();
            byte[] bytes = codec.Encode(new SmallCommand(1)).Concat(new byte[] { 0 }).ToArray();
            Assert.That(() => codec.Decode(bytes), Throws.TypeOf<CommandCodecException>().With.Message.Contains("left over"));
        }

        [Test]
        public void AnUnknownFormatOrTypeIsRefused()
        {
            WireCodec codec = NewCodec();
            byte[] bytes = codec.Encode(new SmallCommand(1));
            bytes[0] = 99;
            Assert.That(() => codec.Decode(bytes), Throws.TypeOf<CommandCodecException>().With.Message.Contains("format"));
            Assert.That(() => codec.Decode(Message("System.IO.FileInfo", 0)), Throws.TypeOf<CommandCodecException>().With.Message.Contains("Unknown command type"));
            Assert.That(() => codec.Decode(Message(WireSchema.NameOf(typeof(Lane)), 0)), Throws.TypeOf<CommandCodecException>().With.Message.Contains("Unknown command type"),
                "a whitelisted class that is not a command is not a command");
            Assert.That(() => codec.Decode(new byte[0]), Throws.TypeOf<CommandCodecException>());
            Assert.That(() => codec.Decode(null), Throws.TypeOf<CommandCodecException>());
        }

        [Test]
        public void APolymorphicFieldTakesOnlyItsWhitelist()
        {
            WireCodec codec = NewCodec();
            var command = new EverythingCommand(1);
            byte[] bytes = codec.Encode(command);
            string circle = WireSchema.NameOf(typeof(Circle));
            string other = WireSchema.NameOf(typeof(Section)).PadRight(circle.Length, 'x').Substring(0, circle.Length);
            byte[] bad = Replace(bytes, System.Text.Encoding.UTF8.GetBytes(circle), System.Text.Encoding.UTF8.GetBytes(other));
            Assert.That(() => codec.Decode(bad), Throws.TypeOf<CommandCodecException>().With.Message.Contains("may not hold"));
        }

        static byte[] Replace(byte[] data, byte[] find, byte[] with)
        {
            for (int i = 0; i + find.Length <= data.Length; i++)
            {
                if (data.Skip(i).Take(find.Length).SequenceEqual(find))
                {
                    byte[] copy = (byte[])data.Clone();
                    Array.Copy(with, 0, copy, i, with.Length);
                    return copy;
                }
            }

            throw new InvalidOperationException("not found");
        }

        [Test]
        public void HugeCountsAreRefusedBeforeAllocating()
        {
            WireCodec codec = NewCodec();
            string name = WireSchema.NameOf(typeof(ListCommand));

            // Chain: null; Nested: count 2^31; nothing behind it.
            byte[] huge = Message(name, 0, 0x80, 0x80, 0x80, 0x80, 0x08);
            Assert.That(() => codec.Decode(huge), Throws.TypeOf<CommandCodecException>().With.Message.Contains("claims"));

            // A count within the limit that the bytes left cannot hold.
            byte[] lying = Message(name, 0, 0xE9, 0x07);
            Assert.That(() => codec.Decode(lying), Throws.TypeOf<CommandCodecException>().With.Message.Contains("bytes left"));

            // A string longer than the limit.
            var limits = new WireLimits { MaxStringBytes = 4 };
            Assert.That(() => new WireCodec(NewSchema(), limits).Encode(new ListCommand { Text = "hello" }),
                Throws.TypeOf<CommandCodecException>().With.Message.Contains("text"));
            byte[] longText = new WireCodec(NewSchema()).Encode(new ListCommand { Text = "hello" });
            Assert.That(() => new WireCodec(NewSchema(), limits).Decode(longText), Throws.TypeOf<CommandCodecException>().With.Message.Contains("text"));
        }

        [Test]
        public void SizeAndCountLimitsHoldBothWays()
        {
            var small = new WireLimits { MaxMessageBytes = 64, MaxCollectionCount = 10 };
            var big = new ListCommand { Values = Enumerable.Range(0, 11).ToList() };
            Assert.That(() => new WireCodec(NewSchema(), small).Encode(big), Throws.TypeOf<CommandCodecException>().With.Message.Contains("elements"));
            byte[] bytes = NewCodec().Encode(big);
            Assert.That(() => new WireCodec(NewSchema(), small).Decode(bytes), Throws.TypeOf<CommandCodecException>().With.Message.Contains("elements"));

            var large = new ListCommand { Text = new string('a', 100) };
            Assert.That(() => new WireCodec(NewSchema(), small).Encode(large), Throws.TypeOf<CommandCodecException>().With.Message.Contains("bytes"));
            byte[] largeBytes = NewCodec().Encode(large);
            Assert.That(() => new WireCodec(NewSchema(), small).Decode(largeBytes), Throws.TypeOf<CommandCodecException>().With.Message.Contains("bytes"));
        }

        [Test]
        public void EveryNaNTravelsAsTheCanonicalOne()
        {
            WireCodec codec = NewCodec();
            byte[] canonical = codec.Encode(new FloatCommand(float.NaN));
            // A NaN with another payload (Mono may already have quietened it) still goes out as the canonical bits.
            Assert.That(codec.Encode(new FloatCommand(BitConverter.Int32BitsToSingle(0x7FA00001))), Is.EqualTo(canonical));
            Assert.That(float.IsNaN(((FloatCommand)codec.Decode(canonical)).Value));

            string name = WireSchema.NameOf(typeof(FloatCommand));
            // A signalling NaN (0x7F800001, little-endian) is refused, not decoded to a value that differs by runtime.
            Assert.That(() => codec.Decode(Message(name, 0x01, 0x00, 0x80, 0x7F)), Throws.TypeOf<CommandCodecException>().With.Message.Contains("NaN"));
            Assert.That(((FloatCommand)codec.Decode(Message(name, 0x00, 0x00, 0x80, 0x7F))).Value, Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void NonCanonicalBytesAreRefused()
        {
            WireCodec codec = NewCodec();
            string name = WireSchema.NameOf(typeof(SmallCommand));
            Assert.That(codec.Decode(Message(name, 0x02)), Is.TypeOf<SmallCommand>());
            // 1 written in two bytes.
            Assert.That(() => codec.Decode(Message(name, 0x82, 0x00)), Throws.TypeOf<CommandCodecException>().With.Message.Contains("shortest"));
            // More than 32 bits for an int.
            Assert.That(() => codec.Decode(Message(name, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F)), Throws.TypeOf<CommandCodecException>().With.Message.Contains("range"));
        }

        [Test]
        public void SampleValuesRoundTripForEveryStandInCommand()
        {
            WireCodec codec = NewCodec();
            foreach (Type type in codec.Schema.CommandTypes)
            {
                for (int seed = 0; seed < 3; seed++)
                {
                    object command = WireSamples.Make(codec.Schema, type, seed);
                    byte[] bytes = codec.Encode(command);
                    Assert.That(codec.Encode(codec.Decode(bytes)), Is.EqualTo(bytes), type.Name + " seed " + seed);
                }
            }
        }
    }

    /// <summary>
    /// Builds a command of any type with every field it sends filled from a
    /// seed, by reflection over its <see cref="WireShape"/>. Fields that do not
    /// travel keep their defaults.
    /// </summary>
    public static class WireSamples
    {
        public static object Make(WireSchema schema, Type commandType, int seed)
        {
            var builder = new Builder(schema, seed);
            object command = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(commandType);
            builder.Fill(schema.LayoutOf(commandType), command, 0);
            return command;
        }

        sealed class Builder
        {
            readonly WireSchema m_Schema;
            int m_Next;

            public Builder(WireSchema schema, int seed)
            {
                m_Schema = schema;
                m_Next = seed * 101 + 1;
            }

            public void Fill(WireShape shape, object obj, int depth)
            {
                WireShape fields = shape;
                if (shape.Kind == WireKind.Polymorphic)
                {
                    // A concrete type with subclasses: its own fields, as the codec uses them.
                    fields = ExactShape(obj.GetType());
                }

                foreach (WireField f in fields.Fields)
                {
                    if (f.Sent)
                    {
                        f.Field.SetValue(obj, Value(f.Shape, depth + 1));
                    }
                }
            }

            WireShape ExactShape(Type t) => m_Schema.LayoutOf(t);

            object Value(WireShape s, int depth)
            {
                int n = m_Next++;
                switch (s.Kind)
                {
                    case WireKind.Bool: return n % 2 == 1;
                    case WireKind.SByte: return (sbyte)(n % 100 - 50);
                    case WireKind.Byte: return (byte)(n % 256);
                    case WireKind.Int16: return (short)(n * 37 - 500);
                    case WireKind.UInt16: return (ushort)(n * 91);
                    case WireKind.Char: return (char)('a' + n % 26);
                    case WireKind.Int32: return n * 7919 - 50000;
                    case WireKind.UInt32: return (uint)n * 104729u;
                    case WireKind.Int64: return n * -1234567891L;
                    case WireKind.UInt64: return (ulong)n * 9876543211UL;
                    case WireKind.Single: return n + 0.25f;
                    case WireKind.Double: return n * 1.5 + 0.125;
                    case WireKind.Decimal: return n + 0.5m;
                    case WireKind.String: return "s" + n + (n % 3 == 0 ? " ação" : "");
                    case WireKind.Enum:
                        Array values = Enum.GetValues(s.Type);
                        return values.Length == 0 ? Enum.ToObject(s.Type, 0) : values.GetValue(n % values.Length);
                    case WireKind.Nullable: return n % 3 == 0 ? null : Value(s.Element, depth + 1);
                    case WireKind.Array:
                    {
                        int count = depth > 4 ? 0 : 2;
                        Array array = Array.CreateInstance(s.Element.Type, count);
                        for (int i = 0; i < count; i++)
                        {
                            array.SetValue(Value(s.Element, depth + 1), i);
                        }

                        return array;
                    }

                    case WireKind.List:
                    case WireKind.Sequence:
                    {
                        int count = depth > 4 ? 0 : 2;
                        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(s.Element.Type));
                        for (int i = 0; i < count; i++)
                        {
                            list.Add(Value(s.Element, depth + 1));
                        }

                        return list;
                    }

                    case WireKind.HashSet:
                    {
                        object set = Activator.CreateInstance(s.Type);
                        if (depth <= 4)
                        {
                            s.Type.GetMethod("Add").Invoke(set, new[] { Value(s.Element, depth + 1) });
                        }

                        return set;
                    }

                    case WireKind.Dictionary:
                    case WireKind.Map:
                    {
                        var map = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(s.Key.Type, s.Element.Type));
                        object key = depth <= 4 ? Value(s.Key, depth + 1) : null;
                        if (key != null)
                        {
                            map.Add(key, Value(s.Element, depth + 1));
                        }

                        return map;
                    }

                    case WireKind.Struct:
                    {
                        object boxed = Activator.CreateInstance(s.Type);
                        Fill(s, boxed, depth);
                        return boxed;
                    }

                    case WireKind.Class:
                    {
                        if (depth > 6)
                        {
                            return null;
                        }

                        object obj = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(s.Type);
                        Fill(s, obj, depth);
                        return obj;
                    }

                    case WireKind.Polymorphic:
                    {
                        if (depth > 3 || s.Allowed.Count == 0)
                        {
                            return null;
                        }

                        Type t = s.Allowed[n % s.Allowed.Count];
                        object obj = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
                        Fill(ExactShape(t), obj, depth);
                        return obj;
                    }

                    default:
                        return null;
                }
            }
        }
    }
}
