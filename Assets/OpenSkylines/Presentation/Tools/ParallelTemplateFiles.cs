using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Networks.Parallel;
using UnityEngine;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// The player's saved parallel templates: one JSON file each in
    /// <c>&lt;persistent data&gt;/ParallelTemplates</c>, read when the game
    /// starts and written when a template is saved. A file can be copied to
    /// another computer or shared; the format is in docs/PARALLEL.md.
    /// </summary>
    public static class ParallelTemplateFiles
    {
        public static string Folder => Path.Combine(Application.persistentDataPath, "ParallelTemplates");

        /// <summary>Problems met reading the folder, one line each, for the console.</summary>
        public static readonly List<string> Problems = new List<string>();

        static bool s_Loaded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Loaded = false;
            Problems.Clear();
        }

        /// <summary>Reads every saved template once (again with <paramref name="force"/>), registering those that read.</summary>
        public static void LoadAll(bool force = false)
        {
            if (s_Loaded && !force)
            {
                return;
            }

            s_Loaded = true;
            Problems.Clear();
            if (!Directory.Exists(Folder))
            {
                return;
            }

            string[] files = Directory.GetFiles(Folder, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string file in files)
            {
                try
                {
                    ParallelTemplate t = ParallelTemplate.FromJson(File.ReadAllText(file));
                    if (t.IsBuiltIn)
                    {
                        t.Id = ParallelTemplate.UserIdFor(t.Name);
                    }

                    string refused = ParallelTemplates.Register(t);
                    if (refused != null)
                    {
                        Problems.Add($"{Path.GetFileName(file)}: {refused}");
                    }
                }
                catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException)
                {
                    Problems.Add($"{Path.GetFileName(file)}: {e.Message}");
                }
            }
        }

        /// <summary>
        /// Saves a template as the player's own: a built-in one gets a user id
        /// from its name. Registers it and returns the id, or throws with the reason.
        /// </summary>
        public static string Save(ParallelTemplate template)
        {
            ParallelTemplate t = template.Clone();
            if (string.IsNullOrEmpty(t.Id) || t.IsBuiltIn)
            {
                t.Id = ParallelTemplate.UserIdFor(t.Name);
            }

            string refused = ParallelTemplates.Register(t);
            if (refused != null)
            {
                throw new InvalidOperationException(refused);
            }

            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathOf(t.Id), t.ToJson());
            return t.Id;
        }

        /// <summary>Deletes a saved template and its file. False for built-in or unknown ones.</summary>
        public static bool Delete(string id)
        {
            if (!ParallelTemplates.Remove(id))
            {
                return false;
            }

            string path = PathOf(id);
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }

        static string PathOf(string id) => Path.Combine(Folder, id + ".json");
    }
}
