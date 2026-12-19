using System;

namespace WmpDark.Playback
{
    /// <summary>
    /// The Windows audio host the sample chain is handed to, named the way Audacity's Host
    /// list names them. WASAPI is the modern endpoint; DirectSound and MME (the WinMM
    /// waveOut mapper) are the two legacy hosts Audacity also offers, kept because some
    /// interfaces and drivers behave differently through each one.
    /// </summary>
    public enum AudioHost
    {
        Wasapi = 0,
        DirectSound = 1,
        Mme = 2
    }

    public static class AudioHosts
    {
        /// <summary>Names written to settings.json; stable across versions.</summary>
        public static readonly string[] Names = { "WASAPI", "DirectSound", "MME" };

        /// <summary>Names the Settings list shows, with the detail each one implies.</summary>
        public static readonly string[] Labels = { "WASAPI (shared)", "DirectSound", "MME (WinMM)" };

        /// <summary>Reads a stored name; anything unknown or empty means WASAPI.</summary>
        public static AudioHost Parse(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                for (int i = 0; i < Names.Length; i++)
                {
                    if (string.Equals(Names[i], name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return (AudioHost)i;
                    }
                }
            }

            return AudioHost.Wasapi;
        }

        public static string Name(AudioHost host) => Names[(int)host];

        public static string Label(AudioHost host) => Labels[(int)host];
    }
}
