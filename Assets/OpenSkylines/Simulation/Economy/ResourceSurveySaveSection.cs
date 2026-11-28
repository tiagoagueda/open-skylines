using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// The resource surveys under way (issue #133, <see cref="ResourceSurveys.Write"/>):
    /// each one's method, disc, start day, days, cost and how many cells it
    /// has done. What surveys found is the saved number layers
    /// <c>resource-survey-*</c> and <c>resource-uncertainty-*</c> in
    /// <c>core.number-layers</c>. A save without this section has no surveys
    /// under way.
    /// </summary>
    [SaveSection]
    public sealed class ResourceSurveySaveSection : SaveSection
    {
        public override string Id => "geology.surveys";
        public override int Version => 1;

        /// <summary>After the map and the number layers it records into.</summary>
        public override int Order => 171;

        public override void Write(SaveWriter w) => ResourceSurveySession.Current.Write(w.Out);

        public override void Read(SaveReader r) => ResourceSurveySession.Set(ResourceSurveys.Read(r.In));

        public override void ReadMissing(SaveReader r) => ResourceSurveySession.Reset();
    }
}
