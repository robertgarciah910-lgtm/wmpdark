using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Headless proof for the local A/B comparison (<c>--abtest</c>): the same file scores
    /// 1.0, a copy trimmed 20 s keeps a score clearly above the 0.35 threshold with a ~20 s
    /// offset, a different track scores 0.0, and none of it needs the network or an
    /// AcoustID key. It runs with the metadata mode off on purpose: the comparison is
    /// local and must work there.
    /// </summary>
    internal static class AbCheck
    {
        public static async Task<int> RunAsync(
            string reportPath,
            string? same,
            string? trim20,
            string? trim45,
            string? different)
        {
            var checks = new List<Row>();
            var rows = new Dictionary<string, object>();

            string? fpcalc = AudioFingerprint.FindFpcalc();
            bool beside = fpcalc is not null
                          && string.Equals(
                              Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(fpcalc) ?? string.Empty),
                              Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                              StringComparison.OrdinalIgnoreCase);

            checks.Add(new Row(
                "fpcalc beside the app",
                beside,
                fpcalc ?? "not found"));

            checks.Add(new Row(
                "threshold is 0.35 and the window is ±90 s",
                Math.Abs(AudioFingerprint.Threshold - 0.35) < 0.0001
                && AudioFingerprint.WindowSeconds == 90
                && Math.Abs(AudioFingerprint.FramesPerSecond - 7.9) < 0.0001
                && AudioFingerprint.MaxBits == 2,
                "threshold=" + AudioFingerprint.Threshold
                + " window=" + AudioFingerprint.WindowSeconds + "s"
                + " fps=" + AudioFingerprint.FramesPerSecond
                + " maxBits=" + AudioFingerprint.MaxBits));

            // off, no AcoustID key: the comparison must still work and touch no network.
            MetadataHttp.ResetProbe();
            FingerprintComparison? sameResult = null;
            FingerprintComparison? trim20Result = null;
            FingerprintComparison? trim45Result = null;
            FingerprintComparison? otherResult = null;
            FingerprintComparison? missingResult = null;

            using (MetadataMode.Scope(MetadataMode.Off))
            {
                sameResult = await CompareAsync(same, same);
                trim20Result = await CompareAsync(same, trim20);
                trim45Result = await CompareAsync(same, trim45);
                otherResult = await CompareAsync(same, different);
                missingResult = await CompareAsync(same, Path.Combine(Path.GetTempPath(), "wmpdark-no-such-file.wav"));
            }

            checks.Add(new Row(
                "off mode, no key: local comparison only",
                MetadataHttp.Attempts == 0 && MetadataHttp.Sent == 0,
                "attempts=" + MetadataHttp.Attempts + " sent=" + MetadataHttp.Sent
                + " mode=" + MetadataMode.Current));

            AddComparison(
                checks,
                rows,
                "same file",
                sameResult,
                result => result is not null
                          && result.Available
                          && result.Same
                          && Math.Abs(result.Similarity - AbGolden.SameSimilarity) <= AbGolden.Tolerance
                          && Math.Abs(result.OffsetSeconds) <= 0.5,
                "golden " + AbGolden.SameSimilarity.ToString("0.000") + " ±"
                + AbGolden.Tolerance.ToString("0.000") + ", offset 0.0");

            AddComparison(
                checks,
                rows,
                "20 s trimmed copy",
                trim20Result,
                result => result is not null
                          && result.Available
                          && result.Same
                          && Math.Abs(result.Similarity - AbGolden.Trim20Similarity) <= AbGolden.Tolerance
                          && Math.Abs(result.OffsetSeconds - AbGolden.Trim20Offset) <= 0.05,
                "golden " + AbGolden.Trim20Similarity.ToString("0.000") + " ±"
                + AbGolden.Tolerance.ToString("0.000") + ", offset "
                + AbGolden.Trim20Offset.ToString("0.0") + " s");

            AddComparison(
                checks,
                rows,
                "45 s trimmed copy",
                trim45Result,
                result => result is not null
                          && result.Available
                          && result.Same
                          && Math.Abs(result.Similarity - AbGolden.Trim45Similarity) <= AbGolden.Tolerance
                          && Math.Abs(result.OffsetSeconds - AbGolden.Trim45Offset) <= 0.05,
                "golden " + AbGolden.Trim45Similarity.ToString("0.000") + " ±"
                + AbGolden.Tolerance.ToString("0.000") + ", offset "
                + AbGolden.Trim45Offset.ToString("0.0") + " s");

            AddComparison(
                checks,
                rows,
                "different track",
                otherResult,
                result => result is not null
                          && result.Available
                          && !result.Same
                          && Math.Abs(result.Similarity - AbGolden.DifferentSimilarity) <= AbGolden.Tolerance,
                "golden " + AbGolden.DifferentSimilarity.ToString("0.000") + " ±"
                + AbGolden.Tolerance.ToString("0.000") + ", not the same recording");

            checks.Add(new Row(
                "missing file: clear message, no crash",
                missingResult is not null
                && !missingResult.Available
                && missingResult.Reason.Length > 0,
                missingResult is null ? "(no result)" : missingResult.Reason));

            bool pass = checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);
            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL") + "  " + passed + "/" + checks.Count + " checks";

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["audio"] = rows,
                ["golden"] = new Dictionary<string, object>
                {
                    ["tolerance"] = AbGolden.Tolerance,
                    ["same_similarity"] = AbGolden.SameSimilarity,
                    ["trim20_similarity"] = AbGolden.Trim20Similarity,
                    ["trim20_offset"] = AbGolden.Trim20Offset,
                    ["trim45_similarity"] = AbGolden.Trim45Similarity,
                    ["trim45_offset"] = AbGolden.Trim45Offset,
                    ["different_similarity"] = AbGolden.DifferentSimilarity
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

        private static async Task<FingerprintComparison?> CompareAsync(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
            {
                return null;
            }

            return await AudioFingerprint.CompareAsync(first, second, CancellationToken.None);
        }

        private static void AddComparison(
            List<Row> checks,
            Dictionary<string, object> rows,
            string name,
            FingerprintComparison? result,
            Func<FingerprintComparison?, bool> assertion,
            string expectation)
        {
            bool pass = assertion(result);

            rows[name] = result is null
                ? new Dictionary<string, object> { ["available"] = false, ["reason"] = "audio files not provided" }
                : new Dictionary<string, object>
                {
                    ["available"] = result.Available,
                    ["similarity"] = result.Similarity,
                    ["same"] = result.Same,
                    ["offset_seconds"] = result.OffsetSeconds,
                    ["frames_a"] = result.FramesA,
                    ["frames_b"] = result.FramesB,
                    ["reason"] = result.Reason
                };

            string detail = result is null
                ? "audio files not provided"
                : (result.Available
                    ? "similarity " + result.Similarity.ToString("0.000")
                      + ", " + (result.Same ? "same" : "different")
                      + ", offset " + result.OffsetSeconds.ToString("0.0") + " s"
                    : result.Reason);

            checks.Add(new Row(name + " (" + expectation + ")", pass, detail));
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