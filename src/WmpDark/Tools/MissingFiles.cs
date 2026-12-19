using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WmpDark.Tools
{
    /// <summary>An index entry whose file is no longer at the recorded path.</summary>
    public sealed class MissingFile
    {
        public MissingFile(LibraryTrack track)
        {
            Track = track;
        }

        public LibraryTrack Track { get; }

        public string Path => Track.Path;

        public string FileName => System.IO.Path.GetFileName(Track.Path);

        public string Folder => System.IO.Path.GetDirectoryName(Track.Path) ?? string.Empty;

        public string Title => string.IsNullOrWhiteSpace(Track.Title) ? FileName : Track.Title;

        public string Display => Title + "   —   " + Track.Path;
    }

    /// <summary>
    /// Finds index entries whose file disappeared, and relinks them after the files were
    /// moved elsewhere (another program re-tagging or re-encoding a folder is the usual
    /// cause). Matching is by filename, preferring the same byte size so a same-named
    /// different recording is not silently swapped in.
    /// </summary>
    public static class MissingFileFinder
    {
        public static List<MissingFile> Find(IEnumerable<LibraryTrack> library)
        {
            var missing = new List<MissingFile>();

            foreach (LibraryTrack track in library)
            {
                if (string.IsNullOrEmpty(track.Path))
                {
                    continue;
                }

                bool exists;
                try
                {
                    exists = File.Exists(track.Path);
                }
                catch (Exception)
                {
                    exists = false;
                }

                if (!exists)
                {
                    missing.Add(new MissingFile(track));
                }
            }

            return missing;
        }

        /// <summary>Relinks entries found under <paramref name="root"/>; returns how many.</summary>
        public static int Relink(IEnumerable<MissingFile> missing, string root, out int unmatched)
        {
            unmatched = 0;

            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                unmatched = missing.Count();
                return 0;
            }

            var candidates = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in MediaFiles.FromFolder(root, true))
            {
                string name = System.IO.Path.GetFileName(file);

                if (!candidates.TryGetValue(name, out List<string>? paths))
                {
                    candidates[name] = paths = new List<string>();
                }

                paths.Add(file);
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stillMissing = new List<MissingFile>();
            int relinked = 0;

            foreach (MissingFile item in missing)
            {
                string? match = Pick(item, candidates, used, true);

                if (match is null)
                {
                    stillMissing.Add(item);
                    continue;
                }

                Apply(item.Track, match);
                used.Add(match);
                relinked++;
            }

            foreach (MissingFile item in stillMissing)
            {
                string? match = Pick(item, candidates, used, false);

                if (match is null)
                {
                    unmatched++;
                    continue;
                }

                Apply(item.Track, match);
                used.Add(match);
                relinked++;
            }

            return relinked;
        }

        private static string? Pick(
            MissingFile item,
            Dictionary<string, List<string>> candidates,
            HashSet<string> used,
            bool requireSize)
        {
            string name = System.IO.Path.GetFileName(item.Track.Path);

            if (!candidates.TryGetValue(name, out List<string>? paths))
            {
                return null;
            }

            foreach (string path in paths)
            {
                if (used.Contains(path))
                {
                    continue;
                }

                if (!requireSize || SizeOf(path) == item.Track.Size)
                {
                    return path;
                }
            }

            return null;
        }

        private static long SizeOf(string path)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static void Apply(LibraryTrack track, string path)
        {
            track.Path = path;

            try
            {
                var info = new FileInfo(path);
                track.Size = info.Length;
                track.ModifiedTicks = info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception)
            {
                // Sizes are only used for cache validation.
            }

            // The track sits in a new folder now, so its album / artist fallback may change.
            FolderTags.Fill(track);
        }
    }
}
