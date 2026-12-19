using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;

namespace WmpDark
{
    /// <summary>
    /// A track in this app's own library index. The index is built by scanning folders and
    /// reading tags through the WMP engine's media parser, then cached to disk so startup is
    /// instant. WMP's own catalog (IWMPMediaCollection) is deliberately not used: on current
    /// builds the first access blocks, which froze the UI during investigation.
    /// </summary>
    public sealed class LibraryTrack
    {
        public string Path { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string AlbumArtist { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        public string Composer { get; set; } = string.Empty;

        /// <summary>Explicit / Clean when the file carries an advisory, empty otherwise.</summary>
        public string ParentalRating { get; set; } = string.Empty;

        /// <summary>Disc number from the tags; discs of one album are not separate albums.</summary>
        public int DiscNumber { get; set; }

        /// <summary>Track number from the tags, used to order a multi-disc album.</summary>
        public int TrackNumber { get; set; }

        /// <summary>TCMP / COMPILATION / cpil flag, true when the album is a compilation.</summary>
        public bool Compilation { get; set; }

        public string Genre { get; set; } = string.Empty;

        public string Year { get; set; } = string.Empty;

        /// <summary>
        /// The technical facts of the file itself, read once at scan time for the table's
        /// audio columns; 0 stands for "the file does not carry this", never for a real zero.
        /// </summary>
        public int BitsPerSample { get; set; }

        public int SampleRate { get; set; }

        public int Channels { get; set; }

        public double Duration { get; set; }

        public long Size { get; set; }

        public long ModifiedTicks { get; set; }

        /// <summary>When the file first appeared on this disk, for the Recently added view.</summary>
        public long AddedTicks { get; set; }

        public string ArtistLine => string.IsNullOrWhiteSpace(Artist) ? "Unknown artist" : Artist;

        public string AlbumLine => string.IsNullOrWhiteSpace(Album) ? "Unknown album" : Album;

        public string GenreLine => string.IsNullOrWhiteSpace(Genre) ? "Unknown genre" : Genre;

        /// <summary>
        /// Albums are keyed by title and album group (album artist, else folder), so a
        /// compilation stays one album no matter how many performers its tracks name.
        /// </summary>
        public string AlbumKey => AlbumGrouping.Key(this);

        public string DurationText => MediaFiles.FormatTime(Duration);

        public Track CloneForPlaylist()
        {
            return new Track(Path)
            {
                Title = string.IsNullOrWhiteSpace(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title,
                Artist = Artist,
                DurationText = DurationText
            };
        }
    }

    public sealed class LibraryCache
    {
        /// <summary>
        /// Bumped whenever the index or its tag fallback changes, so a cache written by an
        /// older build re-reads its files instead of serving stale metadata.
        /// </summary>
        public const int CurrentVersion = 13;

        public int Version { get; set; }

        public List<string> Folders { get; set; } = new List<string>();

        public List<LibraryTrack> Tracks { get; set; } = new List<LibraryTrack>();
    }

    internal static class LibraryStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        public static string CacheFile
        {
            get { return ProfilePaths.File("library.json"); }
        }

        /// <summary>Folders a diagnostic asked to index, kept out of the owner's cache.</summary>
        private static List<string>? _diagnosticSeed;

        /// <summary>Message of the last failed .bak copy, empty when the last one worked.</summary>
        public static string LastBackupError { get; private set; } = string.Empty;

        /// <summary>Path of the last unreadable library.json moved aside, empty when none.</summary>
        public static string LastQuarantinePath { get; private set; } = string.Empty;

        /// <summary>Message of the last failed quarantine, empty when the last one worked.</summary>
        public static string LastQuarantineError { get; private set; } = string.Empty;

        /// <summary>True while an unreadable library.json still sits under the name Save uses.</summary>
        private static bool _quarantineBlocked;

        /// <summary>True while the catalog could not be read and Save must not replace it.</summary>
        public static bool SaveBlocked => _quarantineBlocked;

        public static LibraryCache Load()
        {
            LibraryCache cache;

            // The block belongs to the read that failed: a later run that can read the file
            // must be allowed to save again, and a test order cannot carry it forward.
            _quarantineBlocked = false;
            LastQuarantineError = string.Empty;

            try
            {
                if (!File.Exists(CacheFile))
                {
                    cache = new LibraryCache();
                }
                else
                {
                    string json = File.ReadAllText(CacheFile);
                    cache = JsonSerializer.Deserialize<LibraryCache>(json, Options) ?? new LibraryCache();
                }
            }
            catch (JsonException)
            {
                // An unreadable catalog must not stay under the name the next save uses:
                // the bytes move aside first, then the scan starts from an empty index.
                Quarantine();
                cache = new LibraryCache();
            }
            catch (Exception ex)
            {
                // A transient read error (a lock, a slow disk) is not corruption: the file
                // keeps its name, and a later run reads it again. Until then no save may
                // replace it: those bytes can still be the owner's only catalog.
                _quarantineBlocked = true;
                LogFailure("library unreadable", ex);
                cache = new LibraryCache();
            }

            if (cache.Folders.Count == 0 && _diagnosticSeed is not null)
            {
                cache.Folders = new List<string>(_diagnosticSeed);
            }

            return cache;
        }

        /// <summary>
        /// Gives the index a folder list without touching library.json. The library and reel
        /// diagnostics used to write that list into the owner's cache; now they hand it here
        /// and the store serves it from memory for the rest of the process.
        /// </summary>
        public static void Seed(IEnumerable<string> folders)
        {
            List<string> list = folders
                .Where(folder => !string.IsNullOrWhiteSpace(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (ProfileWrites.Refuse())
            {
                if (list.Count > 0)
                {
                    _diagnosticSeed = list;
                }

                return;
            }

            Save(new LibraryCache { Version = LibraryCache.CurrentVersion, Folders = list });
        }

        /// <summary>
        /// Keeps a dated copy of the catalog before a version change throws it away. The
        /// cache is rebuildable, but the backup makes the migration reversible by hand.
        /// </summary>
        public static void Backup()
        {
            if (ProfileWrites.Refuse())
            {
                return;
            }

            LastBackupError = string.Empty;

            try
            {
                if (!File.Exists(CacheFile))
                {
                    return;
                }

                File.Copy(CacheFile, CacheFile + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak", true);
            }
            catch (Exception ex)
            {
                // A failed backup must not stop the rescan, but it must not stay invisible:
                // the message goes to crash.log and to the library report.
                LastBackupError = ex.Message;
                LogFailure("library backup failed", ex);
            }
        }

        public static void Save(LibraryCache cache)
        {
            // Diagnostics read the catalog; they never write it. library.json is the owner's
            // file and a --toolstest run must not reserialize it just because a panel asked
            // for the library.
            if (ProfileWrites.Refuse())
            {
                return;
            }

            // A quarantine that failed left the unreadable catalog under this name: a write
            // here would destroy the only copy of the owner's library.
            if (SaveBlocked && File.Exists(CacheFile))
            {
                return;
            }

            string temp = CacheFile + ".tmp";

            try
            {
                string? dir = System.IO.Path.GetDirectoryName(CacheFile);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(cache, Options);
                File.WriteAllText(temp, json);

                // The swap is one step: a crash during the write cannot truncate the file.
                if (File.Exists(CacheFile))
                {
                    File.Replace(temp, CacheFile, null, true);
                }
                else
                {
                    File.Move(temp, CacheFile);
                }
            }
            catch (Exception)
            {
                // The cache is an optimisation; failing to write it must not break the app.
                // A failed swap leaves the new bytes in the .tmp, never in the catalog.
                TryDelete(temp);
            }
        }

        /// <summary>
        /// Moves a library.json that will not parse to library.json.corrupt-&lt;stamp&gt;. The
        /// bytes stay on disk for the owner, and the next save writes a new file instead of
        /// overwriting the only copy of the catalog.
        /// </summary>
        private static void Quarantine()
        {
            if (ProfileWrites.Refuse())
            {
                return;
            }

            try
            {
                if (!File.Exists(CacheFile))
                {
                    return;
                }

                string target = CacheFile + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(CacheFile, target);
                LastQuarantinePath = target;
                LastQuarantineError = string.Empty;
                _quarantineBlocked = false;
            }
            catch (Exception ex)
            {
                // The app already lost the catalog; a failed rename must not crash it, but
                // it must stop Save from writing over the file that kept the bytes.
                _quarantineBlocked = true;
                LastQuarantineError = ex.Message;
                LogFailure("library quarantine failed", ex);
            }
        }

        /// <summary>Removes a temp file a failed swap left behind; it is never the catalog.</summary>
        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // A leftover .tmp is harmless: the next save writes over it.
            }
        }

        /// <summary>Appends one failure to crash.log; a log that cannot be written is a no-op.</summary>
        private static void LogFailure(string what, Exception error)
        {
            // A diagnostic must leave the owner's profile exactly as it found it, and crash.log
            // is part of that profile.
            if (ProfileWrites.Suppressed)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(ProfilePaths.Directory);
                File.AppendAllText(
                    ProfilePaths.File("crash.log"),
                    DateTime.Now.ToString("s") + " " + what + Environment.NewLine +
                    error + Environment.NewLine + Environment.NewLine);
            }
            catch (Exception)
            {
                // Logging must never make a failure worse.
            }
        }
    }

    public enum LibSection
    {
        Songs,
        Artists,
        Albums,
        Genres,
        Recent,
        MostPlayed,
        Rip,
        Burn,
        Sync
    }

    /// <summary>One row of the left navigation pane.</summary>
    public sealed class NavEntry
    {
        public NavEntry(string label, string glyph, LibSection section)
        {
            Label = label;
            Glyph = glyph;
            Section = section;
        }

        public string Label { get; internal set; }

        public string Glyph { get; }

        public LibSection Section { get; }
    }

    /// <summary>
    /// A displayed library row. The same shape serves track rows and group rows
    /// (artist / album / genre), so one item template covers every view.
    /// </summary>
    public sealed class LibraryRow : INotifyPropertyChanged
    {
        private bool _isCurrent;

        /// <summary>
        /// True for the row of the track selected in the playlist pane on the right, so the
        /// library table marks it the way MediaMonkey and WMP Legacy do.
        /// </summary>
        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent == value)
                {
                    return;
                }

                _isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Title { get; set; } = string.Empty;

        /// <summary>Track number, or its position in the list when the file carries none.</summary>
        public string Number { get; set; } = string.Empty;

        public string Secondary { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        public string Meta { get; set; } = string.Empty;

        public string Composer { get; set; } = string.Empty;

        public string ParentalRating { get; set; } = string.Empty;

        public string SizeText { get; set; } = string.Empty;

        public string TypeText { get; set; } = string.Empty;

        public string BitRateText { get; set; } = string.Empty;

        /// <summary>Sample rate, bit depth and channel layout; empty when the file omits them.</summary>
        public string SampleRateText { get; set; } = string.Empty;

        public string BitsText { get; set; } = string.Empty;

        public string ChannelsText { get; set; } = string.Empty;

        public string ArtPath { get; set; } = string.Empty;

        /// <summary>Star string for the rating column; empty when nothing is rated.</summary>
        public string RatingStars { get; set; } = string.Empty;

        private ImageSource? _art;
        private ImageSource? _tileArt;

        /// <summary>Cover for the compact row thumbnails, resolved on first use.</summary>
        public ImageSource? Art => _art ??= Artwork.ForTrack(ArtPath, 96);

        /// <summary>Higher-resolution cover for the album / artist tiles.</summary>
        public ImageSource? TileArt => _tileArt ??= Artwork.ForTrack(ArtPath, Artwork.TileWidth);

        /// <summary>Subtitle under a tile: the artist, or the track count for artist tiles.</summary>
        public string TileCaption => string.IsNullOrWhiteSpace(Secondary) ? Meta : Secondary;

        public bool IsGroup { get; set; }

        public string GroupKey { get; set; } = string.Empty;

        public LibraryTrack? Track { get; set; }
    }
}
