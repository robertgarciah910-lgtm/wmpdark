using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Headless proof for the online resolver (<c>--resolvertest &lt;report&gt;</c>): the same
    /// 16 fallback rows the external measurement used are replayed through
    /// <see cref="TrackResolver"/> and the counts have to come back 12/16, 4/16, 0/16 — never
    /// 16/16. It also proves the run asked the four online sources and only those, that
    /// nothing was written (no library.json, no tag, and no write even attempted), that
    /// <see cref="ResolverResult.RequiresConfirmation"/> is true and cannot be turned off,
    /// that one source answering 503 is noted and survived, that the local catalogue is
    /// measured on its own set, and — with <c>--net-host</c> — that pointing every request at
    /// a dead host makes the check that expects the network fail instead of passing quietly.
    /// </summary>
    internal static class ResolveCheck
    {
        /// <summary>SHA-256 of the 16 measured rows. Change the inputs and this fails on purpose.</summary>
        private const string FixtureSha256 = "9d8ae334903ace9e34c897d783d6ec1e14c71fd3a48b007dff182da5bb7a2151";

        /// <summary>Hosts the four online sources are reached at, in the resolver's order.</summary>
        private static readonly string[] OnlineHosts =
        {
            "musicbrainz.org", "api.discogs.com", "itunes.apple.com", "api.deezer.com"
        };

        public static async Task<int> RunAsync(
            string reportPath,
            string? fixturePath,
            int limit,
            string? netHost,
            CancellationToken token)
        {
            var checks = new List<Row>();
            var rows = new List<Dictionary<string, object>>();
            var facetRows = new List<Dictionary<string, object>>();
            var replayRows = new List<(string Id, string Artist, string Album, string Title)>();
            List<Dictionary<string, object>>? secondFacet = null;
            var localRows = new List<Dictionary<string, object>>();
            var notes = new List<string>();
            var sources = new SortedSet<string>(StringComparer.Ordinal);

            string library = LibraryStore.CacheFile;
            string settingsFile = SettingsStore.FilePath;
            string libraryBefore = Fingerprint(library);
            string settingsBefore = Fingerprint(settingsFile);
            int preventedBefore = ProfileWrites.Prevented;
            int preventedAfter = preventedBefore;
            string libraryAfter = libraryBefore;
            string settingsAfter = settingsBefore;

            ProviderCassette.ResetProbe();

            int edition = 0;
            int recordingOnly = 0;
            int nothing = 0;
            int facetWithFacet = 0;
            int expectedRows = 0;
            string fixtureHash = "absent";
            string failureNote = string.Empty;

            checks.Add(new Row(
                "diagnostic run is read-only",
                App.DiagnosticMode && ProfileWrites.Suppressed,
                App.DiagnosticMode
                    ? "profile writes refused (" + ProfileWrites.Prevented + " prevented so far)"
                    : "not started as a diagnostic"));

            // A dead host is applied before the first request, so every one of them fails and
            // the run cannot accidentally look like a measurement.
            MetadataHttp.HostOverride = string.IsNullOrWhiteSpace(netHost) ? null : netHost.Trim();
            MetadataHttp.FailHost = null;
            MetadataHttp.ResetFailures();
            MetadataHttp.ResetProbe();
            TrackResolver.ClearCache();

            if (MetadataHttp.HostOverride is not null)
            {
                failureNote = "every request was rewritten to " + MetadataHttp.HostOverride
                              + " (dead host): the network checks below are expected to fail";
                notes.Add(failureNote);
            }

            try
            {
                if (string.IsNullOrWhiteSpace(fixturePath) || !File.Exists(fixturePath))
                {
                    checks.Add(new Row("the measured fixture is present", false,
                        "fixture not found: " + (fixturePath ?? "(none)")));
                }
                else
                {
                    fixtureHash = HashOf(fixturePath);
                    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(fixturePath));

                    bool hasRows = document.RootElement.TryGetProperty("filas", out JsonElement filas)
                                   && filas.ValueKind == JsonValueKind.Array;

                    var list = hasRows ? filas.EnumerateArray().ToList() : new List<JsonElement>();
                    int ids = list.Select(row => Text(row, "id")).Distinct(StringComparer.Ordinal).Count();
                    expectedRows = list.Count;

                    checks.Add(new Row(
                        "the measured fixture is the same 16 rows",
                        hasRows
                        && fixtureHash == FixtureSha256
                        && list.Count == 16
                        && ids == 16,
                        "sha256=" + fixtureHash.Substring(0, Math.Min(16, fixtureHash.Length))
                        + " rows=" + list.Count + " ids=" + ids
                        + " (16 inputs, so the 12/16 + 4/16 stays comparable)"));

                    if (hasRows && list.Count > 0)
                    {
                        AppSettings settings = SettingsStore.Current;

                        int wanted = limit > 0 ? Math.Min(limit, list.Count) : list.Count;

                        foreach (JsonElement row in list)
                        {
                            if (rows.Count >= wanted)
                            {
                                break;
                            }

                            token.ThrowIfCancellationRequested();

                            string id = Text(row, "id");
                            string artist = Text(row, "artista_modelo");
                            string album = Text(row, "album_modelo");
                            string expectedAlbum = Text(row, "album_esperado");
                            string title = Text(row, "titulo_esperado");

                            ResolverResult result;
                            using (MetadataMode.Scope(MetadataMode.Verify))
                            {
                                result = await TrackResolver.SearchAsync(artist, album, title, settings, token);
                            }

                            foreach (string note in result.Notes)
                            {
                                if (!notes.Contains(note))
                                {
                                    notes.Add(note);
                                }
                            }

                            foreach (ResolvedCandidate candidate in result.Candidates)
                            {
                                sources.Add(candidate.Candidate.Provider);
                            }

                            ResolvedCandidate? best = result.Best;

                            // Same rule as the external measurement: the edition the owner
                            // expects is the one whose name the best candidate covers.
                            double expectedMatch = best is null || expectedAlbum.Length == 0
                                ? 0
                                : Math.Max(
                                    NameTokens.Score(expectedAlbum, best.Candidate.Album),
                                    NameTokens.Coverage(expectedAlbum, best.Candidate.Album));

                            bool albumOk = expectedAlbum.Length > 0
                                ? expectedMatch >= TrackResolver.ProposalMatch
                                : best is not null && best.AlbumMatch >= TrackResolver.ProposalMatch;
                            bool trackOk = best is not null && best.TrackConfirmed;

                            if (albumOk)
                            {
                                edition++;
                            }
                            else if (trackOk)
                            {
                                recordingOnly++;
                            }
                            else
                            {
                                nothing++;
                            }

                            facetRows.Add(FacetRecord(id, result));
                            replayRows.Add((id, artist, album, title));

                            rows.Add(new Dictionary<string, object>
                            {
                                ["id"] = id,
                                ["artist"] = artist,
                                ["album"] = album,
                                ["title"] = title,
                                ["edition_confirmed"] = albumOk,
                                ["recording_only"] = !albumOk && trackOk,
                                ["best_source"] = best?.Candidate.Provider ?? string.Empty,
                                ["best_album"] = best?.Candidate.Album ?? string.Empty,
                                ["expected_album"] = expectedAlbum,
                                ["expected_match"] = Math.Round(expectedMatch, 3),
                                ["track_confirmed"] = trackOk,
                                ["requires_confirmation"] = result.RequiresConfirmation,
                                ["result_recording_only_flag"] = result.RecordingOnly,
                                ["has_album_match"] = result.HasAlbumMatch,
                                ["candidates"] = result.Candidates.Count,
                                // Evidence only: the order the resolver produced, so a later
                                // run can be compared candidate by candidate, not by count.
                                ["candidate_order"] = result.Candidates.Select(candidate => new Dictionary<string, object>
                                {
                                    ["source"] = candidate.Candidate.Provider,
                                    ["album"] = candidate.Candidate.Album,
                                    ["label"] = candidate.Candidate.Label,
                                    ["track"] = candidate.TrackConfirmed,
                                    ["album_match"] = Math.Round(candidate.AlbumMatch, 3),
                                    ["rank"] = Math.Round(candidate.Rank, 3)
                                }).ToList(),
                                ["notes"] = result.Notes
                            });
                        }

                        // A second replay over the same cases, only on a full clean run: the
                        // facet block has to be deterministic, not correct once by luck.
                        if (rows.Count == 16 && MetadataHttp.HostOverride is null)
                        {
                            secondFacet = new List<Dictionary<string, object>>();
                            MetadataHttp.ResetFailures();
                            TrackResolver.ClearCache();

                            foreach ((string id, string artist, string album, string title) in replayRows)
                            {
                                token.ThrowIfCancellationRequested();

                                ResolverResult again;
                                using (MetadataMode.Scope(MetadataMode.Verify))
                                {
                                    again = await TrackResolver.SearchAsync(
                                        artist, album, title, settings, token);
                                }

                                secondFacet.Add(FacetRecord(id, again));
                            }

                            TrackResolver.ClearCache();
                        }
                    }
                }

                int wantedRows = limit > 0 ? Math.Min(limit, 16) : 16;

                checks.Add(new Row(
                    "the resolver replayed the requested rows",
                    rows.Count == wantedRows && wantedRows > 0,
                    rows.Count + " / " + wantedRows + " rows"));

                checks.Add(new Row(
                    "edition confirmed 12/16",
                    rows.Count == 16 && edition == 12,
                    edition + " / " + rows.Count));

                checks.Add(new Row(
                    "recording only 4/16",
                    rows.Count == 16 && recordingOnly == 4,
                    recordingOnly + " / " + rows.Count));

                checks.Add(new Row(
                    "nothing found 0/16",
                    rows.Count == 16 && nothing == 0,
                    nothing + " / " + rows.Count));

                checks.Add(new Row(
                    "never reports 16/16",
                    rows.Count > 0 && edition != rows.Count
                    && edition + recordingOnly + nothing == rows.Count,
                    edition + " / " + rows.Count + " editions ("
                    + edition + " + " + recordingOnly + " + " + nothing + " = "
                    + (edition + recordingOnly + nothing) + ")"));

                // The four online sources, and only those: the local catalogue is not in this
                // resolver's list, so its answers can never inflate the 12/16.
                string online = string.Join(", ", TrackResolver.OnlineProviders);
                bool fourProviders = TrackResolver.OnlineProviders.SequenceEqual(
                    new[] { "MusicBrainz", "Discogs", "iTunes", "Deezer" }, StringComparer.Ordinal);
                bool noLocal = !sources.Contains("Local catalog");

                checks.Add(new Row(
                    "the four online providers, and no local catalogue",
                    fourProviders && noLocal,
                    online + " | sources seen: "
                    + (sources.Count == 0 ? "(none)" : string.Join(", ", sources))));

                string[] hosts = MetadataHttp.Hosts;
                var missingHosts = OnlineHosts
                    .Where(expected => !hosts.Any(seen =>
                        seen.Equals(expected, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                checks.Add(new Row(
                    "every online provider was actually queried",
                    missingHosts.Count == 0,
                    (hosts.Length == 0 ? "no request left the app" : string.Join(", ", hosts))
                    + (missingHosts.Count == 0 ? string.Empty : " | missing: " + string.Join(", ", missingHosts))));

                checks.Add(new Row(
                    "the run reached the online sources",
                    edition > 0 && rows.Count > 0,
                    edition + " / " + rows.Count + " editions from "
                    + (hosts.Length == 0 ? "no host" : string.Join(", ", hosts))
                    + (MetadataHttp.HostOverride is null
                        ? string.Empty
                        : " (dead host " + MetadataHttp.HostOverride + ": nothing answered)")));

                // The cassette is the release gate's input. In replay every request has to
                // come from the recording and none may reach the network; a single miss is a
                // failure, so the counts can never depend on an outage or a provider edit.
                bool replay = ProviderCassette.Active && !ProviderCassette.Recording;
                checks.Add(new Row(
                    "the cassette answered every request without network",
                    !replay
                    || (ProviderCassette.Misses == 0
                        && ProviderCassette.Corrupt == 0
                        && MetadataHttp.Sent == 0
                        && ProviderCassette.Hits > 0),
                    replay
                        ? "mode=replay hits=" + ProviderCassette.Hits
                          + " misses=" + ProviderCassette.Misses
                          + " corrupt=" + ProviderCassette.Corrupt
                          + " sent=" + MetadataHttp.Sent
                        : "mode=live (no cassette)"));

                // RequiresConfirmation is a get-only property that returns true; there is no
                // setter and no apply path, so nothing can be written without the owner.
                bool allConfirm = rows.Count > 0
                                  && rows.All(row => row["requires_confirmation"] is true);
                bool noSetter = typeof(ResolverResult)
                    .GetProperty(nameof(ResolverResult.RequiresConfirmation))?.CanWrite == false;

                checks.Add(new Row(
                    "RequiresConfirmation: true on every row and no way to set it",
                    allConfirm && noSetter,
                    "rows=" + rows.Count + " all true=" + allConfirm
                    + " setter=" + (noSetter ? "none" : "PRESENT")));

                // MusicBrainz 503, deterministically: only that host is forced to 503, so the
                // other three must still answer and the note must name the failure.
                string? overrideSaved = MetadataHttp.HostOverride;
                MetadataHttp.HostOverride = null;
                MetadataHttp.FailHost = "musicbrainz.org";
                MetadataHttp.ResetFailures();
                TrackResolver.ClearCache();

                ResolverResult? degraded = null;

                try
                {
                    using (MetadataMode.Scope(MetadataMode.Verify))
                    {
                        degraded = await TrackResolver.SearchAsync(
                            "Marcos Witt",
                            "25 Conmemorativo (Versión extendida)",
                            "04. Marcos Witt - Es por Ti",
                            DiscogsSettings(),
                            token);
                    }
                }
                finally
                {
                    MetadataHttp.FailHost = null;
                    MetadataHttp.ResetFailures();
                    MetadataHttp.HostOverride = overrideSaved;
                    TrackResolver.ClearCache();
                }

                bool noted = degraded is not null && degraded.Notes.Any(note =>
                    note.Contains("musicbrainz", StringComparison.OrdinalIgnoreCase)
                    && note.Contains("503", StringComparison.Ordinal));

                checks.Add(new Row(
                    "MusicBrainz 503 is noted and the search continues",
                    degraded is not null
                    && degraded.Candidates.Count > 0
                    && degraded.Best is not null
                    && !string.Equals(degraded.Best.Candidate.Provider, "MusicBrainz", StringComparison.Ordinal)
                    && noted,
                    degraded is null
                        ? "(no result)"
                        : degraded.Candidates.Count + " candidates, best="
                          + (degraded.Best?.Candidate.Provider ?? "(none)")
                          + ", notes: " + (degraded.Notes.Count == 0
                              ? "(none)"
                              : string.Join(" | ", degraded.Notes))));

                // The local catalogue is measured on its own set, over the same rows.
                await MeasureLocalAsync(localRows, fixturePath, checks, token);

                preventedAfter = ProfileWrites.Prevented;
                libraryAfter = Fingerprint(library);
                settingsAfter = Fingerprint(settingsFile);

                checks.Add(new Row(
                    "nothing was applied: 0 writes, library.json untouched",
                    preventedAfter == preventedBefore
                    && libraryAfter == libraryBefore
                    && settingsAfter == settingsBefore,
                    "writes attempted=" + (preventedAfter - preventedBefore)
                    + " library=" + (libraryAfter == libraryBefore ? "identical" : "CHANGED")
                    + " settings=" + (settingsAfter == settingsBefore ? "identical" : "CHANGED")));

                // F5: the facet block, one row per case over the same 16 rows. The expected
                // count lives here, in the check, and never in the app: the table decides.
                bool fullRun = facetRows.Count == 16;
                facetWithFacet = facetRows.Count(row => row["useful"] is true);
                int undetermined = facetRows.Count(IsUndetermined);
                int genericUndetermined = facetRows.Count(row =>
                    IsUndetermined(row) && row["generic_label"] is true);
                int invented = facetRows.Count(row => row["rule_ok"] is not true);
                int realUndetermined = facetRows.Count(row =>
                    row["generic_label"] is false && IsUndetermined(row));
                string labelledCounts = string.Join(", ", facetRows
                    .Where(row => row["useful"] is true)
                    .GroupBy(row => (string)row["label"], StringComparer.Ordinal)
                    .OrderByDescending(group => group.Count())
                    .ThenBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group => group.Key + " x" + group.Count()));

                bool deterministic = fullRun
                                     && secondFacet is not null
                                     && secondFacet.Count == facetRows.Count
                                     && secondFacet.Select(FacetSignature).SequenceEqual(
                                         facetRows.Select(FacetSignature));

                checks.Add(new Row(
                    "facets: 8/16 carry a real label and its facet",
                    fullRun && facetWithFacet == 8,
                    facetWithFacet + " / " + facetRows.Count + " (" + labelledCounts + ")"));

                checks.Add(new Row(
                    "facets: 8/16 stay sin determinar on a generic or empty label",
                    fullRun && undetermined == 8 && genericUndetermined == undetermined,
                    undetermined + " / " + facetRows.Count + " sin determinar, "
                    + genericUndetermined + " of them with a generic or empty label"));

                checks.Add(new Row(
                    "facets: no invented facet (each row is FacetRules.Resolve(label))",
                    fullRun && invented == 0,
                    invented + " rows disagree with the table"));

                checks.Add(new Row(
                    "facets: a real label never stays sin determinar",
                    fullRun && realUndetermined == 0,
                    realUndetermined + " rows carry a real label without a facet"));

                checks.Add(new Row(
                    "facets: a second run gives the same 16 facet rows",
                    deterministic,
                    secondFacet is null
                        ? "second run not requested (partial run)"
                        : secondFacet.Count + " rows compared: "
                          + (deterministic ? "identical" : "DIFFERENT")));

                checks.Add(new Row(
                    "facets: the F4 counts did not change",
                    fullRun && edition == 12 && recordingOnly == 4 && nothing == 0,
                    "edition " + edition + " / recording-only " + recordingOnly
                    + " / nothing " + nothing + " (unchanged by the facet pass)"));

                checks.Add(new Row(
                    "facets: nothing was written while measuring",
                    preventedAfter == preventedBefore
                    && libraryAfter == libraryBefore
                    && settingsAfter == settingsBefore,
                    "writes attempted=" + (preventedAfter - preventedBefore)
                    + " library=" + (libraryAfter == libraryBefore ? "identical" : "CHANGED")
                    + " settings=" + (settingsAfter == settingsBefore ? "identical" : "CHANGED")));
            }
            catch (Exception ex)
            {
                checks.Add(new Row(
                    "the resolver replay completed",
                    false,
                    ex.GetType().Name + ": " + ex.Message));
            }
            finally
            {
                MetadataHttp.HostOverride = null;
                MetadataHttp.FailHost = null;
            }

            bool pass = checks.Count > 0 && checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);
            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL")
                             + "  " + passed + "/" + checks.Count + " checks"
                             + " | edition " + edition + "/" + rows.Count
                             + " | recording-only " + recordingOnly + "/" + rows.Count
                             + " | nothing " + nothing + "/" + rows.Count
                             + " | facets " + facetWithFacet + "/" + facetRows.Count;

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["fixture"] = fixturePath ?? string.Empty,
                ["fixture_sha256"] = fixtureHash,
                ["fixture_expected_sha256"] = FixtureSha256,
                ["fixture_rows"] = expectedRows,
                ["rows"] = rows.Count,
                ["detail"] = rows,
                ["limit"] = limit,
                ["net_host"] = netHost ?? string.Empty,
                ["note"] = failureNote,
                ["summary"] = new Dictionary<string, object>
                {
                    ["edition_confirmed"] = edition,
                    ["recording_only"] = recordingOnly,
                    ["nothing"] = nothing
                },
                ["providers"] = new Dictionary<string, object>
                {
                    ["online"] = TrackResolver.OnlineProviders,
                    ["sources_seen"] = sources,
                    ["hosts"] = MetadataHttp.Hosts,
                    ["missing_hosts"] = OnlineHosts
                        .Where(expected => !MetadataHttp.Hosts.Contains(expected, StringComparer.OrdinalIgnoreCase))
                        .ToList(),
                    ["attempts"] = MetadataHttp.Attempts,
                    ["sent"] = MetadataHttp.Sent,
                    ["cassette"] = new Dictionary<string, object>
                    {
                        ["mode"] = ProviderCassette.Active
                            ? (ProviderCassette.Recording ? "record" : "replay")
                            : "live",
                        ["dir"] = ProviderCassette.Dir,
                        ["requests"] = ProviderCassette.Requests,
                        ["hits"] = ProviderCassette.Hits,
                        ["misses"] = ProviderCassette.Misses,
                        ["recorded"] = ProviderCassette.Recorded,
                        ["corrupt"] = ProviderCassette.Corrupt
                    }
                },
                ["local_catalog"] = new Dictionary<string, object>
                {
                    ["catalog_file"] = LocalCatalogProvider.CatalogFile,
                    ["catalog_present"] = File.Exists(LocalCatalogProvider.CatalogFile),
                    ["rows"] = localRows.Count,
                    ["edition_confirmed"] = localRows.Count(row => row["edition_confirmed"] is true),
                    ["recording_only"] = localRows.Count(row => row["recording_only"] is true),
                    ["nothing"] = localRows.Count(row =>
                        row["edition_confirmed"] is false && row["recording_only"] is false),
                    ["detail"] = localRows
                },
                ["notes"] = notes,
                ["facets"] = new Dictionary<string, object>
                {
                    ["table"] = FacetRules.FilePath,
                    ["rules"] = FacetRules.RuleCount,
                    ["rows"] = facetRows.Count,
                    ["with_facet"] = facetWithFacet,
                    ["undetermined"] = facetRows.Count(IsUndetermined),
                    ["generic_undetermined"] = facetRows.Count(row =>
                        IsUndetermined(row) && row["generic_label"] is true),
                    ["invented"] = facetRows.Count(row => row["rule_ok"] is not true),
                    ["real_label_without_facet"] = facetRows.Count(row =>
                        row["generic_label"] is false && IsUndetermined(row)),
                    ["deterministic"] = secondFacet is not null
                                        && secondFacet.Count == facetRows.Count
                                        && secondFacet.Select(FacetSignature).SequenceEqual(
                                            facetRows.Select(FacetSignature)),
                    ["second_run_rows"] = secondFacet?.Count ?? 0,
                    ["writes_attempted"] = preventedAfter - preventedBefore,
                    ["library_identical"] = libraryAfter == libraryBefore,
                    ["settings_identical"] = settingsAfter == settingsBefore,
                    ["detail"] = facetRows,
                    ["second_run"] = secondFacet ?? new List<Dictionary<string, object>>()
                },
                ["library"] = new Dictionary<string, object>
                {
                    ["before"] = libraryBefore,
                    ["after"] = Fingerprint(library),
                    ["settings_before"] = settingsBefore,
                    ["settings_after"] = Fingerprint(settingsFile),
                    ["writes_attempted"] = ProfileWrites.Prevented - preventedBefore
                },
                ["checks"] = checks.Select(check => new Dictionary<string, object>
                {
                    ["name"] = check.Name,
                    ["pass"] = check.Pass,
                    ["detail"] = check.Detail
                }).ToList()
            };

            try
            {
                string? folder = Path.GetDirectoryName(Path.GetFullPath(reportPath));
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                File.WriteAllText(
                    reportPath,
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Console.WriteLine("Could not write report: " + ex.Message);
            }

            Console.WriteLine(verdict);
            foreach (Row check in checks)
            {
                Console.WriteLine((check.Pass ? "[OK]   " : "[FAIL] ") + check.Name + "  (" + check.Detail + ")");
            }

            return pass ? 0 : 1;
        }

        /// <summary>
        /// The local catalogue over the same rows, on its own set: no merge with the online
        /// answers, so the two counts can be read side by side without adding them up.
        /// </summary>
        private static Task MeasureLocalAsync(
            List<Dictionary<string, object>> rows,
            string? fixturePath,
            List<Row> checks,
            CancellationToken token)
        {
            bool present = File.Exists(LocalCatalogProvider.CatalogFile);

            if (string.IsNullOrWhiteSpace(fixturePath) || !File.Exists(fixturePath))
            {
                checks.Add(new Row("the local catalogue was measured on its own set", false,
                    "fixture not found"));
                return Task.CompletedTask;
            }

            if (!present)
            {
                checks.Add(new Row("the local catalogue was measured on its own set", false,
                    "catalogo_labels.json not found at " + LocalCatalogProvider.CatalogFile));
                return Task.CompletedTask;
            }

            var provider = new LocalCatalogProvider();
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(fixturePath));

            if (!document.RootElement.TryGetProperty("filas", out JsonElement filas)
                || filas.ValueKind != JsonValueKind.Array)
            {
                checks.Add(new Row("the local catalogue was measured on its own set", false,
                    "fixture has no rows"));
                return Task.CompletedTask;
            }

            foreach (JsonElement row in filas.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();

                string id = Text(row, "id");
                string artist = Text(row, "artista_modelo");
                string album = Text(row, "album_modelo");
                string expectedAlbum = Text(row, "album_esperado");
                string title = Text(row, "titulo_esperado");

                var query = new MetadataQuery
                {
                    Artist = artist,
                    Album = album,
                    Title = title,
                    FreeText = album
                };

                List<TagCandidate> found = provider.SearchAsync(query, token).GetAwaiter().GetResult();
                TagCandidate? best = found
                    .OrderByDescending(candidate => candidate.Score)
                    .FirstOrDefault();

                double expectedMatch = best is null || expectedAlbum.Length == 0
                    ? 0
                    : Math.Max(
                        NameTokens.Score(expectedAlbum, best.Album),
                        NameTokens.Coverage(expectedAlbum, best.Album));

                bool albumOk = expectedAlbum.Length > 0
                    ? expectedMatch >= TrackResolver.ProposalMatch
                    : best is not null && NameTokens.Score(album, best.Album) >= TrackResolver.ProposalMatch;

                bool trackOk = best is not null
                               && (TextMatch.Similarity(title, best.Title) >= 0.65
                                   || NameTokens.Score(title, best.Title) >= 1.2);

                rows.Add(new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["edition_confirmed"] = albumOk,
                    ["recording_only"] = !albumOk && trackOk,
                    ["best_album"] = best?.Album ?? string.Empty,
                    ["best_label"] = best?.Label ?? string.Empty,
                    ["expected_album"] = expectedAlbum,
                    ["expected_match"] = Math.Round(expectedMatch, 3),
                    ["candidates"] = found.Count
                });
            }

            checks.Add(new Row(
                "the local catalogue was measured on its own set",
                rows.Count == 16,
                rows.Count + " / 16 rows from " + LocalCatalogProvider.CatalogFile
                + " (" + rows.Count(row => row["edition_confirmed"] is true) + " edition, "
                + rows.Count(row => row["recording_only"] is true) + " recording only)"));

            return Task.CompletedTask;
        }

        /// <summary>The owner's Discogs token is already in <see cref="SettingsStore.Current"/>.</summary>
        private static AppSettings DiscogsSettings() => SettingsStore.Current;

        private static string Fingerprint(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return "absent";
                }

                var info = new FileInfo(path);
                return HashOf(path) + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception)
            {
                return "unavailable";
            }
        }

        private static string HashOf(string path)
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                using SHA256 sha = SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Label and facet as the window shows them: the label comes from the best candidate
        /// that carries one (an edition match first), the facet from the table. <c>useful</c>
        /// is a real label the table knows; a generic marker is the honest "sin determinar".
        /// </summary>
        private static Dictionary<string, object> FacetRecord(string id, ResolverResult result)
        {
            ResolvedCandidate? best = result.Best;
            ResolvedCandidate? labeled = result.Candidates.FirstOrDefault(candidate =>
                candidate.AlbumMatch >= TrackResolver.ProposalMatch && HasLabel(candidate));

            if (labeled is null && best is not null
                && best.AlbumMatch < TrackResolver.ProposalMatch && HasLabel(best))
            {
                labeled = best;
            }

            TagCandidate chosen = (labeled ?? best)?.Candidate ?? new TagCandidate();
            string label = chosen.Label.Trim();
            string facet = FacetRules.Resolve(label);
            string shown = chosen.Facet.Length > 0 ? chosen.Facet : FacetRules.Undetermined;
            bool generic = FacetRules.IsGenericLabel(label);

            return new Dictionary<string, object>
            {
                ["id"] = id,
                ["provider"] = best?.Candidate.Provider ?? string.Empty,
                ["label"] = label,
                ["label_source"] = labeled?.Candidate.Provider ?? string.Empty,
                ["facet"] = facet,
                ["useful"] = !generic && facet != FacetRules.Undetermined,
                ["generic_label"] = generic,
                ["shown_facet"] = shown,
                ["rule_ok"] = string.Equals(shown, facet, StringComparison.Ordinal)
            };
        }

        private static bool HasLabel(ResolvedCandidate candidate)
        {
            return !FacetRules.IsGenericLabel(candidate.Candidate.Label)
                   && FacetRules.Resolve(candidate.Candidate.Label) != FacetRules.Undetermined;
        }

        private static bool IsUndetermined(Dictionary<string, object> row)
        {
            return string.Equals(
                (string)row["facet"], FacetRules.Undetermined, StringComparison.Ordinal);
        }

        private static string FacetSignature(Dictionary<string, object> row)
        {
            return row["id"] + "|" + row["label"] + "|" + row["facet"] + "|"
                   + row["useful"] + "|" + row["label_source"];
        }

        private static string Text(JsonElement row, string name)
        {
            return row.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private sealed class Row
        {
            public Row(string name, bool pass, string detail)
            {
                Name = name;
                Pass = pass;
                Detail = detail;
            }

            public string Name { get; }

            public bool Pass { get; }

            public string Detail { get; }
        }
    }
}
