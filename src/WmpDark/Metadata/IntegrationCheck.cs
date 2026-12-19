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
    /// Headless proof that the calibration outputs are wired in: the bundled fpcalc,
    /// the facet table, the local A/B comparison and the external resolver over the 16
    /// fallback cases. It writes a JSON report and returns 0 only when every check passes.
    /// </summary>
    internal static class IntegrationCheck
    {
        /// <summary>SHA-256 of the unmodified Chromaprint 1.6.2 windows-x86_64 binary.</summary>
        private const string FpcalcSha256 = "1fff0e00387ae96eb461f9913511e3adfd4f634cf80c67c761fc88f69027251e";

        public static async Task<int> RunAsync(
            string reportPath,
            string? fixturePath,
            string? audioSame,
            string? audioTrim20,
            string? audioTrim45,
            string? audioDifferent,
            int limit,
            CancellationToken token)
        {
            var checks = new List<CheckRow>();
            var facetRows = new List<Dictionary<string, object>>();

            // The owner's profile is fingerprinted before anything runs, so the report can
            // show the run left library.json and settings.json exactly as they were.
            string libraryBefore = Fingerprint(LibraryStore.CacheFile);
            string settingsBefore = Fingerprint(SettingsStore.FilePath);

            checks.Add(new CheckRow(
                "diagnostic run is read-only",
                App.DiagnosticMode && ProfileWrites.Suppressed,
                App.DiagnosticMode
                    ? "library and settings stores refuse writes (" + ProfileWrites.Prevented + " prevented)"
                    : "not started as a diagnostic"));

            string? fpcalc = AcoustIdProvider.FindFpcalc();
            string baseDirectory = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            bool bundled = fpcalc is not null
                           && string.Equals(
                               Path.GetFullPath(Path.GetDirectoryName(fpcalc)!)
                                   .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                               baseDirectory,
                               StringComparison.OrdinalIgnoreCase);

            checks.Add(new CheckRow(
                "fpcalc.exe is bundled beside the app",
                bundled,
                fpcalc ?? "not found"));

            string hash = HashOf(fpcalc);
            checks.Add(new CheckRow(
                "fpcalc binary SHA-256 is pinned",
                hash == FpcalcSha256,
                hash.Length == 0 ? "file not found" : hash));

            bool licences = File.Exists(Path.Combine(AppContext.BaseDirectory, "LICENSE-chromaprint.md"))
                            && File.Exists(Path.Combine(AppContext.BaseDirectory, "LICENSE-LGPL-2.1.txt"))
                            && File.Exists(Path.Combine(AppContext.BaseDirectory, "NOTICE.txt"));
            checks.Add(new CheckRow(
                "chromaprint licence and notice shipped",
                licences,
                "LICENSE-chromaprint.md, LICENSE-LGPL-2.1.txt, NOTICE.txt"));

            int rules = FacetRules.RuleCount;
            checks.Add(new CheckRow(
                "facet table loaded",
                rules >= 42,
                rules + " rules from " + FacetRules.FilePath));

            (string Label, string Facet)[] facetCases =
            {
                ("CanZion", "Alabanza y Adoración (Latino)"),
                ("CanZion Producciones", "Alabanza y Adoración (Latino)"),
                ("Bernal Christian Recordings", "Música Cristiana"),
                ("Hosanna! Music", "Alabanza y Adoración"),
                ("Sparrow Records", "CCM"),
                ("Not On Label", FacetRules.Undetermined),
                (string.Empty, FacetRules.Undetermined)
            };

            foreach ((string label, string expected) in facetCases)
            {
                string actual = FacetRules.Resolve(label);
                bool ok = actual == expected;
                facetRows.Add(new Dictionary<string, object>
                {
                    ["label"] = label,
                    ["expected"] = expected,
                    ["actual"] = actual,
                    ["pass"] = ok
                });
                checks.Add(new CheckRow("facet: " + (label.Length == 0 ? "(empty)" : label), ok, actual));
            }

            var audioRows = new Dictionary<string, object>();

            await AudioCheckAsync(
                checks, audioRows, "same file", audioSame, audioSame,
                comparison => comparison.Available && comparison.Similarity >= 0.99 && comparison.Same,
                token);

            await AudioCheckAsync(
                checks, audioRows, "20 s trimmed copy", audioSame, audioTrim20,
                comparison => comparison.Available && comparison.Same
                              && comparison.Similarity >= 0.45 && comparison.Similarity <= 0.85
                              && comparison.OffsetSeconds >= 15 && comparison.OffsetSeconds <= 30,
                token);

            await AudioCheckAsync(
                checks, audioRows, "45 s trimmed copy", audioSame, audioTrim45,
                comparison => comparison.Available && comparison.Same
                              && comparison.OffsetSeconds >= 40 && comparison.OffsetSeconds <= 55,
                token);

            await AudioCheckAsync(
                checks, audioRows, "different track", audioSame, audioDifferent,
                comparison => comparison.Available && !comparison.Same && comparison.Similarity < AudioFingerprint.Threshold,
                token);

            checks.Add(CheckReviewWindow());

            var resolverRows = new List<Dictionary<string, object>>();
            var resolverSummary = new Dictionary<string, object>();
            int edition = 0;
            int recordingOnly = 0;
            int labelAndFacet = 0;
            int nothing = 0;
            int rows = 0;
            ProviderCassette.ResetProbe();
            string fixtureNote;

            if (string.IsNullOrWhiteSpace(fixturePath) || !File.Exists(fixturePath))
            {
                fixtureNote = "fixture not found: " + (fixturePath ?? "(none)");
                checks.Add(new CheckRow("resolver fixture present", false, fixtureNote));
            }
            else
            {
                fixtureNote = fixturePath;
                AppSettings settings = SettingsStore.Current;

                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(fixturePath));

                if (!document.RootElement.TryGetProperty("filas", out JsonElement rowsElement)
                    || rowsElement.ValueKind != JsonValueKind.Array)
                {
                    checks.Add(new CheckRow("resolver fixture has rows", false, "no \"filas\" array"));
                }
                else
                {
                    foreach (JsonElement row in rowsElement.EnumerateArray())
                    {
                        if (limit > 0 && rows >= limit)
                        {
                            break;
                        }

                        token.ThrowIfCancellationRequested();

                        string id = Text(row, "id");
                        string artist = Text(row, "artista_modelo");
                        string album = Text(row, "album_modelo");
                        string expectedAlbum = Text(row, "album_esperado");
                        string title = Text(row, "titulo_esperado");

                        // A measurement harness, not a user flow: it runs under verify mode
                        // so the owner's saved mode cannot turn the replay into 0/16.
                        ResolverResult result;
                        using (MetadataMode.Scope(MetadataMode.Verify))
                        {
                            result = await TrackResolver.SearchAsync(artist, album, title, settings, token);
                        }

                        ResolvedCandidate? best = result.Best;

                        // The measurement asks whether the edition the owner expects was
                        // confirmed, so the best candidate is compared against that album,
                        // not against the model's proposal. The app itself only has the
                        // proposal; this comparison exists for the acceptance fixture.
                        double expectedMatch = best is null || expectedAlbum.Length == 0
                            ? 0
                            : Math.Max(
                                NameTokens.Score(expectedAlbum, best.Candidate.Album),
                                NameTokens.Coverage(expectedAlbum, best.Candidate.Album));

                        bool albumOk = expectedAlbum.Length > 0
                            ? expectedMatch >= 0.75
                            : best is not null && best.AlbumMatch >= 0.75;
                        bool trackOk = best is not null && best.TrackConfirmed;

                        // Label and facet are orthogonal to the track evidence: iTunes
                        // often wins the ranking while publishing no label. Report the best
                        // candidate that actually carries a usable label.
                        // The label belongs to the edition, not to any recording of the
                        // song: the same track appears on another album of the same artist
                        // with a different label. Take it from the candidates whose album
                        // matches; when no edition matched at all, the best recording-only
                        // candidate is the only evidence there is.
                        ResolvedCandidate? labeled = result.Candidates.FirstOrDefault(candidate =>
                            candidate.AlbumMatch >= 0.75 && HasLabel(candidate));

                        if (labeled is null && best is not null && best.AlbumMatch < 0.75 && HasLabel(best))
                        {
                            labeled = best;
                        }

                        bool labelOk = labeled is not null;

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

                        if (labelOk)
                        {
                            labelAndFacet++;
                        }

                        resolverRows.Add(new Dictionary<string, object>
                        {
                            ["id"] = id,
                            ["artist"] = artist,
                            ["album"] = album,
                            ["edition_confirmed"] = albumOk,
                            ["recording_only"] = !albumOk && trackOk,
                            ["label_useful"] = labelOk,
                            ["expected_album"] = expectedAlbum,
                            ["expected_match"] = Math.Round(expectedMatch, 3),
                            ["best_source"] = best?.Candidate.Provider ?? string.Empty,
                            ["best_album"] = best?.Candidate.Album ?? string.Empty,
                            ["best_label"] = (labeled ?? best)?.Candidate.Label ?? string.Empty,
                            ["best_facet"] = (labeled ?? best)?.Candidate.Facet ?? string.Empty,
                            ["label_source"] = labeled?.Candidate.Provider ?? string.Empty,
                            ["track_confirmed"] = trackOk,
                            ["candidates"] = result.Candidates.Take(6).Select(candidate => new Dictionary<string, object>
                            {
                                ["source"] = candidate.Candidate.Provider,
                                ["album"] = candidate.Candidate.Album,
                                ["label"] = candidate.Candidate.Label,
                                ["track"] = candidate.TrackConfirmed,
                                ["album_match"] = candidate.AlbumMatch
                            }).ToList(),
                            ["notes"] = result.Notes
                        });

                        rows++;
                    }
                }
            }

            bool resolverReached = rows >= 16;
            checks.Add(new CheckRow("resolver replayed the 16 fallback rows", resolverReached, rows + " rows"));
            checks.Add(new CheckRow("resolver: 12/16 edition confirmed", resolverReached && edition == 12, edition + " / " + rows));
            checks.Add(new CheckRow("resolver: 4/16 recording-only", resolverReached && recordingOnly == 4, recordingOnly + " / " + rows));
            checks.Add(new CheckRow("resolver: 8/16 usable label + facet", resolverReached && labelAndFacet == 8, labelAndFacet + " / " + rows));
            checks.Add(new CheckRow("resolver: 8/16 stay sin determinar", resolverReached && rows - labelAndFacet == 8, (rows - labelAndFacet) + " / " + rows));
            checks.Add(new CheckRow("resolver never reports 16/16 editions", rows > 0 && edition != rows, edition + " / " + rows));

            bool resolverReplay = ProviderCassette.Active && !ProviderCassette.Recording;
            checks.Add(new CheckRow(
                "resolver: the cassette answered every request without network",
                !resolverReplay
                || (ProviderCassette.Misses == 0
                    && ProviderCassette.Corrupt == 0
                    && MetadataHttp.Sent == 0
                    && ProviderCassette.Hits > 0),
                resolverReplay
                    ? "mode=replay hits=" + ProviderCassette.Hits
                      + " misses=" + ProviderCassette.Misses
                      + " corrupt=" + ProviderCassette.Corrupt
                      + " sent=" + MetadataHttp.Sent
                    : "mode=live (no cassette)"));

            resolverSummary["cassette"] = new Dictionary<string, object>
            {
                ["mode"] = ProviderCassette.Active
                    ? (ProviderCassette.Recording ? "record" : "replay")
                    : "live",
                ["dir"] = ProviderCassette.Dir,
                ["hits"] = ProviderCassette.Hits,
                ["misses"] = ProviderCassette.Misses,
                ["corrupt"] = ProviderCassette.Corrupt,
                ["sent"] = MetadataHttp.Sent
            };

            resolverSummary["fixture"] = fixtureNote;
            resolverSummary["rows"] = rows;
            resolverSummary["edition_confirmed"] = edition;
            resolverSummary["recording_only"] = recordingOnly;
            resolverSummary["nothing"] = nothing;
            resolverSummary["label_and_facet"] = labelAndFacet;
            resolverSummary["detail"] = resolverRows;

            checks.Add(new CheckRow(
                "library.json and settings.json untouched by this run",
                libraryBefore == Fingerprint(LibraryStore.CacheFile)
                && settingsBefore == Fingerprint(SettingsStore.FilePath),
                libraryBefore == Fingerprint(LibraryStore.CacheFile)
                    ? "both unchanged (hash, size and write time)"
                    : "CHANGED during the run"));

            checks.Add(CheckWindowStrings());

            bool pass = checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);

            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL") + "  "
                             + passed + "/" + checks.Count + " checks"
                             + " | edition " + edition + "/" + rows
                             + " | recording-only " + recordingOnly + "/" + rows
                             + " | label+facet " + labelAndFacet + "/" + rows;

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["checks"] = checks.Select(check => new Dictionary<string, object>
                {
                    ["name"] = check.Name,
                    ["pass"] = check.Pass,
                    ["detail"] = check.Detail
                }).ToList(),
                ["facets"] = facetRows,
                ["audio"] = audioRows,
                ["resolver"] = resolverSummary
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
            return pass ? 0 : 1;
        }

        private static async Task AudioCheckAsync(
            List<CheckRow> checks,
            Dictionary<string, object> rows,
            string name,
            string? first,
            string? second,
            Func<FingerprintComparison, bool> assertion,
            CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)
                || !File.Exists(first) || !File.Exists(second))
            {
                checks.Add(new CheckRow("audio A/B: " + name, false, "audio files not provided"));
                rows[name] = new Dictionary<string, object> { ["available"] = false, ["reason"] = "audio files not provided" };
                return;
            }

            FingerprintComparison comparison = await AudioFingerprint.CompareAsync(first, second, token);
            bool ok = comparison.Available && assertion(comparison);

            rows[name] = new Dictionary<string, object>
            {
                ["available"] = comparison.Available,
                ["similarity"] = comparison.Similarity,
                ["same"] = comparison.Same,
                ["offset_seconds"] = comparison.OffsetSeconds,
                ["frames_a"] = comparison.FramesA,
                ["frames_b"] = comparison.FramesB,
                ["reason"] = comparison.Reason
            };

            checks.Add(new CheckRow(
                "audio A/B: " + name,
                ok,
                comparison.Available
                    ? "similarity " + comparison.Similarity.ToString("0.000")
                      + ", offset " + comparison.OffsetSeconds.ToString("0.0") + " s"
                    : comparison.Reason));
        }

        /// <summary>
        /// Builds the review window on an STA thread and closes it without showing it, so
        /// a layout or theme failure in that window fails this check instead of the user.
        /// </summary>
        private static CheckRow CheckReviewWindow()
        {
            string error = string.Empty;

            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    var window = new MetadataReviewWindow(SettingsStore.Current, null);
                    window.Measure(new System.Windows.Size(980, 800));
                    window.Close();
                }
                catch (Exception ex)
                {
                    error = ex.GetBaseException().Message;
                }
            });

            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(30));

            if (thread.IsAlive)
            {
                return new CheckRow("review window builds", false, "timed out");
            }

            return new CheckRow(
                "review window builds",
                error.Length == 0,
                error.Length == 0 ? "constructed and measured" : error);
        }

        private static bool HasLabel(ResolvedCandidate candidate)
        {
            return !FacetRules.IsGenericLabel(candidate.Candidate.Label)
                   && candidate.Candidate.Facet != FacetRules.Undetermined;
        }

        /// <summary>
        /// Every string the review window shows must exist in all language tables, or a
        /// reader in that language gets an English line in the middle of the window.
        /// </summary>
        private static CheckRow CheckWindowStrings()
        {
            var missing = new List<string>();

            foreach (string key in MetadataReviewWindow.UiStrings)
            {
                List<string> absent = Loc.MissingFor(key);
                if (absent.Count > 0)
                {
                    missing.Add(absent[0] + " → " + key);
                }
            }

            return new CheckRow(
                "review window text translated in every language",
                missing.Count == 0,
                missing.Count == 0
                    ? MetadataReviewWindow.UiStrings.Length + " keys × 11 tables (+ ar-PS alias, English source)"
                    : string.Join("; ", missing.Take(6)));
        }

        /// <summary>SHA-256, length and last write time, so any rewrite is visible.</summary>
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

        private static string HashOf(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return string.Empty;
            }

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

        private static string Text(JsonElement row, string name)
        {
            return row.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private sealed class CheckRow
        {
            public CheckRow(string name, bool pass, string detail)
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
