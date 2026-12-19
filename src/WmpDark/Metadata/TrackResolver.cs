using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>One external candidate, with the evidence that makes it useful or not.</summary>
    public sealed class ResolvedCandidate
    {
        public TagCandidate Candidate { get; set; } = new TagCandidate();

        /// <summary>How much of the proposed album name the candidate covers (0..2).</summary>
        public double AlbumMatch { get; set; }

        public bool TrackConfirmed { get; set; }

        public double Rank { get; set; }

        /// <summary>
        /// The album the owner typed is the one the candidate names. It is not an edition:
        /// that would need the release and its tracklist, which this window does not fetch.
        /// </summary>
        public bool AlbumMatchesProposal => AlbumMatch >= TrackResolver.ProposalMatch;

        public string Display
        {
            get
            {
                string album = Candidate.Album.Length > 0 ? Candidate.Album : Candidate.Title;
                return Candidate.Artist.Length > 0 ? Candidate.Artist + "  —  " + album : album;
            }
        }

        public string Summary
        {
            get
            {
                string label = Candidate.Label.Length > 0 ? Candidate.Label : "no label";
                string facet = Candidate.Facet.Length > 0 ? Candidate.Facet : FacetRules.Undetermined;
                return Candidate.Provider + "  ·  " + label + "  ·  " + facet
                       + "  ·  " + (TrackConfirmed ? "tracklist match" : "album only")
                       + "  ·  " + Rank.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>
    /// What the resolver found. <see cref="Best"/> is the first candidate whose album
    /// matches or whose tracklist contains the track. Nothing here is written anywhere:
    /// the owner confirms in the source before tagging.
    /// </summary>
    public sealed class ResolverResult
    {
        public List<ResolvedCandidate> Candidates { get; } = new List<ResolvedCandidate>();

        public List<string> Notes { get; } = new List<string>();

        public string VerificationUrl { get; set; } = string.Empty;

        public bool RequiresConfirmation => true;

        public ResolvedCandidate? Best =>
            Candidates.FirstOrDefault(candidate => candidate.TrackConfirmed || candidate.AlbumMatch >= 0.75);

        public bool HasAlbumMatch => Best is not null && Best.AlbumMatch >= TrackResolver.ProposalMatch;

        public bool RecordingOnly => Best is not null && !HasAlbumMatch && Best.TrackConfirmed;
    }

    /// <summary>
    /// Query for a disc that is NOT in the library. It asks by album, by track and by free
    /// text, merges the answers and ranks them by album coverage plus tracklist evidence.
    /// The sources are the app's existing providers; no new service is introduced, and
    /// nothing is scraped or downloaded.
    /// </summary>
    internal static class TrackResolver
    {
        /// <summary>
        /// How much of the proposed album name a candidate must cover to count as the same
        /// album. It is a name comparison against what the owner typed, not a release match.
        /// </summary>
        public const double ProposalMatch = 0.75;

        private static readonly string[] Providers =
        {
            "MusicBrainz", "Discogs", "iTunes", "Deezer"
        };

        /// <summary>The four online sources this resolver asks. The local catalogue is not one.</summary>
        internal static IReadOnlyList<string> OnlineProviders => Providers;

        /// <summary>Diagnostics only: forget the answers so a check can replay a query.</summary>
        internal static void ClearCache()
        {
            lock (CacheGate)
            {
                Cache.Clear();
            }
        }

        private static readonly object CacheGate = new object();

        /// <summary>Diagnostics: provider rounds started, so a check can prove none ran.</summary>
        internal static int ProviderSearches;

        /// <summary>Diagnostics: any provider call throws instead of reaching out.</summary>
        internal static bool BlockNetwork;

        private static readonly Dictionary<string, List<TagCandidate>> Cache =
            new Dictionary<string, List<TagCandidate>>(StringComparer.Ordinal);

        public static async Task<ResolverResult> SearchAsync(
            string artist,
            string album,
            string title,
            AppSettings settings,
            CancellationToken token,
            string? albumKey = null)
        {
            var result = new ResolverResult();

            artist = (artist ?? string.Empty).Trim();
            album = (album ?? string.Empty).Trim();
            title = (title ?? string.Empty).Trim();

            // An album the owner marked local has no catalogue record to look for. This is
            // checked before the mode and before any provider, so a marked album makes no
            // request even when the app is allowed to search.
            if (LocalAlbums.IsLocal(albumKey, album))
            {
                result.Notes.Add("Album marked local / not catalogable: no catalogue lookup was made.");
                return result;
            }

            result.VerificationUrl = SearchUrl(artist, title, album);

            if (artist.Length == 0 && album.Length == 0 && title.Length == 0)
            {
                result.Notes.Add("Empty proposal: nothing to search.");
                return result;
            }

            var shapes = new List<MetadataQuery>
            {
                new MetadataQuery
                {
                    Artist = artist,
                    Album = album,
                    AlbumKey = albumKey ?? string.Empty,
                    Title = string.Empty,
                    FreeText = Join(artist, album)
                },
                new MetadataQuery
                {
                    Artist = artist,
                    Album = album,
                    AlbumKey = albumKey ?? string.Empty,
                    Title = title,
                    FreeText = Join(artist, title)
                },
                new MetadataQuery
                {
                    Artist = artist,
                    Album = album,
                    AlbumKey = albumKey ?? string.Empty,
                    Title = title,
                    FreeText = Join(artist, title, album)
                }
            };

            var merged = new Dictionary<string, TagCandidate>(StringComparer.Ordinal);

            foreach (MetadataQuery query in shapes)
            {
                token.ThrowIfCancellationRequested();

                if (query.FreeText.Length == 0)
                {
                    continue;
                }

                List<TagCandidate> found = await SearchShapeAsync(query, settings, token, result.Notes);

                foreach (TagCandidate candidate in found)
                {
                    // Two releases of the same album carry different labels; keeping the
                    // release id apart preserves both so the label is not lost to a merge.
                    string key = candidate.Provider + "|"
                                 + TextMatch.Normalize(candidate.Album) + "|"
                                 + TextMatch.Normalize(candidate.Artist) + "|"
                                 + candidate.ReleaseId;

                    if (!merged.TryGetValue(key, out TagCandidate? existing) || Better(candidate, existing))
                    {
                        merged[key] = candidate;
                    }
                }
            }

            foreach (TagCandidate candidate in merged.Values)
            {
                bool confirmed = candidate.TrackConfirmed
                                 || NameTokens.TrackIn(title, candidate.Tracklist);

                double albumMatch = album.Length > 0
                    ? Math.Max(
                        NameTokens.Score(album, candidate.Album),
                        NameTokens.Coverage(album, candidate.Album))
                    : 0;
                double artistMatch = artist.Length > 0 ? NameTokens.Score(artist, candidate.Artist) : 0;

                if (candidate.Facet.Length == 0)
                {
                    candidate.Facet = FacetRules.Resolve(candidate.Label);
                }

                result.Candidates.Add(new ResolvedCandidate
                {
                    Candidate = candidate,
                    AlbumMatch = Math.Round(albumMatch, 3),
                    TrackConfirmed = confirmed,
                    Rank = Math.Round((confirmed ? 2 : 0) + 1.5 * albumMatch + 0.5 * artistMatch, 3)
                });
            }

            result.Candidates.Sort((left, right) => right.Rank.CompareTo(left.Rank));

            if (result.Candidates.Count == 0)
            {
                result.Notes.Add("No candidate returned by the online sources.");
            }

            return result;
        }

        private static async Task<List<TagCandidate>> SearchShapeAsync(
            MetadataQuery query,
            AppSettings settings,
            CancellationToken token,
            List<string> notes)
        {
            string key = string.Join(",", Providers) + "||" + query.Artist + "|"
                         + query.Album + "|" + query.Title + "|" + query.FreeText;

            lock (CacheGate)
            {
                if (Cache.TryGetValue(key, out List<TagCandidate>? cached))
                {
                    return cached;
                }
            }

            if (BlockNetwork)
            {
                throw new InvalidOperationException("Network access is blocked by the running check.");
            }

            ProviderSearches++;

            var tasks = new List<Task<(string Name, List<TagCandidate> Items, string? Error)>>();
            foreach (string name in Providers)
            {
                IMetadataProvider provider = MetadataService.Create(name, settings);
                tasks.Add(RunAsync(provider, query, token));
            }

            var collected = new List<TagCandidate>();
            foreach ((string name, List<TagCandidate> items, string? error) in await Task.WhenAll(tasks))
            {
                if (error is not null)
                {
                    continue;
                }

                collected.AddRange(items);
            }

            lock (CacheGate)
            {
                Cache[key] = collected;
            }

            // A source that answers 503 or a refused socket is a note, not an abort: the
            // other three answers still count, and the report says what was missing.
            foreach (string failure in MetadataHttp.Failures)
            {
                AddNote(notes, failure);
            }

            return collected;
        }

        private static void AddNote(List<string> notes, string note)
        {
            if (!string.IsNullOrWhiteSpace(note)
                && !notes.Any(existing => string.Equals(existing, note, StringComparison.Ordinal)))
            {
                notes.Add(note);
            }
        }

        private static async Task<(string Name, List<TagCandidate> Items, string? Error)> RunAsync(
            IMetadataProvider provider,
            MetadataQuery query,
            CancellationToken token)
        {
            try
            {
                List<TagCandidate> items = await provider.SearchAsync(query, token);
                return (provider.Name, items, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (provider.Name, new List<TagCandidate>(), ex.Message);
            }
        }

        private static bool Better(TagCandidate candidate, TagCandidate existing)
        {
            if (candidate.TrackConfirmed != existing.TrackConfirmed)
            {
                return candidate.TrackConfirmed;
            }

            if (candidate.Tracklist.Count != existing.Tracklist.Count)
            {
                return candidate.Tracklist.Count > existing.Tracklist.Count;
            }

            return false;
        }

        /// <summary>Human verification surface: a YouTube search URL, never a scrape.</summary>
        public static string SearchUrl(string artist, string title, string album)
        {
            string query = Join(artist, title, album);
            return query.Length == 0
                ? string.Empty
                : "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query);
        }

        private static string Join(params string[] parts)
        {
            return string.Join(" ", parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part.Trim()));
        }
    }

    /// <summary>
    /// Word-level name comparison. Whole words decide, because two unrelated Spanish
    /// album titles share most of their alphabet; accents are folded first.
    /// </summary>
    internal static class NameTokens
    {
        public static double Score(string? query, string? candidate)
        {
            HashSet<string> left = Of(query);
            HashSet<string> right = Of(candidate);

            if (left.Count == 0 || right.Count == 0)
            {
                return 0;
            }

            int common = left.Intersect(right, StringComparer.Ordinal).Count();
            return (double)common / right.Count + 0.5 * common / left.Count;
        }

        /// <summary>
        /// How much of the proposed name the candidate contains. "Celebrad" covers
        /// "Celebrad &amp; 6 Alabanzas…", which is the edition the owner wants, while a
        /// long candidate name would otherwise dilute the score below the gate.
        /// </summary>
        public static double Coverage(string? query, string? candidate)
        {
            HashSet<string> left = Of(query);
            HashSet<string> right = Of(candidate);

            if (left.Count == 0 || right.Count == 0)
            {
                return 0;
            }

            int common = left.Intersect(right, StringComparer.Ordinal).Count();
            return (double)common / left.Count;
        }

        public static bool TrackIn(string? title, IEnumerable<string>? tracklist)
        {
            if (string.IsNullOrWhiteSpace(title) || tracklist is null)
            {
                return false;
            }

            foreach (string track in tracklist)
            {
                if (TextMatch.Similarity(title, track) >= 0.65 || Score(title, track) >= 1.2)
                {
                    return true;
                }
            }

            return false;
        }

        public static HashSet<string> Of(string? value)
        {
            var words = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(value))
            {
                return words;
            }

            string folded = value.Normalize(NormalizationForm.FormD);
            var current = new StringBuilder();

            foreach (char c in folded)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                if (char.IsLetterOrDigit(c))
                {
                    current.Append(char.ToLowerInvariant(c));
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
    }
}
