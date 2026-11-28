using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// Private schools, clinics and security firms (issue #298): who
    /// subscribes to which, the clients they buy for today and the days they
    /// were served this month and last (<see cref="PrivateServiceUse.Write"/>).
    /// The firms themselves are the economy's (<c>economy.world</c>). A save
    /// without it opens with no subscribers; they take the services up again
    /// the next morning and get the effects after a month.
    /// </summary>
    [SaveSection]
    public sealed class PrivateServicesSaveSection : SaveSection
    {
        public override string Id => "economy.private-services";
        public override int Version => 1;

        /// <summary>Right after the economy it belongs to.</summary>
        public override int Order => 401;

        public override void Write(SaveWriter writer)
        {
            EconomyWorld world = EconomySession.Current;
            writer.Out.Write(world != null);
            if (world != null) world.PrivateUse.Write(writer.Out, world.Catalog);
        }

        public override void Read(SaveReader reader)
        {
            if (!reader.In.ReadBoolean()) return;
            EconomyWorld world = EconomySession.Current;
            if (world != null) world.PrivateUse.Read(reader.In, world.Catalog);
            else new PrivateServiceUse().Read(reader.In, EconomySession.Catalog ?? new GoodsCatalog());
        }

        public override void ReadMissing(SaveReader reader) => EconomySession.Current?.PrivateUse.Clear();
    }
}
