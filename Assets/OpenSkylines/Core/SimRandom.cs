using Unity.Mathematics;

namespace OpenSkylines.Core
{
    /// <summary>
    /// Deterministic random streams. Each system asks for its own stream per tick,
    /// derived from the world seed, a fixed per-system id and the tick number, so
    /// the result never depends on update order or frame rate.
    /// </summary>
    public static class SimRandom
    {
        /// <summary>
        /// Returns a random generator unique to (worldSeed, streamId, tick).
        /// Give every system a constant streamId and never reuse one.
        /// </summary>
        public static Random ForTick(uint worldSeed, uint streamId, ulong tick)
        {
            uint hash = math.hash(new uint4(worldSeed, streamId, (uint)tick, (uint)(tick >> 32)));
            // Unity.Mathematics.Random rejects a zero state.
            return new Random(hash == 0u ? 0x6E624EB7u : hash);
        }

        /// <summary>
        /// Returns a generator for one entity within a tick, for parallel jobs where
        /// each entity needs its own stream (pass the entity index or a stable id).
        /// </summary>
        public static Random ForEntity(uint worldSeed, uint streamId, ulong tick, int entityKey)
        {
            uint hash = math.hash(new uint4(worldSeed ^ (uint)entityKey, streamId, (uint)tick, (uint)(tick >> 32)));
            return new Random(hash == 0u ? 0x6E624EB7u : hash);
        }

        /// <summary>
        /// Returns a generator for one thing (a person, a household, a trip) in
        /// one period (a day, a month). For slow calendar systems that draw once
        /// per period, where the key is a stable 64-bit id rather than an index.
        /// </summary>
        public static Random ForKey(uint worldSeed, uint streamId, long period, ulong key)
        {
            uint a = math.hash(new uint4(worldSeed, streamId, (uint)period, (uint)((ulong)period >> 32)));
            uint hash = math.hash(new uint4(a, (uint)key, (uint)(key >> 32), 0x9E3779B9u));
            return new Random(hash == 0u ? 0x6E624EB7u : hash);
        }
    }
}
