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
    }
}
