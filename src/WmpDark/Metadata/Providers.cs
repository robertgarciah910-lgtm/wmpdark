using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// MusicBrainz recording search, with cover art from the Cover Art Archive.
    /// Rate limited to one request per second as the API requires.
    /// </summary>
    internal sealed class MusicBrainzProvider : IMetadataProvider
    {
        public string Name => "MusicBrainz";

        public async Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();
            if (string.IsNullOrWhiteSpace(query.Title))
            {
                return results;
            }

            string terms = "recording:\"" + query.Title + "\"";
            if (!string.IsNullOrWhiteSpace(query.Artist))
            {
                terms += " AND artist:\"" + query.Artist + "\"";
            }

            string url = "https://musicbrainz.org/ws/2/recording?query=" +
                         Uri.EscapeDataString(terms) + "&fmt=json&limit=12";

            await RequestSpacing.WaitAsync("musicbrainz", TimeSpan.FromMilliseconds(1100), cancellationToken);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, cancellationToken);
            if (document is null || !document.RootElement.TryGetProperty("recordings", out JsonElement recordings))
            {
                return results;
            }

            foreach (JsonElement recording in recordings.EnumerateArray())
            {
                var candidate = new TagCandidate
                {
                    Provider = Name,
                    Title = MetadataHttp.Str(recording, "title"),
                    Score = Math.Clamp(MetadataHttp.Num(recording, "score") / 100.0, 0, 1),
                    Detail = "MusicBrainz recording"
                };

                candidate.Artist = JoinArtists(recording);
                candidate.AlbumArtist = candidate.Artist;
                candidate.Genre = TopTag(recording);

                if (recording.TryGetProperty("releases", out JsonElement releases) && releases.ValueKind == JsonValueKind.Array)
                {
                    JsonElement? best = null;
                    foreach (JsonElement release in releases.EnumerateArray())
                    {
                        best ??= release;
                        if (!string.IsNullOrWhiteSpace(MetadataHttp.Str(release, "date")))
                        {
                            best = release;
                            break;
                        }
                    }

                    if (best is JsonElement chosenRelease)
                    {
                        candidate.Album = MetadataHttp.Str(chosenRelease, "title");
                        string date = MetadataHttp.Str(chosenRelease, "date");
                        candidate.Year = date.Length >= 4 ? date.Substring(0, 4) : string.Empty;
                        candidate.ReleaseId = MetadataHttp.Str(chosenRelease, "id");
                        candidate.Url = candidate.ReleaseId.Length > 0
                            ? "https://musicbrainz.org/release/" + candidate.ReleaseId
                            : string.Empty;
                        candidate.Label = FirstLabel(chosenRelease);

                        if (!string.IsNullOrEmpty(candidate.ReleaseId))
                        {
                            candidate.CoverUrl = "https://coverartarchive.org/release/" + candidate.ReleaseId + "/front-500";
                        }

                        if (chosenRelease.TryGetProperty("media", out JsonElement media)
                            && media.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement medium in media.EnumerateArray())
                            {
                                if (medium.TryGetProperty("track", out JsonElement track)
                                    && track.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (JsonElement t in track.EnumerateArray())
                                    {
                                        candidate.Track = MetadataHttp.Str(t, "number");
                                        candidate.Title = MetadataHttp.Str(t, "title") is { Length: > 0 } title
                                            ? title
                                            : candidate.Title;
                                        break;
                                    }
                                }

                                if (medium.TryGetProperty("position", out JsonElement position)
                                    && position.TryGetInt32(out int positionNumber))
                                {
                                    candidate.Disc = positionNumber.ToString();
                                }

                                break;
                            }
                        }
                    }
                }

                results.Add(candidate);
            }

            return results;
        }

        private static string JoinArtists(JsonElement recording)
        {
            if (!recording.TryGetProperty("artist-credit", out JsonElement credits)
                || credits.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var names = new List<string>();
            foreach (JsonElement credit in credits.EnumerateArray())
            {
                string name = MetadataHttp.Str(credit, "name");
                if (name.Length > 0)
                {
                    names.Add(name);
                }
            }

            return string.Join(" & ", names);
        }

        private static string TopTag(JsonElement recording)
        {
            if (!recording.TryGetProperty("tags", out JsonElement tags) || tags.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            string best = string.Empty;
            double bestCount = -1;
            foreach (JsonElement tag in tags.EnumerateArray())
            {
                double count = MetadataHttp.Num(tag, "count");
                if (count > bestCount)
                {
                    bestCount = count;
                    best = MetadataHttp.Str(tag, "name");
                }
            }

            return best;
        }

        private static string FirstLabel(JsonElement release)
        {
            if (!release.TryGetProperty("label-info", out JsonElement info)
                || info.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var names = new List<string>();
            foreach (JsonElement row in info.EnumerateArray())
            {
                if (row.TryGetProperty("label", out JsonElement label))
                {
                    string name = MetadataHttp.Str(label, "name");
                    if (name.Length > 0)
                    {
                        names.Add(name);
                    }
                }
            }

            return FacetRules.EditorLabel(names);
        }
    }

    /// <summary>
    /// Discogs release search. Discogs requires a personal token for API access, so this
    /// provider stays out of the way until one is entered in Tools → Settings.
    /// </summary>
    internal sealed class DiscogsProvider : IMetadataProvider
    {
        private readonly string _token;

        public DiscogsProvider(string token)
        {
            _token = token;
        }

        public string Name => "Discogs";

        public async Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();
            if (string.IsNullOrWhiteSpace(_token) || string.IsNullOrWhiteSpace(query.SearchText))
            {
                return results;
            }

            string url = "https://api.discogs.com/database/search?type=release&per_page=8&q=" +
                         Uri.EscapeDataString(query.SearchText);

            using JsonDocument? search = await GetAsync(url, cancellationToken);
            if (search is null
                || !search.RootElement.TryGetProperty("results", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            int inspected = 0;
            foreach (JsonElement item in items.EnumerateArray())
            {
                string display = MetadataHttp.Str(item, "title");
                string artist = query.Artist;
                string album = display;

                int dash = display.IndexOf(" - ", StringComparison.Ordinal);
                if (dash > 1)
                {
                    artist = display.Substring(0, dash).Trim();
                    album = display.Substring(dash + 3).Trim();
                }

                var candidate = new TagCandidate
                {
                    Provider = Name,
                    Title = query.Title,
                    Artist = artist,
                    AlbumArtist = artist,
                    Album = album,
                    Year = MetadataHttp.Str(item, "year"),
                    CoverUrl = MetadataHttp.Str(item, "cover_image"),
                    Score = 0.45,
                    Detail = "Discogs release"
                };

                candidate.Genre = FirstArrayValue(item, "genres");
                if (candidate.Genre.Length == 0)
                {
                    candidate.Genre = FirstArrayValue(item, "styles");
                }

                // The search endpoint only returns release-level data. Inspect a few releases
                // so the track title, number and duration can be filled in properly.
                string id = MetadataHttp.Num(item, "id").ToString("0");
                if (inspected < 3 && id.Length > 0)
                {
                    inspected++;
                    await EnrichFromReleaseAsync(candidate, id, query, cancellationToken);
                }

                results.Add(candidate);
            }

            return results;
        }

        private async Task EnrichFromReleaseAsync(TagCandidate candidate, string id, MetadataQuery query, CancellationToken token)
        {
            using JsonDocument? release = await GetAsync("https://api.discogs.com/releases/" + id, token);
            if (release is null)
            {
                return;
            }

            JsonElement root = release.RootElement;
            candidate.ReleaseId = id;
            candidate.Url = "https://www.discogs.com/release/" + id;

            if (root.TryGetProperty("labels", out JsonElement releaseLabels)
                && releaseLabels.ValueKind == JsonValueKind.Array)
            {
                candidate.Label = FacetRules.EditorLabel(
                    releaseLabels.EnumerateArray().Select(label => MetadataHttp.Str(label, "name")));
            }

            if (string.IsNullOrWhiteSpace(candidate.Album))
            {
                candidate.Album = MetadataHttp.Str(root, "title");
            }

            if (string.IsNullOrWhiteSpace(candidate.Artist)
                && root.TryGetProperty("artists", out JsonElement artists)
                && artists.ValueKind == JsonValueKind.Array)
            {
                candidate.Artist = string.Join(", ", artists.EnumerateArray().Select(a => MetadataHttp.Str(a, "name")));
                candidate.AlbumArtist = candidate.Artist;
            }

            if (root.TryGetProperty("released", out JsonElement released) && released.ValueKind == JsonValueKind.String)
            {
                string date = released.GetString() ?? string.Empty;
                if (date.Length >= 4)
                {
                    candidate.Year = date.Substring(0, 4);
                }
            }

            if (root.TryGetProperty("genres", out JsonElement genres) && genres.ValueKind == JsonValueKind.Array)
            {
                candidate.Genre = genres.EnumerateArray().Select(g => g.GetString()).FirstOrDefault() ?? candidate.Genre;
            }

            if (!root.TryGetProperty("tracklist", out JsonElement tracklist) || tracklist.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            JsonElement? match = null;
            foreach (JsonElement track in tracklist.EnumerateArray())
            {
                string type = MetadataHttp.Str(track, "type_");
                if (type.Length > 0 && !type.Equals("track", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string title = MetadataHttp.Str(track, "title");
                if (title.Length > 0)
                {
                    candidate.Tracklist.Add(title);
                }

                if (match is null)
                {
                    match = track;
                }

                if (TextMatch.Similarity(title, query.Title) > 0.6)
                {
                    match = track;
                    break;
                }
            }

            candidate.TrackConfirmed = candidate.Tracklist.Any(track =>
                TextMatch.Similarity(track, query.Title) >= 0.65);

            if (match is JsonElement chosen)
            {
                candidate.Title = MetadataHttp.Str(chosen, "title") is { Length: > 0 } title ? title : candidate.Title;
                candidate.Track = MetadataHttp.Str(chosen, "position");
                candidate.Duration = ParseDuration(MetadataHttp.Str(chosen, "duration"));
                candidate.Score = Math.Max(candidate.Score, 0.7);
            }
        }

        private static string FirstLabel(JsonElement release)
        {
            if (!release.TryGetProperty("label-info", out JsonElement info)
                || info.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var names = new List<string>();
            foreach (JsonElement row in info.EnumerateArray())
            {
                if (row.TryGetProperty("label", out JsonElement label))
                {
                    string name = MetadataHttp.Str(label, "name");
                    if (name.Length > 0)
                    {
                        names.Add(name);
                    }
                }
            }

            return FacetRules.EditorLabel(names);
        }

        private async Task<JsonDocument?> GetAsync(string url, CancellationToken token)
        {
            try
            {
                // Discogs allows about 60 requests a minute; the search plus three release
                // lookups must not trip that limit.
                await RequestSpacing.WaitAsync("discogs", TimeSpan.FromMilliseconds(1100), token);

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Authorization", "Discogs token=" + _token);
                request.Headers.TryAddWithoutValidation("User-Agent", "WmpDark/2.0");

                using HttpResponseMessage response = await MetadataHttp.Client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);

                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string FirstArrayValue(JsonElement element, string name)
        {
            if (element.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in array.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        return item.GetString() ?? string.Empty;
                    }
                }
            }

            return string.Empty;
        }

        private static double ParseDuration(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return 0;
            }

            string[] parts = value.Split(':');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int minutes)
                && int.TryParse(parts[1], out int seconds))
            {
                return minutes * 60 + seconds;
            }

            return 0;
        }
    }

    /// <summary>Apple's public iTunes Search API: no key, good coverage of commercial releases.</summary>
    internal sealed class ItunesProvider : IMetadataProvider
    {
        public string Name => "iTunes";

        public async Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();
            if (string.IsNullOrWhiteSpace(query.SearchText))
            {
                return results;
            }

            string url = "https://itunes.apple.com/search?entity=song&limit=15&term=" +
                         Uri.EscapeDataString(query.SearchText);

            await RequestSpacing.WaitAsync("itunes", TimeSpan.FromMilliseconds(1100), cancellationToken);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, cancellationToken);
            if (document is null || !document.RootElement.TryGetProperty("results", out JsonElement items))
            {
                return results;
            }

            int inspected = 0;

            foreach (JsonElement item in items.EnumerateArray())
            {
                string title = MetadataHttp.Str(item, "trackName");
                string artist = MetadataHttp.Str(item, "artistName");
                string album = MetadataHttp.Str(item, "collectionName");

                if (title.Length == 0)
                {
                    continue;
                }

                string artwork = MetadataHttp.Str(item, "artworkUrl100")
                    .Replace("100x100bb", "600x600bb", StringComparison.OrdinalIgnoreCase);

                var candidate = new TagCandidate
                {
                    Provider = Name,
                    Title = title,
                    Artist = artist,
                    AlbumArtist = MetadataHttp.Str(item, "collectionArtistName") is { Length: > 0 } collectionArtist
                        ? collectionArtist
                        : artist,
                    Album = album,
                    Genre = MetadataHttp.Str(item, "primaryGenreName"),
                    Year = YearOf(MetadataHttp.Str(item, "releaseDate")),
                    Track = MetadataHttp.Num(item, "trackNumber").ToString("0"),
                    Disc = MetadataHttp.Num(item, "discNumber").ToString("0"),
                    Duration = MetadataHttp.Num(item, "trackTimeMillis") / 1000.0,
                    CoverUrl = artwork,
                    Url = MetadataHttp.Str(item, "collectionViewUrl"),
                    Detail = "iTunes Store",
                    Score = Score(query, title, artist, album)
                };

                if (candidate.Track == "0")
                {
                    candidate.Track = string.Empty;
                }

                string collectionId = MetadataHttp.Num(item, "collectionId").ToString("0");
                if (inspected == 0 && collectionId != "0")
                {
                    inspected++;
                    await EnrichAlbumAsync(candidate, collectionId, query, cancellationToken);
                }

                results.Add(candidate);
            }

            return results;
        }

        /// <summary>
        /// One extra request for the first collection: Apple's search answers are per
        /// track, so the release tracklist (and therefore track confirmation) needs it.
        /// </summary>
        private static async Task EnrichAlbumAsync(
            TagCandidate candidate,
            string collectionId,
            MetadataQuery query,
            CancellationToken token)
        {
            await RequestSpacing.WaitAsync("itunes", TimeSpan.FromMilliseconds(1100), token);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(
                "https://itunes.apple.com/lookup?id=" + collectionId + "&entity=song&limit=200", token);

            if (document is null
                || !document.RootElement.TryGetProperty("results", out JsonElement rows)
                || rows.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement row in rows.EnumerateArray())
            {
                string name = MetadataHttp.Str(row, "trackName");
                if (name.Length > 0)
                {
                    candidate.Tracklist.Add(name);
                }
            }

            candidate.TrackConfirmed = NameTokens.TrackIn(query.Title, candidate.Tracklist);
        }

        private static double Score(MetadataQuery query, string title, string artist, string album)
        {
            double score = 0.5 * TextMatch.Similarity(query.Title, title)
                           + 0.32 * TextMatch.Similarity(query.Artist, artist)
                           + 0.18 * TextMatch.Similarity(query.Album, album);

            if (query.Duration > 5 && Math.Abs(query.Duration - 0) > 0)
            {
                // Duration adds confidence when the source provides it; iTunes always does.
                score = Math.Min(1, score + 0.05);
            }

            return Math.Round(score, 3);
        }

        private static string YearOf(string date)
        {
            return date.Length >= 4 ? date.Substring(0, 4) : string.Empty;
        }
    }

    /// <summary>Deezer's public API: no key, strong European catalogue and high-res covers.</summary>
    internal sealed class DeezerProvider : IMetadataProvider
    {
        public string Name => "Deezer";

        public async Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();
            if (string.IsNullOrWhiteSpace(query.SearchText))
            {
                return results;
            }

            string url = "https://api.deezer.com/search?limit=15&q=" + Uri.EscapeDataString(query.SearchText);

            await RequestSpacing.WaitAsync("deezer", TimeSpan.FromMilliseconds(300), cancellationToken);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, cancellationToken);
            if (document is null || !document.RootElement.TryGetProperty("data", out JsonElement items))
            {
                return results;
            }

            int inspected = 0;

            foreach (JsonElement item in items.EnumerateArray())
            {
                string title = MetadataHttp.Str(item, "title");
                if (title.Length == 0)
                {
                    continue;
                }

                string artist = string.Empty;
                string album = string.Empty;
                string cover = string.Empty;
                string albumId = string.Empty;

                if (item.TryGetProperty("artist", out JsonElement artistElement))
                {
                    artist = MetadataHttp.Str(artistElement, "name");
                }

                if (item.TryGetProperty("album", out JsonElement albumElement))
                {
                    album = MetadataHttp.Str(albumElement, "title");
                    cover = MetadataHttp.Str(albumElement, "cover_xl");
                    albumId = MetadataHttp.Num(albumElement, "id").ToString("0");
                    if (cover.Length == 0)
                    {
                        cover = MetadataHttp.Str(albumElement, "cover_big");
                    }
                }

                var candidate = new TagCandidate
                {
                    Provider = Name,
                    Title = title,
                    Artist = artist,
                    AlbumArtist = artist,
                    Album = album,
                    Duration = MetadataHttp.Num(item, "duration"),
                    CoverUrl = cover,
                    Url = MetadataHttp.Str(item, "link"),
                    Detail = "Deezer",
                    Score = Math.Round(
                        0.55 * TextMatch.Similarity(query.Title, title)
                        + 0.3 * TextMatch.Similarity(query.Artist, artist)
                        + 0.15 * TextMatch.Similarity(query.Album, album), 3)
                };

                // The track search has no label and no tracklist. Inspect a few albums so
                // the facet and the tracklist evidence exist where Deezer publishes them.
                if (inspected < 3 && albumId != "0")
                {
                    inspected++;
                    await EnrichAlbumAsync(candidate, albumId, query, cancellationToken);
                }

                results.Add(candidate);
            }

            return results;
        }

        private static async Task EnrichAlbumAsync(
            TagCandidate candidate,
            string albumId,
            MetadataQuery query,
            CancellationToken token)
        {
            await RequestSpacing.WaitAsync("deezer", TimeSpan.FromMilliseconds(300), token);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(
                "https://api.deezer.com/album/" + albumId, token);

            if (document is null)
            {
                return;
            }

            JsonElement root = document.RootElement;
            candidate.Label = FacetRules.EditorLabel(new[] { MetadataHttp.Str(root, "label") });

            string link = MetadataHttp.Str(root, "link");
            if (link.Length > 0)
            {
                candidate.Url = link;
            }

            if (!root.TryGetProperty("tracks", out JsonElement tracks)
                || tracks.ValueKind != JsonValueKind.Object
                || !tracks.TryGetProperty("data", out JsonElement rows)
                || rows.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement row in rows.EnumerateArray())
            {
                string name = MetadataHttp.Str(row, "title");
                if (name.Length > 0)
                {
                    candidate.Tracklist.Add(name);
                }
            }

            candidate.TrackConfirmed = NameTokens.TrackIn(query.Title, candidate.Tracklist);
        }
    }

    /// <summary>
    /// AcoustID audio fingerprint lookup. Needs Chromaprint's fpcalc.exe and a free
    /// application key; without either it quietly reports that it is unavailable.
    /// </summary>
    internal sealed class AcoustIdProvider : IMetadataProvider
    {
        private readonly string _clientKey;

        public AcoustIdProvider(string clientKey)
        {
            _clientKey = clientKey;
        }

        public string Name => "AcoustID";

        public static string? FindFpcalc()
        {
            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "fpcalc.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Chromaprint", "fpcalc.exe")
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string? path = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(path))
            {
                foreach (string folder in path.Split(Path.PathSeparator))
                {
                    try
                    {
                        string candidate = Path.Combine(folder.Trim(), "fpcalc.exe");
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                    catch (Exception)
                    {
                        // Malformed PATH entries are ignored.
                    }
                }
            }

            return null;
        }

        public async Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken)
        {
            var results = new List<TagCandidate>();
            if (string.IsNullOrWhiteSpace(_clientKey) || string.IsNullOrWhiteSpace(query.Path) || !File.Exists(query.Path))
            {
                return results;
            }

            string? fpcalc = FindFpcalc();
            if (fpcalc is null)
            {
                return results;
            }

            (string fingerprint, double duration) = await FingerprintAsync(fpcalc, query.Path, cancellationToken);
            if (fingerprint.Length == 0)
            {
                return results;
            }

            string url = "https://api.acoustid.org/v2/lookup?client=" + Uri.EscapeDataString(_clientKey) +
                         "&meta=recordings+releasegroups&duration=" + ((int)Math.Round(duration)).ToString() +
                         "&fingerprint=" + Uri.EscapeDataString(fingerprint);

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, cancellationToken);
            if (document is null
                || !document.RootElement.TryGetProperty("results", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (JsonElement result in items.EnumerateArray())
            {
                double score = MetadataHttp.Num(result, "score");
                double idDuration = MetadataHttp.Num(result, "duration");

                if (!result.TryGetProperty("recordings", out JsonElement recordings)
                    || recordings.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement recording in recordings.EnumerateArray())
                {
                    var candidate = new TagCandidate
                    {
                        Provider = Name,
                        Title = MetadataHttp.Str(recording, "title"),
                        Artist = string.Join(", ", RecordingArtists(recording)),
                        Duration = idDuration,
                        Detail = "AcoustID fingerprint",
                        Score = Math.Clamp(score, 0, 1)
                    };

                    candidate.AlbumArtist = candidate.Artist;

                    if (recording.TryGetProperty("releasegroups", out JsonElement groups)
                        && groups.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement group in groups.EnumerateArray())
                        {
                            candidate.Album = MetadataHttp.Str(group, "title");
                            if ("Album".Equals(MetadataHttp.Str(group, "type"), StringComparison.OrdinalIgnoreCase))
                            {
                                break;
                            }
                        }
                    }

                    if (candidate.Title.Length > 0)
                    {
                        results.Add(candidate);
                    }
                }
            }

            return results;
        }

        private static IEnumerable<string> RecordingArtists(JsonElement recording)
        {
            if (recording.TryGetProperty("artists", out JsonElement artists) && artists.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement artist in artists.EnumerateArray())
                {
                    string name = MetadataHttp.Str(artist, "name");
                    if (name.Length > 0)
                    {
                        yield return name;
                    }
                }
            }
        }

        private static async Task<(string Fingerprint, double Duration)> FingerprintAsync(
            string fpcalc, string path, CancellationToken token)
        {
            try
            {
                var start = new ProcessStartInfo(fpcalc)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                start.ArgumentList.Add("-json");
                start.ArgumentList.Add("-length");
                start.ArgumentList.Add("120");
                start.ArgumentList.Add(path);

                using Process process = Process.Start(start)!;
                string output = await process.StandardOutput.ReadToEndAsync(token);
                await process.WaitForExitAsync(token);

                using JsonDocument document = JsonDocument.Parse(output);
                return (MetadataHttp.Str(document.RootElement, "fingerprint"),
                        MetadataHttp.Num(document.RootElement, "duration"));
            }
            catch (Exception)
            {
                return (string.Empty, 0);
            }
        }
    }

    public sealed class MetadataResult
    {
        public List<TagCandidate> Candidates { get; } = new List<TagCandidate>();

        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>Runs every selected provider in parallel and merges the answers.</summary>
    internal static class MetadataService
    {
        public static IMetadataProvider Create(string name, AppSettings settings)
        {
            return name switch
            {
                "Discogs" => new DiscogsProvider(settings.DiscogsToken),
                "Local catalog" => new LocalCatalogProvider(),
                "iTunes" => new ItunesProvider(),
                "Deezer" => new DeezerProvider(),
                "AcoustID" => new AcoustIdProvider(settings.AcoustIdClient),
                _ => new MusicBrainzProvider()
            };
        }

        public static string[] ProviderNames => new[] { "MusicBrainz", "Discogs", "Local catalog", "iTunes", "Deezer", "AcoustID" };

        public static async Task<MetadataResult> SearchAsync(
            MetadataQuery query,
            IEnumerable<string> providers,
            AppSettings settings,
            CancellationToken cancellationToken)
        {
            var result = new MetadataResult();

            // off is a hard stop: not a note, not a partial pass, zero request.
            if (!MetadataMode.AllowsLookup)
            {
                result.Notes.Add("Metadata mode is off: no request was sent.");
                return result;
            }

            var selected = providers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // The fingerprint is the audio mode's job; the catalogue is search/verify.
            if (MetadataMode.AllowsFingerprint())
            {
                if (selected.Any(name => !string.Equals(name, "AcoustID", StringComparison.OrdinalIgnoreCase)))
                {
                    result.Notes.Add("Audio mode runs the fingerprint only; the catalogue is not queried.");
                }

                selected = new List<string> { "AcoustID" };
            }
            else
            {
                if (selected.RemoveAll(name => string.Equals(name, "AcoustID", StringComparison.OrdinalIgnoreCase)) > 0)
                {
                    result.Notes.Add("AcoustID is only used in audio mode.");
                }

                selected.RemoveAll(name => !MetadataMode.AllowsProvider(name));
            }

            if (selected.Contains("Discogs", StringComparer.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(settings.DiscogsToken))
            {
                result.Notes.Add("Discogs needs a personal token (Tools → Settings).");
            }

            if (selected.Contains("Local catalog", StringComparer.OrdinalIgnoreCase)
                && !File.Exists(LocalCatalogProvider.CatalogFile))
            {
                result.Notes.Add("Local catalogue needs catalogo_labels.json in the WmpDark data folder.");
            }

            if (selected.Contains("AcoustID", StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(settings.AcoustIdClient))
                {
                    result.Notes.Add("AcoustID needs an application key (Tools → Settings).");
                }

                if (AcoustIdProvider.FindFpcalc() is null)
                {
                    result.Notes.Add("AcoustID needs fpcalc.exe (Chromaprint) beside the app or on PATH.");
                }
            }

            var tasks = new List<Task<(string Name, List<TagCandidate> Items, string? Error)>>();
            foreach (string providerName in selected)
            {
                IMetadataProvider provider = Create(providerName, settings);
                tasks.Add(RunAsync(provider, query, cancellationToken));
            }

            foreach (var (name, items, error) in await Task.WhenAll(tasks))
            {
                if (error is not null)
                {
                    result.Notes.Add(name + ": " + error);
                    continue;
                }

                result.Candidates.AddRange(items);
            }

            foreach (TagCandidate candidate in result.Candidates)
            {
                candidate.Score = AdjustScore(query, candidate);
            }

            var deduped = result.Candidates
                .GroupBy(c => TextMatch.Normalize(c.Title) + "|" + TextMatch.Normalize(c.Artist))
                .Select(group => group.OrderByDescending(c => c.Score).First())
                .OrderByDescending(c => c.Score)
                .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .Take(80)
                .ToList();

            result.Candidates.Clear();
            result.Candidates.AddRange(deduped);
            return result;
        }

        /// <summary>
        /// Provider scores measure "is this the same recording", not "is this the release I
        /// want". Karaoke covers, tribute albums and live cuts routinely score 100% on
        /// MusicBrainz, so blend in title/artist/album agreement and demote known traps.
        /// </summary>
        private static double AdjustScore(MetadataQuery query, TagCandidate candidate)
        {
            double score = Math.Clamp(candidate.Score, 0, 1);
            string title = candidate.Title.ToLowerInvariant();
            string album = candidate.Album.ToLowerInvariant();

            if (query.Title.Length > 0)
            {
                score *= 0.55 + 0.45 * TextMatch.Similarity(query.Title, candidate.Title);
            }

            if (query.Artist.Length > 0 && TextMatch.Similarity(query.Artist, candidate.Artist) < 0.4)
            {
                score *= 0.6;
            }

            if (query.Album.Length > 0 && candidate.Album.Length > 0)
            {
                score *= 0.7 + 0.3 * TextMatch.Similarity(query.Album, candidate.Album);
            }

            string[] traps = { "karaoke", "tribute", "made famous", "in the style of", "backing track", "cover version" };
            foreach (string trap in traps)
            {
                if (title.Contains(trap, StringComparison.Ordinal) || album.Contains(trap, StringComparison.Ordinal))
                {
                    score *= 0.25;
                    break;
                }
            }

            if (query.Album.Length == 0
                && (title.Contains("live", StringComparison.Ordinal) || title.Contains("remix", StringComparison.Ordinal)))
            {
                score *= 0.78;
            }

            if (query.Duration > 10 && candidate.Duration > 10
                && Math.Abs(query.Duration - candidate.Duration) > 25)
            {
                score *= 0.85;
            }

            return Math.Round(Math.Clamp(score, 0, 1), 3);
        }

        private static async Task<(string, List<TagCandidate>, string?)> RunAsync(
            IMetadataProvider provider, MetadataQuery query, CancellationToken token)
        {
            try
            {
                List<TagCandidate> items = await provider.SearchAsync(query, token);
                return (provider.Name, items, null);
            }
            catch (OperationCanceledException)
            {
                return (provider.Name, new List<TagCandidate>(), "cancelled");
            }
            catch (Exception ex)
            {
                return (provider.Name, new List<TagCandidate>(), ex.Message);
            }
        }
    }
}
