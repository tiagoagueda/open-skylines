using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Handed to <see cref="SaveSection.Write"/>. Plain values go through
    /// <see cref="Out"/> (a BinaryWriter) or the helpers; entity references
    /// through <see cref="WriteEntity"/>.
    /// </summary>
    public sealed class SaveWriter
    {
        public readonly EntityManager EntityManager;
        public readonly BinaryWriter Out;

        /// <summary>Problems worth telling the player about; the save still goes ahead.</summary>
        public readonly List<string> Warnings;

        internal SaveWriter(EntityManager em, Stream stream, List<string> warnings)
        {
            EntityManager = em;
            Out = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            Warnings = warnings;
        }

        /// <summary>
        /// Writes a reference to an entity as its persistent id (0 for
        /// <see cref="Entity.Null"/>). An entity that no section owns has no
        /// id and is written as 0, with a warning.
        /// </summary>
        public void WriteEntity(Entity entity)
        {
            ulong id = PersistentIds.Of(EntityManager, entity);
            if (id == 0 && entity != Entity.Null)
            {
                Warnings.Add($"A reference to {entity} was dropped: no save section owns that entity.");
            }

            Out.Write(id);
        }

        /// <summary>
        /// Entities that have all of <paramref name="components"/>, sorted by
        /// persistent id: the order to write them in so a city always saves the
        /// same. Every one has an id by the time a section writes.
        /// </summary>
        public List<Entity> Owned(params ComponentType[] components)
        {
            var all = new ComponentType[components.Length + 1];
            Array.Copy(components, all, components.Length);
            all[components.Length] = ComponentType.ReadOnly<PersistentId>();
            using EntityQuery query = EntityManager.CreateEntityQuery(all);
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            var order = new List<(ulong Id, Entity Entity)>(entities.Length);
            for (int i = 0; i < entities.Length; i++)
            {
                order.Add((ids[i].Value, entities[i]));
            }

            order.Sort((a, b) => a.Id.CompareTo(b.Id));
            return order.ConvertAll(o => o.Entity);
        }

        /// <summary>
        /// Writes the persistent id of an entity this section owns, as the key
        /// of its record. Read it back with <see cref="SaveReader.ReadEntity"/>.
        /// </summary>
        public void WriteOwned(Entity entity) => Out.Write(PersistentIds.Of(EntityManager, entity));

        /// <summary>
        /// Writes an unmanaged value as its raw bytes. Quick for plain structs
        /// without <see cref="Entity"/> fields, but the layout of the struct becomes
        /// part of the save: change the struct, bump the section version.
        /// </summary>
        public void WriteRaw<T>(in T value) where T : unmanaged
        {
            T copy = value;
            Out.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref copy, 1)));
        }

        public void Write(float3 v)
        {
            Out.Write(v.x);
            Out.Write(v.y);
            Out.Write(v.z);
        }

        public void Write(float2 v)
        {
            Out.Write(v.x);
            Out.Write(v.y);
        }

        public void Write(int2 v)
        {
            Out.Write(v.x);
            Out.Write(v.y);
        }

        /// <summary>Writes a string that may be null.</summary>
        public void WriteNullable(string s)
        {
            Out.Write(s != null);
            if (s != null) Out.Write(s);
        }
    }

    /// <summary>
    /// Handed to <see cref="SaveSection.Read"/>. <see cref="Version"/> is the
    /// layout the bytes were written in (after any registered migrations).
    ///
    /// <para>The bytes may be hostile (a joiner loads the save another player
    /// sent): <see cref="In"/> bounds every string and byte block, and every
    /// count that sizes an allocation or a loop must be read with
    /// <see cref="ReadCount"/> (or checked with <see cref="CheckCount"/>).
    /// See docs/SAVES.md "Reading untrusted saves".</para>
    /// </summary>
    public sealed class SaveReader
    {
        public readonly EntityManager EntityManager;
        public readonly BinaryReader In;
        public readonly int Version;

        /// <summary>Problems found while loading; the load still goes ahead.</summary>
        public readonly List<string> Warnings;

        readonly IReadOnlyDictionary<ulong, Entity> m_Entities;

        internal SaveReader(EntityManager em, Stream stream, int version, IReadOnlyDictionary<ulong, Entity> entities, List<string> warnings)
        {
            EntityManager = em;
            In = new BoundedBinaryReader(stream ?? new MemoryStream(Array.Empty<byte>()));
            Version = version;
            m_Entities = entities;
            Warnings = warnings;
        }

        /// <summary>True when every byte of the section has been read.</summary>
        public bool AtEnd => In.BaseStream.Position >= In.BaseStream.Length;

        /// <summary>Bytes of the section not read yet.</summary>
        public long Remaining => BoundedRead.Remaining(In);

        /// <summary>
        /// Reads an int32 count of items that each take at least
        /// <paramref name="minBytesEach"/> bytes in what follows; throws
        /// <see cref="InvalidDataException"/> for a negative count, one above
        /// <paramref name="max"/>, or one the bytes left cannot hold.
        /// </summary>
        public int ReadCount(int minBytesEach, int max = BoundedRead.MaxItems, string what = "a list") =>
            BoundedRead.Count(In, minBytesEach, max, what);

        /// <summary>A <see cref="ReadCount"/> for a list of values read with <see cref="ReadRaw{T}"/>.</summary>
        public int ReadRawCount<T>(int max = BoundedRead.MaxItems, string what = "a list") where T : unmanaged =>
            BoundedRead.Count(In, SizeOf<T>(), max, what);

        static int SizeOf<T>() where T : unmanaged
        {
            T value = default;
            return MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1)).Length;
        }

        /// <summary>Checks a count read some other way, as <see cref="ReadCount"/> does.</summary>
        public void CheckCount(long count, int minBytesEach, int max = BoundedRead.MaxItems, string what = "a list") =>
            BoundedRead.Check(In, count, minBytesEach, max, what);

        /// <summary>
        /// Reads an entity written with <see cref="SaveWriter.WriteEntity"/> or
        /// <see cref="SaveWriter.WriteOwned"/>. The entity already exists (with its
        /// <see cref="PersistentId"/>); add your components to it.
        /// </summary>
        public Entity ReadEntity()
        {
            ulong id = In.ReadUInt64();
            if (id == 0)
            {
                return Entity.Null;
            }

            if (m_Entities.TryGetValue(id, out Entity e))
            {
                return e;
            }

            Warnings.Add($"The save refers to entity {id}, which it does not contain.");
            return Entity.Null;
        }

        public T ReadRaw<T>() where T : unmanaged
        {
            T value = default;
            Span<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1));
            if (In.Read(bytes) != bytes.Length)
            {
                throw new EndOfStreamException();
            }

            return value;
        }

        public float3 ReadFloat3() => new float3(In.ReadSingle(), In.ReadSingle(), In.ReadSingle());
        public float2 ReadFloat2() => new float2(In.ReadSingle(), In.ReadSingle());
        public int2 ReadInt2() => new int2(In.ReadInt32(), In.ReadInt32());
        public string ReadNullable() => In.ReadBoolean() ? In.ReadString() : null;
    }
}
