using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Core;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Loads utility line and facility types (issue #78) from the
    /// <c>utilities</c> files packages list in their manifest
    /// (<c>utilities = ["utilities/power.lua"]</c>), in load order, into a
    /// <see cref="UtilityTypeSet"/> for <see cref="UtilityCatalog.Use"/>. Each
    /// file runs in its own sandbox and returns a table (format in
    /// <see cref="UtilityContentReader"/>); a broken file adds nothing. The
    /// base game's types are in <c>core.utilities</c>. See
    /// docs/design/NETWORKS.md "Utility types as package data".
    /// </summary>
    public static class UtilityContent
    {
        public const string ManifestKey = "utilities";

        public static UtilityTypeSet Load(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var set = new UtilityTypeSet();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in EconomyContent.Files(package.Manifest, ManifestKey))
                {
                    try
                    {
                        AddSource(set, package.Id, package.ReadText(path), path, clock);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException || e is UtilityContentReader.ContentException)
                    {
                        if (errors == null) throw;
                        errors.Add(e.Message);
                    }
                }
            }

            return set;
        }

        /// <summary>Runs one content file and adds what it returns.</summary>
        public static void AddSource(UtilityTypeSet set, string packageId, string source, string chunkName, in SimClock clock)
        {
            using var sandbox = new LuaSandbox(packageId);
            sandbox.Enter(clock);
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName); // no commands while content is read (#509)
            if (returned.Length == 0 || !(EconomyContent.ToTree(returned[0], 0) is IDictionary<string, object> root))
            {
                throw new ScriptException($"{packageId}: {chunkName} must return a table");
            }

            UtilityContentReader.Read(set, root, $"{packageId}: {chunkName}");
        }
    }
}
