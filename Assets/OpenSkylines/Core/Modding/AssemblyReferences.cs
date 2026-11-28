using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>A type a .NET assembly uses from another assembly, and the members it uses on it.</summary>
    public sealed class AssemblyTypeReference
    {
        /// <summary>The assembly it comes from, by name ("OpenSkylines.Core").</summary>
        public string Assembly;

        /// <summary>Namespace and name, nested types joined with '+' as reflection names them ("OpenSkylines.Core.Modding.ModPackage").</summary>
        public string FullName;

        /// <summary>Members used on it, by name (".ctor" for constructors), sorted.</summary>
        public readonly SortedSet<string> Members = new SortedSet<string>(StringComparer.Ordinal);

        public override string ToString() => $"[{Assembly}]{FullName}";
    }

    /// <summary>
    /// Reads which types and members of other assemblies a .NET assembly
    /// uses, from its metadata alone (the TypeRef, MemberRef and AssemblyRef
    /// tables, ECMA-335 partition II), without loading or running it (#409:
    /// a C# plugin is checked against this game before it may load). A small
    /// reader of its own, since Unity's profile has no
    /// System.Reflection.Metadata. Every offset and count is checked against
    /// the file, so a damaged or hostile file is refused, never trusted.
    /// </summary>
    public static class AssemblyReferences
    {
        /// <summary>Largest assembly read.</summary>
        public const int MaxBytes = 64 << 20;

        /// <summary>Most rows of any one table accepted.</summary>
        const int MaxRows = 1 << 24;

        // Table numbers (ECMA-335 II.22).
        const int Module = 0x00, TypeRef = 0x01, TypeDef = 0x02, FieldPtr = 0x03, Field = 0x04, MethodPtr = 0x05, MethodDef = 0x06, ParamPtr = 0x07,
            Param = 0x08, InterfaceImpl = 0x09, MemberRef = 0x0A, Constant = 0x0B, CustomAttribute = 0x0C, FieldMarshal = 0x0D, DeclSecurity = 0x0E,
            ClassLayout = 0x0F, FieldLayout = 0x10, StandAloneSig = 0x11, EventMap = 0x12, EventPtr = 0x13, Event = 0x14, PropertyMap = 0x15,
            PropertyPtr = 0x16, Property = 0x17, MethodSemantics = 0x18, MethodImpl = 0x19, ModuleRef = 0x1A, TypeSpec = 0x1B, ImplMap = 0x1C,
            FieldRva = 0x1D, EncLog = 0x1E, EncMap = 0x1F, Assembly = 0x20, AssemblyProcessor = 0x21, AssemblyOs = 0x22, AssemblyRef = 0x23,
            AssemblyRefProcessor = 0x24, AssemblyRefOs = 0x25, File = 0x26, ExportedType = 0x27, ManifestResource = 0x28, NestedClass = 0x29,
            GenericParam = 0x2A, MethodSpec = 0x2B, GenericParamConstraint = 0x2C, TableCount = 0x2D;

        /// <summary>Reads the references of an assembly file. Throws <see cref="BadImageFormatException"/> when it is not a readable .NET assembly.</summary>
        public static List<AssemblyTypeReference> Read(byte[] image)
        {
            if (image == null || image.Length < 0x80 || image.Length > MaxBytes) throw new BadImageFormatException("not an assembly (size)");
            var pe = new Reader(image);

            // PE headers: where the CLI header is, and the sections to map addresses with.
            int peOffset = pe.I32(0x3C);
            pe.Need(peOffset, 24);
            if (pe.U32(peOffset) != 0x00004550) throw new BadImageFormatException("no PE signature");
            int sections = pe.U16(peOffset + 6);
            int optionalSize = pe.U16(peOffset + 20);
            int optional = peOffset + 24;
            pe.Need(optional, optionalSize);
            int magic = pe.U16(optional);
            int directories = magic == 0x10b ? 96 : magic == 0x20b ? 112 : throw new BadImageFormatException("unknown optional header");
            if (optionalSize < directories + 15 * 8) throw new BadImageFormatException("no CLI header");
            int cliRva = pe.I32(optional + directories + 14 * 8);
            var map = new List<(int Va, int Size, int Raw)>();
            int sectionTable = optional + optionalSize;
            if (sections < 1 || sections > 96) throw new BadImageFormatException("bad section count");
            for (int i = 0; i < sections; i++)
            {
                int s = sectionTable + i * 40;
                pe.Need(s, 40);
                map.Add((pe.I32(s + 12), Math.Max(pe.I32(s + 8), pe.I32(s + 16)), pe.I32(s + 20)));
            }

            int Offset(int rva)
            {
                foreach ((int va, int size, int raw) in map)
                {
                    if (rva >= va && rva - va < size) return raw + (rva - va);
                }

                throw new BadImageFormatException("an address outside every section");
            }

            int cli = Offset(cliRva);
            pe.Need(cli, 16);
            int metadata = Offset(pe.I32(cli + 8));
            int metadataSize = pe.I32(cli + 12);
            pe.Need(metadata, metadataSize);
            if (pe.U32(metadata) != 0x424A5342) throw new BadImageFormatException("no metadata signature");
            int versionLength = pe.I32(metadata + 12);
            if (versionLength < 0 || versionLength > 255) throw new BadImageFormatException("bad metadata version");
            int at = metadata + 16 + ((versionLength + 3) & ~3);
            int streamCount = pe.U16(at + 2);
            at += 4;
            int tables = -1, tablesSize = 0, strings = -1, stringsSize = 0, blobs = -1, blobsSize = 0;
            for (int i = 0; i < streamCount && i < 16; i++)
            {
                int offset = pe.I32(at);
                int size = pe.I32(at + 4);
                at += 8;
                int nameStart = at;
                while (pe.U8(at) != 0)
                {
                    if (++at - nameStart > 32) throw new BadImageFormatException("a stream name too long");
                }

                string name = Encoding.ASCII.GetString(image, nameStart, at - nameStart);
                at = nameStart + (((at - nameStart) + 1 + 3) & ~3);
                if (offset < 0 || size < 0 || offset > metadataSize || size > metadataSize - offset) throw new BadImageFormatException("a stream outside the metadata");
                if (name == "#~") { tables = metadata + offset; tablesSize = size; }
                else if (name == "#Strings") { strings = metadata + offset; stringsSize = size; }
                else if (name == "#Blob") { blobs = metadata + offset; blobsSize = size; }
                else if (name == "#-") throw new BadImageFormatException("uncompressed metadata is not read");
            }

            if (tables < 0 || strings < 0) throw new BadImageFormatException("no tables");
            pe.Need(tables, 24);
            int heapSizes = pe.U8(tables + 6);
            ulong valid = pe.U64(tables + 8);
            if ((valid >> TableCount) != 0) throw new BadImageFormatException("unknown metadata tables");
            var rows = new int[TableCount];
            int p = tables + 24;
            for (int t = 0; t < TableCount; t++)
            {
                if ((valid & (1UL << t)) == 0) continue;
                rows[t] = pe.I32(p);
                if (rows[t] < 0 || rows[t] > MaxRows) throw new BadImageFormatException("a table too large");
                p += 4;
            }

            int str = (heapSizes & 1) != 0 ? 4 : 2, guid = (heapSizes & 2) != 0 ? 4 : 2, blob = (heapSizes & 4) != 0 ? 4 : 2;
            int Idx(int t) => rows[t] < 0x10000 ? 2 : 4;
            int Coded(int bits, params int[] of) => of.Max(t => t < 0 ? 0 : rows[t]) < (1 << (16 - bits)) ? 2 : 4;
            int resolutionScope = Coded(2, Module, ModuleRef, AssemblyRef, TypeRef);
            int typeDefOrRef = Coded(2, TypeDef, TypeRef, TypeSpec);
            int memberRefParent = Coded(3, TypeDef, TypeRef, ModuleRef, MethodDef, TypeSpec);
            int hasConstant = Coded(2, Field, Param, Property);
            int hasCustomAttribute = Coded(5, MethodDef, Field, TypeRef, TypeDef, Param, InterfaceImpl, MemberRef, Module, DeclSecurity, Property, Event,
                StandAloneSig, ModuleRef, TypeSpec, Assembly, AssemblyRef, File, ExportedType, ManifestResource, GenericParam, GenericParamConstraint, MethodSpec);
            int customAttributeType = Coded(3, MethodDef, MemberRef);
            int hasFieldMarshal = Coded(1, Field, Param);
            int hasDeclSecurity = Coded(2, TypeDef, MethodDef, Assembly);
            int hasSemantics = Coded(1, Event, Property);
            int methodDefOrRef = Coded(1, MethodDef, MemberRef);
            int memberForwarded = Coded(1, Field, MethodDef);
            int implementation = Coded(2, File, AssemblyRef, ExportedType);
            int typeOrMethodDef = Coded(1, TypeDef, MethodDef);

            var rowSize = new int[TableCount];
            rowSize[Module] = 2 + str + guid * 3;
            rowSize[TypeRef] = resolutionScope + str * 2;
            rowSize[TypeDef] = 4 + str * 2 + typeDefOrRef + Idx(Field) + Idx(MethodDef);
            rowSize[FieldPtr] = Idx(Field);
            rowSize[Field] = 2 + str + blob;
            rowSize[MethodPtr] = Idx(MethodDef);
            rowSize[MethodDef] = 4 + 2 + 2 + str + blob + Idx(Param);
            rowSize[ParamPtr] = Idx(Param);
            rowSize[Param] = 2 + 2 + str;
            rowSize[InterfaceImpl] = Idx(TypeDef) + typeDefOrRef;
            rowSize[MemberRef] = memberRefParent + str + blob;
            rowSize[Constant] = 2 + hasConstant + blob;
            rowSize[CustomAttribute] = hasCustomAttribute + customAttributeType + blob;
            rowSize[FieldMarshal] = hasFieldMarshal + blob;
            rowSize[DeclSecurity] = 2 + hasDeclSecurity + blob;
            rowSize[ClassLayout] = 2 + 4 + Idx(TypeDef);
            rowSize[FieldLayout] = 4 + Idx(Field);
            rowSize[StandAloneSig] = blob;
            rowSize[EventMap] = Idx(TypeDef) + Idx(Event);
            rowSize[EventPtr] = Idx(Event);
            rowSize[Event] = 2 + str + typeDefOrRef;
            rowSize[PropertyMap] = Idx(TypeDef) + Idx(Property);
            rowSize[PropertyPtr] = Idx(Property);
            rowSize[Property] = 2 + str + blob;
            rowSize[MethodSemantics] = 2 + Idx(MethodDef) + hasSemantics;
            rowSize[MethodImpl] = Idx(TypeDef) + methodDefOrRef * 2;
            rowSize[ModuleRef] = str;
            rowSize[TypeSpec] = blob;
            rowSize[ImplMap] = 2 + memberForwarded + str + Idx(ModuleRef);
            rowSize[FieldRva] = 4 + Idx(Field);
            rowSize[EncLog] = 8;
            rowSize[EncMap] = 4;
            rowSize[Assembly] = 4 + 2 * 4 + 4 + blob + str * 2;
            rowSize[AssemblyProcessor] = 4;
            rowSize[AssemblyOs] = 12;
            rowSize[AssemblyRef] = 2 * 4 + 4 + blob + str * 2 + blob;
            rowSize[AssemblyRefProcessor] = 4 + Idx(AssemblyRef);
            rowSize[AssemblyRefOs] = 12 + Idx(AssemblyRef);
            rowSize[File] = 4 + str + blob;
            rowSize[ExportedType] = 4 + 4 + str * 2 + implementation;
            rowSize[ManifestResource] = 4 + 4 + str + implementation;
            rowSize[NestedClass] = Idx(TypeDef) * 2;
            rowSize[GenericParam] = 2 + 2 + typeOrMethodDef + str;
            rowSize[MethodSpec] = methodDefOrRef + blob;
            rowSize[GenericParamConstraint] = Idx(GenericParam) + typeDefOrRef;

            var start = new int[TableCount];
            long q = p;
            for (int t = 0; t < TableCount; t++)
            {
                start[t] = (int)q;
                q += (long)rows[t] * rowSize[t];
                if (q > tables + (long)tablesSize) throw new BadImageFormatException("tables beyond their stream");
            }

            string String(int index)
            {
                if (index < 0 || index >= stringsSize) throw new BadImageFormatException("a string outside its heap");
                int s = strings + index, e = s;
                while (e < strings + stringsSize && image[e] != 0) e++;
                if (e - s > 1024) throw new BadImageFormatException("a name too long");
                return Encoding.UTF8.GetString(image, s, e - s);
            }

            int ReadIndex(ref int at2, int size)
            {
                int v = size == 2 ? pe.U16(at2) : pe.I32(at2);
                at2 += size;
                return v;
            }

            // AssemblyRef names.
            var assemblies = new string[rows[AssemblyRef] + 1];
            for (int i = 1; i <= rows[AssemblyRef]; i++)
            {
                int r = start[AssemblyRef] + (i - 1) * rowSize[AssemblyRef] + 12 + blob;
                assemblies[i] = String(ReadIndex(ref r, str));
            }

            // TypeRefs: scope, name, namespace.
            int typeRefs = rows[TypeRef];
            var scopeTag = new int[typeRefs + 1];
            var scopeRow = new int[typeRefs + 1];
            var names = new string[typeRefs + 1];
            for (int i = 1; i <= typeRefs; i++)
            {
                int r = start[TypeRef] + (i - 1) * rowSize[TypeRef];
                int scope = ReadIndex(ref r, resolutionScope);
                scopeTag[i] = scope & 3;
                scopeRow[i] = scope >> 2;
                string name = String(ReadIndex(ref r, str));
                string ns = String(ReadIndex(ref r, str));
                names[i] = ns.Length > 0 ? ns + "." + name : name;
            }

            var resolved = new AssemblyTypeReference[typeRefs + 1];
            AssemblyTypeReference Resolve(int i, int depth)
            {
                if (i < 1 || i > typeRefs || depth > 32) return null;
                if (resolved[i] != null) return resolved[i];
                AssemblyTypeReference result = null;
                if (scopeTag[i] == 2 && scopeRow[i] >= 1 && scopeRow[i] <= rows[AssemblyRef])
                {
                    result = new AssemblyTypeReference { Assembly = assemblies[scopeRow[i]], FullName = names[i] };
                }
                else if (scopeTag[i] == 3)
                {
                    AssemblyTypeReference outer = Resolve(scopeRow[i], depth + 1);
                    if (outer != null) result = new AssemblyTypeReference { Assembly = outer.Assembly, FullName = outer.FullName + "+" + names[i].Split('.').Last() };
                }

                return resolved[i] = result;
            }

            for (int i = 1; i <= typeRefs; i++) Resolve(i, 0);

            // TypeSpecs that instantiate a generic TypeRef (GENERICINST CLASS|VALUETYPE TypeRef ...): members used on
            // List<T> and the like are members of that TypeRef. Other TypeSpecs (arrays, generic parameters) are not read.
            int typeSpecs = rows[TypeSpec];
            var specOf = new int[typeSpecs + 1];
            for (int i = 1; i <= typeSpecs && blobs >= 0; i++)
            {
                int r = start[TypeSpec] + (i - 1) * rowSize[TypeSpec];
                int blobIndex = ReadIndex(ref r, blob);
                specOf[i] = GenericTypeRef(image, blobs, blobsSize, blobIndex);
            }

            // MemberRefs whose parent is a TypeRef (tag 1), or a TypeSpec of a generic TypeRef (tag 4).
            for (int i = 1; i <= rows[MemberRef]; i++)
            {
                int r = start[MemberRef] + (i - 1) * rowSize[MemberRef];
                int parent = ReadIndex(ref r, memberRefParent);
                string name = String(ReadIndex(ref r, str));
                int tag = parent & 7;
                int typeRow = parent >> 3;
                if (tag == 4) typeRow = typeRow >= 1 && typeRow <= typeSpecs ? specOf[typeRow] : 0;
                else if (tag != 1) continue;
                if (typeRow >= 1 && typeRow <= typeRefs && resolved[typeRow] != null) resolved[typeRow].Members.Add(name);
            }

            return resolved.Where(t => t != null).GroupBy(t => (t.Assembly, t.FullName)).Select(g =>
            {
                AssemblyTypeReference first = g.First();
                foreach (AssemblyTypeReference other in g.Skip(1)) first.Members.UnionWith(other.Members);
                return first;
            }).OrderBy(t => t.Assembly, StringComparer.Ordinal).ThenBy(t => t.FullName, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The TypeRef row a TypeSpec signature instantiates (ECMA-335 II.23.2.14:
        /// GENERICINST, CLASS or VALUETYPE, then a TypeDefOrRefOrSpecEncoded);
        /// 0 for any other signature. Every read stays inside the blob heap.
        /// </summary>
        static int GenericTypeRef(byte[] image, int heap, int heapSize, int index)
        {
            if (index <= 0 || index >= heapSize) return 0;
            int at = heap + index;
            int end = heap + heapSize;
            if (!Compressed(image, ref at, end, out int length) || length < 3 || length > end - at) return 0;
            int stop = at + length;
            if (image[at++] != 0x15) return 0; // GENERICINST
            byte kind = image[at++];
            if (kind != 0x12 && kind != 0x11) return 0; // CLASS, VALUETYPE
            if (!Compressed(image, ref at, stop, out int coded)) return 0;
            return (coded & 3) == 1 ? coded >> 2 : 0; // a TypeRef
        }

        /// <summary>A compressed unsigned integer (II.23.2), read only before <paramref name="end"/>.</summary>
        static bool Compressed(byte[] image, ref int at, int end, out int value)
        {
            value = 0;
            if (at >= end || at < 0 || end > image.Length) return false;
            byte b = image[at];
            if ((b & 0x80) == 0)
            {
                value = b;
                at += 1;
                return true;
            }

            if ((b & 0xC0) == 0x80)
            {
                if (end - at < 2) return false;
                value = ((b & 0x3F) << 8) | image[at + 1];
                at += 2;
                return true;
            }

            if ((b & 0xE0) == 0xC0)
            {
                if (end - at < 4) return false;
                value = ((b & 0x1F) << 24) | (image[at + 1] << 16) | (image[at + 2] << 8) | image[at + 3];
                at += 4;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the game has what an assembly uses: answers about the
        /// game's assemblies (null for an assembly it does not know, so it
        /// is not checked). <see cref="ReflectionGameTypes"/> looks in the
        /// assemblies loaded now.
        /// </summary>
        public interface IGameTypes
        {
            bool? HasType(string assembly, string fullName);

            bool? HasMember(string assembly, string fullName, string member);
        }

        /// <summary>The game's types as loaded in this process, by reflection (reading names only, running nothing).</summary>
        public sealed class ReflectionGameTypes : IGameTypes
        {
            const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

            static System.Reflection.Assembly Find(string name) =>
                AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.Ordinal));

            public bool? HasType(string assembly, string fullName)
            {
                System.Reflection.Assembly a = Find(assembly);
                if (a == null) return null;
                return a.GetType(fullName, false) != null;
            }

            public bool? HasMember(string assembly, string fullName, string member)
            {
                Type type = Find(assembly)?.GetType(fullName, false);
                if (type == null) return null;
                if (member == ".ctor") return type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Length > 0 || type.IsValueType;
                if (member == ".cctor") return true;
                for (Type t = type; t != null; t = t.BaseType)
                {
                    if (t.GetMember(member, All).Length > 0) return true;
                }

                return type.GetInterfaces().Any(i => i.GetMember(member, All).Length > 0) || (type.IsInterface && typeof(object).GetMember(member).Length > 0);
            }
        }

        /// <summary>
        /// What an assembly uses from the game that the game does not have,
        /// one line each; empty when everything it uses is there. Only
        /// references to assemblies whose names start with
        /// <paramref name="gamePrefix"/> are checked.
        /// </summary>
        public static List<string> Missing(byte[] image, IGameTypes game, string gamePrefix = "OpenSkylines")
        {
            var missing = new List<string>();
            foreach (AssemblyTypeReference t in Read(image))
            {
                if (t.Assembly == null || !t.Assembly.StartsWith(gamePrefix, StringComparison.Ordinal)) continue;
                bool? has = game.HasType(t.Assembly, t.FullName);
                if (has == false)
                {
                    missing.Add($"{t.FullName} (in {t.Assembly})");
                    continue;
                }

                if (has == null) continue;
                foreach (string m in t.Members)
                {
                    if (game.HasMember(t.Assembly, t.FullName, m) == false) missing.Add($"{t.FullName}.{m} (in {t.Assembly})");
                }
            }

            return missing;
        }

        /// <summary>Bounds-checked little-endian reads; anything outside the file is a <see cref="BadImageFormatException"/>.</summary>
        sealed class Reader
        {
            readonly byte[] m_Data;

            public Reader(byte[] data)
            {
                m_Data = data;
            }

            public void Need(int at, int count)
            {
                if (at < 0 || count < 0 || at > m_Data.Length - count) throw new BadImageFormatException("beyond the end of the file");
            }

            public int U8(int at)
            {
                Need(at, 1);
                return m_Data[at];
            }

            public int U16(int at)
            {
                Need(at, 2);
                return m_Data[at] | (m_Data[at + 1] << 8);
            }

            public int I32(int at)
            {
                Need(at, 4);
                return BitConverter.ToInt32(m_Data, at);
            }

            public uint U32(int at)
            {
                Need(at, 4);
                return BitConverter.ToUInt32(m_Data, at);
            }

            public ulong U64(int at)
            {
                Need(at, 8);
                return BitConverter.ToUInt64(m_Data, at);
            }
        }
    }
}
