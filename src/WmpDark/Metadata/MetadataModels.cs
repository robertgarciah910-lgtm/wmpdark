using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Net;
using System.Net.Http;

namespace WmpDark.Metadata
{
    /// <summary>One tag set offered by a metadata source.</summary>
    public sealed class TagCandidate
    {
        public string Provider { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string AlbumArtist { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        public string Genre { get; set; } = string.Empty;

        public string Year { get; set; } = string.Empty;

        public string Track { get; set; } = string.Empty;

        public string Disc { get; set; } = string.Empty;

        public double Duration { get; set; }

        public string CoverUrl { get; set; } = string.Empty;

        public string ReleaseId { get; set; } = string.Empty;

        /// <summary>Editor label reported by the source, when it publishes one.</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>Carrier of the release (CD, Cassette, Vinyl), when the source names one.</summary>
        public string Format { get; set; } = string.Empty;

        /// <summary>Collection facet decided from <see cref="Label"/> by the fixed table.</summary>
        public string Facet { get; set; } = string.Empty;

        /// <summary>Source page for this candidate, used for human confirmation.</summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>Titles the source publishes for this release, in order.</summary>
        public List<string> Tracklist { get; set; } = new List<string>();

        /// <summary>The proposed track appears in <see cref="Tracklist"/>.</summary>
        public bool TrackConfirmed { get; set; }

        public string FacetLine => Facet.Length == 0
            ? string.Empty
            : (Label.Length == 0 ? Facet : Label + "  ·  " + Facet);

        /// <summary>0..1 confidence, as reported or computed by the provider.</summary>
        public double Score { get; set; }

        public string Detail { get; set; } = string.Empty;

        public string Display =>
            (string.IsNullOrWhiteSpace(Title) ? "Untitled" : Title) +
            (string.IsNullOrWhiteSpace(Artist) ? "" : "  —  " + Artist) +
            (string.IsNullOrWhiteSpace(Album) ? "" : "  ·  " + Album) +
            (string.IsNullOrWhiteSpace(Year) ? "" : "  ·  " + Year);

        public string ScoreText => (int)Math.Round(Score * 100) + "%";
    }

    public sealed class MetadataQuery
    {
        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string Album { get; set; } = string.Empty;

        /// <summary>
        /// The album's own key when the caller has it, so a mark on "local / not catalogable"
        /// can be honoured before anything is requested.
        /// </summary>
        public string AlbumKey { get; set; } = string.Empty;

        public string Path { get; set; } = string.Empty;

        public double Duration { get; set; }

        /// <summary>Explicit query text for providers that search free text; empty uses the fields.</summary>
        public string FreeText { get; set; } = string.Empty;

        public string SearchText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(FreeText))
                {
                    return FreeText.Trim();
                }

                string text = (Artist + " " + Title).Trim();
                if (text.Length == 0)
                {
                    text = Album;
                }

                return text;
            }
        }
    }

    public interface IMetadataProvider
    {
        string Name { get; }

        Task<List<TagCandidate>> SearchAsync(MetadataQuery query, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Test-only transport cassette. With <c>WMPDARK_CASSETTE_DIR</c> set, every metadata
    /// request is answered from disk and no packet leaves the machine; a request that was not
    /// recorded is a 503 and a recorded failure. With <c>WMPDARK_CASSETTE_RECORD=1</c> the
    /// real answer is stored first (URL, status, reason, body and body hash) and then used.
    /// Only the diagnostics read these variables; a normal run has neither and stays live.
    /// </summary>
    internal static class ProviderCassette
    {
        private const string DirVariable = "WMPDARK_CASSETTE_DIR";

        private const string RecordVariable = "WMPDARK_CASSETTE_RECORD";

        private static readonly object Gate = new object();

        private static bool _loaded;

        private static string _dir = string.Empty;

        private static bool _record;

        private static int _hits;

        private static int _misses;

        private static int _recorded;

        private static int _corrupt;

        public static string Dir
        {
            get { Load(); return _dir; }
        }

        public static bool Active
        {
            get { Load(); return _dir.Length > 0; }
        }

        public static bool Recording
        {
            get { Load(); return _record; }
        }

        public static int Hits => Volatile.Read(ref _hits);

        public static int Misses => Volatile.Read(ref _misses);

        public static int Recorded => Volatile.Read(ref _recorded);

        public static int Corrupt => Volatile.Read(ref _corrupt);

        public static int Requests => Hits + Misses + Recorded;

        public static void ResetProbe()
        {
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
            Interlocked.Exchange(ref _recorded, 0);
            Interlocked.Exchange(ref _corrupt, 0);
        }

        private static void Load()
        {
            lock (Gate)
            {
                if (_loaded)
                {
                    return;
                }

                _loaded = true;
                string dir = (Environment.GetEnvironmentVariable(DirVariable) ?? string.Empty).Trim();
                if (dir.Length == 0)
                {
                    return;
                }

                _dir = Path.GetFullPath(dir);
                _record = string.Equals(
                    Environment.GetEnvironmentVariable(RecordVariable), "1", StringComparison.Ordinal);

                try
                {
                    Directory.CreateDirectory(_dir);
                }
                catch
                {
                    // A directory that cannot be created is reported by the first miss.
                }
            }
        }

        private static string Key(string url)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
        }

        /// <summary>Serves one request from the cassette, or a 503 when it is not there.</summary>
        internal static HttpResponseMessage Replay(HttpRequestMessage request)
        {
            string? url = request.RequestUri?.AbsoluteUri;
            if (url is null)
            {
                Interlocked.Increment(ref _misses);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            }

            string dir = Dir;
            string key = Key(url);
            string metaPath = Path.Combine(dir, key + ".meta.json");
            string bodyPath = Path.Combine(dir, key + ".body");

            if (!File.Exists(metaPath) || !File.Exists(bodyPath))
            {
                Interlocked.Increment(ref _misses);
                MetadataHttp.NoteFailure(url + ": not in the cassette (strict replay, no network used)");
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            }

            try
            {
                byte[] body = File.ReadAllBytes(bodyPath);
                using JsonDocument meta = JsonDocument.Parse(File.ReadAllText(metaPath));

                string expected = MetadataHttp.Str(meta.RootElement, "sha256");
                string actual = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
                int status = (int)MetadataHttp.Num(meta.RootElement, "status");
                string reason = MetadataHttp.Str(meta.RootElement, "reason");

                if (expected.Length == 0 || !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _corrupt);
                    MetadataHttp.NoteFailure(url + ": cassette body hash mismatch (refused)");
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
                }

                Interlocked.Increment(ref _hits);

                var response = new HttpResponseMessage((HttpStatusCode)status)
                {
                    RequestMessage = request,
                    Content = new StringContent(Encoding.UTF8.GetString(body), Encoding.UTF8, "application/json")
                };

                if (reason.Length > 0)
                {
                    response.ReasonPhrase = reason;
                }

                if (status < 200 || status > 299)
                {
                    string host = request.RequestUri?.Host ?? string.Empty;
                    MetadataHttp.NoteFailure(host + ": HTTP " + status
                        + (reason.Length > 0 ? " " + reason : string.Empty));
                }

                return response;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _corrupt);
                MetadataHttp.NoteFailure(url + ": cassette unreadable (" + ex.GetType().Name + ": " + ex.Message + ")");
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            }
        }

        /// <summary>Stores the real answer and hands the same body back to the caller.</summary>
        internal static async Task<HttpResponseMessage> CaptureAsync(
            HttpRequestMessage request,
            HttpResponseMessage response,
            CancellationToken token)
        {
            string? url = request.RequestUri?.AbsoluteUri;
            if (url is null)
            {
                return response;
            }

            string text;
            try
            {
                text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            }
            catch
            {
                return response;
            }

            try
            {
                string dir = Dir;
                string key = Key(url);
                byte[] body = Encoding.UTF8.GetBytes(text);

                var meta = new Dictionary<string, object>
                {
                    ["url"] = url,
                    ["status"] = (int)response.StatusCode,
                    ["reason"] = response.ReasonPhrase ?? string.Empty,
                    ["bytes"] = body.Length,
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant(),
                    ["stamp"] = DateTime.UtcNow.ToString("s")
                };

                File.WriteAllBytes(Path.Combine(dir, key + ".body"), body);
                File.WriteAllText(
                    Path.Combine(dir, key + ".meta.json"),
                    JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
                Interlocked.Increment(ref _recorded);

                response.Dispose();
                return new HttpResponseMessage(response.StatusCode)
                {
                    RequestMessage = request,
                    ReasonPhrase = response.ReasonPhrase,
                    Content = new StringContent(text, Encoding.UTF8, "application/json")
                };
            }
            catch (Exception ex)
            {
                MetadataHttp.NoteFailure(url + ": cassette write failed (" + ex.GetType().Name + ": " + ex.Message + ")");
                return response;
            }
        }
    }

    internal static class MetadataHttp
    {
        private static readonly CountingHandler Counter = new CountingHandler();

        public static readonly HttpClient Client = Create();

        private static int _attempts;

        private static int _sent;

        private static readonly List<string> _hosts = new List<string>();

        /// <summary>Requests that reached the transport, including ones the mode gate refused.</summary>
        public static int Attempts => Volatile.Read(ref _attempts);

        /// <summary>Requests actually handed to the network stack.</summary>
        public static int Sent => Volatile.Read(ref _sent);

        /// <summary>Hosts named by the requests seen since <see cref="ResetProbe"/>.</summary>
        public static string[] Hosts
        {
            get
            {
                lock (_hosts)
                {
                    return _hosts.ToArray();
                }
            }
        }

        /// <summary>
        /// Diagnostics only: the transport answers 503 locally, so a check can exercise the
        /// paths that would request something without any packet leaving the machine.
        /// </summary>
        public static bool BlockTransport { get; set; }

        /// <summary>
        /// Diagnostics only: requests to this host answer 503 locally, so a check can prove a
        /// dead source is noted and survived without waiting for the real outage.
        /// </summary>
        public static string? FailHost { get; set; }

        /// <summary>
        /// Diagnostics only: every request is rewritten to this host (with its optional port),
        /// so a check can point the resolver at a dead host and watch the run fail honestly.
        /// </summary>
        public static string? HostOverride { get; set; }

        private static readonly List<string> _failures = new List<string>();

        /// <summary>Source failures seen since <see cref="ResetFailures"/>, for the resolver notes.</summary>
        public static string[] Failures
        {
            get
            {
                lock (_failures)
                {
                    return _failures.ToArray();
                }
            }
        }

        public static void ResetFailures()
        {
            lock (_failures)
            {
                _failures.Clear();
            }
        }

        /// <summary>Records a source failure from the cassette, so its notes mean the same.</summary>
        internal static void NoteFailure(string line)
        {
            RecordFailure(line);
        }

        private static void RecordFailure(string line)
        {
            lock (_failures)
            {
                if (!_failures.Contains(line))
                {
                    _failures.Add(line);
                }
            }
        }

        public static void ResetProbe()
        {
            Interlocked.Exchange(ref _attempts, 0);
            Interlocked.Exchange(ref _sent, 0);
            lock (_hosts)
            {
                _hosts.Clear();
            }
        }

        private static HttpClient Create()
        {
            var client = new HttpClient(Counter, false) { Timeout = TimeSpan.FromSeconds(18) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WmpDark/2.0 (personal media player; metadata lookup)");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return client;
        }

        /// <summary>
        /// The single point every metadata request passes through. In off mode nothing is
        /// sent, even by a caller that forgot to ask, and every other mode still obeys the
        /// transport flag the diagnostics use.
        /// </summary>
        private sealed class CountingHandler : DelegatingHandler
        {
            public CountingHandler()
                : base(new HttpClientHandler())
            {
            }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _attempts);

                Rewrite(request);

                string host = request.RequestUri?.Host ?? string.Empty;
                if (host.Length > 0)
                {
                    lock (_hosts)
                    {
                        if (!_hosts.Contains(host))
                        {
                            _hosts.Add(host);
                        }
                    }
                }

                bool forced = FailHost is { Length: > 0 } dead
                              && host.Contains(dead, StringComparison.OrdinalIgnoreCase);

                if (!MetadataMode.AllowsLookup || BlockTransport || forced)
                {
                    // A refused request in off mode is a gate, not a source failure: only the
                    // forced 503 is recorded, so the resolver's notes mean "the source failed".
                    if (forced)
                    {
                        RecordFailure(host + ": HTTP 503 (forced for the check)");
                    }

                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    {
                        RequestMessage = request
                    };
                }

                // Strict replay: a recorded answer is served from disk and the network is
                // never asked. A request that was not recorded is a 503 and a recorded
                // failure, so a gate cannot pass by quietly going live.
                if (ProviderCassette.Active && !ProviderCassette.Recording)
                {
                    return ProviderCassette.Replay(request);
                }

                Interlocked.Increment(ref _sent);
                HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

                if (ProviderCassette.Recording)
                {
                    response = await ProviderCassette.CaptureAsync(request, response, cancellationToken)
                        .ConfigureAwait(false);
                }

                if (!response.IsSuccessStatusCode)
                {
                    RecordFailure(host + ": HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase);
                }

                return response;
            }

            /// <summary>Points every request at <see cref="HostOverride"/>, path and query intact.</summary>
            private static void Rewrite(HttpRequestMessage request)
            {
                string? target = HostOverride;
                if (string.IsNullOrWhiteSpace(target) || request.RequestUri is null)
                {
                    return;
                }

                string text = target.Trim();
                int colon = text.LastIndexOf(':');
                string name = text;
                int port = -1;

                if (colon > 0 && int.TryParse(text.Substring(colon + 1), out int parsed))
                {
                    name = text.Substring(0, colon);
                    port = parsed;
                }

                var builder = new UriBuilder(request.RequestUri) { Host = name };
                if (port > 0)
                {
                    builder.Port = port;
                }

                request.RequestUri = builder.Uri;
            }
        }

        public static async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken token)
        {
            if (!MetadataMode.AllowsLookup)
            {
                return null;
            }

            try
            {
                using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                string body = await response.Content.ReadAsStringAsync(token);
                return JsonDocument.Parse(body);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string Str(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        /// <summary>String or number as text; some APIs send IDs as either.</summary>
        public static string Text(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value))
            {
                return string.Empty;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? string.Empty,
                JsonValueKind.Number => value.ToString(),
                _ => string.Empty
            };
        }

        public static double Num(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value))
            {
                return 0;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), out number))
            {
                return number;
            }

            return 0;
        }
    }

    /// <summary>Very small similarity helper used to rank results when a source sends no score.</summary>
    internal static class TextMatch
    {
        public static double Similarity(string? a, string? b)
        {
            string left = Normalize(a);
            string right = Normalize(b);

            if (left.Length == 0 || right.Length == 0)
            {
                return 0;
            }

            if (left == right)
            {
                return 1;
            }

            if (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal))
            {
                return 0.85;
            }

            int common = 0;
            var counts = new Dictionary<char, int>();
            foreach (char c in left)
            {
                counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
            }

            foreach (char c in right)
            {
                if (counts.TryGetValue(c, out int n) && n > 0)
                {
                    counts[c] = n - 1;
                    common++;
                }
            }

            return 2.0 * common / (left.Length + right.Length);
        }

        public static string Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var buffer = new System.Text.StringBuilder(value.Length);
            foreach (char c in value.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    buffer.Append(c);
                }
            }

            return buffer.ToString();
        }
    }
}
