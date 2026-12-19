using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>What one bar code lookup returned, plus the notes the owner should see.</summary>
    public sealed class BarcodeResult
    {
        /// <summary>The digits that were searched, empty when the input was text.</summary>
        public string Barcode { get; set; } = string.Empty;

        /// <summary>The typed text as searched, empty when the input was a bar code.</summary>
        public string Text { get; set; } = string.Empty;

        /// <summary>An English key the window shows through <see cref="Loc"/>, empty on success.</summary>
        public string Error { get; set; } = string.Empty;

        public List<TagCandidate> Candidates { get; } = new List<TagCandidate>();

        public List<string> Notes { get; } = new List<string>();

        public bool Ok => Error.Length == 0;

        /// <summary>What the window shows: the digits, or the text that was searched.</summary>
        public string Label => Barcode.Length > 0 ? Barcode : Text;
    }

    /// <summary>
    /// Manual metadata search from the code printed on a disc. Like a ripper's box, it takes
    /// either a bar code (UPC / EAN / GTIN, digits only) or the matrix text pressed into the
    /// disc, which is what a release without a bar code carries.
    ///
    /// MusicBrainz answers without any account, key or token; Discogs is asked as well, but
    /// only when a token is already saved, because its API answers 401 to every
    /// unauthenticated request. A bar code is searched in the bar code field, the matrix text
    /// as free text — the same split the sources themselves use.
    ///
    /// Nothing is written here. The window lists the candidates with their tracklist and
    /// cover, and the owner confirms before anything is tagged.
    /// </summary>
    public static class BarcodeLookup
    {
        public const int MinDigits = 8;

        public const int MaxDigits = 14;

        /// <summary>Shown by the window; also the key its translation lives under.</summary>
        public const string InvalidMessage =
            "A bar code has 8 to 14 digits. Scan it again or type the digits only.";

        /// <summary>Shown by the window; also the key its translation lives under.</summary>
        public const string TextMessage = "Type a bar code or the text printed on the disc.";

        /// <summary>Shown by the window; also the key its translation lives under.</summary>
        public const string OffMessage = "Metadata mode is off: the bar code lookup was not sent.";

        /// <summary>The source that needs no account, key or token.</summary>
        public const string TokenlessSource = "MusicBrainz";

        /// <summary>
        /// Digits of the code, with the spaces and dashes a scanner or a printed label may
        /// add. An empty answer means the text is not a bar code.
        /// </summary>
        public static string Normalize(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var digits = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                if (char.IsDigit(c))
                {
                    digits.Append(c);
                }
                else if (c == ' ' || c == '-' || c == '\t' || c == '.' || c == '_')
                {
                    continue;
                }
                else
                {
                    return string.Empty;
                }
            }

            string code = digits.ToString();
            return code.Length >= MinDigits && code.Length <= MaxDigits ? code : string.Empty;
        }

        /// <summary>True when every character the owner typed is a digit.</summary>
        public static bool IsDigitsOnly(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            foreach (char c in raw)
            {
                if (char.IsDigit(c))
                {
                    continue;
                }

                if (c == ' ' || c == '-' || c == '\t' || c == '.' || c == '_')
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        /// <summary>
        /// True for the shape of a catalogue number: one word of digits and letters (PM0427,
        /// PMC427, 88697215512). It goes to the catno field, because the free text field also
        /// matches other labels' releases that carry the same letters.
        /// </summary>
        public static bool IsCatalogueNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 3 || text.Length > 15)
            {
                return false;
            }

            bool letter = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || c == '/' || c == '\\')
                {
                    return false;
                }

                if (char.IsLetter(c))
                {
                    letter = true;
                    continue;
                }

                if (!char.IsDigit(c) && c != '-' && c != '.')
                {
                    return false;
                }
            }

            // A digit string is a bar code and never reaches this test; a catalogue number
            // carries at least one letter.
            return letter;
        }

        /// <summary>The typed text as a search term: trimmed, with runs of spaces collapsed.</summary>
        public static string TextQuery(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var text = new StringBuilder(raw.Length);
            bool space = false;

            foreach (char c in raw.Trim())
            {
                if (char.IsWhiteSpace(c))
                {
                    space = true;
                    continue;
                }

                if (space && text.Length > 0)
                {
                    text.Append(' ');
                }

                space = false;
                text.Append(c);
            }

            return text.ToString();
        }

        /// <summary>
        /// The code as printed, and the same number in the neighbouring GTIN length. A 12-digit
        /// UPC-A is stored as 13 digits with a leading zero on many releases, and the other way
        /// round; one request per form is cheaper than a lookup that finds nothing.
        /// </summary>
        public static IReadOnlyList<string> Forms(string normalized)
        {
            var forms = new List<string>();
            if (normalized.Length == 0)
            {
                return forms;
            }

            forms.Add(normalized);

            if (normalized.Length == 12)
            {
                forms.Add("0" + normalized);
            }
            else if (normalized.Length == 13)
            {
                if (normalized[0] == '0')
                {
                    forms.Add(normalized.Substring(1));
                }
            }
            else if (normalized.Length == 14 && normalized[0] == '0')
            {
                forms.Add(normalized.Substring(1));
            }

            return forms;
        }

        /// <summary>MusicBrainz release search restricted to the bar code field. No token.</summary>
        public static string MusicBrainzUrl(string form)
        {
            return "https://musicbrainz.org/ws/2/release/?query=barcode:"
                   + Uri.EscapeDataString(form) + "&fmt=json&limit=10";
        }

        /// <summary>The release itself, for the tracklist the search result does not carry.</summary>
        public static string MusicBrainzTracklistUrl(string releaseId)
        {
            return "https://musicbrainz.org/ws/2/release/" + Uri.EscapeDataString(releaseId)
                   + "?inc=recordings&fmt=json";
        }

        /// <summary>
        /// Discogs search by bar code. Empty when no token is saved, because Discogs answers
        /// 401 to every request without one.
        /// </summary>
        public static string DiscogsUrl(string barcode, string token)
        {
            if (string.IsNullOrWhiteSpace(barcode) || string.IsNullOrWhiteSpace(token))
            {
                return string.Empty;
            }

            return "https://api.discogs.com/database/search?type=release&per_page=8&barcode="
                   + Uri.EscapeDataString(barcode);
        }

        /// <summary>
        /// Discogs search by free text, used for matrix text such as "SONOPRESS JES 1 D360".
        /// Empty when no token is saved.
        /// </summary>
        public static string DiscogsTextUrl(string text, string token)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(token))
            {
                return string.Empty;
            }

            return "https://api.discogs.com/database/search?type=release&per_page=8&q="
                   + Uri.EscapeDataString(text);
        }

        /// <summary>
        /// Discogs search by catalogue number, the code printed on the spine or the disc face
        /// (PM0427, PMC427). Empty when no token is saved.
        /// </summary>
        public static string DiscogsCatNoUrl(string text, string token)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(token))
            {
                return string.Empty;
            }

            return "https://api.discogs.com/database/search?type=release&per_page=8&catno="
                   + Uri.EscapeDataString(text);
        }

        /// <summary>Looks the code or text up on every source that can answer in the current mode.</summary>
        public static async Task<BarcodeResult> SearchAsync(
            string? raw,
            AppSettings settings,
            CancellationToken cancellationToken)
        {
            var result = new BarcodeResult();
            string typed = (raw ?? string.Empty).Trim();
            string code = Normalize(typed);
            string text = TextQuery(typed);

            if (code.Length == 0)
            {
                // A string of digits is a bar code, so the length decides. Anything with a
                // letter is the matrix text, which some releases carry instead of a bar code.
                if (IsDigitsOnly(typed))
                {
                    result.Text = text;
                    result.Error = InvalidMessage;
                    return result;
                }

                if (text.Length < 3)
                {
                    result.Text = text;
                    result.Error = TextMessage;
                    return result;
                }

                result.Text = text;
            }
            else
            {
                result.Barcode = code;
            }

            if (!MetadataMode.AllowsCatalog())
            {
                result.Error = OffMessage;
                return result;
            }

            // A bar code is a field in both sources. Matrix text is a pressing identifier, and
            // only Discogs holds it: MusicBrainz has no matrix field, and its free text search
            // answers with unrelated releases that share a word.
            if (result.Barcode.Length > 0)
            {
                await SearchMusicBrainzAsync(result, cancellationToken);
            }

            string token = settings?.DiscogsToken ?? string.Empty;
            if (string.IsNullOrWhiteSpace(token))
            {
                result.Notes.Add(result.Barcode.Length > 0
                    ? "Discogs needs a token: the bar code was searched on " + TokenlessSource + " only."
                    : "Discogs needs a token, and it is the only source that holds matrix text.");
            }
            else
            {
                if (result.Barcode.Length > 0)
                {
                    await SearchDiscogsAsync(
                        DiscogsUrl(result.Barcode, token), token, 0.95, "barcode match", result, cancellationToken);
                }
                else if (IsCatalogueNumber(result.Text))
                {
                    // The number on the spine or the disc face: catno, not free text, because
                    // the free text field also answers with other labels' releases.
                    await SearchDiscogsAsync(
                        DiscogsCatNoUrl(result.Text, token), token, 0.9,
                        "catalogue number match", result, cancellationToken);
                }
                else
                {
                    // The matrix text pressed into the disc.
                    await SearchDiscogsAsync(
                        DiscogsTextUrl(result.Text, token), token, 0.85,
                        "text match", result, cancellationToken);
                }
            }

            if (result.Candidates.Count == 0 && result.Notes.Count == 0)
            {
                result.Notes.Add(result.Barcode.Length > 0
                    ? "No release carries this bar code."
                    : "No release carries this text.");
            }

            return result;
        }

        private static async Task SearchMusicBrainzAsync(
            BarcodeResult result,
            CancellationToken cancellationToken)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // Only a bar code reaches this method: matrix text is searched on Discogs.
            IEnumerable<string> urls = Forms(result.Barcode).Select(MusicBrainzUrl);

            foreach (string url in urls)
            {
                await RequestSpacing.WaitAsync("musicbrainz", TimeSpan.FromMilliseconds(1100), cancellationToken);

                using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, cancellationToken);

                if (document is null)
                {
                    continue;
                }

                foreach (TagCandidate candidate in ParseMusicBrainz(document, result.Barcode))
                {
                    if (seen.Add(candidate.ReleaseId))
                    {
                        result.Candidates.Add(candidate);
                    }
                }

                // The printed form is asked first and is the one that matches; a second form
                // is only worth asking when the first found nothing.
                if (result.Candidates.Count > 0)
                {
                    break;
                }
            }

            // The search result carries the release, not its tracks. Three releases are
            // enough for a manual choice; each one is a request, so the rest stay without
            // a tracklist instead of spending the source's rate limit.
            int enriched = 0;
            foreach (TagCandidate candidate in result.Candidates)
            {
                if (enriched >= 3)
                {
                    break;
                }

                if (candidate.ReleaseId.Length == 0)
                {
                    continue;
                }

                enriched++;
                await RequestSpacing.WaitAsync("musicbrainz", TimeSpan.FromMilliseconds(1100), cancellationToken);

                using JsonDocument? release = await MetadataHttp.GetJsonAsync(
                    MusicBrainzTracklistUrl(candidate.ReleaseId), cancellationToken);

                if (release is not null)
                {
                    FillTracklist(release.RootElement, candidate);
                }
            }
        }

        private static async Task SearchDiscogsAsync(
            string url,
            string token,
            double score,
            string match,
            BarcodeResult result,
            CancellationToken cancellationToken)
        {
            if (url.Length == 0)
            {
                return;
            }

            try
            {
                await RequestSpacing.WaitAsync("discogs", TimeSpan.FromMilliseconds(1100), cancellationToken);

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Authorization", "Discogs token=" + token);
                request.Headers.TryAddWithoutValidation("User-Agent", "WmpDark/2.0");

                using HttpResponseMessage response = await MetadataHttp.Client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                using JsonDocument search = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken));

                if (!search.RootElement.TryGetProperty("results", out JsonElement items)
                    || items.ValueKind != JsonValueKind.Array)
                {
                    return;
                }

                int inspected = 0;
                foreach (JsonElement item in items.EnumerateArray())
                {
                    TagCandidate candidate = CandidateFromDiscogsSearch(item, score, match);
                    string id = candidate.ReleaseId;

                    // The same release can answer the text search and the catalogue number
                    // search; the owner sees it once, with the better evidence.
                    TagCandidate? existing = result.Candidates.FirstOrDefault(found =>
                        found.Provider == "Discogs"
                        && id.Length > 0
                        && string.Equals(found.ReleaseId, id, StringComparison.Ordinal));

                    if (existing is not null)
                    {
                        continue;
                    }

                    if (inspected < 3 && id.Length > 0)
                    {
                        inspected++;
                        await FillFromDiscogsReleaseAsync(id, token, candidate, cancellationToken);
                    }

                    result.Candidates.Add(candidate);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A failing second source leaves the first source's answer in place; the
                // transport has already noted the status for the report.
            }
        }

        private static TagCandidate CandidateFromDiscogsSearch(JsonElement item, double score, string match)
        {
            string display = MetadataHttp.Str(item, "title");
            string artist = string.Empty;
            string album = display;

            int dash = display.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 1)
            {
                artist = display.Substring(0, dash).Trim();
                album = display.Substring(dash + 3).Trim();
            }

            var candidate = new TagCandidate
            {
                Provider = "Discogs",
                Artist = artist,
                AlbumArtist = artist,
                Album = album,
                Year = MetadataHttp.Str(item, "year"),
                CoverUrl = MetadataHttp.Str(item, "cover_image"),
                ReleaseId = MetadataHttp.Text(item, "id"),
                Score = score,
                Detail = match
            };

            candidate.Url = candidate.ReleaseId.Length > 0
                ? "https://www.discogs.com/release/" + candidate.ReleaseId
                : string.Empty;

            return candidate;
        }

        private static async Task FillFromDiscogsReleaseAsync(
            string id,
            string token,
            TagCandidate candidate,
            CancellationToken cancellationToken)
        {
            try
            {
                await RequestSpacing.WaitAsync("discogs", TimeSpan.FromMilliseconds(1100), cancellationToken);

                using var request = new HttpRequestMessage(
                    HttpMethod.Get, "https://api.discogs.com/releases/" + Uri.EscapeDataString(id));
                request.Headers.TryAddWithoutValidation("Authorization", "Discogs token=" + token);
                request.Headers.TryAddWithoutValidation("User-Agent", "WmpDark/2.0");

                using HttpResponseMessage response = await MetadataHttp.Client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                using JsonDocument document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken));

                JsonElement root = document.RootElement;

                if (string.IsNullOrWhiteSpace(candidate.Album))
                {
                    candidate.Album = MetadataHttp.Str(root, "title");
                }

                if (string.IsNullOrWhiteSpace(candidate.Artist)
                    && root.TryGetProperty("artists", out JsonElement artists)
                    && artists.ValueKind == JsonValueKind.Array)
                {
                    candidate.Artist = string.Join(", ",
                        artists.EnumerateArray().Select(a => MetadataHttp.Str(a, "name")));
                    candidate.AlbumArtist = candidate.Artist;
                }

                if (root.TryGetProperty("labels", out JsonElement labels)
                    && labels.ValueKind == JsonValueKind.Array)
                {
                    candidate.Label = FacetRules.EditorLabel(
                        labels.EnumerateArray().Select(label => MetadataHttp.Str(label, "name")));
                }

                if (root.TryGetProperty("released", out JsonElement released)
                    && released.ValueKind == JsonValueKind.String)
                {
                    string date = released.GetString() ?? string.Empty;
                    if (date.Length >= 4)
                    {
                        candidate.Year = date.Substring(0, 4);
                    }
                }

                if (root.TryGetProperty("genres", out JsonElement genres)
                    && genres.ValueKind == JsonValueKind.Array)
                {
                    candidate.Genre = genres.EnumerateArray()
                        .Select(g => g.GetString())
                        .FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)) ?? candidate.Genre;
                }

                if (root.TryGetProperty("formats", out JsonElement formats)
                    && formats.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement format in formats.EnumerateArray())
                    {
                        string name = MetadataHttp.Str(format, "name");
                        if (name.Length > 0)
                        {
                            candidate.Format = name;
                            break;
                        }
                    }
                }

                if (root.TryGetProperty("tracklist", out JsonElement tracklist)
                    && tracklist.ValueKind == JsonValueKind.Array)
                {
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
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // The search row stays usable without the release detail.
            }
        }

        /// <summary>Turns a MusicBrainz release search answer into one candidate per release.</summary>
        internal static List<TagCandidate> ParseMusicBrainz(JsonDocument document, string barcode)
        {
            var candidates = new List<TagCandidate>();

            if (!document.RootElement.TryGetProperty("releases", out JsonElement releases)
                || releases.ValueKind != JsonValueKind.Array)
            {
                return candidates;
            }

            foreach (JsonElement release in releases.EnumerateArray())
            {
                string id = MetadataHttp.Str(release, "id");
                string title = MetadataHttp.Str(release, "title");

                if (string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                string date = MetadataHttp.Str(release, "date");
                string label = FirstLabel(release);

                var candidate = new TagCandidate
                {
                    Provider = TokenlessSource,
                    Album = title,
                    Artist = JoinArtists(release),
                    Year = date.Length >= 4 ? date.Substring(0, 4) : string.Empty,
                    Label = label,
                    ReleaseId = id,
                    Url = id.Length > 0 ? "https://musicbrainz.org/release/" + id : string.Empty,
                    Score = Math.Clamp(MetadataHttp.Num(release, "score") / 100.0, 0.9, 1),
                    Detail = "barcode match"
                };

                candidate.AlbumArtist = candidate.Artist;
                candidate.Facet = FacetRules.Resolve(label);

                if (id.Length > 0)
                {
                    candidate.CoverUrl = "https://coverartarchive.org/release/" + id + "/front-500";
                }

                if (release.TryGetProperty("media", out JsonElement media)
                    && media.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement medium in media.EnumerateArray())
                    {
                        string format = MetadataHttp.Str(medium, "format");
                        if (format.Length > 0)
                        {
                            candidate.Format = format;
                            break;
                        }
                    }
                }

                string found = MetadataHttp.Str(release, "barcode");
                if (found.Length > 0 && barcode.Length > 0
                    && !string.Equals(found, barcode, StringComparison.Ordinal))
                {
                    // The neighbouring form matched: say so, because the printed digits differ.
                    candidate.Detail = "barcode match (" + found + ")";
                }

                candidates.Add(candidate);
            }

            return candidates;
        }

        /// <summary>Fills the tracklist from a release answer, keeping the medium order.</summary>
        internal static void FillTracklist(JsonElement release, TagCandidate candidate)
        {
            if (!release.TryGetProperty("media", out JsonElement media)
                || media.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement medium in media.EnumerateArray())
            {
                if (!medium.TryGetProperty("tracks", out JsonElement tracks)
                    || tracks.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement track in tracks.EnumerateArray())
                {
                    string title = MetadataHttp.Str(track, "title");
                    if (title.Length > 0)
                    {
                        candidate.Tracklist.Add(title);
                    }
                }
            }

            if (release.TryGetProperty("label-info", out JsonElement info)
                && info.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (JsonElement row in info.EnumerateArray())
                {
                    if (row.TryGetProperty("label", out JsonElement labelElement))
                    {
                        string name = MetadataHttp.Str(labelElement, "name");
                        if (name.Length > 0)
                        {
                            names.Add(name);
                        }
                    }
                }

                string label = FacetRules.EditorLabel(names);

                if (label.Length > 0)
                {
                    candidate.Label = label;
                    candidate.Facet = FacetRules.Resolve(label);
                }
            }
        }

        private static string JoinArtists(JsonElement release)
        {
            if (!release.TryGetProperty("artist-credit", out JsonElement credits)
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
}
