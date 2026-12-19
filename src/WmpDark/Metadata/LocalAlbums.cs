using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WmpDark.Metadata
{
    public sealed class LocalAlbumEntry
    {
        public bool Local { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string MarkedUtc { get; set; } = string.Empty;
    }

    /// <summary>
    /// Albums the owner marks as "local / not catalogable". The mark lives in its own file,
    /// <c>local-albums.json</c>, beside library.json: library.json keeps the schema it always
    /// had, no album is renamed or merged, and nothing is written until the owner asks.
    ///
    /// While a mark is on, the assistant gets no album or credit to propose and the resolver
    /// makes no request for that album. Reading files and the file-based tag assistant keep
    /// working, because they never depend on a catalogue identity.
    /// </summary>
    public static class LocalAlbums
    {
        private static readonly object Gate = new object();

        private static Dictionary<string, LocalAlbumEntry>? _cache;
        private static DateTime _stamp = DateTime.MinValue;

        /// <summary>Diagnostics: writes this process made. The local-album check reads it.</summary>
        internal static int Writes { get; private set; }

        public static string FilePath => ProfilePaths.File("local-albums.json");

        /// <summary>True when this album key carries the mark.</summary>
        public static bool IsLocal(string? albumKey)
        {
            if (string.IsNullOrWhiteSpace(albumKey))
            {
                return false;
            }

            return Load().TryGetValue(albumKey, out LocalAlbumEntry? entry) && entry.Local;
        }

        /// <summary>
        /// True when the key is marked, or when the album title matches a marked one. The
        /// title fallback is what the resolver can use when it only has the text fields the
        /// owner typed.
        /// </summary>
        public static bool IsLocal(string? albumKey, string? albumTitle)
        {
            Dictionary<string, LocalAlbumEntry> map = Load();

            if (!string.IsNullOrWhiteSpace(albumKey) &&
                map.TryGetValue(albumKey, out LocalAlbumEntry? byKey) && byKey.Local)
            {
                return true;
            }

            string wanted = LocalCatalogProvider.NameKey(albumTitle);
            if (wanted.Length < 3)
            {
                return false;
            }

            foreach (LocalAlbumEntry entry in map.Values)
            {
                if (entry.Local && LocalCatalogProvider.NameKey(entry.Title) == wanted)
                {
                    return true;
                }
            }

            return false;
        }

        public static IReadOnlyDictionary<string, LocalAlbumEntry> Entries() => Load();

        /// <summary>Marks or unmarks one album. Removing a mark that is not there writes nothing.</summary>
        public static bool SetLocal(string albumKey, bool local, string? title = null, string? artist = null)
        {
            if (string.IsNullOrWhiteSpace(albumKey))
            {
                throw new ArgumentException("An album key is required.", nameof(albumKey));
            }

            lock (Gate)
            {
                var map = new Dictionary<string, LocalAlbumEntry>(Load(), StringComparer.Ordinal);

                if (local)
                {
                    map[albumKey] = new LocalAlbumEntry
                    {
                        Local = true,
                        Title = (title ?? string.Empty).Trim(),
                        Artist = (artist ?? string.Empty).Trim(),
                        MarkedUtc = DateTime.UtcNow.ToString("o")
                    };
                }
                else if (!map.Remove(albumKey))
                {
                    return false;
                }

                Save(map);
                return true;
            }
        }

        private static Dictionary<string, LocalAlbumEntry> Load()
        {
            lock (Gate)
            {
                try
                {
                    string path = FilePath;
                    if (!File.Exists(path))
                    {
                        _cache = new Dictionary<string, LocalAlbumEntry>(StringComparer.Ordinal);
                        _stamp = DateTime.MinValue;
                        return _cache;
                    }

                    DateTime stamp = File.GetLastWriteTimeUtc(path);
                    if (_cache is not null && stamp == _stamp)
                    {
                        return _cache;
                    }

                    var map = new Dictionary<string, LocalAlbumEntry>(StringComparer.Ordinal);
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                    if (document.RootElement.TryGetProperty("albums", out JsonElement albums) &&
                        albums.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty property in albums.EnumerateObject())
                        {
                            JsonElement row = property.Value;
                            map[property.Name] = new LocalAlbumEntry
                            {
                                Local = row.ValueKind == JsonValueKind.Object &&
                                        row.TryGetProperty("local", out JsonElement flag) &&
                                        flag.ValueKind == JsonValueKind.True,
                                Title = Text(row, "title"),
                                Artist = Text(row, "artist"),
                                MarkedUtc = Text(row, "markedUtc")
                            };
                        }
                    }

                    _cache = map;
                    _stamp = stamp;
                    return map;
                }
                catch (Exception)
                {
                    // A half-written file must not stop the app; the next write rewrites it whole.
                    _cache = new Dictionary<string, LocalAlbumEntry>(StringComparer.Ordinal);
                    return _cache;
                }
            }
        }

        private static string Text(JsonElement row, string name)
        {
            return row.ValueKind == JsonValueKind.Object &&
                   row.TryGetProperty(name, out JsonElement value) &&
                   value.ValueKind == JsonValueKind.String
                ? (value.GetString() ?? string.Empty)
                : string.Empty;
        }

        private static void Save(Dictionary<string, LocalAlbumEntry> map)
        {
            var albums = new JsonObject();
            foreach (KeyValuePair<string, LocalAlbumEntry> pair in map)
            {
                albums[pair.Key] = new JsonObject
                {
                    ["local"] = pair.Value.Local,
                    ["title"] = pair.Value.Title,
                    ["artist"] = pair.Value.Artist,
                    ["markedUtc"] = pair.Value.MarkedUtc
                };
            }

            var root = new JsonObject
            {
                ["version"] = 1,
                ["albums"] = albums
            };

            string path = FilePath;
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }

            string temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
            File.Move(temp, path, true);

            Writes++;
            _cache = map;
            _stamp = File.GetLastWriteTimeUtc(path);
        }
    }
}
