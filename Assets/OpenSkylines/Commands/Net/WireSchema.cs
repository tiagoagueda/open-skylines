using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenSkylines.Commands.Net
{
    // The schema half of the command wire format (docs/ARCHITECTURE.md, "Commands
    // on the wire"): which types may travel and how each is laid out. Unity-free,
    // so the .NET suite tests it; CommandCodec binds it to ISimCommand.

    /// <summary>
    /// Marks a field (or an auto-property, whose backing field it then marks)
    /// that is not sent with a command: a result the command sets when it
    /// applies, a cache, a live handle. A decoded command has it at its default
    /// value (a fresh empty collection for List, Dictionary and HashSet fields).
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public sealed class NotSentAttribute : Attribute
    {
    }

    /// <summary>
    /// Marks a field (or an auto-property) only the rules, a script or the
    /// scenario editor may set: a decision politics already approved, the
    /// scenario editor's free hand, a script's own disaster, a capacity the
    /// rules give (issue #499). It is not sent: a decoded command (a peer's)
    /// has <see cref="PeerValue"/>, or the type's default, whatever the
    /// sender put there, and never the value its constructor would give. On
    /// one machine the command keeps what the code that made it set.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public sealed class RulesOnlyAttribute : Attribute
    {
        /// <summary>What a peer's copy holds, when the type's default is the privileged value (an enum whose 0 is the scenario editor); null for the default.</summary>
        public object PeerValue { get; }

        public RulesOnlyAttribute(object peerValue = null) => PeerValue = peerValue;
    }

    /// <summary>
    /// Marks a float or double field of a command that may hold NaN or an
    /// infinity on purpose (NaN: "drawn", "none given"; infinity: "no
    /// limit"). Every other number of a command's own fields (its floats,
    /// vectors and arrays of them) must be finite where the codec asks it
    /// (<see cref="WireLimits.FiniteNumbersOnly"/>, issue #500): bounds checks
    /// written as <c>x &lt; min</c> are false for NaN.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = true)]
    public sealed class AllowNonFiniteAttribute : Attribute
    {
    }

    /// <summary>Thrown for a command that cannot be encoded, or bytes that are malformed, unknown or too big.</summary>
    public sealed class CommandCodecException : Exception
    {
        public CommandCodecException(string message) : base(message)
        {
        }

        public CommandCodecException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>Bounds on one encoded command. Encoding enforces them too, so a sender never produces what its peers refuse.</summary>
    public sealed class WireLimits
    {
        /// <summary>The whole encoded command, in bytes.</summary>
        public int MaxMessageBytes = 16 * 1024 * 1024;

        /// <summary>One string, in UTF-8 bytes.</summary>
        public int MaxStringBytes = 1024 * 1024;

        /// <summary>The elements of one array, list, set or dictionary.</summary>
        public int MaxCollectionCount = 1 << 22;

        /// <summary>The elements of all collections in one command together.</summary>
        public int MaxTotalElements = 1 << 23;

        /// <summary>How deep objects, structs and collections may nest.</summary>
        public int MaxDepth = 32;

        /// <summary>A type name on the wire, in UTF-8 bytes.</summary>
        public int MaxTypeNameBytes = 512;

        /// <summary>
        /// Refuses NaN and infinities in a command's own number fields (see
        /// <see cref="WireField.Finite"/>), unless marked
        /// <see cref="AllowNonFiniteAttribute"/>. The game's codec sets it.
        /// </summary>
        public bool FiniteNumbersOnly;
    }

    /// <summary>How a type is laid out on the wire.</summary>
    public enum WireKind
    {
        /// <summary>Cannot be sent; a field of this type must hold its default value when encoded.</summary>
        Unsupported,
        Bool,
        SByte,
        Byte,
        Int16,
        UInt16,
        Char,
        Int32,
        UInt32,
        Int64,
        UInt64,
        Single,
        Double,
        Decimal,
        String,
        Enum,
        Nullable,
        Array,
        List,
        HashSet,
        Dictionary,

        /// <summary>A field declared as IEnumerable, IReadOnlyList, IList... of T: sent as a sequence, decoded into a List of T.</summary>
        Sequence,

        /// <summary>A field declared as IDictionary or IReadOnlyDictionary: decoded into a Dictionary.</summary>
        Map,
        Struct,

        /// <summary>A class sent without its type name: sealed, or with no known subclass. Null is a byte.</summary>
        Class,

        /// <summary>An interface, abstract or open class: its concrete type's name travels first, from a whitelist.</summary>
        Polymorphic,
    }

    /// <summary>One field of a struct or class on the wire.</summary>
    public sealed class WireField
    {
        public FieldInfo Field { get; internal set; }

        /// <summary>The name a person reads: the property's for a backing field.</summary>
        public string Name { get; internal set; }

        public WireShape Shape { get; internal set; }

        /// <summary>False for a field that does not travel (see <see cref="SkipReason"/>).</summary>
        public bool Sent { get; internal set; }

        /// <summary>Why a field is not sent, or null.</summary>
        public string SkipReason { get; internal set; }

        /// <summary>
        /// A command's own field of numbers (a float or double, a struct of
        /// them such as a vector, or an array, list or nullable of those) not
        /// marked <see cref="AllowNonFiniteAttribute"/>: under
        /// <see cref="WireLimits.FiniteNumbersOnly"/> it must hold no NaN or infinity.
        /// </summary>
        public bool Finite { get; internal set; }
    }

    /// <summary>A type's layout on the wire.</summary>
    public sealed class WireShape
    {
        public Type Type { get; internal set; }
        public WireKind Kind { get; internal set; }

        /// <summary>The element of a collection, the value of a nullable, the underlying shape of an enum.</summary>
        public WireShape Element { get; internal set; }

        /// <summary>A dictionary's key.</summary>
        public WireShape Key { get; internal set; }

        /// <summary>The fields of a struct or class, in wire order.</summary>
        public IReadOnlyList<WireField> Fields => m_Fields;

        /// <summary>The concrete types a polymorphic field may hold, by wire name.</summary>
        public IReadOnlyList<Type> Allowed => m_Allowed;

        /// <summary>Why the type cannot be sent, for an unsupported one.</summary>
        public string Reason { get; internal set; }

        /// <summary>The fewest bytes a value of this shape takes (0 for an empty struct).</summary>
        public int MinBytes { get; internal set; }

        internal readonly List<WireField> m_Fields = new List<WireField>();
        internal readonly List<Type> m_Allowed = new List<Type>();

        public override string ToString() => Kind + " " + WireSchema.NameOf(Type);
    }

    /// <summary>
    /// The whitelist of types a command may carry, and their layouts. Built from
    /// the concrete types implementing the root interface in the trusted
    /// assemblies (and those registered one by one), plus every type reachable
    /// from their fields. Decoding never creates a type that is not in it.
    /// Thread-safe.
    /// </summary>
    public sealed class WireSchema
    {
        readonly Type m_Root;
        readonly Func<Type, bool> m_SkipType;
        readonly Func<Type, FieldInfo, string> m_SkipField;
        readonly HashSet<Assembly> m_Trusted = new HashSet<Assembly>();
        readonly HashSet<Type> m_Registered = new HashSet<Type>();
        readonly object m_Lock = new object();

        Dictionary<Type, WireShape> m_Shapes;
        Dictionary<string, Type> m_RootsByName;
        WireShape m_RootShape;
        List<Type> m_Concrete;

        /// <param name="root">The interface (or base class) every command implements.</param>
        /// <param name="skipType">True for a type whose values never travel (the ECS's Entity: an index into one machine's world).</param>
        /// <param name="skipField">A reason not to send a field the general rules would send, or null.</param>
        public WireSchema(Type root, Func<Type, bool> skipType = null, Func<Type, FieldInfo, string> skipField = null)
        {
            m_Root = root ?? throw new ArgumentNullException(nameof(root));
            m_SkipType = skipType ?? (_ => false);
            m_SkipField = skipField ?? ((_, __) => null);
            m_Scanned.Add(root.Assembly);
        }

        public Type Root => m_Root;

        /// <summary>Held while encoding or decoding, so a registration never changes the schema under a codec.</summary>
        internal object SyncRoot => m_Lock;

        /// <summary>Trusts an assembly: its concrete commands travel, its classes may be sent and decoded.</summary>
        public void AddAssembly(Assembly assembly)
        {
            if (assembly == null)
            {
                throw new ArgumentNullException(nameof(assembly));
            }

            lock (m_Lock)
            {
                if (m_Scanned.Add(assembly))
                {
                    m_Shapes = null;
                }
            }
        }

        /// <summary>
        /// Adds one command type (a trusted C# plugin's). Its assembly becomes
        /// trusted for the classes its fields reach; its other commands are not
        /// added unless registered too.
        /// </summary>
        public void Register(Type commandType)
        {
            if (commandType == null)
            {
                throw new ArgumentNullException(nameof(commandType));
            }

            if (!m_Root.IsAssignableFrom(commandType) || !IsConcrete(commandType))
            {
                throw new ArgumentException($"{commandType} is not a concrete {m_Root.Name}.", nameof(commandType));
            }

            lock (m_Lock)
            {
                if (m_Registered.Add(commandType))
                {
                    m_Shapes = null;
                }
            }
        }

        /// <summary>Every command type that can travel, ordered by wire name.</summary>
        public IReadOnlyList<Type> CommandTypes
        {
            get
            {
                lock (m_Lock)
                {
                    Build();
                    var list = new List<Type>(m_RootsByName.Values);
                    list.Sort((a, b) => string.CompareOrdinal(NameOf(a), NameOf(b)));
                    return list;
                }
            }
        }

        /// <summary>The layout of a command type (or of any type reachable from one).</summary>
        public WireShape ShapeOf(Type type)
        {
            lock (m_Lock)
            {
                Build();
                return Get(type);
            }
        }

        internal WireShape RootShape
        {
            get
            {
                Build();
                return m_RootShape;
            }
        }

        internal bool TryFindRoot(string name, out Type type)
        {
            Build();
            return m_RootsByName.TryGetValue(name, out type);
        }

        /// <summary>
        /// A digest of every command's layout, the same on two machines exactly
        /// when they encode commands alike: a lobby can compare it before a game starts.
        /// </summary>
        public string Fingerprint()
        {
            lock (m_Lock)
            {
                Build();
                var text = new StringBuilder();
                var seen = new HashSet<Type>();
                foreach (Type t in CommandTypes)
                {
                    Describe(ExactClass(t), text, seen);
                }

                ulong hash = 14695981039346656037UL;
                foreach (byte b in Encoding.UTF8.GetBytes(text.ToString()))
                {
                    hash = (hash ^ b) * 1099511628211UL;
                }

                return hash.ToString("x16");
            }
        }

        /// <summary>
        /// The commands and their field counts, with the <see cref="Fingerprint"/>:
        /// written beside a player when it is built, so the player can tell
        /// whether code stripping took fields or types the reflection needs
        /// (<see cref="CompareManifests"/>).
        /// </summary>
        public string Manifest()
        {
            lock (m_Lock)
            {
                var text = new StringBuilder();
                text.Append("fingerprint ").Append(Fingerprint()).Append('\n');
                foreach (Type t in CommandTypes)
                {
                    WireShape layout = ExactClass(t);
                    int sent = 0;
                    foreach (WireField f in layout.Fields)
                    {
                        sent += f.Sent ? 1 : 0;
                    }

                    text.Append("command ").Append(NameOf(t)).Append(' ').Append(layout.Kind == WireKind.Class ? sent : -1)
                        .Append(' ').Append(layout.Fields.Count).Append('\n');
                }

                return text.ToString();
            }
        }

        /// <summary>What differs between the manifest a build wrote and this run's; empty when they agree.</summary>
        public static List<string> CompareManifests(string built, string here)
        {
            Dictionary<string, string> a = ReadManifest(built, out string fa), b = ReadManifest(here, out string fb);
            var problems = new List<string>();
            foreach (KeyValuePair<string, string> e in a)
            {
                if (!b.TryGetValue(e.Key, out string mine))
                {
                    problems.Add($"{e.Key} is missing");
                }
                else if (mine != e.Value)
                {
                    problems.Add($"{e.Key} has {Counts(mine)} here, {Counts(e.Value)} when built");
                }
            }

            foreach (string name in b.Keys)
            {
                if (!a.ContainsKey(name))
                {
                    problems.Add($"{name} was not there when built");
                }
            }

            if (problems.Count == 0 && fa != fb)
            {
                problems.Add("a type the commands carry has another layout (fingerprint " + fb + ", built " + fa + ")");
            }

            problems.Sort(StringComparer.Ordinal);
            return problems;
        }

        static string Counts(string v)
        {
            string[] p = v.Split(' ');
            return p.Length == 2 ? $"{p[0]} fields sent of {p[1]}" : v;
        }

        static Dictionary<string, string> ReadManifest(string text, out string fingerprint)
        {
            fingerprint = null;
            var commands = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("fingerprint ", StringComparison.Ordinal))
                {
                    fingerprint = line.Substring(12);
                }
                else if (line.StartsWith("command ", StringComparison.Ordinal))
                {
                    string[] p = line.Substring(8).Split(' ');
                    if (p.Length == 3)
                    {
                        commands[p[0]] = p[1] + " " + p[2];
                    }
                }
            }

            return commands;
        }

        void Describe(WireShape s, StringBuilder text, HashSet<Type> seen)
        {
            text.Append(NameOf(s.Type)).Append(':').Append(s.Kind).Append(';');
            if (s.Kind == WireKind.Polymorphic)
            {
                foreach (Type t in s.Allowed)
                {
                    text.Append('|');
                    Describe(ExactClass(t), text, seen);
                }
            }

            if (!seen.Add(s.Type))
            {
                return;
            }

            if (s.Key != null)
            {
                Describe(s.Key, text, seen);
            }

            if (s.Element != null)
            {
                Describe(s.Element, text, seen);
            }

            foreach (WireField f in s.Fields)
            {
                text.Append(f.Field.Name).Append(f.Sent ? '=' : '-');
                if (f.Sent)
                {
                    Describe(f.Shape, text, seen);
                }
            }

            text.Append('.');
        }

        /// <summary>
        /// The name a type travels by: its full name, with generic arguments
        /// spelled the same way (no assembly versions), so it is the same on
        /// every machine that runs the same code.
        /// </summary>
        public static string NameOf(Type type)
        {
            if (type == null)
            {
                return "null";
            }

            if (type.IsArray)
            {
                return NameOf(type.GetElementType()) + "[]";
            }

            if (!type.IsGenericType || type.IsGenericTypeDefinition)
            {
                return type.FullName ?? type.Name;
            }

            var name = new StringBuilder(type.GetGenericTypeDefinition().FullName);
            name.Append('[');
            Type[] args = type.GetGenericArguments();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0)
                {
                    name.Append(',');
                }

                name.Append(NameOf(args[i]));
            }

            return name.Append(']').ToString();
        }

        // ---- building ----

        void Build()
        {
            lock (m_Lock)
            {
                if (m_Shapes != null)
                {
                    return;
                }

                m_Shapes = new Dictionary<Type, WireShape>();
                m_Exact.Clear();
                m_Restoring.Clear();

                // Trusted: the assemblies added whole, and those of commands registered one by one.
                m_Trusted.Clear();
                m_Trusted.UnionWith(m_Scanned);
                foreach (Type t in m_Registered)
                {
                    m_Trusted.Add(t.Assembly);
                }

                var concrete = new HashSet<Type>();
                foreach (Assembly a in m_Trusted)
                {
                    foreach (Type t in TypesOf(a))
                    {
                        if (IsConcrete(t) && !t.IsGenericType)
                        {
                            concrete.Add(t);
                        }
                    }
                }

                m_Concrete = new List<Type>(concrete);
                m_Concrete.Sort((x, y) => string.CompareOrdinal(NameOf(x), NameOf(y)));

                // Commands: the concrete classes implementing the root in the assemblies
                // added whole, and the registered ones (not their assemblies' others).
                var roots = new Dictionary<string, Type>(StringComparer.Ordinal);
                foreach (Type t in m_Concrete)
                {
                    if (t.IsClass && m_Root.IsAssignableFrom(t) && (m_Registered.Contains(t) || m_Scanned.Contains(t.Assembly)))
                    {
                        roots[NameOf(t)] = t;
                    }
                }

                m_RootsByName = roots;
                try
                {
                    m_RootShape = Get(m_Root);
                    foreach (Type t in roots.Values)
                    {
                        ExactClass(t);
                    }
                }
                catch
                {
                    m_Shapes = null;
                    throw;
                }
            }
        }

        readonly HashSet<Assembly> m_Scanned = new HashSet<Assembly>();

        static IEnumerable<Type> TypesOf(Assembly a)
        {
            try
            {
                return a.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                var list = new List<Type>();
                foreach (Type t in e.Types)
                {
                    if (t != null)
                    {
                        list.Add(t);
                    }
                }

                return list;
            }
        }

        static bool IsConcrete(Type t) => !t.IsAbstract && !t.IsInterface && !t.ContainsGenericParameters && (t.IsClass || t.IsValueType);

        WireShape Get(Type type)
        {
            if (m_Shapes.TryGetValue(type, out WireShape shape))
            {
                return shape;
            }

            shape = new WireShape { Type = type };
            m_Shapes[type] = shape; // before the fields, for types that reach themselves
            Fill(shape);
            return shape;
        }

        void Unsupported(WireShape s, string reason)
        {
            s.Kind = WireKind.Unsupported;
            s.Reason = reason;
            s.m_Fields.Clear();
            s.m_Allowed.Clear();
            s.Element = s.Key = null;
            s.MinBytes = 0;
        }

        void Fill(WireShape s)
        {
            Type t = s.Type;
            s.MinBytes = 1;
            if (t.IsByRef || t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr) || t.ContainsGenericParameters)
            {
                Unsupported(s, "a pointer or open type");
                return;
            }

            if (t.IsEnum)
            {
                s.Kind = WireKind.Enum;
                s.Element = Get(Enum.GetUnderlyingType(t));
                s.MinBytes = s.Element.MinBytes;
                return;
            }

            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: s.Kind = WireKind.Bool; return;
                case TypeCode.SByte: s.Kind = WireKind.SByte; return;
                case TypeCode.Byte: s.Kind = WireKind.Byte; return;
                case TypeCode.Int16: s.Kind = WireKind.Int16; return;
                case TypeCode.UInt16: s.Kind = WireKind.UInt16; s.MinBytes = 2; return;
                case TypeCode.Char: s.Kind = WireKind.Char; s.MinBytes = 2; return;
                case TypeCode.Int32: s.Kind = WireKind.Int32; return;
                case TypeCode.UInt32: s.Kind = WireKind.UInt32; return;
                case TypeCode.Int64: s.Kind = WireKind.Int64; return;
                case TypeCode.UInt64: s.Kind = WireKind.UInt64; return;
                case TypeCode.Single: s.Kind = WireKind.Single; s.MinBytes = 4; return;
                case TypeCode.Double: s.Kind = WireKind.Double; s.MinBytes = 8; return;
                case TypeCode.Decimal: s.Kind = WireKind.Decimal; s.MinBytes = 16; return;
                case TypeCode.String: s.Kind = WireKind.String; return;
                case TypeCode.DateTime: break; // a struct of one ulong: the general rule below
            }

            if (t.IsArray)
            {
                if (t.GetArrayRank() != 1)
                {
                    Unsupported(s, "a multi-dimensional array");
                    return;
                }

                Collection(s, WireKind.Array, t.GetElementType());
                return;
            }

            if (t.IsGenericType)
            {
                Type def = t.GetGenericTypeDefinition();
                Type[] args = t.GetGenericArguments();
                if (def == typeof(Nullable<>))
                {
                    s.Kind = WireKind.Nullable;
                    s.Element = Get(args[0]);
                    if (s.Element.Kind == WireKind.Unsupported)
                    {
                        Unsupported(s, "a nullable of " + s.Element.Reason);
                    }

                    return;
                }

                if (def == typeof(List<>))
                {
                    Collection(s, WireKind.List, args[0]);
                    return;
                }

                if (def == typeof(HashSet<>))
                {
                    Collection(s, WireKind.HashSet, args[0]);
                    return;
                }

                if (def == typeof(Dictionary<,>) || def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                {
                    s.Kind = def == typeof(Dictionary<,>) ? WireKind.Dictionary : WireKind.Map;
                    s.Key = Get(args[0]);
                    s.Element = Get(args[1]);
                    if (s.Key.Kind == WireKind.Unsupported || s.Element.Kind == WireKind.Unsupported)
                    {
                        Unsupported(s, "a dictionary of " + (s.Key.Reason ?? s.Element.Reason));
                    }

                    return;
                }

                if (def == typeof(IEnumerable<>) || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>)
                    || def == typeof(IList<>) || def == typeof(ICollection<>))
                {
                    Collection(s, WireKind.Sequence, args[0]);
                    return;
                }
            }

            if (t.IsValueType)
            {
                if (!IsTrustedStruct(t))
                {
                    Unsupported(s, $"{NameOf(t)}, a struct from {t.Assembly.GetName().Name}");
                    return;
                }

                s.Kind = WireKind.Struct;
                Fields(s);
                return;
            }

            if (typeof(Delegate).IsAssignableFrom(t))
            {
                Unsupported(s, "a delegate");
                return;
            }

            if (!t.IsInterface && !m_Trusted.Contains(t.Assembly))
            {
                Unsupported(s, $"{NameOf(t)}, a class from {t.Assembly.GetName().Name}");
                return;
            }

            if (t.IsInterface && !m_Trusted.Contains(t.Assembly) && t != m_Root)
            {
                Unsupported(s, $"{NameOf(t)}, an interface from {t.Assembly.GetName().Name}");
                return;
            }

            if (t.IsClass && !t.IsAbstract && (t.IsSealed || !HasSubclass(t)))
            {
                if (!BaseIsTrusted(t))
                {
                    Unsupported(s, $"{NameOf(t)} derives from a class outside the game");
                    return;
                }

                if (HasFinalizer(t))
                {
                    Unsupported(s, $"{NameOf(t)} has a finalizer, which would run on an object no constructor made");
                    return;
                }

                s.Kind = WireKind.Class;
                Fields(s);
                return;
            }

            // Interface, abstract class, or class with subclasses: the concrete type travels by name.
            s.Kind = WireKind.Polymorphic;
            foreach (Type c in m_Concrete)
            {
                if (t.IsAssignableFrom(c) && !c.IsValueType && BaseIsTrusted(c) && !HasFinalizer(c) && !typeof(Delegate).IsAssignableFrom(c)
                    && (t != m_Root || m_RootsByName.ContainsKey(NameOf(c))))
                {
                    s.m_Allowed.Add(c);
                }
            }

            foreach (Type c in s.m_Allowed)
            {
                ExactClass(c);
            }

            if (s.m_Allowed.Count == 0)
            {
                Unsupported(s, $"{NameOf(t)}, with no known implementation");
            }
        }

        readonly Dictionary<Type, WireShape> m_Exact = new Dictionary<Type, WireShape>();

        /// <summary>
        /// The field layout of a concrete class, whether or not it has
        /// subclasses (<see cref="ShapeOf"/> gives a class with subclasses as
        /// polymorphic, the way a field declared with it travels).
        /// </summary>
        public WireShape LayoutOf(Type concreteClass)
        {
            lock (m_Lock)
            {
                Build();
                return ExactClass(concreteClass);
            }
        }

        internal WireShape ExactClass(Type c)
        {
            WireShape s = Get(c);
            if (s.Kind != WireKind.Polymorphic)
            {
                return s; // a plain class, or unsupported
            }

            lock (m_Lock)
            {
                if (m_Exact.TryGetValue(c, out WireShape e))
                {
                    return e;
                }

                e = new WireShape { Type = c, Kind = WireKind.Class, MinBytes = 1 };
                m_Exact[c] = e;
                Fields(e);
                return e;
            }
        }

        bool HasSubclass(Type t)
        {
            foreach (Type c in m_Concrete)
            {
                if (c != t && t.IsAssignableFrom(c))
                {
                    return true;
                }
            }

            return false;
        }

        static bool HasFinalizer(Type t)
        {
            for (Type c = t; c != null && c != typeof(object); c = c.BaseType)
            {
                if (c.GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null) != null)
                {
                    return true;
                }
            }

            return false;
        }

        bool BaseIsTrusted(Type t)
        {
            for (Type b = t.BaseType; b != null && b != typeof(object); b = b.BaseType)
            {
                if (!m_Trusted.Contains(b.Assembly))
                {
                    return false;
                }
            }

            return true;
        }

        bool IsTrustedStruct(Type t)
        {
            if (m_Trusted.Contains(t.Assembly))
            {
                return true;
            }

            string assembly = t.Assembly.GetName().Name;
            if (assembly == "Unity.Mathematics")
            {
                return true;
            }

            if (t.IsGenericType)
            {
                Type def = t.GetGenericTypeDefinition();
                if (def == typeof(KeyValuePair<,>) || def.FullName.StartsWith("System.ValueTuple`", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return t == typeof(DateTime) || t == typeof(TimeSpan) || t == typeof(Guid) || s_MathStructs.Contains(t.FullName ?? "");
        }

        /// <summary>Plain vectors and matrices outside Unity.Mathematics (OSM import uses System.Numerics); their fields are all numbers.</summary>
        static readonly HashSet<string> s_MathStructs = new HashSet<string>(StringComparer.Ordinal)
        {
            "System.Numerics.Vector2", "System.Numerics.Vector3", "System.Numerics.Vector4", "System.Numerics.Quaternion",
            "System.Numerics.Matrix3x2", "System.Numerics.Matrix4x4", "System.Numerics.Plane",
            "UnityEngine.Vector2", "UnityEngine.Vector3", "UnityEngine.Vector4", "UnityEngine.Vector2Int", "UnityEngine.Vector3Int",
            "UnityEngine.Quaternion", "UnityEngine.Color", "UnityEngine.Color32", "UnityEngine.Matrix4x4", "UnityEngine.Rect", "UnityEngine.Bounds",
        };

        void Collection(WireShape s, WireKind kind, Type element)
        {
            s.Kind = kind;
            s.Element = Get(element);
            if (s.Element.Kind == WireKind.Unsupported)
            {
                Unsupported(s, "a collection of " + s.Element.Reason);
            }
        }

        void Fields(WireShape s)
        {
            int min = 0;
            var chain = new List<Type>();
            for (Type c = s.Type; c != null && c != typeof(object) && c != typeof(ValueType); c = c.BaseType)
            {
                chain.Add(c);
            }

            chain.Reverse(); // base class fields first
            foreach (Type c in chain)
            {
                FieldInfo[] declared = c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                Array.Sort(declared, (a, b) => string.CompareOrdinal(a.Name, b.Name));
                foreach (FieldInfo f in declared)
                {
                    var wf = new WireField { Field = f, Name = DisplayName(f) };
                    wf.SkipReason = SkipReason(s.Type, f);
                    if (wf.SkipReason == null)
                    {
                        wf.Shape = Get(f.FieldType);
                        if (wf.Shape.Kind == WireKind.Unsupported)
                        {
                            wf.SkipReason = "unsupported: " + wf.Shape.Reason;
                        }
                    }

                    wf.Sent = wf.SkipReason == null;
                    if (wf.Sent)
                    {
                        min += wf.Shape.MinBytes;
                        wf.Finite = m_Root.IsAssignableFrom(s.Type) && !Marked(f, typeof(AllowNonFiniteAttribute)) && IsNumbers(f.FieldType, 0);
                    }

                    s.m_Fields.Add(wf);
                }
            }

            if (s.Kind == WireKind.Struct)
            {
                s.MinBytes = min;
            }
        }

        string SkipReason(Type owner, FieldInfo f)
        {
            if (f.IsNotSerialized || f.IsDefined(typeof(NotSentAttribute), false))
            {
                return "marked not sent";
            }

            if (Marked(f, typeof(RulesOnlyAttribute)))
            {
                return "the rules' only (a peer's copy has its peer value)";
            }

            PropertyInfo property = BackedProperty(f);
            if (property != null)
            {
                if (property.IsDefined(typeof(NotSentAttribute), true))
                {
                    return "marked not sent";
                }

                MethodInfo setter = property.GetSetMethod(true);
                if (setter != null && !setter.IsPublic)
                {
                    return "a result (its setter is not public)";
                }
            }

            if (Mentions(f.FieldType, 0))
            {
                return "holds a skipped type";
            }

            return m_SkipField(owner, f);
        }

        bool Mentions(Type t, int depth)
        {
            if (depth > 8)
            {
                return false;
            }

            if (m_SkipType(t))
            {
                return true;
            }

            if (t.IsArray)
            {
                return Mentions(t.GetElementType(), depth + 1);
            }

            if (t.IsGenericType)
            {
                foreach (Type a in t.GetGenericArguments())
                {
                    if (Mentions(a, depth + 1))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Whether a field, or the auto-property it backs, carries <paramref name="attribute"/>.</summary>
        internal static bool Marked(FieldInfo f, Type attribute) =>
            f.IsDefined(attribute, false) || (BackedProperty(f)?.IsDefined(attribute, true) ?? false);

        /// <summary>The <see cref="RulesOnlyAttribute"/> of a field or of the auto-property it backs, or null.</summary>
        internal static RulesOnlyAttribute RulesOnlyOf(FieldInfo f) =>
            (RulesOnlyAttribute)(f.GetCustomAttribute(typeof(RulesOnlyAttribute), false)
                ?? BackedProperty(f)?.GetCustomAttribute(typeof(RulesOnlyAttribute), true));

        /// <summary>
        /// Whether a type holds only numbers that must be finite: float or
        /// double, a struct whose fields are all such (a vector, a matrix, a
        /// point of doubles), or an array, list or nullable of these.
        /// </summary>
        internal static bool IsNumbers(Type t, int depth)
        {
            if (depth > 6)
            {
                return false;
            }

            if (t == typeof(float) || t == typeof(double))
            {
                return true;
            }

            if (t.IsArray)
            {
                return t.GetArrayRank() == 1 && IsNumbers(t.GetElementType(), depth + 1);
            }

            if (t.IsGenericType)
            {
                Type[] args = t.GetGenericArguments();
                Type def = t.GetGenericTypeDefinition();
                bool sequence = def == typeof(Nullable<>) || def == typeof(List<>) || def == typeof(IReadOnlyList<>)
                    || def == typeof(IList<>) || def == typeof(IEnumerable<>) || def == typeof(IReadOnlyCollection<>) || def == typeof(ICollection<>);
                return sequence && args.Length == 1 && IsNumbers(args[0], depth + 1);
            }

            if (!t.IsValueType || t.IsPrimitive || t.IsEnum)
            {
                return false;
            }

            FieldInfo[] fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (fields.Length == 0)
            {
                return false;
            }

            foreach (FieldInfo f in fields)
            {
                if (!IsNumbers(f.FieldType, depth + 1))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether a value of a type <see cref="IsNumbers"/> accepts holds no NaN or infinity (null is fine).</summary>
        internal static bool AllFinite(object v, int depth = 0)
        {
            switch (v)
            {
                case null: return true;
                case float f: return !float.IsNaN(f) && !float.IsInfinity(f);
                case double d: return !double.IsNaN(d) && !double.IsInfinity(d);
                case System.Collections.IEnumerable items:
                    foreach (object item in items)
                    {
                        if (!AllFinite(item, depth + 1)) return false;
                    }

                    return true;
            }

            Type t = v.GetType();
            if (depth > 6 || !t.IsValueType || t.IsPrimitive || t.IsEnum)
            {
                return true;
            }

            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!AllFinite(f.GetValue(v), depth + 1)) return false;
            }

            return true;
        }

        /// <summary>The auto-property a compiler-generated backing field (&lt;Name&gt;k__BackingField) stores, or null.</summary>
        internal static PropertyInfo BackedProperty(FieldInfo f)
        {
            string n = f.Name;
            if (n.Length < 3 || n[0] != '<')
            {
                return null;
            }

            int end = n.IndexOf('>');
            if (end <= 1 || !n.EndsWith("k__BackingField", StringComparison.Ordinal))
            {
                return null;
            }

            return f.DeclaringType.GetProperty(n.Substring(1, end - 1),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        }

        static string DisplayName(FieldInfo f)
        {
            PropertyInfo p = BackedProperty(f);
            return p != null ? p.Name : f.Name;
        }

        /// <summary>A new object of a whitelisted type, with no constructor run.</summary>
        internal static object Blank(Type t) => RuntimeHelpers.GetUninitializedObject(t);

        // ---- the fields that do not travel ----

        sealed class Restoring
        {
            public readonly List<KeyValuePair<FieldInfo, object>> Values = new List<KeyValuePair<FieldInfo, object>>();
            public readonly List<FieldInfo> FreshCollections = new List<FieldInfo>();
        }

        readonly Dictionary<WireShape, Restoring> m_Restoring = new Dictionary<WireShape, Restoring>();

        /// <summary>
        /// Gives a decoded object's fields that do not travel the values its
        /// field initializers give (a result's "-1", the issuer's default, an
        /// empty list of entities), as a constructor would have: read once per
        /// type from an object built by its constructor with default
        /// arguments. Only plain values (numbers, enums, strings) are copied;
        /// a List, Dictionary or HashSet the initializer made is a new empty one.
        /// When no constructor runs with default arguments, those fields keep
        /// their type's default and the collections are new empty ones.
        /// </summary>
        internal void Restore(WireShape layout, object obj)
        {
            Restoring r;
            lock (m_Lock)
            {
                if (!m_Restoring.TryGetValue(layout, out r))
                {
                    r = Prepare(layout);
                    m_Restoring[layout] = r;
                }
            }

            foreach (KeyValuePair<FieldInfo, object> v in r.Values)
            {
                v.Key.SetValue(obj, v.Value);
            }

            foreach (FieldInfo f in r.FreshCollections)
            {
                f.SetValue(obj, Activator.CreateInstance(f.FieldType));
            }
        }

        static Restoring Prepare(WireShape layout)
        {
            var r = new Restoring();
            object prototype = null;
            bool any = false;
            foreach (WireField f in layout.Fields)
            {
                any |= !f.Sent;
            }

            if (!any)
            {
                return r;
            }

            prototype = Construct(layout.Type);
            foreach (WireField f in layout.Fields)
            {
                if (f.Sent)
                {
                    continue;
                }

                Type t = f.Field.FieldType;
                RulesOnlyAttribute rulesOnly = RulesOnlyOf(f.Field);
                if (rulesOnly != null)
                {
                    // Never what a constructor gives (it may read this machine's editor flag): the peer value, or the default.
                    if (rulesOnly.PeerValue != null)
                    {
                        r.Values.Add(new KeyValuePair<FieldInfo, object>(f.Field, PeerValueAs(t, rulesOnly.PeerValue)));
                    }

                    continue;
                }

                if (IsFreshCollection(t))
                {
                    if (prototype == null || f.Field.GetValue(prototype) != null)
                    {
                        r.FreshCollections.Add(f.Field);
                    }

                    continue;
                }

                if (prototype == null)
                {
                    continue;
                }

                object v = f.Field.GetValue(prototype);
                if (v != null && IsPlain(v.GetType()) && !v.Equals(t.IsValueType ? Activator.CreateInstance(t) : null))
                {
                    r.Values.Add(new KeyValuePair<FieldInfo, object>(f.Field, v));
                }
            }

            return r;
        }

        static bool IsFreshCollection(Type t)
        {
            if (!t.IsGenericType || t.IsInterface)
            {
                return false;
            }

            Type def = t.GetGenericTypeDefinition();
            return def == typeof(List<>) || def == typeof(Dictionary<,>) || def == typeof(HashSet<>);
        }

        static bool IsPlain(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal);

        static object PeerValueAs(Type fieldType, object value)
        {
            Type plain = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
            if (plain.IsInstanceOfType(value))
            {
                return value;
            }

            return plain.IsEnum
                ? Enum.ToObject(plain, value)
                : Convert.ChangeType(value, plain, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>An object made by its type's constructor with default arguments (fewest parameters first), or null when none runs.</summary>
        static object Construct(Type type)
        {
            ConstructorInfo[] constructors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Array.Sort(constructors, (a, b) =>
            {
                int c = a.GetParameters().Length.CompareTo(b.GetParameters().Length);
                return c != 0 ? c : string.CompareOrdinal(a.ToString(), b.ToString());
            });

            foreach (ConstructorInfo ctor in constructors)
            {
                ParameterInfo[] ps = ctor.GetParameters();
                var args = new object[ps.Length];
                bool usable = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    Type pt = ps[i].ParameterType;
                    if (pt.IsByRef || pt.IsPointer)
                    {
                        usable = false;
                        break;
                    }

                    object given = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                    if (given == null || given is DBNull || given is Missing)
                    {
                        args[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                    }
                    else
                    {
                        Type plain = Nullable.GetUnderlyingType(pt) ?? pt;
                        args[i] = plain.IsEnum && !(given is Enum) ? Enum.ToObject(plain, given) : given;
                    }
                }

                if (!usable)
                {
                    continue;
                }

                try
                {
                    return ctor.Invoke(args);
                }
                catch (Exception)
                {
                    // Refuses default arguments (a null it needs): try the next one.
                }
            }

            return null;
        }
    }
}
