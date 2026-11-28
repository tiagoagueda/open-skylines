using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The national assets god mode bought or sold (issue #330,
    /// <see cref="NationalAssets.Write"/>): each asset key no longer held as
    /// the ruleset says with its holder, the state's and the city's proceeds
    /// and the latest deals. Read early, before the systems that price the
    /// roads and services by owner. A save without it opens with every asset
    /// as the ruleset says.
    /// </summary>
    [SaveSection]
    public sealed class NationalAssetsSaveSection : SaveSection
    {
        public override string Id => "politics.national-assets";
        public override int Version => 1;
        public override int Order => 9;

        public override void Write(SaveWriter w) => NationalAssets.Current.Write(w.Out);

        public override void Read(SaveReader r) => NationalAssets.Current = NationalAssets.Read(r.In);

        public override void ReadMissing(SaveReader reader) => NationalAssets.Reset();
    }
}
