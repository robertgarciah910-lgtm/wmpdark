using System;
using System.IO;

namespace WmpDark
{
    /// <summary>
    /// Where this app keeps its own state: library.json, settings.json, trackstats.json and
    /// crash.log. Normally that is <c>%LOCALAPPDATA%\WmpDark</c>.
    ///
    /// <c>WMPDARK_PROFILE</c> points a run at another folder. The seed check uses it to run
    /// <c>--library-ui</c> against an empty scratch profile, which is the only way to see the
    /// seed in action without touching the owner's library.json.
    /// </summary>
    internal static class ProfilePaths
    {
        public const string OverrideVariable = "WMPDARK_PROFILE";

        /// <summary>True when the run uses <c>%LOCALAPPDATA%\WmpDark</c>, not a scratch folder.</summary>
        public static bool IsDefault =>
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OverrideVariable));

        public static string Directory
        {
            get
            {
                string? custom = Environment.GetEnvironmentVariable(OverrideVariable);

                if (!string.IsNullOrWhiteSpace(custom))
                {
                    return custom.Trim();
                }

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WmpDark");
            }
        }

        public static string File(string name) => Path.Combine(Directory, name);
    }
}
