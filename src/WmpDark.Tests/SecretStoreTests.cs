using System;
using System.IO;
using System.Text;
using WmpDark;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// The Discogs token is personal, so it must not sit in settings.json. These tests
    /// measure the two halves of that promise: the blob round-trips for this account, and
    /// neither a normal save nor the one-time migration leaves the cleartext in the JSON.
    /// They share the process-wide SettingsStore cache, so they run with the library store
    /// tests and each one gets its own WMPDARK_PROFILE folder.
    /// </summary>
    [Collection(LibraryStoreCollection.Name)]
    public class SecretStoreTests : IDisposable
    {
        private const string Token = "tok_0123456789abcdef0123456789abcdef01234567";
        private const string AiKey = "sk_ai_0123456789abcdef0123456789abcdef";

        private readonly string? _previousProfile;
        private readonly string? _previousToken;
        private readonly string? _previousAiKey;
        private readonly string _root;

        public SecretStoreTests()
        {
            _previousProfile = Environment.GetEnvironmentVariable(ProfilePaths.OverrideVariable);
            _previousToken = Environment.GetEnvironmentVariable(SecretStore.EnvironmentVariable);
            _previousAiKey = Environment.GetEnvironmentVariable(SecretStore.AiEnvironmentVariable);
            _root = Path.Combine(Path.GetTempPath(), "wmpdark-secret-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            Environment.SetEnvironmentVariable(ProfilePaths.OverrideVariable, _root);
            Environment.SetEnvironmentVariable(SecretStore.EnvironmentVariable, null);
            Environment.SetEnvironmentVariable(SecretStore.AiEnvironmentVariable, null);
            SettingsStore.Reload();
        }

        public void Dispose()
        {
            // Drop the shared cache while the variable still points at the throwaway
            // folder. Restoring it first would make Reload() read the owner's real
            // profile, which is the one thing these tests must never touch.
            SettingsStore.Reload();

            SecretStore.LegacyDiscogsFileOverride = null;
            Environment.SetEnvironmentVariable(ProfilePaths.OverrideVariable, _previousProfile);
            Environment.SetEnvironmentVariable(SecretStore.EnvironmentVariable, _previousToken);
            Environment.SetEnvironmentVariable(SecretStore.AiEnvironmentVariable, _previousAiKey);

            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void The_blob_round_trips_and_does_not_carry_the_cleartext()
        {
            Assert.True(SecretStore.WriteDiscogsToken(Token));

            Assert.True(File.Exists(SecretStore.DiscogsFilePath));
            Assert.Equal(Token, SecretStore.ReadDiscogsToken());

            byte[] blob = File.ReadAllBytes(SecretStore.DiscogsFilePath);
            Assert.DoesNotContain(Token, Encoding.ASCII.GetString(blob));
        }

        [Fact]
        public void The_environment_override_wins_over_the_blob()
        {
            Assert.True(SecretStore.WriteDiscogsToken(Token));
            Environment.SetEnvironmentVariable(SecretStore.EnvironmentVariable, "  from_env  ");

            Assert.Equal("from_env", SecretStore.ReadDiscogsToken());
            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());
        }

        [Fact]
        public void A_save_keeps_the_token_out_of_settings_json()
        {
            AppSettings settings = SettingsStore.Current;
            settings.DiscogsToken = Token;
            SettingsStore.Save(settings);

            string json = File.ReadAllText(SettingsStore.FilePath);
            Assert.DoesNotContain("DiscogsToken", json);
            Assert.DoesNotContain(Token, json);
            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());
            Assert.Equal(Token, SettingsStore.Reload().DiscogsToken);
        }

        [Fact]
        public void An_empty_token_deletes_the_blob_instead_of_leaving_it()
        {
            // The blob is from a previous session: the app loads it, the owner clears the
            // box, and the save must delete it rather than leave it behind.
            Assert.True(SecretStore.WriteDiscogsToken(Token));
            SettingsStore.Reload();

            AppSettings settings = SettingsStore.Current;
            settings.DiscogsToken = string.Empty;
            SettingsStore.Save(settings);

            Assert.False(File.Exists(SecretStore.DiscogsFilePath));
            Assert.Equal(string.Empty, SecretStore.ReadDiscogsToken());
            Assert.Equal(string.Empty, SettingsStore.Reload().DiscogsToken);
        }

        [Fact]
        public void A_blocked_settings_write_is_reported_as_failed()
        {
            // A directory where settings.json belongs makes every write/swap fail, the
            // same way a denied ACL does, without touching the owner's profile.
            Directory.CreateDirectory(SettingsStore.FilePath);

            Assert.False(SettingsStore.Save(SettingsStore.Current));
            Assert.False(File.Exists(SettingsStore.FilePath + ".tmp"));
            Assert.True(Directory.Exists(SettingsStore.FilePath));

            Directory.Delete(SettingsStore.FilePath);
            Assert.True(SettingsStore.Save(SettingsStore.Current));
        }

        [Fact]
        public void An_environment_token_is_never_written_to_the_blob()
        {
            Environment.SetEnvironmentVariable(SecretStore.EnvironmentVariable, Token);

            AppSettings settings = SettingsStore.Current;
            settings.DiscogsToken = Token;
            SettingsStore.Save(settings);

            Assert.False(File.Exists(SecretStore.DiscogsFilePath));
            Assert.DoesNotContain(Token, File.ReadAllText(SettingsStore.FilePath));
            Assert.Equal(Token, SettingsStore.Reload().DiscogsToken);
        }

        [Fact]
        public void An_env_token_save_keeps_the_stored_personal_token()
        {
            Assert.True(SecretStore.WriteDiscogsToken(Token));
            Environment.SetEnvironmentVariable(SecretStore.EnvironmentVariable, "from_env");

            AppSettings settings = SettingsStore.Current;
            settings.NativeAudio = false;
            SettingsStore.Save(settings);

            // The override was in memory, so the save must leave the personal blob alone.
            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());
            Assert.Equal("from_env", SettingsStore.Reload().DiscogsToken);
        }

        [Fact]
        public void An_unreadable_blob_is_no_token_instead_of_a_crash()
        {
            File.WriteAllBytes(SecretStore.DiscogsFilePath, new byte[] { 1, 2, 3, 4, 5 });

            Assert.Equal(string.Empty, SecretStore.ReadProtectedDiscogsToken());
            Assert.Equal(string.Empty, SecretStore.ReadDiscogsToken());
            Assert.NotNull(SettingsStore.Reload());
        }

        [Fact]
        public void An_old_settings_file_is_migrated_out_of_the_cleartext()
        {
            File.WriteAllText(
                SettingsStore.FilePath,
                "{ \"NativeAudio\": false, \"DiscogsToken\": \"" + Token + "\" }",
                Encoding.UTF8);

            AppSettings loaded = SettingsStore.Reload();

            Assert.Equal(Token, loaded.DiscogsToken);
            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());

            string migrated = File.ReadAllText(SettingsStore.FilePath);
            Assert.DoesNotContain("DiscogsToken", migrated);
            Assert.DoesNotContain(Token, migrated);

            // The one rewrite is enough: a second load reads the blob and leaves the file.
            DateTime firstWrite = File.GetLastWriteTimeUtc(SettingsStore.FilePath);
            Assert.Equal(Token, SettingsStore.Reload().DiscogsToken);
            Assert.Equal(firstWrite, File.GetLastWriteTimeUtc(SettingsStore.FilePath));
        }

        [Fact]
        public void The_ai_key_round_trips_and_a_save_keeps_it_out_of_the_json()
        {
            AppSettings settings = SettingsStore.Current;
            settings.AiEndpointKey = AiKey;
            SettingsStore.Save(settings);

            Assert.True(File.Exists(SecretStore.AiFilePath));
            Assert.DoesNotContain(AiKey, Encoding.ASCII.GetString(File.ReadAllBytes(SecretStore.AiFilePath)));

            string json = File.ReadAllText(SettingsStore.FilePath);
            Assert.DoesNotContain("AiEndpointKey", json);
            Assert.DoesNotContain(AiKey, json);

            Assert.Equal(AiKey, SecretStore.ReadProtectedAiKey());
            Assert.Equal(AiKey, SettingsStore.Reload().AiEndpointKey);
        }

        [Fact]
        public void The_ai_key_override_wins_over_the_blob_and_is_never_stored()
        {
            Assert.True(SecretStore.WriteAiKey(AiKey));
            Environment.SetEnvironmentVariable(SecretStore.AiEnvironmentVariable, "  from_env_key  ");

            AppSettings settings = SettingsStore.Current;
            settings.AiEndpointKey = "from_env_key";
            SettingsStore.Save(settings);

            Assert.Equal("from_env_key", SecretStore.ReadAiKey());
            Assert.Equal(AiKey, SecretStore.ReadProtectedAiKey());
            Assert.Equal("from_env_key", SettingsStore.Reload().AiEndpointKey);
        }

        [Fact]
        public void An_empty_ai_key_deletes_its_blob()
        {
            Assert.True(SecretStore.WriteAiKey(AiKey));
            SettingsStore.Reload();

            AppSettings settings = SettingsStore.Current;
            settings.AiEndpointKey = string.Empty;
            SettingsStore.Save(settings);

            Assert.False(File.Exists(SecretStore.AiFilePath));
            Assert.Equal(string.Empty, SecretStore.ReadAiKey());
            Assert.Equal(string.Empty, SettingsStore.Reload().AiEndpointKey);
        }

        [Fact]
        public void An_old_settings_file_moves_the_ai_key_out_of_the_cleartext()
        {
            File.WriteAllText(
                SettingsStore.FilePath,
                "{ \"NativeAudio\": false, \"AiEndpointKey\": \"" + AiKey + "\" }",
                Encoding.UTF8);

            AppSettings loaded = SettingsStore.Reload();

            Assert.Equal(AiKey, loaded.AiEndpointKey);
            Assert.Equal(AiKey, SecretStore.ReadProtectedAiKey());

            string migrated = File.ReadAllText(SettingsStore.FilePath);
            Assert.DoesNotContain("AiEndpointKey", migrated);
            Assert.DoesNotContain(AiKey, migrated);
        }

        [Fact]
        public void A_settings_instance_that_was_never_loaded_touches_no_secret()
        {
            // ModeCheck saves a brand-new AppSettings to switch the metadata mode. That
            // instance knows nothing about the blobs, so it must not be mistaken for
            // "the owner cleared both boxes".
            Assert.True(SecretStore.WriteDiscogsToken(Token));
            Assert.True(SecretStore.WriteAiKey(AiKey));

            SettingsStore.Save(new AppSettings { NativeAudio = false });

            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());
            Assert.Equal(AiKey, SecretStore.ReadProtectedAiKey());
        }

        [Fact]
        public void The_legacy_cleartext_file_is_adopted_and_deleted()
        {
            string legacy = Path.Combine(_root, "legacy-token");
            File.WriteAllText(legacy, Token + "\r\n", Encoding.UTF8);
            SecretStore.LegacyDiscogsFileOverride = legacy;

            SecretStore.AdoptLegacyDiscogsToken();

            Assert.False(File.Exists(legacy));
            Assert.Equal(Token, SecretStore.ReadProtectedDiscogsToken());
            Assert.Equal(Token, SettingsStore.Reload().DiscogsToken);
        }

        [Fact]
        public void A_stored_blob_wins_and_the_stale_legacy_file_is_removed()
        {
            Assert.True(SecretStore.WriteDiscogsToken("stored_token"));
            string legacy = Path.Combine(_root, "legacy-token");
            File.WriteAllText(legacy, Token, Encoding.UTF8);
            SecretStore.LegacyDiscogsFileOverride = legacy;

            SecretStore.AdoptLegacyDiscogsToken();

            Assert.False(File.Exists(legacy));
            Assert.Equal("stored_token", SecretStore.ReadProtectedDiscogsToken());
        }

        [Fact]
        public void A_scratch_profile_never_adopts_the_real_home_file()
        {
            // The test runs with WMPDARK_PROFILE set, so adopting the owner's real file
            // would touch the machine that runs the suite. Pointer left at its default on
            // purpose: the scratch profile must refuse before it reads anything.
            string real = SecretStore.LegacyDiscogsFilePath;
            bool existed = File.Exists(real);

            SecretStore.AdoptLegacyDiscogsToken();

            Assert.Equal(existed, File.Exists(real));
            Assert.Equal(string.Empty, SecretStore.ReadProtectedDiscogsToken());
        }
    }
}
