using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>What to write into one file. A null field is left alone.</summary>
    public sealed class TagAssignment
    {
        public string Path { get; set; } = string.Empty;

        public string? Album { get; set; }

        public string? AlbumArtist { get; set; }

        public string? Artist { get; set; }

        public string? Title { get; set; }

        public string? Track { get; set; }

        public string? Year { get; set; }
    }

    /// <summary>
    /// One suggestion for the review list. Nothing here reaches a file until the user
    /// presses Apply; every proposal carries the reason it was made and its file count.
    /// </summary>
    public sealed class TagProposal : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private string _state = string.Empty;

        public string Header { get; init; } = string.Empty;

        public string Change { get; init; } = string.Empty;

        public string Detail { get; init; } = string.Empty;

        public List<TagAssignment> Assignments { get; init; } = new List<TagAssignment>();

        public int FileCount => Assignments.Count;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                {
                    return;
                }

                _isSelected = value;
                Raise(nameof(IsSelected));
            }
        }

        public string State
        {
            get => _state;
            set
            {
                if (_state == value)
                {
                    return;
                }

                _state = value;
                Raise(nameof(State));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Raise(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Everything the review list needs, plus what did not fit.</summary>
    public sealed class TagAnalysis
    {
        public List<TagProposal> Proposals { get; } = new List<TagProposal>();

        public int TracksSeen { get; set; }

        public int Skipped { get; set; }
    }

    /// <summary>
    /// A local tagger that never asks a server. It only uses what the library already
    /// says and what the file names already contain: near-duplicate artist spellings,
    /// empty fields that a sibling track or the folder name can answer, and track
    /// numbers that the file name spells out. Every rule is explainable, which is the
    /// point: a collector's cassettes are not in MusicBrainz.
    /// </summary>
    public static class TagAssistant
    {
        private static readonly string[] VariousNames =
        {
            "various artists", "various", "varios artistas", "varios", "v a", "va"
        };

        /// <summary>Values that stand for "nothing here": never worth copying around.</summary>
        private static readonly string[] PlaceholderNames =
        {
            "unknown artist", "unknown", "desconocido", "artista desconocido",
            "unknown album", "sin artista", "n a"
        };

        private static readonly string[] Separators = { " - ", " – ", " — ", " -- " };

        private static readonly Regex TrackPrefix = new Regex(
            @"^\s*(?:cd\s*\d+\s*[-_. ]\s*)?(\d{1,3})\s*[-._)\]]?\s+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Builds the review list. Read-only: no file is opened for writing.</summary>
        public static TagAnalysis Analyze(IReadOnlyList<LibraryTrack> tracks, int maxProposals = 400)
        {
            var analysis = new TagAnalysis { TracksSeen = tracks.Count };

            if (tracks.Count == 0)
            {
                return analysis;
            }

            var proposals = analysis.Proposals;

            AddSpelling(proposals, tracks, track => track.Artist, "artist", false);
            AddSpelling(proposals, tracks, track => track.AlbumArtist, "album artist", true);
            AddNearSpelling(proposals, tracks, track => track.Artist, "artist", false);
            AddNearSpelling(proposals, tracks, track => track.AlbumArtist, "album artist", true);
            AddAlbumFills(proposals, tracks);

            // Library-wide spelling fixes first: they touch the most files and explain
            // the rest of the list.
            proposals.Sort((left, right) =>
            {
                int byKind = KindRank(left.Header).CompareTo(KindRank(right.Header));
                return byKind != 0
                    ? byKind
                    : right.FileCount.CompareTo(left.FileCount);
            });

            if (proposals.Count > maxProposals)
            {
                analysis.Skipped = proposals.Count - maxProposals;
                proposals.RemoveRange(maxProposals, analysis.Skipped);
            }

            return analysis;
        }

        private static int KindRank(string header) => header switch
        {
            "Artist spelling" => 0,
            "Album artist spelling" => 1,
            "Similar artist names" => 2,
            "Similar album artists" => 3,
            "Album from folder" => 4,
            "Album artist from album" => 5,
            "Artist from album" => 6,
            "Artist from file name" => 7,
            "Title from file name" => 8,
            "Track number from file name" => 9,
            _ => 10
        };

        // ==================== spelling ====================

        private static void AddSpelling(
            List<TagProposal> proposals,
            IReadOnlyList<LibraryTrack> tracks,
            Func<LibraryTrack, string> field,
            string label,
            bool albumArtist)
        {
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (LibraryTrack track in tracks)
            {
                string value = (field(track) ?? string.Empty).Trim();
                if (value.Length == 0 || IsPlaceholder(value))
                {
                    continue;
                }

                string key = Normalize(value);
                if (key.Length == 0)
                {
                    continue;
                }

                if (!groups.TryGetValue(key, out List<string>? values))
                {
                    values = new List<string>();
                    groups[key] = values;
                }

                values.Add(value);
            }

            foreach (List<string> values in groups.Values)
            {
                var counts = values
                    .GroupBy(value => value, StringComparer.Ordinal)
                    .Select(group => new { Value = group.Key, Count = group.Count() })
                    .OrderByDescending(entry => entry.Count)
                    .ThenBy(entry => entry.Value, StringComparer.Ordinal)
                    .ToList();

                if (counts.Count < 2)
                {
                    continue;
                }

                string canonical = counts[0].Value;
                foreach (var variant in counts.Skip(1))
                {
                    if (IsVarious(variant.Value) && IsVarious(canonical))
                    {
                        continue;
                    }

                    TagProposal? proposal = MakeRewrite(
                        tracks, field, variant.Value, canonical, albumArtist,
                        label + " spelling",
                        "'" + variant.Value + "' → '" + canonical + "'",
                        variant.Count + " file(s) say '" + variant.Value + "'; " +
                        counts[0].Count + " say '" + canonical + "'. Same name, one spelling.");

                    if (proposal is not null)
                    {
                        proposals.Add(proposal);
                    }
                }
            }
        }

        private static void AddNearSpelling(
            List<TagProposal> proposals,
            IReadOnlyList<LibraryTrack> tracks,
            Func<LibraryTrack, string> field,
            string label,
            bool albumArtist)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var displays = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (LibraryTrack track in tracks)
            {
                string value = (field(track) ?? string.Empty).Trim();
                string key = Normalize(value);
                if (key.Length < 5 || IsVarious(value) || IsPlaceholder(value))
                {
                    continue;
                }

                counts[key] = counts.TryGetValue(key, out int seen) ? seen + 1 : 1;
                if (!displays.ContainsKey(key))
                {
                    displays[key] = value;
                }
            }

            List<string> keys = counts.Keys
                .OrderByDescending(key => counts[key])
                .ThenBy(key => key, StringComparer.Ordinal)
                .ToList();

            var merged = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < keys.Count; i++)
            {
                if (merged.Contains(keys[i]))
                {
                    continue;
                }

                for (int j = i + 1; j < keys.Count; j++)
                {
                    if (merged.Contains(keys[j]))
                    {
                        continue;
                    }

                    if (!WithinOneEdit(keys[i], keys[j]))
                    {
                        continue;
                    }

                    string from = displays[keys[j]];
                    string to = displays[keys[i]];

                    TagProposal? proposal = MakeRewrite(
                        tracks, field, from, to, albumArtist,
                        label == "artist" ? "Similar artist names" : "Similar album artists",
                        "'" + from + "' → '" + to + "'",
                        counts[keys[j]] + " file(s) spell it '" + from + "', " +
                        counts[keys[i]] + " spell it '" + to + "'. One letter apart — probably the same name.");

                    if (proposal is not null)
                    {
                        proposals.Add(proposal);
                        merged.Add(keys[j]);
                        break;
                    }
                }
            }
        }

        private static TagProposal? MakeRewrite(
            IReadOnlyList<LibraryTrack> tracks,
            Func<LibraryTrack, string> field,
            string from,
            string to,
            bool albumArtist,
            string header,
            string change,
            string detail)
        {
            var assignments = new List<TagAssignment>();

            foreach (LibraryTrack track in tracks)
            {
                if (!string.Equals((field(track) ?? string.Empty).Trim(), from, StringComparison.Ordinal))
                {
                    continue;
                }

                var assignment = new TagAssignment { Path = track.Path };
                if (albumArtist)
                {
                    assignment.AlbumArtist = to;
                }
                else
                {
                    assignment.Artist = to;
                }

                assignments.Add(assignment);
            }

            if (assignments.Count == 0)
            {
                return null;
            }

            return new TagProposal
            {
                Header = header,
                Change = change,
                Detail = detail,
                Assignments = assignments
            };
        }

        // ==================== filling empty fields ====================

        private static void AddAlbumFills(List<TagProposal> proposals, IReadOnlyList<LibraryTrack> tracks)
        {
            foreach (IGrouping<string, LibraryTrack> album in tracks.GroupBy(track => track.AlbumKey))
            {
                List<LibraryTrack> items = album.ToList();
                string folder = FolderName(items[0].Path);
                string dominantAlbumArtist = Dominant(items.Select(track => track.AlbumArtist));
                string dominantArtist = Dominant(items.Select(track => track.Artist));

                AddFill(
                    proposals, items,
                    track => string.IsNullOrWhiteSpace(track.Album),
                    "Album from folder",
                    folder,
                    "Folder name: '" + folder + "'",
                    "The album tag is empty; the folder is the album name.",
                    (track, value) => new TagAssignment { Path = track.Path, Album = value });

                List<string> distinctArtists = items
                    .Select(track => (track.Artist ?? string.Empty).Trim())
                    .Where(value => value.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                // A single performer can stand in for the album artist; a compilation
                // with several performers is left for the user to decide.
                string albumArtistValue = dominantAlbumArtist.Length > 0
                    ? dominantAlbumArtist
                    : (distinctArtists.Count == 1 && !IsVarious(distinctArtists[0]) &&
                       !IsPlaceholder(distinctArtists[0])
                        ? distinctArtists[0]
                        : string.Empty);

                if (albumArtistValue.Length > 0 && !IsPlaceholder(albumArtistValue))
                {
                    AddFill(
                        proposals, items,
                        track => string.IsNullOrWhiteSpace(track.AlbumArtist),
                        "Album artist from album",
                        albumArtistValue,
                        "'" + albumArtistValue + "'",
                        "Other tracks of this album already name '" + albumArtistValue + "' as the album artist.",
                        (track, value) => new TagAssignment { Path = track.Path, AlbumArtist = value });
                }

                if (dominantAlbumArtist.Length > 0 && !IsVarious(dominantAlbumArtist) &&
                    !IsPlaceholder(dominantAlbumArtist))
                {
                    AddFill(
                        proposals, items,
                        track => string.IsNullOrWhiteSpace(track.Artist),
                        "Artist from album",
                        dominantAlbumArtist,
                        "'" + dominantAlbumArtist + "'",
                        "The track artist is empty and the album artist is '" + dominantAlbumArtist + "'.",
                        (track, value) => new TagAssignment { Path = track.Path, Artist = value });
                }
                else
                {
                    AddArtistFromFileName(proposals, items);
                }

                AddTitleFromFileName(proposals, items);
                AddTrackFromFileName(proposals, items);
            }
        }

        private static void AddFill(
            List<TagProposal> proposals,
            IReadOnlyList<LibraryTrack> items,
            Func<LibraryTrack, bool> needed,
            string header,
            string value,
            string change,
            string detail,
            Func<LibraryTrack, string, TagAssignment> build)
        {
            if (value.Length == 0)
            {
                return;
            }

            var assignments = items
                .Where(needed)
                .Select(track => build(track, value))
                .ToList();

            if (assignments.Count == 0)
            {
                return;
            }

            proposals.Add(new TagProposal
            {
                Header = header,
                Change = change,
                Detail = detail + " " + assignments.Count + " file(s).",
                Assignments = assignments
            });
        }

        private static void AddArtistFromFileName(List<TagProposal> proposals, IReadOnlyList<LibraryTrack> items)
        {
            var assignments = new List<TagAssignment>();
            var changes = new HashSet<string>(StringComparer.Ordinal);

            foreach (LibraryTrack track in items.Where(track => string.IsNullOrWhiteSpace(track.Artist)))
            {
                if (!TrySplitName(track.Path, out string artist, out _) || artist.Length == 0)
                {
                    continue;
                }

                changes.Add("'" + artist + "'");
                assignments.Add(new TagAssignment { Path = track.Path, Artist = artist });
            }

            if (assignments.Count == 0)
            {
                return;
            }

            proposals.Add(new TagProposal
            {
                Header = "Artist from file name",
                Change = string.Join(", ", changes.Take(4)) + (changes.Count > 4 ? " …" : string.Empty),
                Detail = "The artist is empty and the file name follows 'Artist - Title'. " +
                         assignments.Count + " file(s).",
                Assignments = assignments
            });
        }

        private static void AddTitleFromFileName(List<TagProposal> proposals, IReadOnlyList<LibraryTrack> items)
        {
            var assignments = new List<TagAssignment>();

            foreach (LibraryTrack track in items.Where(track => string.IsNullOrWhiteSpace(track.Title)))
            {
                string title = TitleFromName(track.Path);
                if (title.Length == 0)
                {
                    continue;
                }

                assignments.Add(new TagAssignment { Path = track.Path, Title = title });
            }

            if (assignments.Count == 0)
            {
                return;
            }

            proposals.Add(new TagProposal
            {
                Header = "Title from file name",
                Change = TitleFromName(assignments[0].Path) + (assignments.Count > 1 ? " …" : string.Empty),
                Detail = "The title is empty; the file name minus its track number is the title. " +
                         assignments.Count + " file(s).",
                Assignments = assignments
            });
        }

        private static void AddTrackFromFileName(List<TagProposal> proposals, IReadOnlyList<LibraryTrack> items)
        {
            var assignments = new List<TagAssignment>();
            var used = new HashSet<int>();

            foreach (LibraryTrack track in items.Where(track => track.TrackNumber <= 0))
            {
                string name = Path.GetFileName(track.Path);
                Match match = TrackPrefix.Match(name);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int number) ||
                    number <= 0 || number > 199)
                {
                    continue;
                }

                if (!used.Add(number))
                {
                    // Two files claiming the same number: not something to guess about.
                    continue;
                }

                assignments.Add(new TagAssignment { Path = track.Path, Track = number.ToString(CultureInfo.InvariantCulture) });
            }

            if (assignments.Count == 0)
            {
                return;
            }

            proposals.Add(new TagProposal
            {
                Header = "Track number from file name",
                Change = assignments[0].Track + (assignments.Count > 1 ? " …" : string.Empty),
                Detail = "The track number is empty and the file name starts with it. " +
                         assignments.Count + " file(s).",
                Assignments = assignments
            });
        }

        // ==================== apply ====================

        /// <summary>
        /// Writes the selected proposals. Fields a proposal does not set are left alone,
        /// and no cover file is ever written here.
        /// </summary>
        public static async Task<int> ApplyAsync(
            IEnumerable<TagProposal> selected,
            IProgress<string>? progress,
            CancellationToken token)
        {
            var byPath = new Dictionary<string, TagAssignment>(StringComparer.OrdinalIgnoreCase);
            var owners = new Dictionary<string, List<TagProposal>>(StringComparer.OrdinalIgnoreCase);

            foreach (TagProposal proposal in selected)
            {
                foreach (TagAssignment assignment in proposal.Assignments)
                {
                    if (!byPath.TryGetValue(assignment.Path, out TagAssignment? merged))
                    {
                        merged = new TagAssignment { Path = assignment.Path };
                        byPath[assignment.Path] = merged;
                        owners[assignment.Path] = new List<TagProposal>();
                    }

                    merged.Album ??= assignment.Album;
                    merged.AlbumArtist ??= assignment.AlbumArtist;
                    merged.Artist ??= assignment.Artist;
                    merged.Title ??= assignment.Title;
                    merged.Track ??= assignment.Track;
                    merged.Year ??= assignment.Year;

                    if (!owners[assignment.Path].Contains(proposal))
                    {
                        owners[assignment.Path].Add(proposal);
                    }
                }
            }

            int written = 0;
            int done = 0;
            bool blocked = false;

            foreach (KeyValuePair<string, TagAssignment> pair in byPath)
            {
                token.ThrowIfCancellationRequested();

                TagAssignment value = pair.Value;
                var candidate = new TagCandidate
                {
                    Provider = "local",
                    Album = value.Album ?? string.Empty,
                    AlbumArtist = value.AlbumArtist ?? string.Empty,
                    Artist = value.Artist ?? string.Empty,
                    Title = value.Title ?? string.Empty,
                    Track = value.Track ?? string.Empty,
                    Year = value.Year ?? string.Empty
                };

                string error = await TagStore.ApplyAsync(pair.Key, candidate, false, token);

                done++;
                progress?.Report("Writing " + done + " of " + byPath.Count + "…");

                foreach (TagProposal proposal in owners[pair.Key])
                {
                    if (error.Length > 0)
                    {
                        proposal.State = "Failed: " + error;
                    }
                    else
                    {
                        proposal.State = "Applied";
                    }
                }

                if (error.Length == 0)
                {
                    written++;
                    continue;
                }

                if (error == FolderAccess.Blocked)
                {
                    // Windows will refuse the next file and the next one: stop here instead of
                    // failing every row, and let the window offer the permission that fixes it.
                    blocked = true;
                    break;
                }
            }

            if (blocked)
            {
                progress?.Report("Stopped: Windows is blocking tag writes in that folder.");
            }

            return written;
        }

        // ==================== helpers ====================

        private static string FolderName(string path)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                return folder is null ? string.Empty : Path.GetFileName(folder).Trim();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string Dominant(IEnumerable<string> values)
        {
            return values
                .Select(value => (value ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .GroupBy(value => value, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key)
                .FirstOrDefault() ?? string.Empty;
        }

        private static bool IsVarious(string value)
        {
            string normalized = Normalize(value);
            return VariousNames.Contains(normalized);
        }

        private static bool IsPlaceholder(string value)
        {
            string normalized = Normalize(value);
            return normalized.Length == 0 || PlaceholderNames.Contains(normalized);
        }

        private static string TitleFromName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            Match match = TrackPrefix.Match(name);
            if (match.Success)
            {
                name = name.Substring(match.Length);
            }

            return name.Trim().Trim('-', '.', '_', ' ');
        }

        private static bool TrySplitName(string path, out string artist, out string title)
        {
            artist = string.Empty;
            title = string.Empty;

            string name = Path.GetFileNameWithoutExtension(path);
            Match match = TrackPrefix.Match(name);
            if (match.Success)
            {
                name = name.Substring(match.Length);
            }

            foreach (string separator in Separators)
            {
                int index = name.IndexOf(separator, StringComparison.Ordinal);
                if (index <= 0)
                {
                    continue;
                }

                string left = name.Substring(0, index).Trim();
                string right = name.Substring(index + separator.Length).Trim();

                // "Artist - Title" only: a title that itself contains a dash is not a
                // split we should guess at.
                if (left.Length == 0 || right.Length == 0 ||
                    right.IndexOf(" - ", StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                artist = left;
                title = right;
                return true;
            }

            return false;
        }

        internal static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (char raw in value.Normalize(NormalizationForm.FormD))
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(raw);
                if (category == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                char lowered = char.ToLowerInvariant(raw);
                builder.Append(char.IsLetterOrDigit(lowered) ? lowered : ' ');
            }

            return string.Join(' ', builder
                .ToString()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>True when the two normalised names differ by one letter at most.</summary>
        internal static bool WithinOneEdit(string left, string right)
        {
            if (left == right)
            {
                return false;
            }

            if (Math.Abs(left.Length - right.Length) > 1)
            {
                return false;
            }

            int shared = 0;
            while (shared < left.Length && shared < right.Length && left[shared] == right[shared])
            {
                shared++;
            }

            if (shared < 4)
            {
                return false;
            }

            if (left.Length == right.Length)
            {
                return DistanceAtMostOne(left, right);
            }

            string longer = left.Length > right.Length ? left : right;
            string shorter = left.Length > right.Length ? right : left;

            for (int skip = 0; skip < longer.Length; skip++)
            {
                if (longer.Remove(skip, 1) == shorter)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool DistanceAtMostOne(string left, string right)
        {
            int mismatches = 0;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i] && ++mismatches > 1)
                {
                    return false;
                }
            }

            return mismatches == 1;
        }
    }
}
