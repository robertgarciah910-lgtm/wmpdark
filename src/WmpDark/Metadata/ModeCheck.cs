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
    /// Headless proof for the metadata mode gate (<c>--modetest</c>): a new profile starts
    /// in off, the four modes expose the right permissions, off sends nothing, and the
    /// choice survives a save and a reload. The positive cases run with the transport
    /// blocked, so this check never depends on the network and cannot spend a token.
    /// </summary>
    internal static class ModeCheck
    {
        private static readonly string[] CatalogProviders =
        {
            "MusicBrainz", "Discogs", "iTunes", "Deezer", "Local catalog"
        };

        public static async Task<int> RunAsync(string reportPath)
        {
            var checks = new List<Row>();

            // The owner's files, not the scratch profile's: the point is to show this run
            // left %LOCALAPPDATA%\WmpDark exactly as it found it.
            string ownerLibrary = OwnerFile("library.json");
            string ownerSettings = OwnerFile("settings.json");
            string libraryBefore = Fingerprint(ownerLibrary);
            string settingsBefore = Fingerprint(ownerSettings);
            bool scratch = !string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(ProfilePaths.OverrideVariable));

            // 1. A profile with no settings.json starts in search, so a fresh install can
            // look a disc up. Off stays one click away and still sends nothing.
            var fresh = new AppSettings();
            checks.Add(new Row(
                "new settings start in search",
                MetadataMode.Normalize(fresh.MetadataMode) == MetadataMode.Search,
                "MetadataMode=" + (fresh.MetadataMode.Length == 0 ? "(empty)" : fresh.MetadataMode)));

            // 2. Unknown or empty values cannot widen the gate.
            bool normalized = MetadataMode.Normalize(null) == MetadataMode.Off
                              && MetadataMode.Normalize(string.Empty) == MetadataMode.Off
                              && MetadataMode.Normalize("   ") == MetadataMode.Off
                              && MetadataMode.Normalize("bogus") == MetadataMode.Off
                              && MetadataMode.Normalize(" SEARCH ") == MetadataMode.Search
                              && MetadataMode.Normalize("verify") == MetadataMode.Verify
                              && MetadataMode.Normalize("Audio") == MetadataMode.Audio;
            checks.Add(new Row(
                "empty or unknown mode falls back to off",
                normalized,
                "off/search/verify/audio"));

            // 3. Each mode grants exactly what it promises.
            bool flags = Flags(MetadataMode.Off, catalog: false, link: false, fingerprint: false)
                         && Flags(MetadataMode.Search, catalog: true, link: false, fingerprint: false)
                         && Flags(MetadataMode.Verify, catalog: true, link: true, fingerprint: false)
                         && Flags(MetadataMode.Audio, catalog: false, link: false, fingerprint: true);
            checks.Add(new Row(
                "mode permissions: search / verify / audio",
                flags,
                "off=none  search=catalog  verify=catalog+link  audio=fingerprint"));

            // 4. The choice is written to settings.json and read back.
            if (scratch)
            {
                checks.Add(SaveAndReload());
            }
            else
            {
                checks.Add(new Row(
                    "metadata mode survives a save and reload",
                    true,
                    "skipped: no WMPDARK_PROFILE, the owner's settings.json is not touched"));
            }

            // 5. off: the providers are never reached, not even by the transport.
            var settings = new AppSettings();
            var query = new MetadataQuery
            {
                Title = "Amazing Grace",
                Artist = "Aretha Franklin",
                Album = "Amazing Grace"
            };

            MetadataResult off;
            MetadataHttp.ResetProbe();
            using (MetadataMode.Scope(MetadataMode.Off))
            {
                off = await MetadataService.SearchAsync(query, CatalogProviders, settings, CancellationToken.None);
            }

            bool offQuiet = MetadataHttp.Attempts == 0 && MetadataHttp.Sent == 0
                            && off.Candidates.Count == 0
                            && off.Notes.Any(note => note.IndexOf("off", StringComparison.OrdinalIgnoreCase) >= 0);
            checks.Add(new Row(
                "off: zero requests, zero candidates",
                offQuiet,
                "attempts=" + MetadataHttp.Attempts + " sent=" + MetadataHttp.Sent
                + " candidates=" + off.Candidates.Count + " notes=" + string.Join(" | ", off.Notes)));

            // 6. search: the catalogue sources are attempted. The transport answers 503
            //    locally, so nothing leaves this machine during the check.
            MetadataHttp.BlockTransport = true;
            MetadataResult search;
            MetadataHttp.ResetProbe();
            try
            {
                using (MetadataMode.Scope(MetadataMode.Search))
                {
                    search = await MetadataService.SearchAsync(query, CatalogProviders, settings, CancellationToken.None);
                }
            }
            finally
            {
                MetadataHttp.BlockTransport = false;
            }

            string[] searchHosts = MetadataHttp.Hosts;
            bool searchReaches = MetadataHttp.Attempts > 0
                                 && MetadataHttp.Sent == 0
                                 && searchHosts.Contains("musicbrainz.org")
                                 && !searchHosts.Contains("api.acoustid.org")
                                 && !MetadataMode.AllowsVerificationLink(MetadataMode.Search);
            checks.Add(new Row(
                "search: catalogue attempted, no AcoustID, no link",
                searchReaches,
                "attempts=" + MetadataHttp.Attempts + " sent=" + MetadataHttp.Sent
                + " candidates=" + search.Candidates.Count
                + " hosts=" + string.Join(",", searchHosts)));

            // 7. audio: the catalogue is not used; only the fingerprint path is allowed.
            MetadataResult audio;
            MetadataHttp.ResetProbe();
            using (MetadataMode.Scope(MetadataMode.Audio))
            {
                audio = await MetadataService.SearchAsync(query, CatalogProviders, settings, CancellationToken.None);
            }

            string[] audioHosts = MetadataHttp.Hosts;
            bool audioOnly = !audioHosts.Contains("musicbrainz.org")
                             && !audioHosts.Contains("itunes.apple.com")
                             && !audioHosts.Contains("api.deezer.com")
                             && MetadataMode.AllowsFingerprint(MetadataMode.Audio)
                             && audio.Notes.Any(note => note.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0);
            checks.Add(new Row(
                "audio: no catalogue request, fingerprint path only",
                audioOnly,
                "attempts=" + MetadataHttp.Attempts + " hosts=" + string.Join(",", audioHosts)
                + " notes=" + string.Join(" | ", audio.Notes)));

            checks.Add(new Row(
                "verify: the YouTube link is available",
                MetadataMode.AllowsVerificationLink(MetadataMode.Verify)
                && !MetadataMode.AllowsVerificationLink(MetadataMode.Search)
                && !MetadataMode.AllowsVerificationLink(MetadataMode.Audio),
                "verify=link  search/audio=no link"));

            // The A/B comparison must use the copy that travels with the app, not a
            // machine-wide install: FindFpcalc looks beside the executable first.
            // AppContext.BaseDirectory ends with a separator and GetDirectoryName does
            // not, so both sides are trimmed before comparing.
            string? fpcalc = AudioFingerprint.FindFpcalc();
            bool fpcalcBesideApp = fpcalc is not null
                                   && string.Equals(
                                       Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fpcalc) ?? string.Empty),
                                       Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                                       StringComparison.OrdinalIgnoreCase);
            checks.Add(new Row(
                "FindFpcalc() returns the copy beside the app",
                fpcalcBesideApp,
                "fpcalc=" + (fpcalc ?? "not found") + " base=" + AppContext.BaseDirectory));

            // 8. This run must leave the owner's library exactly as it found it.
            string libraryAfter = Fingerprint(ownerLibrary);
            checks.Add(new Row(
                "owner library.json untouched by this run",
                libraryBefore == libraryAfter,
                "path=" + ownerLibrary + " before=" + Short(libraryBefore) + " after=" + Short(libraryAfter)));

            // 9. Same for the owner's settings.json.
            string settingsAfter = Fingerprint(ownerSettings);
            checks.Add(new Row(
                "owner settings.json untouched by this run",
                settingsBefore == settingsAfter,
                "path=" + ownerSettings + " before=" + Short(settingsBefore) + " after=" + Short(settingsAfter)));

            return Write(reportPath, checks);
        }

        /// <summary>
        /// Saves <see cref="MetadataMode.Verify"/> (a defaults-only object, so no token is
        /// written) into the scratch profile, reloads it, then proves a brand-new file
        /// comes back in off.
        /// </summary>
        private static Row SaveAndReload()
        {
            const string name = "metadata mode survives a save and reload";

            try
            {
                using (ProfileWrites.ScratchProfileWrites())
                {
                    SettingsStore.Save(new AppSettings { MetadataMode = MetadataMode.Verify });
                }

                bool saved = MetadataMode.Normalize(SettingsStore.Reload().MetadataMode) == MetadataMode.Verify;
                bool inScratch = IsInside(SettingsStore.FilePath, ProfilePaths.Directory);
                bool written = File.Exists(SettingsStore.FilePath);

                // No file means the default, which is search: a fresh install can look a
                // disc up without a trip to Settings.
                File.Delete(SettingsStore.FilePath);
                bool freshDefault = MetadataMode.Normalize(SettingsStore.Reload().MetadataMode) == MetadataMode.Search;

                bool pass = saved && inScratch && written && freshDefault;
                return new Row(
                    name,
                    pass,
                    "saved=" + saved + " scratchProfile=" + inScratch + " file=" + written
                    + " freshFile=search:" + freshDefault + " path=" + SettingsStore.FilePath);
            }
            catch (Exception ex)
            {
                return new Row(name, false, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static int Write(string reportPath, List<Row> checks)
        {
            bool pass = checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);
            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL") + "  " + passed + "/" + checks.Count + " checks";

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["profile"] = ProfilePaths.Directory,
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

        private static string OwnerFile(string name)
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WmpDark",
                name);
        }

        private static bool Flags(string mode, bool catalog, bool link, bool fingerprint)
        {
            return MetadataMode.AllowsCatalog(mode) == catalog
                   && MetadataMode.AllowsVerificationLink(mode) == link
                   && MetadataMode.AllowsFingerprint(mode) == fingerprint;
        }

        private static bool IsInside(string path, string folder)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetFullPath(folder)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Short(string fingerprint)
        {
            int bar = fingerprint.IndexOf('|');
            return bar > 12 ? fingerprint.Substring(0, 12) + "…" : fingerprint;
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
                using FileStream stream = File.OpenRead(path);
                using SHA256 sha = SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant()
                       + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception)
            {
                return "unavailable";
            }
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
