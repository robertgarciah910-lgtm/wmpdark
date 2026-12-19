using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WmpDark
{
    /// <summary>
    /// The secrets the app keeps out of settings.json: the personal Discogs token and the
    /// bearer key of the optional AI endpoint.
    ///
    /// The normal home is a DPAPI blob (current user) next to the profile
    /// (<c>discogs.token</c>, <c>ai_endpoint.key</c>). Windows ties that blob to the account
    /// that wrote it, so copying the profile folder to another machine or user yields no
    /// secret, which is what a personal secret should do.
    ///
    /// <c>WMPDARK_DISCOGS_TOKEN</c> and <c>WMPDARK_AI_ENDPOINT_KEY</c> override the blob for a
    /// single run (a test, CI, a friend's machine) and are never copied to disk.
    ///
    /// Older builds kept the Discogs token in cleartext in the home folder
    /// (<c>.wmpdark_discogs_token</c>). <see cref="AdoptLegacyDiscogsToken"/> moves it into
    /// the blob and deletes it on the first normal launch, so the owner never has to.
    /// </summary>
    internal static class SecretStore
    {
        public const string EnvironmentVariable = "WMPDARK_DISCOGS_TOKEN";
        public const string AiEnvironmentVariable = "WMPDARK_AI_ENDPOINT_KEY";

        private const string DiscogsFileName = "discogs.token";
        private const string AiFileName = "ai_endpoint.key";
        private const string LegacyFileName = ".wmpdark_discogs_token";

        public static string DiscogsFilePath => ProfilePaths.File(DiscogsFileName);

        public static string AiFilePath => ProfilePaths.File(AiFileName);

        /// <summary>The cleartext file older builds left in the user's home folder.</summary>
        internal static string LegacyDiscogsFilePath =>
            LegacyDiscogsFileOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), LegacyFileName);

        /// <summary>
        /// Tests point this at their own throwaway file. Null keeps the real home folder.
        /// A test that sets it also opts into the adoption path while it uses a scratch
        /// profile.
        /// </summary>
        internal static string? LegacyDiscogsFileOverride { get; set; }

        /// <summary>The Discogs override, or null when the variable is unset or blank.</summary>
        public static string? EnvironmentDiscogsToken => ReadOverride(EnvironmentVariable);

        /// <summary>The AI endpoint override, or null when the variable is unset or blank.</summary>
        public static string? EnvironmentAiKey => ReadOverride(AiEnvironmentVariable);

        /// <summary>What the app should use: the override wins over the stored blob.</summary>
        public static string ReadDiscogsToken() => EnvironmentDiscogsToken ?? ReadProtected(DiscogsFilePath);

        public static string ReadAiKey() => EnvironmentAiKey ?? ReadProtected(AiFilePath);

        /// <summary>
        /// The blob on disk, ignoring the environment override. Used by the settings store
        /// to decide whether the value it holds still has to be written.
        /// </summary>
        public static string ReadProtectedDiscogsToken() => ReadProtected(DiscogsFilePath);

        public static string ReadProtectedAiKey() => ReadProtected(AiFilePath);

        /// <summary>
        /// Stores the token for this Windows user. An empty value deletes the blob, so
        /// clearing the box in Settings really forgets it instead of leaving a stale file.
        /// Returns false when the profile cannot be written; the caller keeps the value in
        /// memory and the next save tries again.
        /// </summary>
        public static bool WriteDiscogsToken(string? token) => WriteProtected(DiscogsFilePath, token);

        public static bool WriteAiKey(string? key) => WriteProtected(AiFilePath, key);

        /// <summary>
        /// Moves the cleartext Discogs token older builds kept in the home folder into the
        /// DPAPI blob and deletes the file.
        ///
        /// A diagnostic run never writes the owner's profile, so it leaves the file alone.
        /// A test or a run with its own <c>WMPDARK_PROFILE</c> also leaves the real file
        /// alone unless the test points <see cref="LegacyDiscogsFileOverride"/> at its own.
        ///
        /// The blob wins when it already holds a token: the cleartext file is then a stale
        /// copy and is removed. When the blob is empty, the legacy value is written first;
        /// if that write fails, the file stays for the next launch instead of losing the
        /// only copy. An unreadable or locked file is simply retried later.
        /// </summary>
        public static void AdoptLegacyDiscogsToken()
        {
            if (ProfileWrites.Suppressed)
            {
                return;
            }

            if (!ProfilePaths.IsDefault && LegacyDiscogsFileOverride is null)
            {
                return;
            }

            string path = LegacyDiscogsFilePath;

            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                string legacy = File.ReadAllText(path).Trim();
                bool stored = ReadProtected(DiscogsFilePath).Length > 0;

                if (!stored && legacy.Length > 0)
                {
                    stored = WriteProtected(DiscogsFilePath, legacy);
                }

                if (stored || legacy.Length == 0)
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException)
            {
                // Locked or unreadable: leave it for the next launch. Nothing crashes.
            }
        }

        private static string? ReadOverride(string name)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static string ReadProtected(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return string.Empty;
                }

                byte[] blob = File.ReadAllBytes(path);
                byte[] plain = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain).Trim();
            }
            catch (Exception ex) when (ex is CryptographicException || ex is IOException || ex is UnauthorizedAccessException)
            {
                // A blob this account cannot read (another user, another machine, a torn
                // file) is simply no secret: the provider then says it needs one.
                return string.Empty;
            }
        }

        private static bool WriteProtected(string path, string? value)
        {
            string trimmed = (value ?? string.Empty).Trim();

            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (trimmed.Length == 0)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    return true;
                }

                byte[] blob = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(trimmed), null, DataProtectionScope.CurrentUser);
                string temp = path + ".tmp";
                File.WriteAllBytes(temp, blob);

                // Same one-step swap as settings.json: a crash cannot leave a torn blob.
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null, true);
                }
                else
                {
                    File.Move(temp, path);
                }

                return true;
            }
            catch (Exception ex) when (ex is CryptographicException || ex is IOException || ex is UnauthorizedAccessException)
            {
                try
                {
                    string temp = path + ".tmp";
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (Exception)
                {
                    // A leftover .tmp is harmless: the next write replaces it.
                }

                return false;
            }
        }
    }
}
