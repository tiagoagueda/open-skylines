using System;
using System.Buffers.Binary;
using System.Text;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>
    /// A fast 64-bit hash for the multiplayer state check (#372): eight bytes
    /// per step (a multiply-rotate mix after xxHash64), several times faster
    /// than the byte-wise FNV-1a of save files, with a final avalanche. Not
    /// cryptographic: it catches accidental divergence, not a cheater.
    /// The same bytes give the same hash on every machine (little-endian).
    /// </summary>
    public static class StateDigest
    {
        public const ulong Seed = 0x27D4EB2F165667C5UL;
        const ulong P1 = 0x9E3779B185EBCA87UL;
        const ulong P2 = 0xC2B2AE3D27D4EB4FUL;
        const ulong P3 = 0x165667B19E3779F9UL;
        const ulong P4 = 0x85EBCA77C2B2AE63UL;

        static ulong Rotl(ulong x, int r) => (x << r) | (x >> (64 - r));

        static ulong Round(ulong h, ulong k)
        {
            k *= P2;
            k = Rotl(k, 31);
            k *= P1;
            h ^= k;
            return Rotl(h, 27) * P1 + P4;
        }

        public static ulong Add(ulong h, ReadOnlySpan<byte> data)
        {
            int i = 0;
            int n = data.Length;
            for (; i + 8 <= n; i += 8)
            {
                h = Round(h, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i, 8)));
            }

            for (; i < n; i++)
            {
                h ^= data[i] * P3;
                h = Rotl(h, 11) * P1;
            }

            return Round(h, (ulong)n);
        }

        public static ulong Add(ulong h, byte[] data) => Add(h, data == null ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>(data));

        public static ulong Add(ulong h, ulong value) => Round(h, value);

        public static ulong Add(ulong h, string text) => Add(h, Encoding.UTF8.GetBytes(text ?? ""));

        /// <summary>Mixes the last bits in; call once on the running value.</summary>
        public static ulong Finish(ulong h)
        {
            h ^= h >> 33;
            h *= P2;
            h ^= h >> 29;
            h *= P3;
            h ^= h >> 32;
            return h;
        }

        public static ulong Hash(byte[] data) => Finish(Add(Seed, data));

        public static string Hex(ulong h) => h.ToString("x16");
    }
}
