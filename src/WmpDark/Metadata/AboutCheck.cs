using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WmpDark.Metadata
{
    /// <summary>
    /// The identity gate's headless check. It reads the same facts the About dialog shows
    /// (<see cref="AppIdentity"/>), asks the assembly for its own version and icon frames,
    /// and renders the dialog to a PNG without ever creating an HWND.
    /// </summary>
    internal static class AboutCheck
    {
        public static int Run(string reportPath, string? pngPath)
        {
            var window = new AboutWindow();
            IReadOnlyList<int> frames = AppIdentity.IconFrames();
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(typeof(AboutCheck).Assembly.Location);

            int pngBytes = 0;
            string? renderError = null;

            try
            {
                pngBytes = Render(window, pngPath);
            }
            catch (Exception ex)
            {
                renderError = ex.GetType().Name + ": " + ex.Message;
            }

            bool pass = frames.Count > 0
                        && !string.IsNullOrWhiteSpace(AppIdentity.Version)
                        && !string.IsNullOrWhiteSpace(AppIdentity.Product)
                        && !string.IsNullOrWhiteSpace(AppIdentity.License)
                        && !string.IsNullOrWhiteSpace(AppIdentity.DataPath);

            var report = new
            {
                pass,
                verdict = pass ? "VERDICT: PASS  about" : "VERDICT: FAIL  about",
                product = AppIdentity.Product,
                company = AppIdentity.Company,
                copyright = AppIdentity.Copyright,
                version = AppIdentity.Version,
                assembly_version = AppIdentity.AssemblyVersion,
                file_version = info.FileVersion,
                product_version = info.ProductVersion,
                data_path = AppIdentity.DataPath,
                license = AppIdentity.License,
                feedback = AppIdentity.FeedbackUrl,
                window_icon = AppIdentity.WindowIcon,
                icon_frames = frames,
                png = pngPath ?? string.Empty,
                png_bytes = pngBytes,
                render_error = renderError
            };

            string? folder = Path.GetDirectoryName(Path.GetFullPath(reportPath));
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(
                reportPath,
                JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

            window.Close();
            return 0;
        }

        /// <summary>
        /// Renders the dialog's content off screen. A shown window needs an HWND and the
        /// desktop's message queue; the content is measured, arranged and rendered instead.
        /// </summary>
        private static int Render(Window window, string? pngPath)
        {
            if (string.IsNullOrWhiteSpace(pngPath) || window.Content is not FrameworkElement content)
            {
                return 0;
            }

            string full = Path.GetFullPath(pngPath);
            string? folder = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            int width = (int)Math.Max(double.IsNaN(window.Width) ? 560 : window.Width, 1);
            int height = (int)Math.Max(double.IsNaN(window.Height) ? 430 : window.Height, 1);

            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (FileStream stream = File.Create(full))
            {
                encoder.Save(stream);
            }

            return (int)new FileInfo(full).Length;
        }
    }
}
