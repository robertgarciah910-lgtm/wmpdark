using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WmpDark.Tools
{
    /// <summary>One condition in a collection, such as "Genre contains rock".</summary>
    public sealed class CollectionRule
    {
        public string Field { get; set; } = "Genre";

        public string Operator { get; set; } = "contains";

        public string Value { get; set; } = string.Empty;
    }

    /// <summary>
    /// A saved library filter, the equivalent of a MediaMonkey collection: a name and a
    /// list of rules that all have to match. Rules are joined with AND, which covers the
    /// usual "genre + year" and "artist + album" cases without a query language.
    /// </summary>
    public sealed class CollectionDef
    {
        public string Name { get; set; } = string.Empty;

        public List<CollectionRule> Rules { get; set; } = new List<CollectionRule>();

        public bool Matches(LibraryTrack track)
        {
            foreach (CollectionRule rule in Rules)
            {
                if (!CollectionMatcher.Matches(track, rule))
                {
                    return false;
                }
            }

            return true;
        }

        public string Summary => Rules.Count == 0
            ? "everything"
            : string.Join(" \u00B7 ", Rules.Select(rule =>
                rule.Field + " " + rule.Operator + " \u201C" + rule.Value + "\u201D"));

        public CollectionDef Clone()
        {
            return new CollectionDef
            {
                Name = Name,
                Rules = Rules.Select(rule => new CollectionRule
                {
                    Field = rule.Field,
                    Operator = rule.Operator,
                    Value = rule.Value
                }).ToList()
            };
        }
    }

    /// <summary>Turns a rule into a comparison against a library track.</summary>
    public static class CollectionMatcher
    {
        public static readonly string[] Fields =
        {
            "Title", "Artist", "Album", "Album artist", "Genre", "Year", "Filename", "Folder"
        };

        public static readonly string[] Operators =
        {
            "contains", "is", "is not", "starts with", "ends with", "at least", "at most"
        };

        public static string FieldValue(LibraryTrack track, string field) => field switch
        {
            "Title" => track.Title,
            "Artist" => track.Artist,
            "Album" => track.Album,
            "Album artist" => track.AlbumArtist,
            "Genre" => track.Genre,
            "Year" => track.Year,
            "Filename" => Path.GetFileName(track.Path),
            _ => Path.GetDirectoryName(track.Path) ?? string.Empty
        };

        public static bool Matches(LibraryTrack track, CollectionRule rule)
        {
            string value = FieldValue(track, rule.Field) ?? string.Empty;
            string needle = rule.Value ?? string.Empty;

            if (rule.Operator == "at least" || rule.Operator == "at most")
            {
                if (!double.TryParse(value, out double actual) || !double.TryParse(needle, out double bound))
                {
                    return false;
                }

                return rule.Operator == "at least" ? actual >= bound : actual <= bound;
            }

            return rule.Operator switch
            {
                "is" => string.Equals(value, needle, StringComparison.CurrentCultureIgnoreCase),
                "is not" => !string.Equals(value, needle, StringComparison.CurrentCultureIgnoreCase),
                "starts with" => value.StartsWith(needle, StringComparison.CurrentCultureIgnoreCase),
                "ends with" => value.EndsWith(needle, StringComparison.CurrentCultureIgnoreCase),
                _ => value.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
            };
        }
    }

    /// <summary>Collections live in their own file so editing them never touches settings.</summary>
    public static class CollectionStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        public static string FilePath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WmpDark",
            "collections.json");

        public static List<CollectionDef> Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return new List<CollectionDef>();
                }

                List<CollectionDef>? loaded =
                    JsonSerializer.Deserialize<List<CollectionDef>>(File.ReadAllText(FilePath), Options);

                if (loaded is null)
                {
                    return new List<CollectionDef>();
                }

                foreach (CollectionDef collection in loaded)
                {
                    collection.Rules ??= new List<CollectionRule>();
                }

                return loaded;
            }
            catch (Exception)
            {
                return new List<CollectionDef>();
            }
        }

        public static void Save(IEnumerable<CollectionDef> collections)
        {
            try
            {
                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(FilePath, JsonSerializer.Serialize(collections.ToList(), Options));
            }
            catch (Exception)
            {
                // A read-only profile can still play; collections just will not persist.
            }
        }
    }
}
