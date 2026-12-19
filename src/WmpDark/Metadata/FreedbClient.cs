using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// GNUDB's freedb-compatible service. freedb itself shut down in 2020; GNUDB runs the
    /// same CDDB protocol on the same disc IDs. It is a *disc* database, not a text search:
    /// you need the disc's freedb ID, which is why the Rip panel asks for it when a CD is
    /// not readable through this app.
    /// </summary>
    internal static class FreedbClient
    {
        private const string Endpoint = "https://gnudb.gnudb.org/~cddb/cddb.cgi";

        public static async Task<FreedbDisc?> LookupAsync(
            string discId,
            string category,
            int trackCount,
            CancellationToken token)
        {
            if (!MetadataMode.AllowsLookup)
            {
                return new FreedbDisc
                {
                    Error = "Metadata mode is off: the disc lookup was not sent."
                };
            }

            discId = discId.Trim().ToLowerInvariant();
            if (discId.Length != 8 || discId.Any(c => !Uri.IsHexDigit(c)))
            {
                return new FreedbDisc { Error = "A freedb disc ID is exactly 8 hexadecimal characters." };
            }

            // CDDB read needs a category. Try the supplied one first, then the common ones:
            // the ID is unique, only its category bucket is unknown to us.
            var categories = new List<string>();
            if (!string.IsNullOrWhiteSpace(category))
            {
                categories.Add(category.Trim().ToLowerInvariant());
            }

            foreach (string fallback in new[] { "rock", "pop", "misc", "soundtrack", "classical", "jazz", "folk", "blues", "country", "newage", "reggae", "gospel", "world" })
            {
                if (!categories.Contains(fallback))
                {
                    categories.Add(fallback);
                }
            }

            foreach (string candidate in categories)
            {
                string url = Endpoint + "?cmd=cddb+read+" + Uri.EscapeDataString(candidate) + "+" +
                             Uri.EscapeDataString(discId) + "&hello=wmpdark+localhost+wmpdark+2.0&proto=6";

                string? body = await GetAsync(url, token);
                if (body is null || !body.StartsWith("210", StringComparison.Ordinal))
                {
                    continue;
                }

                FreedbDisc? disc = Parse(body);
                if (disc is not null)
                {
                    disc.Category = candidate;
                    disc.DiscId = discId;
                    disc.TrackCount = disc.Tracks.Count > 0 ? disc.Tracks.Count : trackCount;
                    return disc;
                }
            }

            return new FreedbDisc
            {
                DiscId = discId,
                Error = "GNUDB has no entry for that disc ID (or the service is unreachable)."
            };
        }

        private static async Task<string?> GetAsync(string url, CancellationToken token)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", "WmpDark/2.0 (freedb lookup)");
                using HttpResponseMessage response = await MetadataHttp.Client.SendAsync(request, token);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                return await response.Content.ReadAsStringAsync(token);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static FreedbDisc? Parse(string body)
        {
            // 210 <category> <discid>
            // DTITLE=Artist / Album
            // TTITLE0=First track
            // ...
            // EXTD=year
            var disc = new FreedbDisc();
            string key = string.Empty;

            foreach (string rawLine in body.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.TrimEnd();
                if (line.Length == 0 || line[0] == '.')
                {
                    continue;
                }

                if (line.StartsWith("DTITLE=", StringComparison.Ordinal))
                {
                    string value = line.Substring(7);
                    int slash = value.IndexOf(" / ", StringComparison.Ordinal);
                    if (slash > 0)
                    {
                        disc.Artist = value.Substring(0, slash).Trim();
                        disc.Album = value.Substring(slash + 3).Trim();
                    }
                    else
                    {
                        disc.Artist = value.Trim();
                    }

                    continue;
                }

                if (line.StartsWith("DYEAR=", StringComparison.Ordinal))
                {
                    disc.Year = line.Substring(6).Trim();
                    continue;
                }

                if (line.StartsWith("DGENRE=", StringComparison.Ordinal))
                {
                    disc.Genre = line.Substring(7).Trim();
                    continue;
                }

                if (line.StartsWith("EXTD=", StringComparison.Ordinal))
                {
                    if (disc.Year.Length == 0)
                    {
                        Match year = Regex.Match(line.Substring(5), @"\b(19|20)\d{2}\b");
                        if (year.Success)
                        {
                            disc.Year = year.Value;
                        }
                    }

                    continue;
                }

                Match track = Regex.Match(line, @"^TTITLE(\d+)=(.*)$");
                if (track.Success)
                {
                    int index = int.Parse(track.Groups[1].Value, CultureInfo.InvariantCulture);
                    while (disc.Tracks.Count <= index)
                    {
                        disc.Tracks.Add(string.Empty);
                    }

                    disc.Tracks[index] += track.Groups[2].Value;
                }
            }

            return string.IsNullOrWhiteSpace(disc.Artist) && disc.Tracks.Count == 0 ? null : disc;
        }
    }

    public sealed class FreedbDisc
    {
        public string DiscId { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public string Year { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
        public int TrackCount { get; set; }
        public List<string> Tracks { get; } = new List<string>();
        public string Error { get; set; } = string.Empty;

        public string Summary =>
            Error.Length > 0
                ? Error
                : Artist + " — " + Album + (Year.Length > 0 ? " (" + Year + ")" : "") +
                  "  ·  " + Tracks.Count + " tracks in " + Category;
    }
}
