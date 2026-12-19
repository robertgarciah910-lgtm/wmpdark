using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WmpDark;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Headless acceptance check for the optional model (F6) and the local album mark (F7).
    /// Runs before any window exists, in the profile the wrapper points at with
    /// <c>WMPDARK_PROFILE</c>, so it never touches the owner's library.json or installed .gguf.
    ///
    /// It fails when the invariant fails: a file whose bytes differ is accepted, a rejected
    /// file is left behind, a marked album still produces a catalogue proposal or a request,
    /// or the pinned constants drift. <c>--modeltest-ignore-hash</c> turns the hash check off
    /// on purpose so the wrapper can prove the gate catches that regression.
    /// </summary>
    internal static class ModelCheck
    {
        private const int FixtureBytes = 4096;

        private sealed class Row
        {
            public string Name { get; init; } = string.Empty;

            public bool Pass { get; init; }

            public string Detail { get; init; } = string.Empty;
        }

        public static async Task<int> RunAsync(string reportPath, bool ignoreHash)
        {
            var rows = new List<Row>();

            void Check(string name, bool pass, string detail)
            {
                rows.Add(new Row { Name = name, Pass = pass, Detail = detail });
            }

            string root = Path.Combine(ProfilePaths.Directory, "_modeltest");
            string fixtures = Path.Combine(root, "fixtures");
            Directory.CreateDirectory(fixtures);

            string models = ModelInstaller.Folder;
            if (Directory.Exists(models))
            {
                Directory.Delete(models, true);
            }

            Directory.CreateDirectory(models);

            try
            {
                // -------- constants under review --------
                Check("pinned_sha256",
                    string.Equals(ModelInstaller.PinnedSha256,
                        "1ADF0B11065D8AD2E8123EA110D1EC956DAB4AB038EAB665614ADBA04B6C3370",
                        StringComparison.OrdinalIgnoreCase),
                    ModelInstaller.PinnedSha256);
                Check("pinned_length", ModelInstaller.PinnedLength == 986048768L,
                    ModelInstaller.PinnedLength.ToString());

                // -------- no model installed: the app still works and asks for nothing --------
                Check("no_model_list", ModelInstaller.List().Count == 0,
                    ModelInstaller.List().Count + " file(s) in " + models);
                Check("no_model_select", ModelInstaller.Select() is null, "Select() is null");
                Check("no_model_find", LocalTagAi.FindModel() is null, "FindModel() is null");
                Check("no_network_yet",
                    ModelInstaller.NetworkSends == 0 && ModelInstaller.DownloadsStarted == 0,
                    "sends=" + ModelInstaller.NetworkSends + " downloads=" + ModelInstaller.DownloadsStarted);

                // -------- the window itself says so, and still asks for nothing --------
                string shown;
                try
                {
                    var probe = new AiTagWindow(
                        new[]
                        {
                            new LibraryTrack
                            {
                                Path = Path.Combine(root, "Album de prueba", "01 - Tema uno.wav"),
                                Title = "Tema uno",
                                Artist = "Artista",
                                AlbumArtist = "Artista",
                                Album = "Album de prueba",
                                TrackNumber = 1
                            }
                        },
                        new AppSettings(),
                        null);

                    shown = probe.ProbeNoModelStatus();
                    probe.Close();
                }
                catch (Exception ex)
                {
                    shown = "EXCEPTION " + ex.Message;
                }

                Check("no_model_message_shown",
                    shown.Contains("No model installed", StringComparison.OrdinalIgnoreCase) &&
                    ModelInstaller.NetworkSends == 0,
                    "\"" + shown + "\"");

                // -------- fixtures: one good, one corrupt of the same length --------
                string good = Path.Combine(fixtures, "good.gguf");
                string bad = Path.Combine(fixtures, "corrupt.gguf");
                byte[] bytes = MakeFixtureBytes(FixtureBytes);
                File.WriteAllBytes(good, bytes);
                bytes[FixtureBytes / 2] ^= 0xFF;
                File.WriteAllBytes(bad, bytes);

                var spec = new ModelSpec
                {
                    Sha256 = Hash(good),
                    Length = new FileInfo(good).Length,
                    Origin = "fixture",
                    License = string.Empty
                };

                Check("good_verifies", ModelInstaller.Verify(good, spec).Ok,
                    ModelInstaller.Verify(good, spec).Detail);
                Check("good_verify_enforced", ModelInstaller.Verify(good, spec, true).Ok, "hash enforced");

                ModelCheckResult badEnforced = ModelInstaller.Verify(bad, spec, true);
                ModelCheckResult badLoose = ModelInstaller.Verify(bad, spec, false);
                Check("corrupt_rejected", badEnforced.Verdict == ModelVerdict.HashMismatch, badEnforced.Detail);
                Check("hash_is_load_bearing",
                    badLoose.Ok && !badEnforced.Ok,
                    "without the hash the same bytes pass, so the hash is what refuses them");

                // -------- import: accepted file lands, rejected file leaves nothing --------
                ModelFileInfo imported = await ModelInstaller.ImportAsync(
                    good, spec, null, CancellationToken.None, !ignoreHash);
                Check("import_landed",
                    File.Exists(imported.Path) && Path.GetFileName(imported.Path) == ModelInstaller.PinnedFileName,
                    imported.Path);
                Check("import_bytes_match",
                    string.Equals(Hash(imported.Path), spec.Sha256, StringComparison.OrdinalIgnoreCase),
                    imported.SizeText);

                bool rejected = false;
                string rejectReason = string.Empty;
                int before = Directory.EnumerateFiles(models, "*.gguf").Count();
                try
                {
                    await ModelInstaller.ImportAsync(bad, spec, null, CancellationToken.None, !ignoreHash);
                }
                catch (ModelRejectedException ex)
                {
                    rejected = true;
                    rejectReason = ex.Message;
                }

                int after = Directory.EnumerateFiles(models, "*.gguf").Count();
                Check("corrupt_import_rejected", rejected,
                    rejected ? rejectReason : "the corrupt file was accepted: the hash check did not refuse it");
                Check("no_partial_left",
                    !Directory.EnumerateFiles(models, "*.download", SearchOption.TopDirectoryOnly).Any(),
                    "no .download file in models");
                Check("models_count", after == before, before + " -> " + after);

                // -------- download never starts on its own --------
                ModelInstaller.BlockNetwork = true;
                bool refused = false;
                try
                {
                    await ModelInstaller.DownloadAsync(
                        new Uri("https://example.invalid/model.gguf"), spec, null, CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }

                ModelInstaller.BlockNetwork = false;
                Check("download_needs_explicit_call", refused && ModelInstaller.NetworkSends == 0,
                    "the downloader was never entered without the owner pressing the button");
                Check("room_guard",
                    !ModelInstaller.HasRoom(0, spec) && ModelInstaller.HasRoom(64L * 1024 * 1024 * 1024, spec),
                    "required=" + ModelInstaller.RequiredFreeBytes(spec));

                // -------- F7: a marked album proposes no catalogue identity --------
                var tracks = new List<LibraryTrack>
                {
                    new LibraryTrack
                    {
                        Path = Path.Combine(root, "Album de prueba", "01 - Tema uno.wav"),
                        Title = "Tema uno",
                        Artist = "Artista",
                        AlbumArtist = "Artista",
                        Album = "Album de prueba",
                        TrackNumber = 1
                    }
                };

                string albumKey = tracks[0].AlbumKey;
                Check("local_default_off", !LocalAlbums.IsLocal(albumKey), albumKey);

                bool wrote = LocalAlbums.SetLocal(albumKey, true, "Album de prueba", "Artista");
                Check("local_mark_written",
                    wrote && File.Exists(LocalAlbums.FilePath) && LocalAlbums.IsLocal(albumKey),
                    LocalAlbums.FilePath);
                Check("local_mark_by_title", LocalAlbums.IsLocal(null, "Album de prueba"), "title fallback");

                int writesBefore = LocalAlbums.Writes;

                string prompt = TagExchange.BuildPrompt(tracks, tracks, localAlbum: true);
                Check("local_prompt_has_no_album_schema",
                    !prompt.Contains("\"albumArtist\"", StringComparison.Ordinal) &&
                    prompt.Contains("no catalogable", StringComparison.OrdinalIgnoreCase),
                    "schema asks for per-file fields only");

                const string answer =
                    "{\"album\":\"Otro Album\",\"albumArtist\":\"Otro Artista\",\"year\":\"1999\"," +
                    "\"tracks\":[{\"file\":\"01 - Tema uno.wav\",\"title\":\"Tema Uno Corregido\"," +
                    "\"artist\":\"Artista\",\"track\":1}]}";

                TagImportResult parsed = TagExchange.Parse(answer, tracks, localAlbum: true);
                Check("local_parse_drops_album",
                    parsed.Proposals.All(proposal => !proposal.Header.Contains("album details", StringComparison.OrdinalIgnoreCase)),
                    string.Join(", ", parsed.Proposals.Select(proposal => proposal.Header)));
                Check("local_parse_keeps_file_fields",
                    parsed.Proposals.Any(proposal => proposal.Header.Contains("track details", StringComparison.OrdinalIgnoreCase)),
                    "per-file title still proposed");

                TrackResolver.BlockNetwork = true;
                int searchesBefore = TrackResolver.ProviderSearches;
                ResolverResult resolved = new ResolverResult();
                try
                {
                    using (MetadataMode.Scope(MetadataMode.Search))
                    {
                        resolved = await TrackResolver.SearchAsync(
                            "Artista", "Album de prueba", "Tema uno", new AppSettings(),
                            CancellationToken.None, albumKey);
                    }
                }
                finally
                {
                    TrackResolver.BlockNetwork = false;
                }

                Check("local_resolver_no_candidates", resolved.Candidates.Count == 0,
                    resolved.Notes.Count > 0 ? resolved.Notes[0] : "no note");
                Check("local_resolver_no_request",
                    TrackResolver.ProviderSearches == searchesBefore,
                    "provider rounds " + searchesBefore + " -> " + TrackResolver.ProviderSearches);

                Check("reads_write_nothing", LocalAlbums.Writes == writesBefore,
                    writesBefore + " -> " + LocalAlbums.Writes);

                // -------- the mark can be removed --------
                bool removed = LocalAlbums.SetLocal(albumKey, false);
                Check("local_mark_removed",
                    removed && !LocalAlbums.IsLocal(albumKey) && LocalAlbums.Writes == writesBefore + 1,
                    LocalAlbums.Writes.ToString());
                Check("unmark_absent_writes_nothing",
                    !LocalAlbums.SetLocal(albumKey, false) && LocalAlbums.Writes == writesBefore + 1,
                    "second removal did not touch the file");

                // -------- no modal window was ever created --------
                Check("headless_no_window",
                    System.Windows.Application.Current is null ||
                    System.Windows.Application.Current.Windows.Count == 0,
                    "no window in the dispatcher");
            }
            catch (Exception ex)
            {
                Check("unhandled", false, ex.ToString());
            }

            bool pass = rows.All(row => row.Pass);

            try
            {
                var document = new
                {
                    pass,
                    date = DateTime.UtcNow.ToString("o"),
                    profile = ProfilePaths.Directory,
                    ignored_hash = ignoreHash,
                    checks = rows.Select(row => new { name = row.Name, pass = row.Pass, detail = row.Detail })
                };

                string? folder = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                File.WriteAllText(reportPath,
                    JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception)
            {
                // The exit code still carries the result.
            }

            Console.Out.WriteLine("modeltest: " + (pass ? "PASS" : "FAIL"));
            foreach (Row row in rows)
            {
                Console.Out.WriteLine((row.Pass ? "  ok   " : "  FAIL ") + row.Name + "  " + row.Detail);
            }

            return pass ? 0 : 1;
        }

        private static byte[] MakeFixtureBytes(int bytes)
        {
            var buffer = new byte[bytes];
            for (int i = 0; i < bytes; i++)
            {
                buffer[i] = (byte)((i * 31 + 7) & 0xFF);
            }

            return buffer;
        }

        private static string Hash(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }
    }
}
