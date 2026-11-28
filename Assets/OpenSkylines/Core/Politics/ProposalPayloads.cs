using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// A proposal's <see cref="Proposal.Payload"/> that saved games keep: what
    /// the requester carries out once the proposal is enacted (the player's
    /// command, as its approved copy). Politics writes it with the proposal
    /// and reads it back with the reader registered for <see cref="PayloadId"/>
    /// (<see cref="ProposalPayloadReaderAttribute"/> or <see cref="ProposalPayloads.Register"/>).
    /// A payload that is not one of these is not saved: after a load the
    /// proposal is carried out from its <see cref="Proposal.Effect"/>, if any.
    /// </summary>
    public interface IProposalPayload
    {
        /// <summary>Unique, stable name of the payload's layout ("transport.line"); never changes.</summary>
        string PayloadId { get; }

        /// <summary>Writes what the registered reader reads back. Bump the id's layout by reading old bytes in the reader, or use a new id.</summary>
        void WritePayload(BinaryWriter o);
    }

    /// <summary>
    /// Marks a static method <c>object Name(BinaryReader)</c> as the reader of
    /// the payloads saved under <see cref="PayloadId"/>. Found in every loaded
    /// assembly that references this one, so C# mods can add their own.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class ProposalPayloadReaderAttribute : Attribute
    {
        public readonly string PayloadId;

        public ProposalPayloadReaderAttribute(string payloadId) => PayloadId = payloadId;
    }

    /// <summary>The readers of saved proposal payloads, by id.</summary>
    public static class ProposalPayloads
    {
        static Dictionary<string, Func<BinaryReader, object>> s_Discovered;
        static readonly Dictionary<string, Func<BinaryReader, object>> s_Registered = new Dictionary<string, Func<BinaryReader, object>>();

        /// <summary>Adds (or replaces) the reader of an id until the handle is disposed. For mods that build payloads at run time, and tests.</summary>
        public static IDisposable Register(string payloadId, Func<BinaryReader, object> reader)
        {
            if (payloadId == null) throw new ArgumentNullException(nameof(payloadId));
            s_Registered[payloadId] = reader ?? throw new ArgumentNullException(nameof(reader));
            return new Handle(() => s_Registered.Remove(payloadId));
        }

        /// <summary>The reader of an id, or null when nothing loaded knows it (a mod was removed).</summary>
        public static Func<BinaryReader, object> Reader(string payloadId)
        {
            if (payloadId == null) return null;
            if (s_Registered.TryGetValue(payloadId, out Func<BinaryReader, object> reader)) return reader;
            s_Discovered ??= Discover();
            return s_Discovered.TryGetValue(payloadId, out reader) ? reader : null;
        }

        /// <summary>Writes a payload: its id, then its bytes with their length (so an unknown id can be passed over).</summary>
        internal static void Write(BinaryWriter o, IProposalPayload payload)
        {
            using var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                payload.WritePayload(w);
            }

            o.Write(payload.PayloadId ?? string.Empty);
            o.Write((int)bytes.Length);
            o.Write(bytes.GetBuffer(), 0, (int)bytes.Length);
        }

        /// <summary>Reads what <see cref="Write"/> wrote; null, with <paramref name="warning"/> set, when no reader knows the id or it fails.</summary>
        internal static object Read(BinaryReader i, out string warning)
        {
            string id = i.ReadString();
            byte[] bytes = i.ReadBytes(i.ReadInt32());
            warning = null;
            Func<BinaryReader, object> reader = Reader(id);
            if (reader == null)
            {
                warning = $"A proposal's saved decision '{id}' is not known to this game (a package that was removed?); it is carried out from its effect, if it has one.";
                return null;
            }

            try
            {
                using var r = new Saving.BoundedBinaryReader(new MemoryStream(bytes));
                return reader(r);
            }
            catch (Exception e)
            {
                // A reader that fails (a mod changed its layout) costs only this payload, not the save.
                Exception cause = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                warning = $"A proposal's saved decision '{id}' could not be read ({cause.Message}); it is carried out from its effect, if it has one.";
                return null;
            }
        }

        static Dictionary<string, Func<BinaryReader, object>> Discover()
        {
            var found = new Dictionary<string, Func<BinaryReader, object>>();
            string core = typeof(IProposalPayload).Assembly.GetName().Name;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != core && assembly.GetReferencedAssemblies().All(a => a.Name != core))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                {
                    foreach (MethodInfo m in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        var a = m.GetCustomAttribute<ProposalPayloadReaderAttribute>();
                        ParameterInfo[] parameters = m.GetParameters();
                        if (a?.PayloadId == null || parameters.Length != 1 || parameters[0].ParameterType != typeof(BinaryReader) || m.ReturnType == typeof(void))
                        {
                            continue;
                        }

                        MethodInfo method = m;
                        found[a.PayloadId] = r => method.Invoke(null, new object[] { r });
                    }
                }
            }

            return found;
        }

        sealed class Handle : IDisposable
        {
            Action m_Dispose;
            public Handle(Action dispose) => m_Dispose = dispose;

            public void Dispose()
            {
                m_Dispose?.Invoke();
                m_Dispose = null;
            }
        }
    }
}
