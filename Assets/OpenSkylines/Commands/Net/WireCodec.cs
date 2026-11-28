using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;

namespace OpenSkylines.Commands.Net
{
    /// <summary>
    /// Encodes objects of a <see cref="WireSchema"/>'s root type to bytes and
    /// back (docs/ARCHITECTURE.md, "Commands on the wire"). Unity-free;
    /// <see cref="CommandCodec"/> is the game's instance for ISimCommand.
    ///
    /// A message is the format byte, the command's wire name, then its fields
    /// in the schema's order. Integers are LEB128 varints (zigzag for signed),
    /// floats their raw IEEE bits, strings UTF-8 after a length. The same
    /// object always gives the same bytes, and decoding accepts only the
    /// canonical bytes, so encode(decode(b)) == b for every accepted b.
    /// </summary>
    public sealed class WireCodec
    {
        /// <summary>The first byte of every message; a change of layout rules bumps it.</summary>
        public const byte Format = 1;

        // Every NaN travels as these bits, and no other NaN is read: runtimes
        // differ in what they do to a signalling NaN's payload (Mono sets the
        // quiet bit as it copies one), so other NaNs would not decode to the
        // same value everywhere.
        const uint CanonicalSingleNaN = 0xFFC00000u;
        const ulong CanonicalDoubleNaN = 0xFFF8000000000000ul;

        static readonly UTF8Encoding s_Utf8 = new UTF8Encoding(false, true);

        public WireSchema Schema { get; }
        public WireLimits Limits { get; }

        public WireCodec(WireSchema schema, WireLimits limits = null)
        {
            Schema = schema ?? throw new ArgumentNullException(nameof(schema));
            Limits = limits ?? new WireLimits();
        }

        public byte[] Encode(object command)
        {
            if (command == null)
            {
                throw new CommandCodecException("A null command cannot be sent.");
            }

            lock (Schema.SyncRoot)
            {
                Type type = command.GetType();
                string name = WireSchema.NameOf(type);
                if (!Schema.TryFindRoot(name, out Type known) || known != type)
                {
                    throw new CommandCodecException($"{name} is not a known command type (register it with CommandCodec.Register).");
                }

                WireShape layout = Layout(type, name);
                var w = new Writer(Limits, Schema);
                w.Byte(Format);
                w.Name(name);
                w.Fields(layout, command, 0, name);
                return w.ToArray();
            }
        }

        public object Decode(byte[] data)
        {
            if (data == null)
            {
                throw new CommandCodecException("No bytes to decode.");
            }

            if (data.Length > Limits.MaxMessageBytes)
            {
                throw new CommandCodecException($"The command is {data.Length} bytes, more than the {Limits.MaxMessageBytes} allowed.");
            }

            lock (Schema.SyncRoot)
            {
                var r = new Reader(data, Limits, Schema);
                byte format = r.Byte();
                if (format != Format)
                {
                    throw new CommandCodecException($"Unknown command format {format} (this game reads {Format}).");
                }

                string name = r.Name();
                if (!Schema.TryFindRoot(name, out Type type))
                {
                    throw new CommandCodecException($"Unknown command type \"{Clip(name)}\".");
                }

                object command = r.Object(Layout(type, name), 0);
                if (r.Remaining != 0)
                {
                    throw new CommandCodecException($"{r.Remaining} bytes left over after the command {name}.");
                }

                return command;
            }
        }

        WireShape Layout(Type type, string name)
        {
            WireShape layout = Schema.ExactClass(type);
            if (layout.Kind != WireKind.Class)
            {
                throw new CommandCodecException($"The command {name} cannot travel: {layout.Reason}.");
            }

            return layout;
        }

        internal static string Clip(string s) => s.Length <= 80 ? s : s.Substring(0, 80) + "...";

        // ---- writing ----

        sealed class Writer
        {
            readonly WireLimits m_Limits;
            readonly WireSchema m_Schema;
            byte[] m_Buffer = new byte[64];
            int m_Length;
            int m_Elements;

            public Writer(WireLimits limits, WireSchema schema)
            {
                m_Limits = limits;
                m_Schema = schema;
            }

