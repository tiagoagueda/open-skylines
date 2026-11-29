using System;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Places one or more copies of a package asset by hand: a tree, a row of
    /// street lamps, a bench. Each copy has its own map position (x, z) and
    /// heading in degrees clockwise from north; positions are kept to the
    /// centimetre and headings to a tenth of a degree. Points off the map are
    /// skipped. Any asset that is not a vehicle or a growable building can be
    /// placed this way (props and trees, and landmarks, services, transport
    /// and utilities until they get their own tools).
    /// </summary>
    public sealed class PlaceAssetsCommand : ISimCommand, IPlacedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Given("AssetId", AssetId), CommandLimits.Given("Positions", Positions), CommandLimits.Given("Yaws", Yaws), CommandLimits.Count("Positions", Positions, MaxCopies), Positions != null && Yaws != null && Yaws.Length != Positions.Length ? "Positions and Yaws differ in length" : null);

        /// <summary>Most copies one command places (a long avenue of trees).</summary>
        public const int MaxCopies = 2000;

        public readonly string AssetId;
        public readonly float2[] Positions;
        public readonly float[] Yaws;

        /// <summary>Copies placed; -1 when the asset is unknown, -2 when it cannot be placed by hand, -3 when it is unique and already on the map, -4 when the calendar does not offer it today (not yet available, or discontinued).</summary>
        public int Placed { get; private set; }

        /// <summary>Id of the first copy placed, 0 when none.</summary>
        public int FirstId { get; private set; }

        /// <summary>Why a copy was left out under a bridge or viaduct (issue #35), or a port facility off the shore or over shallow water (issue #213); null when none was. Marked for translation.</summary>
        public string Reason { get; private set; }

        public PlaceAssetsCommand(string assetId, float2[] positions, float[] yaws)
        {
            AssetId = assetId;
            int n = Math.Min(MaxCopies, Math.Min(positions?.Length ?? 0, yaws?.Length ?? 0));
            Positions = new float2[n];
            Yaws = new float[n];
            for (int i = 0; i < n; i++)
            {
                Positions[i] = PlacedAssets.Snap(positions[i]);
                Yaws[i] = PlacedAssets.SnapYaw(yaws[i]);
            }
        }

        public PlaceAssetsCommand(string assetId, float2 position, float yaw)
            : this(assetId, new[] { position }, new[] { yaw })
        {
        }

        /// <summary>Every copy's position: a territorial office places them only inside its district (issue #327).</summary>
        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em) => Positions;

        /// <summary>Whether an asset may be placed by hand.</summary>
        /// <summary>
        /// Queues every asset whose [location] lies on the open map, where it
        /// stands in reality (a landmark on a map made from its real place,
        /// docs/ASSETS.md "Real-world location"). For a new game only: a saved
        /// game keeps what the player left standing. Returns how many.
        /// </summary>
        public static int EnqueueRealWorld()
        {
            if (!MapSession.HasMap || AssetCatalog.Current == null) return 0;
            MapDefinition d = MapSession.Current.Definition;
            if (!d.IsGeographic) return 0;
            int count = 0;
            foreach ((CatalogAsset asset, double x, double z, double heading) in AssetCatalog.Current.LocatedOn(d.CentreLatitude, d.CentreLongitude, d.Width, d.Length))
            {
                CommandQueue.Enqueue(new PlaceAssetsCommand(asset.FullId, new float2((float)x, (float)z), (float)heading));
                count++;
            }

            return count;
        }

        public static bool CanPlace(AssetDefinition d) =>
            d.Type != BuildingType.Vehicle && !AssetDefinition.IsGrowable(d.Type);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            CatalogAsset asset = AssetCatalog.Current.Find(AssetId);
            if (asset == null) { Placed = -1; return; }
            if (!CanPlace(asset.Definition)) { Placed = -2; return; }
            bool unique = asset.Definition.Unique;
            if (unique && IsOnMap(entityManager, asset.Key)) { Placed = -3; return; }
            if (!OfferedNow(entityManager, asset)) { Placed = -4; return; }

            float2 min = new float2(float.MinValue), max = new float2(float.MaxValue);
            if (MapSession.HasMap)
            {
                min = MapSession.Current.Definition.Min;
                max = MapSession.Current.Definition.Max;
            }

            for (int i = 0; i < Positions.Length; i++)
            {
                float2 p = Positions[i];
                if (p.x < min.x || p.y < min.y || p.x > max.x || p.y > max.y) continue;
                // Under a bridge or viaduct a copy fits below the deck, clear of the piers (issue #35).
                // Real landmarks stand where they stand in reality.
                if (!unique && UnderStructure(entityManager, asset.Definition, p, Yaws[i]) is string refused)
                {
                    Reason = refused;
                    continue;
                }

                // A port facility stands on the shore over water deep enough, a crane on a quay (issue #213).
                if (!unique && Simulation.Transport.PortSession.Refusal(entityManager, asset, p, Yaws[i]) is string notHere)
                {
                    Reason = notHere;
                    continue;
                }

                int id = PlacedAssets.Place(entityManager, asset.Key, p, Yaws[i]);
                if (asset.Definition.Decks.Count > 0)
                {
                    // A structure carrying its own decks puts them into their networks at their level (issue #591).
                    float ground = MapSession.HasMap ? MapSession.GroundHeight(p.x, p.y) : 0f;
                    float sea = MapSession.HasMap ? MapSession.Current.Definition.SeaLevel : 0f;
                    Simulation.Roads.RoadNetworkEditor.BuildLandmarkDecks(entityManager, id, asset.Definition, p, Yaws[i],
                        StructureSpec.BaseHeight(asset.Definition, ground, sea));
                }

                if (Placed == 0) FirstId = id;
                Placed++;
                if (unique) break; // a real landmark exists once
            }
        }

        /// <summary>Why a copy may not stand at a point under a bridge, or null when it fits (or has no size).</summary>
        static string UnderStructure(EntityManager entityManager, AssetDefinition d, float2 p, float yawDegrees)
        {
            if (d.WidthMetres <= 0 || d.DepthMetres <= 0 || d.HeightMetres <= 0) return null;
            float yaw = math.radians(yawDegrees);
            var footprint = new Core.Zoning.Rect2(p, new float2(math.sin(yaw), math.cos(yaw)), new float2((float)d.WidthMetres, (float)d.DepthMetres) * 0.5f);
            float ground = MapSession.GroundHeight(p.x, p.y);
            return Simulation.Roads.OverheadStructures.BuildingRefusal(entityManager, footprint, ground, (float)d.HeightMetres);
        }

        /// <summary>
        /// Whether the game calendar offers the asset today (<see cref="AssetAvailability"/>).
        /// True when there is no clock yet.
        /// </summary>
        public static bool OfferedNow(EntityManager entityManager, CatalogAsset asset) =>
            !AssetCalendar.TryNow(entityManager, out long now) || AssetAvailability.IsAvailable(asset, now);

        /// <summary>Whether a copy of the asset already stands on the map.</summary>
        public static bool IsOnMap(EntityManager entityManager, uint assetKey)
        {
            foreach (PlacedAsset placed in PlacedAssets.All(entityManager))
            {
                if (placed.AssetKey == assetKey) return true;
            }

            return false;
        }
    }

    /// <summary>
    /// The game calendar for the pickers and tools that offer assets
    /// (<see cref="AssetAvailability"/>): what is offered today. Before a game
    /// has a clock everything is offered.
    /// </summary>
    public static class AssetCalendar
    {
        public static bool TryNow(EntityManager entityManager, out long calendarMs)
        {
            using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<Core.SimClock>());
            bool has = q.TryGetSingleton(out Core.SimClock clock);
            calendarMs = has ? clock.CalendarMs : 0;
            return has;
        }

        /// <summary>The calendar millisecond of the running game, or null when there is none.</summary>
        public static long? Now()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return null;
            return TryNow(world.EntityManager, out long now) ? now : (long?)null;
        }

        /// <summary>Whether the running game's calendar offers the asset today.</summary>
        public static bool Offered(CatalogAsset asset)
        {
            long? now = Now();
            return !now.HasValue || AssetAvailability.IsAvailable(asset, now.Value);
        }

        /// <summary>The assets the running game's calendar offers today, in their order.</summary>
        public static System.Collections.Generic.List<CatalogAsset> Offered(System.Collections.Generic.IEnumerable<CatalogAsset> assets)
        {
            long? now = Now();
            return now.HasValue ? AssetAvailability.Filter(assets, now.Value) : new System.Collections.Generic.List<CatalogAsset>(assets);
        }
    }

    /// <summary>Removes the hand-placed assets standing within a radius of a map point.</summary>
    public sealed class RemovePlacedAssetsCommand : ISimCommand, IPlacedCommand, IValidatedCommand, IMultiGovernedCommand
    {
        // A structure's decks go with it (#591), and with them any line buried there: another level's is not the town's to destroy (#818).
        [Net.RulesOnly] public readonly bool Editor = Core.GameSession.IsScenarioEditor;

        /// <summary>Done as the state: needs <c>state.grid</c> when a line of the state's would go with a deck.</summary>
        public bool AsState { get; set; }

        /// <summary>Why nothing was removed (translatable), or null.</summary>
        public string Reason { get; private set; }

        /// <summary>The ids of the assets this would remove.</summary>
        public static System.Collections.Generic.HashSet<int> IdsNear(EntityManager em, float2 centre, float radius)
        {
            var ids = new System.Collections.Generic.HashSet<int>();
            foreach (PlacedAsset a in PlacedAssets.All(em))
            {
                if (math.distancesq(a.Position, centre) <= radius * radius) ids.Add(a.Id);
            }

            return ids;
        }

        public System.Collections.Generic.IEnumerable<string> PermissionsIn(EntityManager em)
        {
            yield return Core.Politics.Permissions.PropsPlace;
            if (AsState && !Editor && Simulation.Utilities.UtilityEditor.DeckRemovalRefusal(em, IdsNear(em, Centre, Radius)) != null)
            {
                yield return Core.Politics.Permissions.StateGrid;
            }
        }

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 0.1f, MaxRadius);

        public const float MaxRadius = 200f;

        public readonly float2 Centre;
        public readonly float Radius;

        public int Removed { get; private set; }

        public RemovePlacedAssetsCommand(float2 centre, float radius)
        {
            Centre = PlacedAssets.Snap(centre);
            Radius = math.clamp(radius, 0.1f, MaxRadius);
        }

        /// <summary>
        /// The centre and every asset it would remove (issue #549): a district's
        /// office may remove props only in its district, and a brush's centre
        /// and rim can miss a sliver of another district inside the circle.
        /// </summary>
        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em)
        {
            var places = new System.Collections.Generic.List<float2> { Centre };
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<PlacedAsset>());
            using Unity.Collections.NativeArray<PlacedAsset> all = q.ToComponentDataArray<PlacedAsset>(Unity.Collections.Allocator.Temp);
            for (int i = 0; i < all.Length; i++)
            {
                if (math.distancesq(all[i].Position, Centre) <= Radius * Radius) places.Add(all[i].Position);
            }

            return places;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!Editor && !AsState &&
                (Reason = Simulation.Utilities.UtilityEditor.DeckRemovalRefusal(entityManager, IdsNear(entityManager, Centre, Radius))) != null)
            {
                return;
            }

            Removed = PlacedAssets.RemoveNear(entityManager, Centre, Radius);
        }
    }

    /// <summary>
    /// Moves one hand-placed asset by its id to a new map position and
    /// heading (issue #591): a structure's decks are removed and put in
    /// again where it now stands, joined to what is there. Off the map, or
    /// under a bridge where it does not fit, it stays where it is.
    /// </summary>
    public sealed class MovePlacedAssetCommand : ISimCommand, IPlacedCommand, IValidatedCommand, IMultiGovernedCommand
    {
        [Net.RulesOnly] public readonly bool Editor = Core.GameSession.IsScenarioEditor;

        /// <summary>Done as the state: needs <c>state.grid</c> when a line of the state's under its decks would go (#818).</summary>
        public bool AsState { get; set; }

        public System.Collections.Generic.IEnumerable<string> PermissionsIn(EntityManager em)
        {
            yield return Core.Politics.Permissions.PropsPlace;
            if (AsState && !Editor && Simulation.Utilities.UtilityEditor.DeckRemovalRefusal(em, new[] { Id }) != null)
            {
                yield return Core.Politics.Permissions.StateGrid;
            }
        }

        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("Id", Id, 1, int.MaxValue), CommandLimits.Range("Yaw", Yaw, 0f, 360f));

        public readonly int Id;
        public readonly float2 Position;
        public readonly float Yaw;

        /// <summary>Whether it moved; why not (marked for translation) when it did not.</summary>
        public bool Moved { get; private set; }
        public string Reason { get; private set; }

        public MovePlacedAssetCommand(int id, float2 position, float yaw)
        {
            Id = id;
            Position = PlacedAssets.Snap(position);
            Yaw = PlacedAssets.SnapYaw(yaw);
        }

        /// <summary>Where it stands now and where it goes: an office may move it only within its district.</summary>
        public System.Collections.Generic.IEnumerable<float2> PlacesIn(EntityManager em)
        {
            var places = new System.Collections.Generic.List<float2> { Position };
            foreach (PlacedAsset a in PlacedAssets.All(em))
            {
                if (a.Id == Id) places.Add(a.Position);
            }

            return places;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            PlacedAsset? found = null;
            foreach (PlacedAsset a in PlacedAssets.All(entityManager))
            {
                if (a.Id == Id) found = a;
            }

            if (found == null)
            {
                Reason = Core.Localization.Translations.Mark("There is nothing placed with that number.");
                return;
            }

            if (MapSession.HasMap)
            {
                float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
                if (Position.x < min.x || Position.y < min.y || Position.x > max.x || Position.y > max.y)
                {
                    Reason = Core.Localization.Translations.Mark("That is off the map.");
                    return;
                }
            }

            CatalogAsset asset = AssetCatalog.Current?.Find(found.Value.AssetKey);
            if (asset != null && !asset.Definition.Unique && UnderStructureAt(entityManager, asset.Definition, Position, Yaw) is string refused)
            {
                Reason = refused;
                return;
            }

            // A port facility moves only to where it could be placed (issue #618; the placing rule of #213).
            if (asset != null && !asset.Definition.Unique && Simulation.Transport.PortSession.Refusal(entityManager, asset, Position, Yaw) is string notHere)
            {
                Reason = notHere;
                return;
            }

            // Its decks are taken out and put in again, without what was buried under them (#818).
            if (!Editor && !AsState && Simulation.Utilities.UtilityEditor.DeckRemovalRefusal(entityManager, new[] { Id }) is string states)
            {
                Reason = states;
                return;
            }

            Moved = PlacedAssets.Move(entityManager, Id, Position, Yaw, out PlacedAsset moved);
            if (!Moved || asset == null || asset.Definition.Decks.Count == 0) return;

            // Its decks go as a demolished road and come back where it now stands.
            Simulation.Roads.RoadNetworkEditor.RemoveLandmarkDecks(entityManager, new System.Collections.Generic.HashSet<int> { Id });
            float ground = MapSession.HasMap ? MapSession.GroundHeight(moved.Position.x, moved.Position.y) : 0f;
            float sea = MapSession.HasMap ? MapSession.Current.Definition.SeaLevel : 0f;
            Simulation.Roads.RoadNetworkEditor.BuildLandmarkDecks(entityManager, Id, asset.Definition, moved.Position, moved.Yaw,
                StructureSpec.BaseHeight(asset.Definition, ground, sea));
        }

        static string UnderStructureAt(EntityManager entityManager, AssetDefinition d, float2 p, float yawDegrees)
        {
            if (d.WidthMetres <= 0 || d.DepthMetres <= 0 || d.HeightMetres <= 0) return null;
            float yaw = math.radians(yawDegrees);
            var footprint = new Core.Zoning.Rect2(p, new float2(math.sin(yaw), math.cos(yaw)), new float2((float)d.WidthMetres, (float)d.DepthMetres) * 0.5f);
            return Simulation.Roads.OverheadStructures.BuildingRefusal(entityManager, footprint, MapSession.GroundHeight(p.x, p.y), (float)d.HeightMetres);
        }
    }

    /// <summary>Removes every hand-placed asset in the city.</summary>
    public sealed class ClearPlacedAssetsCommand : ISimCommand, IMultiGovernedCommand
    {
        [Net.RulesOnly] public readonly bool Editor = Core.GameSession.IsScenarioEditor;

        /// <summary>Done as the state: needs <c>state.grid</c> when a line of the state's under a structure's decks would go (#818).</summary>
        public bool AsState { get; set; }

        public int Removed { get; private set; }

        /// <summary>Why nothing was removed (translatable), or null.</summary>
        public string Reason { get; private set; }

        static string DeckRefusal(EntityManager em)
        {
            var ids = new System.Collections.Generic.HashSet<int>();
            foreach (PlacedAsset a in PlacedAssets.All(em)) ids.Add(a.Id);
            return Simulation.Utilities.UtilityEditor.DeckRemovalRefusal(em, ids);
        }

        public System.Collections.Generic.IEnumerable<string> PermissionsIn(EntityManager em)
        {
            yield return Core.Politics.Permissions.PropsPlace;
            if (AsState && !Editor && DeckRefusal(em) != null) yield return Core.Politics.Permissions.StateGrid;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!Editor && !AsState && (Reason = DeckRefusal(entityManager)) != null)
            {
                return;
            }

            Removed = PlacedAssets.RemoveAll(entityManager);
        }
    }
}
