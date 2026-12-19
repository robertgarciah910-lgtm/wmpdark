using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Evidence for the facet in the review window (<c>--facetui &lt;report&gt; [--png &lt;file&gt;]</c>):
    /// it builds the window with two deterministic candidates and no network — one with a real
    /// label the table knows, one with the generic <c>Not On Label</c> marker — and asserts the
    /// row line and the <c>Facet: …</c> detail line. The expected facet is read from
    /// <c>facet.csv</c>, not typed here, and a label the table does not know has to stay
    /// "sin determinar" instead of throwing. The window is rendered to a PNG.
    /// </summary>
    internal static class FacetUiCheck
    {
        private const string RealLabel = "CanZion";
        private const string GenericLabel = "Not On Label";
        private const string UnknownLabel = "Sello Inexistente Zeta";

        public static int Run(string reportPath, string? pngPath)
        {
            var checks = new List<Row>();
            var rows = new List<string>();
            string realDetail = string.Empty;
            string genericDetail = string.Empty;
            string unknownDetail = string.Empty;
            string? expected = FacetFromTable("canzion");
            int pngBytes = 0;

            // Search mode: nothing here needs the network, and the window must behave the same
            // way a search-only owner sees it.
            MetadataReviewWindow window;
            using (MetadataMode.Scope(MetadataMode.Search))
            {
                window = new MetadataReviewWindow(SettingsStore.Current, null);
            }

            try
            {
                checks.Add(new Row(
                    "the facet table is the one beside the executable",
                    File.Exists(FacetRules.FilePath) && FacetRules.RuleCount >= 40,
                    FacetRules.RuleCount + " rules from " + FacetRules.FilePath));

                checks.Add(new Row(
                    "the CanZion row is in facet.csv",
                    !string.IsNullOrWhiteSpace(expected),
                    "canzion -> " + (expected ?? "(missing)")));

                window.ShowCandidatesForCheck(new[]
                {
                    Candidate("Discogs", RealLabel),
                    Candidate("Discogs", GenericLabel),
                    Candidate("Discogs", UnknownLabel)
                });

                rows = window.CandidateRowsForCheck.ToList();
                realDetail = window.DetailTextForCheck;

                checks.Add(new Row(
                    "the candidate list holds the three deterministic rows",
                    rows.Count == 3,
                    rows.Count + " rows, no network"));

                string realRow = rows.Count > 0 ? rows[0] : string.Empty;
                checks.Add(new Row(
                    "the row shows the label and the facet from facet.csv",
                    realRow.Contains(RealLabel, StringComparison.Ordinal)
                    && expected is not null
                    && realRow.Contains(expected, StringComparison.Ordinal),
                    realRow));

                checks.Add(new Row(
                    "the detail shows Facet: " + (expected ?? "(missing)"),
                    expected is not null
                    && realDetail.Contains("Facet: " + expected, StringComparison.Ordinal),
                    realDetail.Replace(Environment.NewLine, " | ")));

                window.SelectCandidateForCheck(1);
                genericDetail = window.DetailTextForCheck;

                string genericRow = rows.Count > 1 ? rows[1] : string.Empty;
                checks.Add(new Row(
                    "Not On Label stays sin determinar in the row",
                    genericRow.Contains(GenericLabel, StringComparison.Ordinal)
                    && genericRow.Contains(FacetRules.Undetermined, StringComparison.Ordinal)
                    && (expected is null || !genericRow.Contains(expected, StringComparison.Ordinal)),
                    genericRow));

                checks.Add(new Row(
                    "Not On Label stays sin determinar in the detail",
                    genericDetail.Contains(
                        "Facet: " + FacetRules.Undetermined, StringComparison.Ordinal),
                    genericDetail.Replace(Environment.NewLine, " | ")));

                string unknownFacet;
                bool noThrow = true;

                try
                {
                    unknownFacet = FacetRules.Resolve(UnknownLabel);
                }
                catch (Exception ex)
                {
                    unknownFacet = string.Empty;
                    noThrow = false;
                    checks.Add(new Row(
                        "an unknown label never throws",
                        false,
                        ex.GetType().Name + ": " + ex.Message));
                }

                window.SelectCandidateForCheck(2);
                unknownDetail = window.DetailTextForCheck;

                string unknownRow = rows.Count > 2 ? rows[2] : string.Empty;
                checks.Add(new Row(
                    "an unknown label is sin determinar, no exception",
                    noThrow
                    && unknownFacet == FacetRules.Undetermined
                    && unknownRow.Contains(FacetRules.Undetermined, StringComparison.Ordinal)
                    && unknownDetail.Contains(
                        "Facet: " + FacetRules.Undetermined, StringComparison.Ordinal),
                    "resolve=" + unknownFacet + "  row=" + unknownRow));

                // Back to the real facet for the PNG, so the artifact shows both lines of a
                // row the table knows rather than the unknown-label negative.
                window.SelectCandidateForCheck(0);
                window.UpdateLayout();

                if (string.IsNullOrWhiteSpace(pngPath))
                {
                    checks.Add(new Row("the window rendered to a PNG", false, "no --png path given"));
                }
                else
                {
                    string full = Path.GetFullPath(pngPath);
                    string? folder = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }

                    // The window is never shown: a shown window needs an HWND and the
                    // desktop's message queue, and that path failed with "not enough quota".
                    // Its content holds the whole card wall, title bar included, so the
                    // content is measured and arranged on its own and rendered.
                    if (window.Content is not FrameworkElement content)
                    {
                        checks.Add(new Row(
                            "the window rendered to a PNG",
                            false,
                            "the window has no content to render"));
                    }
                    else
                    {
                        int width = (int)Math.Max(double.IsNaN(window.Width) ? 980 : window.Width, 1);
                        int height = (int)Math.Max(double.IsNaN(window.Height) ? 800 : window.Height, 1);

                        content.Measure(new Size(width, height));
                        content.Arrange(new Rect(0, 0, width, height));
                        content.UpdateLayout();

                        var bitmap = new RenderTargetBitmap(
                            width, height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(content);

                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));

                        using (FileStream stream = File.Create(full))
                        {
                            encoder.Save(stream);
                        }

                        pngBytes = (int)new FileInfo(full).Length;
                        checks.Add(new Row(
                            "the window rendered to a PNG",
                            pngBytes > 1000,
                            full + "  " + pngBytes + " bytes  " + width + "x" + height));
                    }
                }
            }
            catch (Exception ex)
            {
                checks.Add(new Row(
                    "the review window showed the facet",
                    false,
                    ex.GetType().Name + ": " + ex.Message));
            }
            finally
            {
                // No HWND was created, so Close only drops the tree; it never touches the
                // message queue that failed today.
                window.Close();
            }

            bool pass = checks.Count > 0 && checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);
            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL")
                             + "  " + passed + "/" + checks.Count + " checks"
                             + " | facet " + (expected ?? "(missing)")
                             + " | " + GenericLabel + " -> " + FacetRules.Undetermined;

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["table"] = FacetRules.FilePath,
                ["rules"] = FacetRules.RuleCount,
                ["expected_from_csv"] = expected ?? string.Empty,
                ["rows"] = rows,
                ["real"] = new Dictionary<string, object>
                {
                    ["label"] = RealLabel,
                    ["detail"] = realDetail
                },
                ["generic"] = new Dictionary<string, object>
                {
                    ["label"] = GenericLabel,
                    ["detail"] = genericDetail
                },
                ["unknown"] = new Dictionary<string, object>
                {
                    ["label"] = UnknownLabel,
                    ["detail"] = unknownDetail
                },
                ["png"] = string.IsNullOrWhiteSpace(pngPath) ? string.Empty : Path.GetFullPath(pngPath),
                ["png_bytes"] = pngBytes,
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

        /// <summary>A candidate the window would show, built without any request.</summary>
        private static ResolvedCandidate Candidate(string provider, string label)
        {
            var candidate = new ResolvedCandidate
            {
                Candidate = new TagCandidate
                {
                    Provider = provider,
                    Artist = "Marcos Witt",
                    Album = "25 Concierto Conmemorativo",
                    Title = "Es por Ti",
                    Label = label,
                    Url = "https://example.invalid/release/0"
                },
                AlbumMatch = 1.0,
                TrackConfirmed = true,
                Rank = 4.0
            };

            // The resolver fills the facet the same way; a window built without a search has
            // to do it through the table too, never guess it.
            candidate.Candidate.Facet = FacetRules.Resolve(label);
            return candidate;
        }

        /// <summary>The facet cell of one row in facet.csv, so the check reads the table.</summary>
        private static string? FacetFromTable(string pattern)
        {
            try
            {
                if (!File.Exists(FacetRules.FilePath))
                {
                    return null;
                }

                foreach (string line in File.ReadAllLines(FacetRules.FilePath))
                {
                    string row = line.Trim();
                    if (row.Length == 0 || row.StartsWith("#", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string[] cells = row.Split(';');
                    if (cells.Length >= 2
                        && string.Equals(cells[0].Trim(), pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        return cells[1].Trim();
                    }
                }
            }
            catch (Exception)
            {
                // The check reports the missing row instead of throwing.
            }

            return null;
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
