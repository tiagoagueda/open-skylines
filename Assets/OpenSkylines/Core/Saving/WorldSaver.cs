using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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

            // The entity table sizes what is created first: check it before anything is destroyed (#444).
            if (byId.TryGetValue(EntitiesChunk, out SaveChunk listed))
            {
                long ids = (listed.Data.Length - sizeof(ulong) - sizeof(int)) / sizeof(ulong);
                int claimed = listed.Data.Length >= sizeof(ulong) + sizeof(int) ? BitConverter.ToInt32(listed.Data, sizeof(ulong)) : -1;
                if (claimed < 0 || claimed > ids || claimed > BoundedRead.MaxItems)
                {
                    throw new InvalidDataException("The save is damaged (its entity table does not hold what it says).");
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
                using var r = new BoundedBinaryReader(new MemoryStream(table.Data));
                ulong next = r.ReadUInt64();
                int count = BoundedRead.Count(r, sizeof(ulong), BoundedRead.MaxItems, "the entity table");
                if (count > 0)
                {
                    EntityArchetype archetype = em.CreateArchetype(typeof(PersistentId));
                    using NativeArray<Entity> created = em.CreateEntity(archetype, count, Allocator.Temp);
                    for (int i = 0; i < count; i++)
                    {
                        ulong id = r.ReadUInt64();
                        em.SetComponentData(created[i], new PersistentId { Value = id });
                        entities[id] = created[i];
                        // A damaged counter must not hand out an id already in use.
                        if (id >= next && id != ulong.MaxValue) next = id + 1;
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
                    catch (Exception e) when (IsBadData(e))
                    {
                        // Hostile or damaged bytes that a reader indexed or
                        // converted with: refused like any damaged save (#444).
                        throw new InvalidDataException($"The save's '{section.Id}' data is damaged ({e.GetType().Name}).", e);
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

        /// <summary>
        /// Whether an exception a section reader threw makes the save a damaged
        /// one: anything it throws on bytes it did not expect (an index out of
        /// range, an entity that is not there, a text that does not parse, a
        /// file a hostile save named that is not there). A load either goes
        /// ahead or is refused (#444); the reader's own exception travels as
        /// the inner one, for the log. Never <see cref="OutOfMemoryException"/>
        /// (a reader that allocates by a count it did not check is a reader to
        /// fix, not a damaged save) nor the runtime's own fatal ones.
        /// </summary>
        static bool IsBadData(Exception e) =>
            !(e is InvalidDataException) && !(e is OutOfMemoryException) && !(e is InsufficientExecutionStackException) &&
            !(e is System.Threading.ThreadAbortException) && !(e is StackOverflowException);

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

        /// <summary>
        /// Gives an id to every entity with <paramref name="type"/> that has
        /// none. The order must be the same on every machine that runs the
        /// same simulation, so it cannot be <see cref="Entity.Index"/> (a host
        /// that reused freed indices and a joiner that just loaded a snapshot
        /// number the same entities differently, #506). The entities are
        /// sorted by what they hold instead: the values of their game
        /// components (OpenSkylines types, ordered by stable type hash), field
        /// by field (<see cref="FieldSpans"/>: never padding, never Entity
        /// fields, which are indices too).
        /// Entities that hold exactly the same are interchangeable, so their
        /// order among themselves does not matter. Creators should still
        /// assign ids themselves (<see cref="PersistentIds.Assign"/>); this is
        /// the safety net.
        /// </summary>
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

            List<(byte[] Key, Entity Entity)> keyed = ContentKeys(em, query);
            keyed.Sort((a, b) => CompareKeys(a.Key, b.Key));
            foreach ((byte[] _, Entity entity) in keyed)
            {
                PersistentIds.Assign(em, entity);
            }
        }

        static unsafe List<(byte[] Key, Entity Entity)> ContentKeys(EntityManager em, EntityQuery query)
        {
            var keyed = new List<(byte[] Key, Entity Entity)>();
            EntityTypeHandle entityHandle = em.GetEntityTypeHandle();
            using NativeArray<ArchetypeChunk> chunks = query.ToArchetypeChunkArray(Allocator.Temp);
            foreach (ArchetypeChunk chunk in chunks)
            {
                NativeArray<Entity> entities = chunk.GetNativeArray(entityHandle);
                var keys = new List<byte>[chunk.Count];
                for (int i = 0; i < keys.Length; i++)
                {
                    keys[i] = new List<byte>(64);
                }

                foreach (TypeIndex typeIndex in KeyTypes(chunk.Archetype))
                {
                    ref readonly TypeManager.TypeInfo info = ref TypeManager.GetTypeInfo(typeIndex);
                    int size = info.SizeInChunk;
                    List<(int Offset, int Size)> spans = FieldSpans(TypeManager.GetType(typeIndex));
                    if (spans.Count == 0)
                    {
                        continue;
                    }

                    DynamicComponentTypeHandle handle = em.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(typeIndex));
                    NativeArray<byte> bytes = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, size);
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        int at = i * size;
                        foreach ((int offset, int length) in spans)
                        {
                            for (int b = 0; b < length && offset + b < size; b++)
                            {
                                keys[i].Add(bytes[at + offset + b]);
                            }
                        }
                    }
                }

                for (int i = 0; i < chunk.Count; i++)
                {
                    keyed.Add((keys[i].ToArray(), entities[i]));
                }
            }

            return keyed;
        }

        static readonly Dictionary<Type, List<(int Offset, int Size)>> s_Spans = new Dictionary<Type, List<(int, int)>>();

        /// <summary>
        /// Where a component's defined values lie: the offset and size of every
        /// primitive or enum field, nested structs and fixed buffers followed,
        /// in field declaration order. Padding between fields is never read
        /// (its bytes are whatever the memory held, which differs between
        /// machines), nor Entity fields (indices), pointers or managed
        /// references. Cached per type; the layout cannot change while the game runs.
        /// </summary>
        internal static List<(int Offset, int Size)> FieldSpans(Type type)
        {
            if (type == null)
            {
                return new List<(int, int)>();
            }

            lock (s_Spans)
            {
                if (s_Spans.TryGetValue(type, out List<(int, int)> cached))
                {
                    return cached;
                }

                var spans = new List<(int, int)>();
                AddSpans(type, 0, spans, 0);
                s_Spans[type] = spans;
                return spans;
            }
        }

        static void AddSpans(Type type, int baseOffset, List<(int, int)> spans, int depth)
        {
            if (depth > 16)
            {
                return;
            }

            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(f => f.MetadataToken))
            {
                Type ft = field.FieldType;
                int offset = baseOffset + Unity.Collections.LowLevel.Unsafe.UnsafeUtility.GetFieldOffset(field);
                var fixedBuffer = field.GetCustomAttribute<System.Runtime.CompilerServices.FixedBufferAttribute>();
                if (fixedBuffer != null)
                {
                    int element = PrimitiveSize(fixedBuffer.ElementType);
                    if (element > 0) spans.Add((offset, element * fixedBuffer.Length));
                    continue;
                }

                if (ft == typeof(Entity) || ft.IsPointer || ft == typeof(IntPtr) || ft == typeof(UIntPtr) || !ft.IsValueType)
                {
                    continue;
                }

                int size = PrimitiveSize(ft.IsEnum ? Enum.GetUnderlyingType(ft) : ft);
                if (size > 0)
                {
                    spans.Add((offset, size));
                }
                else if (!ft.IsPrimitive && !ft.IsEnum)
                {
                    AddSpans(ft, offset, spans, depth + 1);
                }
            }
        }

        static int PrimitiveSize(Type t) =>
            t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ? 1
            : t == typeof(short) || t == typeof(ushort) || t == typeof(char) ? 2
            : t == typeof(int) || t == typeof(uint) || t == typeof(float) ? 4
            : t == typeof(long) || t == typeof(ulong) || t == typeof(double) ? 8
            : 0;

        /// <summary>The archetype's plain game components (not tags, buffers, shared, managed or Unity's own), by stable type hash.</summary>
        static List<TypeIndex> KeyTypes(EntityArchetype archetype)
        {
            var result = new List<TypeIndex>();
            using NativeArray<ComponentType> types = archetype.GetComponentTypes(Allocator.Temp);
            foreach (ComponentType t in types)
            {
                if (!t.IsComponent || t.IsZeroSized || t.IsBuffer || t.IsSharedComponent || t.IsManagedComponent || t.IsChunkComponent)
                {
                    continue;
                }

                Type clr = TypeManager.GetType(t.TypeIndex);
                if (clr?.Namespace == null || !clr.Namespace.StartsWith("OpenSkylines", StringComparison.Ordinal))
                {
                    continue;
                }

                result.Add(t.TypeIndex);
            }

            result.Sort((a, b) => TypeManager.GetTypeInfo(a).StableTypeHash.CompareTo(TypeManager.GetTypeInfo(b).StableTypeHash));
            return result;
        }

        static int CompareKeys(byte[] a, byte[] b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
            {
                if (a[i] != b[i])
                {
                    return a[i].CompareTo(b[i]);
                }
            }

            return a.Length.CompareTo(b.Length);
        }

        static IEnumerable<ulong> IdsWith(EntityManager em, ComponentType type)
        {
            using EntityQuery query = em.CreateEntityQuery(type, ComponentType.ReadOnly<PersistentId>());
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            return ids.Select(i => i.Value).ToArray();
        }
    }
}
