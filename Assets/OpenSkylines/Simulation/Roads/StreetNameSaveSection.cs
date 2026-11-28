using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// A road segment's street name (issue #566): from OpenStreetMap's
    /// <c>name</c> on import, or a rename (<c>RenameStreetCommand</c>). Absent
    /// means none. Kept by both pieces of a split (<see cref="RoadNetworkEditor"/>),
    /// cleaned by <see cref="StreetNames.Clean"/>, saved by <see cref="StreetNameSaveSection"/>.
    /// </summary>
    public struct RoadName : IComponentData
    {
        public FixedString128Bytes Value;
    }

    /// <summary>Reads and writes street names on segments; only commands and the importer change them.</summary>
    public static class StreetNameEditor
    {
        /// <summary>The segment's name, empty for none.</summary>
        public static string Get(EntityManager em, Entity segment) =>
            segment != Entity.Null && em.Exists(segment) && em.HasComponent<RoadName>(segment) ? em.GetComponentData<RoadName>(segment).Value.ToString() : string.Empty;

        /// <summary>Names a segment (cleaned; empty takes the name off). Returns whether anything changed.</summary>
        public static bool Set(EntityManager em, Entity segment, string name)
        {
            if (segment == Entity.Null || !em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) return false;
            string clean = StreetNames.Clean(name);
            bool has = em.HasComponent<RoadName>(segment);
            if (clean.Length == 0)
            {
                if (!has) return false;
                em.RemoveComponent<RoadName>(segment);
                return true;
            }

            var value = new RoadName { Value = new FixedString128Bytes(clean) };
            if (has)
            {
                if (em.GetComponentData<RoadName>(segment).Value.Equals(value.Value)) return false;
                em.SetComponentData(segment, value);
            }
            else
            {
                em.AddComponentData(segment, value);
            }

            return true;
        }

        /// <summary>Gives each piece of a road the name the road had (a split, a roundabout's cut).</summary>
        public static void Carry(EntityManager em, string name, params Entity[] pieces)
        {
            if (string.IsNullOrEmpty(name)) return;
            foreach (Entity piece in pieces) Set(em, piece, name);
        }
    }

    /// <summary>
    /// Street names (issue #566, <see cref="RoadName"/>): each named segment's
    /// persistent id and name (<see cref="StreetNames.Write"/>). After the
    /// roads, whose ids it refers to. A save from before it has no names; a
    /// name whose road is gone is dropped.
    /// </summary>
    [SaveSection]
    public sealed class StreetNameSaveSection : SaveSection
    {
        public override string Id => "core.street-names";
        public override int Version => StreetNames.Version;
        public override int Order => 103;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var names = new List<KeyValuePair<long, string>>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadName>(), ComponentType.ReadOnly<PersistentId>()))
            using (NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity segment in segments)
                {
                    names.Add(new KeyValuePair<long, string>((long)em.GetComponentData<PersistentId>(segment).Value, StreetNameEditor.Get(em, segment)));
                }
            }

            StreetNames.Write(w.Out, names);
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            List<KeyValuePair<long, string>> names = StreetNames.Read(r.In);
            var byId = new Dictionary<long, Entity>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<PersistentId>()))
            using (NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity segment in segments) byId[(long)em.GetComponentData<PersistentId>(segment).Value] = segment;
            }

            foreach (KeyValuePair<long, string> n in names)
            {
                if (byId.TryGetValue(n.Key, out Entity segment)) StreetNameEditor.Set(em, segment, n.Value);
            }
        }
    }
}
