using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Evidence for the card, not just the engine (<c>--abui &lt;report&gt; --png &lt;file&gt;</c>):
    /// it builds the review window, loads the fixture into both selectors, runs the same
    /// method the Compare button runs, waits for the result and asserts the line it shows.
    /// The window is rendered to a PNG so the text is on record, and a missing file is
    /// compared too, to prove the card shows a message instead of throwing. Nothing is
    /// shown: the content is measured and arranged, so the check never creates an HWND.
    /// </summary>
    internal static class AbUiCheck
    {
        public static async Task<int> RunAsync(
            string reportPath,
            string? pngPath,
            string? fileA,
            string? fileB)
        {
            var checks = new List<Row>();
            string text = string.Empty;
            string missingText = string.Empty;
            int pngBytes = 0;
            var disabled = new Dictionary<string, object>();

            // Search mode on purpose: the two secondary buttons are the only ones disabled,
            // which is exactly the state the dark-theme defect was found in, and the Compare
            // card still works because it is local.
            MetadataReviewWindow window;
            using (MetadataMode.Scope(MetadataMode.Search))
            {
                window = new MetadataReviewWindow(SettingsStore.Current, null);
            }

            try
            {
                // Never shown: a shown window needs an HWND, and this desktop refused the
                // window messages with Win32 1816. Measuring and arranging the content
                // gives the same row, the same button widths and the same PNG.
                (int width, int height) = Layout(window);

                checks.Add(new Row(
                    "the review window is built and laid out without showing",
                    window.Content is not null,
                    "title=" + window.Title + " size=" + width + "x" + height));

                window.SetAbFilesForCheck(fileA ?? string.Empty, fileB ?? string.Empty);
                (string loadedA, string loadedB) = window.AbFilesForCheck;

                checks.Add(new Row(
                    "both selectors hold the fixture paths",
                    string.Equals(loadedA, fileA, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(loadedB, fileB, StringComparison.OrdinalIgnoreCase)
                    && loadedA.Length > 0 && loadedB.Length > 0,
                    "A=" + loadedA + "  B=" + loadedB));

                text = await window.CompareCoreAsync();

                string similarity = AbGolden.Trim20Similarity.ToString("0.000");
                string offset = AbGolden.Trim20Offset.ToString("0.0");

                checks.Add(new Row(
                    "the visible line carries the golden similarity " + similarity,
                    text.Contains("Similarity " + similarity, StringComparison.Ordinal),
                    text.Replace(Environment.NewLine, " | ")));

                checks.Add(new Row(
                    "the visible line says Same recording (probable): Yes",
                    text.Contains("Same recording (probable): Yes", StringComparison.Ordinal),
                    text.Contains("Same recording (probable): Yes", StringComparison.Ordinal)
                        ? "found"
                        : "not found"));

                checks.Add(new Row(
                    "the visible line carries the golden offset " + offset + " s",
                    text.Contains("offset " + offset + " s", StringComparison.Ordinal),
                    text.Contains("offset " + offset + " s", StringComparison.Ordinal)
                        ? "found"
                        : "not found"));

                checks.Add(new Row(
                    "the Compare button is usable again",
                    window.AbButtonEnabledForCheck,
                    "enabled=" + window.AbButtonEnabledForCheck));

                Layout(window);

                checks.Add(Readable(
                    "Open source page",
                    window.OpenSourceButtonForCheck,
                    rows: disabled));

                checks.Add(Readable(
                    "Verify on YouTube",
                    window.YoutubeButtonForCheck,
                    rows: disabled));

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

                    (width, height) = Layout(window);

                    if (window.Content is not FrameworkElement content)
                    {
                        checks.Add(new Row(
                            "the window rendered to a PNG",
                            false,
                            "the window has no content to render"));
                    }
                    else
                    {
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

                // Same card, a file that is not there: a message, not an exception.
                window.SetAbFilesForCheck(
                    fileA ?? string.Empty,
                    Path.Combine(Path.GetTempPath(), "wmpdark-no-such-file.wav"));

                missingText = await window.CompareCoreAsync();

                checks.Add(new Row(
                    "missing file: the window shows the message, no crash",
                    missingText.Contains("No comparison", StringComparison.Ordinal)
                    && missingText.Contains("audio file not found", StringComparison.Ordinal),
                    missingText));
            }
            catch (Exception ex)
            {
                checks.Add(new Row("the review window ran the comparison", false, ex.GetType().Name + ": " + ex.Message));
            }
            finally
            {
                window.Close();
            }

            bool pass = checks.Count > 0 && checks.All(check => check.Pass);
            int passed = checks.Count(check => check.Pass);
            string verdict = "VERDICT: " + (pass ? "PASS" : "FAIL") + "  " + passed + "/" + checks.Count + " checks";

            var report = new Dictionary<string, object>
            {
                ["verdict"] = verdict,
                ["pass"] = pass,
                ["stamp"] = DateTime.Now.ToString("s"),
                ["text"] = text,
                ["missing_text"] = missingText,
                ["png"] = string.IsNullOrWhiteSpace(pngPath) ? string.Empty : Path.GetFullPath(pngPath),
                ["png_bytes"] = pngBytes,
                ["disabled_buttons"] = disabled,
                ["golden"] = new Dictionary<string, object>
                {
                    ["tolerance"] = AbGolden.Tolerance,
                    ["trim20_similarity"] = AbGolden.Trim20Similarity,
                    ["trim20_offset"] = AbGolden.Trim20Offset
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
        /// Lays the card wall out without an HWND: the window's content is measured and
        /// arranged at the window's design size, so the same widths and text positions are
        /// available to the checks and to the PNG.
        /// </summary>
        private static (int Width, int Height) Layout(MetadataReviewWindow window)
        {
            int width = (int)Math.Max(double.IsNaN(window.Width) ? 980 : window.Width, 1);
            int height = (int)Math.Max(double.IsNaN(window.Height) ? 800 : window.Height, 1);

            if (window.Content is FrameworkElement content)
            {
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
            }

            return (width, height);
        }

        /// <summary>
        /// A disabled secondary button is only "readable" if it is still the same label, drawn
        /// on the surface colour, in the dimmed text colour, at 4.5:1 or better. The white
        /// rectangle the screenshot showed had none of that.
        /// </summary>
        private static Row Readable(string key, Button button, Dictionary<string, object> rows)
        {
            string expected = Loc.T(key);
            string actual = button.Content?.ToString() ?? string.Empty;
            double contrast = Contrast(button.Foreground, button.Background);

            rows[key] = new Dictionary<string, object>
            {
                ["text"] = actual,
                ["enabled"] = button.IsEnabled,
                ["foreground"] = Colour(button.Foreground),
                ["background"] = Colour(button.Background),
                ["contrast"] = Math.Round(contrast, 2),
                ["width"] = Math.Round(button.ActualWidth, 1)
            };

            bool pass = !button.IsEnabled
                        && actual.Length > 0
                        && string.Equals(actual, expected, StringComparison.Ordinal)
                        && contrast >= 4.5
                        && button.ActualWidth > 0;

            return new Row(
                "disabled \"" + expected + "\" stays readable",
                pass,
                "text=\"" + actual + "\" enabled=" + button.IsEnabled
                + " fg=" + Colour(button.Foreground) + " bg=" + Colour(button.Background)
                + " contrast=" + contrast.ToString("0.0") + ":1"
                + " width=" + (int)button.ActualWidth);
        }

        private static double Contrast(Brush foreground, Brush background)
        {
            if (foreground is not SolidColorBrush fg || background is not SolidColorBrush bg)
            {
                return 0;
            }

            double first = Luminance(fg.Color);
            double second = Luminance(bg.Color);
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }

        private static double Luminance(Color colour)
        {
            static double Channel(byte value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(colour.R) + 0.7152 * Channel(colour.G) + 0.0722 * Channel(colour.B);
        }

        private static string Colour(Brush brush)
        {
            return brush is SolidColorBrush solid ? solid.Color.ToString() : brush.ToString();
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
