using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Government hierarchies the loaded packages declare (manifest key
    /// <c>governance</c>), by full id (<c>core.rules-portugal/portugal</c>).
    /// Rulesets name one with <c>governance = "..."</c>, or give one inline.
    /// Governance scripts are data: they run once, when loaded, and keep no
    /// functions.
    /// </summary>
    public static class GovernanceCatalog
    {
        static readonly SortedDictionary<string, GovernanceDefinition> s_Loaded = new SortedDictionary<string, GovernanceDefinition>(StringComparer.Ordinal);

        public static IEnumerable<GovernanceDefinition> All => s_Loaded.Values;

        public static GovernanceDefinition Find(string fullId) => fullId != null && s_Loaded.TryGetValue(fullId, out GovernanceDefinition d) ? d : null;

        /// <summary>Loads every hierarchy one package declares. A later load of the same id replaces the earlier one.</summary>
        public static void LoadPackage(ModPackage package, List<string> errors = null)
        {
            foreach (string path in package.Manifest.Governance)
            {
                try
                {
                    GovernanceDefinition d = FromSource(package.Id, package.ReadText(path), path);
                    s_Loaded[d.Id] = d;
                }
                catch (Exception e) when (e is ScriptException || e is ModException)
                {
                    if (errors == null)
                    {
                        throw;
                    }

                    errors.Add(e.Message);
                }
            }
        }

        /// <summary>Runs a governance script and reads the table it returns.</summary>
        public static GovernanceDefinition FromSource(string packageId, string source, string chunkName)
        {
            using var sandbox = new LuaSandbox(packageId);
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName); // no commands while content is read (#509)
            if (returned.Length == 0 || !returned[0].TryRead(out LuaTable table))
            {
                throw new ScriptException($"{packageId}: {chunkName} must return a table");
            }

            return FromTable(table, packageId, $"{packageId}: {chunkName}");
        }

        /// <summary>Reads a hierarchy from a Lua table (a governance file, or a ruleset's inline <c>governance</c>).</summary>
        public static GovernanceDefinition FromTable(LuaTable table, string packageId, string where)
        {
            try
            {
                return GovernanceReader.Read(LuaData.ToTable(table, where), packageId);
            }
            catch (GovernanceException e)
            {
                throw new ScriptException(e.Message, e);
            }
        }

        /// <summary>
        /// The hierarchy a ruleset names: a full id, or an id inside the
        /// ruleset's own package. Without a name, the generic one when
        /// loaded, else the built-in minimal one (mayor does everything).
        /// </summary>
        public static GovernanceDefinition Resolve(string reference, string packageId, string where)
        {
            if (string.IsNullOrEmpty(reference))
            {
                return Find(GovernanceDefaults.GenericId) ?? GovernanceDefaults.Minimal();
            }

            string full = reference.Contains("/") ? reference : packageId + "/" + reference;
            GovernanceDefinition d = Find(full);
            if (d == null)
            {
                string have = s_Loaded.Count == 0 ? "none" : string.Join(", ", s_Loaded.Keys);
                throw new ScriptException($"{where}: governance '{full}' is not loaded (loaded: {have}); list its file under 'governance' in the package manifest");
            }

            return d;
        }

        public static void Clear() => s_Loaded.Clear();

        /// <summary>
        /// Keeps the loaded hierarchies as they are now and puts them back when
        /// the handle is disposed: for reading a package's rulesets to check
        /// them (#409, <c>LuaContentVerification</c>) without changing the game's.
        /// </summary>
        public static System.IDisposable Isolate()
        {
            var kept = new List<KeyValuePair<string, GovernanceDefinition>>(s_Loaded);
            return new Restore(() =>
            {
                s_Loaded.Clear();
                foreach (KeyValuePair<string, GovernanceDefinition> kv in kept) s_Loaded[kv.Key] = kv.Value;
            });
        }

        sealed class Restore : System.IDisposable
        {
            readonly System.Action m_Then;

            public Restore(System.Action then) => m_Then = then;

            public void Dispose() => m_Then();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }
}
