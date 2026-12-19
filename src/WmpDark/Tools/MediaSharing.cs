using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace WmpDark.Tools
{
    /// <summary>
    /// Windows Media Player Network Sharing. The actual DLNA server is the Windows service
    /// WMPNetworkSvc (wmpnetwk.exe); this app can report it, start it through the standard
    /// UAC prompt, and open the official configuration UI. Building a second UPnP server is
    /// deliberately not attempted: Windows' own one already indexes WMP's library.
    /// </summary>
    internal static class MediaSharing
    {
        public const string ServiceName = "WMPNetworkSvc";

        public static string QueryStatus()
        {
            try
            {
                ProcessStartInfo start = new ProcessStartInfo("sc.exe", "query " + ServiceName)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using Process process = Process.Start(start)!;
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(4000);

                string state = "unknown";
                foreach (string line in output.Split('\n'))
                {
                    if (line.Contains("STATE", StringComparison.OrdinalIgnoreCase))
                    {
                        int index = line.IndexOf(':');
                        state = index >= 0 ? line.Substring(index + 1).Trim() : line.Trim();
                        break;
                    }
                }

                if (state == "unknown")
                {
                    // sc.exe output is localised; the constant tokens are not.
                    foreach (string token in new[] { "RUNNING", "STOPPED", "START_PENDING", "STOP_PENDING", "PAUSED" })
                    {
                        if (output.Contains(token, StringComparison.OrdinalIgnoreCase))
                        {
                            state = token;
                            break;
                        }
                    }
                }

                string startType = "unknown";
                foreach (string line in output.Split('\n'))
                {
                    if (line.Contains("START_TYPE", StringComparison.OrdinalIgnoreCase))
                    {
                        int index = line.IndexOf(':');
                        startType = index >= 0 ? line.Substring(index + 1).Trim() : line.Trim();
                        break;
                    }
                }

                return "Service " + ServiceName + ": " + state + "  ·  " + startType;
            }
            catch (Exception ex)
            {
                return "Could not query " + ServiceName + ": " + ex.Message;
            }
        }

        /// <summary>Starts the service. Windows itself shows the elevation prompt.</summary>
        public static bool StartService(out string message)
        {
            try
            {
                Process.Start(new ProcessStartInfo("sc.exe", "start " + ServiceName)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });

                message = "Asked Windows to start " + ServiceName + ". Approve the UAC prompt if shown.";
                return true;
            }
            catch (Exception ex)
            {
                message = "The service was not started: " + ex.Message;
                return false;
            }
        }

        public static bool LaunchSharingConfiguration(out string message)
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Media Player", "wmpnscfg.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Media Player", "wmpnscfg.exe")
            };

            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                try
                {
                    Process.Start(new ProcessStartInfo(candidate) { UseShellExecute = true });
                    message = "Opened the Windows Media Player network sharing configuration.";
                    return true;
                }
                catch (Exception ex)
                {
                    message = ex.Message;
                    return false;
                }
            }

            message = "wmpnscfg.exe was not found. Install Windows Media Player Legacy first.";
            return false;
        }

        public static void OpenNetworkCenter()
        {
            try
            {
                Process.Start(new ProcessStartInfo("control.exe", "/name Microsoft.NetworkandSharingCenter")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception)
            {
                // Opening a Windows panel is best effort.
            }
        }

        /// <summary>Counts the firewall rules WMP registers for sharing, for the status panel.</summary>
        public static int FirewallRuleCount()
        {
            int count = 0;

            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");

                if (key is null)
                {
                    return 0;
                }

                foreach (string name in key.GetValueNames())
                {
                    object? value = key.GetValue(name);
                    string text = value as string ?? string.Empty;
                    if (text.Contains("wmplayer", StringComparison.OrdinalIgnoreCase)
                        || text.Contains("wmpnetwk", StringComparison.OrdinalIgnoreCase)
                        || text.Contains("Windows Media Player", StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
            }
            catch (Exception)
            {
                // The firewall key is not readable without rights on some systems.
            }

            return count;
        }
    }

    /// <summary>
    /// WMP's visualisation choice is read from HKCU when the engine starts, and the hosted
    /// control renders it itself in the video/visualisation window. This writes the same
    /// preference the full player uses, so a picker is possible without an effects API.
    /// </summary>
    internal static class VisualizationSettings
    {
        public static readonly string[] Effects = { "Bars", "Ambience", "Battery", "Plenoptic", "Spikes" };

        private const string KeyPath = @"Software\Microsoft\MediaPlayer\Preferences";

        public static (string Effect, int Preset) Read()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyPath);
                string effect = key?.GetValue("CurrentEffectType") as string ?? "Bars";
                int preset = key?.GetValue("CurrentEffectPreset") is int value ? value : 0;
                return (Effects.Contains(effect) ? effect : Effects[0], Math.Clamp(preset, 0, 3));
            }
            catch (Exception)
            {
                return (Effects[0], 0);
            }
        }

        public static bool Write(string effect, int preset, out string message)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(KeyPath);
                key.SetValue("CurrentEffectType", effect, RegistryValueKind.String);
                key.SetValue("CurrentEffectPreset", Math.Clamp(preset, 0, 3), RegistryValueKind.DWord);
                message = "Visualisation set to " + effect + " (preset " + preset + ").";
                return true;
            }
            catch (Exception ex)
            {
                message = "Could not write the visualisation preference: " + ex.Message;
                return false;
            }
        }

        public static int IndexOf(string effect)
        {
            int index = Array.IndexOf(Effects, effect);
            return index < 0 ? 0 : index;
        }
    }
}