            public byte[] ToArray()
            {
                var result = new byte[m_Length];
                Buffer.BlockCopy(m_Buffer, 0, result, 0, m_Length);
                return result;
            }

            void Room(int n)
            {
                if ((long)m_Length + n > m_Limits.MaxMessageBytes)
                {
                    throw new CommandCodecException($"The command is more than the {m_Limits.MaxMessageBytes} bytes allowed.");
                }

                if (m_Length + n > m_Buffer.Length)
                {
                    int size = Math.Max(m_Buffer.Length * 2, m_Length + n);
                    Array.Resize(ref m_Buffer, Math.Min(size, Math.Max(m_Limits.MaxMessageBytes, m_Length + n)));
                }
            }

            public void Byte(byte b)
            {
                Room(1);
                m_Buffer[m_Length++] = b;
            }

            public void Raw(byte[] bytes)
            {
                Room(bytes.Length);
                Buffer.BlockCopy(bytes, 0, m_Buffer, m_Length, bytes.Length);
                m_Length += bytes.Length;
            }

            public void Fixed(ulong v, int bytes)
            {
                Room(bytes);
                for (int i = 0; i < bytes; i++)
                {
                    m_Buffer[m_Length++] = (byte)(v >> (8 * i));
                }
            }

            public void VarU(ulong v)
            {
                while (v >= 0x80)
                {
                    Byte((byte)(v | 0x80));
                    v >>= 7;
                }

                Byte((byte)v);
            }

            public void VarS(long v) => VarU((ulong)((v << 1) ^ (v >> 63)));

            public void Name(string name)
            {
                byte[] bytes = s_Utf8.GetBytes(name);
                if (bytes.Length > m_Limits.MaxTypeNameBytes)
                {
                    throw new CommandCodecException($"The type name {Clip(name)} is longer than {m_Limits.MaxTypeNameBytes} bytes.");
                }

                VarU((ulong)bytes.Length);
                Raw(bytes);
            }

            /// <summary>A count of a collection, or a string's length, plus one; 0 is null.</summary>
            void Count(int count, string where)
            {
                if (count > m_Limits.MaxCollectionCount)
                {
                    throw new CommandCodecException($"{where} has {count} elements, more than the {m_Limits.MaxCollectionCount} allowed.");
                }

                m_Elements += count;
                if (m_Elements > m_Limits.MaxTotalElements)
                {
                    throw new CommandCodecException($"The command has more than the {m_Limits.MaxTotalElements} collection elements allowed.");
                }

                VarU((ulong)count + 1);
            }

            public void Fields(WireShape shape, object obj, int depth, string where)
            {
                foreach (WireField f in shape.Fields)
                {
                    object v = f.Field.GetValue(obj);
                    if (!f.Sent)
                    {
                        if (f.Shape != null && f.Shape.Kind == WireKind.Unsupported && !IsDefault(v))
                        {
                            throw new CommandCodecException($"{where}.{f.Name} cannot be sent ({f.SkipReason}) and is not empty.");
                        }

                        continue;
                    }

                    if (f.Finite && m_Limits.FiniteNumbersOnly && !WireSchema.AllFinite(v))
                    {
                        throw new CommandCodecException($"{where}.{f.Name} holds a NaN or an infinity, which the other players would refuse.");
                    }

                    Value(f.Shape, v, depth + 1, where + "." + f.Name);
                }
            }

            static bool IsDefault(object v)
            {
                if (v == null)
                {
                    return true;
                }

                Type t = v.GetType();
                return t.IsValueType && v.Equals(Activator.CreateInstance(t));
            }

