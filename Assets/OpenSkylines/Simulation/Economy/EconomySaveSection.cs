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

    /// <summary>
    /// The municipality's fiscal standing (issue #306): how long it has been
    /// overdrawn and over the debt limit, whether it is insolvent or under the
    /// state's recovery programme, and the last bankruptcy
    /// (<see cref="MunicipalBudget.WriteStanding"/>). The restructuring loan
    /// itself is one of the budget's loans (<c>economy.world</c>). A save
    /// without it opens sound, with nothing counted.
    /// </summary>
    [SaveSection]
    public sealed class BankruptcySaveSection : SaveSection
    {
        public override string Id => "economy.bankruptcy";
        public override int Version => 1;

        /// <summary>After the economy whose budget it belongs to.</summary>
        public override int Order => 402;

        public override void Write(SaveWriter writer)
        {
            EconomyWorld world = EconomySession.Current;
            writer.Out.Write(world != null);
            world?.Budget.WriteStanding(writer.Out);
        }

        public override void Read(SaveReader reader)
        {
            if (!reader.In.ReadBoolean()) return;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null) budget.ReadStanding(reader.In);
            else new MunicipalBudget(new FixedFiscalRules(), 0).ReadStanding(reader.In); // read past it
        }

        public override void ReadMissing(SaveReader reader) => EconomySession.Current?.Budget.ResetStanding();
    }
}
