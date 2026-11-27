using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// A placed utility gallery (<see cref="UtilityGalleries"/>): a straight
    /// walk-through box from <see cref="A"/> to <see cref="B"/>, its roof
    /// <see cref="UtilityGalleries.Cover"/> below the ground all along. Saved
    /// in <c>utilities.galleries</c>.
    /// </summary>
    public struct UtilityGallery : IComponentData
    {
        /// <summary>Gallery type id (<see cref="UtilityGalleries.Types"/>).</summary>
        public FixedString32Bytes Type;

        /// <summary>Its ends on the ground (map metres).</summary>
        public float3 A;
        public float3 B;

        /// <summary>Metres along the ground plane.</summary>
        public float Length;

        /// <summary>What it cost to build, cents; its upkeep follows from it.</summary>
        public long BuildCents;
    }

    /// <summary>On a drawn utility line laid in a gallery rather than in a trench of its own.</summary>
    public struct InGallery : IComponentData
    {
        public Entity Gallery;
    }

    /// <summary>
    /// Placing and removing utility galleries, and routing drawn lines through
    /// them. Called by the commands (and by <see cref="Utilities.UtilityEditor.BuildLine"/>
    /// for the routing), never by tools directly; the queries are shared with
    /// the utility tool so its preview matches the build.
    /// </summary>
    public static class UtilityGalleryEditor
    {
        /// <summary>A gallery end this close to a road junction starts at the junction, metres.</summary>
        public const float SnapRadius = 12f;

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        static float Surface(float x, float z) => MapSession.GroundHeight(x, z);

        static Vector3 V(float3 p) => new Vector3(p.x, p.y, p.z);

        /// <summary>Where a gallery end drawn at p goes: a road junction or another gallery's end within reach, else p.</summary>
        public static float3 SnapEnd(EntityManager em, float3 p)
        {
            float best = SnapRadius * SnapRadius;
            float3 at = p;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>()))
            using (NativeArray<UtilityGallery> all = q.ToComponentDataArray<UtilityGallery>(Allocator.Temp))
            {
                foreach (UtilityGallery g in all)
                {
                    foreach (float3 end in new[] { g.A, g.B })
                    {
                        float d = math.distancesq(end.xz, p.xz);
                        if (d < best)
                        {
                            best = d;
                            at = end;
                        }
                    }
                }
            }

            if (math.any(at != p))
            {
                return at;
            }

            Entity node = RoadNetworkEditor.FindNode(em, p, SnapRadius);
            return node != Entity.Null ? em.GetComponentData<RoadNode>(node).Position : p;
        }

        /// <summary>The envelope of a gallery from a to b (also one being placed, with index -1).</summary>
        public static List<UndergroundVolume> Volumes(int index, GalleryType type, float3 a, float3 b, List<UndergroundVolume> into = null) =>
            UtilityGalleries.Volumes(new UndergroundOwner(UndergroundKind.Gallery, index), type, V(a), V(b),
                MapSession.HasMap ? Surface : (System.Func<float, float, float>)null, into);

        /// <summary>Every gallery's envelope, by entity index, for the underground index.</summary>
        public static void AddVolumes(EntityManager em, List<UndergroundVolume> into)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            entities.Sort(new ByIndex());
            foreach (Entity e in entities)
            {
                UtilityGallery g = em.GetComponentData<UtilityGallery>(e);
                Volumes(e.Index, UtilityGalleries.Type(g.Type.ToString()), g.A, g.B, into);
            }
        }

        struct ByIndex : IComparer<Entity>
        {
            public int Compare(Entity a, Entity b) => a.Index.CompareTo(b.Index);
        }

        /// <summary>
        /// Why a gallery cannot go from a to b, or null; with what it would cost
        /// (the box, by the ground it is dug in, plus moving the buried lines in
        /// its way).
        /// </summary>
        public static string Check(EntityManager em, GalleryType type, float3 a, float3 b, bool editor, out long costCents)
        {
            costCents = 0;
            if (type == null)
            {
                return Translations.Mark("Unknown gallery type.");
            }

            if (!editor && !Utilities.UtilityEditor.Unlocked(em, UtilityKind.Power) && !Utilities.UtilityEditor.Unlocked(em, UtilityKind.Water))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            float length = math.distance(a.xz, b.xz);
            if (length < UtilityGalleries.MinLength)
            {
                return Translations.Mark("Too short.");
            }

            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                for (int s = 0; s <= 4; s++)
                {
                    float2 xz = math.lerp(a.xz, b.xz, s / 4f);
                    if (!map.Definition.Contains(xz))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (map.IsWater(xz))
                    {
                        return Translations.Mark("Cannot run under the water.");
                    }
                }
            }

            List<UndergroundVolume> mine = Volumes(-1, type, a, b);
            List<UndergroundVolume> existing = UndergroundIndex.Collect(em);
            float relocate = 0f;
            foreach (Clash c in ClashCheck.Find(mine, existing))
            {
                if (c.Owner.Kind == UndergroundKind.Gallery && SharesEnd(em, c.Owner.Index, a, b))
                {
                    // Galleries joined end to end are one run.
                    continue;
                }

                if (c.Owner.Kind != UndergroundKind.UtilityLine)
                {
                    return Blocked(c.Owner.Kind);
                }

                relocate += c.Length + 2f * ClashCheck.RelocateTransition;
            }

            float3 mid = (a + b) * 0.5f;
            float depth = UtilityGalleries.Cover + type.OuterHeight * 0.5f;
            DigClass ground = GroundModel.Current.DigClassAt(mid.x, mid.z, depth);
            costCents = UtilityGalleries.CostCents(type, length, ground) + (long)math.round(relocate) * ClashCheck.RelocatePerMetreCents;
            return null;
        }

        /// <summary>Whether the gallery with entity index <paramref name="index"/> has an end at a or b.</summary>
        static bool SharesEnd(EntityManager em, int index, float3 a, float3 b)
        {
            const float near = 0.5f * 0.5f;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityGallery> all = q.ToComponentDataArray<UtilityGallery>(Allocator.Temp);
            for (int i = 0; i < all.Length; i++)
            {
                if (entities[i].Index != index)
                {
                    continue;
                }

                UtilityGallery g = all[i];
                return math.distancesq(g.A.xz, a.xz) < near || math.distancesq(g.A.xz, b.xz) < near
                    || math.distancesq(g.B.xz, a.xz) < near || math.distancesq(g.B.xz, b.xz) < near;
            }

            return false;
        }

        static string Blocked(UndergroundKind kind) => kind switch
        {
            UndergroundKind.Foundation => Translations.Mark("Runs into the basement of a building."),
            UndergroundKind.CarPark => Translations.Mark("Runs into an underground car park."),
            UndergroundKind.Tunnel => Translations.Mark("Runs into a tunnel."),
            UndergroundKind.Station => Translations.Mark("Runs into a station."),
            UndergroundKind.Gallery => Translations.Mark("Runs into a utility gallery."),
            _ => Translations.Mark("Runs into something below ground."),
        };

        /// <summary>Builds a gallery from a to b (ends snapped as <see cref="SnapEnd"/>); returns it, or Entity.Null with the reason.</summary>
        public static Entity Build(EntityManager em, GalleryType type, float3 a, float3 b, bool editor, out string reason, out long costCents)
        {
            a = SnapEnd(em, a);
            b = SnapEnd(em, b);
            reason = Check(em, type, a, b, editor, out costCents);
            if (reason != null)
            {
                return Entity.Null;
            }

            a.y = GroundAt(a);
            b.y = GroundAt(b);
            Entity e = em.CreateEntity(typeof(UtilityGallery));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new UtilityGallery
            {
                Type = new FixedString32Bytes(type.Id),
                A = a,
                B = b,
                Length = math.distance(a.xz, b.xz),
                BuildCents = costCents,
            });
            Version++;
            return e;
        }

        /// <summary>The gallery whose axis passes within radius of p, or Entity.Null.</summary>
        public static Entity Find(EntityManager em, float3 p, float radius)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityGallery> all = q.ToComponentDataArray<UtilityGallery>(Allocator.Temp);
            Entity best = Entity.Null;
            float bestDistance = radius;
            for (int i = 0; i < all.Length; i++)
            {
                float d = Utilities.UtilityEditor.DistanceToSegmentXZ(p, all[i].A, all[i].B, out _);
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = entities[i];
                }
            }

            return best;
        }

        /// <summary>Removes the gallery nearest p; refused while lines run in it. Returns why not, or null.</summary>
        public static string Remove(EntityManager em, float3 p, float radius, out bool removed)
        {
            removed = false;
            Entity gallery = Find(em, p, radius);
            if (gallery == Entity.Null)
            {
                return Translations.Mark("No utility gallery here.");
            }

            if (LinesIn(em, gallery, null) > 0)
            {
                return Translations.Mark("Take the lines out of the gallery first.");
            }

            em.DestroyEntity(gallery);
            removed = true;
            Version++;
            return null;
        }

        /// <summary>How many drawn lines run in the gallery; <paramref name="space"/> gets the room they take.</summary>
        public static int LinesIn(EntityManager em, Entity gallery, int[] space)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<InGallery>(), ComponentType.ReadOnly<UtilityLine>());
            using NativeArray<InGallery> links = q.ToComponentDataArray<InGallery>(Allocator.Temp);
            using NativeArray<UtilityLine> lines = q.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            int count = 0, used = 0;
            for (int i = 0; i < links.Length; i++)
            {
                if (links[i].Gallery != gallery)
                {
                    continue;
                }

                count++;
                LineType type = UtilityCatalog.Line(lines[i].Type.ToString());
                if (type != null)
                {
                    used += UtilityGalleries.Space(type.Kind, type.Rating);
                }
            }

            if (space != null && space.Length > 0)
            {
                space[0] = used;
            }

            return count;
        }

        /// <summary>Room taken in the gallery by the lines in it.</summary>
        public static int Used(EntityManager em, Entity gallery)
        {
            var used = new int[1];
            LinesIn(em, gallery, used);
            return used[0];
        }

        /// <summary>
        /// The gallery a buried line from a to b would run in: the first (by
        /// entity index) whose axis holds both ends and that takes that kind of
        /// line. <paramref name="reason"/> says why not when such a gallery
        /// exists but is full. Entity.Null (and no reason) when the line is
        /// overhead or runs along no gallery that takes it: it is buried as usual.
        /// </summary>
        public static Entity Host(EntityManager em, LineType type, float3 a, float3 b, out string reason)
        {
            reason = null;
            if (type == null || type.Overhead)
            {
                return Entity.Null;
            }

            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            entities.Sort(new ByIndex());
            var p = new Vector2(a.x, a.z);
            var r = new Vector2(b.x, b.z);
            foreach (Entity e in entities)
            {
                UtilityGallery g = em.GetComponentData<UtilityGallery>(e);
                GalleryType gt = UtilityGalleries.Type(g.Type.ToString());
                if (gt == null || !UtilityGalleries.Holds(new Vector2(g.A.x, g.A.z), new Vector2(g.B.x, g.B.z), p, r)
                    || UtilityGalleries.Refusal(gt, type.Kind, type.Rating) != null)
                {
                    continue;
                }

                if (UtilityGalleries.Fits(gt, Used(em, e), UtilityGalleries.Space(type.Kind, type.Rating)))
                {
                    reason = null;
                    return e;
                }

                reason = Translations.Mark("The utility gallery is full.");
            }

            return Entity.Null;
        }

        /// <summary>Changes on every gallery built or removed, for the upkeep and the views.</summary>
        public static uint Version { get; private set; }

        /// <summary>Called after a load, so the upkeep and views pick the galleries up.</summary>
        public static void Touch() => Version++;

        /// <summary>Yearly upkeep of every gallery, cents.</summary>
        public static long UpkeepCentsPerYear(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityGallery>());
            using NativeArray<UtilityGallery> all = q.ToComponentDataArray<UtilityGallery>(Allocator.Temp);
            long total = 0;
            foreach (UtilityGallery g in all)
            {
                total += UtilityGalleries.UpkeepCentsPerYear(g.BuildCents);
            }

            return total;
        }
    }
}
