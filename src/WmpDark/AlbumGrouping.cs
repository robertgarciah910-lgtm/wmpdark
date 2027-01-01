using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WmpDark
{
    /// <summary>
    /// Album grouping, shared by the library view, the cache and the diagnostics.
    ///
    /// An album is identified by its title plus an album group, never by the track artist:
    /// a compilation therefore stays one album however many performers it lists. The group
    /// is the album artist when the tags carry one, and otherwise the file's folder (or that
    /// folder's parent when the folder is a "Disc 1" / "CD 2" container).
    ///
    /// Titles are compared after trimming, collapsing whitespace, NFC, folding accents and
    /// case, and unifying the apostrophe and dash characters taggers write differently.
    /// </summary>
    public static class AlbumGrouping
    {
        /// <summary>Localisation key for the performer line of a compilation.</summary>
        public const string VariousArtistsKey = "Various artists";

        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        // "Disc 1" / "CD2" / "Disco 3", and also "Album, Disc 1", which is how the
        // Glorificate rip names its disc folders.
        private static readonly Regex DiscFolderName = new Regex(
            @"^(?:.*[,\-–—]\s*)?(?:disc|disk|cd|disco)\s*[-_.# ]?\s*(\d{1,2})$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Some taggers copy the file's track number into the album artist.
        private static readonly Regex LeadingTrackNumber = new Regex(
            @"^\s*\d{1,3}\s*[.\-_)]\s*",
            RegexOptions.Compiled);

        private static readonly Regex DiscTitleSuffix = new Regex(
            @"(?:^|\s)[,\-–—]?\s*\(?(?:disc|disk|cd|disco)\s*\d{1,2}\)?\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The comparison form of a title, performer or folder name.</summary>
        public static string Fold(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string text = value.Normalize(NormalizationForm.FormC);
            var normalized = new StringBuilder(text.Length);

            foreach (char c in text)
            {
                switch (c)
                {
                    case '\u2018':
                    case '\u2019':
                    case '\u02BC':
                    case '\u2032':
                    case '`':
                    case '\u00B4':
                        normalized.Append('\'');
                        break;

                    case '\u2010':
                    case '\u2011':
                    case '\u2012':
                    case '\u2013':
                    case '\u2014':
                    case '\u2015':
                    case '\u2212':
                        normalized.Append('-');
                        break;

                    case '\u00A0':
                    case '\u2007':
                    case '\u202F':
                        normalized.Append(' ');
                        break;

                    default:
                        normalized.Append(char.IsWhiteSpace(c) ? ' ' : c);
                        break;
                }
            }

            string flat = Whitespace.Replace(normalized.ToString(), " ").Trim();

            var folded = new StringBuilder(flat.Length);
            foreach (char c in flat.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    folded.Append(c);
                }
            }

            return folded.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        }

        /// <summary>
        /// The folder that stands for an album: the file's own folder, or its parent when that
        /// folder is a "Disc N" / "CD N" / "Disco N" container.
        /// </summary>
        public static string GroupFolder(string path) => ReleaseFolder(path);

        /// <summary>
        /// The disc number carried by the file's "Disc N" / "CD N" / "Disco N" folder, or 0
        /// when the file is not inside one. WAV rips often leave the disc tag empty while
        /// their folder still knows which disc of the set they belong to.
        /// </summary>
        public static int FolderDiscNumber(string path)
        {
            string folder = DirectoryOf(path);

            for (int guard = 0; guard < 6 && folder.Length > 0; guard++)
            {
                string name = Path.GetFileName(folder).Trim();
                Match match = DiscFolderName.Match(name);
                if (!match.Success)
                {
                    break;
                }

                if (int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    && number > 0)
                {
                    return number;
                }

                folder = DirectoryOf(folder);
            }

            return 0;
        }

        /// <summary>
        /// Climbs out of disc containers. Rips often nest the disc folder inside a folder of
        /// the same name, so the climb repeats until a folder is not a disc container.
        /// </summary>
        private static string ReleaseFolder(string path)
        {
            string folder = DirectoryOf(path);

            for (int guard = 0; guard < 6 && folder.Length > 0; guard++)
            {
                string name = Path.GetFileName(folder).Trim();
                if (!DiscFolderName.IsMatch(name))
                {
                    break;
                }

                string parent = DirectoryOf(folder);
                if (parent.Length == 0)
                {
                    break;
                }

                folder = parent;
            }

            return folder;
        }

        /// <summary>
        /// The title an album is shown and keyed under. A track inside a "Disc N" folder takes
        /// the release folder's name, because taggers often write the disc into the title
        /// ("Glorifícate - Disc 1", "Song 4 Worship; Glorificate, Disc 2") and the discs of one
        /// set must still meet in a single album.
        /// </summary>
        public static string AlbumTitle(LibraryTrack track)
        {
            string release = ReleaseFolderTitle(track.Path);
            return release.Length > 0 ? release : track.AlbumLine;
        }

        private static string ReleaseFolderTitle(string path)
        {
            string own = DirectoryOf(path);
            string release = ReleaseFolder(path);

            // Only a disc container takes its title from above; every other album keeps the tag.
            if (release.Length == 0 || string.Equals(release, own, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            string name = Path.GetFileName(release).Trim();

            // "CD Rips" and friends say nothing about the release, so keep the tag title.
            return FolderTags.IsGenericName(name) ? string.Empty : name;
        }

        /// <summary>
        /// True when the folder names a release rather than a container such as "CD Rips".
        /// </summary>
        private static bool IsReleaseFolder(string folder) =>
            folder.Length > 0 && !FolderTags.IsGenericName(Path.GetFileName(folder).Trim());

        /// <summary>
        /// The folder that stands for an album, or the album artist for files that sit loose
        /// in a container folder. Never a track artist.
        ///
        /// A release folder wins over the album artist tag because that tag is not reliable
        /// across the files of one rip: some tracks carry it, others do not, a few carry it
        /// with a track number glued on ("05. Paulino Bernal") or written in another encoding.
        /// Keying off it tore single rips into two or three albums in the album view.
        /// </summary>
        public static string AlbumGroup(LibraryTrack track)
        {
            string folder = GroupFolder(track.Path);

            if (IsReleaseFolder(folder))
            {
                return "folder:" + Fold(folder);
            }

            string albumArtist = Fold(track.AlbumArtist);
            if (albumArtist.Length > 0)
            {
                return "albumartist:" + albumArtist;
            }

            return "folder:" + Fold(folder);
        }

        /// <summary>The key two tracks must share to be the same album.</summary>
        public static string Key(LibraryTrack track)
        {
            string group = AlbumGroup(track);

            // A release folder is one album whatever its tag titles say, so the folder alone
            // identifies it; a track that writes "Album" where the rest write
            // "Artist - Album" must not reopen the album beside itself.
            if (IsReleaseFolder(GroupFolder(track.Path)))
            {
                return group;
            }

            return Fold(AlbumTitle(track)) + "\u0001" + group;
        }

        /// <summary>
        /// The title shown for an album: the one most of its files carry, so a track whose
        /// tag omits the "Artist - " prefix cannot rename the release.
        /// </summary>
        public static string AlbumTitle(IEnumerable<LibraryTrack> tracks)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var spelling = new Dictionary<string, string>(StringComparer.Ordinal);
            string fallback = string.Empty;

            foreach (LibraryTrack track in tracks)
            {
                string title = AlbumTitle(track).Trim();
                if (title.Length == 0)
                {
                    continue;
                }

                if (fallback.Length == 0)
                {
                    fallback = title;
                }

                string key = Fold(title);
                counts[key] = counts.TryGetValue(key, out int seen) ? seen + 1 : 1;
                if (!spelling.ContainsKey(key))
                {
                    spelling[key] = title;
                }
            }

            if (counts.Count == 0)
            {
                return fallback;
            }

            string best = counts.OrderByDescending(pair => pair.Value).Select(pair => pair.Key).First();
            return spelling[best];
        }

        /// <summary>
        /// Performer shown under the album: the album artist, "Various artists" when the
        /// compilation flag is set or the tracks name more than one performer, or the one
        /// performer the album has.
        ///
        /// The album artist of most of the files wins, so one stray tag (a track numbered
        /// "05. Paulino Bernal" or written in a broken encoding) cannot title the album.
        /// </summary>
        public static string DisplayArtist(IEnumerable<LibraryTrack> tracks)
        {
            List<LibraryTrack> list = tracks as List<LibraryTrack> ?? tracks.ToList();

            string common = list
                .Select(track => (track.AlbumArtist ?? string.Empty).Trim())
                .Select(albumArtist => LeadingTrackNumber.Replace(albumArtist, string.Empty).Trim())
                .Where(albumArtist => albumArtist.Length > 0)
                .GroupBy(albumArtist => Fold(albumArtist), StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .Select(group => group.First())
                .FirstOrDefault() ?? string.Empty;

            if (common.Length > 0)
            {
                return common;
            }

            if (list.Any(track => track.Compilation))
            {
                return Loc.T(VariousArtistsKey);
            }

            List<string> artists = list
                .Select(track => (track.Artist ?? string.Empty).Trim())
                .Where(artist => artist.Length > 0)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (artists.Count > 1)
            {
                return Loc.T(VariousArtistsKey);
            }

            return artists.Count == 1 ? artists[0] : "Unknown artist";
        }

        // A single Artist tag often lists a whole line-up: "A, B & C", "A y B", "A feat. B".
        private static readonly Regex ArtistSeparator = new Regex(
            @"\s*[;,&]\s*|\s+/\s+|\s+(?:feat|ft)\.?\s+|\s+y\s+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The performers a track credits, one per name: an "A, B & C" line-up is split, and
        /// the track number some taggers glue onto the field ("05. Paulino Bernal") is
        /// dropped, so a track files under each of its artists instead of under the whole
        /// string as one invented act.
        /// </summary>
        public static List<string> ArtistNames(LibraryTrack track)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (string part in ArtistSeparator.Split(track.Artist ?? string.Empty))
            {
                string name = CleanArtist(part);

                if (name.Length > 0 && seen.Add(ArtistKey(name)))
                {
                    names.Add(name);
                }
            }

            if (names.Count == 0)
            {
                names.Add("Unknown artist");
            }

            return names;
        }

        private static string CleanArtist(string value)
        {
            string name = LeadingTrackNumber.Replace(Whitespace.Replace(value, " ").Trim(), string.Empty);
            return name.Trim(' ', ',', ';', '&', '/', '|', '-', '\u2013', '\u2014');
        }

        // Genre tags list several styles the same way an artist tag lists a line-up:
        // "Latin, Pop", "Pop; Gospel".
        private static readonly Regex GenreSeparator = new Regex(@"\s*[;,|]\s*", RegexOptions.Compiled);

        /// <summary>The styles a track is filed under, one per name, split like an artist list.</summary>
        public static List<string> GenreNames(LibraryTrack track)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (string part in GenreSeparator.Split(track.Genre ?? string.Empty))
            {
                string name = Whitespace.Replace(part, " ").Trim(' ', ',', ';', '|');

                if (name.Length > 0 && seen.Add(NameKey(name)))
                {
                    names.Add(name);
                }
            }

            if (names.Count == 0)
            {
                names.Add("Unknown genre");
            }

            return names;
        }

        /// <summary>
        /// Comparison key for one name: case, accents, spacing and punctuation ignored, so
        /// "Luis Enrique Espinosa" and "LUIS ENRIQUE ESPINOSA", or "Paulino Bernal Jr."
        /// and "Paulino Bernal Jr", are one artist, and "Latin Pop" and "Latin, Pop" the
        /// same genre.
        /// </summary>
        public static string NameKey(string name)
        {
            string flat = Fold(name);
            var key = new StringBuilder(flat.Length);

            foreach (char c in flat)
            {
                if (char.IsLetterOrDigit(c))
                {
                    key.Append(c);
                }
                else if (c == '&')
                {
                    // "Alabanza & Adoración" and "Alabanza y Adoración" are one genre.
                    key.Append(" y ");
                }
                else if (c == ' ' || c == '-')
                {
                    key.Append(' ');
                }
            }

            return Whitespace.Replace(key.ToString(), " ").Trim();
        }

        public static string ArtistKey(string name) => NameKey(name);

        public static string GenreKey(string name) => NameKey(name);

        /// <summary>True when the track credits the artist the artist view is showing.</summary>
        public static bool ArtistMatches(LibraryTrack track, string key) =>
            ArtistNames(track).Any(name => string.Equals(ArtistKey(name), key, StringComparison.Ordinal));

        /// <summary>True when the track is filed under the genre the genre view is showing.</summary>
        public static bool GenreMatches(LibraryTrack track, string key) =>
            GenreNames(track).Any(name => string.Equals(GenreKey(name), key, StringComparison.Ordinal));

        /// <summary>How many different performers the library names, line-ups split apart.</summary>
        public static int CountArtists(IEnumerable<LibraryTrack> tracks) =>
            tracks.SelectMany(ArtistNames).Select(ArtistKey).Distinct(StringComparer.Ordinal).Count();

        /// <summary>How many different genres the library names, lists split apart.</summary>
        public static int CountGenres(IEnumerable<LibraryTrack> tracks) =>
            tracks.SelectMany(GenreNames).Select(GenreKey).Distinct(StringComparer.Ordinal).Count();

        // Small words that stay lower case in the middle of a name.
        private static readonly HashSet<string> LowercaseWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "de", "del", "la", "las", "los", "el", "y", "e", "a", "al", "en",
            "the", "of", "and", "von", "van", "der", "di", "da"
        };

        private static readonly HashSet<string> RomanNumerals = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix", "x"
        };

        /// <summary>
        /// A name written all in capitals ("EDGAR ROCHA", "GOSPEL") in normal casing; a name
        /// that already has a lower-case letter is left exactly as it was tagged.
        /// </summary>
        public static string TitleCase(string name)
        {
            if (name.Length == 0 || name.Any(char.IsLower))
            {
                return name;
            }

            string[] words = name.Split(' ');
            var fixedCase = new StringBuilder(name.Length);

            for (int i = 0; i < words.Length; i++)
            {
                if (i > 0)
                {
                    fixedCase.Append(' ');
                }

                fixedCase.Append(WordCase(words[i], i == 0));
            }

            return fixedCase.ToString();
        }

        private static string WordCase(string word, bool first)
        {
            string bare = word.Trim('.', ',', '\'', '(', ')');

            if (!first && LowercaseWords.Contains(bare))
            {
                return word.ToLowerInvariant();
            }

            if (RomanNumerals.Contains(bare))
            {
                return word.ToUpperInvariant();
            }

            var cased = new StringBuilder(word.Length);
            bool startOfWord = true;

            foreach (char c in word)
            {
                cased.Append(startOfWord ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
                startOfWord = !char.IsLetterOrDigit(c) && c != '\'';
            }

            return cased.ToString();
        }

        /// <summary>True when the title ends in a ", Disc 2" / " (CD 1)" style suffix.</summary>
        public static bool HasDiscTitleSuffix(string? album) =>
            !string.IsNullOrWhiteSpace(album) && DiscTitleSuffix.IsMatch(album!.Trim());

        /// <summary>
        /// Titles that differ only by a trailing disc suffix are reported, not merged: a
        /// guess at "Album, Disc 1" + "Album, Disc 2" could join unrelated releases.
        /// </summary>
        public static List<string> FindDiscSuffixSplits(IEnumerable<LibraryTrack> tracks)
        {
            var found = new List<string>();

            // Taggers that write the disc into the album title disagree between the discs of
            // one release folder; the album still merges under the folder name, but say so.
            foreach (var byRelease in tracks.GroupBy(track => Fold(ReleaseFolderTitle(track.Path))))
            {
                if (byRelease.Key.Length == 0)
                {
                    continue;
                }

                List<string> titles = byRelease
                    .Select(track => track.AlbumLine.Trim())
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                if (titles.Count > 1)
                {
                    found.Add("disc titles differ in one release folder: " + string.Join("  |  ", titles));
                }
            }

            foreach (var byGroup in tracks.GroupBy(track => AlbumGroup(track)))
            {
                foreach (var byBase in byGroup.GroupBy(track => Fold(DiscTitleBase(track.AlbumLine))))
                {
                    List<string> titles = byBase
                        .Select(track => track.AlbumLine.Trim())
                        .Distinct(StringComparer.CurrentCultureIgnoreCase)
                        .ToList();

                    if (titles.Count > 1)
                    {
                        found.Add(string.Join("  |  ", titles));
                    }
                }
            }

            return found;
        }

        private static string DiscTitleBase(string album)
        {
            string text = (album ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return text;
            }

            string stripped = DiscTitleSuffix.Replace(text, string.Empty).Trim();
            return stripped.Length > 0 ? stripped : text;
        }

        private static string DirectoryOf(string path)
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
    }
}
