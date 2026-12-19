using System;
using System.Runtime.InteropServices;

namespace WmpDark
{
    /// <summary>
    /// Thin, defensive wrapper over the late-bound Windows Media Player object model.
    /// Every call into COM is guarded: a media engine that is mid-teardown, or a
    /// property that a given WMP build does not expose, must never take down the UI.
    /// Sequencing (next / previous / shuffle / repeat) is deliberately NOT delegated
    /// to the engine's own playlist so it stays predictable.
    /// </summary>
    internal sealed class WmpEngine
    {
        private readonly dynamic _wmp;

        public WmpEngine(object ocxObject)
        {
            _wmp = ocxObject;
        }

        public void Initialize()
        {
            Guard(() => _wmp.uiMode = "none");
            Guard(() => _wmp.stretchToFit = true);
            Guard(() => _wmp.enableContextMenu = false);
            Guard(() => _wmp.settings.autoStart = true);
            Guard(() => _wmp.settings.volume = 70);
        }

        public string Version
        {
            get
            {
                try { return (string)_wmp.versionInfo ?? "unknown"; }
                catch (Exception) { return "unknown"; }
            }
        }

        // ---------- transport ----------

        public void Open(string path) => Guard(() => _wmp.URL = path);

        public void Play() => Guard(() => _wmp.controls.play());

        public void Pause() => Guard(() => _wmp.controls.pause());

        public void Stop() => Guard(() => _wmp.controls.stop());

        /// <summary>1 stopped, 2 paused, 3 playing, 4 fast-forward, 5 rewind, 6 buffering,
        /// 7 waiting, 8 media ended, 9 transitioning, 10 ready, 11 reconnecting.</summary>
        public int PlayState
        {
            get
            {
                try { return (int)_wmp.playState; }
                catch (Exception) { return 0; }
            }
        }

        public bool IsPlaying => PlayState == 3;

        public double Position
        {
            get
            {
                try { return (double)_wmp.controls.currentPosition; }
                catch (Exception) { return 0; }
            }
        }

        public double Duration
        {
            get
            {
                try { return (double)_wmp.currentMedia.duration; }
                catch (Exception) { return 0; }
            }
        }

        public void Seek(double seconds) => Guard(() => _wmp.controls.currentPosition = seconds);

        // ---------- audio ----------

        public int Volume
        {
            get
            {
                try { return (int)_wmp.settings.volume; }
                catch (Exception) { return 0; }
            }
            set => Guard(() => _wmp.settings.volume = Math.Clamp(value, 0, 100));
        }

        public bool Mute
        {
            get
            {
                try { return (bool)_wmp.settings.mute; }
                catch (Exception) { return false; }
            }
            set => Guard(() => _wmp.settings.mute = value);
        }

        // ---------- current media ----------

        public string CurrentUrl
        {
            get
            {
                try { return (string)_wmp.currentMedia.sourceURL ?? string.Empty; }
                catch (Exception) { return string.Empty; }
            }
        }

        public string CurrentTitle
        {
            get
            {
                try
                {
                    string tagged = (string)_wmp.currentMedia.getItemInfo("Title");
                    if (!string.IsNullOrWhiteSpace(tagged)) return tagged;
                }
                catch (Exception) { }

                try { return (string)_wmp.currentMedia.name ?? string.Empty; }
                catch (Exception) { return string.Empty; }
            }
        }

        public string CurrentArtist
        {
            get
            {
                try
                {
                    string artist = (string)_wmp.currentMedia.getItemInfo("Artist");
                    if (string.IsNullOrWhiteSpace(artist))
                    {
                        artist = (string)_wmp.currentMedia.getItemInfo("WM/AlbumArtist");
                    }

                    return artist ?? string.Empty;
                }
                catch (Exception) { return string.Empty; }
            }
        }

        public string CurrentAlbum
        {
            get
            {
                try { return (string)_wmp.currentMedia.getItemInfo("AlbumTitle") ?? string.Empty; }
                catch (Exception) { return string.Empty; }
            }
        }

        /// <summary>
        /// Reads title / artist / length for a file without starting playback.
        /// </summary>
        public MediaInfo Describe(string path)
        {
            try
            {
                dynamic media = _wmp.newMedia(path);
                string title = TryInfo(media, "Title");
                string artist = TryInfo(media, "Artist");
                if (string.IsNullOrWhiteSpace(artist)) artist = TryInfo(media, "WM/AlbumArtist");
                string album = TryInfo(media, "AlbumTitle");
                string genre = TryInfo(media, "Genre");
                string year = TryInfo(media, "WM/Year");
                double duration = 0;
                try { duration = (double)media.duration; } catch (Exception) { }

                return new MediaInfo(title, artist, album, genre, year, duration);
            }
            catch (Exception)
            {
                return new MediaInfo(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, 0);
            }
        }

