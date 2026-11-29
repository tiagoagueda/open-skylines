using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The name the player gave a line (issue #721), on the line's own entity
    /// (a <see cref="BusLine"/>, <see cref="MonorailLine"/>, <see cref="FerryLine"/>,
    /// <see cref="CableCarLine"/> or <see cref="Funicular"/>). Absent means
    /// none: the line shows its number only. Cleaned like a street name
    /// (<see cref="StreetNames.Clean"/>), saved by <see cref="TransitLineNameSaveSection"/>.
    /// A helicopter shuttle is no entity: its name is its <see cref="HeliLine"/>'s (#828).
    /// </summary>
    public struct TransitLineName : IComponentData
    {
        public FixedString128Bytes Value;
    }

    /// <summary>Reads and writes line names; only commands change them.</summary>
    public static class TransitLineNames
    {
        /// <summary>The line's entity, or <see cref="Entity.Null"/> (always for a helicopter shuttle, which has none).</summary>
        public static Entity Find(EntityManager em, NamedLineKind kind, int number) => kind switch
        {
            NamedLineKind.Transit => TransportEditor.FindLine(em, number),
            NamedLineKind.Monorail => MonorailEditor.FindLine(em, number),
            NamedLineKind.Ferry => FerryEditor.FindLine(em, number),
            NamedLineKind.CableCar => RopewayEditor.FindLine(em, number),
            NamedLineKind.Funicular => FunicularLines.FindLine(em, number),
            _ => Entity.Null,
        };

        /// <summary>The line's name, empty for none.</summary>
        public static string Get(EntityManager em, Entity line) =>
            line != Entity.Null && em.Exists(line) && em.HasComponent<TransitLineName>(line)
                ? em.GetComponentData<TransitLineName>(line).Value.ToString()
                : string.Empty;

        /// <summary>The name of the line of this number, empty for none.</summary>
        public static string Get(EntityManager em, NamedLineKind kind, int number) =>
            kind == NamedLineKind.Helicopter
                ? HeliShuttleSystem.Of(em.World)?.Lines.Line(number)?.Name ?? string.Empty
                : Get(em, Find(em, kind, number));

        /// <summary>Names a line's entity (cleaned; empty takes the name off). Returns whether anything changed.</summary>
        public static bool Set(EntityManager em, Entity line, string name)
        {
            if (line == Entity.Null || !em.Exists(line)) return false;
            string clean = StreetNames.Clean(name);
            bool has = em.HasComponent<TransitLineName>(line);
            if (clean.Length == 0)
            {
                if (!has) return false;
                em.RemoveComponent<TransitLineName>(line);
                return true;
            }

            var value = new TransitLineName { Value = new FixedString128Bytes(clean) };
            if (has)
            {
                if (em.GetComponentData<TransitLineName>(line).Value.Equals(value.Value)) return false;
                em.SetComponentData(line, value);
            }
            else
            {
                em.AddComponentData(line, value);
            }

            return true;
        }

        /// <summary>
        /// Renames a line and tells the views (the lines' versions change, as
        /// for a new colour). Returns null, or why not (translatable).
        /// </summary>
        public static string Rename(EntityManager em, NamedLineKind kind, int number, string name)
        {
            if (kind == NamedLineKind.Helicopter)
            {
                return HeliShuttleSystem.Of(em.World)?.Lines.SetName(number, name) == true ? null : Core.Localization.Translations.Mark("There is no such line.");
            }

            Entity line = Find(em, kind, number);
            if (line == Entity.Null) return Core.Localization.Translations.Mark("There is no such line.");
            if (Set(em, line, name))
            {
                switch (kind)
                {
                    case NamedLineKind.Monorail:
                        MonorailEditor.Touch(em);
                        break;
                    case NamedLineKind.Ferry:
                        FerryEditor.Touch(em);
                        break;
                    case NamedLineKind.CableCar:
                        RopewayEditor.Touch(em);
                        break;
                    case NamedLineKind.Funicular:
                        FunicularLines.Touch();
                        break;
                    default:
                        TransportEditor.Touch(em);
                        break;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Line names (issue #721, <see cref="TransitLineName"/>): each named
    /// line's persistent id and name (<see cref="StreetNames.Write"/>). A save
    /// from before it has none.
    /// </summary>
    [SaveSection]
    public sealed class TransitLineNameSaveSection : SaveSection
    {
        public override string Id => "transport.line-names";
        public override int Version => StreetNames.Version;

        /// <summary>After the lines it names (transport facilities, 160; monorails; cable cars, ferries and funiculars, 161 to 166).</summary>
        public override int Order => 900;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var names = new List<KeyValuePair<long, string>>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<TransitLineName>(), ComponentType.ReadOnly<PersistentId>()))
            using (NativeArray<Entity> lines = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity line in lines)
                {
                    names.Add(new KeyValuePair<long, string>((long)em.GetComponentData<PersistentId>(line).Value, TransitLineNames.Get(em, line)));
                }
            }

            StreetNames.Write(w.Out, names);
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            List<KeyValuePair<long, string>> names = StreetNames.Read(r.In);
            var byId = new Dictionary<long, Entity>();
            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<PersistentId>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities) byId[(long)em.GetComponentData<PersistentId>(e).Value] = e;
            }

            foreach (KeyValuePair<long, string> n in names)
            {
                if (byId.TryGetValue(n.Key, out Entity line) && (em.HasComponent<BusLine>(line) || em.HasComponent<MonorailLine>(line) ||
                    em.HasComponent<FerryLine>(line) || em.HasComponent<CableCarLine>(line) || em.HasComponent<Funicular>(line)))
                {
                    TransitLineNames.Set(em, line, n.Value);
                }
            }
        }
    }
}
