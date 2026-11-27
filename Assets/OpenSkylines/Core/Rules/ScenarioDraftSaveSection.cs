using System.IO;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Core.Rules
{
    /// <summary>
    /// The scenario the scenario editor is making (<see cref="ScenarioDraft.Current"/>):
    /// its start, objectives and unlocks, so a scenario being made can be
    /// saved with its city and carried on later. Not simulation state: the
    /// game never reads it while playing. A save without it (any game, or an
    /// editor save from before the editor had these panels) opens with no
    /// draft; the editor then starts one from the game's setup.
    /// </summary>
    [SaveSection]
    public sealed class ScenarioDraftSaveSection : SaveSection
    {
        public override string Id => "rules.scenario-draft";

        // The layout is ScenarioDraft's: its SaveVersion.
        public override int Version => ScenarioDraft.SaveVersion;

        public override int Order => 555;

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            ScenarioDraft draft = ScenarioDraft.Current;
            o.Write(draft != null);
            draft?.Write(o);
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            ScenarioDraft.Current = i.ReadBoolean() ? ScenarioDraft.Read(i, r.Version) : null;
        }

        public override void ReadMissing(SaveReader r) => ScenarioDraft.Current = null;
    }
}