        private static string TryInfo(dynamic media, string name)
        {
            try
            {
                var value = (string)media.getItemInfo(name);
                return value ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        // ---------- library probe ----------

        /// <summary>
        /// Reports what the media library (wmdb catalog) exposes on this machine and, crucially,
        /// which access pattern reaches playlist items through IDispatch.
        /// </summary>
        public string Probe()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("version=" + Version);

            try
            {
                dynamic collection = _wmp.mediaCollection;
                sb.AppendLine("catalog=ok");

                dynamic all = collection.getAll();
                int count = (int)all.count;
                sb.AppendLine("allCount=" + count);

                if (count > 0)
                {
                    sb.AppendLine("itemMethod=" + SampleItem(all, 0, 0));
                    sb.AppendLine("itemGetMethod=" + SampleItem(all, 0, 1));
                    sb.AppendLine("itemIndexer=" + SampleItem(all, 0, 2));
                }

                dynamic artists = collection.getAttributeStringCollection("Artist", "audio");
                int artistCount = (int)artists.count;
                sb.AppendLine("artistCount=" + artistCount);
                if (artistCount > 0)
                {
                    sb.AppendLine("artist0Method=" + SampleString(artists, 0, 0));
                    sb.AppendLine("artist0GetMethod=" + SampleString(artists, 0, 1));
                    sb.AppendLine("artist0Indexer=" + SampleString(artists, 0, 2));
                }

                sb.AppendLine("albumCount=" + SafeCount(() => (int)collection.getAttributeStringCollection("Album", "audio").count));
                sb.AppendLine("genreCount=" + SafeCount(() => (int)collection.getAttributeStringCollection("Genre", "audio").count));
                sb.AppendLine("libraryPlaylists=" + SafeCount(() => (int)_wmp.playlistCollection.getAll().count));
            }
            catch (Exception ex)
            {
                sb.AppendLine("catalog=FAILED " + ex.GetType().Name + ": " + Flatten(ex.Message));
            }

            return sb.ToString();
        }

        private static string SafeCount(Func<int> read)
        {
            try { return read().ToString(); }
            catch (Exception ex) { return "FAIL " + ex.GetType().Name; }
        }

        private static string Flatten(string? message)
        {
            return (message ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        }

        /// <summary>pattern: 0 = Item(i), 1 = get_Item(i), 2 = indexer [i].</summary>
        private static string SampleItem(dynamic playlist, int index, int pattern)
        {
            try
            {
                object item = pattern switch
                {
                    0 => playlist.Item(index),
                    1 => playlist.get_Item(index),
                    _ => playlist[index]
                };

                dynamic media = item;
                string name = (string)media.name;
                string artist = (string)media.getItemInfo("Artist");
                string album = (string)media.getItemInfo("AlbumTitle");
                double duration = 0;
                try { duration = (double)media.duration; } catch (Exception) { }

                return $"ok name='{name}' artist='{artist}' album='{album}' dur={duration:0}";
            }
            catch (Exception ex)
            {
                return "FAIL " + ex.GetType().Name + ": " + Flatten(ex.Message);
            }
        }

        private static string SampleString(dynamic strings, int index, int pattern)
        {
            try
            {
                string value = pattern switch
                {
                    0 => strings.Item(index),
                    1 => strings.get_Item(index),
                    _ => strings[index]
                };

                return "ok '" + value + "'";
            }
            catch (Exception ex)
            {
                return "FAIL " + ex.GetType().Name + ": " + Flatten(ex.Message);
            }
        }

        // ---------- plumbing ----------

        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (COMException)
            {
                // Engine not ready, shutting down, or property unsupported on this build.
            }
            catch (Exception)
            {
                // Never let a media-engine hiccup surface as a UI crash.
            }
        }
    }

    internal readonly struct MediaInfo
    {
        public MediaInfo(string title, string artist, string album, string genre, string year, double duration)
        {
            Title = title;
            Artist = artist;
            Album = album;
            Genre = genre;
            Year = year;
            Duration = duration;
        }

        public string Title { get; }

        public string Artist { get; }

        public string Album { get; }

        public string Genre { get; }

        public string Year { get; }

        public double Duration { get; }
    }
}
