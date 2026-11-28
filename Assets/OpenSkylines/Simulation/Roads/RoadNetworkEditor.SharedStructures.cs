using System.Collections.Generic;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Structures carrying more than one kind of transport (issue #34): a
    /// second deck added to an existing bridge or tunnel stretch, beside its
    /// own deck (road and railway side by side, a barrier between; a second
    /// cell of a tunnel) or on a second level under or over it (a double-deck
    /// bridge). The new deck is a segment of its own network with ends of its
    /// own, so road lanes join roads and tracks join railways; it keeps
    /// <see cref="SharedStructure"/> naming the structure that carries it.
    /// </summary>
    public static partial class RoadNetworkEditor
    {
        /// <summary>What adding a deck did, or why it did not.</summary>
        public struct ShareOutcome
        {
            public ShareProblem Problem;

            /// <summary>The new deck's segment (Entity.Null when refused).</summary>
            public Entity Deck;

            /// <summary>Its length, metres, and its price, euros (0 in the scenario editor).</summary>
            public double Length, Cost;

            /// <summary>Height between the two decks' running surfaces, metres (0 beside).</summary>
            public float Rise;

            /// <summary>TooLow: metres short.</summary>
            public float Short;

            /// <summary>The deck's line as planned (set once the checks of its line pass), for the road tool's preview (#569).</summary>
            public Bezier3 Line;

            /// <summary>Whether <see cref="Line"/> was planned.</summary>
            public bool HasLine;

            public readonly bool Built => Problem == ShareProblem.None && Deck != Entity.Null;
        }

        /// <summary>
        /// What a cross-section asks of a structure carrying it: a railway its
        /// kind's clearance, grade and least radius; a road its class's, with
        /// room for trolleybus or tram wires.
        /// </summary>
        public static DeckUse DeckUseOf(CrossSection section)
        {
            RailCrossSection rail = RailSections.RailOf(section);
            if (rail != null)
            {
                RailKindRules kind = RailRules.Current.Kind(rail.Kind);
                float clearance = rail.Clearance > 0f ? rail.Clearance
                    : rail.Electrification == Electrification.Overhead ? kind.OverheadClearance : kind.Clearance;
                return new DeckUse(true, section.TotalWidth, clearance, RailRules.Current.MaxGradeOf(rail), RailRules.Current.MinCurveRadius(rail.Kind, 0f, rail.GaugeMm));
            }

            if (section.Network == TrackNetwork.Rail)
            {
                // Track that is not a preset (a gauge changer): a main line's limits.
                RailKindRules heavy = RailRules.Current.Kind(RailKind.Heavy);
                return new DeckUse(true, section.TotalWidth, heavy.OverheadClearance, heavy.MaxGrade, RailRules.Current.MinCurveRadius(RailKind.Heavy, 0f));
            }

            float road = TunnelProfiles.WiredClearance(RoadEngineering.MinClearance(section.Class),
                (section.Overhead & OverheadWires.Trolleybus) != 0, (section.Overhead & OverheadWires.TramCatenary) != 0);
            return new DeckUse(false, section.TotalWidth, road, RoadEngineering.MaxGrade(section.Class));
        }

        /// <summary>Whether a segment is a deck carried by a structure that still stands.</summary>
        public static bool IsCarriedDeck(EntityManager em, Entity segment, out SharedStructure share)
        {
            share = default;
            if (!em.HasComponent<SharedStructure>(segment))
            {
                return false;
            }

            share = em.GetComponentData<SharedStructure>(segment);
            return share.Host != Entity.Null && em.Exists(share.Host) && em.HasComponent<RoadSegment>(share.Host);
        }

        /// <summary>
        /// The stretch of a segment its structure covers, as curve parameters:
        /// the whole of a tunnel stretch, or the bridge (spans end to end) that
        /// holds its longest span. False when it is on no structure.
        /// </summary>
        public static bool StructureRange(EntityManager em, Entity segment, out float t0, out float t1, out bool tunnel)
        {
            t0 = t1 = 0f;
            tunnel = false;
            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            if (data.Vertical.Tunnels() && UndergroundTunnels.IsStretch(em, segment))
            {
                t1 = 1f;
                tunnel = true;
                return true;
            }

            if (!data.Vertical.Elevates())
            {
                return false;
            }

            List<RoadBridgeSpan> spans = BridgeSpans(em, segment);
            if (spans.Count == 0)
            {
                return false;
            }

            spans.Sort((a, b) => a.T0.CompareTo(b.T0));
            int longest = 0;
            for (int i = 1; i < spans.Count; i++)
            {
                if (spans[i].T1 - spans[i].T0 > spans[longest].T1 - spans[longest].T0) longest = i;
            }

            int first = longest, last = longest;
            while (first > 0 && math.abs(spans[first - 1].T1 - spans[first].T0) < 1e-4f) first--;
            while (last < spans.Count - 1 && math.abs(spans[last + 1].T0 - spans[last].T1) < 1e-4f) last++;
            t0 = spans[first].T0;
            t1 = spans[last].T1;
            return t1 - t0 > 1e-4f;
        }

        /// <summary>
        /// Adds a deck with <paramref name="section"/> to the bridge or tunnel
        /// of <paramref name="host"/>: beside it (on the right, or the left),
        /// under it or over it. The deck runs the length of the structure (a
        /// lower deck only where it stays clear of the ground and water), is
        /// checked against the strictest grade and curve of what the structure
        /// carries and against what passes under it, and is priced as a share
        /// of one structure (<see cref="SharedStructures"/>). Its ends are new
        /// nodes, for its own approaches. Nothing changes when refused.
        /// </summary>
        public static ShareOutcome AddToStructure(EntityManager em, Entity host, CrossSection section, StructureLevel level, bool left,
            TerraformContext context) => Deck(em, host, section, level, left, context, build: true);

        /// <summary>
        /// What <see cref="AddToStructure"/> would do, changing nothing: the
        /// same checks, and the deck's line (<see cref="ShareOutcome.Line"/>)
        /// when they pass (<see cref="ShareOutcome.Problem"/> None), for the
        /// road tool's preview of a second deck (issue #569).
        /// </summary>
        public static ShareOutcome PlanDeck(EntityManager em, Entity host, CrossSection section, StructureLevel level, bool left) =>
            Deck(em, host, section, level, left, TerraformContext.Game, build: false);

        static ShareOutcome Deck(EntityManager em, Entity host, CrossSection section, StructureLevel level, bool left,
            TerraformContext context, bool build)
        {
            var outcome = new ShareOutcome();
            if (host == Entity.Null || !em.Exists(host) || !em.HasComponent<RoadSegment>(host))
            {
                outcome.Problem = ShareProblem.NotAStructure;
                return outcome;
            }

            if (section == null || section.Validate().Count > 0)
            {
                outcome.Problem = ShareProblem.BadSection;
                return outcome;
            }

            if (em.HasComponent<SharedStructure>(host) || !StructureRange(em, host, out float t0, out float t1, out bool tunnel))
            {
                // A deck carried by another structure does not carry one in turn.
                outcome.Problem = em.HasComponent<SharedStructure>(host) ? ShareProblem.CannotCarryDeck : ShareProblem.NotAStructure;
                return outcome;
            }

            if (tunnel && level != StructureLevel.Beside)
            {
                outcome.Problem = ShareProblem.CannotCarryDeck;
                return outcome;
            }

            RoadSegment hostData = em.GetComponentData<RoadSegment>(host);
            CrossSection hostSection = SegmentCrossSection.Read(em, host);
            DeckUse hostUse = DeckUseOf(hostSection), guestUse = DeckUseOf(section);
            float side = left ? -1f : 1f;
            float offset = level == StructureLevel.Beside ? side * SharedStructures.SideOffset(hostSection.TotalWidth, section.TotalWidth) : 0f;
            if (Taken(em, host, level, offset))
            {
                outcome.Problem = ShareProblem.Taken;
                return outcome;
            }

            // The line: the strictest grade and curve of both decks (a road-and-rail bridge keeps to the railway's).
            Bezier3 sub = hostData.Curve.Sub(t0, t1);
            outcome.Problem = SharedStructures.CheckLine(hostUse, guestUse, RoadGrading.SteepestGrade(RoadGrading.CurveProfile(sub)), RailSections.MinRadius(sub));
            if (outcome.Problem != ShareProblem.None)
            {
                return outcome;
            }

            List<RoadBridgeSpan> hostSpans = tunnel ? new List<RoadBridgeSpan>() : BridgeSpans(em, host);
            foreach (RoadBridgeSpan s in hostSpans)
            {
                if (s.T1 > t0 + 1e-5f && s.T0 < t1 - 1e-5f && !SharedStructures.CanCarry(s.Type, s.Above != 0, level))
                {
                    outcome.Problem = ShareProblem.CannotCarryDeck;
                    return outcome;
                }
            }

            // The new deck's line, and the part of the host's curve it runs along (g0 to g1).
            float rise = SharedStructures.Rise(hostUse, guestUse, level, RoadEngineering.DeckDepth);
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            float g0 = t0, g1 = t1;
            if (level == StructureLevel.Below && map != null)
            {
                var path = new BridgePath(RoadGrading.CurveProfile(sub));
                if (!SharedStructures.LowerDeckReach(path.Stations(map), 0f, path.Length, -rise, BridgeRules.Current.ViaductFrom, out float a, out float b))
                {
                    outcome.Problem = ShareProblem.NoRoomBelow;
                    return outcome;
                }

                g0 = math.lerp(t0, t1, path.TAt(a));
                g1 = math.lerp(t0, t1, path.TAt(b));
            }

            Bezier3 deck = hostData.Curve.Sub(g0, g1);
            deck = level == StructureLevel.Beside ? deck.Offset(offset) : Raised(deck, rise);
            outcome.Line = deck;      // a preview shows it, refused (too low) or not (#569)
            outcome.HasLine = true;
            float length = deck.Length();
            if (length < SharedStructures.MinLength)
            {
                outcome.Problem = level == StructureLevel.Below ? ShareProblem.NoRoomBelow : ShareProblem.NotAStructure;
                return outcome;
            }

            // What passes under the new deck: roads, roofs, boats.
            float3[] profile = RoadGrading.CurveProfile(deck);
            if (map != null && !tunnel)
            {
                BridgeDesign check = DesignBridges(em, map, deck, profile, section.HalfWidth, BridgeStyle.Auto, host, out _);
                foreach (BridgeIssue issue in check.Issues)
                {
                    if (issue.Kind == BridgeIssueKind.LowClearance && issue.Short > outcome.Short)
                    {
                        outcome.Problem = ShareProblem.TooLow;
                        outcome.Short = issue.Short;
                    }
                }

                if (outcome.Problem != ShareProblem.None)
                {
                    return outcome;
                }
            }

            if (!build)
            {
                outcome.Length = length;
                outcome.Rise = rise;
                return outcome;
            }

            // Build it: its own ends, its own network, carried by the host's structure.
            var touched = new HashSet<Entity>();
            Entity n0 = CreateNode(em, deck.A), n1 = CreateNode(em, deck.D);
            touched.Add(n0);
            touched.Add(n1);
            Entity segment = CreateSegment(em, n0, n1, deck, section, hostData.Vertical);
            em.AddComponentData(segment, new SharedStructure { Host = host, Level = level, Offset = level == StructureLevel.Beside ? offset : rise });
            bool game = context == TerraformContext.Game;
            double cost = 0.0;
            if (tunnel)
            {
                RoadTunnel how = em.HasComponent<RoadTunnel>(host) ? em.GetComponentData<RoadTunnel>(host) : new RoadTunnel { Method = DigMethod.TunnelBoring };
                // One tunnel: its lights, fans and safety works, upkeep and power, are the host's.
                em.AddComponentData(segment, new RoadTunnel
                {
                    Method = how.Method,
                    Layout = how.Layout,
                    Stretch = true,
                    WorksStartMs = how.WorksStartMs,
                    WorksDays = how.WorksDays,
                });
                if (game)
                {
                    var all = new bool[profile.Length];
                    for (int k = 0; k < all.Length; k++) all[k] = true;
                    UndergroundTunnels.Result own = UndergroundTunnels.Assess(profile, all, section, how.Method, how.Layout, null, null, priced: true);
                    cost = SharedStructures.TunnelCost(own.Cost, own.EquipmentCost);
                }
            }
            else
            {
                DynamicBuffer<RoadBridgeSpan> spans = em.AddBuffer<RoadBridgeSpan>(segment);
                var path = new BridgePath(profile);
                BridgeStation[] stations = map != null ? path.Stations(map) : null;
                float range = math.max(1e-5f, g1 - g0);
                foreach (RoadBridgeSpan s in hostSpans)
                {
                    if (s.T1 <= g0 + 1e-5f || s.T0 >= g1 - 1e-5f)
                    {
                        continue;
                    }

                    var span = new RoadBridgeSpan
                    {
                        T0 = math.saturate((math.max(s.T0, g0) - g0) / range),
                        T1 = math.saturate((math.min(s.T1, g1) - g0) / range),
                        Type = s.Type,
                        Above = s.Above,
                    };
                    spans.Add(span);
                    if (game)
                    {
                        float a = path.AlongAt(span.T0), b = path.AlongAt(span.T1);
                        float high = stations != null ? BridgeDesigner.MeanHeight(stations, a, b) : 0f;
                        cost += SharedStructures.SpanCost(BridgeRules.Current, span.Type, b - a, section.TotalWidth, high, level);
                    }
                }

                if (game)
                {
                    // Built over the days its works take, closed meanwhile, like any new bridge (#152).
                    int days = RoadWorksRules.Current.BuildDays(new RoadBuildQuantities
                    {
                        Class = section.Class,
                        Width = section.TotalWidth,
                        Length = length,
                        StructureLength = length,
                        DigCostBp = 10_000,
                    });
                    RoadWorksSystem.Start(em, segment, RoadWorksKind.Construction, days, phased: false, context);
                }
            }

            Commit(em, touched);
            outcome.Deck = segment;
            outcome.Length = length;
            outcome.Cost = cost;
            outcome.Rise = rise;
            return outcome;
        }

        /// <summary>A curve moved up (or down) by <paramref name="rise"/> metres.</summary>
        static Bezier3 Raised(in Bezier3 curve, float rise)
        {
            var up = new float3(0f, rise, 0f);
            return new Bezier3(curve.A + up, curve.B + up, curve.C + up, curve.D + up);
        }

        /// <summary>Whether the structure already carries a deck at this level (beside: on that side).</summary>
        static bool Taken(EntityManager em, Entity host, StructureLevel level, float offset)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SharedStructure>());
            using NativeArray<SharedStructure> shares = query.ToComponentDataArray<SharedStructure>(Allocator.Temp);
            foreach (SharedStructure s in shares)
            {
                if (s.Host == host && s.Level == level && (level != StructureLevel.Beside || math.sign(s.Offset) == math.sign(offset)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether two segments are decks of one structure (one carries the other), so neither is in the other's way.</summary>
        static bool SameStructure(EntityManager em, Entity a, Entity b) =>
            (em.HasComponent<SharedStructure>(a) && em.GetComponentData<SharedStructure>(a).Host == b) ||
            (em.HasComponent<SharedStructure>(b) && em.GetComponentData<SharedStructure>(b).Host == a);

        /// <summary>
        /// Keeps decks with their structure when a segment is split: the pieces
        /// of a carried deck are both carried by its host; the decks a split
        /// host carried go to the piece nearest them.
        /// </summary>
        static void CarrySharedStructure(EntityManager em, Entity old, bool carried, SharedStructure share, Entity left, Entity right)
        {
            if (carried)
            {
                em.AddComponentData(left, share);
                em.AddComponentData(right, share);
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SharedStructure>(), ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> decks = query.ToEntityArray(Allocator.Temp);
            if (decks.Length == 0)
            {
                return;
            }

            Bezier3 l = em.GetComponentData<RoadSegment>(left).Curve, r = em.GetComponentData<RoadSegment>(right).Curve;
            foreach (Entity deck in decks)
            {
                SharedStructure s = em.GetComponentData<SharedStructure>(deck);
                if (s.Host != old)
                {
                    continue;
                }

                float3 middle = em.GetComponentData<RoadSegment>(deck).Curve.Position(0.5f);
                s.Host = l.DistanceXZ(middle) <= r.DistanceXZ(middle) ? left : right;
                em.SetComponentData(deck, s);
            }
        }
    }
}
