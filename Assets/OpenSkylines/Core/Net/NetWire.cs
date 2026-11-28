using System;
using System.Text;

namespace OpenSkylines.Core.Net
{
    /// <summary>A message from the network that breaks the protocol: wrong kind, out of bounds, truncated, trailing bytes.</summary>
    public sealed class NetProtocolException : Exception
    {
        public NetProtocolException(string message) : base(message)
        {
        }
    }

    /// <summary>The bounds every message is read against. Network input is untrusted: nothing bigger is accepted.</summary>
    public static class NetLimits
    {
        public const int MaxNameBytes = 96;
        public const int MaxVersionBytes = 64;
        public const int MaxTextBytes = 512;
        public const int MaxAddressBytes = 300;
        public const int MaxTokenBytes = 32;
        public const int MaxDigestBytes = 64 * 1024;
        public const int MaxGameSettingsBytes = 64 * 1024;
        public const int MaxLobbyBytes = 512 * 1024;
        public const int MaxSnapshotChunkBytes = 256 * 1024;

        /// <summary>The largest save a joiner accepts (512 MiB).</summary>
        public const int MaxSnapshotBytes = 512 * 1024 * 1024;

        /// <summary>One encoded command (512 KiB).</summary>
        public const int MaxCommandBytes = 512 * 1024;

        /// <summary>Commands in one message (a player's input for a turn, a server's turn, a client's batch).</summary>
        public const int MaxCommandsPerMessage = 1024;

        /// <summary>The command bytes of one message; leaves room under the frame limit for the rest.</summary>
        public const int MaxCommandBytesPerMessage = 768 * 1024;

        /// <summary>Player numbers are 0 to 15, as in the lobby (<c>LobbyState.MaxPlayers</c>).</summary>
        public const int MaxPlayers = 16;
        public const int MaxControls = 64;
    }

    /// <summary>Little-endian binary writer for messages.</summary>
    public sealed class NetWriter
    {
        byte[] m_Buffer;
        int m_Length;

        public NetWriter(int capacity = 64)
        {
            m_Buffer = new byte[Math.Max(16, capacity)];
        }

        public int Length => m_Length;

        void Ensure(int extra)
        {
            if (m_Length + extra <= m_Buffer.Length)
            {
                return;
            }

            int size = m_Buffer.Length;
            while (size < m_Length + extra)
            {
                size *= 2;
            }

            Array.Resize(ref m_Buffer, size);
        }

        public void U8(byte v)
        {
            Ensure(1);
            m_Buffer[m_Length++] = v;
        }

        public void Bool(bool v) => U8(v ? (byte)1 : (byte)0);

        public void U16(ushort v)
        {
            Ensure(2);
            m_Buffer[m_Length++] = (byte)v;
            m_Buffer[m_Length++] = (byte)(v >> 8);
        }

        public void I32(int v) => U32((uint)v);

        public void U32(uint v)
        {
            Ensure(4);
            for (int i = 0; i < 4; i++)
            {
                m_Buffer[m_Length++] = (byte)(v >> (8 * i));
            }
        }

        public void I64(long v) => U64((ulong)v);

        public void U64(ulong v)
        {
            Ensure(8);
            for (int i = 0; i < 8; i++)
            {
                m_Buffer[m_Length++] = (byte)(v >> (8 * i));
            }
        }

        /// <summary>A length-prefixed byte array (null writes as empty). Throws when longer than <paramref name="max"/>: a bug of the sender.</summary>
        public void Bytes(byte[] v, int max)
        {
            int n = v?.Length ?? 0;
            if (n > max)
            {
                throw new ArgumentException($"{n} bytes, more than the {max} allowed");
            }

            I32(n);
            if (n > 0)
            {
                Ensure(n);
                Buffer.BlockCopy(v, 0, m_Buffer, m_Length, n);
                m_Length += n;
            }
        }

        /// <summary>A UTF-8 string with a 16-bit byte length (null writes as empty).</summary>
        public void String(string v, int maxBytes)
        {
            byte[] b = Encoding.UTF8.GetBytes(v ?? "");
            if (b.Length > maxBytes)
            {
                throw new ArgumentException($"text of {b.Length} bytes, more than the {maxBytes} allowed");
            }

            U16((ushort)b.Length);
            Ensure(b.Length);
            Buffer.BlockCopy(b, 0, m_Buffer, m_Length, b.Length);
            m_Length += b.Length;
        }

        public void Count(int n, int max)
        {
            if (n < 0 || n > max)
            {
                throw new ArgumentException($"{n} items, more than the {max} allowed");
            }

            U16((ushort)n);
        }

        public byte[] ToArray()
        {
            var a = new byte[m_Length];
            Buffer.BlockCopy(m_Buffer, 0, a, 0, m_Length);
            return a;
        }
    }

    /// <summary>Reads what <see cref="NetWriter"/> wrote, checking every bound; throws <see cref="NetProtocolException"/> on anything wrong.</summary>
    public sealed class NetReader
    {
        readonly byte[] m_Data;
        int m_Position;

        public NetReader(byte[] data, int offset = 0)
        {
            m_Data = data ?? throw new ArgumentNullException(nameof(data));
            m_Position = offset;
        }

        public int Remaining => m_Data.Length - m_Position;

        void Need(int n)
        {
            if (n < 0 || n > Remaining)
            {
                throw new NetProtocolException("message truncated");
            }
        }

        public byte U8()
        {
            Need(1);
            return m_Data[m_Position++];
        }

        public bool Bool()
        {
            byte b = U8();
            if (b > 1)
            {
                throw new NetProtocolException("bad boolean");
            }

            return b == 1;
        }

        public ushort U16()
        {
            Need(2);
            int v = m_Data[m_Position] | m_Data[m_Position + 1] << 8;
            m_Position += 2;
            return (ushort)v;
        }

        public uint U32()
        {
            Need(4);
            uint v = 0;
            for (int i = 0; i < 4; i++)
            {
                v |= (uint)m_Data[m_Position++] << (8 * i);
            }

            return v;
        }

        public int I32() => (int)U32();

        public ulong U64()
        {
            Need(8);
            ulong v = 0;
            for (int i = 0; i < 8; i++)
            {
                v |= (ulong)m_Data[m_Position++] << (8 * i);
            }

            return v;
        }

        public long I64() => (long)U64();

        public byte[] Bytes(int max)
        {
            int n = I32();
            if (n < 0 || n > max)
            {
                throw new NetProtocolException($"field of {n} bytes refused (limit {max})");
            }

            Need(n);
            var b = new byte[n];
            Buffer.BlockCopy(m_Data, m_Position, b, 0, n);
            m_Position += n;
            return b;
        }

        public string String(int maxBytes)
        {
            int n = U16();
            if (n > maxBytes)
            {
                throw new NetProtocolException($"text of {n} bytes refused (limit {maxBytes})");
            }

            Need(n);
            string s = Encoding.UTF8.GetString(m_Data, m_Position, n);
            m_Position += n;
            return s;
        }

        public int Count(int max)
        {
            int n = U16();
            if (n > max)
            {
                throw new NetProtocolException($"{n} items refused (limit {max})");
            }

            return n;
        }

        /// <summary>A value of an enum stored as a byte, refused unless it is below <paramref name="count"/>.</summary>
        public byte Enum(int count)
        {
            byte b = U8();
            if (b >= count)
            {
                throw new NetProtocolException("unknown value " + b);
            }

            return b;
        }

        public void End()
        {
            if (Remaining != 0)
            {
                throw new NetProtocolException($"{Remaining} unexpected bytes after the message");
            }
        }
    }
}
