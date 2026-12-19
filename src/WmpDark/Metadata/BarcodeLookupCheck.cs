using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WmpDark.Metadata
{
    /// <summary>
    /// End-to-end evidence for the bar code search (<c>--barcodelookup &lt;report&gt;
    /// --barcode &lt;digits&gt; [--png &lt;file&gt;]</c>): it builds the real review window,
    /// types the code into the field, runs the same method the button runs, waits for the
    /// cover, and renders the window to a PNG. The lookup is live: the profile's Discogs
    /// token and the real sources are used, because the point is to see what the owner sees.
    ///
    /// The window is never shown: a shown window needs an HWND, and this desktop refuses
    /// the window messages. It is measured and arranged instead, which gives the same rows
    /// and the same picture.
    /// </summary>
    internal static class BarcodeLookupCheck
    {
        public static async Task<int> RunAsync(string reportPath, string? pngPath, string barcode)
        {
            var checks = new List<Row>();
            var rows = new List<Dictionary<string, object>>();
            var notes = new List<string>();
            string status = string.Empty;
            string detail = string.Empty;
            bool coverLoaded = false;
            string coverUrl = string.Empty;
            int pngBytes = 0;
            string mode = MetadataMode.Current;

            // The saved profile keeps the mode off; the search is exercised in the mode the
            // owner would pick to use this feature, and the report says so.
            using (MetadataMode.Scope(MetadataMode.Search))
            {
                var window = new MetadataReviewWindow(SettingsStore.Current, null);

                checks.Add(new Row(
                    "the review window is built without showing",
                    window.Content is not null,
                    "title=" + window.Title + " saved mode=" + mode));

                checks.Add(new Row(
                    "the bar code button is usable in search mode",
                    window.BarcodeButtonEnabledForCheck,
                    "enabled=" + window.BarcodeButtonEnabledForCheck));

                window.SetBarcodeForCheck(barcode);

                // The button handler, not a copy of it.
                status = await window.LookupBarcodeAsync();

                IReadOnlyList<string> candidateRows = window.CandidateRowsForCheck;

                await window.CoverTaskForCheck;
                coverLoaded = window.CoverLoadedForCheck;
                coverUrl = window.CoverUrlForCheck;
                detail = window.DetailTextForCheck;

                checks.Add(new Row(
                    "the lookup returned at least one release",
                    candidateRows.Count > 0,
                    candidateRows.Count + " row(s)  ·  " + status));

                foreach (string row in candidateRows.Take(3))
                {
                    notes.Add(row);
                }

                checks.Add(new Row(
                    "the first row names the source, label and facet",
                    candidateRows.Count > 0
                    && candidateRows[0].Contains("  ·  ", StringComparison.Ordinal),
                    candidateRows.FirstOrDefault() ?? "(no row)"));

                if (candidateRows.Count > 0)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        ["row"] = candidateRows[0],
                        ["detail"] = detail,
                        ["cover_url"] = coverUrl,
                        ["cover_loaded"] = coverLoaded
                    });
                }

                checks.Add(new Row(
                    "the cover of the selected release decoded into the frame",
                    coverLoaded,
                    coverLoaded
                        ? "picture shown from " + coverUrl
                        : (coverUrl.Length == 0
                            ? "the release carries no cover URL"
                            : "no picture: " + coverUrl)));

                if (string.IsNullOrWhiteSpace(pngPath))
                {
                    checks.Add(new Row("the window rendered to a PNG", false, "no --png path given"));
                }
                else
                {
                    (int width, int height) = Layout(window);

                    if (window.Content is not FrameworkElement content)
                    {
                        checks.Add(new Row("the window rendered to a PNG", false, "no content"));
                    }
                    else
                    {
                        content.Measure(new Size(width, height));
                        content.Arrange(new Rect(0, 0, width, height));
                        content.UpdateLayout();

                        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(content);

                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));

                        string full = Path.GetFullPath(pngPath);
                        string? folder = Path.GetDirectoryName(full);
                        if (!string.IsNullOrEmpty(folder))
                        {
                            Directory.CreateDirectory(folder);
                        }

                        using (FileStream stream = File.Create(full))
                        {
                            encoder.Save(stream);
                        }

                        pngBytes = (int)new FileInfo(full).Length;

                        checks.Add(new Row(
                            "the window rendered to a PNG",
                            pngBytes > 10000,
                            full + "  " + pngBytes + " bytes  " + width + "x" + height));
                    }
                }
            }

            var report = new Dictionary<string, object>
            {
                ["stamp"] = DateTime.Now.ToString("s"),
                ["barcode"] = barcode,
                ["saved_mode"] = mode,
                ["status"] = status,
                ["detail"] = detail,
                ["cover_url"] = coverUrl,
                ["cover_loaded"] = coverLoaded,
                ["rows"] = notes,
                ["png_bytes"] = pngBytes,
                ["candidates"] = rows,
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
                string? dir = Path.GetDirectoryName(Path.GetFullPath(reportPath));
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

            foreach (string row in notes)
            {
                Console.WriteLine("[ROW]  " + row);
            }

            return pass ? 0 : 1;
        }

        /// <summary>The size the window would take, taken from its own settings.</summary>
        private static (int Width, int Height) Layout(MetadataReviewWindow window)
        {
            var content = (FrameworkElement)window.Content;
            double width = double.IsNaN(content.Width) ? window.Width : content.Width;
            double height = double.IsNaN(content.Height) ? window.Height : content.Height;

            if (double.IsNaN(width) || width <= 0)
            {
                width = 980;
            }

            if (double.IsNaN(height) || height <= 0)
            {
                height = 800;
            }

            return ((int)width, (int)height);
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
