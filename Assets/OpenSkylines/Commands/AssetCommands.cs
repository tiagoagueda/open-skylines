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
    public sealed class PlaceAssetsCommand : ISimCommand
    {
        /// <summary>Most copies one command places (a long avenue of trees).</summary>
        public const int MaxCopies = 2000;

        public readonly string AssetId;
        public readonly float2[] Positions;
        public readonly float[] Yaws;

        /// <summary>Copies placed; -1 when the asset is unknown, -2 when it cannot be placed by hand, -3 when it is unique and already on the map.</summary>
        public int Placed { get; private set; }

        /// <summary>Id of the first copy placed, 0 when none.</summary>
        public int FirstId { get; private set; }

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
                int id = PlacedAssets.Place(entityManager, asset.Key, p, Yaws[i]);
                if (Placed == 0) FirstId = id;
                Placed++;
                if (unique) break; // a real landmark exists once
            }
        }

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

    /// <summary>Removes the hand-placed assets standing within a radius of a map point.</summary>
    public sealed class RemovePlacedAssetsCommand : ISimCommand
    {
        public const float MaxRadius = 200f;

        public readonly float2 Centre;
        public readonly float Radius;

        public int Removed { get; private set; }

        public RemovePlacedAssetsCommand(float2 centre, float radius)
        {
            Centre = PlacedAssets.Snap(centre);
            Radius = math.clamp(radius, 0.1f, MaxRadius);
        }

        public void Apply(EntityManager entityManager, ulong tick) =>
            Removed = PlacedAssets.RemoveNear(entityManager, Centre, Radius);
    }

    /// <summary>Removes every hand-placed asset in the city.</summary>
    public sealed class ClearPlacedAssetsCommand : ISimCommand
    {
        public int Removed { get; private set; }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = PlacedAssets.RemoveAll(entityManager);
    }
}
