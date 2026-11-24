using System.Collections.Generic;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>
    /// Railway presets as cross-sections, so railways are laid, drawn, joined
    /// and saved with the same segments, junctions, bridges and tunnels as
    /// roads, as their own network (<see cref="TrackNetwork.Rail"/>): each
    /// track a <see cref="LaneType.Rail"/> lane its width wide (track centres
    /// apart), each cess or interspace a ballast strip nobody uses.
    /// </summary>
    public static class RailSections
    {
        /// <summary>Preset id of a gauge changer.</summary>
        public const string GaugeChangerId = "core.rail.gauge-changer";

        /// <summary>What a gauge changer costs to build, per metre of its length (a 100 m installation about €25 million), and its line speed.</summary>
        public const long GaugeChangerCentsPerMetre = 25_000_000;
        public const float GaugeChangerSpeed = 15f / 3.6f;

        /// <summary>
        /// A gauge changer: a short double track where variable-gauge trains
        /// (Spain's high-speed trains between standard-gauge high-speed lines
        /// and Iberian-gauge main lines) change their wheels from one gauge to
        /// the other at walking pace. Railway track of different gauges joins
        /// only through one; other trains cannot pass. Unelectrified: trains
        /// coast through. Laid like any railway, a few dozen metres long.
        /// </summary>
        public static CrossSection GaugeChanger() => new CrossSection(GaugeChangerId, Localization.Translations.Mark("Gauge changer"), RoadClass.Rural, GaugeChangerSpeed, new[]
        {
            new LaneSpec(LaneType.Buffer, LaneDirection.Both, 2f, Surface.Concrete),
            new LaneSpec(LaneType.Rail, LaneDirection.Backward, 4.5f, Surface.Concrete),
            new LaneSpec(LaneType.Rail, LaneDirection.Forward, 4.5f, Surface.Concrete),
            new LaneSpec(LaneType.Buffer, LaneDirection.Both, 2f, Surface.Concrete),
        })
        {
            TrackGaugeMm = 1435,
        };

        /// <summary>
        /// Whether two sections may not meet on the level: a high-speed line, a
        /// metro or a third-rail line crossing a road or tram track
        /// (<see cref="RailCrossSection.AllowsLevelCrossings"/>). They must pass
        /// over or under each other instead.
        /// </summary>
        public static bool LevelCrossingForbidden(CrossSection a, CrossSection b)
        {
            if (a == null || b == null || a.Network == b.Network) return false;
            RailCrossSection rail = RailOf(a.Network == TrackNetwork.Rail ? a : b.Network == TrackNetwork.Rail ? b : null);
            return rail != null && !rail.AllowsLevelCrossings;
        }

        /// <summary>The railway preset a railway section was made from, or null for anything else.</summary>
        public static RailCrossSection RailOf(CrossSection section) =>
            section == null || section.Network != TrackNetwork.Rail || string.IsNullOrEmpty(section.Id) ? null : RailPresets.Get(section.Id);

        /// <summary>A section holding only another's pipes and cables (to price them apart from a railway's track).</summary>
        public static CrossSection WithModulesOf(this CrossSection empty, CrossSection from)
        {
            empty.Modules.AddRange(from.Modules);
            empty.SpeedLimit = from.SpeedLimit;
            return empty;
        }

        public static CrossSection FromRail(RailCrossSection rail)
        {
            var lanes = new List<LaneSpec>();
            foreach (RailStrip strip in rail.Strips)
            {
                lanes.Add(strip.IsTrack
                    ? new LaneSpec(LaneType.Rail, strip.Direction switch
                    {
                        TrackDirection.Forward => LaneDirection.Forward,
                        TrackDirection.Backward => LaneDirection.Backward,
                        // A single or reversible track: one way for now, until trains run both ways on one track.
                        _ => LaneDirection.Forward,
                    }, strip.Width, Surface.Ballast)
                    : new LaneSpec(LaneType.Buffer, LaneDirection.Both, strip.Width, Surface.Ballast));
            }

            var section = new CrossSection(rail.Id, rail.Name, RoadClass.Rural, rail.SpeedLimit, lanes)
            {
                TrackGaugeMm = rail.GaugeMm,
                Overhead = rail.Electrification switch
                {
                    Electrification.Overhead => OverheadWires.RailCatenary,
                    Electrification.ThirdRail => OverheadWires.ThirdRail,
                    _ => OverheadWires.None,
                },
            };
            return section;
        }
    }
}
