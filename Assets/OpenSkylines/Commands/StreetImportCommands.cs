using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Roads.Osm;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using NVector2 = System.Numerics.Vector2;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds a real place's streets from OpenStreetMap (<see cref="OsmStreetNetwork"/>)
    /// through the road editor, piece by piece, as if a player had drawn them:
    /// each with its own cross-section from its tags, joined where OSM joins
    /// them. Bridges that cross other streets are lifted over them and tunnels
    /// sunk under them; other bridges and tunnels keep one even grade between
    /// their ends, as the road tool lays them. A curve the editor refuses is
    /// tried again as straight pieces along the OSM line, a bridge or tunnel
    /// that cannot be built as one on the ground, and a street refused over
    /// water (an untagged bridge) as a viaduct.
    ///
    /// Railways come the same way (issue #206): a piece whose profile carries a
    /// railway formation is laid as that railway, with its gauge, power and
    /// speed, on the running side of its kind; where OSM has a street and a
    /// railway share a node they meet at a level crossing.
    ///
    /// The existing city is already there, so it costs nothing and nothing is
    /// graded at a price (scenario-editor context). Only the central government
    /// may issue it, as it builds state roads too; a new game queues it from the
    /// rules (<see cref="EnqueueFromMap"/>).
    /// </summary>
    public sealed class ImportStreetsCommand : ISimCommand, IGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Given("Pieces", Pieces);

        /// <summary>The pieces to build, in order.</summary>
        public readonly IReadOnlyList<OsmStreetPiece> Pieces;

        /// <summary>Pieces built (at least one segment) and refused; segments created.</summary>
        public int Built { get; private set; }
        public int Refused { get; private set; }
        public int Segments { get; private set; }

        public string Permission => Permissions.StateRoads;

        /// <summary>How close an end must be to an existing node to join it: OSM's shared nodes land exactly on each other.</summary>
        public const float JoinRadius = 0.5f;

        public ImportStreetsCommand(IReadOnlyList<OsmStreetPiece> pieces) => Pieces = pieces ?? new List<OsmStreetPiece>();

        public ImportStreetsCommand(OsmStreetNetwork network) : this(network?.Pieces)
        {
        }

        /// <summary>
        /// The streets in a map's folder (<see cref="OsmStreetNetwork.FileName"/>), for its
        /// size and place and the game's traffic side; null when the map has none
        /// or is not of a real place.
        /// </summary>
        public static OsmStreetNetwork LoadForMap(string folder, in MapDefinition map, TrafficSide side, OsmStreetOptions options = null)
        {
            if (string.IsNullOrEmpty(folder) || !map.IsGeographic) return null;
            string path = Path.Combine(folder, OsmStreetNetwork.FileName);
            if (!File.Exists(path)) return null;
            float2 min = map.Min, max = map.Max;
            return OsmStreetNetwork.Load(path, map.CentreLatitude, map.CentreLongitude, new NVector2(min.x, min.y), new NVector2(max.x, max.y),
                side == TrafficSide.Left, options);
        }

        /// <summary>
        /// Queues the open map's streets, for a new game on a real place that
        /// imports the existing city. Returns the command, or null when the map
        /// has no streets.
        /// </summary>
        public static ImportStreetsCommand EnqueueFromMap(OsmStreetOptions options = null)
        {
            if (!MapSession.HasMap) return null;
            OsmStreetNetwork network = LoadForMap(MapSession.Folder, MapSession.Current.Definition, GameSetup.Current.TrafficSides.Road, options);
            if (network == null || network.Pieces.Count == 0) return null;
            var command = new ImportStreetsCommand(network);
            CommandQueue.EnqueueFromRules(command);
            return command;
        }

        /// <summary>
        /// Whether the import searches the roads through the editor's spatial index
        /// (issue #566, <c>RoadNetworkEditor.WithSpatialIndex</c>); the same
        /// result either way, so tests turn it off to compare with the plain scan.
        /// </summary>
        public static bool SpatialIndex = true;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            // A real map's links between rail systems (a metro depot's connection to the main line) stand as mapped (#433).
            RoadNetworkEditor.AllowingSystemLinks(() =>
            {
                if (SpatialIndex) RoadNetworkEditor.WithSpatialIndex(entityManager, () => BuildAll(entityManager));
                else BuildAll(entityManager);
                SystemLinks = RoadNetworkEditor.SystemLinksBuilt;
                return 0;
            });
        }

        /// <summary>
        /// Junctions the map has between two rail systems' tracks that the track tool
        /// would refuse (#433: a metro depot's link to the main line, a shared station
        /// throat), built as mapped so no piece is lost to the order pieces come in.
        /// </summary>
        public int SystemLinks { get; private set; }

        int BuildAll(EntityManager entityManager)
        {
            var sections = new OsmStreetSections { RailSides = GameSetup.Current.TrafficSides };
            var edgeHeights = new Dictionary<int, float2>();
            return RoadNetworkEditor.WithEndpointSnap(JoinRadius, () =>
            {
                foreach (OsmStreetPiece piece in Pieces)
                {
                    int created = BuildPiece(entityManager, piece, sections.For(piece.Profile), edgeHeights);
                    Segments += created;
                    if (created > 0) Built++;
                    else Refused++;
                }

                // Signals and crossings where OSM has them (issue #566), once the batch's streets stand.
                foreach (OsmStreetPiece piece in Pieces)
                {
                    if (piece.Points == null || piece.Points.Length < 2) continue;
                    if (piece.StartControl != OsmStreetControl.None) ApplyControl(entityManager, piece.A, piece.Points[1], piece.StartControl);
                    if (piece.EndControl != OsmStreetControl.None) ApplyControl(entityManager, piece.D, piece.Points[piece.Points.Length - 2], piece.EndControl);
                }

                return 0;
            });
        }

        /// <summary>Signals and crossings applied (issue #566).</summary>
        public int Controls { get; private set; }

        /// <summary>
        /// OSM's control at a street's end (issue #566), mapped to the junction
        /// settings the player has: signals at the node (when it is still the
        /// game's choice), and a marked or unmarked crossing over the street's
        /// arm there (only one arm of a node of two, a crossing in mid-street).
        /// </summary>
        void ApplyControl(EntityManager em, NVector2 end, NVector2 inward, OsmStreetControl control)
        {
            Entity node = RoadNetworkEditor.FindNode(em, At(end), 1f);
            if (node == Entity.Null) return;
            if ((control & OsmStreetControl.Signals) != 0 && JunctionEditor.Get(em, node).IsAuto &&
                JunctionSettings.Allowed(IntersectionControl.Signal, JunctionArms.VehicleArms(em, node)))
            {
                if (JunctionEditor.Set(em, node, JunctionSettings.Of(IntersectionControl.Signal))) Controls++;
            }

            CrossingRule rule = (control & OsmStreetControl.MarkedCrossing) != 0 ? CrossingRule.Marked
                : (control & OsmStreetControl.UnmarkedCrossing) != 0 ? CrossingRule.Unmarked : CrossingRule.Auto;
            if (rule == CrossingRule.Auto) return;
            Entity segment = JunctionEditor.ArmTowards(em, node, At(inward));
            if (segment == Entity.Null) return;
            if (JunctionArms.VehicleArms(em, node) <= 2 && AnyCrossingSet(em, node)) return;
            ArmSettings arm = JunctionEditor.GetArm(em, node, segment);
            if (arm.Crossing != CrossingRule.Auto) return;
            arm.Crossing = rule;
            if (JunctionEditor.SetArm(em, node, segment, arm)) Controls++;
        }

        static bool AnyCrossingSet(EntityManager em, Entity node)
        {
            if (!em.HasBuffer<NodeSegment>(node)) return false;
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                if (JunctionEditor.GetArm(em, node, s.Segment).Crossing != CrossingRule.Auto) return true;
            }

            return false;
        }

        static RoadVerticalMode ModeOf(OsmStreetPiece piece)
        {
            if (piece.Tunnel || (piece.Lifted && piece.Profile.Level < 0)) return RoadVerticalMode.ConstantSlopeTunnel;
            if (piece.Bridge || piece.Lifted) return RoadVerticalMode.ConstantSlopeElevated;
            return RoadVerticalMode.FollowTerrain;
        }

        /// <summary>How high a lifted street stands over the ground per level: the most any road needs below a deck, the deck, and a margin.</summary>
        static float LiftPerLevel()
        {
            float clearance = 0f;
            for (int c = 0; c <= (int)RoadClass.Trunk; c++) clearance = math.max(clearance, RoadEngineering.MinClearance((RoadClass)c));
            return clearance + RoadEngineering.DeckDepth + 0.5f;
        }

        /// <summary>How deep a sunk street runs per level: deep enough to be in a tunnel any road may cross over.</summary>
        static float SinkPerLevel()
        {
            float depth = 0f;
            for (int c = 0; c <= (int)RoadClass.Trunk; c++) depth = math.max(depth, RoadEngineering.TunnelFrom((RoadClass)c));
            return depth + 0.5f;
        }

        static float Ground(NVector2 p) => MapSession.HasMap ? MapSession.Current.HeightAt(new float2(p.X, p.Y)) : 0f;

        static float3 At(NVector2 p) => new float3(p.X, 0f, p.Y);

        /// <summary>Height of a street end: the node already there, or the ground plus its level.</summary>
        static float EndHeight(EntityManager em, NVector2 p, int level)
        {
            Entity node = RoadNetworkEditor.FindNode(em, At(p), JoinRadius);
            if (node != Entity.Null) return em.GetComponentData<RoadNode>(node).Position.y;
            float offset = level > 0 ? LiftPerLevel() * level : level < 0 ? SinkPerLevel() * level : 0f;
            return Ground(p) + offset;
        }

        /// <summary>Metres above (below, negative) the ground a point along a bridge or tunnel stands, on its even grade.</summary>
        static float Elevation(OsmStreetPiece piece, float2 heights, NVector2 p, float along, RoadVerticalMode mode)
        {
            float t = piece.EdgeLength > 0f ? math.saturate(along / piece.EdgeLength) : 0f;
            float h = math.lerp(heights.x, heights.y, t) - Ground(p);
            return math.clamp(h, mode.Tunnels() ? -RoadShape.MaxDepth : 0f, RoadShape.MaxElevation);
        }

        static int BuildPiece(EntityManager em, OsmStreetPiece piece, CrossSection section, Dictionary<int, float2> edgeHeights)
        {
            s_Created.Clear();
            int built = BuildPieceSegments(em, piece, section, edgeHeights);
            // Its street's name (issue #566) on every segment it made.
            if (built > 0 && !string.IsNullOrEmpty(piece.Profile?.Name))
            {
                foreach (Entity segment in s_Created)
                {
                    if (em.Exists(segment)) StreetNameEditor.Set(em, segment, piece.Profile.Name);
                }
            }

            s_Created.Clear();
            return built;
        }

        /// <summary>The segments the piece being built made (the road editor adds them).</summary>
        static readonly List<Entity> s_Created = new List<Entity>();

        static int BuildPieceSegments(EntityManager em, OsmStreetPiece piece, CrossSection section, Dictionary<int, float2> edgeHeights)
        {
            RoadVerticalMode mode = ModeOf(piece);
            float2 heights = default;
            if (mode != RoadVerticalMode.FollowTerrain)
            {
                if (!edgeHeights.TryGetValue(piece.Edge, out heights))
                {
                    heights = new float2(EndHeight(em, piece.EdgeStart, piece.EdgeStartLevel), EndHeight(em, piece.EdgeEnd, piece.EdgeEndLevel));
                    edgeHeights[piece.Edge] = heights;
                }
            }

            var curve = new Bezier3(At(piece.A), At(piece.B), At(piece.C), At(piece.D));
            int created = Build(em, curve, section, mode, piece, heights, piece.A, piece.StartAlong, piece.D, piece.EndAlong);
            if (created > 0) return created;

            // Straight along the OSM line: tight corners a curve of its class may not take.
            if (piece.Points != null && piece.Points.Length > 2)
            {
                float along = piece.StartAlong;
                for (int i = 1; i < piece.Points.Length; i++)
                {
                    NVector2 a = piece.Points[i - 1], d = piece.Points[i];
                    float next = along + NVector2.Distance(a, d);
                    created += Build(em, Bezier3.Line(At(a), At(d)), section, mode, piece, heights, a, along, d, next);
                    along = next;
                }

                if (created > 0) return created;
            }

            Bezier3 line = Bezier3.Line(At(piece.A), At(piece.D));
            if (mode != RoadVerticalMode.FollowTerrain)
            {
                // A bridge or tunnel the editor will not take as one (a crossing too close to pass): on the ground.
                created = Build(em, curve, section, RoadVerticalMode.FollowTerrain, piece, heights, piece.A, piece.StartAlong, piece.D, piece.EndAlong);
                return created > 0 ? created : Build(em, line, section, RoadVerticalMode.FollowTerrain, piece, heights, piece.A, piece.StartAlong, piece.D, piece.EndAlong);
            }

            // Refused over water: a bridge OSM does not tag (a culvert, a footbridge-sized stream crossing).
            if (!RoadNetworkEditor.IsBuildable(line))
            {
                float2 ground = new float2(Ground(piece.A), Ground(piece.D));
                created = Build(em, curve, section, RoadVerticalMode.ConstantSlopeElevated, piece, ground, piece.A, 0f, piece.D, piece.EdgeLength);
            }

            return created;
        }

        static int Build(EntityManager em, Bezier3 curve, CrossSection section, RoadVerticalMode mode, OsmStreetPiece piece, float2 heights,
            NVector2 a, float alongA, NVector2 d, float alongD)
        {
            RoadShape shape = default;
            if (mode != RoadVerticalMode.FollowTerrain)
            {
                shape = new RoadShape(StyleOf(piece), Elevation(piece, heights, a, alongA, mode), Elevation(piece, heights, d, alongD, mode));
            }

            return RoadNetworkEditor.BuildRoad(em, curve, section, mode, TerraformContext.ScenarioEditor, out _, out _, null, TunnelLayout.Auto, shape, s_Created);
        }

        /// <summary>A street OpenStreetMap tags as a movable bridge (#39) is built as one: its span over the channel opens for boats.</summary>
        static BridgeStyle StyleOf(OsmStreetPiece piece) => piece.Profile?.Movable switch
        {
            MovableKind.Bascule => BridgeStyle.Bascule,
            MovableKind.Swing => BridgeStyle.Swing,
            MovableKind.VerticalLift => BridgeStyle.VerticalLift,
            _ => BridgeStyle.Auto,
        };
    }
}
