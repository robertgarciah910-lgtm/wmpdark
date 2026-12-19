using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace WmpDark
{
    /// <summary>
    /// Fills artist / album / year from the folder layout when a file carries no such tag.
    /// WAVs ripped by WMP hold only a title and (often) an artist, so without this every
    /// album collapses into one "Unknown album" group and untagged files pile up under a
    /// single "Unknown artist" entry. Tagged files are never overridden.
    /// </summary>
    internal static class FolderTags
    {
        /// <summary>Folder names that describe a container, not an artist or an album.</summary>
        private static readonly HashSet<string> GenericNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cd rips", "cdrips", "cd rip", "cd-rips", "cds", "rips", "music", "musica", "música",
            "misc", "miscellaneous", "otros", "mp3", "audio", "media", "downloads", "new folder",
            "albums", "tracks", "songs", "canciones", "various", "various artists", "varios",
            "varios artistas", "my music", "pistas", "pistas originales", "secular", "still working",
            "kctrips", "desktop", "documents", "incoming", "temp", "a y a", "sin clasificar",
            "unsorted", "videos", "shared music"
        };

        private static readonly Regex YearSuffix = new Regex(@"\s*[\[\(](\d{4})[\]\)]\s*$", RegexOptions.Compiled);

        private static readonly Regex LeadingTrackNumber = new Regex(@"^\s*\d{1,3}[\s\.\-_\)]+", RegexOptions.Compiled);

        public static void Fill(LibraryTrack track)
        {
            // WAV genre tags can carry several values separated by line breaks; keep the first.
            track.Genre = FirstLine(track.Genre);

            bool needArtist = string.IsNullOrWhiteSpace(track.Artist);
            bool needAlbum = string.IsNullOrWhiteSpace(track.Album);
            bool needYear = string.IsNullOrWhiteSpace(track.Year);

            if (!needArtist && !needAlbum && !needYear)
            {
                return;
            }

            string taggedArtist = track.Artist;

            Infer(track.Path, track.Album, out string artist, out string album, out string year);

            if (needAlbum && album.Length > 0)
            {
                track.Album = album;
            }

            if (needArtist && artist.Length > 0)
            {
                track.Artist = artist;
            }

            if (needYear && year.Length > 0)
            {
                track.Year = year;
            }

            track.Album = TrimRepeatedArtist(track.Album, taggedArtist, artist);
        }

        /// <summary>
        /// Drops a performer name the folder repeats inside the album title, in either order:
        /// "Marcos Witt - 25 Conmemorativo" and "Crown Him - Graham Kendrick" both end up as
        /// just the album name.
        /// </summary>
        private static string TrimRepeatedArtist(string album, string taggedArtist, string folderArtist)
        {
            string current = album.Trim();
            if (current.Length == 0)
            {
                return album;
            }

            foreach (string candidate in new[] { taggedArtist, folderArtist })
            {
                string name = (candidate ?? string.Empty).Trim();
                if (name.Length < 2)
                {
                    continue;
                }

                string prefix = name + " - ";
                if (current.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
                {
                    string trimmed = current.Substring(prefix.Length).Trim();
                    if (trimmed.Length > 0)
                    {
                        current = trimmed;
                        continue;
                    }
                }

                string suffix = " - " + name;
                if (current.EndsWith(suffix, StringComparison.CurrentCultureIgnoreCase))
                {
                    string trimmed = current.Substring(0, current.Length - suffix.Length).Trim();
                    if (trimmed.Length > 0)
                    {
                        current = trimmed;
                    }
                }
            }

            return current;
        }

        /// <summary>
        /// Reads artist / album / year out of a path like
        /// <c>Music\A y A\CD Rips\Danilo Montero\ADMIRABLE\01 Track.wav</c> or
        /// <c>Music\A y A\CD Rips\Brooklyn Tabernacle Choir - Sólo a Él [1994]\01 Track.wav</c>.
        /// A rip container can also hold <c>Album - Artist</c>; the tags decide when they can.
        /// </summary>
        private static void Infer(string path, string taggedAlbum, out string artist, out string album, out string year)
        {
            artist = string.Empty;
            album = string.Empty;
            year = string.Empty;

            string folder = Parent(path);
            if (folder.Length == 0)
            {
                return;
            }

            string name = Path.GetFileName(folder);
            string parentName = Path.GetFileName(Parent(folder));

            if (IsGenericName(parentName) && SplitArtistAlbum(name, out string splitArtist, out string splitAlbum))
            {
                // The folder itself holds "Artist - Album", e.g. inside a "CD Rips" container,
                // but some rips name it the other way round ("All Nations Worship - Mark Conner").
                // When the tags already give the album and it is the left half, the right half is
                // the performer, so the artist is not the album title repeated back.
                bool albumFirst = splitArtist.Length > 0
                                  && string.Equals((taggedAlbum ?? string.Empty).Trim(), splitArtist,
                                      StringComparison.CurrentCultureIgnoreCase);

                if (albumFirst)
                {
                    artist = TakeYear(splitAlbum, ref year);
                    album = splitArtist;
                }
                else
                {
                    artist = splitArtist;
                    album = splitAlbum;
                }
            }
            else if (!IsGenericName(name))
            {
                album = name;
                artist = IsGenericName(parentName) ? string.Empty : parentName;
            }

            album = TakeYear(album, ref year);

            if (year.Length == 0)
            {
                TakeYear(name, ref year);
            }

            if (artist.Length == 0)
            {
                artist = ArtistFromFileName(path);
            }
        }

        private static string Parent(string path)
        {
            try
            {
                return Path.GetDirectoryName(path) ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>True for container names such as "CD Rips" or "Varios artists".</summary>
        internal static bool IsGenericName(string name)
        {
            return string.IsNullOrWhiteSpace(name) || GenericNames.Contains(name.Trim());
        }

        private static bool SplitArtistAlbum(string name, out string artist, out string album)
        {
            artist = string.Empty;
            album = string.Empty;

            int dash = name.IndexOf(" - ", StringComparison.Ordinal);
            if (dash <= 1 || dash >= name.Length - 3)
            {
                return false;
            }

            string left = name.Substring(0, dash).Trim();
            string right = name.Substring(dash + 3).Trim();

            if (left.Length < 2 || right.Length < 2 || left.Split(' ').Length > 6)
            {
                return false;
            }

            artist = left;
            album = right;
            return true;
        }

        /// <summary>Pulls a trailing "[1994]" or "(1994)" off a name and returns the rest.</summary>
        private static string TakeYear(string value, ref string year)
        {
            Match match = YearSuffix.Match(value);
            if (!match.Success)
            {
                return value.Trim();
            }

            if (year.Length == 0)
            {
                year = match.Groups[1].Value;
            }

            return YearSuffix.Replace(value, string.Empty).Trim();
        }

        /// <summary>Last resort: "01 Abel Brito - Gloria Aleluya.wav" names its artist first.</summary>
        private static string ArtistFromFileName(string path)
        {
            string file = Path.GetFileNameWithoutExtension(path);
            file = LeadingTrackNumber.Replace(file, string.Empty).Trim();

            int dash = file.IndexOf(" - ", StringComparison.Ordinal);
            if (dash <= 1)
            {
                return string.Empty;
            }

            string left = file.Substring(0, dash).Trim();

            // A short, digit-free left side is a performer; anything longer is usually a title.
            if (left.Length < 2 || left.Length > 40 || left.Split(' ').Length > 4)
            {
                return string.Empty;
            }

            foreach (char c in left)
            {
                if (char.IsDigit(c))
                {
                    return string.Empty;
                }
            }

            return left;
        }

        private static string FirstLine(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string text = value.Replace("\r\n", "\n").Replace('\r', '\n');
            int cut = text.IndexOf('\n');
            if (cut >= 0)
            {
                text = text.Substring(0, cut);
            }

            return text.Trim();
        }
    }
}
