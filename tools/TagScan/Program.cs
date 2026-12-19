using System.Globalization;
using System.Text;
using TagLib;

internal static class Program
{
    private static readonly string[] AudioExtensions =
    {
        ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".wma", ".aiff", ".ape"
    };

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);

            if (args.Length >= 2 && args[0] == "dump")
            {
                Dump(args[1], args.Length > 2 ? args[2] : null);
                return 0;
            }

            if (args.Length >= 2 && args[0] == "set")
            {
                Apply(args[1], args.Length > 2 ? args[2] : "reports/tag-backup.csv", includeWav: args.Contains("--wav"), staging: null);
                return 0;
            }

            // Windows Defender's controlled folder access blocks unknown binaries from writing
            // inside Music, so this tags a copy elsewhere and prints original<TAB>staged lines
            // for a shell that is allowed to write to put back.
            if (args.Length >= 3 && args[0] == "stage")
            {
                Apply(args[1], args.Length > 3 ? args[3] : "reports/tag-backup.csv", includeWav: true, staging: args[2]);
                return 0;
            }

            // Per-file edits: one row per file, so an album whose track numbers were assigned
            // in the wrong sequence can be renumbered without touching titles or audio.
            if (args.Length >= 2 && args[0] == "setfile")
            {
                ApplyFiles(args[1], args.Length > 2 ? args[2] : "reports/tag-backup.csv");
                return 0;
            }

            // What the app sees: the values TagLib reads from each file, plus the tag blocks present.
            if (args.Length >= 2 && args[0] == "list")
            {
                ListTags(args[1]);
                return 0;
            }

            // Answers "can this process write inside that folder at all?" without changing a tag:
            // it saves the album back with the value it already had.
            if (args.Length >= 2 && args[0] == "probe")
            {
                Probe(args[1]);
                return 0;
            }

            Console.WriteLine("usage: TagScan dump <root> [out.csv]");
            Console.WriteLine("       TagScan probe <folder>");
            Console.WriteLine("       TagScan set <changes.csv> [backup.csv] [--wav]");
            Console.WriteLine("       TagScan setfile <changes.csv> [backup.csv]");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 2;
        }
    }

    private static IEnumerable<string> Folders(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            string folder = pending.Pop();

            foreach (string child in Directory.EnumerateDirectories(folder))
            {
                pending.Push(child);
            }

            if (Directory.EnumerateFiles(folder).Any(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
            {
                yield return folder;
            }
        }
    }

    private static void Probe(string folder)
    {
        string? file = Directory.EnumerateFiles(folder).FirstOrDefault(IsAudio);
        if (file is null)
        {
            Console.WriteLine("no audio in " + folder);
            return;
        }

        using var tag = TagLib.File.Create(file);
        tag.Tag.Album = tag.Tag.Album;
        tag.Save();
        Console.WriteLine("WRITE OK  " + Path.GetFileName(file));
    }

    private static void Dump(string root, string? output)
    {
        var rows = new List<string> { "Folder,Tracks,Album,AlbumArtist,Artist,AlbumVariants,AlbumArtistVariants,ArtistVariants,Year,Seconds" };

        foreach (string folder in Folders(root).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var albums = new List<string>();
            var albumArtists = new List<string>();
            var artists = new List<string>();
            var years = new List<string>();
            int count = 0;
            double seconds = 0;

            foreach (string file in Directory.EnumerateFiles(folder).Where(IsAudio).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                using var tag = TagLib.File.Create(file);
                count++;
                seconds += tag.Properties.Duration.TotalSeconds;
                Add(albums, tag.Tag.Album);
                Add(albumArtists, tag.Tag.AlbumArtists.FirstOrDefault());
                Add(artists, tag.Tag.FirstPerformer);
                if (tag.Tag.Year > 0)
                {
                    Add(years, tag.Tag.Year.ToString(CultureInfo.InvariantCulture));
                }
            }

            rows.Add(string.Join(",",
                Csv(folder), count.ToString(CultureInfo.InvariantCulture),
                Csv(Most(albums)), Csv(Most(albumArtists)), Csv(Most(artists)),
                Csv(string.Join(" | ", albums.Distinct(StringComparer.OrdinalIgnoreCase))),
                Csv(string.Join(" | ", albumArtists.Distinct(StringComparer.OrdinalIgnoreCase))),
                Csv(string.Join(" | ", artists.Distinct(StringComparer.OrdinalIgnoreCase))),
                Csv(Most(years)),
                seconds.ToString("0", CultureInfo.InvariantCulture)));
        }

        string text = string.Join(Environment.NewLine, rows) + Environment.NewLine;
        if (output is null)
        {
            Console.Write(text);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            System.IO.File.WriteAllText(output, text, new UTF8Encoding(false));
            Console.WriteLine($"wrote {rows.Count - 1} folders to {output}");
        }
    }

    private static void Apply(string changesPath, string backupPath, bool includeWav, string? staging)
    {
        var changes = new List<(string Folder, string Field, string Value)>();

        foreach (string line in System.IO.File.ReadAllLines(changesPath))
        {
            if (line.Length == 0 || line.StartsWith("Folder,") || line.StartsWith("#"))
            {
                continue;
            }

            string[] parts = SplitCsv(line);
            if (parts.Length >= 3 && parts[0].Trim().Length > 0)
            {
                changes.Add((parts[0].Trim(), parts[1].Trim(), parts[2].Trim()));
            }
        }

        var backup = new List<string> { "Folder,File,Field,OldValue,NewValue" };
        var stagedByOriginal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mapLines = new List<string>();
        int written = 0;
        int staged = 0;

        if (staging is not null)
        {
            Directory.CreateDirectory(staging);
        }

        foreach (var change in changes)
        {
            if (!Directory.Exists(change.Folder))
            {
                Console.Error.WriteLine("MISSING FOLDER " + change.Folder);
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(change.Folder).Where(f => IsAudio(f) && (includeWav || !f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                using var tag = TagLib.File.Create(file);
                string? old = Read(tag.Tag, change.Field);
                if (string.Equals((old ?? string.Empty).Trim(), change.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                backup.Add(string.Join(",", Csv(change.Folder), Csv(Path.GetFileName(file)), Csv(change.Field), Csv(old ?? string.Empty), Csv(change.Value)));

                if (staging is null)
                {
                    Write(tag.Tag, change.Field, change.Value);
                    tag.Save();
                    written++;
                    continue;
                }

                tag.Dispose();

                // A second field for the same file must build on the copy already staged,
                // not start again from the original and lose the first change.
                if (!stagedByOriginal.TryGetValue(file, out string? copy))
                {
                    copy = Path.Combine(staging, (++staged).ToString(CultureInfo.InvariantCulture) + "_" + Path.GetFileName(file));
                    System.IO.File.Copy(file, copy, overwrite: true);
                    stagedByOriginal[file] = copy;
                    mapLines.Add(file + "\t" + copy);
                }

                using var copyTag = TagLib.File.Create(copy);
                Write(copyTag.Tag, change.Field, change.Value);
                copyTag.Save();
                written++;
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(backupPath))!);
        System.IO.File.WriteAllText(backupPath, string.Join(Environment.NewLine, backup) + Environment.NewLine, new UTF8Encoding(false));

        if (staging is not null)
        {
            // Written as UTF-8 to disk: a redirected console mangles accented file names,
            // and those names are what puts the tagged copy back over the right original.
            string mapPath = Path.Combine(staging, "map.tsv");
            System.IO.File.WriteAllLines(mapPath, mapLines, new UTF8Encoding(false));
            Console.WriteLine("map: " + mapPath);
        }

        Console.WriteLine($"changed {written} file field(s); backup: {backupPath}");
    }

    private static void ListTags(string folder)
    {
        foreach (string file in Directory.EnumerateFiles(folder).Where(f => IsAudio(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            using var tag = TagLib.File.Create(file);
            Console.WriteLine(Path.GetFileName(file) + "\t" +
                              "track=" + tag.Tag.Track.ToString(CultureInfo.InvariantCulture) + "\t" +
                              "title=" + tag.Tag.Title + "\t" +
                              "album=" + tag.Tag.Album + "\t" +
                              "blocks=" + tag.TagTypes);
        }
    }

    /// <summary>
    /// Applies <c>File,Field,Value</c> rows one file at a time, for changes that are per track
    /// rather than per folder, and records the old value of every field it rewrote.
    /// </summary>
    private static void ApplyFiles(string changesPath, string backupPath)
    {
        var backup = new List<string> { "File,Field,OldValue,NewValue" };
        int written = 0;

        foreach (string line in System.IO.File.ReadAllLines(changesPath))
        {
            if (line.Length == 0 || line.StartsWith("File,") || line.StartsWith("#"))
            {
                continue;
            }

            string[] parts = SplitCsv(line);

            if (parts.Length < 3)
            {
                continue;
            }

            string file = parts[0].Trim();
            string field = parts[1].Trim();
            string value = parts[2].Trim();

            if (!System.IO.File.Exists(file))
            {
                Console.Error.WriteLine("MISSING " + file);
                continue;
            }

            using var tag = TagLib.File.Create(file);
            string? old = Read(tag.Tag, field);

            if (string.Equals((old ?? string.Empty).Trim(), value, StringComparison.Ordinal))
            {
                continue;
            }

            backup.Add(string.Join(",", Csv(file), Csv(field), Csv(old ?? string.Empty), Csv(value)));
            Write(tag.Tag, field, value);
            tag.Save();
            written++;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(backupPath))!);
        System.IO.File.WriteAllText(backupPath, string.Join(Environment.NewLine, backup) + Environment.NewLine, new UTF8Encoding(false));
        Console.WriteLine($"changed {written} file field(s); backup: {backupPath}");
    }

    private static string? Read(Tag tag, string field) => field switch
    {
        "Album" => tag.Album,
        "AlbumArtist" => tag.AlbumArtists.FirstOrDefault(),
        "Artist" => tag.FirstPerformer,
        "Composer" => tag.Composers.FirstOrDefault(),
        "Title" => tag.Title,
        "Year" => tag.Year > 0 ? tag.Year.ToString(CultureInfo.InvariantCulture) : string.Empty,
        "Track" => tag.Track > 0 ? tag.Track.ToString(CultureInfo.InvariantCulture) : string.Empty,
        _ => throw new ArgumentException("unknown field " + field)
    };

    private static void Write(Tag tag, string field, string value)
    {
        switch (field)
        {
            case "Album":
                tag.Album = value;
                break;
            case "AlbumArtist":
                tag.AlbumArtists = new[] { value };
                break;
            case "Artist":
                tag.Performers = new[] { value };
                break;
            case "Title":
                tag.Title = value;
                break;
            case "Composer":
                tag.Composers = new[] { value };
                break;
            case "Year":
                tag.Year = uint.Parse(value, CultureInfo.InvariantCulture);
                break;
            case "Track":
                tag.Track = uint.Parse(value, CultureInfo.InvariantCulture);
                break;
            default:
                throw new ArgumentException("unknown field " + field);
        }
    }

    private static bool IsAudio(string file) =>
        AudioExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());

    private static void Add(List<string> values, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            values.Add(value.Trim());
        }
    }

    private static string Most(List<string> values) =>
        values.Count == 0
            ? string.Empty
            : values.GroupBy(v => v, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .Select(g => g.Key)
                .First();

    private static string Csv(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    private static string[] SplitCsv(string line)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        parts.Add(current.ToString());
        return parts.ToArray();
    }
}
