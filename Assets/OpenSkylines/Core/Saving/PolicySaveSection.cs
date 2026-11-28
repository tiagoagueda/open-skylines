using OpenSkylines.Core.Politics.Policies;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The policies in force (issue #318, <see cref="PolicyBook.Write"/>): each policy's id,
    /// district, value and the day it was enacted, then the modal filters low-traffic
    /// neighbourhoods put up. The definitions are not written: they come from the loaded
    /// packages, so a policy no package defines any more is dropped with a warning. A save
    /// without it has none in force.
    /// </summary>
    [SaveSection]
    public sealed class PolicySaveSection : SaveSection
    {
        public override string Id => "politics.policies";
        public override int Version => PolicyBook.SaveVersion;

        // After the districts (5) and the asset dates (25) it may have set.
        public override int Order => 26;

        public override void Write(SaveWriter w) => PolicySession.Book.Write(w.Out);

        public override void Read(SaveReader r) =>
            PolicySession.Book.Read(r.In, r.Version, PolicySession.Catalog.Contains, r.Warnings);

        public override void ReadMissing(SaveReader r) => PolicySession.Book.Clear();
    }
}
