using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using WmpDark.Metadata;

namespace WmpDark.Tools
{
    public sealed class DuplicateEntry : INotifyPropertyChanged
    {
        private bool _selected;

        public LibraryTrack Track { get; set; } = null!;

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value)
                {
                    return;
                }

                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        /// <summary>
        /// False for reference rows: a song that also exists on a different album. Those
        /// are often separate versions, so they are shown but cannot be removed from here.
        /// </summary>
        public bool CanDelete { get; set; } = true;

        public string Path => Track.Path;

        public string Folder
        {
            get
            {
                try
                {
                    return System.IO.Path.GetDirectoryName(Track.Path) ?? string.Empty;
                }
                catch (Exception)
                {
                    return string.Empty;
                }
            }
        }

        public string SizeText
        {
            get
            {
                try
                {
                    long size = new FileInfo(Track.Path).Length;
                    return size >= 1024 * 1024
                        ? (size / 1024.0 / 1024.0).ToString("0.0") + " MB"
                        : (size / 1024.0).ToString("0") + " KB";
                }
                catch (Exception)
                {
                    return "?";
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class DuplicateGroup
    {
        public string Title { get; set; } = string.Empty;

        public string Detail { get; set; } = string.Empty;

        public string Key { get; set; } = string.Empty;

        /// <summary>False when the group only reports a song shared by different albums.</summary>
        public bool CanDelete { get; set; } = true;

        public List<DuplicateEntry> Files { get; } = new List<DuplicateEntry>();
    }

    public sealed class DuplicateScanResult
    {
        public List<DuplicateGroup> Groups { get; } = new List<DuplicateGroup>();

        public int FilesChecked { get; set; }

        public string Note { get; set; } = string.Empty;
    }

    /// <summary>
    /// Finds duplicate audio in two ways, like MediaMonkey: same tag identity (title,
    /// artist, near-identical duration) and byte-identical audio (length plus a hash of
    /// the head and tail, which is fast and catches copies with different tags).
    ///
    /// Anything that spans differently titled albums is treated as a different version
    /// (a reissue, a live disc, an instrumental set) and listed as reference only, so it
    /// cannot be deleted by accident. Within one album, tag and byte matches are real
    /// duplicates; so are identical bytes inside two copies of the same album.
    /// </summary>
    public static class Duplicates
    {
        public static Task<DuplicateScanResult> ScanAsync(
            IReadOnlyList<LibraryTrack> tracks,
            IProgress<string>? progress,
            CancellationToken token)
        {
            return Task.Run(() => Scan(tracks, progress, token), token);
        }

        private static DuplicateScanResult Scan(
            IReadOnlyList<LibraryTrack> tracks,
            IProgress<string>? progress,
            CancellationToken token)
        {
            var result = new DuplicateScanResult();
            var byHash = new Dictionary<string, List<LibraryTrack>>(StringComparer.Ordinal);
            var byTag = new Dictionary<string, List<LibraryTrack>>(StringComparer.OrdinalIgnoreCase);
            var bySong = new Dictionary<string, List<LibraryTrack>>(StringComparer.OrdinalIgnoreCase);

            int index = 0;

            foreach (LibraryTrack track in tracks)
            {
                token.ThrowIfCancellationRequested();
                index++;

                if (index % 25 == 0)
                {
                    progress?.Report("Hashing " + index + " of " + tracks.Count + "…");
                }

                if (!File.Exists(track.Path))
                {
                    continue;
                }

                result.FilesChecked++;

                string hash = QuickHash(track.Path);
                if (hash.Length > 0)
                {
                    if (!byHash.TryGetValue(hash, out List<LibraryTrack>? hashList))
                    {
                        byHash[hash] = hashList = new List<LibraryTrack>();
                    }

                    hashList.Add(track);
                }

                string tagKey = TextMatch.Normalize(track.Title) + "|" +
                                TextMatch.Normalize(track.Artist) + "|" +
                                (int)Math.Round(track.Duration / 2.0);

                if (!bySong.TryGetValue(tagKey, out List<LibraryTrack>? songList))
                {
                    bySong[tagKey] = songList = new List<LibraryTrack>();
                }

                songList.Add(track);

                string albumTagKey = AlbumGrouping.Key(track) + "\u0001" + tagKey;

                if (!byTag.TryGetValue(albumTagKey, out List<LibraryTrack>? tagList))
                {
                    byTag[albumTagKey] = tagList = new List<LibraryTrack>();
                }

                tagList.Add(track);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int groupNumber = 0;

            foreach (var pair in byHash.Where(p => p.Value.Count > 1).OrderByDescending(p => p.Value.Count))
            {
                List<LibraryTrack> pending = pair.Value.Where(t => !seen.Contains(t.Path)).ToList();

                if (pending.Count < 2)
                {
                    continue;
                }

                // The same bytes on two differently titled albums are the same recording on
                // two releases (a reissue, a live and a studio set), not a stray copy.
                int titles = pending.Select(t => AlbumGrouping.Fold(AlbumGrouping.AlbumTitle(t)))
                                     .Distinct(StringComparer.OrdinalIgnoreCase)
                                     .Count();

                bool removable = titles < 2;

                var group = new DuplicateGroup
                {
                    Title = DisplayTitle(pending[0]),
                    Detail = removable
                        ? "Identical audio · " + pending.Count + " copies"
                        : "Identical audio on " + titles + " albums · different versions, not a duplicate",
                    Key = "hash-" + (++groupNumber),
                    CanDelete = removable
                };

                foreach (LibraryTrack track in pending)
                {
                    if (seen.Add(track.Path))
                    {
                        group.Files.Add(new DuplicateEntry { Track = track, CanDelete = removable });
                    }
                }

                result.Groups.Add(group);
            }

            foreach (var pair in byTag.Where(p => p.Value.Count > 1))
            {
                var group = new DuplicateGroup
                {
                    Title = DisplayTitle(pair.Value[0]),
                    Detail = "Same tags · " + pair.Value.Count + " copies",
                    Key = "tag-" + (++groupNumber)
                };

                foreach (LibraryTrack track in pair.Value)
                {
                    if (seen.Add(track.Path))
                    {
                        group.Files.Add(new DuplicateEntry { Track = track });
                    }
                }

                if (group.Files.Count > 1)
                {
                    result.Groups.Add(group);
                }
            }

            // The same song on another album: shown for reference, never deletable,
            // because it is more often a different version than a stray copy.
            foreach (var pair in bySong.Where(p => p.Value.Count > 1))
            {
                List<LibraryTrack> pending = pair.Value.Where(t => !seen.Contains(t.Path)).ToList();

                if (pending.Count < 2)
                {
                    continue;
                }

                int albums = pending.Select(t => AlbumGrouping.Key(t))
                                     .Distinct(StringComparer.OrdinalIgnoreCase)
                                     .Count();

                if (albums < 2)
                {
                    continue;
                }

                var group = new DuplicateGroup
                {
                    Title = DisplayTitle(pending[0]),
                    Detail = "Same song on " + albums + " albums · different versions, not a duplicate",
                    Key = "song-" + (++groupNumber),
                    CanDelete = false
                };

                foreach (LibraryTrack track in pending)
                {
                    if (seen.Add(track.Path))
                    {
                        group.Files.Add(new DuplicateEntry { Track = track, CanDelete = false });
                    }
                }

                result.Groups.Add(group);
            }

            result.Groups.Sort((a, b) =>
            {
                if (a.CanDelete != b.CanDelete)
                {
                    return a.CanDelete ? -1 : 1;
                }

                return b.Files.Count.CompareTo(a.Files.Count);
            });

            int duplicateCount = result.Groups.Count(group => group.CanDelete);
            progress?.Report("Done: " + duplicateCount + " duplicate groups.");
            return result;
        }

        private static string DisplayTitle(LibraryTrack track)
        {
            string title = string.IsNullOrWhiteSpace(track.Title) ? Path.GetFileName(track.Path) : track.Title;
            return string.IsNullOrWhiteSpace(track.Artist) ? title : title + " — " + track.Artist;
        }

        /// <summary>
        /// Size plus the first and last 64 KB. Two files with the same value are either the
        /// same encode or coincidentally share length and edges; good enough to surface copies
        /// without reading gigabytes of audio.
        /// </summary>
        private static string QuickHash(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sha = SHA256.Create();

                byte[] length = BitConverter.GetBytes(stream.Length);
                sha.TransformBlock(length, 0, length.Length, null, 0);

                byte[] buffer = new byte[64 * 1024];

                int read = stream.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }

                if (stream.Length > buffer.Length)
                {
                    stream.Seek(Math.Max(0, stream.Length - buffer.Length), SeekOrigin.Begin);
                    read = stream.Read(buffer, 0, buffer.Length);
                    if (read > 0)
                    {
                        sha.TransformBlock(buffer, 0, read, null, 0);
                    }
                }

                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }

    internal static class RecycleBin
    {
        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string? pTo;
            public ushort fFlags;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string? lpszProgressTitle;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);

        /// <summary>Moves files to the Recycle Bin instead of deleting them permanently.</summary>
        public static bool Delete(IEnumerable<string> paths, out string error)
        {
            error = string.Empty;
            var valid = paths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).ToList();

            if (valid.Count == 0)
            {
                return true;
            }

            string from = string.Join("\0", valid) + "\0\0";

            var operation = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = from,
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };

            try
            {
                int code = SHFileOperation(ref operation);
                if (code != 0 || operation.fAnyOperationsAborted)
                {
                    error = "Recycle Bin refused the operation (code " + code + ").";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
