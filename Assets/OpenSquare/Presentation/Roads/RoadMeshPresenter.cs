using System.Collections.Generic;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Sky;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Traffic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.Presentation.Roads
{
    /// <summary>
    /// Keeps one mesh per road segment and per junction in step with the road
    /// graph. Only meshes whose segment or node revision changed are rebuilt.
    /// Reads simulation data, never writes it.
    /// </summary>
    public sealed class RoadMeshPresenter : MonoBehaviour
    {
        sealed class View
        {
            public GameObject GameObject;
            public Mesh Mesh;
            public MeshRenderer Renderer;
            public uint Revision;
            public bool Seen;

            /// <summary>The turn pockets it was drawn with (#563), so a segment is drawn again when the lanes give it new ones.</summary>
            public int Pockets;

            /// <summary>The submesh (and material index) of its carriageway's surface, which snow whitens.</summary>
            public int Carriageway;
        }

        readonly Dictionary<Entity, View> m_Segments = new Dictionary<Entity, View>();
        readonly Dictionary<Entity, View> m_Nodes = new Dictionary<Entity, View>();
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        readonly List<RoadMeshBuilder.JunctionArm> m_Arms = new List<RoadMeshBuilder.JunctionArm>();

        World m_World;
        EntityQuery m_NetworkQuery;
        EntityQuery m_SegmentQuery;
        EntityQuery m_NodeQuery;
        uint m_BuiltVersion;
        Material[] m_Materials;
        Transform m_SegmentRoot;
        Transform m_NodeRoot;

        public int SegmentViewCount => m_Segments.Count;

        public static Material[] CreateRoadMaterials() => new[]
        {
            CityMaterials.Lit(new Color(0.22f, 0.22f, 0.24f)),
            CityMaterials.Lit(new Color(0.62f, 0.61f, 0.58f)),
            CityMaterials.Lit(new Color(0.92f, 0.92f, 0.88f), 0.3f),
            CityMaterials.Lit(new Color(0.43f, 0.40f, 0.36f)),          // ballast
            CityMaterials.Lit(new Color(0.55f, 0.56f, 0.58f), 0.7f),    // rails
            CityMaterials.Lit(new Color(0.36f, 0.52f, 0.28f)),          // grass under tram track
            // Carriageway surfaces other than asphalt, in RoadMeshBuilder's submesh order.
            // Concrete is paler and cooler than the warm pavement grey (0.62) behind the kerbs, so the two read apart (#592).
            CityMaterials.Lit(new Color(0.74f, 0.75f, 0.76f)),          // concrete
            CityMaterials.Lit(new Color(0.37f, 0.33f, 0.30f)),          // setts
            CityMaterials.Lit(new Color(0.56f, 0.52f, 0.45f)),          // gravel
            CityMaterials.Lit(new Color(0.46f, 0.36f, 0.26f)),          // dirt
        };

        void Awake()
        {
            m_Materials = CreateRoadMaterials();
            m_SegmentRoot = new GameObject("Road Segments").transform;
            m_SegmentRoot.SetParent(transform, false);
            m_NodeRoot = new GameObject("Road Junctions").transform;
            m_NodeRoot.SetParent(transform, false);
        }

        TerrainMap m_DrapedOn;
        uint m_DrapedRevision;

        void LateUpdate()
        {
            // Roads drape on the ground: when it changes, rebuild them all.
            TerrainMap terrain = MapSession.Current;
            if (terrain != m_DrapedOn || (terrain != null && terrain.DeltaRevision != m_DrapedRevision))
            {
                m_DrapedOn = terrain;
                m_DrapedRevision = terrain?.DeltaRevision ?? 0;
                foreach (View view in m_Segments.Values) view.Revision = 0;
                foreach (View view in m_Nodes.Values) view.Revision = 0;
                m_BuiltVersion = 0;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            if (m_World != world)
            {
                ClearAll();
                m_World = world;
                m_NetworkQuery = em.CreateEntityQuery(typeof(RoadNetwork));
                m_SegmentQuery = em.CreateEntityQuery(typeof(RoadSegment));
                m_NodeQuery = em.CreateEntityQuery(typeof(RoadNode), typeof(NodeSegment));
                m_BuiltVersion = 0;
            }

            // The lanes are rebuilt a frame after a road edit: when they change, the junctions draw their track again.
            if (LaneNetworkSystem.Get(em)?.Network != m_LanesFor)
            {
                m_BuiltVersion = 0;
            }

            // A movable span opening or shut again (#564): its segment is drawn again with or without its deck.
            if (OpenSpansChanged())
            {
                m_BuiltVersion = 0;
            }

            if (!m_NetworkQuery.TryGetSingleton(out RoadNetwork network) || network.Version == m_BuiltVersion)
            {
                TintSnow(false);
                return;
            }

            m_BuiltVersion = network.Version;
            SyncSegments(em);
            SyncNodes(em);
            TintSnow(true);
        }

        // ------------------------------------------------------------ snow on the roads

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly Color AsphaltColor = new Color(0.22f, 0.22f, 0.24f);
        static readonly Color SnowColor = new Color(0.86f, 0.88f, 0.92f);
        MaterialPropertyBlock m_NoTint;
        readonly HashSet<Entity> m_Snowy = new HashSet<Entity>();
        readonly List<Entity> m_Thawed = new List<Entity>();
        MaterialPropertyBlock m_SnowBlock;
        uint m_SnowRevision;

        /// <summary>
        /// Whitens the carriageway (its surface's submesh) of each road with snow on it
        /// (<see cref="RoadSnowSession"/>), ploughed roads staying dark, with a
        /// property block on that one submesh; only when the snow changed or the
        /// meshes were rebuilt. Junctions are not tinted.
        /// </summary>
        void TintSnow(bool force)
        {
            uint revision = RoadSnowSession.Revision;
            if (!force && revision == m_SnowRevision)
            {
                return;
            }

            m_SnowRevision = revision;
            m_SnowBlock ??= new MaterialPropertyBlock();

            m_Thawed.Clear();
            foreach (Entity e in m_Snowy)
            {
                if (RoadSnowSession.CoverOf(e) <= 0.02f)
                {
                    m_Thawed.Add(e);
                }
            }

            m_SnowBlock.Clear();
            foreach (Entity e in m_Thawed)
            {
                m_Snowy.Remove(e);
                if (m_Segments.TryGetValue(e, out View view) && view.Renderer != null)
                {
                    view.Renderer.SetPropertyBlock(m_SnowBlock, view.Carriageway);
                }
            }

            foreach (KeyValuePair<Entity, RoadSnowCell> kv in RoadSnowSession.Cells)
            {
                float cover = RoadSnow.Cover(kv.Value);
                if (cover <= 0.02f || !m_Segments.TryGetValue(kv.Key, out View view) || view.Renderer == null)
                {
                    continue;
                }

                // On the carriageway's own surface: gravel, setts and earth roads whiten too, not only asphalt (#589).
                Material surface = view.Carriageway < m_Materials.Length ? m_Materials[view.Carriageway] : null;
                Color bare = surface != null && surface.HasProperty(BaseColorId) ? surface.GetColor(BaseColorId) : AsphaltColor;
                m_SnowBlock.SetColor(BaseColorId, Color.Lerp(bare, SnowColor, 0.85f * cover));
                view.Renderer.SetPropertyBlock(m_SnowBlock, view.Carriageway);
                m_Snowy.Add(kv.Key);
            }
        }

        void SyncSegments(EntityManager em)
        {
            using NativeArray<Entity> entities = m_SegmentQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = m_SegmentQuery.ToComponentDataArray<RoadSegment>(Allocator.Temp);

            foreach (View view in m_Segments.Values)
            {
                view.Seen = false;
            }

            CollectPockets(em);
            for (int i = 0; i < entities.Length; i++)
            {
                View view = GetOrCreate(m_Segments, entities[i], m_SegmentRoot, "Segment");
                view.Seen = true;
                int pockets = PocketsOf(entities[i]) * 31 + GapsOf(em, entities[i], segments[i]);
                if (view.Revision == segments[i].Revision && view.Revision != 0 && view.Pockets == pockets)
                {
                    continue;
                }

                view.Pockets = pockets;
                RoadSegment s = segments[i];
                m_Builder.Clear();
                m_Builder.Pockets.Clear();
                if (m_PocketCuts.TryGetValue(entities[i], out List<RoadMeshBuilder.PocketCut> cuts)) m_Builder.Pockets.AddRange(cuts);
                m_Builder.DeckGaps.Clear();
                m_Builder.DeckGaps.AddRange(m_Gaps);
                float trimmedLength = math.max(0.01f, s.Length - s.StartTrim - s.EndTrim);
                bool elevated = s.Vertical.Elevates();
                CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                int carriageway = RoadMeshBuilder.SurfaceSubMesh(RoadMeshBuilder.CarriagewaySurface(section));
                if (carriageway != view.Carriageway && view.Renderer != null)
                {
                    // Resurfaced: the snow tint belongs on the new surface's submesh (TintSnow runs after the rebuild).
                    m_NoTint ??= new MaterialPropertyBlock();
                    view.Renderer.SetPropertyBlock(m_NoTint, view.Carriageway);
                }

                view.Carriageway = carriageway;
                if (RoadNetworkEditor.IsLandmarkDeck(em, entities[i]))
                {
                    // A landmark's deck (#591): the landmark's model is the bridge, so nothing of the road is drawn.
                    m_Builder.Pockets.Clear();
                    m_Builder.DeckGaps.Clear();
                    m_Builder.ToMesh(view.Mesh);
                    view.Revision = math.max(1u, s.Revision);
                    continue;
                }

                List<RoadBridgeSpan> bridges = elevated ? RoadNetworkEditor.BridgeSpans(em, entities[i]) : null;
                if (!elevated && RoundaboutDesign.IsRing(section))
                {
                    // A roundabout's ring: its wedge of the island, and spiral markings where a road leaves at its end.
                    bool roadAtEnd = em.HasBuffer<NodeSegment>(s.End) && em.GetBuffer<NodeSegment>(s.End, isReadOnly: true).Length > 2;
                    m_Builder.AddRingSegment(s.TrimmedCurve, trimmedLength, s.Curve, section, roadAtEnd);
                }
                else
                {
                    m_Builder.AddSegment(s.TrimmedCurve, trimmedLength, section, deck: elevated, piers: bridges == null || bridges.Count == 0);
                }
                if (bridges != null && bridges.Count > 0)
                {
                    var path = new BridgePath(RoadGrading.CurveProfile(s.Curve));
                    var spans = new List<BridgeSpan>(bridges.Count);
                    foreach (RoadBridgeSpan b in bridges)
                    {
                        spans.Add(new BridgeSpan(path.AlongAt(b.T0), path.AlongAt(b.T1), b.Type, b.Above != 0));
                    }

                    if (RoadNetworkEditor.IsCarriedDeck(em, entities[i], out SharedStructure share))
                    {
                        // A deck carried by another structure (#34): the structure's towers, cables and arches are drawn
                        // once, with it. Beside it, only piers widened under it and a barrier; on another level, the truss
                        // between the decks (the structure's piers carry both).
                        if (share.Level == StructureLevel.Beside)
                        {
                            var plain = new List<BridgeSpan>(spans.Count);
                            foreach (BridgeSpan b in spans) plain.Add(new BridgeSpan(b.From, b.To, BridgeType.Viaduct));
                            m_Builder.AddBridges(path, plain, section.HalfWidth);
                        }

                        m_Builder.AddSharedDeck(path, spans, section.HalfWidth, share.Level, share.Offset, SegmentCrossSection.HalfWidth(em, share.Host));
                    }
                    else
                    {
                        m_Builder.AddBridges(path, spans, section.HalfWidth);
                    }
                }

                m_Builder.Pockets.Clear();
                m_Builder.DeckGaps.Clear();
                m_Builder.ToMesh(view.Mesh);
                view.Revision = math.max(1u, s.Revision);
            }

            RemoveUnseen(m_Segments);
        }

        readonly Dictionary<Entity, List<RoadMeshBuilder.PocketCut>> m_PocketCuts = new Dictionary<Entity, List<RoadMeshBuilder.PocketCut>>();

        /// <summary>
        /// The turn pockets the lane network built (#563, <c>NetLane.Pocket</c>), by segment: the
        /// strip each takes, the side of the lane it widens out of, and where its taper and full
        /// width start along the segment (lane curves run the way their traffic does).
        /// </summary>
        void CollectPockets(EntityManager em)
        {
            foreach (List<RoadMeshBuilder.PocketCut> list in m_PocketCuts.Values) list.Clear();
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            if (lanes?.Network == null || lanes.Segments == null) return;
            NetLane[] all = lanes.Network.Lanes;
            for (int i = 0; i < all.Length; i++)
            {
                NetLane pocket = all[i];
                if (!pocket.Pocket || pocket.PocketParent < 0 || pocket.PocketParent >= all.Length) continue;
                if (pocket.Segment < 0 || pocket.Segment >= lanes.Segments.Length) continue;
                NetLane parent = all[pocket.PocketParent];
                float total = math.max(0.1f, parent.Length);
                float full = 1f - math.saturate(pocket.Length / total);
                var cut = new RoadMeshBuilder.PocketCut
                {
                    Strip = pocket.Index,
                    FromLeft = parent.Index < pocket.Index,
                    AtStart = parent.Direction == LaneDirection.Backward,
                    FullFrom = full,
                    TaperFrom = math.max(0f, full - pocket.PocketTaper / total),
                };
                Entity segment = lanes.Segments[pocket.Segment];
                if (!m_PocketCuts.TryGetValue(segment, out List<RoadMeshBuilder.PocketCut> list)) m_PocketCuts[segment] = list = new List<RoadMeshBuilder.PocketCut>();
                list.Add(cut);
            }
        }

        readonly HashSet<string> m_OpenSpans = new HashSet<string>();
        readonly List<float2> m_Gaps = new List<float2>();
        int m_OpenStamp;

        /// <summary>The road-built movable spans not shut now (opening, open or closing), by their site's key; true when that changed.</summary>
        bool OpenSpansChanged()
        {
            int stamp = 17;
            m_OpenSpans.Clear();
            foreach (Core.Roads.Bridges.MovableBridge b in MovableBridgeSession.Bridges.All)
            {
                if (b.Site.Key == null || !b.Site.Key.StartsWith("road:", System.StringComparison.Ordinal)) continue;
                if (b.Phase != Core.Roads.Bridges.MovablePhase.Opening && b.Phase != Core.Roads.Bridges.MovablePhase.Open && b.Phase != Core.Roads.Bridges.MovablePhase.Closing) continue;
                m_OpenSpans.Add(b.Site.Key);
                stamp = stamp * 31 + b.Site.Key.GetHashCode();
            }

            bool changed = stamp != m_OpenStamp;
            m_OpenStamp = stamp;
            return changed;
        }

        /// <summary>
        /// The deck gaps of a segment (<see cref="m_Gaps"/>, along its trimmed curve): each of its
        /// movable spans that is not shut (<c>MovableBridgeSystem</c>'s site key, <c>road:segment:span</c>),
        /// and a stamp of them, 0 for none.
        /// </summary>
        int GapsOf(EntityManager em, Entity segment, in RoadSegment s)
        {
            m_Gaps.Clear();
            if (m_OpenSpans.Count == 0 || !s.Vertical.Elevates()) return 0;
            List<RoadBridgeSpan> spans = RoadNetworkEditor.BridgeSpans(em, segment);
            if (spans == null || spans.Count == 0) return 0;
            ulong key = LaneNetworkSystem.SegmentKey(em, segment);
            float t0 = s.StartT, t1 = s.EndT, range = math.max(1e-4f, t1 - t0);
            int stamp = 0;
            for (int k = 0; k < spans.Count; k++)
            {
                if (!spans[k].Type.IsMovable() || !m_OpenSpans.Contains($"road:{key}:{k}")) continue;
                m_Gaps.Add(new float2(math.saturate((spans[k].T0 - t0) / range), math.saturate((spans[k].T1 - t0) / range)));
                stamp = stamp * 31 + k + 1;
            }

            return stamp;
        }

        /// <summary>A stamp of a segment's pockets, 0 for none.</summary>
        int PocketsOf(Entity segment)
        {
            if (!m_PocketCuts.TryGetValue(segment, out List<RoadMeshBuilder.PocketCut> list) || list.Count == 0) return 0;
            int hash = 17;
            foreach (RoadMeshBuilder.PocketCut c in list)
            {
                hash = hash * 31 + c.Strip;
                hash = hash * 31 + (c.FromLeft ? 1 : 0) + (c.AtStart ? 2 : 0);
                hash = hash * 31 + (int)(c.FullFrom * 10000f);
                hash = hash * 31 + (int)(c.TaperFrom * 10000f);
            }

            return hash == 0 ? 1 : hash;
        }

        void SyncNodes(EntityManager em)
        {
            using NativeArray<Entity> entities = m_NodeQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadNode> nodes = m_NodeQuery.ToComponentDataArray<RoadNode>(Allocator.Temp);

            foreach (View view in m_Nodes.Values)
            {
                view.Seen = false;
            }

            // New lanes: draw every junction again, for the track through it.
            if (RefreshJunctions(em))
            {
                foreach (View view in m_Nodes.Values) view.Revision = 0;
            }

            for (int i = 0; i < entities.Length; i++)
            {
                View view = GetOrCreate(m_Nodes, entities[i], m_NodeRoot, "Junction");
                view.Seen = true;
                if (view.Revision == nodes[i].Revision && view.Revision != 0)
                {
                    continue;
                }

                m_Arms.Clear();
                DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(entities[i], isReadOnly: true);
                bool landmarkOnly = buffer.Length > 0;
                for (int k = 0; k < buffer.Length && landmarkOnly; k++) landmarkOnly = RoadNetworkEditor.IsLandmarkDeck(em, buffer[k].Segment);
                if (landmarkOnly)
                {
                    // Between a landmark's own decks (#591): its model draws the deck.
                    m_Builder.Clear();
                    m_Builder.ToMesh(view.Mesh);
                    view.Revision = math.max(1u, nodes[i].Revision);
                    continue;
                }

                for (int k = 0; k < buffer.Length; k++)
                {
                    RoadSegment s = em.GetComponentData<RoadSegment>(buffer[k].Segment);
                    bool atStart = s.Start == entities[i];
                    CrossSection section = SegmentCrossSection.Read(em, buffer[k].Segment);
                    float2 carriageway = section.CarriagewayEdges();
                    float half = section.HalfWidth;
                    if (math.all(carriageway == float2.zero))
                    {
                        carriageway = new float2(-0.01f, 0.01f); // A footway: all pavement.
                    }

                    m_Arms.Add(new RoadMeshBuilder.JunctionArm
                    {
                        End = s.Curve.Position(atStart ? s.StartT : s.EndT),
                        Direction = RoadGeometry.ArmDirection(s.Curve, atStart),
                        // Looking away from the junction, a segment's right side is its left at its End.
                        Carriageway = atStart ? carriageway : -carriageway.yx,
                        Outer = new float2(-half, half),
                        Track = section.Network != TrackNetwork.Road,
                        Surface = RoadMeshBuilder.CarriagewaySurface(section),
                    });
                }

                m_Builder.Clear();
                // Where elevated roads meet in the air, the junction is a deck at the node's height.
                float3 at = nodes[i].Position;
                bool inTheAir = at.y - MapSession.GroundHeight(at.x, at.z) >= 2f;
                m_Builder.AddJunction(at, m_Arms, deck: inTheAir);
                AddTrackThrough(entities[i]);
                m_Builder.ToMesh(view.Mesh);
                view.Revision = math.max(1u, nodes[i].Revision);
            }

            RemoveUnseen(m_Nodes);
        }

        LaneNetwork m_LanesFor;
        readonly Dictionary<Entity, int> m_JunctionOf = new Dictionary<Entity, int>();

        /// <summary>The lane network's junction for each road node, refreshed when the lanes are rebuilt (they lag a road edit by a frame).</summary>
        bool RefreshJunctions(EntityManager em)
        {
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            if (lanes?.Network == m_LanesFor)
            {
                return false;
            }

            m_LanesFor = lanes?.Network;
            m_JunctionOf.Clear();
            if (m_LanesFor != null && lanes.Nodes != null)
            {
                for (int j = 0; j < m_LanesFor.Junctions.Length; j++)
                {
                    int node = m_LanesFor.Junctions[j].Node;
                    if (node >= 0 && node < lanes.Nodes.Length) m_JunctionOf[lanes.Nodes[node]] = j;
                }
            }

            return true;
        }

        /// <summary>Rails (and sleepers, or crossing panels) along every railway and tram turn through the node's junction.</summary>
        void AddTrackThrough(Entity node)
        {
            if (m_LanesFor == null || !m_JunctionOf.TryGetValue(node, out int j))
            {
                return;
            }

            NetJunction junction = m_LanesFor.Junctions[j];
            bool anyRoad = false;
            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                NetTurn turn = m_LanesFor.Turns[t];
                anyRoad |= !m_LanesFor.Lanes[turn.From].Type.IsTrack() && m_LanesFor.Lanes[turn.From].Type.IsForMovingVehicles();
            }

            for (int t = junction.TurnStart; t < junction.TurnStart + junction.TurnCount; t++)
            {
                NetTurn turn = m_LanesFor.Turns[t];
                NetLane from = m_LanesFor.Lanes[turn.From];
                if (!from.Type.IsTrack() || m_LanesFor.Lanes[turn.To].Type != from.Type)
                {
                    continue;
                }

                float gauge = (from.GaugeMm > 0 ? from.GaugeMm : 1435) / 1000f;
                m_Builder.AddTrackThrough(turn.Curve, gauge, onBallast: from.Type == LaneType.Rail && !anyRoad, crossing: from.Type == LaneType.Rail && anyRoad);
            }
        }

        View GetOrCreate(Dictionary<Entity, View> views, Entity entity, Transform parent, string label)
        {
            if (views.TryGetValue(entity, out View view))
            {
                return view;
            }

            var go = new GameObject($"{label} {entity.Index}");
            go.transform.SetParent(parent, false);
            var mesh = new Mesh { name = go.name };
            mesh.MarkDynamic();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = m_Materials;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            view = new View { GameObject = go, Mesh = mesh, Renderer = renderer };
            views.Add(entity, view);
            return view;
        }

        static readonly List<Entity> s_Remove = new List<Entity>();

        static void RemoveUnseen(Dictionary<Entity, View> views)
        {
            s_Remove.Clear();
            foreach (KeyValuePair<Entity, View> pair in views)
            {
                if (!pair.Value.Seen)
                {
                    s_Remove.Add(pair.Key);
                }
            }

            foreach (Entity entity in s_Remove)
            {
                Destroy(views[entity].GameObject);
                Destroy(views[entity].Mesh);
                views.Remove(entity);
            }
        }

        void ClearAll()
        {
            foreach (View view in m_Segments.Values)
            {
                Destroy(view.GameObject);
                Destroy(view.Mesh);
            }

            foreach (View view in m_Nodes.Values)
            {
                Destroy(view.GameObject);
                Destroy(view.Mesh);
            }

            m_Segments.Clear();
            m_Nodes.Clear();
        }

        void OnDestroy() => ClearAll();
    }
}
