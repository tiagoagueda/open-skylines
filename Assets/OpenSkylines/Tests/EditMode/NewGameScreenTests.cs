using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The new-game screen's Unity-free parts: package lists read once until
    /// the package folders change (issue #813), and the map preview's work off
    /// the main thread, newest request only (issue #815).
    /// </summary>
    public class NewGameScreenTests
    {
        string m_Folder;

        [SetUp]
        public void MakeFolder()
        {
            m_Folder = Path.Combine(Path.GetTempPath(), "os-listing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(m_Folder, "pack", "rules"));
            File.WriteAllText(Path.Combine(m_Folder, "pack", "manifest.toml"), "id = \"a\"");
            File.WriteAllText(Path.Combine(m_Folder, "pack", "rules", "a.lua"), "return {}");
        }

        [TearDown]
        public void DeleteFolder() => Directory.Delete(m_Folder, true);

        [Test]
        public void TheStampChangesWithTheFiles()
        {
            string first = PackageListingCache.FolderStamp(m_Folder);
            Assert.That(PackageListingCache.FolderStamp(m_Folder), Is.EqualTo(first), "nothing changed");

            string lua = Path.Combine(m_Folder, "pack", "rules", "a.lua");
            File.SetLastWriteTimeUtc(lua, File.GetLastWriteTimeUtc(lua).AddSeconds(5));
            string touched = PackageListingCache.FolderStamp(m_Folder);
            Assert.That(touched, Is.Not.EqualTo(first), "a file deep in a package was written");

            File.WriteAllText(Path.Combine(m_Folder, "other.osmod"), "x");
            string added = PackageListingCache.FolderStamp(m_Folder);
            Assert.That(added, Is.Not.EqualTo(touched), "a package was added");

            File.Move(Path.Combine(m_Folder, "other.osmod"), Path.Combine(m_Folder, "renamed.osmod"));
            Assert.That(PackageListingCache.FolderStamp(m_Folder), Is.Not.EqualTo(added), "a package was renamed");

            File.Delete(Path.Combine(m_Folder, "renamed.osmod"));
            Assert.That(PackageListingCache.FolderStamp(m_Folder), Is.EqualTo(touched), "and removed again");
        }

        [Test]
        public void TheStampSkipsGitFoldersAndMetaFilesAndMissingFolders()
        {
            string first = PackageListingCache.FolderStamp(m_Folder);
            Directory.CreateDirectory(Path.Combine(m_Folder, "pack", ".git"));
            File.WriteAllText(Path.Combine(m_Folder, "pack", ".git", "index"), "x");
            File.WriteAllText(Path.Combine(m_Folder, "pack", "manifest.toml.meta"), "x");
            Assert.That(PackageListingCache.FolderStamp(m_Folder), Is.EqualTo(first));
            Assert.That(PackageListingCache.FolderStamp(m_Folder, Path.Combine(m_Folder, "no-such-folder")), Is.EqualTo(first));
        }

        [Test]
        public void ListingsAreReadOnceUntilTheStampChanges()
        {
            var cache = new PackageListingCache();
            int reads = 0;
            string Read() => "read " + ++reads;

            Assert.That(cache.Get("rulesets", "1", Read), Is.EqualTo("read 1"));
            Assert.That(cache.Get("rulesets", "1", Read), Is.EqualTo("read 1"));
            Assert.That(cache.Get("scenarios", "1", Read), Is.EqualTo("read 2"), "each listing has its own");
            Assert.That(cache.Get("rulesets", "2", Read), Is.EqualTo("read 3"), "the folders changed");
            cache.Clear();
            Assert.That(cache.Get("rulesets", "2", Read), Is.EqualTo("read 4"));
        }

        [Test]
        public void AReadThatFailsIsTriedAgain()
        {
            var cache = new PackageListingCache();
            Assert.Throws<IOException>(() => cache.Get<string>("maps", "1", () => throw new IOException("locked")));
            Assert.That(cache.Get("maps", "1", () => "ok"), Is.EqualTo("ok"));
        }

        static bool Take<T>(LatestJob<T> job, out T result, out Exception error)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 10_000)
            {
                if (job.TryTake(out result, out error)) return true;
                Thread.Sleep(1);
            }

            result = default;
            error = null;
            return false;
        }

        [Test]
        public void TheWorkRunsOffTheCallingThread()
        {
            var job = new LatestJob<int>();
            using var release = new ManualResetEventSlim();
            job.Run(_ =>
            {
                release.Wait(10_000);
                return Thread.CurrentThread.ManagedThreadId;
            });

            Assert.That(job.Pending, Is.True);
            Assert.That(job.TryTake(out _, out _), Is.False, "Run did not wait for the work");
            release.Set();
            Assert.That(Take(job, out int worker, out Exception error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(worker, Is.Not.EqualTo(Thread.CurrentThread.ManagedThreadId));
            Assert.That(job.Pending, Is.False);
            Assert.That(job.TryTake(out _, out _), Is.False, "a result is taken once");
        }

        [Test]
        public void OnlyTheNewestRequestGivesItsResult()
        {
            var job = new LatestJob<int>();
            using var stopped = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();
            job.Run(token =>
            {
                started.Set();
                token.WaitHandle.WaitOne(10_000);
                stopped.Set();
                token.ThrowIfCancellationRequested();
                return 1;
            });
            Assert.That(started.Wait(10_000), Is.True);

            job.Run(_ => 2);

            Assert.That(stopped.Wait(10_000), Is.True, "the older work is told to stop");
            Assert.That(Take(job, out int result, out _), Is.True);
            Assert.That(result, Is.EqualTo(2));
        }

        [Test]
        public void AnErrorIsHandedBackAndCancelGivesNothing()
        {
            var job = new LatestJob<int>();
            job.Run(_ => throw new InvalidOperationException("broken"));
            Assert.That(Take(job, out _, out Exception error), Is.True);
            Assert.That(error, Is.TypeOf<InvalidOperationException>());

            job.Run(_ => 3);
            job.Cancel();
            Assert.That(job.Pending, Is.False);
            Assert.That(job.TryTake(out _, out _), Is.False);
        }
    }
}
