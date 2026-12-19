using System;
using System.Threading;

namespace WmpDark.Metadata
{
    /// <summary>
    /// How far the app is allowed to reach for metadata. The mode is persisted in
    /// settings.json and is <see cref="Search"/> for a new profile, so the lookup tools work
    /// on the day the app is installed. <see cref="Off"/> stops every request, and an unknown
    /// value cannot widen the gate.
    ///
    ///   off      no request at all: providers, cover art, freedb and the AI endpoint
    ///   search   Discogs, MusicBrainz, iTunes, Deezer and the local catalogue
    ///   verify   search plus the YouTube search link used to check a match by ear
    ///   audio    the bundled fpcalc fingerprint and AcoustID (a key is still needed)
    ///
    /// The gate is checked in the HTTP transport as well as at the UI entry points, so a
    /// path that forgets to ask cannot leak a request.
    /// </summary>
    public static class MetadataMode
    {
        public const string Off = "off";
        public const string Search = "search";
        public const string Verify = "verify";
        public const string Audio = "audio";

        /// <summary>The four values the settings selector offers, in display order.</summary>
        public static readonly string[] Values = { Off, Search, Verify, Audio };

        private static readonly AsyncLocal<string?> ScopedMode = new AsyncLocal<string?>();

        /// <summary>Anything unrecognised, including null and empty, is <see cref="Off"/>.</summary>
        public static string Normalize(string? mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                return Off;
            }

            string value = mode.Trim().ToLowerInvariant();
            return value switch
            {
                Search => Search,
                Verify => Verify,
                Audio => Audio,
                _ => Off
            };
        }

        /// <summary>The mode in force: a diagnostic scope when one is open, else settings.json.</summary>
        public static string Current => Normalize(ScopedMode.Value ?? SettingsStore.Current.MetadataMode);

        /// <summary>True in every mode except <see cref="Off"/>: something may be requested.</summary>
        public static bool AllowsLookup => Current != Off;

        /// <summary>Discogs, MusicBrainz, iTunes, Deezer and the local catalogue.</summary>
        public static bool AllowsCatalog(string? mode = null)
        {
            string value = Normalize(mode ?? Current);
            return value == Search || value == Verify;
        }

        /// <summary>The YouTube search link that lets the owner confirm a match by ear.</summary>
        public static bool AllowsVerificationLink(string? mode = null)
        {
            return Normalize(mode ?? Current) == Verify;
        }

        /// <summary>Chromaprint fingerprint with the bundled fpcalc, and AcoustID.</summary>
        public static bool AllowsFingerprint(string? mode = null)
        {
            return Normalize(mode ?? Current) == Audio;
        }

        /// <summary>Whether one named source may run in the current mode.</summary>
        public static bool AllowsProvider(string provider)
        {
            return string.Equals(provider, "AcoustID", StringComparison.OrdinalIgnoreCase)
                ? AllowsFingerprint()
                : AllowsCatalog();
        }

        /// <summary>
        /// Runs the block under an explicit mode. The A6 measurement harness and the
        /// <c>--modetest</c> check use it so their result does not depend on the owner's
        /// saved setting.
        /// </summary>
        public static IDisposable Scope(string mode)
        {
            string? previous = ScopedMode.Value;
            ScopedMode.Value = Normalize(mode);
            return new Restore(previous);
        }

        private sealed class Restore : IDisposable
        {
            private readonly string? _previous;

            public Restore(string? previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                ScopedMode.Value = _previous;
            }
        }
    }
}
