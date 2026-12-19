using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Offline catalogue of the labels this collection follows (CanZion, Palabra En Acción,
    /// Integrity/Hosanna, Vineyard, Maranatha! …). Reads <c>catalogo_labels.json</c> from the
    /// WmpDark data folder, so a match costs no request and needs no Discogs token; the sleeve
    /// URL it reports is the one the release page publishes.
    /// </summary>
    internal sealed class LocalCatalogProvider : IMetadataProvider
    {
        private const int MaxResults = 8;

        private static readonly object Gate = new object();
        private static List<CatalogRelease> _releases = new List<CatalogRelease>();
        private static DateTime _stamp = DateTime.MinValue;

        public string Name => "Local catalog";

        public static string CatalogFile
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WmpDark");

                return Path.Combine(dir, "catalogo_labels.json");
            }
        }

        public Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();

            // A local album has no record in the catalogue; offering one would invent an identity.
            if (LocalAlbums.IsLocal(query.AlbumKey, query.Album))
            {
                return Task.FromResult(results);
            }

            // The catalogue is organised by release, so an album name is the way in. A track
            // title alone would match a hundred different records.
            if (string.IsNullOrWhiteSpace(query.Album))
            {
                return Task.FromResult(results);
            }

            foreach (CatalogRelease release in Load())
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                double album = SimilarNames(query.Album, release.Title);
                int track = release.IndexOfTrack(query.Title);
                bool trackHit = track >= 0;

                if (album < 0.62 && !(trackHit && album >= 0.45))
                {
                    continue;
                }

                double score = trackHit ? Math.Max(album, 0.9) : album;
                score = Math.Min(1, score + 0.05 * SimilarNames(query.Artist, release.Artists));

                results.Add(new TagCandidate
                {
                    Provider = Name,
                    Title = trackHit ? release.Tracks[track] : query.Title,
                    Artist = release.Artists.Length > 0 ? release.Artists : query.Artist,
                    AlbumArtist = release.Artists,
                    Album = release.Title,
                    Genre = release.Genre,
                    Year = release.Year,
                    Track = trackHit ? (track + 1).ToString() : string.Empty,
                    CoverUrl = release.Image,
                    ReleaseId = release.Id,
                    Score = Math.Round(Math.Clamp(score, 0, 0.99), 3),
                    Detail = release.Label.Length > 0 ? "Local catalogue · " + release.Label : "Local catalogue"
                });
            }

            return Task.FromResult(results
                .OrderByDescending(c => c.Score)
                .Take(MaxResults)
                .ToList());
        }

        /// <summary>
        /// How much two names look like the same record. Comparing letters alone is useless here
        /// (two unrelated Spanish titles share most of their alphabet), so whole words decide,
        /// with an edit-distance fallback for one-word names and typos.
        /// </summary>
        private static double SimilarNames(string? left, string? right)
        {
            string a = NameKey(left);
            string b = NameKey(right);
            if (a.Length == 0 || b.Length == 0)
            {
                return 0;
            }

            double value;

            if (a == b)
            {
                value = 1;
            }
            else if (a.Length >= 8 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)))
            {
                value = 0.9;
            }
            else
            {
                HashSet<string> wordsLeft = Words(left);
                HashSet<string> wordsRight = Words(right);

                if (wordsLeft.Count > 1 && wordsRight.Count > 1)
                {
                    int hits = wordsLeft.Intersect(wordsRight, StringComparer.Ordinal).Count();
                    value = (double)hits / Math.Min(wordsLeft.Count, wordsRight.Count);
                }
                else
                {
                    value = EditRatio(a, b);
                }
            }

            // "Songs of the Vineyard, Vol. 11" shares four of its five words with
            // "Songs of the Vineyard / Hosanna", which is a different tape in the series.
            string volume = VolumeNumber(left);
            if (volume.Length > 0 && volume != VolumeNumber(right))
            {
                value = Math.Min(value, 0.58);
            }

            return value;
        }

        /// <summary>The number after "vol.", "volume", "parte" or "part", if the name has one.</summary>
        private static string VolumeNumber(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string[] parts = Fold(value).ToLowerInvariant().Split(
                new[] { ' ', '-', ':', ';', '.', ',', '/', '(', ')', '[', ']', '&', '–', '—' },
                StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] != "vol" && parts[i] != "volume" && parts[i] != "volumen"
                    && parts[i] != "part" && parts[i] != "parte")
                {
                    continue;
                }

                string number = parts[i + 1];
                if (number.Length > 0 && number.All(char.IsDigit))
                {
                    return number.TrimStart('0');
                }
            }

            return string.Empty;
        }

        internal static string NameKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var key = new StringBuilder(value.Length);
            foreach (char c in Fold(value).ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    key.Append(c);
                }
            }

            return key.ToString();
        }

        private static HashSet<string> Words(string? value)
        {
            var words = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(value))
            {
                return words;
            }

            var current = new StringBuilder();
            foreach (char c in Fold(value).ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    current.Append(c);
                }
                else if (current.Length > 0)
                {
                    if (current.Length > 1)
                    {
                        words.Add(current.ToString());
                    }

                    current.Clear();
                }
            }

            if (current.Length > 1)
            {
                words.Add(current.ToString());
            }

            return words;
        }

        /// <summary>Strips accents so "Águila" and "Aguila" are the same name.</summary>
        private static string Fold(string value)
        {
            string decomposed = value.Normalize(NormalizationForm.FormD);
            var plain = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    plain.Append(c);
                }
            }

            return plain.ToString().Normalize(NormalizationForm.FormC);
        }

        private static double EditRatio(string a, string b)
        {
            int[] previous = new int[b.Length + 1];
            int[] current = new int[b.Length + 1];

            for (int j = 0; j <= b.Length; j++)
            {
                previous[j] = j;
            }

            for (int i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                }

                Array.Copy(current, previous, current.Length);
            }

            return 1.0 - (double)previous[b.Length] / Math.Max(a.Length, b.Length);
        }

        /// <summary>Reads the catalogue once and again only when the file changes on disk.</summary>
        private static List<CatalogRelease> Load()
        {
            string path = CatalogFile;
            DateTime stamp;

            try
            {
                if (!File.Exists(path))
                {
                    return new List<CatalogRelease>();
                }

                stamp = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception)
            {
                return new List<CatalogRelease>();
            }

            lock (Gate)
            {
                if (stamp == _stamp)
                {
                    return _releases;
                }

                try
                {
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                    if (!document.RootElement.TryGetProperty("releases", out JsonElement rows)
                        || rows.ValueKind != JsonValueKind.Array)
                    {
                        return _releases;
                    }

                    var loaded = new List<CatalogRelease>();
                    foreach (JsonElement row in rows.EnumerateArray())
                    {
                        string genre = First(Strings(row, "generos"));
                        if (genre.Length == 0)
                        {
                            genre = First(Strings(row, "estilos"));
                        }

                        var release = new CatalogRelease
                        {
                            Id = MetadataHttp.Text(row, "id"),
                            Title = MetadataHttp.Str(row, "titulo"),
                            Artists = string.Join(" & ", Strings(row, "artistas")),
                            Year = MetadataHttp.Text(row, "year"),
                            Genre = genre,
                            Image = MetadataHttp.Str(row, "imagen"),
                            Label = LabelText(row)
                        };

                        release.Tracks.AddRange(Strings(row, "temas"));

                        if (release.Id.Length > 0 && release.Title.Length > 0)
                        {
                            loaded.Add(release);
                        }
                    }

                    _releases = loaded;
                    _stamp = stamp;
                }
                catch (Exception)
                {
                    // A half-written file keeps the previous catalogue instead of failing the search.
                }

                return _releases;
            }
        }

        private static string LabelText(JsonElement row)
        {
            if (!row.TryGetProperty("sellos", out JsonElement labels) || labels.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            foreach (JsonElement label in labels.EnumerateArray())
            {
                string name = MetadataHttp.Str(label, "nombre");
                if (name.Length == 0)
                {
                    continue;
                }

                string catno = MetadataHttp.Str(label, "catno");
                return catno.Length > 0 ? name + " " + catno : name;
            }

            return string.Empty;
        }

        private static List<string> Strings(JsonElement row, string name)
        {
            var list = new List<string>();
            if (!row.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string text = item.GetString() ?? string.Empty;
                    if (text.Length > 0)
                    {
                        list.Add(text);
                    }
                }
            }

            return list;
        }

        private static string First(List<string> values)
        {
            return values.Count > 0 ? values[0] : string.Empty;
        }
    }

    internal sealed class CatalogRelease
    {
        public string Id = string.Empty;

        public string Title = string.Empty;

        public string Artists = string.Empty;

        public string Year = string.Empty;

        public string Label = string.Empty;

        public string Genre = string.Empty;

        public string Image = string.Empty;

        public List<string> Tracks = new List<string>();

        public int IndexOfTrack(string? title)
        {
            string wanted = LocalCatalogProvider.NameKey(title);
            if (wanted.Length == 0)
            {
                return -1;
            }

            for (int i = 0; i < Tracks.Count; i++)
            {
                if (LocalCatalogProvider.NameKey(Tracks[i]) == wanted)
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
