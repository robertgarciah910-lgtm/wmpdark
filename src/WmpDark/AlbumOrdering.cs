using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WmpDark
{
    /// <summary>
    /// Listening order for one album, shared by the open album table and by every command
    /// that queues an album. Disc tags are not always present and are not always reliable:
    /// WAV rips leave the disc empty while their folders say "Disc 1"/"Disc 2", cassette
    /// rips restart their track numbers on side B and carry "A1"/"B1" in the file names,
    /// and some rips restart the tags halfway through a folder. Any of those used to leave
    /// repeated track numbers to fall through to a title sort, which shuffled the album.
    /// </summary>
    public static class AlbumOrdering
    {
        // "A1  Title", "B2 - Title": a cassette side letter and its track within that side.
        // Only A-F so an ordinary title that happens to start with a letter and a digit
        // (and the whole album has to show at least two sides) is never treated as a side.
        private static readonly Regex SidePrefix = new Regex(
            @"^([A-Fa-f])[\s._-]?(\d{1,2})(?=$|[\s._\-)\]])",
            RegexOptions.Compiled);

        public static List<LibraryTrack> Order(IEnumerable<LibraryTrack> tracks)
        {
            List<LibraryTrack> list = tracks.ToList();
            int count = list.Count;

            if (count < 2)
            {
                return list;
            }

            int[] disc = new int[count];
            int[] track = new int[count];
            int[] fileNumber = new int[count];
            int[] sideNumber = new int[count];
            char[] sideLetter = new char[count];
            var sideLetters = new HashSet<char>();

            for (int i = 0; i < count; i++)
            {
                LibraryTrack item = list[i];
                disc[i] = item.DiscNumber > 0 ? item.DiscNumber : AlbumGrouping.FolderDiscNumber(item.Path);
                fileNumber[i] = LeadingFileNameNumber(item.Path);

                (char letter, int number)? side = ParseSide(item.Path);
                if (side is { } value)
                {
                    sideLetter[i] = value.letter;
                    sideNumber[i] = value.number;
                    sideLetters.Add(value.letter);
                }
            }

            // A cassette rip has two or more sides; within a side the file's own number is
            // the order, because the track tag either restarts on side B or is missing.
            bool useSides = sideLetters.Count >= 2;
            var seenTags = new HashSet<(int Disc, int Track)>();
            bool duplicateTags = false;

            for (int i = 0; i < count; i++)
            {
                if (useSides && sideNumber[i] > 0)
                {
                    disc[i] = sideLetter[i] - 'A' + 1;
                    track[i] = sideNumber[i];
                    continue;
                }

                track[i] = list[i].TrackNumber > 0 ? list[i].TrackNumber : fileNumber[i];

                if (list[i].TrackNumber > 0 && !seenTags.Add((disc[i], list[i].TrackNumber)))
                {
                    duplicateTags = true;
                }
            }

            // The tagger numbered the second half of the folder from 1 again, but the file
            // names keep a single unique sequence (01..10). Prefer that sequence over the
            // colliding tags. A duplicate file (two "04 ..." copies) stays on the tag path.
            if (!useSides && duplicateTags)
            {
                var seenFiles = new HashSet<(int Disc, int Track)>();
                bool uniqueFileNumbers = true;

                for (int i = 0; i < count; i++)
                {
                    if (fileNumber[i] <= 0 || !seenFiles.Add((disc[i], fileNumber[i])))
                    {
                        uniqueFileNumbers = false;
                        break;
                    }
                }

                if (uniqueFileNumbers)
                {
                    for (int i = 0; i < count; i++)
                    {
                        track[i] = fileNumber[i];
                    }
                }
            }

            // A split-artist folder (two performers sharing one folder, each numbering their
            // own tracks 01..N) leaves duplicate (disc, track) pairs. Group each performer's
            // sequence together, in name order, instead of interleaving them by title.
            int[]? artistRank = null;

            if (!useSides && HasDuplicateKeys(disc, track))
            {
                var groups = Enumerable.Range(0, count)
                    .GroupBy(i => (list[i].Artist ?? string.Empty).Trim(), StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                bool everyPerformerHasCleanSequence = groups.Count >= 2
                    && groups.All(group => group.Key.Length > 0
                        && group.Select(i => (disc[i], track[i])).Distinct().Count() == group.Count());

                if (everyPerformerHasCleanSequence)
                {
                    var duplicateKeys = Enumerable.Range(0, count)
                        .GroupBy(i => (disc[i], track[i]))
                        .Where(group => group.Count() > 1)
                        .ToList();
                    int tracksInCrossPerformerDuplicates = duplicateKeys
                        .Where(group => group.Select(i => (list[i].Artist ?? string.Empty).Trim())
                            .Distinct(StringComparer.CurrentCultureIgnoreCase).Count() > 1)
                        .Sum(group => group.Count());

                    if (tracksInCrossPerformerDuplicates >= 2 && tracksInCrossPerformerDuplicates * 2 >= count)
                    {
                        var ranked = groups
                            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                            .Select((group, rank) => (group, rank))
                            .ToList();
                        artistRank = new int[count];

                        foreach ((IGrouping<string, int> group, int rank) in ranked)
                        {
                            foreach (int i in group)
                            {
                                artistRank[i] = rank;
                            }
                        }
                    }
                }
            }

            return Enumerable.Range(0, count)
                .OrderBy(i => disc[i] > 0 ? disc[i] : 1)
                .ThenBy(i => artistRank is null ? 0 : artistRank[i])
                .ThenBy(i => track[i] > 0 ? track[i] : int.MaxValue)
                .ThenBy(i => list[i].Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => list[i].Path, StringComparer.OrdinalIgnoreCase)
                .Select(i => list[i])
                .ToList();
        }

        private static bool HasDuplicateKeys(int[] disc, int[] track)
        {
            var seen = new HashSet<(int Disc, int Track)>();

            for (int i = 0; i < disc.Length; i++)
            {
                if (track[i] > 0 && !seen.Add((disc[i], track[i])))
                {
                    return true;
                }
            }

            return false;
        }

        private static (char letter, int number)? ParseSide(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path).TrimStart();
            Match match = SidePrefix.Match(name);

            if (!match.Success
                || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                || number <= 0)
            {
                return null;
            }

            return (char.ToUpperInvariant(match.Groups[1].Value[0]), number);
        }

        private static int LeadingFileNameNumber(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path).TrimStart();
            int digits = 0;

            while (digits < name.Length && digits < 3 && char.IsDigit(name[digits]))
            {
                digits++;
            }

            if (digits > 0 && (digits == name.Length || name[digits] == ' ' || name[digits] == '.'
                               || name[digits] == '-' || name[digits] == '_'))
            {
                return int.TryParse(name.AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture,
                    out int number) && number > 0 ? number : 0;
            }

            return 0;
        }
    }
}