            public void Value(WireShape s, object v, int depth, string where)
            {
                if (depth > m_Limits.MaxDepth)
                {
                    throw new CommandCodecException($"{where} nests deeper than {m_Limits.MaxDepth} (a cycle?).");
                }

                switch (s.Kind)
                {
                    case WireKind.Bool: Byte((bool)v ? (byte)1 : (byte)0); return;
                    case WireKind.SByte: Byte((byte)(sbyte)v); return;
                    case WireKind.Byte: Byte((byte)v); return;
                    case WireKind.Int16: VarS((short)v); return;
                    case WireKind.UInt16: Fixed((ushort)v, 2); return;
                    case WireKind.Char: Fixed((char)v, 2); return;
                    case WireKind.Int32: VarS((int)v); return;
                    case WireKind.UInt32: VarU((uint)v); return;
                    case WireKind.Int64: VarS((long)v); return;
                    case WireKind.UInt64: VarU((ulong)v); return;
                    case WireKind.Single:
                        float f = (float)v;
                        Fixed(float.IsNaN(f) ? CanonicalSingleNaN : (uint)BitConverter.SingleToInt32Bits(f), 4);
                        return;
                    case WireKind.Double:
                        double d = (double)v;
                        Fixed(double.IsNaN(d) ? CanonicalDoubleNaN : (ulong)BitConverter.DoubleToInt64Bits(d), 8);
                        return;
                    case WireKind.Decimal:
                        foreach (int part in decimal.GetBits((decimal)v))
                        {
                            Fixed((uint)part, 4);
                        }

                        return;
                    case WireKind.String: String((string)v, where); return;
                    case WireKind.Enum: Value(s.Element, Convert.ChangeType(v, s.Element.Type), depth, where); return;
                    case WireKind.Nullable:
                        if (v == null)
                        {
                            Byte(0);
                            return;
                        }

                        Byte(1);
                        Value(s.Element, v, depth + 1, where); // a boxed Nullable<T> is a boxed T
                        return;
                    case WireKind.Array:
                    case WireKind.List:
                    case WireKind.HashSet:
                    case WireKind.Sequence:
                        Sequence(s, v, depth, where);
                        return;
                    case WireKind.Dictionary:
                    case WireKind.Map:
                        Map(s, v, depth, where);
                        return;
                    case WireKind.Struct:
                        Fields(s, v, depth, where);
                        return;
                    case WireKind.Class:
                        if (v == null)
                        {
                            Byte(0);
                            return;
                        }

                        if (v.GetType() != s.Type)
                        {
                            throw new CommandCodecException($"{where} holds a {WireSchema.NameOf(v.GetType())}, not a {WireSchema.NameOf(s.Type)}: a subclass the schema did not know.");
                        }

                        Byte(1);
                        Fields(s, v, depth, where);
                        return;
                    case WireKind.Polymorphic:
                        if (v == null)
                        {
                            Byte(0);
                            return;
                        }

                        Type t = v.GetType();
                        if (!s.m_Allowed.Contains(t))
                        {
                            throw new CommandCodecException($"{where} holds a {WireSchema.NameOf(t)}, which is not on the list of types it may carry.");
                        }

                        // The name's length is at least 1, so its first byte is never the null 0.
                        Name(WireSchema.NameOf(t));
                        Fields(m_Schema.ExactClass(t), v, depth, where);
                        return;
                    default:
                        throw new CommandCodecException($"{where} cannot be sent: {s.Reason}.");
                }
            }

            void String(string v, string where)
            {
                if (v == null)
                {
                    Byte(0);
                    return;
                }

                byte[] bytes;
                try
                {
                    bytes = s_Utf8.GetBytes(v);
                }
                catch (ArgumentException e)
                {
                    throw new CommandCodecException($"{where} is not valid text (a lone surrogate).", e);
                }

                if (bytes.Length > m_Limits.MaxStringBytes)
                {
                    throw new CommandCodecException($"{where} is {bytes.Length} bytes of text, more than the {m_Limits.MaxStringBytes} allowed.");
                }

                VarU((ulong)bytes.Length + 1);
                Raw(bytes);
            }

            void Sequence(WireShape s, object v, int depth, string where)
            {
                if (v == null)
                {
                    Byte(0);
                    return;
                }

                // Taken whole first, so the count written is the count of elements written.
                var items = new List<object>();
                foreach (object e in (IEnumerable)v)
                {
                    if (items.Count == m_Limits.MaxCollectionCount)
                    {
                        throw new CommandCodecException($"{where} has more than the {m_Limits.MaxCollectionCount} elements allowed.");
                    }

                    items.Add(e);
                }

                Count(items.Count, where);
                for (int i = 0; i < items.Count; i++)
                {
                    Value(s.Element, items[i], depth + 1, where + "[" + i + "]");
                }
            }

