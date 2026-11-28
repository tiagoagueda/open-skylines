using System.IO;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Who holds which office (<see cref="GovernanceState.Write"/>). Like
    /// politics, a load keeps the bytes until the game's first tick, when
    /// <see cref="GovernanceSystem"/> rebuilds the government under the
    /// loaded ruleset's hierarchy. Offices the hierarchy no longer has are dropped.
    /// </summary>
    [SaveSection]
    public sealed class GovernanceSaveSection : SaveSection
    {
        public override string Id => "governance";

        // Up to 4 the governed municipality's government alone; 5 adds the neighbours' own (issue #442).
        public override int Version => GovernanceSession.SaveVersion;

        public override int Order => 510;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            GovernanceState state = GovernanceSession.Current;
            if (state != null)
            {
                o.Write(true);
                state.Write(o);
                GovernanceSession.WriteMunicipalities(o);
            }
            else if (GovernanceSession.PendingLoad != null)
            {
                o.Write(true);
                o.Write(GovernanceSession.PendingLoad);
            }
            else
            {
                o.Write(false);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            GovernanceSession.PendingLoad = null;
            if (!i.ReadBoolean())
            {
                return;
            }

            using var copy = new MemoryStream();
            i.BaseStream.CopyTo(copy);
            GovernanceSession.PendingLoad = copy.ToArray();
        }

        public override void ReadMissing(SaveReader r) => GovernanceSession.PendingLoad = null;
    }
}
