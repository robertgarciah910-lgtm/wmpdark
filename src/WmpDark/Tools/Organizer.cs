using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WmpDark.Tools
{
    public sealed class OrganizeItem
    {
        public LibraryTrack Track { get; set; } = null!;

        public string Source { get; set; } = string.Empty;

        public string Target { get; set; } = string.Empty;

        public string Note { get; set; } = string.Empty;

        public bool Exists { get; set; }

        public string Display => Source + "  →  " + Target;
    }

    public sealed class OrganizeResult
    {
        public int Moved { get; set; }
        public int Skipped { get; set; }
        public List<string> Errors { get; } = new List<string>();
    }

    /// <summary>
    /// MediaMonkey-style "Auto-organize": rename and move files into a folder pattern
    /// built from their tags. Preview is always produced first; nothing is moved until
    /// the user confirms.
    /// </summary>
    internal static class Organizer
    {
        public const string DefaultTemplate = "{Artist}/{Album}/{Track:00} - {Title}";

        private static readonly Regex NumberToken =
            new Regex(@"\{(Track|Disc):(\d+)\}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex Token =
            new Regex(@"\{(Artist|AlbumArtist|Album|Title|Genre|Year|Track|Disc)\}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static List<OrganizeItem> Preview(
            IEnumerable<LibraryTrack> tracks,
            string root,
            string template,
            bool copy)
        {
            var items = new List<OrganizeItem>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (LibraryTrack track in tracks)
            {
                if (!File.Exists(track.Path))
                {
                    continue;
                }

                (int number, int disc, int year) = Metadata.TagStore.Numbers(track.Path);

                string relative = BuildRelative(template, track, number, disc, year);

                string target = Path.Combine(root, relative + Path.GetExtension(track.Path));

                // Only avoid collisions inside this batch during preview. An existing file on
                // disk is a conflict the user must see, not something to rename behind them.
                target = MakeUnique(target, used, false);

                bool same = string.Equals(
                    Path.GetFullPath(target),
                    Path.GetFullPath(track.Path),
                    StringComparison.OrdinalIgnoreCase);

                bool exists = File.Exists(target) && !same;

                items.Add(new OrganizeItem
                {
                    Track = track,
                    Source = track.Path,
                    Target = target,
                    Exists = exists,
                    Note = same
                        ? "already in place"
                        : exists
                            ? "target exists — will be numbered (2)"
                            : copy ? "copy" : "move"
                });
            }

            return items;
        }

        public static string BuildRelative(string template, LibraryTrack track, int number, int disc, int year)
        {
            string pattern = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template;

            pattern = NumberToken.Replace(pattern, match =>
            {
                bool isTrack = match.Groups[1].Value.Equals("Track", StringComparison.OrdinalIgnoreCase);
                int value = isTrack ? number : disc;
                int width = int.TryParse(match.Groups[2].Value, out int parsed) ? Math.Clamp(parsed, 1, 4) : 2;
                return value > 0 ? value.ToString(new string('0', width)) : string.Empty;
            });

            pattern = Token.Replace(pattern, match =>
            {
                string name = match.Groups[1].Value;
                string value = name.ToLowerInvariant() switch
                {
                    "artist" => track.Artist,
                    "albumartist" => track.Artist,
                    "album" => track.Album,
                    "title" => string.IsNullOrWhiteSpace(track.Title)
                        ? Path.GetFileNameWithoutExtension(track.Path)
                        : track.Title,
                    "genre" => track.Genre,
                    "year" => string.IsNullOrWhiteSpace(track.Year) ? year > 0 ? year.ToString() : string.Empty : track.Year,
                    "track" => number > 0 ? number.ToString() : string.Empty,
                    "disc" => disc > 0 ? disc.ToString() : string.Empty,
                    _ => string.Empty
                };

                return value;
            });

            string[] parts = pattern
                .Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(Sanitize)
                .Where(part => part.Length > 0)
                .ToArray();

            if (parts.Length == 0)
            {
                parts = new[] { Sanitize(track.Title) };
            }

            // A placeholder that resolved to nothing leaves an empty segment ("//"), which
            // Split already drops. Unknown artist / album still get a readable bucket.
            return string.Join(Path.DirectorySeparatorChar, parts);
        }

        public static OrganizeResult Apply(IEnumerable<OrganizeItem> items, bool copy)
        {
            var result = new OrganizeResult();

            foreach (OrganizeItem item in items)
            {
                try
                {
                    if (!File.Exists(item.Source))
                    {
                        result.Skipped++;
                        continue;
                    }

                    if (string.Equals(
                            Path.GetFullPath(item.Source),
                            Path.GetFullPath(item.Target),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        result.Skipped++;
                        continue;
                    }

                    string? folder = Path.GetDirectoryName(item.Target);
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }

                    if (File.Exists(item.Target))
                    {
                        string unique = MakeUnique(item.Target, new HashSet<string>(StringComparer.OrdinalIgnoreCase), true);
                        item.Target = unique;
                    }

                    if (copy)
                    {
                        File.Copy(item.Source, item.Target, false);
                    }
                    else
                    {
                        File.Move(item.Source, item.Target);
                        item.Track.Path = item.Target;
                    }

                    result.Moved++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add(Path.GetFileName(item.Source) + ": " + ex.Message);
                }
            }

            return result;
        }

        private static string MakeUnique(string path, HashSet<string> used, bool checkDisk)
        {
            string candidate = path;
            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            int counter = 2;

            while (used.Contains(candidate) || (checkDisk && File.Exists(candidate)))
            {
                candidate = Path.Combine(folder ?? string.Empty, name + " (" + counter + ")" + extension);
                counter++;
            }

            used.Add(candidate);
            return candidate;
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            char[] invalid = Path.GetInvalidFileNameChars();

            foreach (char c in value.Trim())
            {
                builder.Append(invalid.Contains(c) ? '_' : c);
            }

            string cleaned = builder.ToString().Trim().TrimEnd('.');

            // An empty token ({Track} on an untagged file) can leave a leading separator.
            while (cleaned.StartsWith("- ", StringComparison.Ordinal))
            {
                cleaned = cleaned.Substring(2).Trim();
            }

            while (cleaned.EndsWith(" -", StringComparison.Ordinal))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 2).Trim();
            }

            return cleaned.Length == 0 ? "Unknown" : cleaned;
        }
    }
}
