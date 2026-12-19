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
    /// Headless proof for the bar code lookup (<c>--barcodetest &lt;report&gt;</c>): the code
    /// keeps its digits, the neighbouring GTIN length is asked as well, letters and the wrong
    /// length are refused before anything is sent, off mode sends nothing, the answer comes
    /// from the recorded MusicBrainz cassette with no token, and the tracklist of the release
    /// reaches the candidate. Nothing is written.
    ///
    /// The gate never runs live: MusicBrainz answers 503 while it is busy, and a check that
    /// depends on the source being up would pass or fail with the weather.
    /// </summary>
    internal static class BarcodeCheck
    {
        /// <summary>The code the recorded answer carries. Changing the fixture fails on purpose.</summary>
        private const string FixtureBarcode = "074643811217";

        /// <summary>SHA-256 of the recorded MusicBrainz search body.</summary>
        private const string FixtureSha256 = "20f5a9dce85549c6591ccc7f3da199af3781e33511593ff31c8d8ce59fe3d18e";

        public static async Task<int> RunAsync(string reportPath, string? fixturePath)
        {
            var checks = new List<Row>();
            var rows = new Dictionary<string, object>();

            string library = LibraryStore.CacheFile;
            string settingsFile = SettingsStore.FilePath;
            string libraryBefore = Fingerprint(library);
            string settingsBefore = Fingerprint(settingsFile);

            checks.Add(new Row(
                "diagnostic run is read-only",
                App.DiagnosticMode && ProfileWrites.Suppressed,
                App.DiagnosticMode
                    ? "profile writes refused (" + ProfileWrites.Prevented + " prevented so far)"
                    : "not started as a diagnostic"));

            checks.Add(new Row(
                "spaces and dashes are dropped, the digits stay",
                BarcodeLookup.Normalize(" 0 746-438 1121 7 ") == FixtureBarcode
                && BarcodeLookup.Normalize(FixtureBarcode) == FixtureBarcode,
                "0 746-438 1121 7 -> " + BarcodeLookup.Normalize(" 0 746-438 1121 7 ")));

            checks.Add(new Row(
                "a 12-digit UPC is also asked as 13 digits",
                BarcodeLookup.Forms(FixtureBarcode).Contains("0" + FixtureBarcode)
                && BarcodeLookup.Forms("0" + FixtureBarcode).Contains(FixtureBarcode),
                string.Join(", ", BarcodeLookup.Forms(FixtureBarcode))));

            string[] refused = { string.Empty, "1234567", "123456789012345", "0 746" };
            checks.Add(new Row(
                "a digit string that is not 8 to 14 digits is refused",
                refused.All(code => BarcodeLookup.Normalize(code).Length == 0)
                && refused.All(code => code.Length == 0 || BarcodeLookup.IsDigitsOnly(code)),
                "7 digits, 15 digits, 4 digits: all refused before any request"));

            // A release with no bar code carries matrix text instead. Discogs holds it and is
            // asked with q=; MusicBrainz has no matrix field and is not asked, because its free
            // text search answers with unrelated releases that share one word.
            string matrix = "SONOPRESS JES 1 D360";
            checks.Add(new Row(
                "matrix text is searched as text on Discogs, and not as a bar code",
                !BarcodeLookup.IsDigitsOnly(matrix)
                && BarcodeLookup.TextQuery("  " + matrix + "   ") == matrix
                && BarcodeLookup.DiscogsTextUrl(matrix, "token").Contains("q=SONOPRESS%20JES%201%20D360")
                && BarcodeLookup.DiscogsTextUrl(matrix, "token")
                    .IndexOf("barcode=", StringComparison.Ordinal) < 0
                && BarcodeLookup.DiscogsTextUrl(matrix, string.Empty).Length == 0,
                "discogs=" + BarcodeLookup.DiscogsTextUrl(matrix, "token")));

            // The same box takes the catalogue number printed on the spine or the disc face.
            checks.Add(new Row(
                "a catalogue number is searched in the catno field",
                BarcodeLookup.DiscogsCatNoUrl("PM0427", "token").Contains("catno=PM0427")
                && BarcodeLookup.DiscogsCatNoUrl("PMC427", "token").Contains("catno=PMC427")
                && BarcodeLookup.DiscogsCatNoUrl("PM0427", string.Empty).Length == 0
                && BarcodeLookup.IsCatalogueNumber("PM0427")
                && BarcodeLookup.IsCatalogueNumber("PMC427")
                && !BarcodeLookup.IsCatalogueNumber(matrix)
                && !BarcodeLookup.IsCatalogueNumber("1234567890"),
                BarcodeLookup.DiscogsCatNoUrl("PM0427", "token")
                + "  (matrix text and a bar code stay out of catno)"));

            int attemptsBefore = MetadataHttp.Attempts;
            BarcodeResult refusedResult = await BarcodeLookup.SearchAsync("1234567", SettingsStore.Current, CancellationToken.None);
            checks.Add(new Row(
                "a refused code sends no request",
                !refusedResult.Ok
                && refusedResult.Error == BarcodeLookup.InvalidMessage
                && MetadataHttp.Attempts == attemptsBefore,
                "error=\"" + refusedResult.Error + "\" attempts=" + attemptsBefore + "->" + MetadataHttp.Attempts));

            MetadataHttp.ResetProbe();
            MetadataHttp.ResetFailures();
            ProviderCassette.ResetProbe();

            BarcodeResult offResult;
            using (MetadataMode.Scope(MetadataMode.Off))
            {
                offResult = await BarcodeLookup.SearchAsync(FixtureBarcode, SettingsStore.Current, CancellationToken.None);
            }

            checks.Add(new Row(
                "off mode sends nothing",
                !offResult.Ok
                && offResult.Error == BarcodeLookup.OffMessage
                && MetadataHttp.Attempts == 0,
                "error=\"" + offResult.Error + "\" attempts=" + MetadataHttp.Attempts));

            bool replay = ProviderCassette.Active && !ProviderCassette.Recording;

            // A saved token switches the Discogs request on; without one the URL is empty,
            // because Discogs answers 401 to every unauthenticated request.
            checks.Add(new Row(
                "MusicBrainz needs no token, Discogs stays out without one",
                BarcodeLookup.DiscogsUrl(FixtureBarcode, string.Empty).Length == 0
                && BarcodeLookup.DiscogsUrl(FixtureBarcode, "token").Contains("barcode=" + FixtureBarcode)
                && BarcodeLookup.MusicBrainzUrl(FixtureBarcode).Contains("barcode:0"),
                "musicbrainz=" + BarcodeLookup.MusicBrainzUrl(FixtureBarcode)
                + " discogs(no token)=(none)"));

            // The fixture is pinned, so the answer the checks read cannot drift unnoticed.
            string fixtureHash = "absent";
            if (!string.IsNullOrWhiteSpace(fixturePath) && File.Exists(fixturePath))
            {
                fixtureHash = HashOf(fixturePath);
            }

            checks.Add(new Row(
                "the recorded answer is the pinned one",
                FixtureSha256 != "PENDING" && fixtureHash == FixtureSha256,
                "sha256=" + fixtureHash.Substring(0, Math.Min(16, fixtureHash.Length))
                + " expected=" + FixtureSha256.Substring(0, Math.Min(16, FixtureSha256.Length))));

            // The mode is set here, not read from the profile: the search must run in the
            // gate whatever the fresh profile defaults to.
            BarcodeResult result;
            using (MetadataMode.Scope(MetadataMode.Search))
            {
                result = await BarcodeLookup.SearchAsync(
                    " 0746 4381 1217 ", SettingsStore.Current, CancellationToken.None);
            }

            checks.Add(replay
                ? new Row(
                    "the cassette answered every request, no packet left",
                    result.Ok
                    && ProviderCassette.Hits > 0
                    && ProviderCassette.Misses == 0
                    && ProviderCassette.Corrupt == 0
                    && MetadataHttp.Sent == 0,
                    "mode=replay hits=" + ProviderCassette.Hits + " misses=" + ProviderCassette.Misses
                    + " corrupt=" + ProviderCassette.Corrupt + " sent=" + MetadataHttp.Sent)
                : new Row(
                    "live run: the source was reached",
                    result.Ok && MetadataHttp.Sent > 0,
                    "mode=live sent=" + MetadataHttp.Sent + " candidates=" + result.Candidates.Count
                    + " (evidence only; the gate replays the cassette)"));

            TagCandidate candidate = result.Candidates.FirstOrDefault() ?? new TagCandidate();

            checks.Add(new Row(
                "the bar code returns the release with its source page",
                result.Candidates.Count == 1
                && candidate.Provider == BarcodeLookup.TokenlessSource
                && candidate.Album == "Thriller"
                && candidate.Artist == "Michael Jackson"
                && candidate.Year == "1982"
                && candidate.Url.StartsWith("https://musicbrainz.org/release/", StringComparison.Ordinal)
                && candidate.Score >= 0.9,
                "count=" + result.Candidates.Count + " provider=" + candidate.Provider
                + " album=" + candidate.Album + " artist=" + candidate.Artist
                + " year=" + candidate.Year + " score=" + candidate.Score.ToString("0.00")));

            // The table decides the facet, not this lookup: a label it does not know stays
            // "sin determinar" on purpose, and the window must show exactly that.
            string expectedFacet = FacetRules.Resolve("Epic");
            checks.Add(new Row(
                "the label decides the facet, as in a text search",
                candidate.Label == "Epic"
                && candidate.Facet == expectedFacet
                && candidate.Facet == FacetRules.Resolve(candidate.Label),
                "label=" + candidate.Label + " facet=" + candidate.Facet
                + " (table: " + expectedFacet + ")"));

            checks.Add(new Row(
                "the tracklist of the release reaches the candidate",
                candidate.Tracklist.Count == 9
                && candidate.Tracklist.All(title => title.Length > 0)
                && !candidate.TrackConfirmed,
                "tracks=" + candidate.Tracklist.Count
                + " first=\"" + candidate.Tracklist.FirstOrDefault() + "\""
                + " (a bar code names the release, not the track)"));

            string libraryAfter = Fingerprint(library);
            string settingsAfter = Fingerprint(settingsFile);
            checks.Add(new Row(
                "nothing was written",
                libraryAfter == libraryBefore && settingsAfter == settingsBefore,
                "library.json " + (libraryAfter == libraryBefore ? "unchanged" : "CHANGED")
                + ", settings.json " + (settingsAfter == settingsBefore ? "unchanged" : "CHANGED")));

            var report = new Dictionary<string, object>
            {
                ["stamp"] = DateTime.Now.ToString("s"),
                ["barcode"] = FixtureBarcode,
                ["fixture_sha256"] = fixtureHash,
                ["replayed"] = replay,
                ["providers"] = new Dictionary<string, object>
                {
                    ["hosts"] = MetadataHttp.Hosts,
                    ["sent"] = MetadataHttp.Sent,
                    ["attempts"] = MetadataHttp.Attempts,
                    ["cassette"] = new Dictionary<string, object>
                    {
                        ["mode"] = ProviderCassette.Recording ? "record" : (replay ? "replay" : "live"),
                        ["hits"] = ProviderCassette.Hits,
                        ["misses"] = ProviderCassette.Misses,
                        ["corrupt"] = ProviderCassette.Corrupt
                    }
                },
                ["candidates"] = result.Candidates.Select(item => new Dictionary<string, object>
                {
                    ["provider"] = item.Provider,
                    ["album"] = item.Album,
                    ["artist"] = item.Artist,
                    ["year"] = item.Year,
                    ["label"] = item.Label,
                    ["facet"] = item.Facet,
                    ["url"] = item.Url,
                    ["cover"] = item.CoverUrl,
                    ["score"] = item.Score,
                    ["tracks"] = item.Tracklist.Count
                }).ToList(),
                ["notes"] = result.Notes,
                ["checks"] = checks.Select(check => new Dictionary<string, object>
                {
                    ["name"] = check.Name,
                    ["pass"] = check.Pass,
                    ["detail"] = check.Detail
                }).ToList()
            };

            bool pass = checks.All(check => check.Pass);
            report["pass"] = pass;
            report["verdict"] = (pass ? "VERDICT: PASS " : "VERDICT: FAIL ")
                                + checks.Count(check => check.Pass) + "/" + checks.Count;

            try
            {
                string? dir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(reportPath, JsonSerializer.Serialize(report,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Console.WriteLine("report not written: " + ex.Message);
            }

            Console.WriteLine(report["verdict"]);
            foreach (Row check in checks)
            {
                Console.WriteLine((check.Pass ? "[OK]   " : "[FAIL] ") + check.Name + "  (" + check.Detail + ")");
            }

            return pass ? 0 : 1;
        }

        private static string Fingerprint(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return "absent";
                }

                var info = new FileInfo(path);
                return HashOf(path) + "|" + info.Length;
            }
            catch (Exception)
            {
                return "unavailable";
            }
        }

        private static string HashOf(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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
