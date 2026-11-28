using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Lays every strand of a parallel template along one drawn path: roads,
    /// cycle tracks and footpaths as road segments, utility lines as spans
    /// between poles or joints, and rows of props, each at its exact offset.
    /// The plan is worked out again here from the path and the template (the
    /// same pure code the tool's preview uses), so replays build the same.
    /// All or nothing: if any strand cannot be built, nothing is.
    /// Rail strands wait for the rail network: they are counted, not built.
    /// </summary>
    public sealed class BuildParallelCommand : ISimCommand, IIssuedCommand, IMultiGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("Guide", Guide);

        /// <summary>
        /// Every kind of strand needs its own permission: roads, utility lines
        /// and props. Rail strands are not built yet, so they need none.
        /// </summary>
        public IEnumerable<string> PermissionsIn(EntityManager em)
        {
            if (Template == null) yield break;
            bool road = false, utility = false, props = false;
            foreach (ParallelStrand s in Template.Strands)
            {
                road |= s.Kind == StrandKind.Road && !(AlongExisting && OnGuide(s));
                utility |= s.Kind == StrandKind.Utility;
                props |= s.Kind == StrandKind.PropRow;
            }

            if (road) yield return Permissions.RoadsBuild;
            if (utility) yield return Permissions.UtilitiesBuild;
            if (props) yield return Permissions.PropsPlace;
        }

        /// <summary>Who asked: road strands of the state's roads are only built for the state's office.</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly PlanarCubic[] Guide;
        public readonly ParallelTemplate Template;
        public readonly RoadVerticalMode Vertical;
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Tunnelling method, bore layout and bridge type and end heights for road strands, as the road tool's.</summary>
        public readonly DigMethod? Dig;
        public readonly TunnelLayout Layout;
        public readonly RoadShape Shape;

        /// <summary>
        /// The path is an existing road (the tool's "along a road" mode): strands
        /// on it (offset 0) are not built again, the others go beside it.
        /// </summary>
        public readonly bool AlongExisting;

        public int RoadSegments { get; private set; }
        public int LineSpans { get; private set; }
        public int PropsPlaced { get; private set; }

        /// <summary>Rail strands planned but not built: there is no rail network yet.</summary>
        public int RailDeferred { get; private set; }

        /// <summary>Why nothing was built, translated; null when it was.</summary>
        public string Reason { get; private set; }

        public TerraformResult Grading { get; private set; }

        public BuildParallelCommand(IReadOnlyList<PlanarCubic> guide, ParallelTemplate template, RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain,
            bool alongExisting = false, DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
            : this(guide, template, vertical, GameSession.TerraformContext, GameSession.IsScenarioEditor, alongExisting, dig, layout, shape)
        {
        }

        public BuildParallelCommand(IReadOnlyList<PlanarCubic> guide, ParallelTemplate template, RoadVerticalMode vertical, TerraformContext context,
            bool editor, bool alongExisting, DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
        {
            Dig = dig;
            Layout = layout;
            Shape = shape;
            Guide = new PlanarCubic[guide?.Count ?? 0];
            for (int i = 0; i < Guide.Length; i++) Guide[i] = guide[i];
            Template = template?.Clone();
            Vertical = vertical;
            Context = context;
            Editor = editor;
            AlongExisting = alongExisting;
        }

        /// <summary>Whether a strand is the road the path runs along, in "along a road" mode.</summary>
        public static bool OnGuide(ParallelStrand s) => System.Math.Abs(s.Offset) < 0.05;

        public static bool LeftTraffic => (GameSetup.Current?.TrafficSides.Road ?? TrafficSide.Right) == TrafficSide.Left;

        /// <summary>Converts a road curve to the plane (heights dropped).</summary>
        public static PlanarCubic ToPlanar(in Bezier3 c) => new PlanarCubic(
            new PlanarPoint(c.A.x, c.A.z), new PlanarPoint(c.B.x, c.B.z), new PlanarPoint(c.C.x, c.C.z), new PlanarPoint(c.D.x, c.D.z));

        /// <summary>Converts a planar curve to a road curve on the ground plane (y = 0, roads find their own height).</summary>
        public static Bezier3 ToBezier(in PlanarCubic c) => new Bezier3(
            new float3((float)c.A.X, 0f, (float)c.A.Z), new float3((float)c.B.X, 0f, (float)c.B.Z),
            new float3((float)c.C.X, 0f, (float)c.C.Z), new float3((float)c.D.X, 0f, (float)c.D.Z));

        public void Apply(EntityManager em, ulong tick)
        {
            if (Template == null || Guide.Length == 0)
            {
                Reason = Translations.T("Nothing to build.");
                return;
            }

            List<StrandPlan> plans = ParallelLayout.Plan(Guide, Template, ParallelStrandCatalog.Instance, LeftTraffic);
            foreach (StrandPlan p in plans)
            {
                if (!p.Ok)
                {
                    Reason = Translations.T("Strand {0}: {1}", p.Index + 1, p.Problem);
                    return;
                }
            }

            // Check everything first, so a strand that cannot be built stops them all.
            long utilityEstimate = 0;
            foreach (StrandPlan p in plans)
            {
                if (AlongExisting && OnGuide(p.Strand)) continue;
                switch (p.Strand.Kind)
                {
                    case StrandKind.Road:
                        CrossSection section = ParallelStrandCatalog.Road(p.Strand.Preset);
                        foreach (PlanarCubic piece in p.Path)
                        {
                            Bezier3 curve = ToBezier(piece);
                            RoadPlan plan = RoadNetworkEditor.WithEndpointSnap((float)p.SnapRadius,
                                () => RoadNetworkEditor.Plan(em, curve, section, Vertical, Context, Dig, Layout, Shape));
                            if (!plan.Valid)
                            {
                                Reason = Translations.T("Strand {0}: the road cannot be built there ({1}).", p.Index + 1, plan.Issue.ToString());
                                return;
                            }
                        }

                        break;
                    case StrandKind.Utility:
                        LineType type = UtilityCatalog.Line(p.Strand.Preset);
                        for (int i = 1; i < p.Joints.Count; i++)
                        {
                            float3 a = Ground(p.Joints[i - 1]), b = Ground(p.Joints[i]);
                            string why = UtilityEditor.CheckLine(em, type, a, b, Editor);
                            if (why != null)
                            {
                                Reason = Translations.T("Strand {0}: {1}", p.Index + 1, Translations.T(why));
                                return;
                            }

                            utilityEstimate += UtilityEditor.LineCostCents(type, a, b);
                        }

                        string broke = PlaceUtilityFacilityCommand.CannotAfford(em, type.Layer, utilityEstimate, Editor);
                        if (broke != null)
                        {
                            Reason = Translations.T("Strand {0}: {1}", p.Index + 1, Translations.T(broke));
                            return;
                        }

                        break;
                }
            }

            TerraformResult grading = default;
            foreach (StrandPlan p in plans)
            {
                if (AlongExisting && OnGuide(p.Strand)) continue;
                switch (p.Strand.Kind)
                {
                    case StrandKind.Road:
                        BuildRoadStrand(em, p, ref grading);
                        break;
                    case StrandKind.Utility:
                        BuildLineStrand(em, p);
                        break;
                    case StrandKind.Rail:
                        RailDeferred++;
                        break;
                }
            }

            // Props last, so they stand beside what was just built.
            foreach (StrandPlan p in plans)
            {
                if (p.Strand.Kind != StrandKind.PropRow || p.Props.Count == 0) continue;
                var positions = new float2[p.Props.Count];
                var yaws = new float[p.Props.Count];
                for (int i = 0; i < positions.Length; i++)
                {
                    positions[i] = new float2((float)p.Props[i].point.X, (float)p.Props[i].point.Z);
                    yaws[i] = (float)p.Props[i].heading;
                }

                var place = new PlaceAssetsCommand(ParallelStrandCatalog.PropId(p.Strand.Preset), positions, yaws);
                place.Apply(em, tick);
                if (place.Placed > 0) PropsPlaced += place.Placed;
            }

            Grading = grading;
        }

        void BuildRoadStrand(EntityManager em, StrandPlan p, ref TerraformResult grading)
        {
            CrossSection section = ParallelStrandCatalog.Road(p.Strand.Preset);
            TransportOwner owner = RoadCosts.OwnerOf(section);
            if (RoadCosts.IsState(section) && !GovernanceSession.Allows(Issuer, RoadCosts.StatePermission(section)))
            {
                return;
            }

            foreach (PlanarCubic piece in p.Path)
            {
                Bezier3 curve = ToBezier(piece);
                TerraformResult g = default;
                RoadGrading.StructureResult s = default;
                var created = new List<Entity>();
                RoadSegments += RoadNetworkEditor.WithEndpointSnap((float)p.SnapRadius,
                    () => RoadNetworkEditor.BuildRoad(em, curve, section, Vertical, Context, out g, out s, Dig, Layout, Shape, created));
                grading = new TerraformResult { Volume = grading.Volume + g.Volume, Cost = grading.Cost + g.Cost };
                if (Context != TerraformContext.ScenarioEditor)
                {
                    // The road itself, paid by its owner like a road drawn on its own.
                    long cents = 0;
                    foreach (Entity segment in created)
                    {
                        RoadSegment built = em.GetComponentData<RoadSegment>(segment);
                        long paid = UtilityEditor.RoadBuildCost(section, built.Curve, built.Length).Total;
                        RoadCharges.RecordPaid(em, segment, paid); // refunded from what was paid (issue #543)
                        cents += paid;
                    }

                    RoadCharges.Pay(owner, cents, section);
                }

                RoadCharges.PayGrading(owner, g.Cost);
                RoadCharges.PayStructures(owner, s.Cost, section);
            }
        }

        void BuildLineStrand(EntityManager em, StrandPlan p)
        {
            LineType type = UtilityCatalog.Line(p.Strand.Preset);
            // The ends join what is near (not a sibling strand); the joints in between join only each other.
            float ends = (float)System.Math.Min(p.SnapRadius, UtilityEditor.SnapRadius);
            for (int i = 1; i < p.Joints.Count; i++)
            {
                float3 a = Ground(p.Joints[i - 1]), b = Ground(p.Joints[i]);
                float radius = i == 1 || i == p.Joints.Count - 1 ? ends : 0.05f;
                long cost = 0;
                Entity line = UtilityEditor.WithEndpointSnap(radius, () => UtilityEditor.BuildLine(em, type, a, b, Editor, out _, out cost));
                if (line == Entity.Null) continue;
                LineSpans++;
                PlaceUtilityFacilityCommand.Charge(em, type.Layer, cost, Editor);
            }
        }

        static float3 Ground(PlanarPoint p)
        {
            float x = (float)p.X, z = (float)p.Z;
            return new float3(x, MapSession.HasMap ? MapSession.GroundHeight(x, z) : 0f, z);
        }
    }
}
