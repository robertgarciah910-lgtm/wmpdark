using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WmpDark
{
    /// <summary>
    /// The ten-band graphic equaliser. Gains are in dB and are applied by the native
    /// audio engine only: the hosted WMP control exposes no filter chain, which is why
    /// this setting is tied to <see cref="AppSettings.NativeAudio"/>.
    /// </summary>
    public sealed class EqualizerState
    {
        public bool Enabled { get; set; } = true;

        public float PreampDb { get; set; }

        public float[] Gains { get; set; } = new float[EqualizerPresets.BandCount];

        public string Preset { get; set; } = "Flat";

        public EqualizerState Clone()
        {
            return new EqualizerState
            {
                Enabled = Enabled,
                PreampDb = PreampDb,
                Gains = (float[])Gains.Clone(),
                Preset = Preset
            };
        }
    }

    /// <summary>Built-in curves for the 10-band equaliser, ordered low to high.</summary>
    public static class EqualizerPresets
    {
        public const int BandCount = 10;

        public static readonly float[] Frequencies = { 31f, 62f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f };

        public static readonly string[] Labels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

        private static readonly Dictionary<string, (float[] Gains, float Preamp)> Curves =
            new Dictionary<string, (float[], float)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Flat"] = (new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, 0),
                ["Rock"] = (new float[] { 5, 4, 3, 1, -1, -1, 0, 2, 3, 4 }, -2),
                ["Pop"] = (new float[] { -1, 2, 4, 4, 1, -1, -1, 1, 2, 3 }, 0),
                ["Jazz"] = (new float[] { 3, 2, 1, 2, -1, -1, 0, 1, 2, 3 }, 0),
                ["Classical"] = (new float[] { 4, 3, 2, 1, -1, -1, 0, 2, 3, 4 }, -1),
                ["Dance"] = (new float[] { 5, 4, 1, 0, 0, -2, -1, 1, 3, 4 }, -2),
                ["Bass boost"] = (new float[] { 7, 6, 5, 3, 1, 0, 0, 0, 0, 0 }, -4),
                ["Treble boost"] = (new float[] { 0, 0, 0, 0, 0, 1, 3, 5, 6, 7 }, -4),
                ["Vocal"] = (new float[] { -2, -1, 0, 2, 4, 1, 0, 0, -1, -2 }, 0),
                ["Loudness"] = (new float[] { 6, 4, 0, -2, -3, -2, 0, 2, 4, 6 }, -4),
                ["Headphones"] = (new float[] { 4, 3, 1, 0, -1, 0, 1, 2, 3, 2 }, -2)
            };

        public static IEnumerable<string> Names => Curves.Keys;

        public static bool TryGet(string name, out float[] gains, out float preamp)
        {
            if (Curves.TryGetValue(name, out var curve))
            {
                gains = (float[])curve.Gains.Clone();
                preamp = curve.Preamp;
                return true;
            }

            gains = new float[BandCount];
            preamp = 0;
            return false;
        }
    }

    /// <summary>Everything the app remembers between runs.</summary>
    public sealed class AppSettings
    {
        /// <summary>Play audio through the NAudio engine so the equaliser, Auto-DJ and the
        /// waveform view work. Video always goes through the WMP control.</summary>
        public bool NativeAudio { get; set; } = true;

        public bool AutoDj { get; set; }

        public bool PartyMode { get; set; }

        /// <summary>
        /// True once the About window has opened by itself. The first launch shows it;
        /// every launch after that leaves the window closed until the About button is
        /// clicked.
        /// </summary>
        public bool AboutShownOnFirstLaunch { get; set; }

        /// <summary>Apply the measured ReplayGain-style correction when a native track starts.</summary>
        public bool ApplyLeveling { get; set; } = true;

        /// <summary>
        /// Hi-res output: WASAPI exclusive at the file's own sample rate. Leveling and fade
        /// stay out of the path, and the equaliser runs here at the file's rate only while
        /// its curve is enabled and non-flat. The app's volume and mute still work there.
        /// Off by default, so the shared engine (48 kHz, gapless, DSP) stays the normal
        /// behaviour.
        /// </summary>
        public bool HiResOutput { get; set; }

        /// <summary>
        /// Audio host the native engine hands the samples to: "WASAPI", "DirectSound" or
        /// "MME". WASAPI is the default; the two legacy hosts are the other ones Audacity
        /// lists on Windows, for drivers that sound or behave differently through them.
        /// </summary>
        public string AudioHost { get; set; } = "WASAPI";

        /// <summary>
        /// How far metadata lookups may reach: "search" (default, the lookup tools work on a
        /// fresh install), "off" (no request leaves the machine), "verify" or "audio".
        /// See <see cref="Metadata.MetadataMode"/>.
        /// </summary>
        public string MetadataMode { get; set; } = Metadata.MetadataMode.Search;

        /// <summary>
        /// The token as it was loaded. <see cref="SettingsStore.Save"/> writes the blob
        /// only when the in-memory value differs, so saving an unrelated setting never
        /// rewrites or deletes the stored token. Null means "this instance was never
        /// loaded", and then Save leaves the blob alone.
        /// </summary>
        [JsonIgnore]
        internal string? TokenAtLoad { get; set; }

        /// <summary>Personal Discogs token. Without one Discogs search is unavailable.
        /// It is not part of settings.json: <see cref="SecretStore"/> keeps it in a DPAPI
        /// blob next to the profile, and <c>WMPDARK_DISCOGS_TOKEN</c> overrides it for one
        /// run. The value here is the live one, so the UI and the providers keep using it.
        /// </summary>
        [JsonIgnore]
        public string DiscogsToken { get; set; } = string.Empty;

        /// <summary>AcoustID application key, used with a local fpcalc.exe.</summary>
        public string AcoustIdClient { get; set; } = string.Empty;

        /// <summary>Optional OpenAI-compatible endpoint for the tag assistant. Empty means the
        /// user only copies the prompt and pastes the answer back by hand.</summary>
        public string AiEndpointUrl { get; set; } = string.Empty;

        public string AiEndpointModel { get; set; } = string.Empty;

        /// <summary>
        /// The AI key as it was loaded. <see cref="SettingsStore.Save"/> writes the blob
        /// only when the in-memory value differs, so saving an unrelated setting never
        /// rewrites or deletes the stored key. Null means "this instance was never loaded",
        /// and then Save leaves the blob alone.
        /// </summary>
        [JsonIgnore]
        internal string? AiKeyAtLoad { get; set; }

        /// <summary>Bearer key for that endpoint. It is not part of settings.json:
        /// <see cref="SecretStore"/> keeps it in a DPAPI blob next to the profile, and
        /// <c>WMPDARK_AI_ENDPOINT_KEY</c> overrides it for one run. The value here is the
        /// live one, so the tag assistant keeps using it.</summary>
        [JsonIgnore]
        public string AiEndpointKey { get; set; } = string.Empty;

        /// <summary>Opt-in: also write the chosen cover as Folder.jpg next to the track.
        /// Off by default so the app never creates files inside a music folder unless the
        /// user asks for it.</summary>
        public bool SaveCoverFile { get; set; }

        /// <summary>
        /// Check every album against MusicBrainz and the iTunes Search API after a library
        /// scan, so Tools → Album check has a review list ready. Answers are cached on disk
        /// and an unchanged album is not queried again for a month.
        /// </summary>
        public bool AlbumAuditOnScan { get; set; } = true;

        public string OrganizeTemplate { get; set; } = "{Artist}/{Album}/{Track:00} - {Title}";

        /// <summary>WMP visualisation effect, written to HKCU before the control is created.</summary>
        public int VisualizationEffect { get; set; }

        public int VisualizationPreset { get; set; }

        public EqualizerState Equalizer { get; set; } = new EqualizerState();

        /// <summary>
        /// FM KPAS reception simulator on the native playback chain. The toolbar button
        /// switches it; Signal stays at 30 dBuV, Emphasis 75 us, Stereo and Mix 100 %.
        /// </summary>
        public bool FmKpasEnabled { get; set; }

        /// <summary>Original AM radio mode (tunable dial, procedural static/room). Off by default.</summary>
        public bool AmRadioEnabled { get; set; }
        public double AmRadioTuning { get; set; } = 0.0;
        public double AmRadioMix { get; set; } = 100.0;
        public int AmRadioPreset { get; set; } = 0;
        public double AmRadioRoom { get; set; } = 15.0;

        /// <summary>
        /// Shell palette: "Midnight", "iTunes Light", "iTunes Silver", "iTunes Aqua",
        /// "iTunes Dark", "RealPlayer" or "Winamp".
        /// </summary>
        public string Theme { get; set; } = "Midnight";

        /// <summary>
        /// Interface language: "" follows the Windows display language, "en" forces
        /// English, otherwise a code from <see cref="Loc.Languages"/> ("de", "fr", "es",
        /// "it", "pt-BR"). Chosen inside the app; the Windows setting is never changed.
        /// </summary>
        public string Language { get; set; } = string.Empty;

        [JsonIgnore]
        public string? LoadError { get; set; }
    }

    internal static class SettingsStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static AppSettings? _current;

        public static string FilePath
        {
            get { return ProfilePaths.File("settings.json"); }
        }

        public static AppSettings Current => _current ??= Load();

        /// <summary>Drops the cached copy and reads settings.json again.</summary>
        public static AppSettings Reload()
        {
            _current = null;
            return Current;
        }

        public static AppSettings Load()
        {
            try
            {
                // Older builds left the Discogs token in cleartext in the home folder. Adopt
                // it before reading the profile, so the first normal launch migrates it and
                // deletes the file without asking the owner. A diagnostic leaves it alone.
                SecretStore.AdoptLegacyDiscogsToken();

                if (!File.Exists(FilePath))
                {
                    return FreshSettings();
                }

                string json = File.ReadAllText(FilePath);
                AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (settings is null)
                {
                    return FreshSettings();
                }

                settings.Equalizer ??= new EqualizerState();
                if (settings.Equalizer.Gains is null || settings.Equalizer.Gains.Length != EqualizerPresets.BandCount)
                {
                    settings.Equalizer.Gains = new float[EqualizerPresets.BandCount];
                }

                // The secrets live in the DPAPI blobs, never in settings.json. Read both
                // first and record what the blobs hold, so the one-time rewrite below
                // cannot delete a secret it has not loaded yet.
                settings.DiscogsToken = SecretStore.ReadDiscogsToken();
                settings.TokenAtLoad = SecretStore.ReadProtectedDiscogsToken();
                settings.AiEndpointKey = SecretStore.ReadAiKey();
                settings.AiKeyAtLoad = SecretStore.ReadProtectedAiKey();

                // A file written by an older build still carries the cleartext. Move it
                // once and rewrite the file without it. If the blob cannot be written, the
                // JSON is left untouched: losing the value would be worse than leaving the
                // old file for the next run to retry.
                string legacyToken = ReadLegacyString(json, nameof(AppSettings.DiscogsToken));
                if (legacyToken.Length > 0 && !ProfileWrites.Refuse())
                {
                    if (SecretStore.WriteDiscogsToken(legacyToken))
                    {
                        settings.DiscogsToken = legacyToken;
                        settings.TokenAtLoad = SecretStore.ReadProtectedDiscogsToken();
                        Save(settings);
                    }
                }

                string legacyKey = ReadLegacyString(json, nameof(AppSettings.AiEndpointKey));
                if (legacyKey.Length > 0 && !ProfileWrites.Refuse())
                {
                    if (SecretStore.WriteAiKey(legacyKey))
                    {
                        settings.AiEndpointKey = legacyKey;
                        settings.AiKeyAtLoad = SecretStore.ReadProtectedAiKey();
                        Save(settings);
                    }
                }

                // An override wins in memory even when a legacy value was just migrated.
                settings.DiscogsToken = SecretStore.ReadDiscogsToken();
                if (settings.DiscogsToken.Length == 0)
                {
                    settings.DiscogsToken = legacyToken;
                }

                settings.AiEndpointKey = SecretStore.ReadAiKey();
                if (settings.AiEndpointKey.Length == 0)
                {
                    settings.AiEndpointKey = legacyKey;
                }

                // These are the baselines: they are what the blobs hold, so saving an
                // unrelated setting must not rewrite or delete them, and a value that could
                // not be stored (legacy cleartext still in memory) is retried next save.
                settings.TokenAtLoad = SecretStore.ReadProtectedDiscogsToken();
                settings.AiKeyAtLoad = SecretStore.ReadProtectedAiKey();
                return settings;
            }
            catch (Exception ex)
            {
                AppSettings settings = FreshSettings();
                settings.LoadError = ex.Message;
                return settings;
            }
        }

        private static AppSettings FreshSettings()
        {
            return new AppSettings
            {
                DiscogsToken = SecretStore.ReadDiscogsToken(),
                TokenAtLoad = SecretStore.ReadProtectedDiscogsToken(),
                AiEndpointKey = SecretStore.ReadAiKey(),
                AiKeyAtLoad = SecretStore.ReadProtectedAiKey()
            };
        }

        /// <summary>
        /// The plaintext value an older settings.json may still hold. Only the migration
        /// reads it; nothing writes it back.
        /// </summary>
        private static string ReadLegacyString(string json, string property)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty(property, out JsonElement value)
                    && value.ValueKind == JsonValueKind.String)
                {
                    return (value.GetString() ?? string.Empty).Trim();
                }
            }
            catch (JsonException)
            {
                // An unreadable file is a LoadError above; the secret simply stays absent.
            }

            return string.Empty;
        }

        public static bool Save(AppSettings settings)
        {
            // A diagnostic run must leave the owner's settings.json as it found it: it still
            // changes them in memory, it just never persists them.
            if (ProfileWrites.Refuse())
            {
                _current = settings;
                return false;
            }

            // Neither secret reaches settings.json. Each goes to its DPAPI blob, and only
            // when the owner changed it in this session: an unrelated save must leave the
            // stored value alone, and a session override (WMPDARK_DISCOGS_TOKEN,
            // WMPDARK_AI_ENDPOINT_KEY) is never copied to disk. *AtLoad is what the blob
            // held when the settings loaded, so an untouched value is not rewritten and a
            // value loaded from the override is not mistaken for a new one.
            string? overrideToken = SecretStore.EnvironmentDiscogsToken;
            if (settings.TokenAtLoad is not null
                && !string.Equals(settings.DiscogsToken, settings.TokenAtLoad, StringComparison.Ordinal)
                && !string.Equals(settings.DiscogsToken, overrideToken, StringComparison.Ordinal)
                && SecretStore.WriteDiscogsToken(settings.DiscogsToken))
            {
                settings.TokenAtLoad = settings.DiscogsToken;
            }

            string? overrideAiKey = SecretStore.EnvironmentAiKey;
            if (settings.AiKeyAtLoad is not null
                && !string.Equals(settings.AiEndpointKey, settings.AiKeyAtLoad, StringComparison.Ordinal)
                && !string.Equals(settings.AiEndpointKey, overrideAiKey, StringComparison.Ordinal)
                && SecretStore.WriteAiKey(settings.AiEndpointKey))
            {
                settings.AiKeyAtLoad = settings.AiEndpointKey;
            }

            string temp = FilePath + ".tmp";

            try
            {
                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(settings, Options);
                File.WriteAllText(temp, json);

                // The swap is one step: a crash during the write cannot truncate the file.
                if (File.Exists(FilePath))
                {
                    File.Replace(temp, FilePath, null, true);
                }
                else
                {
                    File.Move(temp, FilePath);
                }

                _current = settings;
                return true;
            }
            catch (Exception)
            {
                // Settings are a convenience; a read-only profile must not break playback.
                // A failed swap leaves the new bytes in the .tmp, never in the settings.
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (Exception)
                {
                    // A leftover .tmp is harmless: the next save writes over it.
                }

                return false;
            }
        }
    }
}
