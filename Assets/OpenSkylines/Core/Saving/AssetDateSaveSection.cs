using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The asset date overrides that are game state: the scenario's
    /// <c>asset_dates</c> and those of policies in force
    /// (<see cref="AssetDateOverrides.WriteSaved"/>), in deciding order. The
    /// packages', the cheat's and the achievements' are not written: they
    /// follow from the loaded packages and the game's setup (<c>core.game</c>,
    /// read before). A save without it has none.
    /// </summary>
    [SaveSection]
    public sealed class AssetDateSaveSection : SaveSection
    {
        public override string Id => "assets.dates";
        public override int Version => AssetDateOverrides.SaveVersion;
        public override int Order => 25;

        public override void Write(SaveWriter w) => AssetDateOverrides.Game.WriteSaved(w.Out);

        public override void Read(SaveReader r) => AssetDateOverrides.Game.ReadSaved(r.In, r.Version, r.Warnings);

        public override void ReadMissing(SaveReader r) => AssetDateOverrides.Game.ClearSaved();
    }
}
