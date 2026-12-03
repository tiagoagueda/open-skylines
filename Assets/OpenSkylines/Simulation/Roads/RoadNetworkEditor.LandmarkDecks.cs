using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// A segment that is a deck of a placed landmark structure (issue #591,
    /// <see cref="StructureDeck"/>): the Ponte 25 de Abril's motorway and
    /// railway, Tower Bridge's road. An ordinary road or railway segment in
    /// every other way (lanes, traffic, utilities, saving), it belongs to the
    /// placed asset: the game does not draw it (the landmark's model is the
    /// bridge) and removing the asset removes it. Saved by roads.landmark-decks.
    /// </summary>
    public struct LandmarkDeck : IComponentData
    {
        /// <summary>The placed asset's <c>PlacedAsset.Id</c>.</summary>
        public int AssetId;

        /// <summary>Which of the asset's decks (its index in <see cref="AssetDefinition.Decks"/>).</summary>
        public byte Deck;

        /// <summary>What drivers are asked to keep across it, m/s (<c>road_advisory_speed_kmh</c>); 0 for none.</summary>
        public float AdvisorySpeed;

        public OpenSkylines.Core.Transport.BusStoppingRule Stopping;
    }

    public static partial class RoadNetworkEditor
    {
        /// <summary>How far above or below a deck's end a node may be and still join it, metres.</summary>
        public const float LandmarkDeckJoinHeight = 2f;

        /// <summary>
        /// The cross-section a landmark's deck is built with: its road or path
        /// preset (with the deck's own driving lanes and their width), or its
        /// railway (an explicit preset, or the one the rules compose for its kind,
        /// tracks, electrification, power and gauge), laid out for the game's
        /// traffic sides; its limit from the deck or the structure
        /// (<see cref="StructureSpec.SpeedOf"/>), its utilities as lines along
        /// it. Null when the preset is unknown or the lanes asked for cannot be
        /// made from it.
        /// </summary>
        public static CrossSection LandmarkDeckSection(AssetDefinition asset, StructureDeck deck, TrafficSides sides)
        {
            CrossSection section;
            if (deck.Network == DeckNetwork.Utility)
            {
                return null; // a pipe or cable bridge is a utility line, not a road (BuildLandmarkDecks)
            }

            if (deck.Network == DeckNetwork.Rail)
            {
                section = LandmarkRailSection(deck, sides);
            }
            else
            {
                section = RoadPresets.Get(deck.Preset);
                // A road (with trolleybus wires or tram track in it, or none), or tram track of its own (#591).
                if (section == null || section.Network == TrackNetwork.Rail || (deck.Network == DeckNetwork.Path && section.Network != TrackNetwork.Road))
                {
                    return null;
                }

                if (deck.Network == DeckNetwork.Path && (section.Has(LaneType.Driving) || section.Has(LaneType.Bus)))
                {
                    return null; // a path is a footway or cycle track, not a road
                }

                if (deck.Network == DeckNetwork.Road)
                {
                    section = WithDrivingLanes(section, deck.LanesForward, deck.LanesBackward, (float)deck.LaneWidthM);
                    if (section == null) return null;
                }

                if (sides.Road == TrafficSide.Left) section = section.Mirrored();
            }

            if (section == null)
            {
                return null;
            }

            double limit = StructureSpec.SpeedOf(asset.Structure, deck);
            if (limit > 0)
            {
                section = section.WithSpeedLimit((float)(limit / 3.6));
            }

            // Pipes and cables along the deck, at its edges, alternately right and left, inward a little for each pair.
            float half = section.HalfWidth;
            for (int i = 0; i < deck.Utilities.Count; i++)
            {
                float inward = 0.5f + 0.6f * (i / 2);
                float offset = (i % 2 == 0 ? 1f : -1f) * math.max(0f, half - inward);
                section.Modules.Add(new UndergroundModule(deck.Utilities[i].Kind, (ushort)deck.Utilities[i].Rating, offset, 0.5f));
            }

            return section.Validate().Count == 0 ? section : null;
        }

        static CrossSection LandmarkRailSection(StructureDeck deck, TrafficSides sides)
        {
            if (deck.Preset.Length > 0)
            {
                RailCrossSection preset = RailPresets.Get(deck.Preset, sides);
                return preset == null ? null : RailSections.FromRail(preset);
            }

            if (!RailKindExtensions.TryParse(deck.RailKind, out RailKind kind) || !ElectrificationExtensions.TryParse(deck.Electrification, out Electrification e))
            {
                return null;
            }

            RailRules rules = RailRules.Current;
            PowerSystem power = e == Electrification.None ? default
                : deck.Power.Length > 0 && PowerSystem.TryParse(deck.Power, out PowerSystem given) ? given
                : rules.PowerOf(kind, e);
            int gauge = deck.GaugeMm > 0 ? deck.GaugeMm : rules.Kind(kind).GaugeMm;
            int tracks = math.clamp(deck.Tracks, 1, 4);

            // The rules' own preset when they offer it (so the line is a preset of its kind everywhere), else one composed alike.
            string id = RailPresets.IdOf(kind, tracks, e, power, RailPresets.GaugeWord(gauge, 0, rules),
                kind == RailKind.Rack && rules.RackSystems.Count > 0 ? rules.RackSystems[0].Key : null);
            RailCrossSection rail = RailPresets.Get(id, sides);
            if (rail == null)
            {
                rail = RailPresets.Compose(kind, tracks, e, rules, gauge, 0, power);
                if (RailRules.SideOf(kind, sides) == TrafficSide.Left) rail = rail.Mirrored();
            }

            return RailSections.FromRail(rail);
        }

        /// <summary>
        /// A road preset with <paramref name="forward"/> and <paramref name="backward"/>
        /// driving lanes (right-hand layout: backward ones left of forward ones),
        /// each a copy of the preset's first lane that way, <paramref name="width"/>
        /// metres wide when above 0; -1 keeps the preset's. Null when the preset has
        /// no driving lane that way to copy.
        /// </summary>
        public static CrossSection WithDrivingLanes(CrossSection preset, int forward, int backward, float width)
        {
            CrossSection section = preset.Clone();
            foreach ((LaneDirection direction, int count) in new[] { (LaneDirection.Forward, forward), (LaneDirection.Backward, backward) })
            {
                if (count < 0)
                {
                    continue;
                }

                int first = section.Lanes.FindIndex(l => l.Type == LaneType.Driving && l.Direction == direction);
                if (first < 0)
                {
                    if (count == 0) continue;
                    return null;
                }

                LaneSpec template = section.Lanes[first];
                section.Lanes.RemoveAll(l => l.Type == LaneType.Driving && l.Direction == direction);
                for (int k = 0; k < count; k++)
                {
                    section.Lanes.Insert(first, template);
                }
            }

            if (width > 0f)
            {
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    LaneSpec lane = section.Lanes[i];
                    if (lane.Type != LaneType.Driving) continue;
                    lane.Width = width;
                    section.Lanes[i] = lane;
                }
            }

            return section;
        }

        /// <summary>
        /// Puts a placed asset's decks into their networks (issue #591): each
        /// deck's line, placed with the asset (<see cref="StructureDeck.Place"/>,
        /// the model's x mirrored), as segments of its road or railway through
        /// a node at each of its points, elevated, at their own level, not
        /// graded and not drawn (<see cref="LandmarkDeck"/>). Each end that
        /// joins takes the node of its own network built up to it (within the
        /// snap radius across and <see cref="LandmarkDeckJoinHeight"/> up or
        /// down; a road or railway passing there is split for it), so a bridge
        /// and its approach viaduct, placed one after the other, make one road.
        /// Returns the segments made.
        /// </summary>
        public static int BuildLandmarkDecks(EntityManager em, int assetId, AssetDefinition asset, float2 position, float yawDegrees, float baseY)
        {
            if (asset == null || asset.Decks == null || asset.Decks.Count == 0)
            {
                return 0;
            }

            GetOrCreateNetwork(em);
            TrafficSides sides = GameSetup.Current.TrafficSides;
            var touched = new HashSet<Entity>();
            int made = 0;
            for (int d = 0; d < asset.Decks.Count && d < StructureDeck.MaxDecks; d++)
            {
                StructureDeck deck = asset.Decks[d];
                List<(double X, double Y, double Z)> points = deck.Place(position.x, position.y, yawDegrees, baseY);
                // An end that runs into the ground (the Ponte viaduct's railway into the hillside) stops where
                // its line comes out of it, for a cutting or tunnel built on to take it up.
                if (MapSession.HasMap)
                {
                    TerrainMap map = MapSession.Current;
                    points = StructureDeck.TrimToGround(points, (x, z) => map.HeightAt(new float2((float)x, (float)z)), deck.JoinStart, deck.JoinEnd);
                }

                if (deck.Network == DeckNetwork.Utility)
                {
                    // A pipe or cable bridge: its own line, joined at its ends to the utility network.
                    made += OpenSkylines.Simulation.Utilities.UtilityEditor.BuildCarriedRun(em, deck.Utilities[0].Kind, (ushort)deck.Utilities[0].Rating, points, deck.JoinStart, deck.JoinEnd, assetId, (byte)d);
                    continue;
                }

                CrossSection section = LandmarkDeckSection(asset, deck, sides);
                if (section == null)
                {
                    continue;
                }

                var pieces = StructureDeck.Pieces(points);
                if (pieces.Count == 0)
                {
                    continue;
                }

                TrackNetwork network = section.Network;
                float advisory = (float)(StructureSpec.AdvisoryOf(asset.Structure, deck) / 3.6);
                var nodes = new Entity[points.Count];
                for (int i = 0; i < points.Count; i++)
                {
                    var p = new float3((float)points[i].X, (float)points[i].Y, (float)points[i].Z);
                    bool joins = (i == 0 && deck.JoinStart) || (i == points.Count - 1 && deck.JoinEnd);
                    nodes[i] = joins ? JoinLandmarkEnd(em, p, network, touched) : Entity.Null;
                    if (nodes[i] == Entity.Null || (i > 0 && nodes[i] == nodes[0]))
                    {
                        nodes[i] = CreateNode(em, p);
                    }

                    touched.Add(nodes[i]);
                }

                for (int i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    var curve = new Bezier3(F3(piece.A), F3(piece.B), F3(piece.C), F3(piece.D))
                        .WithEnds(Position(em, nodes[i]), Position(em, nodes[i + 1]));
                    Entity segment = CreateSegment(em, nodes[i], nodes[i + 1], curve, section, RoadVerticalMode.ConstantSlopeElevated);
                    em.AddComponentData(segment, new LandmarkDeck { AssetId = assetId, Deck = (byte)d, Stopping = deck.Stopping, AdvisorySpeed = advisory > 0f ? advisory : 0f });
                    made++;
                }
            }

            if (touched.Count > 0)
            {
                Commit(em, touched);
            }

            return made;
        }

        static float3 F3((double X, double Y, double Z) p) => new float3((float)p.X, (float)p.Y, (float)p.Z);

        /// <summary>
        /// The node a landmark deck's end at <paramref name="p"/> joins: the nearest
        /// node of its network within the snap radius across and
        /// <see cref="LandmarkDeckJoinHeight"/> up or down (ties to the oldest, so every
        /// machine picks the same), or a segment of its network passing there at that
        /// level (its end node when near one, else split there); Entity.Null for none.
        /// </summary>
        static Entity JoinLandmarkEnd(EntityManager em, float3 p, TrackNetwork network, HashSet<Entity> touched)
        {
            float radius = RoadSpec.SnapRadius;
            Entity best = Entity.Null;
            float bestSq = radius * radius;
            ulong bestId = ulong.MaxValue;
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>(), ComponentType.ReadOnly<NodeSegment>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity node in entities)
                {
                    float3 at = em.GetComponentData<RoadNode>(node).Position;
                    float d = Bezier3.DistanceSqXZ(at, p);
                    if (d > radius * radius || math.abs(at.y - p.y) > LandmarkDeckJoinHeight || !NodeOfNetwork(em, node, network))
                    {
                        continue;
                    }

                    ulong id = em.HasComponent<PersistentId>(node) ? em.GetComponentData<PersistentId>(node).Value : ulong.MaxValue - 1;
                    if (d < bestSq - 1e-6f || (math.abs(d - bestSq) <= 1e-6f && id < bestId))
                    {
                        best = node;
                        bestSq = d;
                        bestId = id;
                    }
                }
            }

            if (best != Entity.Null)
            {
                return best;
            }

            Entity segment = Entity.Null;
            float segmentT = 0f;
            float bestDistance = radius;
            bestId = ulong.MaxValue;
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity candidate in entities)
                {
                    RoadSegment data = em.GetComponentData<RoadSegment>(candidate);
                    float t = data.Curve.ClosestT(p);
                    float3 at = data.Curve.Position(t);
                    float d = math.sqrt(Bezier3.DistanceSqXZ(at, p));
                    if (d > bestDistance + 1e-4f || math.abs(at.y - p.y) > LandmarkDeckJoinHeight || SegmentCrossSection.Read(em, candidate).Network != network)
                    {
                        continue;
                    }

                    ulong id = em.HasComponent<PersistentId>(candidate) ? em.GetComponentData<PersistentId>(candidate).Value : ulong.MaxValue - 1;
                    if (d < bestDistance - 1e-4f || id < bestId)
                    {
                        segment = candidate;
                        segmentT = t;
                        bestDistance = d;
                        bestId = id;
                    }
                }
            }

            if (segment == Entity.Null)
            {
                return Entity.Null;
            }

            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            float along = segmentT * s.Length;
            if (along < radius) return s.Start;
            if (s.Length - along < radius) return s.End;
            return SplitSegment(em, segment, segmentT, touched);
        }

        /// <summary>Whether every segment at a node belongs to the network (a node with none does).</summary>
        static bool NodeOfNetwork(EntityManager em, Entity node, TrackNetwork network)
        {
            DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
            for (int i = 0; i < buffer.Length; i++)
            {
                if (!em.Exists(buffer[i].Segment) || SegmentCrossSection.Read(em, buffer[i].Segment).Network != network)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Removes the decks of the placed assets named (issue #591), as a
        /// demolished road or railway is removed: their segments, and the nodes
        /// left with nothing. What was built up to their ends stays. Returns the
        /// segments removed.
        /// </summary>
        public static int RemoveLandmarkDecks(EntityManager em, ICollection<int> assetIds)
        {
            if (assetIds == null || assetIds.Count == 0)
            {
                return 0;
            }

            // Its pipe and cable bridges first, as a removed utility line.
            int lines = OpenSkylines.Simulation.Utilities.UtilityEditor.RemoveCarriedRuns(em, assetIds);
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<LandmarkDeck>(), ComponentType.ReadOnly<RoadSegment>());
            if (query.IsEmpty)
            {
                return lines;
            }

            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<LandmarkDeck> owners = query.ToComponentDataArray<LandmarkDeck>(Allocator.Temp);
            var touched = new HashSet<Entity>();
            int removed = 0;
            for (int i = 0; i < entities.Length; i++)
            {
                if (!assetIds.Contains(owners[i].AssetId) || !em.Exists(entities[i]))
                {
                    continue;
                }

                RemoveSegment(em, entities[i], touched, removeOrphanNodes: true);
                removed++;
            }

            if (removed > 0)
            {
                Commit(em, touched);
            }

            return removed + lines;
        }

        /// <summary>Whether a segment is a landmark's deck, which the game does not draw.</summary>
        public static bool IsLandmarkDeck(EntityManager em, Entity segment) =>
            segment != Entity.Null && em.Exists(segment) && em.HasComponent<LandmarkDeck>(segment);

        /// <summary>The name of the landmark a deck segment (or utility run) belongs to, as its asset names it; "" when unknown.</summary>
        public static string LandmarkNameOf(EntityManager em, Entity deck)
        {
            int id = em.HasComponent<LandmarkDeck>(deck) ? em.GetComponentData<LandmarkDeck>(deck).AssetId
                : em.HasComponent<LandmarkUtilityRun>(deck) ? em.GetComponentData<LandmarkUtilityRun>(deck).AssetId : 0;
            if (id == 0 || AssetCatalog.Current == null) return string.Empty;
            foreach (Assets.PlacedAsset placed in Assets.PlacedAssets.All(em))
            {
                if (placed.Id != id) continue;
                AssetDefinition d = AssetCatalog.Current.Find(placed.AssetKey)?.Definition;
                return d == null ? string.Empty : !string.IsNullOrEmpty(d.RealName) ? d.RealName : d.Name;
            }

            return string.Empty;
        }

        /// <summary>
        /// Whether a node is the middle of a landmark's deck (only its decks meet
        /// there, two or more) standing more than <see cref="LandmarkDeckJoinHeight"/>
        /// above or below <paramref name="height"/>: a road drawn under the deck
        /// does not join it there (#591). A deck's free end is joinable at any
        /// height, as any road's end; ramps reach it.
        /// </summary>
        static bool LandmarkMiddleOutOfReach(EntityManager em, Entity node, float height)
        {
            if (node == Entity.Null || !em.HasBuffer<NodeSegment>(node)) return false;
            DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
            if (buffer.Length < 2) return false;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (!em.HasComponent<LandmarkDeck>(buffer[i].Segment)) return false;
            }

            return math.abs(em.GetComponentData<RoadNode>(node).Position.y - height) > LandmarkDeckJoinHeight;
        }

        /// <summary>
        /// <see cref="FindNode"/> for a new road's end at <paramref name="height"/>:
        /// the same node, except a landmark deck's middle out of reach of that
        /// level, which is passed over for the nearest other (#591).
        /// </summary>
        static Entity FindJoinableNode(EntityManager em, float3 p, float radius, float height)
        {
            Entity node = FindNode(em, p, radius);
            if (!LandmarkMiddleOutOfReach(em, node, height)) return node;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null;
            float bestSq = radius * radius;
            foreach (Entity e in entities)
            {
                float d = Bezier3.DistanceSqXZ(em.GetComponentData<RoadNode>(e).Position, p);
                if (d > bestSq || LandmarkMiddleOutOfReach(em, e, height)) continue;
                if (d < bestSq || best == Entity.Null || e.Index < best.Index)
                {
                    best = e;
                    bestSq = d;
                }
            }

            return best;
        }

        /// <summary>
        /// <see cref="FindSegment(EntityManager, float3, float, out float)"/> for a new
        /// road's end at <paramref name="height"/>: a landmark's deck is passed over
        /// unless it runs within <see cref="LandmarkDeckJoinHeight"/> of that level there (#591).
        /// </summary>
        static Entity FindJoinableSegment(EntityManager em, float3 p, float radius, float height, out float t)
        {
            Entity segment = FindSegment(em, p, radius, out t);
            if (segment == Entity.Null || !em.HasComponent<LandmarkDeck>(segment)
                || math.abs(em.GetComponentData<RoadSegment>(segment).Curve.Position(t).y - height) <= LandmarkDeckJoinHeight)
            {
                return segment;
            }

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null;
            float bestDistance = radius;
            t = 0f;
            foreach (Entity e in entities)
            {
                Bezier3 curve = em.GetComponentData<RoadSegment>(e).Curve;
                float ct = curve.ClosestT(p);
                float3 at = curve.Position(ct);
                float d = math.sqrt(Bezier3.DistanceSqXZ(at, p));
                if (d > bestDistance) continue;
                if (em.HasComponent<LandmarkDeck>(e) && math.abs(at.y - height) > LandmarkDeckJoinHeight) continue;
                if (d < bestDistance || best == Entity.Null || e.Index < best.Index)
                {
                    best = e;
                    bestDistance = d;
                    t = ct;
                }
            }

            return best;
        }
    }

    /// <summary>
    /// A utility line that is a placed landmark's pipe or cable bridge (issue
    /// #591, a <c>[deck-*]</c> with <c>network = "utility"</c>): an ordinary
    /// line of its network, removed with the asset. Saved by roads.landmark-decks.
    /// </summary>
    public struct LandmarkUtilityRun : IComponentData
    {
        public int AssetId;
        public byte Deck;
    }
}
