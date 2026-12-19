using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WmpDark;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// Measures the guarantees the library store makes on disk: an unreadable
    /// library.json moves aside with its bytes intact before the scan saves over it, a
    /// write never leaves a half-written file behind, and a rename that fails does not let
    /// the next save destroy the file. The tests share one process-wide store, so the
    /// collection runs them one at a time. The store reads WMPDARK_PROFILE on every call,
    /// so each test runs in its own folder and never touches the owner's profile.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class LibraryStoreCollection
    {
        public const string Name = "LibraryStore";
    }

    [Collection(LibraryStoreCollection.Name)]
    public class LibraryStoreTests : IDisposable
    {
        private readonly string? _previous;
        private readonly string _root;

        public LibraryStoreTests()
        {
            _previous = Environment.GetEnvironmentVariable(ProfilePaths.OverrideVariable);
            _root = Path.Combine(Path.GetTempPath(), "wmpdark-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            Environment.SetEnvironmentVariable(ProfilePaths.OverrideVariable, _root);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(ProfilePaths.OverrideVariable, _previous);

            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
                // A leftover folder in %TEMP% must not fail the run.
            }
            catch (UnauthorizedAccessException)
            {
                // Same: the test result is already decided.
            }
        }

        [Fact]
        public void UnreadableLibraryIsQuarantinedWithItsBytes()
        {
            const string broken = "{ not json";
            File.WriteAllText(LibraryStore.CacheFile, broken);

            // What a scan does: read the cache, then save the index it rebuilt.
            LibraryCache cache = LibraryStore.Load();
            cache.Version = LibraryCache.CurrentVersion;
            cache.Tracks.Add(new LibraryTrack { Path = Path.Combine(_root, "track.mp3") });
            LibraryStore.Save(cache);

            string quarantine = Directory.GetFiles(_root, "library.json.corrupt-*").Single();
            Assert.Equal(broken, File.ReadAllText(quarantine));
            Assert.Single(LibraryStore.Load().Tracks);
        }

        [Fact]
        public void SaveLeavesNoTempFileBehind()
        {
            LibraryStore.Save(new LibraryCache
            {
                Version = LibraryCache.CurrentVersion,
                Folders = new List<string> { _root }
            });

            Assert.True(File.Exists(LibraryStore.CacheFile));
            Assert.False(File.Exists(LibraryStore.CacheFile + ".tmp"));
            Assert.Equal(LibraryCache.CurrentVersion, LibraryStore.Load().Version);
        }

        [Fact]
        public void TransientReadErrorBlocksTheSaveAndKeepsTheFile()
        {
            LibraryStore.Save(new LibraryCache
            {
                Version = LibraryCache.CurrentVersion,
                Folders = new List<string> { _root }
            });
            string original = File.ReadAllText(LibraryStore.CacheFile);

            // The read fails while the file is locked, and the lock is released before the
            // save. That window is where the old code replaced a valid catalog with an empty
            // one: a read error is not corruption, so the bytes must stay where they are.
            using (new FileStream(LibraryStore.CacheFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                LibraryStore.Load();
            }

            LibraryCache empty = new LibraryCache { Version = LibraryCache.CurrentVersion };
            empty.Tracks.Add(new LibraryTrack { Path = Path.Combine(_root, "track.mp3") });
            LibraryStore.Save(empty);

            Assert.True(LibraryStore.SaveBlocked);
            Assert.Equal(original, File.ReadAllText(LibraryStore.CacheFile));
            Assert.Empty(Directory.GetFiles(_root, "library.json.corrupt-*"));
            Assert.False(File.Exists(LibraryStore.CacheFile + ".tmp"));
        }

        [Fact]
        public void AGoodLoadUnblocksTheSave()
        {
            // Block the store the same way a lock does, then let the file be readable again:
            // the block belongs to the failed read, not to the rest of the process.
            File.WriteAllText(LibraryStore.CacheFile, "{ not json");
            using (new FileStream(LibraryStore.CacheFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                LibraryStore.Load();
            }
            Assert.True(LibraryStore.SaveBlocked);

            string good = "{\"Version\":" + LibraryCache.CurrentVersion + ",\"Tracks\":[],\"Folders\":[]}";
            File.WriteAllText(LibraryStore.CacheFile, good);

            LibraryCache cache = LibraryStore.Load();
            Assert.False(LibraryStore.SaveBlocked);
            cache.Tracks.Add(new LibraryTrack { Path = Path.Combine(_root, "track.mp3") });
            LibraryStore.Save(cache);

            Assert.Single(LibraryStore.Load().Tracks);
        }

        [Fact]
        public void FailedQuarantineBlocksTheNextSave()
        {
            const string broken = "{ not json";

            // File.Move fails while the target name is taken, which is the catch under test.
            // The name carries the current second, so a tick between the name and Load()
            // hits a free name: write the file again and retry with the new second.
            for (int attempt = 0; attempt < 5 && LibraryStore.LastQuarantineError == string.Empty; attempt++)
            {
                File.WriteAllText(LibraryStore.CacheFile, broken);
                string target = LibraryStore.CacheFile + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.WriteAllText(target, "occupied");

                LibraryStore.Load();

                if (LibraryStore.LastQuarantineError == string.Empty)
                {
                    // The rename won the race; the broken bytes now sit at the target.
                    File.Delete(target);
                }
            }

            Assert.NotEqual(string.Empty, LibraryStore.LastQuarantineError);

            // The unreadable catalog still sits under the name Save uses: it must stay.
            LibraryStore.Save(new LibraryCache { Version = LibraryCache.CurrentVersion });

            Assert.Equal(broken, File.ReadAllText(LibraryStore.CacheFile));
            Assert.Contains("library quarantine failed", File.ReadAllText(Path.Combine(_root, "crash.log")));
        }

        [Fact]
        public void FailedBackupIsWrittenToCrashLog()
        {
            File.WriteAllText(LibraryStore.CacheFile, "{}");

            // A source that cannot be read makes File.Copy fail, which is the catch under test.
            using (new FileStream(LibraryStore.CacheFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                LibraryStore.Backup();
            }

            Assert.NotEqual(string.Empty, LibraryStore.LastBackupError);
            Assert.Contains("library backup failed", File.ReadAllText(Path.Combine(_root, "crash.log")));
        }
    }
}
