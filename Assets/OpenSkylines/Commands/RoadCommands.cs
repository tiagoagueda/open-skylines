using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds one road along a curve. Snapping and junctions are decided by the
    /// simulation, which also grades the ground under the road through layer 1,
    /// priced in the command's context (free in the scenario editor). The road
    /// itself (paving, supplements) is priced by <see cref="RoadCosts"/> and paid,
    /// with its earthworks and viaducts, by its owner: the municipality, or the
    /// state for trunk roads and motorways, which only the central government
    /// (god mode) may build.
    /// </summary>
    public sealed class BuildRoadCommand : ISimCommand, IGovernedCommand, IIssuedCommand
    {
        public readonly Bezier3 Curve;
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        /// <summary>The road's cross-section (a preset, maybe edited); null for the default preset.</summary>
        public readonly CrossSection Section;

        /// <summary>Whether the road follows the ground or keeps a constant slope, graded or on structures.</summary>
        public readonly RoadVerticalMode Vertical;

        /// <summary>How its tunnels are dug, or null for the method the ground suggests.</summary>
        public readonly DigMethod? Dig;

        /// <summary>How its tunnels' bores are laid out: as the rules suggest, one bore, or one per direction.</summary>
        public readonly TunnelLayout Layout;

        /// <summary>The bridge type asked for, and how high new ends stand above the ground.</summary>
        public readonly RoadShape Shape;

        /// <summary>Segments the road was split into when applied; 0 if it was rejected.</summary>
        public int SegmentsCreated { get; private set; }

        /// <summary>Earth moved to grade the road, and its price.</summary>
        public TerraformResult Grading { get; private set; }

        /// <summary>Bridges built for the road, and their price.</summary>
        public RoadGrading.StructureResult Structures { get; private set; }

        /// <summary>What the road itself cost its owner (paving and supplements), in cents.</summary>
        public long CostCents { get; private set; }

        /// <summary>Why it was not built, in English, or null.</summary>
        public string Reason { get; private set; }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>State roads need the central government's permission (state railways <c>state.rail</c>); the rest the municipality's.</summary>
        public string Permission => RoadCosts.PermissionFor(Section ?? RoadNetworkEditor.DefaultCrossSection(), Permissions.RoadsBuild);

        public BuildRoadCommand(Bezier3 curve) : this(curve, GameSession.TerraformContext)
        {
        }

        public BuildRoadCommand(Bezier3 curve, TerraformContext context, CrossSection section = null,
            RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain, DigMethod? dig = null, TunnelLayout layout = TunnelLayout.Auto,
            RoadShape shape = default)
        {
            Curve = curve;
            Context = context;
            Section = section?.Clone();
            Vertical = vertical;
            Dig = dig;
            Layout = layout;
            Shape = shape;
        }

        public BuildRoadCommand(Bezier3 curve, CrossSection section, RoadVerticalMode vertical = RoadVerticalMode.FollowTerrain, DigMethod? dig = null,
            TunnelLayout layout = TunnelLayout.Auto, RoadShape shape = default)
            : this(curve, GameSession.TerraformContext, section, vertical, dig, layout, shape)
        {
        }

        public static BuildRoadCommand Straight(float3 from, float3 to) => new BuildRoadCommand(Bezier3.Line(from, to));

        public static BuildRoadCommand Curved(float3 from, float3 control, float3 to) =>
            new BuildRoadCommand(Bezier3.FromQuadratic(from, control, to));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            CrossSection section = Section ?? RoadNetworkEditor.DefaultCrossSection();
            TransportOwner owner = RoadCosts.OwnerOf(section);
            bool free = Context == TerraformContext.ScenarioEditor;
            if (!free)
            {
                Bezier3 flat = Curve;
                flat.A.y = flat.B.y = flat.C.y = flat.D.y = 0f;
                if (!RoadCharges.CanAfford(owner, OpenSkylines.Simulation.Utilities.UtilityEditor.RoadBuildCost(section, flat, flat.Length()).Total))
                {
                    Reason = RoadCharges.Refuse(entityManager, Issuer, Translations.Mark("The city cannot afford this road."));
                    return;
                }
            }

            var created = new List<Entity>();
            SegmentsCreated = RoadNetworkEditor.BuildRoad(entityManager, Curve, Section, Vertical, Context,
                out TerraformResult grading, out RoadGrading.StructureResult structures, Dig, Layout, Shape, created);
            Grading = grading;
            Structures = structures;
            if (!free)
            {
                long cents = 0;
                foreach (Entity segment in created)
                {
                    RoadSegment built = entityManager.GetComponentData<RoadSegment>(segment);
                    long paid = OpenSkylines.Simulation.Utilities.UtilityEditor.RoadBuildCost(section, built.Curve, built.Length).Total;
                    RoadCharges.RecordPaid(entityManager, segment, paid); // refunds come from what was paid (issue #543)
                    cents += paid;
                }

                CostCents = cents;
                RoadCharges.Pay(owner, cents, section);

                // A new municipal road keeps the promise of one (issue #316): not bare track, not the state's roads.
                if (SegmentsCreated > 0)
                {
                    PoliticsSession.Current?.ReportBuilt(PromiseTags.ForRoad(section.Has(LaneType.Driving), owner == TransportOwner.Municipal));
                }
            }

            RoadCharges.PayGrading(owner, grading.Cost);
            RoadCharges.PayStructures(owner, structures.Cost, section);
        }
    }

    /// <summary>
    /// Books road spending to the road's owner: the municipal budget for the
    /// municipality's roads (construction:roads, refunds as refund:roads), a
    /// running total for everyone else's, the state's above all (the state's
    /// own budget is not modelled).
    /// </summary>
    static class RoadCharges
    {
        public static bool CanAfford(TransportOwner owner, long cents)
        {
            if (cents <= 0 || owner != TransportOwner.Municipal)
            {
                return true;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            return budget == null || budget.CanAfford(cents);
        }

        /// <summary>
        /// Pays <paramref name="cents"/> (or receives them back when negative) for roads.
        /// <paramref name="section"/>, when given, says whether it carries tram or
        /// railway track, which grants for transit count too.
        /// </summary>
        public static void Pay(TransportOwner owner, long cents, CrossSection section = null)
        {
            if (cents == 0)
            {
                return;
            }

            if (owner != TransportOwner.Municipal)
            {
                GameSession.StateRoadSpent += cents / 100.0;
                return;
            }

            GameSession.RoadSpent += cents / 100.0;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                return;
            }

            if (cents > 0)
            {
                budget.Pay("construction:roads", cents);
                budget.ReportProject(cents, ProjectTags.ForRoad(HasTrack(section)));
            }
            else
            {
                budget.Receive("refund:roads", -cents);
            }
        }

        /// <summary>Earthworks: the municipality's go through terraforming spending (construction:ground); the state's to its total.</summary>
        public static void PayGrading(TransportOwner owner, double cost)
        {
            if (owner != TransportOwner.Municipal)
            {
                GameSession.StateRoadSpent += cost;
            }
            else
            {
                GameSession.TerraformSpent += cost;
            }
        }

        /// <summary>Tram or railway track in the cross-section.</summary>
        static bool HasTrack(CrossSection section) =>
            section != null && (section.Has(LaneType.LightRail) || section.Has(LaneType.Rail));

        /// <summary>Viaducts, as road construction (and as transit for track, as in <see cref="Pay"/>).</summary>
        public static void PayStructures(TransportOwner owner, double cost, CrossSection section = null)
        {
            if (cost <= 0.0)
            {
                return;
            }

            if (owner == TransportOwner.Municipal)
            {
                GameSession.RoadStructureSpent += cost;
            }

            long cents = (long)math.round(cost * 100.0);
            if (owner != TransportOwner.Municipal)
            {
                GameSession.StateRoadSpent += cost;
                return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null)
            {
                budget.Pay("construction:roads", cents);
                budget.ReportProject(cents, ProjectTags.ForRoad(HasTrack(section)));
            }
        }

        /// <summary>Tells the issuer, if it is the local player, why a road command did nothing. Returns the reason.</summary>
        public static string Refuse(EntityManager em, int issuer, string reason)
        {
            if (issuer == GovernanceSession.LocalPlayer)
            {
                using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                long now = q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
                NotificationFeed.Post(now, NotificationArea.Finance, Importance.Info, Translations.T(reason), null, null, "finance");
            }

            return reason;
        }

        /// <summary>
        /// Notes on a new segment what its owner paid for it (issue #543), so a
        /// refund gives back that, not the price list's figure: a road built free
        /// has nothing to give back. <paramref name="add"/>: on top of what was
        /// paid before (a rebuild), over its current length. Only dated (new) segments.
        /// </summary>
        public static void RecordPaid(EntityManager em, Entity segment, long cents, bool add = false)
        {
            if (!em.HasComponent<RoadBuilt>(segment) || !em.HasComponent<RoadSegment>(segment))
            {
                return;
            }

            RoadBuilt built = em.GetComponentData<RoadBuilt>(segment);
            float length = em.GetComponentData<RoadSegment>(segment).Length;
            long before = add ? built.PaidFor(length) : 0;
            if (before < 0)
            {
                return; // not known (an older save): it keeps being priced as built
            }

            built.PaidCents = before + math.max(0, cents);
            built.PaidMetres = length;
            em.SetComponentData(segment, built);
        }

        /// <summary>What a segment's owner paid for it (its share, for a piece of a split road): 0 for one built free, -1 when not known.</summary>
        public static long PaidCents(EntityManager em, Entity segment) =>
            em.HasComponent<RoadBuilt>(segment) && em.HasComponent<RoadSegment>(segment)
                ? em.GetComponentData<RoadBuilt>(segment).PaidFor(em.GetComponentData<RoadSegment>(segment).Length)
                : -1;

        /// <summary>How long ago a segment was built, in calendar ms; -1 when unknown (old roads, no clock).</summary>
        public static long AgeMs(EntityManager em, Entity segment)
        {
            if (!em.HasComponent<RoadBuilt>(segment))
            {
                return -1;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs - em.GetComponentData<RoadBuilt>(segment).CalendarMs : -1;
        }

        /// <summary>The permission changing or removing the segment near a point needs, given what it is and what it becomes.</summary>
        public static string PermissionAt(EntityManager em, float3 point, float radius, string municipal, CrossSection becomes = null)
        {
            // The state's railways need state.rail, its roads state.roads (issue #329).
            Entity segment = RoadNetworkEditor.FindSegment(em, point, radius, out _);
            CrossSection now = segment != Entity.Null ? SegmentCrossSection.Read(em, segment) : null;
            if (now != null && RoadCosts.IsState(now)) return RoadCosts.StatePermission(now);
            if (becomes != null && RoadCosts.IsState(becomes)) return RoadCosts.StatePermission(becomes);
            return municipal;
        }
    }

    /// <summary>
    /// Changes the cross-section of the road segment nearest to a point, in place:
    /// lanes, sidewalks, surfaces, speed limit and underground utility lines.
    /// Addressed by position so replays do not depend on entity ids. The
    /// owner pays what grows (<see cref="RoadCosts.Upgrade"/>); changing a
    /// state road, or making a road one, is the central government's.
    /// </summary>
    public sealed class SetCrossSectionCommand : ISimCommand, IWorldGovernedCommand, IIssuedCommand
    {
        public readonly float3 Point;
        public readonly CrossSection Section;
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        public bool Applied { get; private set; }

        /// <summary>Extra grading when the road got wider, and its price.</summary>
        public TerraformResult Grading { get; private set; }

        /// <summary>What rebuilding the road cost its owner (paving and supplements), in cents.</summary>
        public long CostCents { get; private set; }

        public string Reason { get; private set; }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public string PermissionIn(EntityManager em) =>
            RoadCharges.PermissionAt(em, Point, RoadSpec.SnapRadius, Permissions.RoadsBuild, Section);

        public SetCrossSectionCommand(float3 point, CrossSection section) : this(point, section, GameSession.TerraformContext)
        {
        }

        public SetCrossSectionCommand(float3 point, CrossSection section, TerraformContext context)
        {
            Point = point;
            Section = section?.Clone();
            Context = context;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity segment = RoadNetworkEditor.FindSegment(entityManager, Point, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null || Section == null)
            {
                return;
            }

            TransportOwner owner = RoadCosts.OwnerOf(Section);
            bool free = Context == TerraformContext.ScenarioEditor;
            long cents = free ? 0 : RoadCosts.Upgrade(SegmentCrossSection.Read(entityManager, segment), Section,
                entityManager.GetComponentData<RoadSegment>(segment).Length).Total;
            if (!RoadCharges.CanAfford(owner, cents))
            {
                Reason = RoadCharges.Refuse(entityManager, Issuer, Translations.Mark("The city cannot afford to rebuild this road."));
                return;
            }

            Applied = RoadNetworkEditor.SetCrossSection(entityManager, segment, Section, Context, out TerraformResult grading,
                out RoadGrading.StructureResult structures);
            if (Applied)
            {
                Grading = grading;
                CostCents = cents;
                RoadCharges.RecordPaid(entityManager, segment, cents, add: true); // a recent road's rebuild comes back with it (issue #543)
                RoadCharges.Pay(owner, cents, Section);
                RoadCharges.PayGrading(owner, grading.Cost);
                RoadCharges.PayStructures(owner, structures.Cost, Section);
            }
        }
    }

    /// <summary>
    /// Builds a roundabout at a point: on the junction there, on the road there, or
    /// on open ground. Roads that reach the ring are cut and join it. The ring's
    /// ground is graded like any road, priced in the command's context.
    /// The ring is priced and paid like road by its owner; building one that takes
    /// in or becomes a state road is the central government's.
    /// Addressed by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class BuildRoundaboutCommand : ISimCommand, IWorldGovernedCommand, IIssuedCommand
    {
        public readonly float3 Point;
        public readonly RoundaboutSize Size;
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        public bool Built { get; private set; }

        /// <summary>What was planned, and why it was refused if it was.</summary>
        public RoundaboutPlan Plan { get; private set; }

        public TerraformResult Grading { get; private set; }

        /// <summary>What the ring cost its owner (paving and supplements), in cents.</summary>
        public long CostCents { get; private set; }

        /// <summary>Why it was not built, in English, or null.</summary>
        public string Reason { get; private set; }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public string PermissionIn(EntityManager em) =>
            RoadNetworkEditor.PlanRoundabout(em, Point, Size).StateRoad ? Permissions.StateRoads : Permissions.RoadsBuild;

        public BuildRoundaboutCommand(float3 point, RoundaboutSize size) : this(point, size, GameSession.TerraformContext)
        {
        }

        /// <summary>
        /// The ring's price shared over its segments by length, the last taking
        /// what rounding leaves, so a demolition refunds what was paid (issue #543).
        /// </summary>
        static void RecordRingPaid(EntityManager em, RoundaboutPlan plan, long cents)
        {
            double total = 0;
            foreach (Entity s in plan.RingSegments)
            {
                if (em.Exists(s) && em.HasComponent<RoadSegment>(s)) total += em.GetComponentData<RoadSegment>(s).Length;
            }

            long left = cents;
            for (int i = 0; i < plan.RingSegments.Count; i++)
            {
                Entity s = plan.RingSegments[i];
                if (!em.Exists(s) || !em.HasComponent<RoadSegment>(s)) continue;
                long share = i == plan.RingSegments.Count - 1 || total <= 0 ? left
                    : (long)math.round(cents * (em.GetComponentData<RoadSegment>(s).Length / total));
                share = math.min(share, left);
                RoadCharges.RecordPaid(em, s, share);
                left -= share;
            }
        }

        public BuildRoundaboutCommand(float3 point, RoundaboutSize size, TerraformContext context)
        {
            Point = point;
            Size = size;
            Context = context;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Plan = RoadNetworkEditor.PlanRoundabout(entityManager, Point, Size);
            if (!Plan.Valid)
            {
                return;
            }

            TransportOwner owner = RoadCosts.OwnerOf(Plan.Ring);
            long cents = Context == TerraformContext.ScenarioEditor ? 0 : Plan.Construction.Total;
            if (!RoadCharges.CanAfford(owner, cents))
            {
                Reason = RoadCharges.Refuse(entityManager, Issuer, Translations.Mark("The city cannot afford this roundabout."));
                return;
            }

            Built = RoadNetworkEditor.BuildRoundabout(entityManager, Point, Size, Context, out RoundaboutPlan plan, out TerraformResult grading);
            if (!Built)
            {
                return;
            }

            Plan = plan;
            Grading = grading;
            CostCents = cents;
            RecordRingPaid(entityManager, plan, cents);
            RoadCharges.Pay(owner, cents);
            RoadCharges.PayGrading(owner, grading.Cost);
        }
    }

    /// <summary>
    /// Removes the road segment nearest to a point. Addressed by position so
    /// replays do not depend on entity ids. The owner gets back what it paid
    /// for the road (issue #543: nothing for a road built free) if it was
    /// built within the ruleset's refund days, and otherwise
    /// pays for the demolition (<see cref="RoadCostRules.DemolitionCents"/>);
    /// free in the scenario editor. State roads are the central government's.
    /// </summary>
    public sealed class BulldozeRoadCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        public bool Removed { get; private set; }

        /// <summary>The landmark whose deck the road is (issue #591), when it was refused: remove the landmark instead; null otherwise.</summary>
        public string RefusedLandmark { get; private set; }

        /// <summary>Money back to the owner (positive) or the demolition's price (negative), in cents.</summary>
        public long RefundCents { get; private set; }

        /// <summary>True in the scenario editor, where removing roads is free.</summary>
        [Net.RulesOnly] public readonly bool Editor = GameSession.IsScenarioEditor;

        public string PermissionIn(EntityManager em) => RoadCharges.PermissionAt(em, Point, Radius, Permissions.RoadsDemolish);

        public BulldozeRoadCommand(float3 point, float radius = RoadSpec.HalfWidth)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity segment = RoadNetworkEditor.FindSegment(entityManager, Point, Radius, out _);
            if (segment == Entity.Null)
            {
                return;
            }

            // A landmark's own deck (#591) goes only with the landmark.
            if (RoadNetworkEditor.IsLandmarkDeck(entityManager, segment))
            {
                RefusedLandmark = RoadNetworkEditor.LandmarkNameOf(entityManager, segment);
                return;
            }

            CrossSection section = SegmentCrossSection.Read(entityManager, segment);
            long price = RoadCosts.Build(section, entityManager.GetComponentData<RoadSegment>(segment).Length).Total;
            long refund = Editor ? 0 : RoadCostRules.Current.DemolitionCents(price, RoadCharges.AgeMs(entityManager, segment), RoadCharges.PaidCents(entityManager, segment));

            // Its retaining walls (#571) come down with it, by the same rules.
            if (!Editor && entityManager.HasComponent<Core.Saving.PersistentId>(segment))
            {
                refund += OpenSkylines.Simulation.Utilities.WaterworksSession.RoadWallDemolitionCents(
                    entityManager.GetComponentData<Core.Saving.PersistentId>(segment).Value, WaterworksCommandRules.NowMs(entityManager));
            }

            Removed = RoadNetworkEditor.Bulldoze(entityManager, Point, Radius);
            if (Removed)
            {
                RefundCents = refund;
                RoadCharges.Pay(RoadCosts.OwnerOf(section), -refund);
            }
        }
    }

    /// <summary>Builds a square grid of roads; a quick test city for traffic and benchmarks.</summary>
    public sealed class BuildRoadGridCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The most blocks a side: a test city, not a map's worth of roads.</summary>
        public const int MaxBlocks = 32;

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("Blocks", Blocks, 1, MaxBlocks), CommandLimits.Range("BlockSize", BlockSize, 10f, 1000f));

        public readonly float3 Centre;
        public readonly int Blocks;
        public readonly float BlockSize;

        public BuildRoadGridCommand(float3 centre, int blocks, float blockSize)
        {
            Centre = centre;
            Blocks = blocks;
            BlockSize = blockSize;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            float half = Blocks * BlockSize * 0.5f;
            for (int i = 0; i <= Blocks; i++)
            {
                float offset = -half + i * BlockSize;
                RoadNetworkEditor.BuildRoad(entityManager, Bezier3.Line(
                    Centre + new float3(-half, 0f, offset), Centre + new float3(half, 0f, offset)));
            }

            for (int i = 0; i <= Blocks; i++)
            {
                float offset = -half + i * BlockSize;
                RoadNetworkEditor.BuildRoad(entityManager, Bezier3.Line(
                    Centre + new float3(offset, 0f, -half), Centre + new float3(offset, 0f, half)));
            }
        }
    }
}
