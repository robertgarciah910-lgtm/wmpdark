using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// The six metadata checks that matter to the acceptance pass. They run before any window
    /// exists: <c>App.OnStartup</c> drops <c>StartupUri</c> for these switches, so the main
    /// window is never created and no HWND is ever posted to. That keeps a desktop that
    /// refuses window messages (Win32 1816, "not enough quota") from turning a headless check
    /// into a crash-log entry, and it renders the review evidence without <c>Show()</c>.
    /// The wrappers keep the exit codes the old <c>MainWindow</c> path used: 1 for a failed
    /// check, 2 when the integration check itself throws.
    /// </summary>
    internal static class HeadlessDiagnostic
    {
        private static readonly string[] Switches =
        {
            "--a6check", "--modetest", "--abtest", "--abui", "--resolvertest", "--facetui",
            "--barcodetest", "--barcodelookup", "--barcode", "--modeltest",
            "--modeltest-ignore-hash", "--about"
        };

        /// <summary>True when the command line asks for one of the window-free metadata checks.</summary>
        public static bool Wants(string[] args)
        {
            foreach (string arg in args)
            {
                foreach (string name in Switches)
                {
                    if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Runs the first check the command line asks for and returns its exit code.</summary>
        public static async Task<int> RunAsync()
        {
            if (!string.IsNullOrEmpty(App.AboutPath))
            {
                return await Wrap(
                    App.AboutPath,
                    () => Task.FromResult(AboutCheck.Run(App.AboutPath, App.AboutPngPath)));
            }

            if (!string.IsNullOrEmpty(App.ModelCheckPath))
            {
                return await Wrap(
                    App.ModelCheckPath,
                    () => ModelCheck.RunAsync(App.ModelCheckPath, App.ModelCheckIgnoreHash));
            }

            if (!string.IsNullOrEmpty(App.AbTestPath))
            {
                return await Wrap(
                    App.AbTestPath,
                    () => AbCheck.RunAsync(
                        App.AbTestPath,
                        App.AudioSamePath,
                        App.AudioTrim20Path,
                        App.AudioTrim45Path,
                        App.AudioDifferentPath));
            }

            if (!string.IsNullOrEmpty(App.AbUiPath))
            {
                return await Wrap(
                    App.AbUiPath,
                    () => AbUiCheck.RunAsync(
                        App.AbUiPath,
                        App.AbUiPngPath,
                        App.AudioSamePath,
                        App.AudioTrim20Path));
            }

            if (!string.IsNullOrEmpty(App.ModeCheckPath))
            {
                return await Wrap(
                    App.ModeCheckPath,
                    () => ModeCheck.RunAsync(App.ModeCheckPath));
            }

            if (!string.IsNullOrEmpty(App.FacetUiPath))
            {
                return await Wrap(
                    App.FacetUiPath,
                    () => Task.FromResult(FacetUiCheck.Run(App.FacetUiPath, App.AbUiPngPath)));
            }

            if (!string.IsNullOrEmpty(App.ResolveCheckPath))
            {
                return await Wrap(
                    App.ResolveCheckPath,
                    () => ResolveCheck.RunAsync(
                        App.ResolveCheckPath,
                        App.IntegrationFixture ?? Path.Combine(
                            AppContext.BaseDirectory, "a6_online_16.json"),
                        App.ResolveRows,
                        App.ResolveNetHost,
                        CancellationToken.None));
            }

            if (!string.IsNullOrEmpty(App.BarcodeCheckPath))
            {
                return await Wrap(
                    App.BarcodeCheckPath,
                    () => BarcodeCheck.RunAsync(App.BarcodeCheckPath, App.IntegrationFixture));
            }

            if (!string.IsNullOrEmpty(App.BarcodeLookupPath))
            {
                return await Wrap(
                    App.BarcodeLookupPath,
                    () => BarcodeLookupCheck.RunAsync(
                        App.BarcodeLookupPath, App.AbUiPngPath, App.BarcodeInput));
            }

            if (!string.IsNullOrEmpty(App.IntegrationCheckPath))
            {
                try
                {
                    return await IntegrationCheck.RunAsync(
                        App.IntegrationCheckPath,
                        App.IntegrationFixture,
                        App.AudioSamePath,
                        App.AudioTrim20Path,
                        App.AudioTrim45Path,
                        App.AudioDifferentPath,
                        App.DiagnosticLimit,
                        CancellationToken.None);
                }
                catch (Exception ex)
                {
                    WriteFailure(App.IntegrationCheckPath, ex);
                    return 2;
                }
            }

            return 1;
        }

        /// <summary>Runs one check and turns an exception into the report the gate expects.</summary>
        private static async Task<int> Wrap(string path, Func<Task<int>> check)
        {
            try
            {
                return await check();
            }
            catch (Exception ex)
            {
                WriteFailure(path, ex);
                return 1;
            }
        }

        private static void WriteFailure(string path, Exception ex)
        {
            try
            {
                File.WriteAllText(
                    path,
                    "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                    JsonSerializer.Serialize(ex.ToString()) + "}");
            }
            catch (Exception)
            {
                // Diagnostics only: the exit code still reports the failure.
            }
        }
    }
}
