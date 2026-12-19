using System;
using System.Diagnostics;
using System.IO;

namespace WmpDark.Tools
{
    /// <summary>Hands a path to Explorer, selecting the file when one is given.</summary>
    internal static class ShellReveal
    {
        public static void Show(string? filePath, string? folder)
        {
            try
            {
                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "/select,\"" + filePath + "\"",
                        UseShellExecute = true
                    });

                    return;
                }

                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "\"" + folder + "\"",
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception)
            {
                // Explorer can refuse a vanished path; nothing useful to do here.
            }
        }
    }
}
