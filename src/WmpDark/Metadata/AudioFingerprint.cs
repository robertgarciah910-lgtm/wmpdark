using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>Result of comparing two files by Chromaprint fingerprint.</summary>
    public sealed class FingerprintComparison
    {
        public bool Available { get; set; }

        public string Reason { get; set; } = string.Empty;

        public double Similarity { get; set; }

        public bool Same { get; set; }

        public int Offset { get; set; }

        public double OffsetSeconds { get; set; }

        public double DurationA { get; set; }

        public double DurationB { get; set; }

        public int FramesA { get; set; }

        public int FramesB { get; set; }
    }

    /// <summary>
    /// Compares two local files with Chromaprint. No network, no AcoustID key: this is the
    /// "is my rip the same recording as this file?" check. The first 120 seconds are
    /// fingerprinted and the best alignment inside +/-90 seconds is scored, so a different
    /// intro or a trimmed start does not spoil the comparison.
    /// </summary>
    internal static class AudioFingerprint
    {
        public const double Threshold = 0.35;

        /// <summary>Chromaprint emits about 7.9 sub-fingerprints per second.</summary>
        public const double FramesPerSecond = 7.9;

        /// <summary>Two frames agree when at most this many bits differ.</summary>
        public const int MaxBits = 2;

        /// <summary>The alignment search covers ±this many seconds.</summary>
        public const int WindowSeconds = 90;

        public static string? FindFpcalc()
        {
            return AcoustIdProvider.FindFpcalc();
        }

        public static async Task<FingerprintComparison> CompareAsync(
            string? pathA,
            string? pathB,
            CancellationToken token)
        {
            var result = new FingerprintComparison();

            if (string.IsNullOrWhiteSpace(pathA) || !File.Exists(pathA)
                || string.IsNullOrWhiteSpace(pathB) || !File.Exists(pathB))
            {
                result.Reason = "audio file not found";
                return result;
            }

            (uint[] framesA, double durationA, string errorA) = await ReadRawAsync(pathA, token);
            (uint[] framesB, double durationB, string errorB) = await ReadRawAsync(pathB, token);

            if (framesA.Length == 0 || framesB.Length == 0)
            {
                result.Reason = errorA.Length > 0 ? errorA : errorB;
                if (result.Reason.Length == 0)
                {
                    result.Reason = "fpcalc returned no fingerprint";
                }

                return result;
            }

            int maxOffset = Math.Max(1, (int)Math.Round(WindowSeconds * FramesPerSecond));
            double best = 0;
            int bestOffset = 0;

            // Small offsets first: normally the two files line up from the start, so the
            // search can stop early instead of walking the whole window.
            foreach (int offset in Enumerable.Range(-maxOffset, maxOffset * 2 + 1).OrderBy(Math.Abs))
            {
                token.ThrowIfCancellationRequested();

                int startA = offset > 0 ? offset : 0;
                int startB = offset < 0 ? -offset : 0;
                int count = Math.Min(framesA.Length - startA, framesB.Length - startB);
                if (count < 20)
                {
                    continue;
                }

                int good = 0;
                for (int i = 0; i < count; i++)
                {
                    if (PopCount(framesA[startA + i] ^ framesB[startB + i]) <= MaxBits)
                    {
                        good++;
                    }
                }

                double score = (double)good / count;
                if (score > best)
                {
                    best = score;
                    bestOffset = offset;

                    if (best >= 0.95)
                    {
                        break;
                    }
                }
            }

            result.Available = true;
            result.Similarity = Math.Round(best, 3);
            result.Offset = bestOffset;
            result.OffsetSeconds = Math.Round(bestOffset / FramesPerSecond, 1);
            result.Same = best >= Threshold;
            result.DurationA = durationA;
            result.DurationB = durationB;
            result.FramesA = framesA.Length;
            result.FramesB = framesB.Length;
            return result;
        }

        /// <summary>Runs <c>fpcalc -json -raw -length 120</c> and reads the frame integers.</summary>
        public static async Task<(uint[] Frames, double Duration, string Error)> ReadRawAsync(
            string path,
            CancellationToken token)
        {
            string? fpcalc = FindFpcalc();
            if (fpcalc is null)
            {
                return (Array.Empty<uint>(), 0, "fpcalc.exe not found");
            }

            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = fpcalc,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                start.ArgumentList.Add("-json");
                start.ArgumentList.Add("-raw");
                start.ArgumentList.Add("-length");
                start.ArgumentList.Add("120");
                start.ArgumentList.Add(path);

                using Process process = Process.Start(start)!;
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();

                await process.WaitForExitAsync(token);

                string output = await stdout;
                string error = await stderr;

                if (output.Length == 0)
                {
                    return (Array.Empty<uint>(), 0,
                        "fpcalc failed: " + error.Trim());
                }

                using JsonDocument document = JsonDocument.Parse(output);
                JsonElement root = document.RootElement;

                double duration = 0;
                if (root.TryGetProperty("duration", out JsonElement durationElement)
                    && durationElement.ValueKind == JsonValueKind.Number)
                {
                    duration = durationElement.GetDouble();
                }

                var frames = new List<uint>();
                if (root.TryGetProperty("fingerprint", out JsonElement fingerprint)
                    && fingerprint.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in fingerprint.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out uint value))
                        {
                            frames.Add(value);
                        }
                    }
                }

                return (frames.ToArray(), duration,
                    frames.Count > 0 ? string.Empty : "fpcalc returned no fingerprint");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (Array.Empty<uint>(), 0, "fpcalc failed: " + ex.Message);
            }
        }

        private static int PopCount(uint value)
        {
            int count = 0;
            while (value != 0)
            {
                value &= value - 1;
                count++;
            }

            return count;
        }
    }
}
