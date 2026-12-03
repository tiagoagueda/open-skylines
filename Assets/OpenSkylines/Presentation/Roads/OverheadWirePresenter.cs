using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// The wires over streets that carry them (<see cref="CrossSection.Overhead"/>):
    /// tram contact wires over each tram track and twin trolleybus wires over
    /// the kerbside lane each way, hung from span wires between pairs of masts
    /// on the pavements. A street with tram wires only hangs them from tram
    /// poles where those reach: a centre pole on a reservation between two
    /// tracks, otherwise a side pole at the kerb for each track, its bracket
    /// arm stretched or shortened a little to the track (span wires where the
    /// track lies too far from either kerb for a bracket). The wires sag a little between masts, and where the
    /// street rises between two mast pairs so far that a wire would come
    /// nearer than <see cref="OverheadSpans.TractionClearance"/> to the
    /// carriageway, another pair is put up where it comes closest. Display
    /// only; rebuilt when the roads or the ground change.
    /// </summary>
    public sealed class OverheadWirePresenter : MonoBehaviour
    {
        /// <summary>Usual distance between mast pairs along a street, metres.</summary>
        public const float MastSpacing = 30f;

        /// <summary>Heights above the carriageway, metres: tram contact wire, trolleybus wires, the span wire across, the masts.</summary>
        public const float TramWireHeight = 6.0f, TrolleyWireHeight = 5.8f, SpanWireHeight = 7.0f, MastHeight = 8.5f;

        /// <summary>
        /// How far a tram contact wire is pulled to either side of the track's
        /// centre at each mast, alternately, metres: the zigzag (stagger) that
        /// sweeps the wire across the pantograph's carbon strip so it wears
        /// evenly. Trolleybus wires run straight: their shoes slide along them.
        /// </summary>
        public const float TramStagger = 0.2f;

        /// <summary>Railway catenary: contact wire and messenger above the rail, and the contact wire's zigzag either side, metres.</summary>
        public const float RailContactHeight = 5.5f, RailMessengerHeight = 6.7f, RailStagger = 0.3f;

        /// <summary>Half the gap between the two trolleybus wires (positive and negative feed), metres.</summary>
        public const float TrolleyWireHalfGap = 0.3f;

        /// <summary>How far outside the kerb a mast stands, metres.</summary>
        const float MastFromKerb = 0.6f;

        /// <summary>
        /// The mast model (core.europe-catenary): its +Z faces the street, the
        /// mast stands 0.125 m behind the model's origin and the span wire's
        /// eye is 0.6 m in front of the mast at <see cref="SpanWireHeight"/>.
        /// Plain boxes when the pack is missing. Trolleybus streets, and tram
        /// streets whose track no tram pole reaches.
        /// </summary>
        const string MastModel = "core.europe-catenary/trolleybus-span-pole";

        /// <summary>
        /// The tram poles (core.europe-catenary). The side pole stands
        /// <see cref="SidePoleBehindOrigin"/> behind its model's origin with its
        /// bracket arm along +Z, the contact wire <see cref="SideReach"/> out from
        /// the pole; the centre pole stands on its origin, its two arms along
        /// ±Z holding the wires <see cref="CentreArm"/> either side.
        /// </summary>
        const string TramSidePoleModel = "core.europe-catenary/tram-side-pole", TramCentrePoleModel = "core.europe-catenary/tram-centre-pole";
        const float SidePoleBehindOrigin = 1.975f, SideReach = 4.0f, CentreArm = 1.6f;

        /// <summary>How much a tram pole's arms may be stretched or shortened along their length to reach the track.</summary>
        const float SideStretchMin = 0.6f, SideStretchMax = 1.6f, CentreStretchMin = 0.75f, CentreStretchMax = 1.5f;

        /// <summary>
        /// A railway's masts: an H-beam beside each track, its cantilever
        /// reaching <see cref="CantileverReach"/> over to the wires; the mast
        /// stands <see cref="CantileverMastBehindOrigin"/> behind the model's origin.
        /// </summary>
        const string RailMastModel = "core.europe-catenary/rail-cantilever-mast";
        const float CantileverReach = 3f, CantileverMastBehindOrigin = 1.45f;
        const float MastBehindOrigin = 0.125f, EyeBeforeMast = 0.6f;

        /// <summary>
        /// Supports shared by several tracks (#436, attachment points in
        /// Tools/assets/europe_catenary.py): a twin cantilever mast between two
        /// tracks <see cref="TwinSpacing"/> apart, portals over two tracks that
        /// far apart and over four (<see cref="Portal4Spread"/> between the outer
        /// ones), each stretched across to the tracks it stands over.
        /// </summary>
        const string TwinMastModel = "core.europe-catenary/rail-twin-cantilever-mast";
        const string Portal2Model = "core.europe-catenary/rail-portal-2-track", Portal4Model = "core.europe-catenary/rail-portal-4-track";
        const float TwinSpacing = 4.5f, Portal4Spread = 13.5f;
        const float TwinStretchMin = 0.8f, TwinStretchMax = 1.5f, PortalStretchMin = 0.6f, PortalStretchMax = 2.2f;

        /// <summary>
        /// The mast where a wire section ends (#436): every
        /// <see cref="TensionLength"/> metres along a line and at the line's
        /// ends and junctions, beside each track like a cantilever mast, the
        /// mast <see cref="TensionMastBeforeOrigin"/> in front of the model's origin.
        /// </summary>
        const string TensionMastModel = "core.europe-catenary/rail-tension-mast";
        public const float TensionLength = 1400f;
        const float TensionMastBeforeOrigin = 0.975f;

        /// <summary>
        /// A trolleybus street with one wire pair, along one side (#436): bracket
        /// poles at that kerb, their arm reaching <see cref="BracketReach"/> to
        /// the middle of the pair, the pole <see cref="BracketPoleBehindOrigin"/> behind the model's origin.
        /// </summary>
        const string BracketPoleModel = "core.europe-catenary/trolleybus-bracket-pole";
        const float BracketReach = 4.5f, BracketPoleBehindOrigin = 2.275f, BracketStretchMin = 0.6f, BracketStretchMax = 1.6f;

        const int Wire = 0, Mast = 1, Buckets = 2;
        const int WirePieces = 4;
        const int MaxAddedMasts = 16;

        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(Buckets);
        Mesh m_Mesh;
        Material m_WireMaterial;
        Material m_MastMaterial;
        uint m_BuiltVersion = uint.MaxValue;
        uint m_BuiltTerrain = uint.MaxValue;
        int m_BuiltCatalog = -1;
        uint m_MastKey;
        uint m_RailMastKey;
        uint m_TramSideKey, m_TramCentreKey;
        uint m_TwinKey, m_Portal2Key, m_Portal4Key, m_TensionKey, m_BracketKey;
        readonly List<(uint key, Matrix4x4 world)> m_TramPoles = new List<(uint, Matrix4x4)>();
        readonly List<(Vector3 position, float yaw)> m_Masts = new List<(Vector3, float)>();
        readonly List<(Vector3 position, float yaw)> m_RailMasts = new List<(Vector3, float)>();

        /// <summary>Railway portals, twin and tension masts and trolleybus bracket poles (#436).</summary>
        readonly List<(uint key, Matrix4x4 world)> m_Placed = new List<(uint, Matrix4x4)>();

        /// <summary>Every mast, pole and portal as models, cached until the wires are rebuilt (#555).</summary>
        readonly ModelSet m_Supports = new ModelSet();

        /// <summary>For each railway segment with catenary, how far along its line (from the last end or junction) it starts and whether the line runs from its end to its start.</summary>
        readonly Dictionary<Entity, (float start, bool reversed)> m_Chain = new Dictionary<Entity, (float, bool)>();

        /// <summary>How many railway segments with catenary meet at each node: 2 where a line runs on, anything else an end or a junction.</summary>
        readonly Dictionary<Entity, int> m_CatenaryDegree = new Dictionary<Entity, int>();

        // Wire tips at the first mouth of a two-arm railway joint, in lane order.
        readonly Dictionary<Entity, (bool atStart, float3[] tips)> m_RailWireEnds = new Dictionary<Entity, (bool, float3[])>();

        void Awake()
        {
            m_Mesh = new Mesh { name = "Overhead wires" };
            m_Mesh.MarkDynamic();
            m_WireMaterial = CityMaterials.Lit(new Color(0.16f, 0.16f, 0.17f));
            m_MastMaterial = CityMaterials.Lit(new Color(0.42f, 0.45f, 0.46f));
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            uint version = RoadNetworkEditor.GetVersion(em);
            uint terrain = MapSession.Current?.DeltaRevision ?? 0;
            if (version != m_BuiltVersion || terrain != m_BuiltTerrain || AssetCatalog.Generation != m_BuiltCatalog)
            {
                m_BuiltVersion = version;
                m_BuiltTerrain = terrain;
                m_BuiltCatalog = AssetCatalog.Generation;
                Rebuild(em);
            }

            m_Supports.Draw();

            if (m_Mesh.subMeshCount < Buckets) return;
            if (m_Mesh.GetSubMesh(Wire).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_WireMaterial), m_Mesh, Wire, Matrix4x4.identity);
            if (m_Mesh.GetSubMesh(Mast).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_MastMaterial), m_Mesh, Mast, Matrix4x4.identity);
        }

        void Rebuild(EntityManager em)
        {
            m_Builder.Clear();
            m_Masts.Clear();
            m_RailMasts.Clear();
            m_TramPoles.Clear();
            m_Placed.Clear();
            AssetCatalog catalog = AssetCatalog.Current;
            m_TramSideKey = catalog?.Find(TramSidePoleModel)?.Key ?? 0;
            m_TramCentreKey = catalog?.Find(TramCentrePoleModel)?.Key ?? 0;
            CatalogAsset mast = catalog?.Find(MastModel);
            m_MastKey = mast?.Key ?? 0;
            m_RailMastKey = catalog?.Find(RailMastModel)?.Key ?? 0;
            m_TwinKey = catalog?.Find(TwinMastModel)?.Key ?? 0;
            m_Portal2Key = catalog?.Find(Portal2Model)?.Key ?? 0;
            m_Portal4Key = catalog?.Find(Portal4Model)?.Key ?? 0;
            m_TensionKey = catalog?.Find(TensionMastModel)?.Key ?? 0;
            m_BracketKey = catalog?.Find(BracketPoleModel)?.Key ?? 0;
            using EntityQuery query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            var sections = new CrossSection[entities.Length];
            // A landmark's decks (#591) carry the wires its model draws: no masts of the game's own on them.
            for (int i = 0; i < entities.Length; i++) sections[i] = RoadNetworkEditor.IsLandmarkDeck(em, entities[i]) ? null : SegmentCrossSection.Read(em, entities[i]);
            m_RailWireEnds.Clear();
            ChainCatenary(entities, segments, sections);
            var junctions = new Dictionary<Entity, List<TrolleyArm>>();
            var order = new List<Entity>();
            for (int i = 0; i < entities.Length; i++)
            {
                CrossSection section = sections[i];
                if (section == null)
                {
                    continue;
                }

                Bezier3 curve = segments[i].TrimmedCurve;
                AddArm(junctions, order, segments[i].Start, curve, section, atEnd: false);
                AddArm(junctions, order, segments[i].End, curve, section, atEnd: true);
                if (section.Overhead == OverheadWires.None)
                {
                    continue;
                }

                AddStreet(em, entities[i], segments[i], curve, section);
            }

            foreach (Entity node in order)
            {
                AddTrolleyJunction(junctions[node]);
            }

            m_Builder.ToMesh(m_Mesh);

            m_Supports.Clear();
            foreach ((Vector3 position, float yaw) in m_Masts) m_Supports.Add(m_MastKey, position, yaw);
            foreach ((Vector3 position, float yaw) in m_RailMasts) m_Supports.Add(m_RailMastKey, position, yaw);
            foreach ((uint key, Matrix4x4 pole) in m_TramPoles) m_Supports.Add(key, pole);
            foreach ((uint key, Matrix4x4 world) in m_Placed) m_Supports.Add(key, world);
        }

        /// <summary>
        /// Follows each railway line with catenary from its ends and junctions
        /// (nodes where other than two such segments meet), noting how far along
        /// the line each segment starts, so tension masts stand every
        /// <see cref="TensionLength"/> along the line whatever its segments.
        /// </summary>
        void ChainCatenary(NativeArray<Entity> entities, NativeArray<RoadSegment> segments, CrossSection[] sections)
        {
            m_Chain.Clear();
            m_CatenaryDegree.Clear();
            var wired = new List<int>();
            var atNode = new Dictionary<Entity, List<int>>();
            for (int i = 0; i < entities.Length; i++)
            {
                CrossSection s = sections[i];
                if (s == null || s.Network != TrackNetwork.Rail || (s.Overhead & OverheadWires.RailCatenary) == 0) continue;
                wired.Add(i);
                foreach (Entity node in new[] { segments[i].Start, segments[i].End })
                {
                    if (node == Entity.Null) continue;
                    if (!atNode.TryGetValue(node, out List<int> list)) atNode[node] = list = new List<int>();
                    list.Add(i);
                    m_CatenaryDegree[node] = list.Count;
                }
            }

            var done = new HashSet<int>();
            void Walk(Entity node, int segment)
            {
                float along = 0f;
                while (segment >= 0 && done.Add(segment))
                {
                    bool reversed = segments[segment].Start != node;
                    m_Chain[entities[segment]] = (along, reversed);
                    along += segments[segment].TrimmedCurve.Length();
                    node = reversed ? segments[segment].Start : segments[segment].End;
                    if (node == Entity.Null || !atNode.TryGetValue(node, out List<int> next) || next.Count != 2) break;
                    segment = next[0] == segment ? next[1] : next[0];
                }
            }

            // From every end and junction first, then round any loop with neither.
            foreach (int i in wired)
            {
                foreach (Entity node in new[] { segments[i].Start, segments[i].End })
                {
                    if (!done.Contains(i) && (node == Entity.Null || CatenaryDegree(node) != 2)) Walk(node, i);
                }
            }

            foreach (int i in wired)
            {
                if (!done.Contains(i)) Walk(segments[i].Start, i);
            }
        }

        int CatenaryDegree(Entity node) => node != Entity.Null && m_CatenaryDegree.TryGetValue(node, out int n) ? n : 0;

        // ------------------------------------------------- trolleybus junctions

        /// <summary>Metres from the junction's mouth to a turnout or merge, and the length of a pole funnel.</summary>
        const float FrogSetBack = 1.5f, FunnelLength = 4f, FunnelHalfWidth = 1.6f, FunnelDrop = 0.4f;

        /// <summary>A street at a junction, for the trolleybus wires: where its wires come in and go out, and which way it leaves.</summary>
        struct TrolleyArm
        {
            public bool Wired, HasIn, HasOut;
            public float3 Mouth, Outward, InPoint, OutPoint;
        }

        /// <summary>
        /// Notes one end of a street at its junction: every street that
        /// trolleybuses could use counts, wired or not, so wires end (and pole
        /// funnels start) where a wired street meets one without wires.
        /// </summary>
        static void AddArm(Dictionary<Entity, List<TrolleyArm>> junctions, List<Entity> order, Entity node, in Bezier3 curve, CrossSection section, bool atEnd)
        {
            if (node == Entity.Null || section.Network == TrackNetwork.Rail)
            {
                return;
            }

            float t = atEnd ? 1f : 0f;
            // Forward lanes run Start to End: at the End they come in, at the Start they go out.
            int inLane = Kerbside(section, atEnd ? LaneDirection.Forward : LaneDirection.Backward);
            int outLane = Kerbside(section, atEnd ? LaneDirection.Backward : LaneDirection.Forward);
            if (inLane < 0 && outLane < 0)
            {
                return;
            }

            float3 mouth = curve.Position(t), right = curve.Right(t);
            var arm = new TrolleyArm
            {
                Wired = (section.Overhead & OverheadWires.Trolleybus) != 0,
                HasIn = inLane >= 0,
                HasOut = outLane >= 0,
                Mouth = mouth,
                Outward = atEnd ? -curve.Direction(1f) : curve.Direction(0f),
                InPoint = inLane >= 0 ? mouth + right * section.LaneOffset(inLane) : mouth,
                OutPoint = outLane >= 0 ? mouth + right * section.LaneOffset(outLane) : mouth,
            };

            if (!junctions.TryGetValue(node, out List<TrolleyArm> arms))
            {
                junctions[node] = arms = new List<TrolleyArm>();
                order.Add(node);
            }

            arms.Add(arm);
        }

        /// <summary>
        /// The trolleybus wires through one junction (<see cref="TrolleyWires"/>):
        /// a pair from each wired approach to each other wired exit, turnouts
        /// where an approach's wires split, merges where they join, crossing
        /// pieces where two pairs cross, and where wired streets meet unwired
        /// ones an end to the wires coming in and a pole funnel on those going out.
        /// </summary>
        void AddTrolleyJunction(List<TrolleyArm> geometry)
        {
            bool anyWired = false;
            float3 centre = float3.zero;
            foreach (TrolleyArm a in geometry)
            {
                anyWired |= a.Wired;
                centre += a.Mouth;
            }

            if (!anyWired)
            {
                return;
            }

            centre /= geometry.Count;
            var arms = new List<TrolleyWires.Arm>(geometry.Count);
            foreach (TrolleyArm a in geometry)
            {
                float3 i = a.InPoint - centre, o = a.OutPoint - centre;
                arms.Add(new TrolleyWires.Arm
                {
                    Wired = a.Wired,
                    HasIn = a.HasIn,
                    InAngle = math.atan2(i.z, i.x),
                    HasOut = a.HasOut,
                    OutAngle = math.atan2(o.z, o.x),
                });
            }

            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            var up = new float3(0f, TrolleyWireHeight, 0f);
            var runs = new List<Bezier3>(plan.Runs.Count);
            foreach (TrolleyWires.Run run in plan.Runs)
            {
                TrolleyArm from = geometry[run.From], to = geometry[run.To];
                float3 p0 = from.InPoint + up, p1 = to.OutPoint + up;
                float reach = math.max(1f, math.distance(p0, p1) * 0.45f);
                var path = new Bezier3(p0, p0 - from.Outward * reach, p1 - to.Outward * reach, p1);
                runs.Add(path);
                foreach (float side in new[] { -TrolleyWireHalfGap, TrolleyWireHalfGap })
                {
                    Bezier3 wire = path.Offset(side);
                    float3 previous = wire.Position(0f);
                    for (int p = 1; p <= WirePieces * 2; p++)
                    {
                        float3 next = wire.Position(p / (float)(WirePieces * 2));
                        m_Builder.AddSpan(Wire, previous, next, 0.02f, true);
                        previous = next;
                    }
                }
            }

            foreach ((int arm, int _) in plan.Turnouts)
            {
                TrolleyArm a = geometry[arm];
                AddFrog(a.InPoint - a.Outward * FrogSetBack, a.Outward, new float3(0.9f, 0.12f, 1.6f));
            }

            foreach ((int arm, int _) in plan.Merges)
            {
                TrolleyArm a = geometry[arm];
                AddFrog(a.OutPoint - a.Outward * FrogSetBack, a.Outward, new float3(0.9f, 0.12f, 1.6f));
            }

            foreach ((int a, int b) in plan.Crossings)
            {
                if (Intersect(runs[a], runs[b], out float3 at))
                {
                    AddFrog(at - up, runs[a].Direction(0.5f), new float3(1.2f, 0.1f, 1.2f));
                }
            }

            foreach (int arm in plan.WireEnds)
            {
                // The wires coming in end at an insulated terminal: the poles come down here.
                TrolleyArm a = geometry[arm];
                AddFrog(a.InPoint, a.Outward, new float3(TrolleyWireHalfGap * 2f + 0.3f, 0.2f, 0.3f));
            }

            foreach (int arm in plan.PoleFunnels)
            {
                // The pole funnel: the wires going out splay back into the junction so the poles find them going up.
                TrolleyArm a = geometry[arm];
                float3 across = Bezier3.RightOf(a.Outward);
                float3 start = a.OutPoint + up, mouth = a.OutPoint - a.Outward * FunnelLength + up - new float3(0f, FunnelDrop, 0f);
                foreach (float side in new[] { -1f, 1f })
                {
                    m_Builder.AddSpan(Wire, start + across * (side * TrolleyWireHalfGap), mouth + across * (side * FunnelHalfWidth), 0.025f, true);
                }

                AddFrog(a.OutPoint, a.Outward, new float3(0.8f, 0.15f, 0.5f));
            }
        }

        /// <summary>A small fitting hung in the wires (turnout, merge, crossing, terminal), its top at the wire height.</summary>
        void AddFrog(float3 at, float3 along, float3 size)
        {
            float3 across = Bezier3.RightOf(math.normalizesafe(new float3(along.x, 0f, along.z), new float3(0f, 0f, 1f)));
            m_Builder.AddBoxAt(Wire, at, at.y + TrolleyWireHeight - size.y, math.atan2(across.z, -across.x), size);
        }

        /// <summary>Where two runs' centre lines cross, seen from above (the height between them), if they do.</summary>
        static bool Intersect(in Bezier3 a, in Bezier3 b, out float3 at)
        {
            const int Steps = 12;
            for (int i = 0; i < Steps; i++)
            {
                float3 a0 = a.Position(i / (float)Steps), a1 = a.Position((i + 1) / (float)Steps);
                for (int j = 0; j < Steps; j++)
                {
                    float3 b0 = b.Position(j / (float)Steps), b1 = b.Position((j + 1) / (float)Steps);
                    float2 r = a1.xz - a0.xz, s = b1.xz - b0.xz;
                    float denom = r.x * s.y - r.y * s.x;
                    if (math.abs(denom) < 1e-6f) continue;
                    float2 q = b0.xz - a0.xz;
                    float u = (q.x * s.y - q.y * s.x) / denom, v = (q.x * r.y - q.y * r.x) / denom;
                    if (u < 0f || u > 1f || v < 0f || v > 1f) continue;
                    at = (math.lerp(a0, a1, u) + math.lerp(b0, b1, v)) * 0.5f;
                    return true;
                }
            }

            at = default;
            return false;
        }

        /// <summary>The kerbside driving or bus lane of a direction, the one trolleybus wires hang over; -1 when the street has none that way.</summary>
        static int Kerbside(CrossSection section, LaneDirection direction)
        {
            int kerbside = -1;
            for (int i = 0; i < section.Lanes.Count; i++)
            {
                LaneSpec lane = section.Lanes[i];
                if ((lane.Type == LaneType.Driving || lane.Type == LaneType.Bus) && lane.Direction == direction &&
                    (kerbside < 0 || math.abs(section.LaneOffset(i)) > math.abs(section.LaneOffset(kerbside))))
                {
                    kerbside = i;
                }
            }

            return kerbside;
        }

        /// <summary>What the wires of a street hang from at one point (#34): masts on the ground, masts on a bridge's parapets, the roof of a tunnel.</summary>
        enum Mount
        {
            Ground,
            Deck,
            Tunnel,
        }

        /// <summary>How far in from a deck's edge its masts stand, on the parapet, metres.</summary>
        const float MastFromDeckEdge = 0.3f;

        /// <summary>What a point of a segment's wires hangs from: a tunnel's roof where it is in its tunnel, a deck's parapet where on a structure.</summary>
        static Mount MountAt(in RoadSegment segment, bool stretch, RoadClass roadClass, float3 p)
        {
            float ground = MapSession.GroundHeight(p.x, p.z);
            if (segment.Vertical.Tunnels() && (stretch || ground - p.y >= RoadEngineering.TunnelFrom(roadClass)))
            {
                return Mount.Tunnel;
            }

            return segment.Vertical.Elevates() && p.y - ground >= RoadEngineering.ViaductFrom ? Mount.Deck : Mount.Ground;
        }

        /// <summary>
        /// A wire's height in a tunnel: trolleybus and tram wires as low as in an
        /// underpass (<see cref="TunnelProfiles.TrolleyWireInTunnel"/>, <see cref="TunnelProfiles.TramWireInTunnel"/>),
        /// railway catenary lowered by the tunnel rules' reduction.
        /// </summary>
        static float TunnelHeight(float streetHeight) =>
            streetHeight == TrolleyWireHeight ? TunnelProfiles.TrolleyWireInTunnel
            : streetHeight == TramWireHeight ? TunnelProfiles.TramWireInTunnel
            : streetHeight - TunnelRules.Current.OverheadReductionInTunnel;

        /// <summary>
        /// The wires of one street: which lines run where across it, then masts, span wires and the wires between them.
        /// On a bridge the masts stand on its parapets; in a tunnel there are none: the wires hang lower, from
        /// brackets fixed to the roof (#34).
        /// </summary>
        void AddStreet(EntityManager em, Entity entity, in RoadSegment segment, in Bezier3 curve, CrossSection section)
        {
            var lines = WireLines(section);
            if (lines.Count == 0)
            {
                return;
            }

            List<float> stations = Stations(curve, lines);
            bool stretch = segment.Vertical.Tunnels() && UndergroundTunnels.IsStretch(em, entity);
            var mounts = new Mount[stations.Count];
            for (int k = 0; k < stations.Count; k++)
            {
                mounts[k] = MountAt(segment, stretch, section.Class, curve.Position(stations[k]));
            }

            bool sharedStart = false, sharedEnd = false;
            if (section.Network == TrackNetwork.Rail && section.Overhead == OverheadWires.RailCatenary)
            {
                sharedStart = JoinRailWires(em, segment.Start, true, curve, lines, 0, mounts[0]);
                sharedEnd = JoinRailWires(em, segment.End, false, curve, lines, stations.Count - 1, mounts[stations.Count - 1]);
            }

            if (section.Network == TrackNetwork.Rail)
            {
                AddRailMasts(curve, section, stations, mounts, TensionStations(entity, segment, curve, stations), sharedStart, sharedEnd);
            }

            float2 kerbs = section.CarriagewayEdges();
            float left = kerbs.x - MastFromKerb, right = kerbs.y + MastFromKerb;
            // Tram wires alone hang from tram poles; with trolleybus wires as well, everything hangs from span wires.
            bool tramPoles = (section.Overhead & OverheadWires.TramCatenary) != 0 && (section.Overhead & OverheadWires.Trolleybus) == 0;
            // Trolleybus wires one way only, without tram wires: bracket poles on that side (#436).
            float bracketOffset = 0f;
            bool bracketPoles = m_BracketKey != 0 && (section.Overhead & OverheadWires.Trolleybus) != 0 && (section.Overhead & OverheadWires.TramCatenary) == 0
                                && OneWirePair(section, out bracketOffset);
            for (int k = 0; k < stations.Count; k++)
            {
                float t = stations[k];
                float3 centre = curve.Position(t);
                float3 across = curve.Right(t);
                if ((k == 0 && sharedStart) || (k == stations.Count - 1 && sharedEnd)) continue;
                if (mounts[k] == Mount.Tunnel)
                {
                    AddRoofBracket(centre, across, lines);
                    continue;
                }

                if (section.Network == TrackNetwork.Rail) continue; // A railway hangs its wires from its own masts, no span wires.
                float yaw = math.atan2(across.z, -across.x);
                bool deck = mounts[k] == Mount.Deck;
                float footLeft = deck ? -section.HalfWidth + MastFromDeckEdge : left, footRight = deck ? section.HalfWidth - MastFromDeckEdge : right;
                if (tramPoles && AddTramPoles(centre, across, section, footLeft, footRight))
                {
                    continue;
                }

                if (bracketPoles && AddBracketPole(centre, across, bracketOffset, footLeft, footRight))
                {
                    continue;
                }

                float3 a = centre + across * footLeft;
                float3 b = centre + across * footRight;
                AddMast(a, across, centre.y, yaw);
                AddMast(b, -across, centre.y, yaw);
                float3 eyeA = a + across * (m_MastKey != 0 ? EyeBeforeMast : 0f), eyeB = b - across * (m_MastKey != 0 ? EyeBeforeMast : 0f);
                m_Builder.AddSpan(Wire, eyeA + new float3(0f, SpanWireHeight, 0f), eyeB + new float3(0f, SpanWireHeight, 0f), 0.02f, true);
            }

            foreach ((float offset, float height, float stagger) in lines)
            {
                for (int k = 1; k < stations.Count; k++)
                {
                    // Pulled alternately to either side at each mast (the zigzag), straight between.
                    float before = offset + (k % 2 == 0 ? stagger : -stagger), after = offset + (k % 2 == 0 ? -stagger : stagger);
                    float h0 = mounts[k - 1] == Mount.Tunnel ? TunnelHeight(height) : height;
                    float h1 = mounts[k] == Mount.Tunnel ? TunnelHeight(height) : height;
                    NVector3 from = N(curve.Position(stations[k - 1]) + curve.Right(stations[k - 1]) * before + new float3(0f, h0, 0f));
                    NVector3 to = N(curve.Position(stations[k]) + curve.Right(stations[k]) * after + new float3(0f, h1, 0f));
                    float3 previous = F(from);
                    for (int p = 1; p <= WirePieces; p++)
                    {
                        float3 next = F(OverheadSpans.WireAt(from, to, p / (float)WirePieces, OverheadSpans.TractionTautness));
                        m_Builder.AddSpan(Wire, previous, next, 0.02f, true);
                        previous = next;
                    }
                }
            }
        }

        // Connect the actual staggered contact and messenger wire tips across the trimmed part
        // of a simple joint. Retain separate supports at switches and changes of track count.
        bool JoinRailWires(EntityManager em, Entity node, bool atStart, in Bezier3 curve,
            List<(float offset, float height, float stagger)> lines, int station, Mount mount)
        {
            if (CatenaryDegree(node) != 2 || !em.HasBuffer<NodeSegment>(node) ||
                em.GetBuffer<NodeSegment>(node, isReadOnly: true).Length != 2) return false;

            float t = atStart ? 0f : 1f;
            float3 centre = curve.Position(t), across = curve.Right(t);
            var tips = new float3[lines.Count];
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                float offset = line.offset + (station % 2 == 0 ? -line.stagger : line.stagger);
                float height = mount == Mount.Tunnel ? TunnelHeight(line.height) : line.height;
                tips[i] = centre + across * offset + new float3(0f, height, 0f);
            }

            if (!m_RailWireEnds.TryGetValue(node, out var other))
            {
                m_RailWireEnds.Add(node, (atStart, tips));
                return false;
            }

            m_RailWireEnds.Remove(node);
            if (tips.Length != other.tips.Length) return false;
            for (int i = 0; i < tips.Length; i++)
            {
                // Both segments drawn towards (or away from) the joint: reverse the
                // tracks, keeping the contact and messenger wires within each pair.
                int j = atStart == other.atStart ? tips.Length - 2 - (i / 2) * 2 + i % 2 : i;
                if (math.distancesq(tips[i], other.tips[j]) > 1e-6f)
                    m_Builder.AddSpan(Wire, tips[i], other.tips[j], 0.02f, true);
            }

            return true;
        }

        /// <summary>
        /// A railway's masts at each station: one beside every track, on the
        /// outside of the formation (the right of a single track), its
        /// cantilever reaching back over the track to the wires.
        /// </summary>
        void AddRailMasts(in Bezier3 curve, CrossSection section, List<float> stations, Mount[] mounts, bool[] tension, bool sharedStart, bool sharedEnd)
        {
            var tracks = new List<float>();
            for (int i = 0; i < section.Lanes.Count; i++)
            {
                if (section.Lanes[i].Type == LaneType.Rail) tracks.Add(section.LaneOffset(i));
            }

            tracks.Sort();
            for (int k = 0; k < stations.Count; k++)
            {
                if ((k == 0 && sharedStart) || (k == stations.Count - 1 && sharedEnd)) continue;
                if (mounts[k] == Mount.Tunnel) continue; // Hung from the roof instead (AddRoofBracket).
                float t = stations[k];
                float3 centre = curve.Position(t);
                float3 across = curve.Right(t);
                // Where a wire section ends, a tension mast beside each track anchors its wires (#436).
                if (tension[k] && m_TensionKey != 0 && mounts[k] == Mount.Ground)
                {
                    foreach (float offset in tracks)
                    {
                        float side = offset >= 0f ? 1f : -1f;
                        float3 toward = -across * side;
                        float3 origin = centre + across * (offset + side * CantileverReach) - toward * TensionMastBeforeOrigin;
                        m_Placed.Add((m_TensionKey, Matrix4x4.TRS(new Vector3(origin.x, centre.y, origin.z), Quaternion.Euler(0f, AssetModels.YawOf(toward.xz), 0f), Vector3.one)));
                    }
                }

                // Two tracks share a twin mast between them, three or more a portal over them all (#436).
                if (mounts[k] == Mount.Ground && AddSharedSupport(centre, across, tracks)) continue;
                foreach (float offset in tracks)
                {
                    float side = offset >= 0f ? 1f : -1f;
                    // On a bridge the mast stands on the parapet, however near the track that is.
                    float reach = offset + side * CantileverReach;
                    if (mounts[k] == Mount.Deck) reach = math.clamp(reach, -section.HalfWidth + MastFromDeckEdge, section.HalfWidth - MastFromDeckEdge);
                    float3 foot = centre + across * reach;
                    float3 toward = -across * side;
                    if (m_RailMastKey != 0)
                    {
                        // The model's mast stands behind its origin: the origin goes that far towards the track, so the cantilever ends over it.
                        float3 origin = foot + toward * CantileverMastBehindOrigin;
                        m_RailMasts.Add((new Vector3(origin.x, centre.y, origin.z), AssetModels.YawOf(toward.xz)));
                    }
                    else
                    {
                        m_Builder.AddBoxAt(Mast, foot, centre.y, math.atan2(across.z, -across.x), new float3(0.3f, MastHeight, 0.3f));
                    }
                }
            }
        }

        /// <summary>
        /// One support for all of a railway's tracks at a station on the ground:
        /// two tracks a twin cantilever mast between them (a portal where they
        /// lie too close for a mast between), three tracks the two-track portal
        /// stretched over the outer ones, four or more the four-track portal.
        /// False, with nothing added, for a single track, a missing model or
        /// tracks too far apart: each track then gets its own mast.
        /// </summary>
        bool AddSharedSupport(float3 centre, float3 across, List<float> tracks)
        {
            int n = tracks.Count;
            if (n < 2) return false;
            float spread = tracks[n - 1] - tracks[0];
            float3 at = centre + across * ((tracks[0] + tracks[n - 1]) * 0.5f);
            at.y = centre.y;
            uint key = 0;
            float stretch = 0f;
            if (n == 2 && m_TwinKey != 0 && spread / TwinSpacing >= TwinStretchMin && spread / TwinSpacing <= TwinStretchMax)
            {
                key = m_TwinKey;
                stretch = spread / TwinSpacing;
            }
            else if (n >= 4 && m_Portal4Key != 0)
            {
                key = m_Portal4Key;
                stretch = spread / Portal4Spread;
            }
            else if (m_Portal2Key != 0)
            {
                key = m_Portal2Key;
                stretch = spread / TwinSpacing;
            }

            if (key == 0 || (key != m_TwinKey && (stretch < PortalStretchMin || stretch > PortalStretchMax))) return false;
            // The model's +Z runs across the tracks, its wires either side of the origin.
            m_Placed.Add((key, Matrix4x4.TRS(at, Quaternion.Euler(0f, AssetModels.YawOf(across.xz), 0f), new Vector3(1f, 1f, stretch))));
            return true;
        }

        /// <summary>
        /// The stations of a railway segment where a wire section ends: its ends
        /// where the line ends or meets a junction, and wherever the line has run
        /// another <see cref="TensionLength"/> since its last end.
        /// </summary>
        bool[] TensionStations(Entity entity, in RoadSegment segment, in Bezier3 curve, List<float> stations)
        {
            var tension = new bool[stations.Count];
            if (stations.Count == 0) return tension;
            if (CatenaryDegree(segment.Start) != 2) tension[0] = true;
            if (CatenaryDegree(segment.End) != 2) tension[stations.Count - 1] = true;
            if (!m_Chain.TryGetValue(entity, out (float start, bool reversed) chain)) return tension;
            float length = curve.Length();
            float Along(float t) => chain.start + length * (chain.reversed ? 1f - t : t);
            for (int k = 1; k < stations.Count; k++)
            {
                if (math.floor(Along(stations[k]) / TensionLength) != math.floor(Along(stations[k - 1]) / TensionLength))
                {
                    tension[chain.reversed ? k - 1 : k] = true;
                }
            }

            return tension;
        }

        /// <summary>Whether a street's trolleybus wires are one pair only (one way, or a kerbside lane one way only), and the pair's middle across the street.</summary>
        static bool OneWirePair(CrossSection section, out float offset)
        {
            int forward = Kerbside(section, LaneDirection.Forward), backward = Kerbside(section, LaneDirection.Backward);
            offset = forward >= 0 ? section.LaneOffset(forward) : backward >= 0 ? section.LaneOffset(backward) : 0f;
            return (forward >= 0) != (backward >= 0);
        }

        /// <summary>
        /// A trolleybus bracket pole at the kerb nearer the one wire pair, its
        /// arm stretched along its length to reach the pair. False, with nothing
        /// added, when it would stretch too far: span-wire masts then.
        /// </summary>
        bool AddBracketPole(float3 centre, float3 across, float pair, float footLeft, float footRight)
        {
            float foot = math.abs(pair - footLeft) <= math.abs(pair - footRight) ? footLeft : footRight;
            float stretch = math.abs(pair - foot) / BracketReach;
            if (stretch < BracketStretchMin || stretch > BracketStretchMax) return false;
            float3 toward = across * math.sign(pair - foot);
            float3 at = centre + across * foot;
            at.y = centre.y;
            m_Placed.Add((m_BracketKey, Matrix4x4.TRS(at, Quaternion.Euler(0f, AssetModels.YawOf(toward.xz), 0f), new Vector3(1f, 1f, stretch))
                                        * Matrix4x4.Translate(new Vector3(0f, 0f, BracketPoleBehindOrigin))));
            return true;
        }

        /// <summary>
        /// A bracket fixed to a tunnel's roof (#34): a cross beam
        /// <see cref="TunnelProfiles.WireSuspension"/> above the highest wire,
        /// and a hanger down to each wire at its tunnel height.
        /// </summary>
        void AddRoofBracket(float3 centre, float3 across, List<(float offset, float height, float stagger)> lines)
        {
            float lo = float.MaxValue, hi = float.MinValue, top = 0f;
            foreach ((float offset, float height, float _) in lines)
            {
                lo = math.min(lo, offset);
                hi = math.max(hi, offset);
                top = math.max(top, TunnelHeight(height) + TunnelProfiles.WireSuspension);
            }

            var up = new float3(0f, top, 0f);
            m_Builder.AddSpan(Mast, centre + across * (lo - 0.5f) + up, centre + across * (hi + 0.5f) + up, 0.06f, true);
            foreach ((float offset, float height, float _) in lines)
            {
                float3 at = centre + across * offset;
                m_Builder.AddSpan(Mast, at + up, at + new float3(0f, TunnelHeight(height), 0f), 0.03f, true);
            }
        }

        /// <summary>
        /// Tram poles at one station of a street with tram wires only: a centre
        /// pole between two tracks on a reservation (a median, planting or buffer
        /// between them, or track of its own with nothing else on it), its arms
        /// stretched to the tracks; otherwise a side pole for each track at the
        /// nearer of the two feet (offsets across the street), its bracket
        /// stretched to reach it. False, with nothing added, when the pole
        /// models are missing or a bracket would have to stretch too far: the
        /// station then gets span-wire masts.
        /// </summary>
        bool AddTramPoles(float3 centre, float3 across, CrossSection section, float footLeft, float footRight)
        {
            var tracks = new List<int>();
            for (int i = 0; i < section.Lanes.Count; i++)
            {
                if (section.Lanes[i].Type == LaneType.LightRail) tracks.Add(i);
            }

            if (tracks.Count == 0) return false;
            float yawAcross = AssetModels.YawOf(across.xz);
            if (m_TramCentreKey != 0 && tracks.Count == 2 && OnReservation(section, tracks[0], tracks[1]))
            {
                float o0 = section.LaneOffset(tracks[0]), o1 = section.LaneOffset(tracks[1]);
                float stretch = math.abs(o1 - o0) * 0.5f / CentreArm;
                if (stretch >= CentreStretchMin && stretch <= CentreStretchMax)
                {
                    float3 at = centre + across * ((o0 + o1) * 0.5f);
                    at.y = centre.y;
                    m_TramPoles.Add((m_TramCentreKey, Matrix4x4.TRS(at, Quaternion.Euler(0f, yawAcross, 0f), new Vector3(1f, 1f, stretch))));
                    return true;
                }
            }

            if (m_TramSideKey == 0) return false;
            var poles = new List<(float foot, float offset)>(tracks.Count);
            bool leftTaken = false, rightTaken = false;
            foreach (int track in tracks)
            {
                float o = section.LaneOffset(track);
                bool nearerLeft = math.abs(o - footLeft) <= math.abs(o - footRight);
                // One bracket per pole: a second track on the same side takes the far pole if it reaches.
                if (nearerLeft ? leftTaken : rightTaken) nearerLeft = !nearerLeft;
                if (nearerLeft ? leftTaken : rightTaken) return false;
                float foot = nearerLeft ? footLeft : footRight;
                float stretch = math.abs(o - foot) / SideReach;
                if (stretch < SideStretchMin || stretch > SideStretchMax) return false;
                if (nearerLeft) leftTaken = true;
                else rightTaken = true;
                poles.Add((foot, o));
            }

            foreach ((float foot, float o) in poles)
            {
                float3 toward = across * math.sign(o - foot);
                float3 at = centre + across * foot;
                at.y = centre.y;
                float stretch = math.abs(o - foot) / SideReach;
                // The pole on the foot, its bracket (+Z) over the track, stretched along its length to reach it.
                Matrix4x4 world = Matrix4x4.TRS(at, Quaternion.Euler(0f, AssetModels.YawOf(toward.xz), 0f), new Vector3(1f, 1f, stretch))
                                  * Matrix4x4.Translate(new Vector3(0f, 0f, SidePoleBehindOrigin));
                m_TramPoles.Add((m_TramSideKey, world));
            }

            return true;
        }

        /// <summary>Whether two tram tracks lie on a reservation a centre pole may stand on: nothing that moves between them, and a median, planting or buffer there, or track of its own.</summary>
        static bool OnReservation(CrossSection section, int a, int b)
        {
            bool reserved = section.Network == TrackNetwork.Tram;
            for (int i = math.min(a, b) + 1; i < math.max(a, b); i++)
            {
                LaneType type = section.Lanes[i].Type;
                if (type.IsForMovingVehicles()) return false;
                reserved |= type == LaneType.Median || type == LaneType.Planting || type == LaneType.Buffer;
            }

            return reserved;
        }

        /// <summary>A mast at the foot <paramref name="foot"/>, its arm facing the street along <paramref name="towardStreet"/>.</summary>
        void AddMast(float3 foot, float3 towardStreet, float baseY, float boxYaw)
        {
            if (m_MastKey != 0)
            {
                float3 origin = foot + towardStreet * MastBehindOrigin;
                m_Masts.Add((new Vector3(origin.x, baseY, origin.z), AssetModels.YawOf(towardStreet.xz)));
            }
            else
            {
                m_Builder.AddBoxAt(Mast, foot, baseY, boxYaw, new float3(0.28f, MastHeight, 0.28f));
            }
        }

        /// <summary>
        /// The wires across a street, as (offset from the centre line, height, zigzag either side):
        /// a contact wire over each tram track; a pair over the kerbside
        /// driving or bus lane each way for trolleybuses.
        /// </summary>
        static List<(float offset, float height, float stagger)> WireLines(CrossSection section)
        {
            var lines = new List<(float, float, float)>();
            if ((section.Overhead & OverheadWires.TramCatenary) != 0)
            {
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type == LaneType.LightRail) lines.Add((section.LaneOffset(i), TramWireHeight, TramStagger));
                }
            }

            if ((section.Overhead & OverheadWires.RailCatenary) != 0)
            {
                for (int i = 0; i < section.Lanes.Count; i++)
                {
                    if (section.Lanes[i].Type != LaneType.Rail) continue;
                    lines.Add((section.LaneOffset(i), RailContactHeight, RailStagger));
                    lines.Add((section.LaneOffset(i), RailMessengerHeight, 0f));
                }
            }

            if ((section.Overhead & OverheadWires.Trolleybus) != 0)
            {
                foreach (LaneDirection direction in new[] { LaneDirection.Forward, LaneDirection.Backward })
                {
                    int kerbside = Kerbside(section, direction);
                    if (kerbside >= 0)
                    {
                        float o = section.LaneOffset(kerbside);
                        lines.Add((o - TrolleyWireHalfGap, TrolleyWireHeight, 0f));
                        lines.Add((o + TrolleyWireHalfGap, TrolleyWireHeight, 0f));
                    }
                }
            }

            return lines;
        }

        /// <summary>
        /// Where the mast pairs stand along the street (curve parameters): about
        /// every <see cref="MastSpacing"/> metres, plus one where a wire would
        /// sag nearer than the clearance to the street rising beneath it.
        /// </summary>
        static List<float> Stations(in Bezier3 curve, List<(float offset, float height, float stagger)> lines)
        {
            float length = curve.Length();
            int count = math.max(1, (int)math.round(length / MastSpacing));
            var ts = new List<float>(count + 1);
            for (int i = 0; i <= count; i++) ts.Add(i / (float)count);

            float lowest = float.MaxValue;
            foreach ((float _, float h, float _) in lines) lowest = math.min(lowest, h);
            for (int added = 0; added < MaxAddedMasts; added++)
            {
                int worstSpan = -1;
                float worstT = 0f, worst = 0f;
                for (int i = 0; i + 1 < ts.Count; i++)
                {
                    if ((ts[i + 1] - ts[i]) * length < OverheadSpans.ShortestSpan * 2f) continue;
                    NVector3 from = N(curve.Position(ts[i]) + new float3(0f, lowest, 0f));
                    NVector3 to = N(curve.Position(ts[i + 1]) + new float3(0f, lowest, 0f));
                    for (int k = 1; k < 8; k++)
                    {
                        float f = k / 8f, t = math.lerp(ts[i], ts[i + 1], f);
                        float shortfall = OverheadSpans.TractionClearance - (OverheadSpans.WireAt(from, to, f, OverheadSpans.TractionTautness).Y - curve.Position(t).y);
                        if (shortfall > worst)
                        {
                            worst = shortfall;
                            worstSpan = i;
                            worstT = t;
                        }
                    }
                }

                if (worstSpan < 0) break;
                ts.Insert(worstSpan + 1, worstT);
            }

            return ts;
        }

        static NVector3 N(float3 v) => new NVector3(v.x, v.y, v.z);

        static float3 F(NVector3 v) => new float3(v.X, v.Y, v.Z);
    }
}
