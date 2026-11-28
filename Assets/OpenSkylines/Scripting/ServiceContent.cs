using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Core;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Loads public service categories and types from the <c>services</c>
    /// files packages list in their manifest (<c>services = ["services/health.lua"]</c>),
    /// in load order, into a fresh <see cref="ServiceRegistry"/>. Each file runs
    /// in its own sandbox and returns a table (format in <see cref="ServiceContentReader"/>).
    /// See docs/design/SERVICES.md.
    /// </summary>
    public static class ServiceContent
    {
        public const string ManifestKey = "services";

        public static ServiceRegistry LoadRegistry(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var registry = new ServiceRegistry();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in EconomyContent.Files(package.Manifest, ManifestKey))
                {
                    try
                    {
                        AddSource(registry, package.Id, package.ReadText(path), path, clock);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException || e is ServiceContentReader.ContentException)
                    {
                        if (errors == null) throw;
                        errors.Add(e.Message);
                    }
                }
            }

            return registry;
        }

        /// <summary>Runs one content file and adds what it returns.</summary>
        public static void AddSource(ServiceRegistry registry, string packageId, string source, string chunkName, in SimClock clock)
        {
            using var sandbox = new LuaSandbox(packageId);
            sandbox.Enter(clock);
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName); // no commands while content is read (#509)
            if (returned.Length == 0 || !(EconomyContent.ToTree(returned[0], 0) is IDictionary<string, object> root))
            {
                throw new ScriptException($"{packageId}: {chunkName} must return a table");
            }

            ServiceContentReader.Read(registry, root, $"{packageId}: {chunkName}", packageId);
        }
    }
}
