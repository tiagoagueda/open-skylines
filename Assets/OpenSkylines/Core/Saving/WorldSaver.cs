using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Turns the simulation into save chunks and back, through the registered
    /// <see cref="SaveSection"/>s. Main thread only, between ticks.
    ///
    /// <para>The first chunk, <c>core.entities</c>, lists the persistent id of
    /// every entity a section owns plus the id counter. Loading creates those
    /// entities first, so sections can refer to each other's entities in any
    /// order.</para>
    /// </summary>
    public static class WorldSaver
    {
        public const string EntitiesChunk = "core.entities";
        const int EntitiesChunkVersion = 1;

        /// <summary>
        /// Writes every section. Entities owned by a section that have no
        /// persistent id yet get one first (in entity order), which is the only
        /// change a save makes to the world.
        /// </summary>
        public static List<SaveChunk> Capture(EntityManager em, IReadOnlyList<SaveSection> sections, List<string> warnings)
        {
            em.CompleteAllTrackedJobs();
            sections = SaveRegistry.Sort(sections);
            CheckUnique(sections);

            var owned = new SortedSet<ulong>();
            foreach (SaveSection section in sections)
            {
                foreach (ComponentType type in section.OwnedComponents)
                {
                    AssignMissingIds(em, type);
                    foreach (ulong id in IdsWith(em, type))
                    {
                        owned.Add(id);
                    }
                }
            }

            var chunks = new List<SaveChunk>(sections.Count + 1);
            using (var table = new MemoryStream())
            {
                using (var w = new BinaryWriter(table))
                {
                    w.Write(PersistentIds.PeekNext(em));
                    w.Write(owned.Count);
                    foreach (ulong id in owned)
                    {
                        w.Write(id);
                    }
                }

                chunks.Add(new SaveChunk(EntitiesChunk, EntitiesChunkVersion, table.ToArray()));
            }

            foreach (SaveSection section in sections)
            {
                using var stream = new MemoryStream();
                var writer = new SaveWriter(em, stream, warnings);
                section.Write(writer);
                writer.Out.Flush();
                chunks.Add(new SaveChunk(section.Id, section.Version, stream.ToArray()));
            }

            return chunks;
        }

        /// <summary>
        /// Replaces the sections' state with the chunks'. Every entity the
        /// sections own is destroyed first; then the saved entities are
        /// created, and each section reads its chunk (or
        /// <see cref="SaveSection.ReadMissing"/> when the save has none).
        /// Throws <see cref="InvalidDataException"/> when a chunk is newer than
        /// this game or cannot be read; warnings are for what could be skipped.
        /// </summary>
        public static void Restore(EntityManager em, IReadOnlyList<SaveChunk> chunks, IReadOnlyList<SaveSection> sections, List<string> warnings)
        {
            em.CompleteAllTrackedJobs();
            sections = SaveRegistry.Sort(sections);
            CheckUnique(sections);

            // Upgrade every chunk before touching the world, so a save that
            // cannot be read leaves the world as it was.
            var byId = new Dictionary<string, SaveChunk>();
            foreach (SaveChunk chunk in chunks)
            {
                byId[chunk.Id] = new SaveChunk(chunk.Id, chunk.Version, chunk.Data);
            }

            foreach (SaveSection section in sections)
            {
                if (byId.TryGetValue(section.Id, out SaveChunk chunk))
                {
                    SaveMigrations.UpgradeSection(chunk, section.Version);
                }
            }

            foreach (string id in byId.Keys.Where(id => id != EntitiesChunk && sections.All(s => s.Id != id)))
            {
                warnings.Add($"The save has '{id}' data, which this game does not know; it was left out.");
            }

            // Throw away what the sections own now.
            foreach (SaveSection section in sections)
            {
                foreach (ComponentType type in section.OwnedComponents)
                {
                    using EntityQuery query = em.CreateEntityQuery(type);
                    em.DestroyEntity(query);
                }
            }

            using (EntityQuery leftovers = em.CreateEntityQuery(ComponentType.ReadOnly<PersistentId>()))
            {
                em.DestroyEntity(leftovers);
            }

            // Create the saved entities.
            var entities = new Dictionary<ulong, Entity>();
            if (byId.TryGetValue(EntitiesChunk, out SaveChunk table))
            {
                using var r = new BinaryReader(new MemoryStream(table.Data));
                ulong next = r.ReadUInt64();
                int count = r.ReadInt32();
                if (count > 0)
                {
                    EntityArchetype archetype = em.CreateArchetype(typeof(PersistentId));
                    using NativeArray<Entity> created = em.CreateEntity(archetype, count, Allocator.Temp);
                    for (int i = 0; i < count; i++)
                    {
                        ulong id = r.ReadUInt64();
                        em.SetComponentData(created[i], new PersistentId { Value = id });
                        entities[id] = created[i];
                    }
                }

                PersistentIds.SetNext(em, next);
            }
            else
            {
                PersistentIds.SetNext(em, PersistentIds.First);
            }

            foreach (SaveSection section in sections)
            {
                if (byId.TryGetValue(section.Id, out SaveChunk chunk))
                {
                    using var stream = new MemoryStream(chunk.Data, writable: false);
                    var reader = new SaveReader(em, stream, chunk.Version, entities, warnings);
                    try
                    {
                        section.Read(reader);
                    }
                    catch (EndOfStreamException)
                    {
                        throw new InvalidDataException($"The save's '{section.Id}' data ends too early.");
                    }

                    if (!reader.AtEnd)
                    {
                        warnings.Add($"The save's '{section.Id}' data has {stream.Length - stream.Position} bytes this game did not read.");
                    }
                }
                else
                {
                    section.ReadMissing(new SaveReader(em, null, 0, entities, warnings));
                }
            }

            // Entities listed in the table that no section filled in.
            int empty = 0;
            foreach (Entity e in entities.Values)
            {
                if (em.Exists(e) && OnlyId(em, e))
                {
                    em.DestroyEntity(e);
                    empty++;
                }
            }

            if (empty > 0)
            {
                warnings.Add($"{empty} saved entities belonged to no section of this game and were left out.");
            }
        }

        /// <summary>
        /// A hash of the whole simulation state as the sections save it. Two
        /// worlds with the same hash save to the same bytes. Assigns missing
        /// persistent ids like a save does.
        /// </summary>
        public static ulong StateHash(EntityManager em, IReadOnlyList<SaveSection> sections = null)
        {
            var file = new SaveFile { Chunks = Capture(em, sections ?? SaveRegistry.Sections, new List<string>()) };
            return file.ContentHash();
        }

        /// <summary>True when the entity has nothing but its PersistentId (and the Simulate tag every entity gets).</summary>
        static bool OnlyId(EntityManager em, Entity e)
        {
            using NativeArray<ComponentType> types = em.GetComponentTypes(e, Allocator.Temp);
            foreach (ComponentType t in types)
            {
                if (t.TypeIndex != TypeManager.GetTypeIndex<PersistentId>() && t.TypeIndex != TypeManager.GetTypeIndex<Simulate>())
                {
                    return false;
                }
            }

            return true;
        }

        static void CheckUnique(IReadOnlyList<SaveSection> sections)
        {
            string duplicate = sections.GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key).FirstOrDefault();
            if (duplicate != null || sections.Any(s => s.Id == EntitiesChunk))
            {
                throw new InvalidOperationException($"Two save sections are called '{duplicate ?? EntitiesChunk}'.");
            }
        }

        static void AssignMissingIds(EntityManager em, ComponentType type)
        {
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { type },
                None = new[] { ComponentType.ReadOnly<PersistentId>() },
            });
            if (query.IsEmpty)
            {
                return;
            }

            using NativeArray<Entity> missing = query.ToEntityArray(Allocator.Temp);
            var sorted = missing.ToArray();
            Array.Sort(sorted, (a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : a.Version.CompareTo(b.Version));
            foreach (Entity e in sorted)
            {
                PersistentIds.Assign(em, e);
            }
        }

        static IEnumerable<ulong> IdsWith(EntityManager em, ComponentType type)
        {
            using EntityQuery query = em.CreateEntityQuery(type, ComponentType.ReadOnly<PersistentId>());
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            return ids.Select(i => i.Value).ToArray();
        }
    }
}
