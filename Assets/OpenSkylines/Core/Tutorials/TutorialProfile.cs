using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Tutorials
{
    /// <summary>Where a player stands in one tutorial.</summary>
    public enum TutorialState : byte
    {
        NotStarted,
        Started,
        Finished,

        /// <summary>Ended early by the player.</summary>
        Abandoned,
    }

    /// <summary>A player's progress in one tutorial.</summary>
    public readonly struct TutorialProgress
    {
        public readonly string FullId;
        public readonly TutorialState State;

        /// <summary>The step reached, 0 based (the number of steps once finished).</summary>
        public readonly int Step;

        /// <summary>The tutorial's number of steps then, to show "3 of 7" without the package.</summary>
        public readonly int Steps;

        /// <summary>Real time of the last change, UTC.</summary>
        public readonly DateTime UpdatedUtc;

        public TutorialProgress(string fullId, TutorialState state, int step, int steps, DateTime updatedUtc)
        {
            FullId = fullId;
            State = state;
            Step = step;
            Steps = steps;
            UpdatedUtc = updatedUtc;
        }
    }

    /// <summary>
    /// The tutorials this player has started, finished or ended, kept in
    /// the player's own data folder (<see cref="DefaultPath"/>) like the
    /// achievements, never in a save. Written in the packages' TOML:
    /// <code>
    /// ["core.tutorials/first-town"]
    /// state = "finished"
    /// step = 7
    /// steps = 7
    /// updated = "2026-11-28T10:15:00Z"
    /// </code>
    /// Main thread.
    /// </summary>
    public sealed class TutorialProfile
    {
        public const string FileName = "tutorials.toml";

        readonly Dictionary<string, TutorialProgress> m_Progress = new Dictionary<string, TutorialProgress>(StringComparer.Ordinal);

        /// <summary>Where it is read from and saved to; null keeps it in memory only (tests).</summary>
        public string Path { get; }

        public TutorialProfile(string path = null)
        {
            Path = path;
        }

        public static string DefaultPath => System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, FileName);

        static TutorialProfile s_Local;

        /// <summary>The local player's progress, read from <see cref="DefaultPath"/> the first time it is asked for.</summary>
        public static TutorialProfile Local
        {
            get
            {
                if (s_Local == null)
                {
                    var errors = new List<string>();
                    s_Local = Load(DefaultPath, errors);
                    LoadWarnings.AddRange(errors);
                }

                return s_Local;
            }
            set => s_Local = value;
        }

        /// <summary>Problems met reading <see cref="Local"/>, for the tutorials page.</summary>
        public static List<string> LoadWarnings { get; } = new List<string>();

        public int Count => m_Progress.Count;

        public IEnumerable<TutorialProgress> All => m_Progress.Values.OrderBy(p => p.FullId, StringComparer.Ordinal);

        public TutorialProgress Get(string fullId) =>
            fullId != null && m_Progress.TryGetValue(fullId, out TutorialProgress p) ? p : new TutorialProgress(fullId, TutorialState.NotStarted, 0, 0, DateTime.MinValue);

        /// <summary>Records where <paramref name="run"/> stands now. Does not save; see <see cref="Save"/>.</summary>
        public void Record(TutorialRun run, DateTime utcNow)
        {
            TutorialState state = run.Finished ? TutorialState.Finished : run.Abandoned ? TutorialState.Abandoned : TutorialState.Started;
            Record(new TutorialProgress(run.Tutorial.FullId, state, run.StepIndex, run.Tutorial.Steps.Count, utcNow.ToUniversalTime()));
        }

        public void Record(TutorialProgress progress)
        {
            if (string.IsNullOrEmpty(progress.FullId))
            {
                return;
            }

            // A tutorial once finished stays finished, even if played again and ended early.
            if (m_Progress.TryGetValue(progress.FullId, out TutorialProgress old) && old.State == TutorialState.Finished && progress.State != TutorialState.Finished)
            {
                return;
            }

            m_Progress[progress.FullId] = progress;
        }

        /// <summary>Forgets a tutorial's progress.</summary>
        public bool Forget(string fullId) => fullId != null && m_Progress.Remove(fullId);

        static string StateName(TutorialState state) => state switch
        {
            TutorialState.Finished => "finished",
            TutorialState.Abandoned => "ended",
            TutorialState.Started => "started",
            _ => "not-started",
        };

        static TutorialState StateOf(string name) => name switch
        {
            "finished" => TutorialState.Finished,
            "ended" => TutorialState.Abandoned,
            "started" => TutorialState.Started,
            _ => TutorialState.NotStarted,
        };

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("Tutorials this player has started or finished. Written by the game; see docs/TUTORIALS.md.");
            foreach (TutorialProgress p in All)
            {
                w.Table(p.FullId)
                    .Set("state", StateName(p.State))
                    .Set("step", (long)p.Step)
                    .Set("steps", (long)p.Steps)
                    .Set("updated", p.UpdatedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            }

            return w.ToString();
        }

        /// <summary>Reads a profile's text. Entries that cannot be read are reported and skipped.</summary>
        public static TutorialProfile Parse(string tomlText, string path = null, List<string> errors = null)
        {
            var profile = new TutorialProfile(path);
            Dictionary<string, object> toml;
            try
            {
                toml = TomlLite.Parse(tomlText);
            }
            catch (TomlLite.ParseException e)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return profile;
            }

            foreach (KeyValuePair<string, object> entry in toml)
            {
                if (!(entry.Value is Dictionary<string, object> table))
                {
                    continue;
                }

                TutorialState state = table.TryGetValue("state", out object s) && s is string name ? StateOf(name) : TutorialState.NotStarted;
                if (state == TutorialState.NotStarted)
                {
                    errors?.Add($"{FileName}: [{entry.Key}] has no readable \"state\"; left out");
                    continue;
                }

                int step = table.TryGetValue("step", out object st) && st is long l ? (int)Math.Max(0, Math.Min(l, int.MaxValue)) : 0;
                int steps = table.TryGetValue("steps", out object n) && n is long ln ? (int)Math.Max(0, Math.Min(ln, int.MaxValue)) : 0;
                DateTime utc = DateTime.MinValue;
                if (table.TryGetValue("updated", out object when) && when is string text
                    && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed))
                {
                    utc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                }

                profile.m_Progress[entry.Key] = new TutorialProgress(entry.Key, state, step, steps, utc);
            }

            return profile;
        }

        /// <summary>
        /// Reads the profile at <paramref name="path"/>; a missing file is an
        /// empty profile. A file that cannot be read is kept beside it as
        /// <c>.bad</c> so saving over it loses nothing.
        /// </summary>
        public static TutorialProfile Load(string path, List<string> errors = null)
        {
            if (path == null || !File.Exists(path))
            {
                return new TutorialProfile(path);
            }

            var problems = new List<string>();
            TutorialProfile profile;
            try
            {
                profile = Parse(File.ReadAllText(path), path, problems);
            }
            catch (IOException e)
            {
                problems.Add($"{FileName}: {e.Message}");
                profile = new TutorialProfile(path);
            }

            if (problems.Count > 0)
            {
                try
                {
                    File.Copy(path, path + ".bad", true);
                }
                catch (IOException)
                {
                }

                errors?.AddRange(problems);
            }

            return profile;
        }

        /// <summary>Writes the profile to <see cref="Path"/> (a temporary file first, then swapped in). Does nothing without a path.</summary>
        public void Save()
        {
            if (string.IsNullOrEmpty(Path))
            {
                return;
            }

            string folder = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            string temp = Path + ".tmp";
            File.WriteAllText(temp, ToToml());
            if (File.Exists(Path))
            {
                File.Replace(temp, Path, null);
            }
            else
            {
                File.Move(temp, Path);
            }
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Local = null;
            LoadWarnings.Clear();
        }
    }
}
