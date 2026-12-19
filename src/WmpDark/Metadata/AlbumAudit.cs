using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    public enum AlbumAuditState
    {
        Unchecked,
        Verified,
        Probable,
        Unmatched
    }

    /// <summary>One release offered by a metadata source for an album.</summary>
    public sealed class AlbumCandidate
    {
        public string Provider { get; set; } = string.Empty;

        public string ReleaseId { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public string Year { get; set; } = string.Empty;

        public int TrackCount { get; set; }

        /// <summary>0..1 agreement with the album as tagged on this disk.</summary>
        public double Score { get; set; }

        public string Url { get; set; } = string.Empty;

        public string Display =>
            (string.IsNullOrWhiteSpace(Title) ? "Untitled" : Title) +
            (string.IsNullOrWhiteSpace(Artist) ? string.Empty : "  —  " + Artist) +
            (Year.Length == 0 ? string.Empty : "  ·  " + Year) +
            (TrackCount > 0 ? "  ·  " + TrackCount + " tracks" : string.Empty);

        public string ScoreText => (int)Math.Round(Score * 100) + "%";
    }

    /// <summary>What the audit found for one album, kept in the on-disk cache.</summary>
    public sealed class AlbumAuditEntry
    {
        public string AlbumKey { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public int TrackCount { get; set; }

        /// <summary>Changes when the album's tracks or tags change, so stale answers are re-queried.</summary>
        public string Fingerprint { get; set; } = string.Empty;

        public AlbumAuditState State { get; set; }

        public List<AlbumCandidate> Candidates { get; set; } = new List<AlbumCandidate>();

        /// <summary>Other albums that share this one's songs, i.e. deliberate versions.</summary>
        public List<string> Versions { get; set; } = new List<string>();

        public string Note { get; set; } = string.Empty;

        public long CheckedTicks { get; set; }

        /// <summary>How long the last lookup took, shown by <c>--albumaudit</c>.</summary>
        public long LookupMs { get; set; }

        public string StatusText => State switch
        {
            AlbumAuditState.Verified => "Verified",
            AlbumAuditState.Probable => "Needs review",
            AlbumAuditState.Unmatched => "Not found",
            _ => "Not checked"
        };

        public AlbumCandidate? Best => Candidates.Count > 0 ? Candidates[0] : null;

        public string Detail =>
            (string.IsNullOrWhiteSpace(Artist) ? "Unknown artist" : Artist) +
            "  ·  " + TrackCount + " track" + (TrackCount == 1 ? string.Empty : "s") +
            "  ·  " + StatusText +
            (Best is null ? string.Empty : "  ·  " + Best.Provider + " " + Best.ScoreText);

        public string CandidateText => Best is null ? Note : Best.Display;

        public string VersionsText => Versions.Count == 0
            ? string.Empty
            : "Shares songs with: " + string.Join(" · ", Versions);
    }

    public sealed class AlbumAuditCache
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; }

        public List<AlbumAuditEntry> Albums { get; set; } = new List<AlbumAuditEntry>();
    }

    /// <summary>One album as it exists in the library, reduced to what the audit needs.</summary>
    public sealed class AlbumSnapshot
    {
        public string Key { get; set; } = string.Empty;

        public string Title { get; set; } = string.Empty;

        public string Artist { get; set; } = string.Empty;

        public List<LibraryTrack> Tracks { get; set; } = new List<LibraryTrack>();

        /// <summary>Normalised title+artist of every track, used to spot shared songs.</summary>
        public HashSet<string> Songs { get; set; } = new HashSet<string>(StringComparer.Ordinal);

        public string Fingerprint { get; set; } = string.Empty;

        public int TrackCount => Tracks.Count;
    }

    /// <summary>
    /// Album-level "auto-tag" in the spirit of MediaMonkey Gold: after a scan every album is
    /// checked against free sources that need no account or API key (MusicBrainz and the
    /// iTunes Search API), and albums that turn out to be versions of each other are linked.
    ///
    /// Nothing is written here. The result is a review list; tags change only when the user
    /// presses Apply in Tools → Album check.
    /// </summary>
    public static class AlbumAudit
    {
        /// <summary>How long an answer stays good before the album is queried again.</summary>
        public const int FreshDays = 30;

        /// <summary>Two albums count as versions when they share this share of the smaller one.</summary>
        public const double VersionOverlap = 0.5;

        public const int MinimumSharedSongs = 4;

        public static List<AlbumSnapshot> Snapshot(IEnumerable<LibraryTrack> tracks)
        {
            var albums = new List<AlbumSnapshot>();

            foreach (IGrouping<string, LibraryTrack> group in tracks.GroupBy(t => t.AlbumKey))
            {
                List<LibraryTrack> list = group.ToList();
                var album = new AlbumSnapshot
                {
                    Key = group.Key,
                    Title = AlbumGrouping.AlbumTitle(list),
                    Artist = AlbumGrouping.DisplayArtist(list),
                    Tracks = list.OrderBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ToList()
                };

                foreach (LibraryTrack track in list)
                {
                    string song = TextMatch.Normalize(track.Title);
                    if (song.Length > 0)
                    {
                        album.Songs.Add(song);
                    }
                }

                album.Fingerprint = Fingerprint(album);
                albums.Add(album);
            }

            return albums.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static string Fingerprint(AlbumSnapshot album)
        {
            var text = new StringBuilder();
            text.Append(AlbumGrouping.Fold(album.Title)).Append('|')
                .Append(AlbumGrouping.Fold(album.Artist)).Append('|')
                .Append(album.TrackCount).Append('|');

            foreach (string song in album.Songs.OrderBy(s => s, StringComparer.Ordinal))
            {
                text.Append(song).Append(',');
            }

            return Hash(text.ToString());
        }

        /// <summary>
        /// Maps every album key to the titles of the albums it is a version of. Two albums
        /// are versions when they share most of their songs, which is how a reissue, a live
        /// recording, a "pistas originales" set or an alternate-country edition shows up.
        /// </summary>
        public static Dictionary<string, List<string>> FindVersions(IReadOnlyList<AlbumSnapshot> albums)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            for (int i = 0; i < albums.Count; i++)
            {
                for (int j = i + 1; j < albums.Count; j++)
                {
                    AlbumSnapshot a = albums[i];
                    AlbumSnapshot b = albums[j];

                    if (!SameArtist(a.Artist, b.Artist))
                    {
                        continue;
                    }

                    int smaller = Math.Min(a.Songs.Count, b.Songs.Count);
                    if (smaller < MinimumSharedSongs)
                    {
                        continue;
                    }

                    int shared = a.Songs.Count(b.Songs.Contains);
                    if (shared < MinimumSharedSongs || (double)shared / smaller < VersionOverlap)
                    {
                        continue;
                    }

                    Link(map, a.Key, b.Title);
                    Link(map, b.Key, a.Title);
                }
            }

            foreach (List<string> titles in map.Values)
            {
                titles.Sort(StringComparer.CurrentCultureIgnoreCase);
            }

            return map;
        }

        private static void Link(Dictionary<string, List<string>> map, string key, string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return;
            }

            if (!map.TryGetValue(key, out List<string>? titles))
            {
                map[key] = titles = new List<string>();
            }

            if (titles.Count < 6 && !titles.Contains(title, StringComparer.CurrentCultureIgnoreCase))
            {
                titles.Add(title);
            }
        }

        private static bool SameArtist(string left, string right)
        {
            string a = TextMatch.Normalize(left);
            string b = TextMatch.Normalize(right);

            if (a.Length == 0 || b.Length == 0 || a == "unknownartist" || b == "unknownartist")
            {
                return false;
            }

            return a == b || TextMatch.Similarity(left, right) >= 0.8;
        }

        public static bool IsFresh(AlbumAuditEntry entry, string fingerprint, DateTime now)
        {
            return entry.Fingerprint == fingerprint
                   && entry.CheckedTicks > 0
                   && now - new DateTime(entry.CheckedTicks, DateTimeKind.Utc) < TimeSpan.FromDays(FreshDays);
        }

        public static AlbumAuditState Classify(double score) =>
            score >= 0.85 ? AlbumAuditState.Verified
            : score >= 0.62 ? AlbumAuditState.Probable
            : AlbumAuditState.Unmatched;

        /// <summary>
        /// Checks every album that is new, changed or older than <see cref="FreshDays"/> and
        /// updates the cache in place. Returns how many albums were actually queried.
        /// </summary>
        public static async Task<int> RefreshAsync(
            IReadOnlyList<AlbumSnapshot> albums,
            AlbumAuditCache cache,
            IProgress<string>? progress,
            CancellationToken token,
            bool prune = true)
        {
            var byKey = cache.Albums
                .GroupBy(entry => entry.AlbumKey, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            Dictionary<string, List<string>> versions = FindVersions(albums);
            DateTime now = DateTime.UtcNow;
            int queried = 0;
            int done = 0;

            foreach (AlbumSnapshot album in albums)
            {
                token.ThrowIfCancellationRequested();
                done++;

                if (!byKey.TryGetValue(album.Key, out AlbumAuditEntry? entry))
                {
                    entry = new AlbumAuditEntry { AlbumKey = album.Key };
                    byKey[album.Key] = entry;
                }

                entry.Title = album.Title;
                entry.Artist = album.Artist;
                entry.TrackCount = album.TrackCount;
                entry.Versions = versions.TryGetValue(album.Key, out List<string>? related)
                    ? related
                    : new List<string>();

                if (IsFresh(entry, album.Fingerprint, now))
                {
                    continue;
                }

                progress?.Report("Checking album " + done + " of " + albums.Count + ": " + album.Title);

                List<AlbumCandidate> candidates;
                var watch = Stopwatch.StartNew();
                try
                {
                    candidates = await LookupAsync(album, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    candidates = new List<AlbumCandidate>();
                    entry.Note = ex.Message;
                }

                watch.Stop();
                entry.LookupMs = watch.ElapsedMilliseconds;
                entry.Fingerprint = album.Fingerprint;
                entry.Candidates = candidates;
                entry.CheckedTicks = now.Ticks;
                entry.State = candidates.Count == 0 ? AlbumAuditState.Unmatched : Classify(candidates[0].Score);
                entry.Note = candidates.Count == 0
                    ? (entry.Note.Length > 0 ? entry.Note : "No free source returned a release for this album.")
                    : string.Empty;

                queried++;

                if (queried % 10 == 0)
                {
                    cache.Albums = byKey.Values.ToList();
                    AlbumAuditStore.Save(cache);
                }
            }

            if (prune)
            {
                cache.Albums = byKey.Values
                    .Where(entry => albums.Any(album => album.Key == entry.AlbumKey))
                    .ToList();
            }
            else
            {
                cache.Albums = byKey.Values.ToList();
            }

            AlbumAuditStore.Save(cache);
            progress?.Report("Album check finished: " + queried + " album(s) queried, " +
                             albums.Count + " in the library.");
            return queried;
        }

        /// <summary>Best few releases from the keyless sources, best first.</summary>
        public static async Task<List<AlbumCandidate>> LookupAsync(AlbumSnapshot album, CancellationToken token)
        {
            var candidates = new List<AlbumCandidate>();

            if (string.IsNullOrWhiteSpace(album.Title))
            {
                return candidates;
            }

            candidates.AddRange(await SearchMusicBrainzAsync(album, token));

            if (candidates.Count == 0 || candidates.Max(c => c.Score) < 0.8)
            {
                candidates.AddRange(await SearchItunesAsync(album, token));
            }

            return candidates
                .Where(candidate => candidate.Score >= 0.35)
                .GroupBy(candidate => TextMatch.Normalize(candidate.Title) + "|" + TextMatch.Normalize(candidate.Artist))
                .Select(group => group.OrderByDescending(candidate => candidate.Score).First())
                .OrderByDescending(candidate => candidate.Score)
                .Take(5)
                .ToList();
        }

        /// <summary>MusicBrainz release search. Works without an account or key.</summary>
        private static async Task<List<AlbumCandidate>> SearchMusicBrainzAsync(
            AlbumSnapshot album, CancellationToken token)
        {
            var results = new List<AlbumCandidate>();

            string terms = "release:\"" + album.Title.Replace("\"", string.Empty) + "\"";
            if (!string.IsNullOrWhiteSpace(album.Artist))
            {
                terms += " AND artist:\"" + album.Artist.Replace("\"", string.Empty) + "\"";
            }

            await RequestSpacing.WaitAsync("musicbrainz", TimeSpan.FromMilliseconds(1100), token);

            string url = "https://musicbrainz.org/ws/2/release?query=" +
                         Uri.EscapeDataString(terms) + "&fmt=json&limit=8";

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, token);
            if (document is null
                || document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("releases", out JsonElement releases)
                || releases.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (JsonElement release in releases.EnumerateArray())
            {
                string title = MetadataHttp.Str(release, "title");
                string artist = JoinArtists(release);
                int tracks = (int)MetadataHttp.Num(release, "track-count");

                var candidate = new AlbumCandidate
                {
                    Provider = "MusicBrainz",
                    ReleaseId = MetadataHttp.Str(release, "id"),
                    Title = title,
                    Artist = artist,
                    Year = Year(MetadataHttp.Str(release, "date")),
                    TrackCount = tracks,
                    Score = Score(album, title, artist,
                        MetadataHttp.Num(release, "score") / 100.0, tracks)
                };

                if (candidate.ReleaseId.Length > 0)
                {
                    candidate.Url = "https://musicbrainz.org/release/" + candidate.ReleaseId;
                }

                if (candidate.Title.Length > 0)
                {
                    results.Add(candidate);
                }
            }

            return results;
        }

        /// <summary>iTunes Search API: no key, but a stricter rate limit, so it is the fallback.</summary>
        private static async Task<List<AlbumCandidate>> SearchItunesAsync(
            AlbumSnapshot album, CancellationToken token)
        {
            var results = new List<AlbumCandidate>();

            await RequestSpacing.WaitAsync("itunes", TimeSpan.FromMilliseconds(3100), token);

            string term = (album.Artist + " " + album.Title).Trim();
            string url = "https://itunes.apple.com/search?term=" + Uri.EscapeDataString(term) +
                         "&entity=album&limit=6";

            using JsonDocument? document = await MetadataHttp.GetJsonAsync(url, token);
            if (document is null
                || !document.RootElement.TryGetProperty("results", out JsonElement albums)
                || albums.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (JsonElement item in albums.EnumerateArray())
            {
                var candidate = new AlbumCandidate
                {
                    Provider = "iTunes",
                    ReleaseId = MetadataHttp.Text(item, "collectionId"),
                    Title = MetadataHttp.Str(item, "collectionName"),
                    Artist = MetadataHttp.Str(item, "artistName"),
                    Year = Year(MetadataHttp.Str(item, "releaseDate")),
                    TrackCount = (int)MetadataHttp.Num(item, "trackCount"),
                    Url = MetadataHttp.Str(item, "collectionViewUrl")
                };

                candidate.Score = Score(album, candidate.Title, candidate.Artist, 0, candidate.TrackCount);

                if (candidate.Title.Length > 0)
                {
                    results.Add(candidate);
                }
            }

            return results;
        }

        /// <summary>
        /// Blends the source's own confidence with how well the title, artist and track count
        /// agree with the album on disk. A release with the wrong number of tracks is still a
        /// possible edition, so it is only slightly demoted.
        /// </summary>
        private static double Score(
            AlbumSnapshot album, string title, string artist, double sourceScore, int trackCount)
        {
            double titleAgreement = TextMatch.Similarity(album.Title, title);
            double artistAgreement = string.IsNullOrWhiteSpace(album.Artist)
                ? 0.7
                : TextMatch.Similarity(album.Artist, artist);

            double countAgreement = trackCount <= 0 || album.TrackCount <= 0
                ? 0.7
                : Math.Abs(trackCount - album.TrackCount) <= 1 ? 1.0 : 0.55;

            double score = 0.45 * titleAgreement + 0.25 * artistAgreement + 0.15 * countAgreement
                           + 0.15 * Math.Clamp(sourceScore > 0 ? sourceScore : 0.5, 0, 1);

            return Math.Round(Math.Clamp(score, 0, 1), 3);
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

        private static string Year(string date) => date.Length >= 4 ? date.Substring(0, 4) : string.Empty;

        private static string Hash(string text)
        {
            ulong hash = 14695981039346656037;

            foreach (char c in text)
            {
                hash ^= c;
                hash *= 1099511628211;
            }

            return hash.ToString("x16");
        }
    }

    internal static class AlbumAuditStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        public static string CacheFile
        {
            get { return ProfilePaths.File("albumaudit.json"); }
        }

        public static AlbumAuditCache Load()
        {
            try
            {
                if (!File.Exists(CacheFile))
                {
                    return new AlbumAuditCache { Version = AlbumAuditCache.CurrentVersion };
                }

                AlbumAuditCache? cache =
                    JsonSerializer.Deserialize<AlbumAuditCache>(File.ReadAllText(CacheFile), Options);

                if (cache is null || cache.Version != AlbumAuditCache.CurrentVersion)
                {
                    return new AlbumAuditCache { Version = AlbumAuditCache.CurrentVersion };
                }

                return cache;
            }
            catch (Exception)
            {
                return new AlbumAuditCache { Version = AlbumAuditCache.CurrentVersion };
            }
        }

        public static void Save(AlbumAuditCache cache)
        {
            // A diagnostic run reads the owner's profile; it never writes the audit cache.
            if (ProfileWrites.Refuse())
            {
                return;
            }

            try
            {
                cache.Version = AlbumAuditCache.CurrentVersion;

                string? dir = Path.GetDirectoryName(CacheFile);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(CacheFile, JsonSerializer.Serialize(cache, Options));
            }
            catch (Exception)
            {
                // The cache only saves lookups; losing it must not break a scan.
            }
        }
    }

    /// <summary>
    /// One request at a time per host, with a minimum spacing. MusicBrainz asks for one
    /// request per second and the iTunes Search API is happier below about twenty a minute,
    /// so both the per-track searches and the album audit go through this.
    /// </summary>
    internal static class RequestSpacing
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly Dictionary<string, DateTime> LastRequest =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public static async Task WaitAsync(string host, TimeSpan spacing, CancellationToken token)
        {
            await Gate.WaitAsync(token);

            try
            {
                if (LastRequest.TryGetValue(host, out DateTime last))
                {
                    TimeSpan wait = spacing - (DateTime.UtcNow - last);
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, token);
                    }
                }

                LastRequest[host] = DateTime.UtcNow;
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}
