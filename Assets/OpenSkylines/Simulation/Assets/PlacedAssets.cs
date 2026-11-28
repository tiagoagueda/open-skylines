using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Assets
{
    /// <summary>
    /// A package asset the player placed by hand: a tree, a bench, a lamp, a
    /// bus shelter. It stands on the ground wherever the ground is (the
    /// terrain can change under it), its front (+Z of the model) turned
    /// <see cref="Yaw"/> degrees clockwise from north (+Z). Part of the save.
    /// </summary>
    public struct PlacedAsset : IComponentData
    {
        /// <summary>Never reused, so commands and the console can name it.</summary>
        public int Id;

        /// <summary><see cref="AssetCatalog.KeyOf"/> of the asset's full id.</summary>
        public uint AssetKey;

        /// <summary>Map position (x, z), centimetre precision.</summary>
        public float2 Position;

        /// <summary>Degrees clockwise from north, a tenth of a degree precision, 0 to 360.</summary>
        public float Yaw;
    }

    /// <summary>Singleton: <see cref="Version"/> changes whenever a placed asset is added or removed.</summary>
    public struct PlacedAssetRegistry : IComponentData
    {
        public uint Version;
        public int NextId;
    }

    /// <summary>Adds and removes placed assets. Only commands call these.</summary>
    public static class PlacedAssets
    {
        /// <summary>Positions are kept to the centimetre and headings to a tenth of a degree, so every machine stores the same numbers.</summary>
        public static float2 Snap(float2 p) => math.round(p * 100f) / 100f;

        public static float SnapYaw(float yaw)
        {
            float y = math.round(yaw * 10f) / 10f % 360f;
            return y < 0f ? y + 360f : y;
        }

        public static uint Version(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAssetRegistry));
            return q.TryGetSingleton(out PlacedAssetRegistry r) ? r.Version : 0u;
        }

        static Entity Registry(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAssetRegistry));
            if (q.TryGetSingletonEntity<PlacedAssetRegistry>(out Entity e)) return e;
            e = em.CreateEntity(typeof(PlacedAssetRegistry));
            em.SetName(e, "PlacedAssetRegistry");
            em.SetComponentData(e, new PlacedAssetRegistry { NextId = 1 });
            return e;
        }

        static void Bump(EntityManager em, int newIds = 0)
        {
            Entity e = Registry(em);
            PlacedAssetRegistry r = em.GetComponentData<PlacedAssetRegistry>(e);
            r.Version++;
            if (r.NextId <= 0) r.NextId = 1;
            r.NextId += newIds;
            em.SetComponentData(e, r);
        }

        /// <summary>Places one asset; returns its id.</summary>
        public static int Place(EntityManager em, uint assetKey, float2 position, float yaw)
        {
            Entity reg = Registry(em);
            int id = math.max(1, em.GetComponentData<PlacedAssetRegistry>(reg).NextId);
            Entity e = em.CreateEntity(typeof(PlacedAsset));
            em.SetComponentData(e, new PlacedAsset { Id = id, AssetKey = assetKey, Position = Snap(position), Yaw = SnapYaw(yaw) });
            PlacedAssetRegistry r = em.GetComponentData<PlacedAssetRegistry>(reg);
            r.NextId = id + 1;
            r.Version++;
            em.SetComponentData(reg, r);
            return id;
        }

        /// <summary>Removes placed assets whose position is within <paramref name="radius"/> of a point (all of them with a null key filter); returns how many.</summary>
        public static int RemoveNear(EntityManager em, float2 centre, float radius)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAsset));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<PlacedAsset> all = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp);
            int removed = 0;
            var ids = new HashSet<int>();
            for (int i = 0; i < all.Length; i++)
            {
                if (math.distancesq(all[i].Position, centre) <= radius * radius)
                {
                    ids.Add(all[i].Id);
                    em.DestroyEntity(entities[i]);
                    removed++;
                }
            }

            // A structure's decks go with it (issue #591), as a demolished road or railway.
            Simulation.Roads.RoadNetworkEditor.RemoveLandmarkDecks(em, ids);
            if (removed > 0) Bump(em);
            return removed;
        }

        /// <summary>
        /// Moves one placed asset (issue #591) to a new position and heading,
        /// snapped as when placed; false when there is none with that id. Its
        /// decks are the caller's to rebuild.
        /// </summary>
        public static bool Move(EntityManager em, int id, float2 position, float yaw, out PlacedAsset moved)
        {
            moved = default;
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAsset));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                PlacedAsset a = em.GetComponentData<PlacedAsset>(entities[i]);
                if (a.Id != id) continue;
                a.Position = Snap(position);
                a.Yaw = SnapYaw(yaw);
                em.SetComponentData(entities[i], a);
                moved = a;
                Bump(em);
                return true;
            }

            return false;
        }

        /// <summary>Removes every placed asset; returns how many.</summary>
        public static int RemoveAll(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAsset));
            int n = q.CalculateEntityCount();
            using (NativeArray<PlacedAsset> all = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp))
            {
                var ids = new HashSet<int>();
                for (int i = 0; i < all.Length; i++) ids.Add(all[i].Id);
                Simulation.Roads.RoadNetworkEditor.RemoveLandmarkDecks(em, ids); // issue #591
            }

            em.DestroyEntity(q);
            if (n > 0) Bump(em);
            return n;
        }

        /// <summary>Every placed asset, by id.</summary>
        public static List<PlacedAsset> All(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAsset));
            using NativeArray<PlacedAsset> all = q.ToComponentDataArray<PlacedAsset>(Allocator.Temp);
            var list = new List<PlacedAsset>(all.ToArray());
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }
    }

    /// <summary>
    /// Saves the placed assets: each one's asset (full id and key), position
    /// and heading, by id. An asset whose package is missing when the save
    /// is opened stays in the city, invisible, and comes back with its package.
    /// </summary>
    [SaveSection]
    public sealed class PlacedAssetSaveSection : SaveSection
    {
        public override string Id => "assets.placed";
        public override int Version => 1;
        public override int Order => 120;
        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<PlacedAsset>() };

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            using EntityQuery reg = w.EntityManager.CreateEntityQuery(typeof(PlacedAssetRegistry));
            o.Write(reg.TryGetSingleton(out PlacedAssetRegistry r) ? r.NextId : 1);
            List<Entity> owned = w.Owned(ComponentType.ReadOnly<PlacedAsset>());
            o.Write(owned.Count);
            foreach (Entity e in owned)
            {
                PlacedAsset a = w.EntityManager.GetComponentData<PlacedAsset>(e);
                w.WriteOwned(e);
                o.Write(a.Id);
                o.Write(a.AssetKey);
                o.Write(AssetCatalog.Current.Find(a.AssetKey)?.FullId ?? string.Empty);
                o.Write(a.Position.x);
                o.Write(a.Position.y);
                o.Write(a.Yaw);
            }
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            EntityManager em = r.EntityManager;
            int nextId = i.ReadInt32();
            int count = i.ReadInt32();
            var missing = new SortedSet<string>(System.StringComparer.Ordinal);
            for (int k = 0; k < count; k++)
            {
                Entity e = r.ReadEntity();
                var a = new PlacedAsset { Id = i.ReadInt32(), AssetKey = i.ReadUInt32() };
                string fullId = i.ReadString();
                a.Position = new float2(i.ReadSingle(), i.ReadSingle());
                a.Yaw = i.ReadSingle();
                if (AssetCatalog.Current.Find(a.AssetKey) == null) missing.Add(fullId.Length > 0 ? fullId : a.AssetKey.ToString("x8"));
                if (e == Entity.Null) e = em.CreateEntity();
                em.AddComponentData(e, a);
            }

            using EntityQuery q = em.CreateEntityQuery(typeof(PlacedAssetRegistry));
            Entity regEntity = q.TryGetSingletonEntity<PlacedAssetRegistry>(out Entity found) ? found : em.CreateEntity(typeof(PlacedAssetRegistry));
            PlacedAssetRegistry reg = em.GetComponentData<PlacedAssetRegistry>(regEntity);
            reg.NextId = nextId;
            reg.Version++;
            em.SetComponentData(regEntity, reg);
            foreach (string id in missing)
            {
                r.Warnings.Add($"placed asset '{id}' is not in the loaded packages; it stays hidden until its package is back");
            }
        }
    }
}