            void Map(WireShape s, object v, int depth, string where)
            {
                if (v == null)
                {
                    Byte(0);
                    return;
                }

                var pairs = new List<KeyValuePair<object, object>>();
                foreach (object entry in (IEnumerable)v)
                {
                    pairs.Add(Entry(entry));
                }

                Count(pairs.Count, where);
                foreach (KeyValuePair<object, object> p in pairs)
                {
                    Value(s.Key, p.Key, depth + 1, where + " key");
                    Value(s.Element, p.Value, depth + 1, where + "[" + p.Key + "]");
                }
            }

            static KeyValuePair<object, object> Entry(object entry)
            {
                if (entry is DictionaryEntry de)
                {
                    return new KeyValuePair<object, object>(de.Key, de.Value);
                }

                Type t = entry.GetType(); // a KeyValuePair<K, V>
                return new KeyValuePair<object, object>(t.GetProperty("Key").GetValue(entry), t.GetProperty("Value").GetValue(entry));
            }
        }

        // ---- reading ----

        sealed class Reader
        {
            readonly byte[] m_Data;
            readonly WireLimits m_Limits;
            readonly WireSchema m_Schema;
            int m_Position;
            int m_Elements;

            public Reader(byte[] data, WireLimits limits, WireSchema schema)
            {
                m_Data = data;
                m_Limits = limits;
                m_Schema = schema;
            }

            public int Remaining => m_Data.Length - m_Position;

            void Need(int n)
            {
                if (n < 0 || Remaining < n)
                {
                    throw new CommandCodecException($"The command is cut short at byte {m_Position} (needed {n} more).");
                }
            }

            public byte Byte()
            {
                Need(1);
                return m_Data[m_Position++];
            }

            ulong Fixed(int bytes)
            {
                Need(bytes);
                ulong v = 0;
                for (int i = 0; i < bytes; i++)
                {
                    v |= (ulong)m_Data[m_Position++] << (8 * i);
                }

                return v;
            }

            ulong VarU()
            {
                ulong v = 0;
                for (int shift = 0; ; shift += 7)
                {
                    byte b = Byte();
                    if (shift == 63 && b > 1)
                    {
                        throw new CommandCodecException($"A number at byte {m_Position - 1} overflows 64 bits.");
                    }

                    v |= (ulong)(b & 0x7F) << shift;
                    if ((b & 0x80) == 0)
                    {
                        if (b == 0 && shift > 0)
                        {
                            throw new CommandCodecException($"A number at byte {m_Position - 1} is not in its shortest form.");
                        }

                        return v;
                    }
                }
            }

            long VarS()
            {
                ulong u = VarU();
                return (long)(u >> 1) ^ -(long)(u & 1);
            }

            long Ranged(long v, long min, long max, string where)
            {
                if (v < min || v > max)
                {
                    throw new CommandCodecException($"{where}: {v} is out of range.");
                }

                return v;
            }

            public string Name()
            {
                ulong length = VarU();
                if (length == 0 || length > (ulong)m_Limits.MaxTypeNameBytes)
                {
                    throw new CommandCodecException($"A type name of {length} bytes (at most {m_Limits.MaxTypeNameBytes}).");
                }

                return Text((int)length, "a type name");
            }

            string Text(int length, string where)
            {
                Need(length);
                string s;
                try
                {
                    s = s_Utf8.GetString(m_Data, m_Position, length);
                }
                catch (ArgumentException e)
                {
                    throw new CommandCodecException($"{where} is not valid UTF-8.", e);
                }

                m_Position += length;
                return s;
            }

