using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>What came back from an AI answer, already validated against one album.</summary>
    public sealed class TagImportResult
    {
        public List<TagProposal> Proposals { get; } = new List<TagProposal>();

        public int ChangedFiles { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// Carries one album to whatever AI the user trusts and brings the answer back as
    /// proposals. Nothing here talks to a service by itself: the prompt is text the user
    /// copies, and the answer is text the user pastes. The optional endpoint call is the
    /// only network path and it also returns plain text that is parsed and verified here.
    /// </summary>
    public static class TagExchange
    {
        public const string DefaultEndpoint = "https://opencode.ai/zen/v1/chat/completions";

        /// <summary>The text the user pastes into any assistant, free or paid.</summary>
        public static string BuildPrompt(
            IReadOnlyList<LibraryTrack> albumTracks,
            IReadOnlyList<LibraryTrack> library,
            bool localAlbum = false)
        {
            var builder = new StringBuilder();
            string album = Dominant(albumTracks.Select(track => track.Album));
            string albumArtist = Dominant(albumTracks.Select(track => track.AlbumArtist));
            string folder = FolderName(albumTracks.Count > 0 ? albumTracks[0].Path : string.Empty);

            builder.AppendLine("Corrige las etiquetas de este album. Trabaja SOLO con la evidencia que te doy.");
            builder.AppendLine();
            builder.AppendLine("REGLAS");
            builder.AppendLine("- No inventes datos que no aparezcan en la evidencia: ni nombres, ni anos, ni titulos.");
            builder.AppendLine("- Si no puedes deducir un campo, dejalo vacio (\"\").");
            builder.AppendLine("- No cambies un valor que ya esta bien por otro que te guste mas.");
            builder.AppendLine("- Manten el idioma y la grafia de los nombres que ya existen.");
            // A list numbered from 0 in the schema made the model shift every track down by one.
            builder.AppendLine("- Los numeros de pista empiezan en 1: la primera pista de un disco es 1, nunca 0.");
            builder.AppendLine("- Devuelve una entrada en \"tracks\" por cada archivo de la lista, aunque no cambie nada en el.");
            builder.AppendLine("- Devuelve SOLO el JSON, sin explicaciones y sin bloques de codigo.");

            if (localAlbum)
            {
                builder.AppendLine("- Este album esta marcado local / no catalogable: no propongas album, artista del album, sello, numero de catalogo ni credito de catalogo. Solo campos por archivo.");
            }

            builder.AppendLine();
            builder.AppendLine("ESQUEMA");
            builder.AppendLine(localAlbum
                ? "{\"tracks\":[{\"file\":\"nombre exacto del archivo\",\"title\":\"\",\"artist\":\"\",\"track\":1}]}"
                : "{\"album\":\"\",\"albumArtist\":\"\",\"year\":\"\",\"tracks\":[{\"file\":\"nombre exacto del archivo\",\"title\":\"\",\"artist\":\"\",\"track\":1}]}");
            builder.AppendLine();
            builder.AppendLine("EVIDENCIA");
            builder.AppendLine("Album actual: \"" + album + "\"");
            builder.AppendLine("Artista del album actual: \"" + albumArtist + "\"");
            builder.AppendLine("Carpeta: \"" + folder + "\"");

            if (localAlbum)
            {
                builder.AppendLine("Clasificacion: album local / no catalogable (no tiene ficha de catalogo que buscar).");
            }

            var related = RelatedArtistNames(albumArtist, library);
            if (related.Count > 0)
            {
                builder.AppendLine("Nombres de artista que esta biblioteca ya usa para este interprete: " +
                                   string.Join(" | ", related));
            }

            builder.AppendLine("Pistas:");
            int index = 0;
            foreach (LibraryTrack track in albumTracks
                         .OrderBy(track => track.DiscNumber)
                         .ThenBy(track => track.TrackNumber)
                         .ThenBy(track => Path.GetFileName(track.Path), StringComparer.CurrentCultureIgnoreCase))
            {
                index++;
                builder.AppendLine(
                    index + ". archivo=\"" + Path.GetFileName(track.Path) + "\"" +
                    "; titulo=\"" + track.Title + "\"" +
                    "; artista=\"" + track.Artist + "\"" +
                    "; artista del album=\"" + track.AlbumArtist + "\"" +
                    "; album=\"" + track.Album + "\"" +
                    "; numero=\"" + (track.TrackNumber > 0 ? track.TrackNumber.ToString() : string.Empty) + "\"" +
                    "; duracion=" + track.Duration.ToString("0") + "s");
            }

            return builder.ToString();
        }

        /// <summary>Reads an answer, keeps only real changes and explains what it touched.</summary>
        public static TagImportResult Parse(string response, IReadOnlyList<LibraryTrack> albumTracks, bool localAlbum = false)
        {
            var result = new TagImportResult();

            if (string.IsNullOrWhiteSpace(response))
            {
                result.Error = "Paste the answer first.";
                return result;
            }

            string text = StripFences(response.Trim());
            int start = text.IndexOf('{');
            int end = text.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                result.Error = "No JSON object found in the answer.";
                return result;
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(text.Substring(start, end - start + 1));
            }
            catch (Exception ex)
            {
                result.Error = "The answer is not valid JSON: " + ex.Message;
                return result;
            }

            if (node is null)
            {
                result.Error = "The answer is empty.";
                return result;
            }

            string album = localAlbum ? string.Empty : Read(node, "album");
            string albumArtist = localAlbum ? string.Empty : Read(node, "albumArtist");
            string year = localAlbum ? string.Empty : Read(node, "year");

            var albumAssignments = new List<TagAssignment>();
            foreach (LibraryTrack track in albumTracks)
            {
                var assignment = new TagAssignment { Path = track.Path };
                if (Differs(track.Album, album)) assignment.Album = album;
                if (Differs(track.AlbumArtist, albumArtist)) assignment.AlbumArtist = albumArtist;
                if (Differs(track.Year, year)) assignment.Year = year;

                if (assignment.Album is not null || assignment.AlbumArtist is not null ||
                    assignment.Year is not null)
                {
                    albumAssignments.Add(assignment);
                }
            }

            if (albumAssignments.Count > 0)
            {
                result.Proposals.Add(new TagProposal
                {
                    Header = "AI: album details",
                    Change = Join(
                        Dict("album", album),
                        Dict("album artist", albumArtist),
                        Dict("year", year)),
                    Detail = "From the answer you pasted, applied only where it differs. " +
                             albumAssignments.Count + " file(s).",
                    Assignments = albumAssignments
                });
            }

            var byName = new Dictionary<string, LibraryTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (LibraryTrack track in albumTracks)
            {
                byName[Path.GetFileName(track.Path)] = track;
            }

            var trackAssignments = new List<TagAssignment>();
            var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int titles = 0, artists = 0, numbers = 0;
            int unknownFiles = 0;

            if (node["tracks"] is JsonArray tracks)
            {
                foreach (JsonNode? item in tracks)
                {
                    if (item is null)
                    {
                        continue;
                    }

                    string file = Read(item, "file");
                    if (file.Length == 0 || !byName.TryGetValue(Path.GetFileName(file), out LibraryTrack? track))
                    {
                        unknownFiles++;
                        continue;
                    }

                    string title = Read(item, "title");
                    string artist = Read(item, "artist");
                    string number = Read(item, "track");

                    var assignment = new TagAssignment { Path = track.Path };
                    if (Differs(track.Title, title))
                    {
                        assignment.Title = title;
                        titles++;
                    }

                    if (Differs(track.Artist, artist))
                    {
                        assignment.Artist = artist;
                        artists++;
                    }

                    if (number.Length > 0 && int.TryParse(number, out int parsed) &&
                        parsed > 0 && parsed != track.TrackNumber)
                    {
                        assignment.Track = parsed.ToString();
                        numbers++;
                    }

                    if (assignment.Title is not null || assignment.Artist is not null ||
                        assignment.Track is not null)
                    {
                        trackAssignments.Add(assignment);
                        touched.Add(track.Path);
                    }
                }
            }

            if (trackAssignments.Count > 0)
            {
                result.Proposals.Add(new TagProposal
                {
                    Header = "AI: track details",
                    Change = string.Join(" · ", new[]
                    {
                        titles > 0 ? titles + " title(s)" : string.Empty,
                        artists > 0 ? artists + " artist(s)" : string.Empty,
                        numbers > 0 ? numbers + " track number(s)" : string.Empty
                    }.Where(part => part.Length > 0)),
                    Detail = "Matched by file name; anything that already agreed was left out. " +
                             trackAssignments.Count + " file(s)." +
                             (unknownFiles > 0 ? " " + unknownFiles + " line(s) named a file this album does not have." : string.Empty),
                    Assignments = trackAssignments
                });
            }

            foreach (TagProposal proposal in result.Proposals)
            {
                foreach (TagAssignment assignment in proposal.Assignments)
                {
                    touched.Add(assignment.Path);
                }
            }

            result.ChangedFiles = touched.Count;

            if (result.Proposals.Count == 0)
            {
                result.Error = "The answer agrees with what the files already say: nothing to change.";
            }

            return result;
        }

        /// <summary>
        /// Optional: ask an OpenAI-compatible endpoint directly. The answer is still parsed
        /// and reviewed as text, never trusted as instructions.
        /// </summary>
        public static async Task<string> AskAsync(
            string endpoint,
            string model,
            string key,
            string prompt,
            CancellationToken token)
        {
            if (!MetadataMode.AllowsLookup)
            {
                throw new InvalidOperationException("Metadata mode is off: the request was not sent.");
            }

            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new InvalidOperationException("No endpoint address.");
            }

            if (string.IsNullOrWhiteSpace(model))
            {
                throw new InvalidOperationException("No model name.");
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            var body = new
            {
                model,
                temperature = 0,
                messages = new[] { new { role = "user", content = prompt } }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Trim())
            {
                Content = JsonContent.Create(body)
            };

            if (!string.IsNullOrWhiteSpace(key))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            }

            using HttpResponseMessage response = await http.SendAsync(request, token);
            string text = await response.Content.ReadAsStringAsync(token);

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    "HTTP " + (int)response.StatusCode + ": " + Shorten(text, 240));
            }

            using JsonDocument document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("choices", out JsonElement choices) ||
                choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                throw new InvalidOperationException("The endpoint answered without choices: " + Shorten(text, 240));
            }

            JsonElement message = choices[0].GetProperty("message");
            string? content = message.TryGetProperty("content", out JsonElement value)
                ? value.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(content))
            {
                throw new InvalidOperationException("The endpoint answered with an empty message.");
            }

            return content!;
        }

        // ==================== helpers ====================

        private static bool Differs(string current, string proposed)
        {
            if (string.IsNullOrWhiteSpace(proposed))
            {
                return false;
            }

            return !string.Equals((current ?? string.Empty).Trim(), proposed.Trim(),
                StringComparison.CurrentCultureIgnoreCase);
        }

        private static string Read(JsonNode node, string name)
        {
            try
            {
                JsonNode? value = node[name];
                if (value is null)
                {
                    return string.Empty;
                }

                return value.GetValueKind() == JsonValueKind.String
                    ? (value.GetValue<string>() ?? string.Empty).Trim()
                    : value.ToJsonString().Trim('"', ' ');
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string Dict(string name, string value) =>
            value.Length == 0 ? string.Empty : name + "='" + value + "'";

        private static string Join(params string[] parts) =>
            string.Join(" · ", parts.Where(part => part.Length > 0));

        private static string StripFences(string text)
        {
            int fence = text.IndexOf("```", StringComparison.Ordinal);
            if (fence < 0)
            {
                return text;
            }

            int lineEnd = text.IndexOf('\n', fence);
            if (lineEnd < 0)
            {
                return text;
            }

            int close = text.LastIndexOf("```", StringComparison.Ordinal);
            if (close <= lineEnd)
            {
                return text.Substring(lineEnd + 1);
            }

            return text.Substring(lineEnd + 1, close - lineEnd - 1);
        }

        private static string Shorten(string text, int length) =>
            text.Length <= length ? text : text.Substring(0, length) + "…";

        private static string Dominant(IEnumerable<string> values) =>
            values
                .Select(value => (value ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .GroupBy(value => value, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key)
                .FirstOrDefault() ?? string.Empty;

        private static string FolderName(string path)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                return folder is null ? string.Empty : Path.GetFileName(folder);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>How this library already spells an artist whose name starts like this one.</summary>
        private static List<string> RelatedArtistNames(string artist, IReadOnlyList<LibraryTrack> library)
        {
            string normalized = TagAssistant.Normalize(artist);
            if (normalized.Length < 4)
            {
                return new List<string>();
            }

            string head = normalized.Substring(0, Math.Min(8, normalized.Length));

            return library
                .Select(track => (track.AlbumArtist ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Where(value => TagAssistant.Normalize(value).StartsWith(head, StringComparison.Ordinal))
                .GroupBy(value => value, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .Select(group => group.Key)
                .Take(6)
                .ToList();
        }
    }
}
