using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Utilities
{
    /// <summary>
    /// Every change to the utility networks: placing facilities, drawing lines,
    /// removing them, laying modules under roads, choosing operators. Called by
    /// the commands (never by tools directly), so edits are deterministic. The
    /// queries are shared with the utility tool so its preview snaps exactly
    /// like the build.
    /// </summary>
    public static class UtilityEditor
    {
        /// <summary>A line end this close to a point of the same network joins it.</summary>
        public const float SnapRadius = 12f;

        static float s_EndpointSnap = SnapRadius;

        /// <summary>
        /// Runs <paramref name="build"/> with the ends of new lines joining existing
        /// points and road junctions within <paramref name="radius"/> metres instead of
        /// <see cref="SnapRadius"/>, so lines laid side by side do not join each other.
        /// </summary>
        public static T WithEndpointSnap<T>(float radius, System.Func<T> build)
        {
            float old = s_EndpointSnap;
            s_EndpointSnap = math.max(0.01f, radius);
            try
            {
                return build();
            }
            finally
            {
                s_EndpointSnap = old;
            }
        }

        /// <summary>A point this close to a road junction joins the road's underground modules there.</summary>
        public const float RoadAnchorRadius = 20f;

        /// <summary>Shortest line that may be built, metres.</summary>
        public const float MinLineLength = 4f;

        /// <summary>How far from the water's edge an intake or desalination plant may stand, metres.</summary>
        public const float WaterReach = 80f;

        public static Entity GetOrCreateNetworks(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(UtilityNetworks));
            if (query.TryGetSingletonEntity<UtilityNetworks>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(UtilityNetworks));
            em.SetName(e, "UtilityNetworks");
            return e;
        }

        public static UtilityNetworks GetNetworks(EntityManager em) => em.GetComponentData<UtilityNetworks>(GetOrCreateNetworks(em));

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetworks(em);
            UtilityNetworks n = em.GetComponentData<UtilityNetworks>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        public static UtilityOperator OperatorOf(EntityManager em, UtilityLayer layer) =>
            GetNetworks(em).Operator(layer, UtilityRules.Current);

        // ------------------------------------------------------------ queries

        /// <summary>Closest point of a network within radius. Power points must match the voltage; any water point joins any pipe.</summary>
        public static Entity FindPoint(EntityManager em, float3 p, UtilityKind kind, ushort rating, float radius)
        {
            using var query = em.CreateEntityQuery(typeof(UtilityPoint));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityPoint> points = query.ToComponentDataArray<UtilityPoint>(Allocator.Temp);
            Entity best = Entity.Null;
            float bestSq = radius * radius;
            for (int i = 0; i < points.Length; i++)
            {
                UtilityPoint pt = points[i];
                if (pt.Kind != kind || (kind == UtilityKind.Power && pt.Rating != rating))
                {
                    continue;
                }

                float d = math.distancesq(pt.Position.xz, p.xz);
                if (d <= bestSq)
                {
                    bestSq = d;
                    best = entities[i];
                }
            }

            return best;
        }

        /// <summary>The facility whose footprint covers p (or comes within radius of it), or Entity.Null.</summary>
        public static Entity FindFacility(EntityManager em, float3 p, float radius)
        {
            using var query = em.CreateEntityQuery(typeof(UtilityFacility));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            Entity best = Entity.Null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < facilities.Length; i++)
            {
                FacilityType type = UtilityCatalog.Facility(facilities[i].Type.ToString());
                float half = type != null ? type.Size * 0.5f : 5f;
                float d = math.distance(facilities[i].Position.xz, p.xz);
                if (d <= half + radius && d < bestDistance)
                {
                    bestDistance = d;
                    best = entities[i];
                }
            }

            return best;
        }

        /// <summary>The drawn line passing closest to p within radius, or Entity.Null.</summary>
        public static Entity FindLine(EntityManager em, float3 p, float radius)
        {
            using var query = em.CreateEntityQuery(typeof(UtilityLine));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            Entity best = Entity.Null;
            float bestDistance = radius;
            for (int i = 0; i < lines.Length; i++)
            {
                float3 a = em.GetComponentData<UtilityPoint>(lines[i].A).Position;
                float3 b = em.GetComponentData<UtilityPoint>(lines[i].B).Position;
                float d = DistanceToSegmentXZ(p, a, b, out _);
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = entities[i];
                }
            }

            return best;
        }

        public static float DistanceToSegmentXZ(float3 p, float3 a, float3 b, out float t)
        {
            float2 ab = b.xz - a.xz;
            float len = math.lengthsq(ab);
            t = len > 0f ? math.saturate(math.dot(p.xz - a.xz, ab) / len) : 0f;
            return math.distance(p.xz, a.xz + ab * t);
        }

        /// <summary>
        /// Where a line of this kind drawn to p would end: an existing point, a
        /// road junction (to join its underground modules), or p itself.
        /// </summary>
        public static float3 SnapLineEnd(EntityManager em, float3 p, UtilityKind kind, ushort rating, out bool snapped)
        {
            Entity point = FindPoint(em, p, kind, rating, SnapRadius);
            if (point != Entity.Null)
            {
                snapped = true;
                return em.GetComponentData<UtilityPoint>(point).Position;
            }

            Entity node = RoadNetworkEditor.FindNode(em, p, SnapRadius);
            if (node != Entity.Null)
            {
                snapped = true;
                return em.GetComponentData<RoadNode>(node).Position;
            }

            snapped = false;
            return p;
        }

        /// <summary>Beyond a street's edge, how far a line end still joins the lines under it (#877), metres.</summary>
        public const float StreetJoinMargin = 3f;

        /// <summary>
        /// What a line end joins a street's module by: power the voltage, gas its
        /// pressure tier's <see cref="GasPressure.NodeKey"/> (issue #254); any size of the rest.
        /// </summary>
        public static ushort JoinKey(LineType type) =>
            type.Kind == UtilityKind.Gas ? GasPressure.NodeKey(GasPressure.TierOf(type)) : type.Kind == UtilityKind.Power ? type.Rating : (ushort)0;

        /// <summary>Whether a street's module joins a line end of this kind and <see cref="JoinKey"/> (#877).</summary>
        public static bool ModuleJoins(UndergroundModule m, UtilityKind kind, ushort key)
        {
            if (m.Kind != kind || !(UtilityCatalog.ForModule(m.Kind, m.Rating) is LineType type))
            {
                return false;
            }

            return kind == UtilityKind.Power ? m.Rating == key
                : kind == UtilityKind.Gas ? GasPressure.NodeKey(GasPressure.TierOf(type)) == key
                : true;
        }

        /// <summary>
        /// The street a line end at <paramref name="p"/> stands on (on it, or within
        /// <see cref="StreetJoinMargin"/> of its edge) with a line under it that
        /// <paramref name="carries"/> takes, out of a tunnel's bore; with a null
        /// <paramref name="carries"/>, any street. Entity.Null when there is none.
        /// An end standing there away from the street's junctions joins its lines
        /// through <paramref name="junction"/>, the street's nearer end, as a point
        /// at a junction joins them (#877). <paramref name="segments"/> and
        /// <paramref name="data"/> are the streets to look at in a fixed order (the
        /// solve's, in persistent-id order); null takes every road.
        /// </summary>
        public static Entity StreetUnder(EntityManager em, float3 p, System.Func<UndergroundModule, bool> carries, out Entity junction,
            Entity[] segments = null, RoadSegment[] data = null)
        {
            junction = Entity.Null;
            if (segments == null || data == null)
            {
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<RoadSegment> found = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
                segments = entities.ToArray();
                data = found.ToArray();
            }

            const float widest = 40f;   // no street reaches further from its centre line: only the near ones are measured
            Entity best = Entity.Null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment seg = data[i];
                float4 bounds = seg.Curve.BoundsXZ();
                if (p.x < bounds.x - widest || p.x > bounds.z + widest || p.z < bounds.y - widest || p.z > bounds.w + widest)
                {
                    continue;
                }

                Entity e = segments[i];
                if (!em.Exists(e) || !em.Exists(seg.Start) || !em.Exists(seg.End))
                {
                    continue;
                }

                float t = seg.Curve.ClosestT(p);
                float d = math.sqrt(Bezier3.DistanceSqXZ(seg.Curve.Position(t), p));
                if (d >= bestDistance || d > SegmentCrossSection.HalfWidth(em, e) + StreetJoinMargin || !Carries(em, e, carries) || InBore(em, e, seg, t))
                {
                    continue;
                }

                best = e;
                bestDistance = d;
                junction = t < 0.5f ? seg.Start : seg.End;
            }

            return best;
        }

        /// <summary>Whether a road has a line under it that <paramref name="carries"/> takes (any road for a null one).</summary>
        static bool Carries(EntityManager em, Entity segment, System.Func<UndergroundModule, bool> carries)
        {
            if (carries == null)
            {
                return true;
            }

            if (!em.HasBuffer<SegmentUndergroundModule>(segment))
            {
                return false;
            }

            DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segment, true);
            for (int i = 0; i < modules.Length; i++)
            {
                if (carries(modules[i].Module))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a road runs in a tunnel's bore at t, out of reach from the surface (as the utility solve judges its pieces).</summary>
        static bool InBore(EntityManager em, Entity segment, in RoadSegment seg, float t)
        {
            if (!MapSession.HasMap)
            {
                return false;
            }

            RoadClass roadClass = em.HasComponent<RoadCrossSectionInfo>(segment) ? em.GetComponentData<RoadCrossSectionInfo>(segment).Class : RoadClass.Local;
            float3 at = seg.Curve.Position(t);
            return seg.InTunnelAt(t, MapSession.GroundHeight(at.x, at.z), roadClass);
        }

        /// <summary>
        /// Whether a line of <paramref name="type"/> ending at <paramref name="end"/>
        /// (where <see cref="SnapLineEnd"/> put it) joins something there: a point of
        /// its network, or the lines of its kind under a street, at a junction or
        /// anywhere along it (#877). <paramref name="onStreet"/> tells whether the end
        /// stands at a junction or on a street at all, joined or not. The utility
        /// tool colours the line's end and words its hint with this.
        /// </summary>
        public static bool LineEndJoins(EntityManager em, LineType type, float3 end, out bool onStreet)
        {
            onStreet = false;
            if (type == null)
            {
                return false;
            }

            if (FindPoint(em, end, type.Kind, type.Rating, s_EndpointSnap) != Entity.Null)
            {
                return true;
            }

            UtilityKind kind = type.Kind;
            ushort key = JoinKey(type);
            System.Func<UndergroundModule, bool> carries = m => ModuleJoins(m, kind, key);
            Entity node = RoadNetworkEditor.FindNode(em, end, RoadAnchorRadius);
            if (node != Entity.Null)
            {
                // Near a junction the end joins there (CreatePoint), whatever street it stands on.
                onStreet = true;
                if (!em.HasBuffer<NodeSegment>(node))
                {
                    return false;
                }

                DynamicBuffer<NodeSegment> arms = em.GetBuffer<NodeSegment>(node, true);
                for (int i = 0; i < arms.Length; i++)
                {
                    Entity arm = arms[i].Segment;
                    if (em.Exists(arm) && Carries(em, arm, carries))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (StreetUnder(em, end, carries, out _) != Entity.Null)
            {
                onStreet = true;
                return true;
            }

            onStreet = StreetUnder(em, end, null, out _) != Entity.Null;
            return false;
        }

        // ------------------------------------------------------------ checks

        /// <summary>
        /// The utility tool's check of a facility: as the command will decide it.
        /// With <paramref name="asState"/> (the player acts as the state), the
        /// state's work skips the municipality's checks (<see cref="Transmission.IsStateWork(UtilityRules, bool, bool, FacilityType)"/>).
        /// </summary>
        public static string PreviewFacility(EntityManager em, FacilityType type, float3 position, bool editor, bool asState) =>
            CheckFacility(em, type, position, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type));

        /// <summary>The utility tool's check of a line (see <see cref="PreviewFacility"/>).</summary>
        public static string PreviewLine(EntityManager em, LineType type, float3 a, float3 b, bool editor, bool asState) =>
            CheckLine(em, type, a, b, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type));

        /// <summary>
        /// The types an edit of the road module nearest <paramref name="point"/>
        /// touches: what already lies there of this utility (laying replaces it,
        /// removing takes it out, whatever rating is sent) and, when laying, the
        /// new type. With nothing there, the type of the rating sent.
        /// </summary>
        public static List<LineType> RoadModuleTypes(EntityManager em, float3 point, UtilityKind kind, ushort rating, bool add)
        {
            var types = new List<LineType>();
            Entity segment = RoadNetworkEditor.FindSegment(em, point, RoadSpec.SnapRadius, out _);
            if (segment != Entity.Null)
            {
                foreach (UndergroundModule m in SegmentCrossSection.Read(em, segment).Modules)
                {
                    if (m.Kind == kind && UtilityCatalog.ForModule(m.Kind, m.Rating) is LineType there)
                    {
                        types.Add(there);
                    }
                }
            }

            if ((add || types.Count == 0) && UtilityCatalog.ForModule(kind, rating) is LineType sent)
            {
                types.Add(sent);
            }

            return types;
        }

        /// <summary>
        /// Why a cable or main cannot be laid under, replaced under or taken out
        /// of the road nearest <paramref name="point"/>, or null if it can: every
        /// type the edit touches (<see cref="RoadModuleTypes"/>) must be the
        /// municipality's to build, or the state's work when
        /// <paramref name="asState"/>. The command and the utility tool both use it.
        /// </summary>
        public static string CheckRoadModule(EntityManager em, float3 point, UtilityKind kind, ushort rating, bool add, bool editor, bool asState)
        {
            if (UtilityCatalog.ForModule(kind, rating) == null)
            {
                return Translations.Mark("Unknown line type.");
            }

            foreach (LineType type in RoadModuleTypes(em, point, kind, rating, add))
            {
                if (CheckModuleType(em, type, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type)) is string reason)
                {
                    return reason;
                }
            }

            return null;
        }

        /// <summary>Why a size cannot be laid under roads now (the variant row, issue #601), or null: as <see cref="CheckRoadModule"/> would say of its type.</summary>
        public static string ModuleTypeRefusal(EntityManager em, LineType type, bool editor, bool asState) =>
            CheckModuleType(em, type, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type));

        static string CheckModuleType(EntityManager em, LineType type, bool editor)
        {
            if (editor)
            {
                return null;
            }

            if (!Unlocked(em, type.Kind))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            UtilityRules rules = UtilityRules.Current;
            return rules.PlayerMayBuild(type.Layer) ? null : Owner(rules.Layer(type.Layer).Owner);
        }

        // ------------------------------------------------------------ what greys a type in the menus (#601)

        /// <summary>
        /// Why a facility type cannot be built anywhere now (marked English), or
        /// null: the scenario's locks, who owns it, the year, and a map with no
        /// water of the kind it must stand by. The variant row greys it with
        /// this; <see cref="CheckFacility"/> still checks the place clicked.
        /// </summary>
        public static string TypeRefusal(EntityManager em, FacilityType type, bool editor, bool asState) =>
            OfferRefusal(em, type, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type))
            ?? (MapSession.HasMap && !MapOffers(MapSession.Current, type.Site) ? NoWater(type.Site) : null);

        /// <summary>Why a line type cannot be built anywhere now (see <see cref="TypeRefusal(EntityManager, FacilityType, bool, bool)"/>).</summary>
        public static string TypeRefusal(EntityManager em, LineType type, bool editor, bool asState) =>
            OfferRefusal(em, type, editor || Transmission.IsStateWork(UtilityRules.Current, asState, editor, type));

        static string OfferRefusal(EntityManager em, FacilityType type, bool editor)
        {
            UtilityRules rules = UtilityRules.Current;
            if (!editor && type.Role != FacilityRole.Consumer && !Unlocked(em, type.Kind))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            // Connections and masts are the operators' to build where the player asks for them, like a grid connection.
            if (!editor && type.Role != FacilityRole.OutsideConnection && type.Role != FacilityRole.Transmitter && type.Role != FacilityRole.Consumer &&
                !rules.PlayerMayBuild(type.Layer))
            {
                return Owner(rules.Layer(type.Layer).Owner);
            }

            return !editor && GameYear(em) is int year && !UtilityCatalog.Available(type, year) ? NotInService : null;
        }

        static string OfferRefusal(EntityManager em, LineType type, bool editor)
        {
            if (editor)
            {
                return null;
            }

            if (!Unlocked(em, type.Kind))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            UtilityRules rules = UtilityRules.Current;
            if (!rules.PlayerMayBuild(type.Layer))
            {
                return Owner(rules.Layer(type.Layer).Owner);
            }

            return GameYear(em) is int year && !UtilityCatalog.Available(type, year) ? NotInService : null;
        }

        static TerrainMap s_WaterMap;
        static uint s_WaterRevision;
        static bool s_HasSea, s_HasFresh;

        /// <summary>
        /// Whether the map has any of the water a site asks for. The water is
        /// sampled once a map (and again after the ground changes); a river
        /// centre line counts as fresh water however narrow.
        /// </summary>
        /// <summary>Whether the map has any water to sail or build by (a game with no map: true); the ferry tools grey without it (#829).</summary>
        public static bool MapHasWater() => !MapSession.HasMap || MapOffers(MapSession.Current, SiteRequirement.AnyWater);

        static bool MapOffers(TerrainMap map, SiteRequirement site)
        {
            if (site == SiteRequirement.Anywhere)
            {
                return true;
            }

            if (site == SiteRequirement.Reservoir)
            {
                return ReservoirWaterSession.DamAt(float2.zero, 1_000_000f) != null;
            }

            if (!ReferenceEquals(map, s_WaterMap) || map.DeltaRevision != s_WaterRevision)
            {
                s_WaterMap = map;
                s_WaterRevision = map.DeltaRevision;
                s_HasSea = false;
                s_HasFresh = false;
                float2 min = map.Definition.Min, size = map.Definition.Max - min;
                float step = math.max(map.Definition.CellSize, math.cmax(size) / 512f);
                for (float z = min.y; z <= min.y + size.y && !(s_HasSea && s_HasFresh); z += step)
                {
                    for (float x = min.x; x <= min.x + size.x; x += step)
                    {
                        float2 xz = new float2(x, z);
                        if (!map.IsWater(xz)) continue;
                        if (map.Definition.IsTidal(map.WaterSurfaceAt(xz))) s_HasSea = true;
                        else s_HasFresh = true;
                    }
                }
            }

            bool fresh = s_HasFresh || map.WaterLines.Count > 0;
            return site switch
            {
                SiteRequirement.Sea or SiteRequirement.OpenSea => s_HasSea,
                SiteRequirement.AnyWater => s_HasSea || fresh,
                _ => fresh,
            };
        }

        /// <summary>
        /// Why nothing that must stand by this water can be built on the map
        /// (it has none of the kind), or null; cached until the terrain changes,
        /// so the HUD may ask each frame (issue #602: the ferry tools).
        /// </summary>
        public static string MapWaterRefusal(SiteRequirement site) =>
            MapSession.HasMap && !MapOffers(MapSession.Current, site) ? NoWater(site) : null;

        static string NoWater(SiteRequirement site) => site switch
        {
            SiteRequirement.Sea or SiteRequirement.OpenSea => Translations.Mark("This map has no sea."),
            SiteRequirement.AnyWater => Translations.Mark("This map has no water."),
            SiteRequirement.River => Translations.Mark("This map has no river."),
            SiteRequirement.Lake => Translations.Mark("This map has no lake or reservoir."),
            SiteRequirement.Reservoir => Translations.Mark("Needs a dam's reservoir: build a dam first."),
            _ => Translations.Mark("This map has no river or lake."),
        };

        /// <summary>Why a facility cannot go here, or null if it can.</summary>
        public static string CheckFacility(EntityManager em, FacilityType type, float3 position, bool editor)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown facility type.");
            }

            if (OfferRefusal(em, type, editor) is string refused)
            {
                return refused;
            }

            if (!InsideMap(position))
            {
                return Translations.Mark("Outside the map.");
            }

            if (WindFarms.IsTurbine(type) && WindTurbineRefusal(em, type, position) is string wind)
            {
                return wind;
            }

            using (var query = em.CreateEntityQuery(typeof(UtilityFacility)))
            using (NativeArray<UtilityFacility> others = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility other in others)
                {
                    FacilityType otherType = UtilityCatalog.Facility(other.Type.ToString());
                    float clearance = (type.Size + (otherType?.Size ?? 0f)) * 0.5f;
                    if (math.distance(other.Position.xz, position.xz) < clearance)
                    {
                        return Translations.Mark("Too close to another facility.");
                    }
                }
            }

            // A reservoir intake tower (issue #397): by a dam's wall or on ground its reservoir covers when full.
            if (type.Site == SiteRequirement.Reservoir && MapSession.HasMap && ReservoirWaterSession.DamAt(position.xz, type.Size * 0.5f + ReservoirIntakes.SiteReachM) == null)
            {
                return Translations.Mark("Must stand at a dam's reservoir.");
            }

            // A gas well (issue #256): where surveys show gas within reach, inside a permit for oil and gas.
            // The scenario editor and the unlimited-resources cheat sink one anywhere, as they open any extraction site.
            if (GasWells.IsWell(type) && !editor && !(Core.Setup.GameSetup.Current?.Has(Core.Setup.Cheats.UnlimitedResources) ?? false) &&
                GasWells.Refusal(Economy.ResourceSurveySession.Deposits, Economy.ExtractionPermitSession.Current, type,
                    GasWells.PointAt(position.x, position.z)) is string noGas)
            {
                return noGas;
            }

            if (type.Site != SiteRequirement.Anywhere && type.Site != SiteRequirement.OpenSea && type.Site != SiteRequirement.Reservoir && MapSession.HasMap && !HasWaterNearby(position, type.Size * 0.5f + WaterReach, type.Site))
            {
                return type.Site switch
                {
                    SiteRequirement.Sea => Translations.Mark("Must stand by the sea."),
                    SiteRequirement.AnyWater => Translations.Mark("Must stand by a river, lake or the sea."),
                    SiteRequirement.River => Translations.Mark("Must stand by a river."),
                    SiteRequirement.Lake => Translations.Mark("Must stand by a lake or reservoir, away from any river."),
                    _ => Translations.Mark("Must stand by a river or lake."),
                };
            }

            if (type.Site == SiteRequirement.Anywhere && MapSession.HasMap && MapSession.Current.IsWater(position.xz))
            {
                return Translations.Mark("Cannot stand in the water.");
            }

            // Under a bridge or viaduct it fits below the deck, clear of the piers (issue #35).
            if (type.Size > 0f)
            {
                var footprint = new Core.Zoning.Rect2(position.xz, new float2(0f, 1f), new float2(type.Size, type.Size) * 0.5f);
                float ground = MapSession.HasMap ? MapSession.GroundHeight(position.x, position.z) : position.y;
                if (OverheadStructures.BuildingRefusal(em, footprint, ground, StandingHeight(type)) is string overhead)
                {
                    return overhead;
                }
            }
            else if (MapSession.HasMap)
            {
                // A facility with no footprint (a mast from content, a stand-in) still keeps under the height limits (issue #573).
                var spot = new Core.Zoning.Rect2(position.xz, new float2(0f, 1f), new float2(0.5f, 0.5f));
                if (OverheadStructures.HeightLimitRefusal(MapSession.Current, spot, MapSession.GroundHeight(position.x, position.z), StandingHeight(type)) is string tooTall)
                {
                    return tooTall;
                }
            }

            return null;
        }

        /// <summary>
        /// How tall a facility stands above the ground, for the room it needs
        /// under a bridge (issue #35): masts are tall, stand-ins have their
        /// floors, works and stations about two storeys.
        /// </summary>
        public static float StandingHeight(FacilityType type) =>
            type == null ? 0f
            : type.Role == FacilityRole.Transmitter ? (type.SmallCell ? 6f : 30f)
            : type.HubHeightM > 0f ? type.HubHeightM + type.RotorDiameterM * 0.5f   // a wind turbine, to the tip of its blade

            : type.Floors > 0 ? type.Floors * 3f
            : 8f;

        /// <summary>
        /// Why a wind turbine cannot stand here (issue #43, <see cref="WindFarms.PlacementRefusal"/>):
        /// onshore models on land, offshore ones in the sea no deeper than
        /// their foundation allows, every turbine clear of the others' wind.
        /// </summary>
        static string WindTurbineRefusal(EntityManager em, FacilityType type, float3 position)
        {
            bool water = false, sea = false;
            float depth = 0f;
            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                water = map.IsWater(position.xz);
                if (water)
                {
                    float surface = map.WaterSurfaceAt(position.xz);
                    sea = map.Definition.IsTidal(surface);
                    depth = math.max(0f, surface - MapSession.GroundHeight(position.x, position.z));
                }
            }
            else
            {
                sea = water = WindFarms.IsOffshore(type);   // no map (tests): anywhere will do
            }

            using var query = em.CreateEntityQuery(typeof(UtilityFacility));
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            var others = new List<(FacilityType, float, float)>(facilities.Length);
            foreach (UtilityFacility f in facilities)
            {
                others.Add((UtilityCatalog.Facility(f.Type.ToString()), f.Position.x, f.Position.z));
            }

            return WindFarms.PlacementRefusal(type, position.x, position.z, water, sea, depth, others);
        }

        /// <summary>Why a line cannot go from a to b, or null if it can.</summary>
        public static string CheckLine(EntityManager em, LineType type, float3 a, float3 b, bool editor)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown line type.");
            }

            if (OfferRefusal(em, type, editor) is string refused)
            {
                return refused;
            }

            if (math.distance(a.xz, b.xz) < MinLineLength)
            {
                return Translations.Mark("Too short.");
            }

            if (!InsideMap(a) || !InsideMap(b))
            {
                return Translations.Mark("Outside the map.");
            }

            float3 endA = EndPosition(em, type, a), endB = EndPosition(em, type, b);

            // Pylons, poles and their wires keep under airport cones and protected views (issue #573).
            if (type.Overhead && OverheadLineHeightRefusal(type, endA, endB) is string tooTall)
            {
                return tooTall;
            }

            // Along a utility gallery that takes it, a line runs inside: no trench, nothing in its way (docs/TUNNELS.md).
            if (OpenSquare.Simulation.Underground.UtilityGalleryEditor.Host(em, type, endA, endB, out string full) != Entity.Null)
            {
                return null;
            }

            if (full != null)
            {
                return full;
            }

            // A buried line may cross other lines, not cut through a tunnel, car park or basement (docs/design/UNDERGROUND.md).
            return OpenSquare.Simulation.Underground.UndergroundIndex.CheckBuriedLine(em, type, endA, endB);
        }

        /// <summary>
        /// Why an overhead line from a to b would rise above the height limits
        /// (issue #573): its supports' tops (<see cref="Core.Utilities.OverheadSpans.SupportHeight"/>
        /// over the ground, every 25 m along it), or null when it keeps under or there are none.
        /// </summary>
        public static string OverheadLineHeightRefusal(LineType type, float3 a, float3 b)
        {
            if (type == null || !MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            if (map.HeightLimits.IsEmpty) return null;
            float support = Core.Utilities.OverheadSpans.SupportHeight(type.Rating);
            float half = math.max(0.5f, Core.Utilities.OverheadSpans.SupportWidth(type.Rating) * 0.5f);
            int steps = math.clamp((int)math.ceil(math.distance(a.xz, b.xz) / 25f), 1, 2048);
            var points = new List<(float x, float z)>(steps + 1);
            var tops = new List<float>(steps + 1);
            for (int s = 0; s <= steps; s++)
            {
                float2 p = math.lerp(a.xz, b.xz, s / (float)steps);
                points.Add((p.x, p.y));
                tops.Add(MapSession.GroundHeight(p.x, p.y) + support);
            }

            float over = map.HeightLimits.WorstExcessAlong(points, tops, half, out float limit, out float x, out float z);
            if (over <= 0f) return null;
            return Core.Terrain.Layers.HeightLimits.Refusal(limit, limit + over - support, support, map.HeightLimits.SourceAt(x, z));
        }

        /// <summary>Where <see cref="EndPoint"/> would put a line's end drawn to p, without creating anything.</summary>
        static float3 EndPosition(EntityManager em, LineType type, float3 p)
        {
            Entity existing = FindPoint(em, p, type.Kind, type.Rating, s_EndpointSnap);
            if (existing != Entity.Null)
            {
                return em.GetComponentData<UtilityPoint>(existing).Position;
            }

            Entity node = RoadNetworkEditor.FindNode(em, p, s_EndpointSnap);
            return node != Entity.Null ? em.GetComponentData<RoadNode>(node).Position : p;
        }

        static readonly string NotInService = Translations.Mark("Not in service this year: its technology has not come yet, or has been switched off.");

        /// <summary>The calendar year of the game, or null without a clock.</summary>
        public static int? GameYear(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? Core.Calendar.GameCalendar.YearOf(q.GetSingleton<SimClock>().CalendarMs) : null;
        }

        /// <summary>Whether a scenario lets the player build this utility yet (always, in a sandbox).</summary>
        public static bool Unlocked(EntityManager em, UtilityKind kind) => RulesStateAccess.IsUnlocked(em, FeatureOf(kind));

        /// <summary>The scenario feature that unlocks a utility: storm drains come with sewage.</summary>
        public static string FeatureOf(UtilityKind kind) => kind switch
        {
            UtilityKind.Water => Features.Water,
            UtilityKind.Sewage => Features.Sewage,
            UtilityKind.Storm => Features.Sewage,
            UtilityKind.Gas => Features.Gas,
            UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax or UtilityKind.Radio => Features.Telecom,
            UtilityKind.Heating => Features.Heating,
            _ => Features.Electricity,
        };

/// <summary>Why the municipality may not build or run a layer another level owns (English, marked for translation).</summary>
        static string Owner(UtilityOwner owner) => owner switch
        {
            UtilityOwner.State => Translations.Mark("The national operator builds and runs this, not the municipality."),
            UtilityOwner.Regional => Translations.Mark("The regional operator builds and runs this, not the municipality."),
            _ => Translations.Mark("Not the municipality's to build."),
        };

        static bool InsideMap(float3 p)
        {
            if (!MapSession.HasMap)
            {
                return true;
            }

            return MapSession.Current.Definition.Contains(p.xz);
        }

        /// <summary>Whether water of the kind <paramref name="site"/> asks for lies within <paramref name="reach"/> (a map must be loaded).</summary>
        internal static bool HasWaterNearby(float3 centre, float reach, SiteRequirement site)
        {
            TerrainMap map = MapSession.Current;
            bool sea = site == SiteRequirement.Sea;

            // Rivers are the map's water lines; still fresh water away from them is a lake.
            // A map without water lines cannot tell them apart and takes any fresh water as either.
            bool fresh = site == SiteRequirement.River || site == SiteRequirement.Lake;
            if (fresh && map.WaterLines.Count > 0 && NearWaterLine(map, centre.xz, reach) != (site == SiteRequirement.River))
            {
                return false;
            }

            const int rings = 4, spokes = 16;
            for (int r = 0; r <= rings; r++)
            {
                float radius = reach * r / rings;
                for (int s = 0; s < (r == 0 ? 1 : spokes); s++)
                {
                    math.sincos(2f * math.PI * s / spokes, out float sin, out float cos);
                    float2 xz = centre.xz + new float2(cos, sin) * radius;
                    if (map.IsWater(xz) && (!sea || map.Definition.IsTidal(map.WaterSurfaceAt(xz)))
                        && (!fresh || !map.Definition.IsTidal(map.WaterSurfaceAt(xz))))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Whether a river, stream or canal centre line passes within <paramref name="reach"/> of its banks.</summary>
        static bool NearWaterLine(TerrainMap map, float2 xz, float reach)
        {
            foreach (Core.Terrain.Import.WaterLine line in map.WaterLines)
            {
                float within = reach + line.Width * 0.5f;
                for (int i = 1; i < line.Points.Length; i++)
                {
                    float2 a = line.Points[i - 1], ab = line.Points[i] - a;
                    float t = math.saturate(math.dot(xz - a, ab) / math.max(1e-6f, math.lengthsq(ab)));
                    if (math.distancesq(xz, a + ab * t) <= within * within)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        // ------------------------------------------------------------ edits

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        /// <summary>The ground along lines, for pricing their trenches (issue #233): the map's geology, or null with none.</summary>
        static System.Func<float, float, OpenSquare.Core.Geology.GroundColumn> GroundAlong()
        {
            OpenSquare.Core.Geology.GeologyModel geology = OpenSquare.Core.Geology.MapGeology.Current;
            if (geology == null)
            {
                return null;
            }

            return geology.ColumnAt;
        }

        /// <summary>
        /// What a line from a to b costs to build, cents: its price per km, with
        /// a buried line's trench priced by the ground sampled along it
        /// (<see cref="OpenSquare.Core.Geology.Trenches"/>). The commands'
        /// estimates and <see cref="BuildLine"/> use the same figure.
        /// </summary>
        public static long LineCostCents(LineType type, float3 a, float3 b)
        {
            if (type == null)
            {
                return 0;
            }

            long ordinary = (long)(type.CostCentsPerKm * (double)math.distance(a.xz, b.xz) / 1000.0);
            return OpenSquare.Core.Geology.Trenches.LineCostCents(GroundAlong(), type, new[] { (a.x, a.z), (b.x, b.z) }, ordinary);
        }

        /// <summary>A line laid under a road segment, priced like <see cref="LineCostCents(LineType, float3, float3)"/> along its curve.</summary>
        public static long LineCostCents(LineType type, in Bezier3 curve, float length)
        {
            if (type == null)
            {
                return 0;
            }

            long ordinary = (long)(type.CostCentsPerKm * (double)length / 1000.0);
            return OpenSquare.Core.Geology.Trenches.LineCostCents(GroundAlong(), type, PathOf(curve), ordinary);
        }

        /// <summary>
        /// The price of building <paramref name="metres"/> of road along
        /// <paramref name="curve"/> (<see cref="RoadCosts.Build"/>), with the
        /// trenches of the pipes and cables in its cross-section priced by the
        /// ground along it (issue #233). The road commands charge this and the
        /// road tool previews it.
        /// </summary>
        public static RoadCostEstimate RoadBuildCost(CrossSection section, in Bezier3 curve, double metres)
        {
            RoadCostEstimate e = RoadCosts.Build(section, metres);
            long utilities = e[RoadCostItem.Utilities];
            System.Func<float, float, OpenSquare.Core.Geology.GroundColumn> ground = GroundAlong();
            if (utilities <= 0 || ground == null || section == null || section.Modules.Count == 0)
            {
                return e;
            }

            var lines = new List<(LineType type, float depth)>();
            foreach (UndergroundModule m in section.Modules)
            {
                LineType type = UtilityCatalog.ForModule(m.Kind, m.Rating);
                if (type != null)
                {
                    lines.Add((type, OpenSquare.Core.Geology.Trenches.Depth(type, m.Depth)));
                }
            }

            int factor = OpenSquare.Core.Geology.Trenches.ModulesFactorBp(ground, lines, PathOf(curve));
            e.Add(RoadCostItem.Utilities, OpenSquare.Core.Geology.Trenches.Scale(utilities, factor) - utilities);
            return e;
        }

        static (float x, float z)[] PathOf(in Bezier3 curve)
        {
            float3[] points = RoadGrading.CurveProfile(curve);
            var path = new (float x, float z)[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                path[i] = (points[i].x, points[i].z);
            }

            return path;
        }

        static Entity CreatePoint(EntityManager em, float3 position, UtilityKind kind, ushort rating, Entity facility, byte side)
        {
            Entity node = RoadNetworkEditor.FindNode(em, position, RoadAnchorRadius);
            Entity e = em.CreateEntity(typeof(UtilityPoint));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new UtilityPoint
            {
                Position = new float3(position.x, GroundAt(position), position.z),
                Kind = kind,
                Rating = kind == UtilityKind.Power ? rating : (ushort)0,
                RoadNode = node,
                Facility = facility,
                Side = side,
            });
            return e;
        }

        /// <summary>Places a facility; returns it, or Entity.Null with the reason.</summary>
        public static Entity PlaceFacility(EntityManager em, FacilityType type, float3 position, float yaw, bool editor, long capacityOverride, out string reason, out long costCents)
        {
            costCents = 0;
            reason = CheckFacility(em, type, position, editor);
            if (reason != null)
            {
                return Entity.Null;
            }

            position.y = GroundAt(position);
            Entity facility = em.CreateEntity(typeof(UtilityFacility));
            PersistentIds.Assign(em, facility);
            var data = new UtilityFacility
            {
                Type = new FixedString64Bytes(type.Id),
                Position = position,
                Yaw = yaw,
                CapacityOverride = capacityOverride,
                StoredLitres = type.Role == FacilityRole.Basin ? 0 : type.StorageLitres / 2,   // tanks start half full, basins empty
            };

            math.sincos(yaw, out float sin, out float cos);
            float3 along = new float3(cos, 0f, -sin) * (type.Size * 0.3f);
            switch (type.Role)
            {
                case FacilityRole.Transformer:
                    data.PointA = CreatePoint(em, position - along, type.Kind, type.Rating, facility, 0);
                    data.PointB = CreatePoint(em, position + along, type.Kind, type.LowRating, facility, 1);
                    break;
                case FacilityRole.Pump:
                case FacilityRole.WaterTreatment:   // raw water in at A, treated water out at B
                    data.PointA = CreatePoint(em, position - along, type.Kind, 0, facility, 0);
                    data.PointB = CreatePoint(em, position + along, type.Kind, 0, facility, 1);
                    break;
                case FacilityRole.Consumer:
                    em.AddComponentData(facility, new UtilityConsumer
                    {
                        Position = position, Category = type.Category, Units = type.Units, Floors = type.Floors,
                    });
                    em.AddComponentData(facility, new UtilityService());
                    break;
                default:
                    data.PointA = CreatePoint(em, position, type.Kind, type.Rating, facility, 0);
                    break;
            }

            em.SetComponentData(facility, data);
            costCents = type.CostCents;
            Bump(em);
            return facility;
        }

        /// <summary>
        /// Draws a line from a to b. Each end joins an existing point of the
        /// same network (and voltage) within <see cref="SnapRadius"/>, or a
        /// road junction, or starts a new pole or joint. Returns the line, or
        /// Entity.Null with the reason.
        /// </summary>
        public static Entity BuildLine(EntityManager em, LineType type, float3 a, float3 b, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            reason = CheckLine(em, type, a, b, editor);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity pa = EndPoint(em, type, a, out reason);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity pb = EndPoint(em, type, b, out reason);
            if (reason != null)
            {
                return Entity.Null;
            }

            if (pa == pb)
            {
                reason = Translations.Mark("Both ends are the same point.");
                return Entity.Null;
            }

            float3 posA = em.GetComponentData<UtilityPoint>(pa).Position;
            float3 posB = em.GetComponentData<UtilityPoint>(pb).Position;
            float length = math.distance(posA.xz, posB.xz);
            Entity line = em.CreateEntity(typeof(UtilityLine));
            PersistentIds.Assign(em, line);
            em.SetComponentData(line, new UtilityLine { A = pa, B = pb, Type = new FixedString64Bytes(type.Id), Length = length });
            costCents = (long)(type.CostCentsPerKm * (double)length / 1000.0);

            // Laid in a utility gallery along its route: no trench of its own, so cheaper.
            Entity gallery = OpenSquare.Simulation.Underground.UtilityGalleryEditor.Host(em, type, posA, posB, out _);
            if (gallery != Entity.Null)
            {
                em.AddComponentData(line, new OpenSquare.Simulation.Underground.InGallery { Gallery = gallery });
                costCents = OpenSquare.Core.Underground.UtilityGalleries.LineCostCents(costCents);
            }
            else
            {
                costCents = LineCostCents(type, posA, posB);
            }
            Bump(em);
            return line;
        }

        static Entity EndPoint(EntityManager em, LineType type, float3 p, out string reason)
        {
            reason = null;
            Entity existing = FindPoint(em, p, type.Kind, type.Rating, s_EndpointSnap);
            if (existing != Entity.Null)
            {
                return existing;
            }

            if (type.Kind == UtilityKind.Power)
            {
                // A point of another voltage here: the player needs a transformer, not a joint.
                using var query = em.CreateEntityQuery(typeof(UtilityPoint));
                using NativeArray<UtilityPoint> points = query.ToComponentDataArray<UtilityPoint>(Allocator.Temp);
                foreach (UtilityPoint pt in points)
                {
                    if (pt.Kind == UtilityKind.Power && pt.Rating != type.Rating && pt.Facility != Entity.Null && math.distance(pt.Position.xz, p.xz) <= SnapRadius * 0.5f)
                    {
                        reason = Translations.Mark("Lines of different voltages join only through a transformer.");
                        return Entity.Null;
                    }
                }
            }

            Entity node = RoadNetworkEditor.FindNode(em, p, s_EndpointSnap);
            float3 at = node != Entity.Null ? em.GetComponentData<RoadNode>(node).Position : p;
            return CreatePoint(em, at, type.Kind, type.Rating, Entity.Null, 0);
        }

        /// <summary>
        /// Removes the facility at p, or else the line nearest p, with whatever only it held. Returns what was removed.
        /// With <paramref name="takeStateLines"/> false (a town taking out its own facility), another level's lines
        /// joined to it stay, their ends left as plain joints (issue #818).
        /// </summary>
        public static string Remove(EntityManager em, float3 p, float radius, bool takeStateLines = true)
        {
            Entity facility = FindFacility(em, p, radius);
            if (facility != Entity.Null)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(facility);
                foreach (Entity point in new[] { f.PointA, f.PointB })
                {
                    // Only the facility's own points: a gas regulator placed on an older save's joint (issue #254) leaves the joint and its lines.
                    if (point != Entity.Null && em.Exists(point) && em.GetComponentData<UtilityPoint>(point).Facility == facility)
                    {
                        if (RemoveLinesAt(em, point, takeStateLines))
                        {
                            em.DestroyEntity(point);
                        }
                        else
                        {
                            UtilityPoint joint = em.GetComponentData<UtilityPoint>(point);
                            joint.Facility = Entity.Null;
                            joint.Side = 0;
                            em.SetComponentData(point, joint);
                        }
                    }
                }

                em.DestroyEntity(facility);
                Bump(em);
                return f.Type.ToString();
            }

            Entity line = FindLine(em, p, radius);
            // A landmark's pipe or cable bridge (#591) goes only with the landmark.
            if (line == Entity.Null || em.HasComponent<Roads.LandmarkUtilityRun>(line))
            {
                return null;
            }

            UtilityLine l = em.GetComponentData<UtilityLine>(line);
            em.DestroyEntity(line);
            RemoveIfOrphan(em, l.A);
            RemoveIfOrphan(em, l.B);
            Bump(em);
            return l.Type.ToString();
        }

        /// <summary>
        /// A placed landmark's pipe or cable bridge (issue #591): a line of
        /// <paramref name="kind"/> and <paramref name="rating"/> (the catalogue's
        /// buried type for it, as under a road) through the points, each end that
        /// joins taking a point of its network (and voltage) within the snap radius,
        /// the rest new joints. Its lines are marked <see cref="Roads.LandmarkUtilityRun"/>,
        /// free (the landmark is the structure). Returns the lines made; 0 when the
        /// catalogue has no such line.
        /// </summary>
        public static int BuildCarriedRun(EntityManager em, UtilityKind kind, ushort rating, List<(double X, double Y, double Z)> points,
            bool joinStart, bool joinEnd, int assetId, byte deck)
        {
            LineType type = UtilityCatalog.ForModule(kind, rating);
            if (type == null || points == null || points.Count < 2) return 0;
            GetOrCreateNetworks(em);
            var ends = new Entity[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var p = new float3((float)points[i].X, (float)points[i].Y, (float)points[i].Z);
                bool joins = (i == 0 && joinStart) || (i == points.Count - 1 && joinEnd);
                ends[i] = joins ? FindPoint(em, p, type.Kind, type.Rating, SnapRadius) : Entity.Null;
                if (ends[i] == Entity.Null || (i > 0 && ends[i] == ends[i - 1])) ends[i] = CreatePoint(em, p, type.Kind, type.Rating, Entity.Null, 0);
            }

            int made = 0;
            for (int i = 1; i < ends.Length; i++)
            {
                float3 a = em.GetComponentData<UtilityPoint>(ends[i - 1]).Position, b = em.GetComponentData<UtilityPoint>(ends[i]).Position;
                Entity line = em.CreateEntity(typeof(UtilityLine));
                PersistentIds.Assign(em, line);
                em.SetComponentData(line, new UtilityLine { A = ends[i - 1], B = ends[i], Type = new FixedString64Bytes(type.Id), Length = math.distance(a.xz, b.xz) });
                em.AddComponentData(line, new Roads.LandmarkUtilityRun { AssetId = assetId, Deck = deck });
                made++;
            }

            Bump(em);
            return made;
        }

        /// <summary>Removes the pipe and cable bridges of the placed assets named (issue #591), and the joints left with nothing. Returns the lines removed.</summary>
        public static int RemoveCarriedRuns(EntityManager em, ICollection<int> assetIds)
        {
            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>(), ComponentType.ReadOnly<Roads.LandmarkUtilityRun>());
            if (query.IsEmpty) return 0;
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            var orphans = new List<Entity>();
            int removed = 0;
            foreach (Entity line in entities)
            {
                if (!assetIds.Contains(em.GetComponentData<Roads.LandmarkUtilityRun>(line).AssetId)) continue;
                UtilityLine l = em.GetComponentData<UtilityLine>(line);
                orphans.Add(l.A);
                orphans.Add(l.B);
                em.DestroyEntity(line);
                removed++;
            }

            foreach (Entity point in orphans) RemoveIfOrphan(em, point);
            if (removed > 0) Bump(em);
            return removed;
        }

        /// <summary>Removes the lines at a point; false when some of another level's stay on it.</summary>
        static bool RemoveLinesAt(EntityManager em, Entity point, bool takeStateLines)
        {
            bool all = true;
            using var query = em.CreateEntityQuery(typeof(UtilityLine));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            var others = new List<Entity>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].A == point || lines[i].B == point)
                {
                    if (!takeStateLines && Transmission.StateOwns(UtilityRules.Current, UtilityCatalog.Line(lines[i].Type.ToString())))
                    {
                        all = false;
                        continue;
                    }

                    others.Add(lines[i].A == point ? lines[i].B : lines[i].A);
                    em.DestroyEntity(entities[i]);
                }
            }

            foreach (Entity other in others)
            {
                RemoveIfOrphan(em, other);
            }

            return all;
        }

        // ------------------------------------------------------------ what a town may not take out (issue #818)

        /// <summary>
        /// Whether what <see cref="Remove"/> would take at p is another level's, or
        /// carries another level's line: the facility there (and the lines on it),
        /// else the line nearest p. <paramref name="target"/> gets why the facility
        /// or line itself may not be removed by the municipality, or null.
        /// </summary>
        public static bool RemovalTouchesState(EntityManager em, float3 p, float radius, out string target)
        {
            target = null;
            UtilityRules rules = UtilityRules.Current;
            Entity facility = FindFacility(em, p, radius);
            if (facility != Entity.Null)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(facility);
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                if (Transmission.StateOwns(rules, type))
                {
                    target = Owner(rules.Layer(type.Layer).Owner);
                    return true;
                }

                using var query = em.CreateEntityQuery(typeof(UtilityLine));
                using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
                foreach (UtilityLine l in lines)
                {
                    foreach (Entity point in new[] { f.PointA, f.PointB })
                    {
                        if (point != Entity.Null && (l.A == point || l.B == point) && em.Exists(point) &&
                            em.GetComponentData<UtilityPoint>(point).Facility == facility &&
                            Transmission.StateOwns(rules, UtilityCatalog.Line(l.Type.ToString())))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            Entity line = FindLine(em, p, radius);
            if (line == Entity.Null || em.HasComponent<Roads.LandmarkUtilityRun>(line))
            {
                return false;
            }

            LineType kind = UtilityCatalog.Line(em.GetComponentData<UtilityLine>(line).Type.ToString());
            if (!Transmission.StateOwns(rules, kind))
            {
                return false;
            }

            target = Owner(rules.Layer(kind.Layer).Owner);
            return true;
        }

        /// <summary>
        /// Why the facility or line at p may not be removed, or null. The command
        /// and the tools' previews use it. The scenario editor and a player acting
        /// as the state (<paramref name="asState"/>, checked as <c>state.grid</c>
        /// by the command) may remove anything.
        /// </summary>
        public static string CheckRemove(EntityManager em, float3 p, float radius, bool editor, bool asState)
        {
            if (editor || asState)
            {
                return null;
            }

            RemovalTouchesState(em, p, radius, out string target);
            return target;
        }

        /// <summary>The first module of a road that is another level's, as its line type, or null.</summary>
        public static LineType StateModule(CrossSection section)
        {
            if (section != null)
            {
                foreach (UndergroundModule m in section.Modules)
                {
                    if (UtilityCatalog.ForModule(m.Kind, m.Rating) is LineType type && Transmission.StateOwns(UtilityRules.Current, type))
                    {
                        return type;
                    }
                }
            }

            return null;
        }

        /// <summary>Why a road with this cross-section may not be destroyed by the municipality: another level's line lies under it. Null when none does.</summary>
        public static string RoadRemovalRefusal(CrossSection section) =>
            StateModule(section) is LineType type ? Owner(UtilityRules.Current.Layer(type.Layer).Owner) : null;

        /// <summary><see cref="RoadRemovalRefusal(CrossSection)"/> over the decks of placed structures (issue #591), which go with them.</summary>
        public static string DeckRemovalRefusal(EntityManager em, ICollection<int> assetIds)
        {
            if (assetIds == null || assetIds.Count == 0)
            {
                return null;
            }

            using var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<Roads.LandmarkDeck>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity deck in entities)
            {
                if (assetIds.Contains(em.GetComponentData<Roads.LandmarkDeck>(deck).AssetId) &&
                    RoadRemovalRefusal(SegmentCrossSection.Read(em, deck)) is string reason)
                {
                    return reason;
                }
            }

            return null;
        }

        /// <summary>
        /// A road's new cross-section as the municipality may make it: where
        /// another level's line lies under the road, or the new one would add one,
        /// that utility's modules stay as they are; the rest of the change goes
        /// through. Returns <paramref name="becomes"/> itself when nothing needs keeping.
        /// </summary>
        public static CrossSection KeepStateModules(CrossSection old, CrossSection becomes)
        {
            if (old == null || becomes == null)
            {
                return becomes;
            }

            var kinds = new List<UtilityKind>();
            CollectStateKinds(old, becomes, kinds);
            CollectStateKinds(becomes, old, kinds);
            if (kinds.Count == 0)
            {
                return becomes;
            }

            CrossSection kept = becomes.Clone();
            foreach (UtilityKind kind in kinds)
            {
                kept.Modules.RemoveAll(m => m.Kind == kind);
                foreach (UndergroundModule m in old.Modules)
                {
                    if (m.Kind != kind)
                    {
                        continue;
                    }

                    // Where it lies, unless the road got too narrow for that: then at its usual place.
                    if (math.abs(m.Offset) <= kept.HalfWidth - 0.2f)
                    {
                        kept.Modules.Add(m);
                    }
                    else
                    {
                        kept = kept.WithModule(kind, true, m.Rating);
                    }
                }
            }

            return kept;
        }

        /// <summary>The utilities with another level's module in <paramref name="section"/> that <paramref name="other"/> lacks or has at another rating.</summary>
        static void CollectStateKinds(CrossSection section, CrossSection other, List<UtilityKind> into)
        {
            foreach (UndergroundModule m in section.Modules)
            {
                if (into.Contains(m.Kind) || !(UtilityCatalog.ForModule(m.Kind, m.Rating) is LineType type) ||
                    !Transmission.StateOwns(UtilityRules.Current, type))
                {
                    continue;
                }

                bool same = false;
                foreach (UndergroundModule o in other.Modules)
                {
                    same |= o.Kind == m.Kind && o.Rating == m.Rating;
                }

                if (!same)
                {
                    into.Add(m.Kind);
                }
            }
        }

        /// <summary>Removes a plain junction no line uses any more.</summary>
        static void RemoveIfOrphan(EntityManager em, Entity point)
        {
            if (!em.Exists(point) || em.GetComponentData<UtilityPoint>(point).Facility != Entity.Null)
            {
                return;
            }

            using var query = em.CreateEntityQuery(typeof(UtilityLine));
            using NativeArray<UtilityLine> lines = query.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            foreach (UtilityLine l in lines)
            {
                if (l.A == point || l.B == point)
                {
                    return;
                }
            }

            em.DestroyEntity(point);
        }

        /// <summary>
        /// Lays (or takes out) a utility line under the road segment nearest p,
        /// through the road's own cross-section (<see cref="CrossSectionEdits.WithModule"/>
        /// and <see cref="RoadNetworkEditor.SetCrossSection"/>), so the road
        /// stays the one owner of what lies under it. Returns false when there is
        /// no road there or nothing changes; the cost is the line's, per length.
        /// </summary>
        public static bool SetRoadModule(EntityManager em, float3 p, UtilityKind kind, ushort rating, bool add, TerraformContext context, out long costCents)
        {
            costCents = 0;
            Entity segment = RoadNetworkEditor.FindSegment(em, p, RoadSpec.SnapRadius, out _);
            if (segment == Entity.Null)
            {
                return false;
            }

            CrossSection section = SegmentCrossSection.Read(em, segment);
            bool has = false;
            foreach (UndergroundModule m in section.Modules)
            {
                if (m.Kind == kind && (!add || m.Rating == rating))
                {
                    has = true;
                }
            }

            if (add == has)
            {
                return false;
            }

            if (!RoadNetworkEditor.SetCrossSection(em, segment, section.WithModule(kind, add, rating), context, out _))
            {
                return false;
            }

            if (add)
            {
                LineType type = UtilityCatalog.ForModule(kind, rating);
                RoadSegment road = em.GetComponentData<RoadSegment>(segment);
                costCents = LineCostCents(type, road.Curve, road.Length);
            }

            Bump(em);
            return true;
        }

        /// <summary>Hands a municipal layer to a concessionaire or takes it back. Returns why not, or null.</summary>
        public static string SetOperator(EntityManager em, UtilityLayer layer, UtilityOperator op)
        {
            UtilityLayerRule rule = UtilityRules.Current.Layer(layer);
            if (rule.Owner != UtilityOwner.Municipal)
            {
                return Owner(rule.Owner);
            }

            if (op == UtilityOperator.Concession && !rule.ConcessionAllowed)
            {
                return Translations.Mark("The rules do not allow a concession here.");
            }

            Entity e = GetOrCreateNetworks(em);
            UtilityNetworks n = em.GetComponentData<UtilityNetworks>(e);
            n.SetOperator(layer, op);
            n.Version++;
            em.SetComponentData(e, n);
            return null;
        }
    }
}