            /// <summary>A collection's count, or -1 for null; refused when it cannot fit the bytes left.</summary>
            int Count(int minBytes, string where)
            {
                ulong raw = VarU();
                if (raw == 0)
                {
                    return -1;
                }

                ulong count = raw - 1;
                if (count > (ulong)m_Limits.MaxCollectionCount)
                {
                    throw new CommandCodecException($"{where} claims {count} elements, more than the {m_Limits.MaxCollectionCount} allowed.");
                }

                int min = Math.Max(0, minBytes);
                if (min > 0 && count > (ulong)(Remaining / min))
                {
                    throw new CommandCodecException($"{where} claims {count} elements, more than the {Remaining} bytes left can hold.");
                }

                m_Elements += (int)count;
                if (m_Elements > m_Limits.MaxTotalElements)
                {
                    throw new CommandCodecException($"The command has more than the {m_Limits.MaxTotalElements} collection elements allowed.");
                }

                return (int)count;
            }

            public object Object(WireShape shape, int depth)
            {
                object obj = WireSchema.Blank(shape.Type);
                Fields(shape, obj, depth, shape.Type.Name);
                return obj;
            }

            void Fields(WireShape shape, object obj, int depth, string where)
            {
                if (shape.Kind == WireKind.Class)
                {
                    m_Schema.Restore(shape, obj); // what the fields that do not travel start as
                }

                foreach (WireField f in shape.Fields)
                {
                    if (f.Sent)
                    {
                        object value = Value(f.Shape, depth + 1, where + "." + f.Name);
                        if (f.Finite && m_Limits.FiniteNumbersOnly && !WireSchema.AllFinite(value))
                        {
                            throw new CommandCodecException($"{where}.{f.Name} holds a NaN or an infinity.");
                        }

                        f.Field.SetValue(obj, value);
                    }
                }
            }

            object Value(WireShape s, int depth, string where)
            {
                if (depth > m_Limits.MaxDepth)
                {
                    throw new CommandCodecException($"{where} nests deeper than {m_Limits.MaxDepth}.");
                }

                switch (s.Kind)
                {
                    case WireKind.Bool:
                        byte b = Byte();
                        if (b > 1)
                        {
                            throw new CommandCodecException($"{where}: {b} is not a bool.");
                        }

                        return b == 1;
                    case WireKind.SByte: return (sbyte)Byte();
                    case WireKind.Byte: return Byte();
                    case WireKind.Int16: return (short)Ranged(VarS(), short.MinValue, short.MaxValue, where);
                    case WireKind.UInt16: return (ushort)Fixed(2);
                    case WireKind.Char: return (char)Fixed(2);
                    case WireKind.Int32: return (int)Ranged(VarS(), int.MinValue, int.MaxValue, where);
                    case WireKind.UInt32:
                        ulong u32 = VarU();
                        if (u32 > uint.MaxValue)
                        {
                            throw new CommandCodecException($"{where}: {u32} is out of range.");
                        }

                        return (uint)u32;
                    case WireKind.Int64: return VarS();
                    case WireKind.UInt64: return VarU();
                    case WireKind.Single:
                        uint fb = (uint)Fixed(4);
                        if ((fb & 0x7F800000u) == 0x7F800000u && (fb & 0x007FFFFFu) != 0 && fb != CanonicalSingleNaN)
                        {
                            throw new CommandCodecException($"{where}: a NaN other than the canonical one.");
                        }

                        return BitConverter.Int32BitsToSingle((int)fb);
                    case WireKind.Double:
                        ulong db = Fixed(8);
                        if ((db & 0x7FF0000000000000ul) == 0x7FF0000000000000ul && (db & 0x000FFFFFFFFFFFFFul) != 0 && db != CanonicalDoubleNaN)
                        {
                            throw new CommandCodecException($"{where}: a NaN other than the canonical one.");
                        }

                        return BitConverter.Int64BitsToDouble((long)db);
                    case WireKind.Decimal:
                        var bits = new int[4];
                        for (int i = 0; i < 4; i++)
                        {
                            bits[i] = (int)(uint)Fixed(4);
                        }

                        try
                        {
                            return new decimal(bits);
                        }
                        catch (ArgumentException e)
                        {
                            throw new CommandCodecException($"{where} is not a decimal.", e);
                        }

                    case WireKind.String: return String(where);
                    case WireKind.Enum: return Enum.ToObject(s.Type, Value(s.Element, depth, where));
                    case WireKind.Nullable:
                        byte has = Byte();
                        if (has > 1)
                        {
                            throw new CommandCodecException($"{where}: {has} is not a null flag.");
                        }

                        return has == 0 ? null : Value(s.Element, depth + 1, where);
                    case WireKind.Array: return Array(s, depth, where);
                    case WireKind.List:
                    case WireKind.Sequence:
                    case WireKind.HashSet:
                        return Collection(s, depth, where);
                    case WireKind.Dictionary:
                    case WireKind.Map:
                        return Map(s, depth, where);
                    case WireKind.Struct:
                        object boxed = WireSchema.Blank(s.Type);
                        Fields(s, boxed, depth, where);
                        return boxed;
                    case WireKind.Class:
                        byte present = Byte();
                        if (present > 1)
                        {
                            throw new CommandCodecException($"{where}: {present} is not a null flag.");
                        }

                        if (present == 0)
                        {
                            return null;
                        }

                        object obj = WireSchema.Blank(s.Type);
                        Fields(s, obj, depth, where);
                        return obj;
                    case WireKind.Polymorphic:
                        if (Remaining > 0 && m_Data[m_Position] == 0)
                        {
                            m_Position++;
                            return null;
                        }

                        string name = Name();
                        Type type = null;
                        foreach (Type t in s.m_Allowed)
                        {
                            if (WireSchema.NameOf(t) == name)
                            {
                                type = t;
                                break;
                            }
                        }

                        if (type == null)
                        {
                            throw new CommandCodecException($"{where} may not hold a \"{Clip(name)}\".");
                        }

                        object value = WireSchema.Blank(type);
                        Fields(m_Schema.ExactClass(type), value, depth, where);
                        return value;
                    default:
                        throw new CommandCodecException($"{where} cannot be received: {s.Reason}.");
                }
            }

