using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// The economy in saved games: firms, regions, labour, shipments, the
    /// budget and the stand-ins' state, all from <see cref="EconomyWorld.Write"/>.
    /// The economy lives outside ECS, so it owns no entities.
    /// </summary>
    [SaveSection]
    public sealed class EconomySaveSection : SaveSection
    {
        public override string Id => "economy.world";
        public override int Version => 1;

        // After the map, clock, game and roads; before systems that read the economy.
        public override int Order => 400;

        public override void Write(SaveWriter writer)
        {
            EconomyWorld world = EconomySession.Current;
            writer.Out.Write(world != null);
            if (world == null)
            {
                return;
            }

            writer.Out.Write(world.Seed);
            world.Write(writer.Out);
        }

        public override void Read(SaveReader reader)
        {
            if (!reader.In.ReadBoolean())
            {
                return;
            }

            uint seed = reader.In.ReadUInt32();
            EconomySession.Load(seed, reader.In);
        }
    }
}
