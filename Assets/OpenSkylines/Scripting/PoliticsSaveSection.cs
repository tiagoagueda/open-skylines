using System.IO;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Politics in saved games: parties, seats, the coalition, proposals,
    /// promises, elections, the news and households' opinions
    /// (<see cref="PoliticsWorld.Write"/>). Politics lives outside ECS, so the
    /// section owns no entities. A load keeps the bytes until the game's
    /// first tick, when <see cref="PoliticsSystem"/> rebuilds politics under
    /// the loaded ruleset.
    /// </summary>
    [SaveSection]
    public sealed class PoliticsSaveSection : SaveSection
    {
        public override string Id => "politics";

        // The section's layout is the model's; bump both together.
        public override int Version => PoliticsWorld.SaveVersion;

        public override int Order => 500;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            PoliticsWorld world = PoliticsSession.Current;
            if (world != null)
            {
                o.Write(true);
                world.Write(o);
            }
            else if (PoliticsSession.PendingLoad != null)
            {
                // Loaded but not yet rebuilt (saved before the first tick): the same bytes again.
                o.Write(true);
                o.Write(PoliticsSession.PendingLoad);
            }
            else
            {
                // No ruleset in force, or saved before politics began: it starts fresh on load.
                o.Write(false);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            PoliticsSession.PendingLoad = null;
            if (!i.ReadBoolean())
            {
                return;
            }

            using var copy = new MemoryStream();
            i.BaseStream.CopyTo(copy);
            PoliticsSession.PendingLoad = copy.ToArray();
        }

        public override void ReadMissing(SaveReader r) => PoliticsSession.PendingLoad = null;
    }
}
