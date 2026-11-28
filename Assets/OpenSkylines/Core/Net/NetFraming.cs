using System;

namespace OpenSkylines.Core.Net
{
    /// <summary>
    /// How messages travel on a stream: each frame is a 4-byte little-endian
    /// length followed by that many payload bytes. A length of zero is a
    /// keepalive (the four bytes alone, never delivered); a length above the
    /// limit is refused, and the connection that sent it is closed.
    /// See docs/MULTIPLAYER.md, "Transport".
    /// </summary>
    public static class NetFrames
    {
        public const int HeaderBytes = 4;

        /// <summary>A keepalive: a frame of length zero, sent by the transport when a link is idle.</summary>
        public static readonly byte[] Keepalive = new byte[HeaderBytes];

        /// <summary>The largest payload of one frame (1 MiB). Bigger data (a save) goes in chunks.</summary>
        public const int DefaultMaxFrameBytes = 1 << 20;

        /// <summary>The header and payload of one frame, ready to write to a stream.</summary>
        public static byte[] Encode(byte[] payload, int maxFrameBytes = DefaultMaxFrameBytes)
        {
            Check(payload, maxFrameBytes);
            var frame = new byte[HeaderBytes + payload.Length];
            int n = payload.Length;
            frame[0] = (byte)n;
            frame[1] = (byte)(n >> 8);
            frame[2] = (byte)(n >> 16);
            frame[3] = (byte)(n >> 24);
            Buffer.BlockCopy(payload, 0, frame, HeaderBytes, n);
            return frame;
        }

        /// <summary>Throws when <paramref name="payload"/> cannot be sent as one frame (a bug of the sender, not network input).</summary>
        public static void Check(byte[] payload, int maxFrameBytes)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            if (payload.Length == 0 || payload.Length > maxFrameBytes)
            {
                throw new ArgumentException($"A frame carries 1 to {maxFrameBytes} bytes, not {payload.Length}.", nameof(payload));
            }
        }
    }

    /// <summary>
    /// Cuts a byte stream back into frames. Feed it whatever arrived; it hands
    /// each complete payload to the callback. After a bad header it stops for
    /// good and <see cref="Error"/> says why. Not thread-safe: one per stream.
    /// </summary>
    public sealed class NetFrameReader
    {
        readonly int m_MaxFrameBytes;
        readonly byte[] m_Header = new byte[NetFrames.HeaderBytes];
        int m_HeaderFill;
        byte[] m_Body;
        int m_BodyFill;

        public NetFrameReader(int maxFrameBytes = NetFrames.DefaultMaxFrameBytes)
        {
            m_MaxFrameBytes = maxFrameBytes;
        }

        /// <summary>Why the stream was refused; null while it is fine.</summary>
        public string Error { get; private set; }

        /// <summary>Takes <paramref name="count"/> bytes; false (and <see cref="Error"/>) when the stream is malformed.</summary>
        public bool Push(byte[] data, int offset, int count, Action<byte[]> onFrame)
        {
            if (Error != null)
            {
                return false;
            }

            int end = offset + count;
            while (offset < end)
            {
                if (m_Body == null)
                {
                    int take = Math.Min(NetFrames.HeaderBytes - m_HeaderFill, end - offset);
                    Buffer.BlockCopy(data, offset, m_Header, m_HeaderFill, take);
                    m_HeaderFill += take;
                    offset += take;
                    if (m_HeaderFill < NetFrames.HeaderBytes)
                    {
                        break;
                    }

                    uint length = m_Header[0] | (uint)m_Header[1] << 8 | (uint)m_Header[2] << 16 | (uint)m_Header[3] << 24;
                    m_HeaderFill = 0;
                    if (length == 0)
                    {
                        continue; // a keepalive: nothing to deliver
                    }

                    if (length > (uint)m_MaxFrameBytes)
                    {
                        Error = $"frame of {length} bytes refused (limit {m_MaxFrameBytes})";
                        return false;
                    }

                    m_Body = new byte[length];
                    m_BodyFill = 0;
                }

                int part = Math.Min(m_Body.Length - m_BodyFill, end - offset);
                Buffer.BlockCopy(data, offset, m_Body, m_BodyFill, part);
                m_BodyFill += part;
                offset += part;
                if (m_BodyFill == m_Body.Length)
                {
                    byte[] frame = m_Body;
                    m_Body = null;
                    onFrame(frame);
                }
            }

            return true;
        }
    }
}