            string String(string where)
            {
                ulong raw = VarU();
                if (raw == 0)
                {
                    return null;
                }

                ulong length = raw - 1;
                if (length > (ulong)m_Limits.MaxStringBytes)
                {
                    throw new CommandCodecException($"{where} claims {length} bytes of text, more than the {m_Limits.MaxStringBytes} allowed.");
                }

                return Text((int)length, where);
            }

            object Array(WireShape s, int depth, string where)
            {
                int count = Count(s.Element.MinBytes, where);
                if (count < 0)
                {
                    return null;
                }

                System.Array array = System.Array.CreateInstance(s.Element.Type, count);
                for (int i = 0; i < count; i++)
                {
                    array.SetValue(Value(s.Element, depth + 1, where), i);
                }

                return array;
            }

            object Collection(WireShape s, int depth, string where)
            {
                int count = Count(s.Element.MinBytes, where);
                if (count < 0)
                {
                    return null;
                }

                Type concrete = s.Kind == WireKind.HashSet ? s.Type : typeof(List<>).MakeGenericType(s.Element.Type);
                object collection = Activator.CreateInstance(concrete);
                if (s.Kind == WireKind.HashSet)
                {
                    var add = concrete.GetMethod("Add");
                    var args = new object[1];
                    for (int i = 0; i < count; i++)
                    {
                        args[0] = Value(s.Element, depth + 1, where);
                        if (!(bool)add.Invoke(collection, args))
                        {
                            throw new CommandCodecException($"{where} has the same element twice.");
                        }
                    }

                    return collection;
                }

                var list = (IList)collection;
                for (int i = 0; i < count; i++)
                {
                    list.Add(Value(s.Element, depth + 1, where));
                }

                return list;
            }

            object Map(WireShape s, int depth, string where)
            {
                int count = Count(s.Key.MinBytes + s.Element.MinBytes, where);
                if (count < 0)
                {
                    return null;
                }

                var dictionary = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(s.Key.Type, s.Element.Type));
                for (int i = 0; i < count; i++)
                {
                    object key = Value(s.Key, depth + 1, where + " key");
                    if (key == null)
                    {
                        throw new CommandCodecException($"{where} has a null key.");
                    }

                    if (dictionary.Contains(key))
                    {
                        throw new CommandCodecException($"{where} has the same key twice.");
                    }

                    dictionary.Add(key, Value(s.Element, depth + 1, where));
                }

                return dictionary;
            }
        }
    }
}
