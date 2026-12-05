using System;
using System.Globalization;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Services;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Zoning;
using OpenSquare.Presentation.Assets;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Assets;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Services;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// Puts up public service buildings (issue #278, docs/design/SERVICES.md):
    /// a type from <see cref="ServiceRegistry"/>, drawn as its asset's model
    /// where it will stand, its footprint outlined green where it may go and
    /// red where it may not (and why, in the hint), its reach ringed on the
    /// ground, its cost in the hint. It faces the nearest road until R turns
    /// it by hand (O faces the road again). Remove mode pulls one down. Acts
    /// only through commands (<see cref="PlaceServiceBuildingCommand"/>,
    /// <see cref="RemoveServiceBuildingCommand"/>).
    /// </summary>
    public sealed class ServiceTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Place,
            Remove,
        }

        public const float CoarseTurn = 15f;
        public const float FineTurn = 1f;

        /// <summary>
        /// Whether the player may build a type at all beyond who runs it
        /// (<see cref="ServiceOwnership"/>): the reason it is refused (English,
        /// marked for translation: the scenario has not unlocked it), or null.
        /// Set by the game UI; null lets everything through.
        /// </summary>
        public static Func<ServiceType, string> Refusal;

        const int Ok = 0, No = 1, Reach = 2, Full = 3, NewHomes = 4;

        public Mode CurrentMode { get; private set; }

        /// <summary>The service type placed (<see cref="ServiceType.Id"/>).</summary>
        public string TypeId { get; private set; }

        /// <summary>Heading of the front, degrees clockwise from north.</summary>
        public float Yaw { get; private set; }

        /// <summary>True while the building turns to face the nearest road by itself.</summary>
        public bool FacesRoad { get; private set; } = true;

        public bool HasHover { get; private set; }
        public float2 Hover { get; private set; }

        /// <summary>Why the spot under the cursor is refused (English, marked), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>The building under the cursor in remove mode, 0 for none.</summary>
        public int HoverBuilding { get; private set; }

        /// <summary>What the last command said: its cost, or why it was refused. Already translated.</summary>
        public string LastMessage { get; private set; }

        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(5);
        Mesh m_Mesh;
        Material[] m_Materials;
        ISimCommand m_Pending;
        Vector2 m_RightPress;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Refusal = null;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Service tool preview" };
            m_Mesh.MarkDynamic();
            m_Materials = new[]
            {
                CityMaterials.Unlit(new Color(0.35f, 0.85f, 0.45f)),
                CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f)),
                CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f)),
                CityMaterials.Unlit(new Color(0.6f, 0.8f, 1f)),
                CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f)),
            };
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && CurrentMode != Mode.None) SetMode(Mode.None);
        }

        public bool IsOn(Mode mode) => CurrentMode == mode;

        public void SetMode(Mode mode)
        {
            CurrentMode = mode;
            HasHover = false;
            Reason = null;
            if (mode != Mode.None) ToolCoordinator.Activate(this);
        }

        public void Toggle(Mode mode) => SetMode(CurrentMode == mode ? Mode.None : mode);

        /// <summary>Picks the type to place and turns placing on.</summary>
        public void Pick(string typeId)
        {
            TypeId = typeId;
            LastMessage = null;
            if (CurrentMode != Mode.Place) SetMode(Mode.Place);
        }

        /// <summary>The type placed; the registry's first until one is picked.</summary>
        public ServiceType Type
        {
            get
            {
                ServiceRegistry registry = ServiceRegistry.Current;
                ServiceType t = registry.Find(TypeId);
                if (t == null && registry.Types.Count > 0)
                {
                    t = registry.Types[0];
                    TypeId = t.Id;
                }

                return t;
            }
        }

        /// <summary>Turns it by hand: it no longer faces the road by itself.</summary>
        public void Turn(float degrees)
        {
            FacesRoad = false;
            Yaw = Wrap360(Yaw + degrees);
        }

        public void FaceRoad() => FacesRoad = true;

        static float Wrap360(float degrees)
        {
            float d = degrees % 360f;
            return d < 0f ? d + 360f : d;
        }

        // ------------------------------------------------------------------ assets and footprints

        /// <summary>The asset a type is put up as today: the first of its assets the catalog has and the calendar offers.</summary>
        public static CatalogAsset AssetOf(ServiceType type)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog == null) return null;
            string full = ServicePlacement.AssetFor(type, id =>
            {
                CatalogAsset a = catalog.Find(id) ?? catalog.FindLoose(id);
                return a != null && AssetCalendar.Offered(a) ? a.FullId : null;
            });
            return catalog.Find(full);
        }

        /// <summary>Whether some asset of the type is in the loaded packages at all, offered today or not.</summary>
        static bool HasAnyAsset(ServiceType type)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            return catalog != null && ServicePlacement.AssetFor(type, id => (catalog.Find(id) ?? catalog.FindLoose(id))?.FullId) != null;
        }

        /// <summary>Width, depth and height of an asset (a stand-in box for none), metres.</summary>
        public static float3 SizeOf(CatalogAsset asset)
        {
            AssetDefinition d = asset?.Definition;
            if (d == null || d.WidthMetres <= 0 || d.DepthMetres <= 0) return new float3(ServicePlacement.StandInSize, 8f, ServicePlacement.StandInSize);
            return new float3((float)d.WidthMetres, (float)math.max(3.0, d.HeightMetres), (float)d.DepthMetres);
        }

        /// <summary>The footprint of a building of a size at a position, its front turned to a heading in degrees.</summary>
        public static Rect2 Footprint(float3 size, float2 position, float yawDegrees)
        {
            ServicePlacement.Axes(yawDegrees, out float fx, out float fz, out _, out _);
            return new Rect2(position, new float2(fx, fz), new float2(size.x, size.z) * 0.5f);
        }

        /// <summary>The footprint of a building standing in the city.</summary>
        public static Rect2 Footprint(in ServiceBuilding b) =>
            Footprint(SizeOf(AssetCatalog.Current?.Find(b.AssetKey)), b.Position, b.Yaw);

        /// <summary>Where a building stands: on the lowest ground under its corners, so none of it floats.</summary>
        public static float BaseHeight(float3 size, float2 position, float yawDegrees)
        {
            float low = MapSession.GroundHeight(position.x, position.y);
            foreach ((float x, float z) in ServicePlacement.Corners(position.x, position.y, yawDegrees, size.x, size.z))
            {
                low = math.min(low, MapSession.GroundHeight(x, z));
            }

            return low;
        }

        // ------------------------------------------------------------------ the site check

        /// <summary>
        /// Why the player may build none of a type anywhere today (marked
        /// English), or null: who runs it, then the calendar. The menu greys
        /// the type with it (issue #602); the scenario's locks it greys by
        /// their feature. The scenario editor refuses neither.
        /// </summary>
        public static string EntryRefusal(ServiceType type, bool editor) =>
            editor || type == null ? null : OwnerRefusal(type) ?? DateRefusal(type, AssetOf(type));

        static string OwnerRefusal(ServiceType type) =>
            ServiceOwnership.PlayerRuns(type.CategoryId) ? null : Translations.Mark("The state runs this service.");

        static string DateRefusal(ServiceType type, CatalogAsset asset) =>
            asset != null || !HasAnyAsset(type) ? null
            : LockedByAchievement(type) ? Translations.Mark("Locked: an achievement unlocks it.")
            : Translations.Mark("Not available on this date.");

        /// <summary>Whether an achievement alone keeps every model of the type that the calendar would offer from being put up (issue #828).</summary>
        static bool LockedByAchievement(ServiceType type)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            long? now = AssetCalendar.Now();
            if (catalog == null || !now.HasValue) return false;
            OpenSquare.Core.Calendar.CalendarDate today = OpenSquare.Core.Calendar.GameCalendar.ToDate(now.Value);
            foreach (string id in type.AssetIds)
            {
                CatalogAsset a = catalog.Find(id) ?? catalog.FindLoose(id);
                if (a != null && OpenSquare.Core.Achievements.AchievementAssetRule.HidesOnly(a, today)) return true;
            }

            return false;
        }

        /// <summary>
        /// Why a building of a type may not go up at a spot (English, marked
        /// for translation), or null when it may: who runs it (the ruleset's
        /// owner, then <see cref="Refusal"/>), the calendar, the map edge,
        /// protected areas, water, slope, what already stands there (roads,
        /// buildings, utilities, stops, depots, landmarks, other services),
        /// an entrance on a road and the money. The scenario editor skips who
        /// runs it, the calendar, protected areas, the road and the money.
        /// </summary>
        public static string Check(EntityManager em, ServiceType type, CatalogAsset asset, float2 position, float yawDegrees, bool editor, out long costCents)
        {
            costCents = 0;
            if (type == null) return Translations.Mark("There is no such public service.");
            if (!editor && OwnerRefusal(type) is string state) return state;
            if (!editor && Refusal?.Invoke(type) is string refused) return refused;
            if (!editor && DateRefusal(type, asset) is string undated) return undated;

            float3 size = SizeOf(asset);
            Rect2 footprint = Footprint(size, position, yawDegrees);
            (float x, float z)[] corners = ServicePlacement.Corners(position.x, position.y, yawDegrees, size.x, size.z);
            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                foreach ((float x, float z) in corners)
                {
                    if (!map.Definition.Contains(new float2(x, z))) return Translations.Mark("Outside the map.");
                }

                // Protected areas (issue #118), as the command checks them.
                if (ProtectedAreas.BuildingRefusal(map, position, ProtectedBuilding.PublicService, editor) is string protectedArea) return protectedArea;
                if (map.IsWater(position)) return Translations.Mark("Cannot stand in the water.");
                foreach ((float x, float z) in corners)
                {
                    if (map.IsWater(new float2(x, z))) return Translations.Mark("Cannot stand in the water.");
                }

                float slope = ServicePlacement.Slope(
                    MapSession.GroundHeight(corners[0].x, corners[0].z), MapSession.GroundHeight(corners[1].x, corners[1].z),
                    MapSession.GroundHeight(corners[2].x, corners[2].z), MapSession.GroundHeight(corners[3].x, corners[3].z), size.x, size.z);
                if (slope > ServicePlacement.MaxSlope) return Translations.Mark("The ground is too steep here: level it first.");
            }

            foreach (ServiceBuilding other in ServiceBuildings.All(em))
            {
                if (Rect2.Overlap(footprint, Footprint(other))) return Translations.Mark("Another public service stands here.");
            }

            if (TransportEditor.OverlapsRoad(em, footprint, underDecks: true)) return Translations.Mark("A road runs through it.");
            // Under a bridge or viaduct it fits below the deck, clear of the piers (issue #35).
            if (OpenSquare.Simulation.Roads.OverheadStructures.BuildingRefusal(em, footprint, BaseHeight(size, position, yawDegrees), size.y) is string overhead) return overhead;
            if (TransportEditor.OverlapsBuilding(em, footprint) || TransportEditor.OverlapsUtility(em, footprint) ||
                OverlapsTransport(em, footprint) || OverlapsLandmark(em, footprint))
            {
                return Translations.Mark("Something else stands here.");
            }

            if (!editor)
            {
                (float ex, float ez) = ServicePlacement.Entrance(position.x, position.y, yawDegrees, size.z);
                float3 entrance = new float3(ex, MapSession.GroundHeight(ex, ez), ez);
                if (RoadNetworkEditor.FindSegment(em, entrance, TransportEditor.EntranceReach, out _, TrackNetwork.Road) == Entity.Null)
                {
                    return Translations.Mark("The entrance must face a road.");
                }

                costCents = type.BuildCostCents;
                MunicipalBudget budget = EconomySession.Current?.Budget;
                if (budget != null && costCents > 0 && !budget.CanAfford(costCents)) return Translations.Mark("The city cannot afford it.");
            }

            return null;
        }

        static bool OverlapsTransport(EntityManager em, in Rect2 footprint)
        {
            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType t = TransportCatalog.Type(f.Type.ToString());
                if (t != null && Rect2.Overlap(footprint, f.Footprint(t))) return true;
            }

            return false;
        }

        /// <summary>A placed landmark or building asset (not a prop or tree: those are cleared by hand).</summary>
        static bool OverlapsLandmark(EntityManager em, in Rect2 footprint)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog == null) return false;
            foreach (PlacedAsset placed in PlacedAssets.All(em))
            {
                AssetDefinition d = catalog.Find(placed.AssetKey)?.Definition;
                if (d == null || d.Type == BuildingType.Prop || d.WidthMetres <= 0 || d.DepthMetres <= 0) continue;
                // A structure that declares its parts (issue #571, a landmark bridge): only its towers and piers are in the way;
                // under its deck the overhead check decides.
                if (d.Clearance != null) continue;
                Rect2 r = Footprint(new float3((float)d.WidthMetres, 0f, (float)d.DepthMetres), placed.Position, placed.Yaw);
                if (Rect2.Overlap(footprint, r)) return true;
            }

            return false;
        }

        /// <summary>The service building whose footprint holds a point, 0 for none.</summary>
        public static int BuildingAt(EntityManager em, float2 point)
        {
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                if (Footprint(b).Contains(point, 1f)) return b.Id;
            }

            return 0;
        }

        /// <summary>The heading that turns a building's front to the nearest road within reach, or null.</summary>
        static float? RoadHeading(EntityManager em, float2 position, float depth)
        {
            float3 p = new float3(position.x, 0f, position.y);
            Entity segment = RoadNetworkEditor.FindSegment(em, p, depth * 0.5f + TransportEditor.EntranceReach, out float t, TrackNetwork.Road);
            if (segment == Entity.Null) return null;
            float2 to = em.GetComponentData<RoadSegment>(segment).Curve.Position(t).xz - position;
            if (math.lengthsq(to) < 1e-4f) return null;
            return Wrap360(math.degrees(math.atan2(to.x, to.y)));
        }

        // ------------------------------------------------------------------ input

        void Update()
        {
            CollectResult();
            HasHover = false;
            HoverBuilding = 0;
            if (CurrentMode == Mode.None) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            World world = World.DefaultGameObjectInjectionWorld;
            if (mouse == null || world == null || !world.IsCreated || !MapSession.HasMap) return;
            if (keyboard != null)
            {
                if (keyboard.escapeKey.wasPressedThisFrame)
                {
                    SetMode(Mode.None);
                    return;
                }

                if (keyboard.rKey.wasPressedThisFrame) Turn(keyboard.shiftKey.isPressed ? FineTurn : CoarseTurn);
                if (keyboard.oKey.wasPressedThisFrame) FaceRoad();
            }

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            if (mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f)
            {
                SetMode(Mode.None);
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            EntityManager em = world.EntityManager;
            HasHover = true;
            Hover = math.round(hit.xz * 10f) / 10f;

            if (CurrentMode == Mode.Remove)
            {
                HoverBuilding = BuildingAt(em, Hover);
                Reason = HoverBuilding == 0 ? Translations.Mark("No public service building here.") : null;
                if (mouse.leftButton.wasPressedThisFrame && HoverBuilding != 0) Send(new RemoveServiceBuildingCommand(HoverBuilding));
                return;
            }

            ServiceType type = Type;
            CatalogAsset asset = AssetOf(type);
            if (FacesRoad && RoadHeading(em, Hover, SizeOf(asset).z) is float heading) Yaw = heading;
            bool editor = GameSession.IsScenarioEditor;
            // The state's service is checked as the state will build it, and its spot is asked for, not built on (issue #608).
            bool asks = Asks(type, asset);
            Reason = Check(em, type, asset, Hover, Yaw, editor || asks, out _);
            if (type != null) UpdatePreview(em, type);
            if (mouse.leftButton.wasPressedThisFrame && Reason == null)
            {
                // The asset's full id names both the service and the model; a type with no model goes by its own id.
                string service = asset != null && ServiceRegistry.Current.ForAsset(asset.FullId) == type ? asset.FullId : type.Id;
                if (asks) OfferToTheState(service, type, Hover, Yaw);
                else Send(new PlaceServiceBuildingCommand(service, Hover, Yaw, editor));
            }
        }

        /// <summary>
        /// Whether a service in hand is asked of the state rather than built: one the state runs, which the player's
        /// office lobbies for, with nothing else (the scenario's lock, the calendar) in the way.
        /// </summary>
        public static bool Asks(ServiceType type, CatalogAsset asset) =>
            type != null && StateAsks.MayAsk && !ServiceOwnership.PlayerRuns(type.CategoryId) && ServiceOwnership.StateRun(type)
            && Refusal?.Invoke(type) == null && DateRefusal(type, asset) == null;

        void OfferToTheState(string service, ServiceType type, float2 at, float yaw)
        {
            string typeId = type.Id;
            StateAsks.Offer(this, Core.Politics.LobbyKind.Service, type.CategoryId, at,
                share => new LobbyForServiceCommand(service, at, yaw, share), () => this != null && IsOn(Mode.Place) && TypeId == typeId);
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
        }

        /// <summary>Picks up what the last command said once the simulation applied it.</summary>
        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case PlaceServiceBuildingCommand place when place.Placed != 0 || place.Reason != null:
                    LastMessage = place.Reason != null
                        ? Translations.T(place.Reason)
                        : place.CostCents > 0 ? Translations.T("Built for {0}.", DisplayUnits.Money(place.CostCents / 100.0)) : null;
                    m_Pending = null;
                    break;
                case RemoveServiceBuildingCommand remove when remove.Removed:
                    LastMessage = null;
                    m_Pending = null;
                    break;
            }
        }

        // ------------------------------------------------------------------ preview

        /// <summary>Preview building id for the reach's catchment cache: never a real building's.</summary>
        const int PreviewId = int.MinValue;

        /// <summary>How far the cursor moves, metres, or how long passes, seconds, before the travel-time reach is asked again.</summary>
        const float AreaMoveMetres = 10f, AreaSeconds = 0.25f;

        /// <summary>How often the homes are read again while the tool is held, seconds.</summary>
        const float SitesSeconds = 5f;

        /// <summary>Newly reached homes marked on the ground at most.</summary>
        const int MarkedHomes = 1500;

        readonly System.Collections.Generic.List<(float x, float z, float radius)> m_Area = new System.Collections.Generic.List<(float, float, float)>();
        float2 m_AreaAt = new float2(float.NaN);
        uint m_AreaType;
        float m_AreaTime;

        /// <summary>Who the building would reach, and who newly (issue #677).</summary>
        readonly CoveragePreview m_Coverage = new CoveragePreview();
        System.Collections.Generic.List<ServiceSite> m_Sites;
        float m_SitesTime;
        World m_SitesWorld;

        /// <summary>
        /// Asks again what the building would reach, its area and its homes,
        /// when the cursor has moved on, the type changed or the homes are old.
        /// Both are asked from the same spot, so the travel-time search runs once.
        /// </summary>
        void UpdatePreview(EntityManager em, ServiceType type)
        {
            float now = Time.unscaledTime;
            bool old = m_Sites == null || m_SitesWorld != em.World || now >= m_SitesTime + SitesSeconds;
            bool moved = !(math.distance(m_AreaAt, Hover) <= AreaMoveMetres) && now >= m_AreaTime + AreaSeconds;
            if (m_AreaType == type.Key && !moved && !old) return;

            if (old)
            {
                m_Sites = ServiceMonthSystem.Sites(em);
                m_SitesTime = now;
                m_SitesWorld = em.World;
                m_Coverage.Forget();
            }

            m_AreaAt = Hover;
            m_AreaType = type.Key;
            m_AreaTime = now;
            var point = new ServicePoint { Id = PreviewId, TypeKey = type.Key, X = Hover.x, Z = Hover.y, StaffingBp = 10_000, Open = true };
            if (ServiceBuildings.Reach is IServiceReachArea area) area.Area(type, point, m_Area);
            else m_Area.Clear();
            m_Coverage.Count(type, point, CoverageOf(em), m_Sites, ServiceBuildings.Reach, (ServiceBuildings.Reach as TravelTimeReach)?.Revision ?? 0);
        }

        /// <summary>The city's coverage; before the services have run, one with the buildings and nobody assigned.</summary>
        static ServiceCoverageMap CoverageOf(EntityManager em)
        {
            // Only read: the tool makes no entities.
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceCoverageState));
            return q.IsEmpty
                ? ServiceCoverageMap.Empty(ServiceRegistry.Current, ServiceBuildings.Points(em), ServiceBuildings.Reach)
                : ServiceBuildings.Coverage(em);
        }

        /// <summary>The hint's lines on who the building would reach (issue #677).</summary>
        string ReachedText(ServiceType type)
        {
            if (m_Sites == null || m_AreaType != type.Key) return null;
            if (m_Coverage.CityWide) return Translations.T("It serves the whole city, not the homes near it.");
            if (m_Coverage.Households == 0) return Translations.T("No households in its reach that it could serve.");
            string text = Translations.T("Households in reach: {0}; new to {1}: {2}.",
                DisplayUnits.Count(m_Coverage.Households), Translations.T(CategoryName(type)), DisplayUnits.Count(m_Coverage.NewHouseholds));
            if (type.Demand != ServiceDemand.Households)
            {
                text += " " + Translations.T("{0} in reach: {1}, new: {2}; it has room for {3}.", ClientsName(type.Demand),
                    DisplayUnits.Count(m_Coverage.Clients), DisplayUnits.Count(m_Coverage.NewClients), DisplayUnits.Count(type.Capacity));
            }
            else
            {
                text += " " + Translations.T("It has room for {0} households.", DisplayUnits.Count(type.Capacity));
            }

            if (m_Coverage.WaitingHouseholds > 0)
            {
                text += " " + Translations.T("Households another one reaches but has no place for: {0}.", DisplayUnits.Count(m_Coverage.WaitingHouseholds));
            }

            return text;
        }

        static string CategoryName(ServiceType type)
        {
            foreach (ServiceCategory c in ServiceRegistry.Current.Categories)
            {
                if (c.Id == type.CategoryId) return c.Name;
            }

            return type.Name;
        }

        /// <summary>What a demand's clients are called, translated.</summary>
        static string ClientsName(ServiceDemand demand) => demand switch
        {
            ServiceDemand.Pupils => Translations.T("Pupils"),
            ServiceDemand.PrimaryPupils => Translations.T("Pupils in basic education"),
            ServiceDemand.SecondaryPupils => Translations.T("Pupils in upper secondary"),
            ServiceDemand.Students => Translations.T("Students"),
            ServiceDemand.Infants => Translations.T("Infants in day care"),
            _ => Translations.T("Residents"),
        };

        /// <summary>
        /// The reach of the building being placed. With coverage by travel time
        /// (<see cref="IServiceReachArea"/>, issue #280) the area it reaches over
        /// the networks: the walk round it and a ring round every network node
        /// it reaches, as wide as the walk left there. Otherwise, or where
        /// there is no network yet, the straight-line rings: its range and,
        /// inside, where it serves at full strength. The homes it would newly
        /// reach are dotted.
        /// </summary>
        void ReachPreview(ServiceType type)
        {
            if (m_AreaType == type.Key)
            {
                for (int i = 0; i < m_Coverage.Newly.Count && i < MarkedHomes; i++)
                {
                    ServiceSite s = m_Coverage.Newly[i];
                    m_Builder.AddDisc(NewHomes, new float3(s.X, 0f, s.Z), 3.5f, 0.8f);
                }
            }

            if (ServiceBuildings.Reach is IServiceReachArea && !(ServiceBuildings.Reach is StraightLineReach) && m_AreaType == type.Key)
            {
                // One disc is the fallback (no network for the type yet): the plain rings say more.
                if (m_Area.Count > 1)
                {
                    float2 shift = Hover - m_AreaAt;
                    for (int i = 0; i < m_Area.Count && i < 600; i++)
                    {
                        (float x, float z, float radius) d = m_Area[i];
                        Ring(i == 0 ? Reach : Full, new float2(d.x, d.z) + (i == 0 ? shift : float2.zero), d.radius, i == 0 ? 1f : 0.5f);
                    }

                    return;
                }
            }

            Ring(Reach, Hover, type.RangeMetres, 1.2f);
            Ring(Full, Hover, ServicePlacement.FullStrengthRadius(type), 0.6f);
        }

        void LateUpdate()
        {
            if (!HasHover || CurrentMode == Mode.None) return;
            m_Builder.Clear();
            if (CurrentMode == Mode.Remove)
            {
                World world = World.DefaultGameObjectInjectionWorld;
                if (HoverBuilding != 0 && world != null && world.IsCreated &&
                    ServiceBuildings.TryFind(world.EntityManager, HoverBuilding, out _, out ServiceBuilding b))
                {
                    float3 size = SizeOf(AssetCatalog.Current?.Find(b.AssetKey));
                    Outline(No, b.Position, b.Yaw, size);
                }
                else
                {
                    m_Builder.AddDisc(No, new float3(Hover.x, 0f, Hover.y), 4f, 0.5f);
                }
            }
            else
            {
                ServiceType type = Type;
                CatalogAsset asset = AssetOf(type);
                float3 size = SizeOf(asset);
                int bucket = Reason == null ? Ok : No;
                Outline(bucket, Hover, Yaw, size);
                (float ex, float ez) = ServicePlacement.Entrance(Hover.x, Hover.y, Yaw, size.z);
                m_Builder.AddDisc(bucket, new float3(ex, 0f, ez), 1.5f, 0.4f);
                if (type != null) ReachPreview(type);

                // The model itself, where it will stand; a plain box until it has loaded (or when it has none).
                float y = BaseHeight(size, Hover, Yaw);
                if (asset == null || !AssetModels.Draw(asset.Key, new Vector3(Hover.x, y, Hover.y), Yaw))
                {
                    m_Builder.AddBoxAt(bucket, new float3(Hover.x, y, Hover.y), y, math.radians(Yaw), size);
                }
            }

            m_Builder.ToMesh(m_Mesh);
            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Outline(int bucket, float2 position, float yaw, float3 size)
        {
            (float x, float z)[] c = ServicePlacement.Corners(position.x, position.y, yaw, size.x, size.z);
            for (int i = 0; i < 4; i++)
            {
                (float x, float z) a = c[i], b = c[(i + 1) % 4];
                m_Builder.AddRibbon(bucket, new float3(a.x, 0f, a.z), new float3(b.x, 0f, b.z), 0.4f, 0.3f);
            }
        }

        void Ring(int bucket, float2 centre, float radius, float halfWidth) => m_Builder.AddRing(bucket, centre, radius, halfWidth);

        // ------------------------------------------------------------------ hint

        /// <summary>One line for the HUD: what to do now, what it costs, and why the spot is refused.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Place:
                {
                    ServiceType type = Type;
                    if (type == null) return Translations.T("No public services in the loaded packages.");
                    string heading = Yaw.ToString("0.#", CultureInfo.InvariantCulture) + "°";
                    what = Translations.T("{0}: click to place. R turns it, O faces it to the nearest road.", NameUnits.Shown(type.Name)) +
                           $" ({heading})";
                    bool editor = GameSession.IsScenarioEditor;
                    what += "\n" + (editor
                        ? Translations.T("Free in the scenario editor. Runs {0} a month, serves within {1}.",
                            DisplayUnits.Money(Difficulty.Upkeep(type.UpkeepCentsPerMonth) / 100.0), DisplayUnits.Length(type.RangeMetres))
                        : Translations.T("Costs {0} to build and {1} a month to run, serves within {2}.",
                            DisplayUnits.Money(type.BuildCostCents / 100.0), DisplayUnits.Money(Difficulty.Upkeep(type.UpkeepCentsPerMonth) / 100.0), DisplayUnits.Length(type.RangeMetres)));
                    if (!editor && !GameSetup.Current.Has(Cheats.GodModeGovernment) &&
                        Core.Politics.ContestedProjects.Listed(Core.Politics.ContestedProjects.OfService(type.Id)))
                    {
                        what += "\n" + Translations.T("A contested project: it goes to politics for consent before it is built.");   // issue #315
                    }

                    if (!editor && Asks(type, AssetOf(type)))
                    {
                        what += "\n" + (StateAsks.HintLine(this)
                            ?? Translations.T("The state runs this: click the spot, then ask the state for it. Nothing is built until the state grants it."));   // issue #608
                    }

                    if (HasHover && ReachedText(type) is string reached) what += "\n" + reached;   // issue #677
                    break;
                }

                case Mode.Remove:
                    what = Translations.T("Click a public service building to pull it down.");
                    break;
                default:
                    return null;
            }

            string extra = HasHover && Reason != null ? Translations.T(Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
