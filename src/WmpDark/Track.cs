using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;

namespace WmpDark
{
    /// <summary>
    /// One entry in the playlist pane. Metadata is read from the engine when the
    /// file is added, so the list does not need change notification afterwards.
    /// </summary>
    public sealed class Track : INotifyPropertyChanged
    {
        private string _title;
        private string _artist;
        private string _durationText;

        public Track(string path)
        {
            Path = path;
            FileName = System.IO.Path.GetFileNameWithoutExtension(path);
            _title = FileName;
            _artist = "";
            _durationText = "";
        }

        public string Path { get; }

        public string FileName { get; }

        public string Title
        {
            get => _title;
            set
            {
                if (_title == value) return;
                _title = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
            }
        }

        public string Artist
        {
            get => _artist;
            set
            {
                if (_artist == value) return;
                _artist = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Artist)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ArtistLine)));
            }
        }

        public string DurationText
        {
            get => _durationText;
            set
            {
                if (_durationText == value) return;
                _durationText = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationText)));
            }
        }

        public string ArtistLine => string.IsNullOrWhiteSpace(Artist) ? "Unknown artist" : Artist;

        public event PropertyChangedEventHandler? PropertyChanged;

        private ImageSource? _art;

        /// <summary>Cover from the track's folder, resolved once and reused by the row template.</summary>
        public ImageSource? Art => _art ??= Artwork.ForTrack(Path, 64);
    }

    internal static class MediaFiles
    {
        /// <summary>
        /// Extensions the legacy WMP engine is expected to handle out of the box. Playlists and
        /// metafiles (m3u, wpl, asx, wvx, wax) are deliberately absent: they are not audio, so a
        /// scan that listed them added a nameless 0:00 "track" for every playlist file. Playlists
        /// enter through Load instead.
        /// </summary>
        public static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wma", ".wav", ".flac", ".m4a", ".aac", ".alac", ".adt", ".adts",
            ".ogg", ".opus", ".ape",
            ".wmv", ".asf", ".avi", ".mp4", ".m4v", ".mov", ".mpg", ".mpeg", ".mpe",
            ".m1v", ".m2ts", ".m2t", ".3gp", ".3g2", ".mid", ".midi", ".rmi",
            ".aif", ".aifc", ".aiff", ".au", ".snd"
        };

        public static bool IsMedia(string path)
        {
            return Extensions.Contains(System.IO.Path.GetExtension(path));
        }

        public static IEnumerable<string> FromFolder(string folder, bool recursive)
        {
            if (!Directory.Exists(folder))
            {
                yield break;
            }

            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            string[] files;
            try
            {
                files = Directory.GetFiles(folder, "*.*", option);
            }
            catch (Exception)
            {
                yield break;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                if (IsMedia(file))
                {
                    yield return file;
                }
            }
        }

        public static string FormatTime(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            {
                seconds = 0;
            }

            var span = TimeSpan.FromSeconds(seconds);

            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes}:{span.Seconds:00}";
        }

        /// <summary>Converts a local path to the file:// form the engine reports as sourceURL.</summary>
        public static string ToUrl(string path)
        {
            try
            {
                return new Uri(path).AbsoluteUri;
            }
            catch (Exception)
            {
                return path;
            }
        }
    }
}
