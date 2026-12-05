using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Services;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Underground;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Presentation.Assets;
using OpenSquare.Presentation.Underground;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Assets;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Services;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// Pick from the world (issue #694): the key left of 1 takes up the tool,
    /// with its options, for whatever is under the cursor: a prop or tree
    /// (and its heading), a public service building, a utility facility or
    /// line, a road or track (its cross-section, how it meets the ground and
    /// its bridge type) or, on open ground, the painted zone. It only chooses
    /// a tool: nothing in the city changes. A scenario's or a role's lock
    /// puts the tool down again, as for its toolbar button.
    /// </summary>
    public sealed class PickTool : MonoBehaviour
    {
        /// <summary>How near a utility line the cursor must be, metres.</summary>
        const float LineReach = 3f;

        /// <summary>How near a prop's middle the cursor must be when it is smaller than that, metres.</summary>
        const float PropReach = 1.5f;

        /// <summary>How far past a road's edge still picks it, and how far its centre line is searched for, metres.</summary>
        const float RoadMargin = 1f, RoadSearch = 40f;

        readonly List<PickCandidate> m_Candidates = new List<PickCandidate>();
        readonly List<System.Action> m_Takes = new List<System.Action>();

        /// <summary>
        /// The key's name on the player's keyboard layout: the one left of 1
        /// (` on a US layout), found by where it is.
        /// </summary>
        public static string KeyName
        {
            get
            {
                string name = Keyboard.current?.backquoteKey.displayName;
                return string.IsNullOrEmpty(name) ? "`" : name;
            }
        }

        // The tools it can take up, looked for once (the HUD asks for the hint line every frame).
        static RoadTool s_Road;
        static ZoningTool s_Zoning;
        static ServiceTool s_Service;
        static PropTool s_Prop;
        static UtilityTool s_Utility;
        static OpenSquare.Presentation.Transport.TransportTool s_Transport;
        static DamTool s_Dam;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Road = null;
            s_Zoning = null;
            s_Service = null;
            s_Prop = null;
            s_Utility = null;
            s_Transport = null;
            s_Dam = null;
        }

        static T Tool<T>(ref T kept) where T : MonoBehaviour
        {
            if (kept == null) kept = FindAnyObjectByType<T>();
            return kept;
        }

        /// <summary>The line about the key under the hint of a tool it can pick, while one is on; null otherwise.</summary>
        public static string HintLine()
        {
            RoadTool road = Tool(ref s_Road);
            ZoningTool zoning = Tool(ref s_Zoning);
            ServiceTool service = Tool(ref s_Service);
            PropTool prop = Tool(ref s_Prop);
            UtilityTool utility = Tool(ref s_Utility);
            OpenSquare.Presentation.Transport.TransportTool transport = Tool(ref s_Transport);
            DamTool dam = Tool(ref s_Dam);
            bool on = transport != null && transport.IsActive || dam != null && dam.IsActive || road != null && road.CurrentMode != RoadTool.Mode.None || zoning != null && zoning.CurrentMode != ZoningTool.Mode.None ||
                      service != null && service.CurrentMode != ServiceTool.Mode.None || prop != null && prop.CurrentMode != PropTool.Mode.None ||
                      utility != null && utility.IsActive;
            return on ? Translations.T("{0} picks the tool for what is under the cursor.", KeyName) : null;
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard == null || !keyboard.backquoteKey.wasPressedThisFrame || !ToolCoordinator.PlainKeys(keyboard)) return;
            Mouse mouse = Mouse.current;
            World world = World.DefaultGameObjectInjectionWorld;
            Camera camera = Camera.main;
            if (mouse == null || camera == null || world == null || !world.IsCreated || !MapSession.HasMap) return;
            Vector2 pointer = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            PickAt(world.EntityManager, hit);
        }

        /// <summary>Takes up the tool for what is at a point on the ground; false when there is nothing to pick.</summary>
        public bool PickAt(EntityManager em, float3 ground)
        {
            m_Candidates.Clear();
            m_Takes.Clear();
            AddProps(em, ground.xz);
            AddService(em, ground.xz);
            AddTransport(em, ground);
            AddDam(ground.xz);
            AddUtilities(em, ground);
            AddRoad(em, ground);
            AddZone(ground.xz);
            int chosen = PickChoice.Choose(m_Candidates);
            if (chosen >= 0) m_Takes[chosen]();
            return chosen >= 0;
        }

        void Add(PickKind kind, float distance, System.Action take)
        {
            m_Candidates.Add(new PickCandidate(kind, distance));
            m_Takes.Add(take);
        }

        void AddProps(EntityManager em, float2 point)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            PropTool tool = FindAnyObjectByType<PropTool>();
            if (catalog == null || tool == null) return;
            TrafficSide side = GameSetup.Current?.TrafficSides.Road ?? TrafficSide.Right;
            foreach (PlacedAsset placed in PlacedAssets.All(em))
            {
                CatalogAsset asset = catalog.Find(placed.AssetKey);
                AssetDefinition d = asset?.Definition;
                // A structure that declares its parts (a landmark bridge) covers roads and water: not picked.
                if (d == null || d.Clearance != null || !PlaceAssetsCommand.CanPlace(d)) continue;
                float distance = math.distance(point, placed.Position);
                bool under = distance <= PropReach ||
                             d.WidthMetres > 0 && d.DepthMetres > 0 &&
                             ServiceTool.Footprint(new float3((float)d.WidthMetres, 0f, (float)d.DepthMetres), placed.Position, placed.Yaw).Contains(point, 0.5f);
                // Only what the props menu offers today.
                if (!under || !AssetCatalog.FitsSide(asset, side) || !AssetCalendar.Offered(asset)) continue;
                string id = asset.FullId;
                float yaw = placed.Yaw;
                Add(PickKind.Prop, distance, () =>
                {
                    tool.Pick(id);
                    // In a row the heading is the turn from the row's direction, not the prop's own.
                    if (tool.CurrentMode == PropTool.Mode.Single) tool.SetYaw(yaw);
                });
            }
        }

        void AddService(EntityManager em, float2 point)
        {
            ServiceTool tool = FindAnyObjectByType<ServiceTool>();
            int id = tool != null ? ServiceTool.BuildingAt(em, point) : 0;
            if (id == 0 || !ServiceBuildings.TryFind(em, id, out _, out ServiceBuilding building)) return;
            ServiceType type = ServiceRegistry.Current.Find(building.TypeKey);
            if (type == null) return;
            Add(PickKind.ServiceBuilding, math.distance(point, building.Position), () => tool.Pick(type.Id));
        }

        /// <summary>A car park, depot or stop: takes up the transport tool placing that type (issue #828).</summary>
        void AddTransport(EntityManager em, float3 ground)
        {
            OpenSquare.Presentation.Transport.TransportTool tool = FindAnyObjectByType<OpenSquare.Presentation.Transport.TransportTool>();
            if (tool == null) return;
            Entity found = OpenSquare.Simulation.Transport.TransportEditor.FindFacility(em, ground, 1f);
            if (found == Entity.Null) return;
            OpenSquare.Simulation.Transport.TransportFacility facility = em.GetComponentData<OpenSquare.Simulation.Transport.TransportFacility>(found);
            string id = facility.Type.ToString();
            OpenSquare.Core.Transport.TransportFacilityType type = OpenSquare.Core.Transport.TransportCatalog.Type(id);
            if (type == null) return;
            float distance = OpenSquare.Simulation.Transport.TransportEditor.DistanceToRect(facility.Footprint(type), ground.xz);
            Add(PickKind.TransportFacility, distance, () => tool.SelectPlace(id));
        }

        /// <summary>A built dam: takes up the dam tool, a new wall starting as its type (issue #828).</summary>
        void AddDam(float2 point)
        {
            DamTool tool = FindAnyObjectByType<DamTool>();
            Dam dam = tool != null ? DamSession.At(point, LineReach) : null;
            if (dam == null || !dam.Built || dam.Xs == null || dam.Zs == null) return;
            float distance = float.MaxValue;
            for (int i = 0; i < dam.Xs.Length && i < dam.Zs.Length; i++)
            {
                distance = math.min(distance, math.distance(point, new float2(dam.Xs[i], dam.Zs[i])));
            }

            DamType type = dam.Type;
            Add(PickKind.Dam, distance, () => tool.PickType(type));
        }

        void AddUtilities(EntityManager em, float3 ground)
        {
            UtilityTool tool = FindAnyObjectByType<UtilityTool>();
            if (tool == null) return;
            Entity facility = UtilityEditor.FindFacility(em, ground, 1f);
            if (facility != Entity.Null)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(facility);
                string id = f.Type.ToString();
                if (UtilityCatalog.Facility(id) != null)
                {
                    Add(PickKind.UtilityFacility, math.distance(f.Position.xz, ground.xz), () => tool.PickType(id, f.Yaw));
                }
            }

            Entity found = UtilityEditor.FindLine(em, ground, LineReach);
            // A landmark's pipe or cable bridge is not the player's to draw.
            if (found == Entity.Null || em.HasComponent<LandmarkUtilityRun>(found)) return;
            UtilityLine line = em.GetComponentData<UtilityLine>(found);
            string lineId = line.Type.ToString();
            LineType type = UtilityCatalog.Line(lineId);
            if (type == null) return;
            // What cannot be seen is not picked: buried lines need a utility's map mode or the underground view.
            if (!type.Overhead && UtilityView.Overlay == UtilityOverlay.Off && UndergroundView.Mode == UndergroundViewMode.Off) return;
            float distance = UtilityEditor.DistanceToSegmentXZ(ground, em.GetComponentData<UtilityPoint>(line.A).Position,
                em.GetComponentData<UtilityPoint>(line.B).Position, out _);
            Add(PickKind.UtilityLine, distance, () => tool.PickType(lineId));
        }

        void AddRoad(EntityManager em, float3 ground)
        {
            RoadTool tool = FindAnyObjectByType<RoadTool>();
            if (tool == null) return;
            Entity found = RoadNetworkEditor.FindSegment(em, ground, RoadSearch, out float t);
            if (found == Entity.Null) return;
            RoadSegment segment = em.GetComponentData<RoadSegment>(found);
            CrossSection section = SegmentCrossSection.Read(em, found);
            float distance = math.distance(segment.Curve.Position(t).xz, ground.xz);
            if (distance > section.HalfWidth + RoadMargin) return;
            // A tunnel is picked only while the underground shows.
            if (UndergroundView.Mode == UndergroundViewMode.Off && segment.InTunnelAt(t, MapSession.GroundHeight(ground.x, ground.z), section.Class)) return;
            BridgeStyle bridge = BridgeStyle.Auto;
            if (em.HasBuffer<RoadBridgeSpan>(found))
            {
                DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(found, true);
                if (spans.Length > 0) bridge = PickChoice.StyleOf(spans[0].Type);
            }

            Add(PickKind.Road, distance, () =>
            {
                RoadTool.Section = section;
                RoadTool.SetVertical(segment.Vertical);
                RoadTool.Bridge = bridge;
                // Straight or curved stays as it was; from any other mode, straight.
                tool.SetMode(tool.CurrentMode == RoadTool.Mode.CurvedRoad ? RoadTool.Mode.CurvedRoad : RoadTool.Mode.StraightRoad);
            });
        }

        void AddZone(float2 point)
        {
            ZoningTool tool = FindAnyObjectByType<ZoningTool>();
            TerrainMap map = MapSession.Current;
            if (tool == null || !map.Definition.Contains(point)) return;
            ZoneRules zone = ZoningMap.ZoneAt(map, point);
            if (zone == null) return;
            Add(PickKind.Zone, 0f, () => tool.SetMode(ZoningTool.Mode.Paint, zone.Id));
        }
    }
}
