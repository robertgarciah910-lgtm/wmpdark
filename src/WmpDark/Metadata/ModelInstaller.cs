using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>The exact file the tag assistant is allowed to run: bytes and length.</summary>
    public sealed class ModelSpec
    {
        public string Sha256 { get; init; } = string.Empty;

        public long Length { get; init; }

        /// <summary>Where the file comes from. The app ships no copy, so this is a note, not a link.</summary>
        public string Origin { get; init; } = string.Empty;

        /// <summary>Left empty on purpose: the app does not license the file it is handed.</summary>
        public string License { get; init; } = string.Empty;
    }

    public enum ModelVerdict
    {
        Ok,
        Missing,
        LengthMismatch,
        HashMismatch,
        Unreadable
    }

    public sealed class ModelCheckResult
    {
        public ModelVerdict Verdict { get; init; }

        public long Length { get; init; }

        public string Sha256 { get; init; } = string.Empty;

        public string Detail { get; init; } = string.Empty;

        public bool Ok => Verdict == ModelVerdict.Ok;
    }

    /// <summary>One .gguf the app can see, with the facts the window shows.</summary>
    public sealed class ModelFileInfo
    {
        public string Path { get; init; } = string.Empty;

        public string Name => System.IO.Path.GetFileName(Path);

        public long Length { get; init; }

        public bool IsPinned { get; init; }

        public string SizeText => (Length / (1024.0 * 1024.0)).ToString("0.0") + " MB";

        public string Display => Name + "  ·  " + SizeText + (IsPinned ? "  ·  pinned build" : string.Empty);
    }

    public sealed class ModelProgress
    {
        public string Phase { get; init; } = string.Empty;

        public long Done { get; init; }

        public long Total { get; init; }

        public double Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;
    }

    /// <summary>A file was refused. The message is shown to the owner as-is.</summary>
    public sealed class ModelRejectedException : Exception
    {
        public ModelRejectedException(string reason) : base(reason)
        {
        }
    }

    /// <summary>
    /// The optional local model is never downloaded by itself. The owner either points the
    /// window at a file already on disk or pastes a URL they trust; either path lands in
    /// <c>models</c> only after the bytes match the pinned SHA-256 and length. A file that
    /// does not match is deleted, never half-kept, and never loaded.
    /// </summary>
    public static class ModelInstaller
    {
        /// <summary>The Q4_K_M build the calibration measured. Anything else is not this build.</summary>
        public const string PinnedSha256 =
            "1ADF0B11065D8AD2E8123EA110D1EC956DAB4AB038EAB665614ADBA04B6C3370";

        public const long PinnedLength = 986048768L;

        /// <summary>Room the download needs before it starts, beyond the file itself.</summary>
        public const long MinimumFreeBytes = 2L * 1024 * 1024 * 1024;

        public const long StagingBytes = 512L * 1024 * 1024;

        /// <summary>The text the window shows when the owner asks for AI with no model installed.</summary>
        public const string NoModelMessage =
            "No model installed. Import a .gguf or download one below; nothing is fetched by itself.";

        private const int Chunk = 1024 * 1024;

        /// <summary>Diagnostics: how many downloads were started, and how many HTTP sends happened.</summary>
        internal static int DownloadsStarted;

        internal static int NetworkSends;

        /// <summary>A check flips this so any provider call fails loudly instead of reaching out.</summary>
        internal static bool BlockNetwork;

        public static ModelSpec Pinned => new ModelSpec
        {
            Sha256 = PinnedSha256,
            Length = PinnedLength,
            Origin = "Supplied by the owner: a local file or a URL they paste. The app does not bundle or redistribute it.",
            License = string.Empty
        };

        public static string Folder => LocalTagAi.ModelFolder;

        /// <summary>Read-only fallback bundled with the app (installer AI variant).</summary>
        public static string BundledFolder => Path.Combine(AppContext.BaseDirectory, "models");

        /// <summary>The file name an accepted pinned build gets, so selection never guesses.</summary>
        public static string PinnedFileName => "Q4_K_M-" + PinnedSha256.Substring(0, 8) + ".gguf";

        public static long RequiredFreeBytes(ModelSpec spec) => Math.Max(MinimumFreeBytes, spec.Length + StagingBytes);

        public static bool HasRoom(long availableBytes, ModelSpec spec) => availableBytes >= RequiredFreeBytes(spec);

        /// <summary>Length and digest of one file, refusing it unless it matches the spec.</summary>
        public static ModelCheckResult Verify(string path, ModelSpec spec, bool enforceHash = true)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return new ModelCheckResult { Verdict = ModelVerdict.Missing, Detail = "The file is not there." };
            }

            long length;
            try
            {
                length = new FileInfo(path).Length;
            }
            catch (Exception ex)
            {
                return new ModelCheckResult { Verdict = ModelVerdict.Unreadable, Detail = ex.Message };
            }

            if (spec.Length > 0 && length != spec.Length)
            {
                return new ModelCheckResult
                {
                    Verdict = ModelVerdict.LengthMismatch,
                    Length = length,
                    Detail = "Expected " + spec.Length + " bytes, found " + length + "."
                };
            }

            string hash;
            try
            {
                hash = HashFile(path);
            }
            catch (Exception ex)
            {
                return new ModelCheckResult { Verdict = ModelVerdict.Unreadable, Length = length, Detail = ex.Message };
            }

            if (enforceHash && spec.Sha256.Length > 0 &&
                !string.Equals(hash, spec.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ModelCheckResult
                {
                    Verdict = ModelVerdict.HashMismatch,
                    Length = length,
                    Sha256 = hash,
                    Detail = "Expected SHA-256 " + spec.Sha256 + ", found " + hash + "."
                };
            }

            return new ModelCheckResult { Verdict = ModelVerdict.Ok, Length = length, Sha256 = hash };
        }

        /// <summary>Copies a file the owner picked into models, keeping it only if it matches.</summary>
        public static async Task<ModelFileInfo> ImportAsync(
            string source,
            ModelSpec spec,
            IProgress<ModelProgress>? progress,
            CancellationToken token,
            bool enforceHash = true)
        {
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                throw new ModelRejectedException("That file is not there.");
            }

            long expected = new FileInfo(source).Length;
            if (spec.Length > 0 && expected != spec.Length)
            {
                throw new ModelRejectedException(
                    "That file has " + expected + " bytes; this build needs " + spec.Length + ".");
            }

            EnsureFolder();
            string temp = Path.Combine(Folder, "." + Guid.NewGuid().ToString("N") + ".gguf.download");

            try
            {
                string hash;
                using (var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, Chunk, true))
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk, true))
                {
                    byte[] buffer = new byte[Chunk];
                    long done = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        digest.AppendData(buffer, 0, read);
                        done += read;
                        progress?.Report(new ModelProgress { Phase = "import", Done = done, Total = expected });
                    }

                    await output.FlushAsync(token);
                    hash = Convert.ToHexString(digest.GetHashAndReset());
                }

                if (spec.Length > 0 && new FileInfo(temp).Length != spec.Length)
                {
                    throw new ModelRejectedException("The copied file is not the expected length.");
                }

                if (enforceHash && spec.Sha256.Length > 0 &&
                    !string.Equals(hash, spec.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ModelRejectedException(
                        "SHA-256 does not match. Expected " + spec.Sha256 + ", got " + hash + ".");
                }

                return Place(temp, spec);
            }
            catch
            {
                Delete(temp);
                throw;
            }
        }

        /// <summary>
        /// Downloads from a URL the owner pasted. No default URL, no mirror. Resumes a
        /// previous partial file when the server allows it, otherwise starts clean.
        /// </summary>
        public static async Task<ModelFileInfo> DownloadAsync(
            Uri url,
            ModelSpec spec,
            IProgress<ModelProgress>? progress,
            CancellationToken token,
            bool resume = true,
            bool enforceHash = true)
        {
            if (BlockNetwork)
            {
                throw new InvalidOperationException("Network access is blocked by the running check.");
            }

            if (url is null || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            {
                throw new ModelRejectedException("Paste an http:// or https:// address.");
            }

            EnsureFolder();

            long available = FreeSpace();
            if (!HasRoom(available, spec))
            {
                throw new ModelRejectedException(
                    "Not enough free space: need " + RequiredFreeBytes(spec) + " bytes, have " + available + ".");
            }

            string part = Path.Combine(Folder, PinnedFileName + ".download");
            long have = resume && File.Exists(part) ? new FileInfo(part).Length : 0;
            if (!resume)
            {
                Delete(part);
                have = 0;
            }

            DownloadsStarted++;
            await FetchAsync(url, part, have, spec, progress, token);

            ModelCheckResult check = Verify(part, spec, enforceHash);
            if (!check.Ok)
            {
                Delete(part);
                throw new ModelRejectedException(check.Detail);
            }

            return Place(part, spec);
        }

        private static async Task FetchAsync(
            Uri url,
            string part,
            long have,
            ModelSpec spec,
            IProgress<ModelProgress>? progress,
            CancellationToken token)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(have, null);
                }

                NetworkSends++;
                using HttpResponseMessage response = await http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have > 0)
                {
                    // The partial file is not a prefix of this resource: restart clean.
                    Delete(part);
                    have = 0;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new ModelRejectedException("HTTP " + (int)response.StatusCode + " from the address you pasted.");
                }

                if (have > 0 && response.StatusCode == HttpStatusCode.OK)
                {
                    // The server ignored the range: start over instead of appending twice.
                    Delete(part);
                    have = 0;
                }

                FileMode mode = have > 0 ? FileMode.Append : FileMode.Create;
                using Stream source = await response.Content.ReadAsStreamAsync(token);
                using var target = new FileStream(part, mode, FileAccess.Write, FileShare.None, Chunk, true);

                byte[] buffer = new byte[Chunk];
                long done = have;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    await target.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;
                    if (spec.Length > 0 && done > spec.Length)
                    {
                        throw new ModelRejectedException("The address returned more bytes than this build has.");
                    }

                    progress?.Report(new ModelProgress { Phase = "download", Done = done, Total = spec.Length });
                }

                await target.FlushAsync(token);
                return;
            }

            throw new ModelRejectedException("The server kept refusing the resume; start the download again.");
        }

        /// <summary>Every .gguf in models, in a fixed order: name, then length.</summary>
        public static IReadOnlyList<ModelFileInfo> List()
        {
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var files = new List<ModelFileInfo>();
                foreach (string folder in new[] { Folder, BundledFolder })
                {
                    if (!Directory.Exists(folder))
                    {
                        continue;
                    }

                    foreach (string path in Directory.EnumerateFiles(folder, "*.gguf", SearchOption.TopDirectoryOnly))
                    {
                        string full = Path.GetFullPath(path);
                        if (!seen.Add(full))
                        {
                            continue;
                        }

                        files.Add(new ModelFileInfo
                        {
                            Path = full,
                            Length = new FileInfo(full).Length,
                            IsPinned = string.Equals(
                                Path.GetFileName(full), PinnedFileName, StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }

                return files
                    .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(file => file.Length)
                    .ToList();
            }
            catch (Exception)
            {
                return Array.Empty<ModelFileInfo>();
            }
        }

        /// <summary>
        /// The file the assistant runs when the owner presses the button: the pinned build
        /// when it is there, otherwise the first file by name. Never "the biggest one".
        /// </summary>
        public static ModelFileInfo? Select()
        {
            IReadOnlyList<ModelFileInfo> files = List();
            if (files.Count == 0)
            {
                return null;
            }

            return files.FirstOrDefault(file => file.IsPinned && file.Length == PinnedLength)
                   ?? files.FirstOrDefault(file => file.IsPinned)
                   ?? files[0];
        }

        /// <summary>The text the window shows about where the model comes from.</summary>
        public static string OriginNote(ModelSpec spec)
        {
            string license = spec.License.Length > 0
                ? spec.License
                : "License: whatever the source you got it from states. The app does not ship or relicense it.";
            return spec.Origin + " " + license + " Expected SHA-256: " + spec.Sha256 + ".";
        }

        private static ModelFileInfo Place(string temp, ModelSpec spec)
        {
            string final = Path.Combine(Folder, PinnedFileName);
            if (File.Exists(final))
            {
                Delete(final);
            }

            File.Move(temp, final);
            return new ModelFileInfo { Path = final, Length = new FileInfo(final).Length, IsPinned = true };
        }

        private static void EnsureFolder()
        {
            if (!Directory.Exists(Folder))
            {
                Directory.CreateDirectory(Folder);
            }
        }

        private static long FreeSpace()
        {
            try
            {
                string root = Path.GetPathRoot(Folder) ?? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static string HashFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Chunk);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }

        private static void Delete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // Best effort: a locked partial file is reported by the next Verify, not hidden.
            }
        }
    }
}
