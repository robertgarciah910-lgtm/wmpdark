using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WmpDark
{
    /// <summary>
    /// Album art for the library and the transport bar. WMP's own catalog thumbnails are not
    /// used (that catalog blocks on this build), so the cover comes from two places: the
    /// picture embedded in the file's tags (what foobar2000 and this app's tag editor write)
    /// and the cover files a WMP rip leaves in the folder.
    ///
    /// When both exist the one written last wins, so replacing a cover in a tagger shows up even
    /// though the old Folder.jpg is still sitting beside the files, and the embedded picture of
    /// the folder's most recently written track is used rather than one left-over track's.
    ///
    /// Folder lookups and decoded bitmaps are cached, because every track in an album resolves to
    /// the same image. The cache key carries the timestamps of both sources, so replacing a cover
    /// file invalidates the decoded copy instead of showing the old picture until a restart.
    /// </summary>
    internal static class Artwork
    {
        private static readonly string[] Preferred =
        {
            "Folder.jpg", "Folder.jpeg", "Folder.png",
            "folder.jpg", "folder.jpeg", "folder.png",
            "Cover.jpg", "cover.jpg", "Cover.png", "cover.png",
            "AlbumArtLarge.jpg", "AlbumArt_Large.jpg", "AlbumArt.jpg",
            "front.jpg", "Front.jpg", "album.jpg"
        };

        private static readonly Dictionary<string, string?> FolderCache =
            new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, ImageSource?> ImageCache =
            new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, string> NewestCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Decode width for album tiles. The grid shows 150 px covers; the reel raises it so
        /// the same covers stay sharp when the shelf is rasterised at 1080.
        /// </summary>
        public static int TileWidth { get; set; } = 150;

        /// <summary>Drops folder lookups and decoded covers, so a rebuild sees changed files.</summary>
        public static void Clear()
        {
            FolderCache.Clear();
            ImageCache.Clear();
            NewestCache.Clear();
        }

        /// <summary>The cover file for a track, or null when its folder has none.</summary>
        public static string? Find(string? trackPath)
        {
            string folder = FolderOf(trackPath);
            if (folder.Length == 0)
            {
                return null;
            }

            if (FolderCache.TryGetValue(folder, out string? cached))
            {
                return cached;
            }

            string? found = Locate(folder);

            if (FolderCache.Count < 8192)
            {
                FolderCache[folder] = found;
            }

            return found;
        }

        /// <summary>A frozen, already-scaled cover for a track, or null when there is none.</summary>
        public static ImageSource? ForTrack(string? trackPath, int decodeWidth = 96)
        {
            string folder = FolderOf(trackPath);
            if (folder.Length == 0)
            {
                return null;
            }

            string? file = Locate(folder);

            // A rip whose tracks were tagged at different times carries more than one picture;
            // the folder's newest track holds the newest one.
            string newest = NewestTrack(folder, trackPath);

            string key = decodeWidth + "|" + folder + "|" + Stamp(file) + "|" + Stamp(newest);

            if (ImageCache.TryGetValue(key, out ImageSource? cached))
            {
                return cached;
            }

            byte[]? embedded = EmbeddedCover(newest);
            ImageSource? image;

            if (embedded is not null && (file is null || WrittenAfter(newest, file)))
            {
                image = Decode(embedded, decodeWidth) ?? (file is null ? null : Load(file, decodeWidth));
            }
            else
            {
                image = file is null ? null : Load(file, decodeWidth);
            }

            if (ImageCache.Count < 1024)
            {
                ImageCache[key] = image;
            }

            return image;
        }

        /// <summary>The audio file in a folder written most recently, or the given track.</summary>
        private static string NewestTrack(string folder, string? fallback)
        {
            if (NewestCache.TryGetValue(folder, out string cached))
            {
                return cached.Length > 0 ? cached : fallback ?? string.Empty;
            }

            string newest = string.Empty;
            DateTime written = DateTime.MinValue;

            try
            {
                foreach (string candidate in Directory.EnumerateFiles(folder))
                {
                    if (!HoldsTags(candidate))
                    {
                        continue;
                    }

                    DateTime stamp = File.GetLastWriteTimeUtc(candidate);
                    if (stamp > written)
                    {
                        written = stamp;
                        newest = candidate;
                    }
                }
            }
            catch (Exception)
            {
                newest = string.Empty;
            }

            if (NewestCache.Count < 8192)
            {
                NewestCache[folder] = newest;
            }

            return newest.Length > 0 ? newest : fallback ?? string.Empty;
        }

        /// <summary>True for media files that can carry tags; playlists are not media.</summary>
        private static bool HoldsTags(string path) => MediaFiles.IsMedia(path);

        /// <summary>Last write time and length, so a replaced file no longer matches its cached decode.</summary>
        private static string Stamp(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return "-";
            }

            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.LastWriteTimeUtc.Ticks + ":" + file.Length : "-";
            }
            catch (Exception)
            {
                return "-";
            }
        }

        /// <summary>True when the track was written after the folder cover file was.</summary>
        private static bool WrittenAfter(string? trackPath, string coverFile)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(trackPath)
                       && File.GetLastWriteTimeUtc(trackPath) > File.GetLastWriteTimeUtc(coverFile);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The front cover stored in the file's tags, or null when it carries none.</summary>
        private static byte[]? EmbeddedCover(string? trackPath)
        {
            if (string.IsNullOrWhiteSpace(trackPath))
            {
                return null;
            }

            try
            {
                using var file = TagLib.File.Create(trackPath);

                TagLib.IPicture[] pictures = file.Tag.Pictures;
                if (pictures.Length == 0)
                {
                    return null;
                }

                TagLib.IPicture picture =
                    pictures.FirstOrDefault(art => art.Type == TagLib.PictureType.FrontCover) ?? pictures[0];

                byte[]? data = picture.Data?.Data;
                return data is { Length: > 0 } ? data : null;
            }
            catch (Exception)
            {
                // A file TagLib cannot open simply has no embedded cover.
                return null;
            }
        }

        /// <summary>Decodes cover bytes that live in a tag, not on disk.</summary>
        private static ImageSource? Decode(byte[] data, int decodeWidth)
        {
            try
            {
                using var stream = new MemoryStream(data, writable: false);

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = decodeWidth;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static ImageSource? Load(string path, int decodeWidth)
        {
            string key = decodeWidth + "|" + path;

            if (ImageCache.TryGetValue(key, out ImageSource? cached))
            {
                return cached;
            }

            ImageSource? image = null;

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = decodeWidth;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
            catch (Exception)
            {
                // A broken or locked image just means "no cover", never a crash.
                image = null;
            }

            if (ImageCache.Count < 1024)
            {
                ImageCache[key] = image;
            }

            return image;
        }

        private static string FolderOf(string? trackPath)
        {
            if (string.IsNullOrWhiteSpace(trackPath))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetDirectoryName(trackPath) ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string? Locate(string folder)
        {
            foreach (string name in Preferred)
            {
                string candidate = Path.Combine(folder, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            // Fall back to the most likely image in the folder: prefer large / folder-named art,
            // and skip the small thumbnails WMP writes next to the real cover.
            string? best = null;
            int bestScore = -1;
            string folderName = Path.GetFileName(folder);

            try
            {
                foreach (string file in Directory.EnumerateFiles(folder))
                {
                    string extension = Path.GetExtension(file);
                    if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                        && !extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string stem = Path.GetFileNameWithoutExtension(file);

                    if (stem.Contains("small", StringComparison.OrdinalIgnoreCase)
                        || stem.Contains("thumb", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    int score = 0;
                    if (stem.Contains("large", StringComparison.OrdinalIgnoreCase)) score += 3;
                    if (stem.StartsWith("albumart", StringComparison.OrdinalIgnoreCase)) score += 2;
                    if (string.Equals(stem, folderName, StringComparison.OrdinalIgnoreCase)) score += 2;
                    if (stem.Contains("front", StringComparison.OrdinalIgnoreCase)) score += 1;

                    if (score > bestScore)
                    {
                        best = file;
                        bestScore = score;
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }

            return best;
        }
    }
}
