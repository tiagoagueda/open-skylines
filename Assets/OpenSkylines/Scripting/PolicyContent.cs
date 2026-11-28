using System;
using System.Collections.Generic;
using Lua;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The policies of a game (issue #318): the built-in ones (<see cref="PolicyDefaults"/>)
    /// and those the loaded packages declare (manifest key <c>policies</c>), in load order, a
    /// later one replacing an earlier one with the same id. Policy files are data: they run
    /// once, when loaded, and keep no functions. Format in docs/POLITICS.md, "Policies".
    /// </summary>
    public static class PolicyContent
    {
        /// <summary>The catalogue for a game; a broken file is left out and reported in <paramref name="errors"/>.</summary>
        public static PolicyCatalog Load(IEnumerable<ModPackage> loadOrder, List<string> errors)
        {
            PolicyCatalog catalog = PolicyCatalog.WithDefaults();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in package.Manifest.Policies)
                {
                    try
                    {
                        foreach (PolicyDefinition d in FromSource(package.Id, package.ReadText(path), path)) catalog.Add(d);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException)
                    {
                        errors?.Add(e.Message);
                    }
                }
            }

            return catalog;
        }

        /// <summary>Runs a policy file and reads the <c>policies</c> list of the table it returns.</summary>
        public static List<PolicyDefinition> FromSource(string packageId, string source, string chunkName)
        {
            using var sandbox = new LuaSandbox(packageId);
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName); // no commands while content is read (#509)
            if (returned.Length == 0 || !returned[0].TryRead(out LuaTable table))
            {
                throw new ScriptException($"{packageId}: {chunkName} must return a table");
            }

            string where = $"{packageId}: {chunkName}";
            try
            {
                DataTable root = LuaData.ToTable(table, where);
                foreach (string key in root.Keys)
                {
                    if (key != "policies") throw root.Error($"unknown key '{key}' (a policy file returns {{ policies = {{ ... }} }})");
                }

                return PolicyReader.ReadAll(root.List("policies"), packageId);
            }
            catch (GovernanceException e)
            {
                throw new ScriptException(e.Message, e);
            }
        }
    }
}
