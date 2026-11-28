using System;
using System.IO;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The commit each git-installed package of the loaded set was at (#586,
    /// <see cref="ModGitRecord"/>), so the content pre-flight can offer the
    /// commit a city was made with before the save loads. Information only:
    /// reading it changes nothing, and a save without it opens as before.
    /// </summary>
    [SaveSection]
    public sealed class GitContentSaveSection : SaveSection
    {
        public override string Id => ModGitRecord.ChunkId;
        public override int Version => ModGitRecord.Version;

        public override void Write(SaveWriter w)
        {
            ModGitRecord record;
            try
            {
                record = ModGitRecord.From(GameContent.Loaded?.LoadOrder, GitSourceRegistry.Load(ModPaths.UserModsFolder), ModPaths.UserModsFolder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                w.Warnings.Add("the git sources could not be read: " + e.Message);
                record = new ModGitRecord();
            }

            record.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            try
            {
                ModGitRecord.Read(r.In);
            }
            catch (Exception e) when (e is IOException || e is EndOfStreamException)
            {
                r.Warnings.Add("the record of git commits could not be read: " + e.Message);
            }
        }
    }
}
