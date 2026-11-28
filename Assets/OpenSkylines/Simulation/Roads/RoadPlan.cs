using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Underground;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// What building a road would do, worked out without changing anything:
    /// whether it is allowed, its height profile, where it needs earthworks or
    /// a viaduct, which roads it joins or passes over, and the price. The road
    /// tool shows it as the preview; <see cref="RoadNetworkEditor.BuildRoad(Unity.Entities.EntityManager, Bezier3, Core.Roads.Lanes.CrossSection, RoadVerticalMode, TerraformContext, out TerraformResult, out RoadGrading.StructureResult)"/>
    /// refuses a road whose plan is not valid.
    /// </summary>
    public sealed class RoadPlan
    {
        public enum Problem
        {
            None,

            /// <summary>Shorter than <see cref="RoadSpec.MinSegmentLength"/>, or both ends on the same junction.</summary>
            TooShort,

            /// <summary>The cross-section does not validate.</summary>
            BadCrossSection,

            /// <summary>Leaves the map.</summary>
            OutsideMap,

            /// <summary>Runs through water off a viaduct, or ends in water.</summary>
            Water,

            /// <summary>The constant slope is steeper than the road class allows.</summary>
            TooSteep,

            /// <summary>Crosses a road too close above or below it to pass, and not level enough to join it.</summary>
            CrossingHeight,

            /// <summary>A bridge cannot be built as drawn: too low over something, or a span too long (<see cref="BridgeIssue"/>).</summary>
            Bridge,

            /// <summary>Passes under a bridge where one of its piers stands.</summary>
            Pier,

            /// <summary>A tunnel part cannot be dug (see <see cref="Tunnel"/>'s problem).</summary>
            Tunnel,

            /// <summary>Would cross a high-speed line, a metro or a third-rail line on the level: it must pass over or under.</summary>
            LevelCrossing,

            /// <summary>
            /// A railway curve tighter than its kind's least radius, or a road curve tighter than its class's
            /// least radius for its design speed where that is a hard limit (<see cref="Radius"/> against <see cref="LeastRadius"/>).
            /// </summary>
            TooTightCurve,

            /// <summary>
            /// A viaduct, an embankment or a bridge's towers would rise above an airport cone or a
            /// protected view (issue #573; <see cref="HeightLimitShort"/> by how much, <see cref="HeightLimitSource"/> whose).
            /// </summary>
            HeightLimit,

            /// <summary>
            /// A railway would join another system's track at a junction although no train runs
            /// on both (issue #433: metro and main line), and the rules name no interchange between
            /// them (<see cref="Core.Transit.TrainRoutes.TracksJoin"/>; the kinds in <see cref="ApartKinds"/>).
            /// </summary>
            SystemsApart,
        }

        /// <summary>For <see cref="Problem.SystemsApart"/>: the kind of the railway drawn and of the one it would join.</summary>
        public (Core.Rail.RailKind drawn, Core.Rail.RailKind other) ApartKinds;

        /// <summary>Junctions with another system's track an import lets through (#433, <see cref="RoadNetworkEditor.AllowingSystemLinks"/>).</summary>
        public int SystemLinks;

        /// <summary>For <see cref="Problem.HeightLimit"/>: metres the road's structure reaches over the limit.</summary>
        public float HeightLimitShort;

        /// <summary>For <see cref="Problem.HeightLimit"/>: whose limit it is.</summary>
        public Core.Terrain.Layers.HeightLimitSource HeightLimitSource;

        /// <summary>The tightest radius drawn, and the least the railway's kind or the road's class allows, metres.</summary>
        public float Radius;
        public float LeastRadius;

        /// <summary>
        /// Roads: the speed traffic keeps to on a curve tighter than the class's least
        /// radius (an urban street), km/h; +∞ when the curves allow the design speed.
        /// </summary>
        public float AdvisedSpeedKmh = float.PositiveInfinity;

        /// <summary>The cross-section is a railway's (its curves follow the kind's limits, not a road class's).</summary>
        public bool Railway;

        /// <summary>The slope mode it is built with: the one asked for, or elevated for a <see cref="Ramp"/>.</summary>
        public RoadVerticalMode Mode;

        /// <summary>
        /// A ramp (#164): an end joins a road in the air, so a road drawn to keep
        /// to the ground is built elevated where high instead, its free end on the ground.
        /// </summary>
        public bool Ramp;

        /// <summary>
        /// When <see cref="Problem.TooSteep"/>: how long the road would have to be,
        /// metres along the ground, to climb from end to end within the limit; 0 when its length is not the trouble.
        /// </summary>
        public float LeastLength;

        /// <summary>The bridge type asked for, and how high the road's new ends stand above the ground.</summary>
        public RoadShape Shape;

        /// <summary>The bridge type asked for.</summary>
        public BridgeStyle Bridge => Shape.Bridge;
        public Problem Issue;
        public bool Valid => Issue == Problem.None;

        /// <summary>Heights of the road's two ends, in metres.</summary>
        public float StartHeight;
        public float EndHeight;

        /// <summary>Steepest grade along the road, and the most its class allows (fractions).</summary>
        public float Grade;
        public float MaxGrade;

        /// <summary>Estimated cut and fill, and its price.</summary>
        public TerraformResult Earthworks;

        /// <summary>Length and price of viaduct.</summary>
        public RoadGrading.StructureResult Structures;

        /// <summary>Tunnels: length, method, price, and what stops them if anything.</summary>
        public UndergroundTunnels.Result Tunnel;

        /// <summary>One tunnel of the road, from portal to portal, as curve parameters (0 at the start, 1 at the end).</summary>
        public struct TunnelStretch
        {
            public float From, To;

            /// <summary>This tunnel alone: its method, speed limit, upkeep and load.</summary>
            public UndergroundTunnels.Result Run;
        }

        /// <summary>
        /// Each tunnel of the road. Built, a tunnel is its own segments, split
        /// from the approaches at <see cref="Breaks"/>, and its limits hold only there.
        /// </summary>
        public readonly List<TunnelStretch> TunnelStretches = new List<TunnelStretch>();

        /// <summary>
        /// Where the built road gets a node of its own besides its ends and
        /// junctions (curve parameter, road height): the portals, and the bends
        /// of a road that dives under water to tunnel depth.
        /// </summary>
        public readonly List<(float t, float height)> Breaks = new List<(float t, float height)>();

        /// <summary>The dig method asked for, or null for the recommended one.</summary>
        public DigMethod? Dig;

        /// <summary>The bore layout asked for.</summary>
        public TunnelLayout Layout;

        /// <summary>Existing roads it would join at a new junction, and pass over or under.</summary>
        public int Junctions;
        public int GradeSeparations;

        /// <summary>The centre line with heights, piece by piece between junctions, for the preview.</summary>
        public readonly List<float3> Profile = new List<float3>();

        /// <summary>For each <see cref="Profile"/> point: carried on a viaduct.</summary>
        public readonly List<bool> OnStructure = new List<bool>();

        /// <summary>For each <see cref="Profile"/> point: in a tunnel.</summary>
        public readonly List<bool> InTunnel = new List<bool>();

        /// <summary>Where each piece of <see cref="Profile"/> begins (pieces are not joined to each other).</summary>
        public readonly List<int> PieceStarts = new List<int>();

        /// <summary>The bridges of each piece of <see cref="Profile"/>, in metres along that piece (elevated roads only).</summary>
        public readonly List<BridgeDesign> Bridges = new List<BridgeDesign>();

        /// <summary>Why the bridge cannot be built, when <see cref="Issue"/> is <see cref="Problem.Bridge"/>.</summary>
        public BridgeIssue BridgeIssue;

        /// <summary>
        /// For <see cref="Problem.CrossingHeight"/> under a bridge (issue #35):
        /// metres the road would have to go lower to keep its clearance under
        /// the deck; 0 when the crossing is not under one.
        /// </summary>
        public float ClearanceShort;

        /// <summary>The longest span of all the road's bridges (default when there are none).</summary>
        public BridgeSpan MainSpan
        {
            get
            {
                BridgeSpan main = default;
                foreach (BridgeDesign d in Bridges)
                {
                    BridgeSpan m = d.Main;
                    if (m.Length > main.Length) main = m;
                }

                return main;
            }
        }

        /// <summary>Everything it costs in the context it was planned in.</summary>
        /// <summary>The road itself: paving, trees, pipes and cables, track, wires, chargers (preview only; nothing in the scenario editor).</summary>
        public RoadCostEstimate Construction = new RoadCostEstimate();

        /// <summary>What keeping the road would cost its owner a year, in cents.</summary>
        public long UpkeepPerYearCents;

        /// <summary>Roads of this kind are the state's: the municipality cannot build them, and the state pays.</summary>
        public bool StateRoad;

        /// <summary>
        /// Days the road outside its tunnels takes to build, closed to traffic
        /// meanwhile (#152, <see cref="RoadWorksSystem"/>); 0 when built at once
        /// (the scenario editor). Preview only.
        /// </summary>
        public int BuildDays;

        public double TotalCost => Earthworks.Cost + Structures.Cost + Tunnel.Cost + Construction.Total / 100.0;
    }
}
