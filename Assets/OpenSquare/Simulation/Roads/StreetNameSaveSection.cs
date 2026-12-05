using System.Collections.Generic;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSquare.Simulation.Roads
{
    /// <summary>
    /// A road segment's street name (issue #566): its street's (issue #627,
    /// <see cref="RoadStreet"/>), the same on every segment of the street:
    /// from OpenStreetMap's <c>name</c> on import, generated for a street the
    /// player builds, or a rename (<c>RenameStreetCommand</c>). Absent means
    /// none yet. Kept by both pieces of a split (<see cref="RoadNetworkEditor"/>),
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

        /// <summary>Gives each piece of a road the name and street the road had (a split, a roundabout's cut).</summary>
        public static void Carry(EntityManager em, string name, uint street, params Entity[] pieces)
        {
            foreach (Entity piece in pieces)
            {
                if (!string.IsNullOrEmpty(name)) Set(em, piece, name);
                if (street != 0) StreetEditor.SetStreet(em, piece, street);
            }
        }
    }

    /// <summary>
    /// Street names (issue #566, <see cref="RoadName"/>) and streets (issue
    /// #627, <see cref="RoadStreet"/>): each named segment's persistent id and
    /// name (<see cref="StreetNames.Write"/>), then, from version 2, each
    /// street's id and name and each segment's street
    /// (<see cref="StreetNetwork.Write"/>). After the roads, whose ids it
    /// refers to. A save from before it has no names; one of version 1 has
    /// names but no streets: <see cref="StreetSystem"/> groups its segments
    /// into streets (touching segments of one name together) and names the
    /// rest. A name whose road is gone is dropped.
    /// </summary>
    [SaveSection]
    public sealed class StreetNameSaveSection : SaveSection
    {
        public override string Id => "core.street-names";
        public override int Version => StreetNetwork.Version;
        public override int Order => 103;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var names = new List<KeyValuePair<long, string>>();
            var streets = new Dictionary<uint, string>();
            var members = new List<KeyValuePair<long, uint>>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<PersistentId>()))
            using (NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity segment in segments)
                {
                    long id = (long)em.GetComponentData<PersistentId>(segment).Value;
                    string name = StreetNameEditor.Get(em, segment);
                    if (name.Length > 0) names.Add(new KeyValuePair<long, string>(id, name));
                    uint street = StreetEditor.StreetOf(em, segment);
                    if (street == 0) continue;
                    members.Add(new KeyValuePair<long, uint>(id, street));
                    if (!streets.ContainsKey(street) || streets[street].Length == 0) streets[street] = name;
                }
            }

            StreetNames.Write(w.Out, names);
            StreetNetwork.Write(w.Out, streets, members);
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

            if (r.Version < 2) return;   // streets are formed after the load (StreetSystem)
            StreetNetwork.Read(r.In, out Dictionary<uint, string> streets, out List<KeyValuePair<long, uint>> members);
            foreach (KeyValuePair<long, uint> m in members)
            {
                if (!byId.TryGetValue(m.Key, out Entity segment)) continue;
                StreetEditor.SetStreet(em, segment, m.Value);
                if (streets.TryGetValue(m.Value, out string name) && name.Length > 0) StreetNameEditor.Set(em, segment, name);
            }
        }
    }
}
