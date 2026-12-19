using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Windows Defender's "controlled folder access" refuses writes from programs it does not
    /// know, and it protects Documents, Pictures, Videos and Music — exactly where tags live.
    /// A save then fails with access denied even though the file is not read-only and nothing
    /// else has it open.
    ///
    /// This recognises that failure, tests a folder without touching any music, and can ask
    /// Windows to allow this program, which is the only fix Microsoft offers and one that
    /// needs the user's administrator approval.
    /// </summary>
    public static class FolderAccess
    {
        /// <summary>What the user is told when a save was refused by Windows, not by the disk.</summary>
        public const string Blocked =
            "Windows blocked the write in that folder (Controlled folder access). " +
            "Allow this app in Windows Security and try again.";

        private const string ProbeName = ".wmpdark-write-probe";

        /// <summary>True when the failure looks like Windows refusing access, not a broken file.</summary>
        public static bool IsBlocked(Exception? exception)
        {
            if (exception is UnauthorizedAccessException)
            {
                return true;
            }

            // A sharing or access violation from the file system arrives as Win32 error 5.
            return exception is IOException && (exception.HResult & 0xFFFF) == 5;
        }

        /// <summary>
        /// The same question for one file. Controlled folder access sometimes answers a
        /// refused write with "file not found" instead of "access denied", so a missing-file
        /// error for a file that is plainly there is also a block, not a missing file.
        /// </summary>
        public static bool IsBlocked(Exception? exception, string path)
        {
            if (IsBlocked(exception))
            {
                return true;
            }

            if (exception is not FileNotFoundException && !(exception is IOException && (exception.HResult & 0xFFFF) == 2))
            {
                return false;
            }

            try
            {
                return File.Exists(path) && Directory.Exists(Path.GetDirectoryName(path));
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string FolderOf(string path)
        {
            try
            {
                return Path.GetDirectoryName(path) ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Can this program create a file in that folder right now? A throwaway empty file is
        /// made and removed, so the answer costs nothing and no track is touched.
        /// </summary>
        public static bool CanWrite(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return true;
            }

            string probe = Path.Combine(folder, ProbeName);

            try
            {
                using (var stream = new FileStream(probe, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.WriteByte(0x20);
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(probe))
                    {
                        File.Delete(probe);
                    }
                }
                catch (Exception)
                {
                    // The probe is hidden and empty; a leftover is not worth a dialog.
                }
            }
        }

        private const string PolicyKey =
            @"SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access";

        /// <summary>
        /// Whether controlled folder access is on. The setting lives under HKLM and is
        /// readable without administrator rights: 0 off, 1 block, 2 audit only.
        /// </summary>
        public static bool IsEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PolicyKey);
                return key?.GetValue("EnableControlledFolderAccess") is int value && value == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Adds this program to the allowed list. Windows asks for administrator approval;
        /// saying no changes nothing.
        /// </summary>
        public static async Task<(bool Allowed, string Message)> AllowThisAppAsync()
        {
            string? exe = Environment.ProcessPath;

            if (string.IsNullOrWhiteSpace(exe))
            {
                return (false, "This program could not work out its own path.");
            }

            // Single quotes are the only character PowerShell would misread here.
            string quoted = exe!.Replace("'", "''");
            return await RunElevatedAsync(
                "Add-MpPreference -ControlledFolderAccessAllowedApplications '" + quoted + "'",
                "Allowed. Windows will let this app write tags from now on.",
                "Windows refused the change");
        }

        /// <summary>
        /// Turns controlled folder access on or off for the whole PC. This is the switch
        /// Windows Security itself exposes; it needs administrator approval and the caller
        /// is expected to ask the user first.
        /// </summary>
        public static async Task<(bool Changed, string Message)> SetEnabledAsync(bool enabled)
        {
            return await RunElevatedAsync(
                "Set-MpPreference -EnableControlledFolderAccess " + (enabled ? "Enabled" : "Disabled"),
                enabled ? "Controlled folder access is on again." : "Controlled folder access is off.",
                "Windows refused the change");
        }

        private static async Task<(bool Ok, string Message)> RunElevatedAsync(
            string command, string success, string failure)
        {
            string arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + command + "\"";

            var start = new ProcessStartInfo("powershell.exe", arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            try
            {
                using Process? process = await Task.Run(() => Process.Start(start));

                if (process is null)
                {
                    return (false, "Windows did not start the permission step.");
                }

                await process.WaitForExitAsync();

                return process.ExitCode == 0
                    ? (true, success)
                    : (false, failure + " (exit code " + process.ExitCode + ").");
            }
            catch (Win32Exception)
            {
                return (false, "You cancelled the administrator prompt, so nothing changed.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>Opens the Windows page that lists the allowed apps.</summary>
        public static void OpenWindowsSecurity()
        {
            try
            {
                Process.Start(new ProcessStartInfo("windowsdefender://ransomwareprotection")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception)
            {
                // No handler on this build of Windows: the user can still reach Settings.
            }
        }
    }
}
