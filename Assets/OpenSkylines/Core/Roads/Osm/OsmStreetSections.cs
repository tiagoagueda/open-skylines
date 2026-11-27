using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads.Osm
{
    /// <summary>
    /// Turns imported street profiles into the game's cross-sections. Streets
    /// with the same lanes share one cross-section, so a city of thousands of
    /// ways makes a few dozen.
    /// </summary>
    public sealed class OsmStreetSections
    {
        /// <summary>Preset id the imported streets carry: not a preset, but it tells the UI where they came from.</summary>
        public const string Id = "osm.street";

        readonly Dictionary<string, CrossSection> m_Made = new Dictionary<string, CrossSection>();

        /// <summary>The cross-section of a profile; already laid out for its traffic side, so it is not mirrored again.</summary>
        public CrossSection For(OsmStreetProfile profile)
        {
            string key = profile.ToString();
            if (m_Made.TryGetValue(key, out CrossSection made)) return made;
            made = Make(profile);
            m_Made[key] = made;
            return made;
        }

        public static CrossSection Make(OsmStreetProfile profile)
        {
            var lanes = new List<LaneSpec>(profile.Lanes.Count);
            foreach (OsmLane lane in profile.Lanes)
            {
                lanes.Add(new LaneSpec(lane.Type, lane.Direction, lane.Width, lane.Surface, lane.Turns));
            }

            return new CrossSection(Id, Translations.Mark("Street from OpenStreetMap"), profile.Class, profile.SpeedLimit, lanes);
        }
    }
}
