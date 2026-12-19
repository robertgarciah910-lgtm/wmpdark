using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using NAudio.Vorbis;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>One measured track: the gain that brings it to the target level.</summary>
    public sealed class LevelingEntry
    {
        public double GainDb { get; set; }

        public double PeakDb { get; set; }

        public long Size { get; set; }

        public long ModifiedTicks { get; set; }

        public bool Silent { get; set; }
    }

    /// <summary>
    /// Measured loudness per file, in the spirit of ReplayGain: one target level, one gain
    /// per track, applied when that track starts. Kept in its own file so analysing the
    /// library happens once and survives restarts. A result is only used while the file's
    /// size and timestamp still match, so a re-encoded or re-tagged track is measured again.
    /// </summary>
    public static class LevelingStore
    {
        public const double TargetRmsDb = -18.0;

        public const double CeilingDb = -1.0;

        public const double MaxBoostDb = 12.0;

        public const double MaxCutDb = -24.0;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        private static readonly object Gate = new object();

        private static Dictionary<string, LevelingEntry>? _entries;

        public static string FilePath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WmpDark",
            "leveling.json");

        public static int Count
        {
            get
            {
                lock (Gate)
                {
                    return AllUnlocked.Count;
                }
            }
        }

        private static Dictionary<string, LevelingEntry> AllUnlocked =>
            _entries ??= Load();

        /// <summary>The stored gain for a path, but only when the file has not changed since.</summary>
        public static bool TryGet(string path, out double gainDb)
        {
            gainDb = 0;

            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            LevelingEntry? entry;
            lock (Gate)
            {
                if (!AllUnlocked.TryGetValue(path, out entry) || entry is null)
                {
                    return false;
                }
            }

            if (!StillValid(path, entry))
            {
                return false;
            }

            gainDb = entry.GainDb;
            return true;
        }

        public static bool IsSilent(string path)
        {
            lock (Gate)
            {
                return AllUnlocked.TryGetValue(path, out LevelingEntry? entry) && entry is not null && entry.Silent;
            }
        }

        public static void Set(string path, LevelingEntry entry)
        {
            lock (Gate)
            {
                AllUnlocked[path] = entry;
            }
        }

        public static void Clear()
        {
            lock (Gate)
            {
                AllUnlocked.Clear();
            }

            Save();
        }

        public static void Save()
        {
            try
            {
                Dictionary<string, LevelingEntry> snapshot;
                lock (Gate)
                {
                    snapshot = new Dictionary<string, LevelingEntry>(AllUnlocked, StringComparer.OrdinalIgnoreCase);
                }

                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot, Options));
            }
            catch (Exception)
            {
                // Leveling data is an optimisation; a read-only profile must not break playback.
            }
        }

        private static Dictionary<string, LevelingEntry> Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return new Dictionary<string, LevelingEntry>(StringComparer.OrdinalIgnoreCase);
                }

                Dictionary<string, LevelingEntry>? loaded =
                    JsonSerializer.Deserialize<Dictionary<string, LevelingEntry>>(File.ReadAllText(FilePath), Options);

                return loaded is null
                    ? new Dictionary<string, LevelingEntry>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, LevelingEntry>(loaded, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return new Dictionary<string, LevelingEntry>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static bool StillValid(string path, LevelingEntry entry)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists
                       && file.Length == entry.Size
                       && file.LastWriteTimeUtc.Ticks == entry.ModifiedTicks;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Decodes a file and measures its average level and peak. The gain is capped so a
    /// boosted track cannot clip, which is why a very quiet, very peaky file gets less
    /// than the full correction.
    /// </summary>
    public static class LevelAnalyzer
    {
        public static LevelingEntry Measure(string path, CancellationToken token)
        {
            var entry = new LevelingEntry();

            try
            {
                var info = new FileInfo(path);
                entry.Size = info.Length;
                entry.ModifiedTicks = info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception)
            {
                // A file that cannot be stat'ed simply will not be cached as valid.
            }

            using WaveStream reader = CreateReader(path);
            ISampleProvider samples = reader.ToSampleProvider();

            const int Block = 16384;
            var buffer = new float[Block];
            double sum = 0;
            long count = 0;
            double peak = 0;

            int read;
            while ((read = samples.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();

                for (int i = 0; i < read; i++)
                {
                    float value = buffer[i];
                    sum += (double)value * value;

                    double magnitude = Math.Abs(value);
                    if (magnitude > peak)
                    {
                        peak = magnitude;
                    }
                }

                count += read;
            }

            if (count == 0)
            {
                entry.Silent = true;
                return entry;
            }

            double rms = Math.Sqrt(sum / count);
            entry.PeakDb = 20 * Math.Log10(peak + 1e-9);
            entry.Silent = entry.PeakDb < -60;

            if (entry.Silent)
            {
                return entry;
            }

            double gain = LevelingStore.TargetRmsDb - 20 * Math.Log10(rms + 1e-9);
            double headroom = LevelingStore.CeilingDb - entry.PeakDb;

            gain = Math.Min(gain, headroom);
            entry.GainDb = Math.Clamp(gain, LevelingStore.MaxCutDb, LevelingStore.MaxBoostDb);

            return entry;
        }

        private static WaveStream CreateReader(string path)
        {
            string extension = Path.GetExtension(path);

            if (extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".opus", StringComparison.OrdinalIgnoreCase))
            {
                return new VorbisWaveReader(path);
            }

            if (extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".aiff", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".aif", StringComparison.OrdinalIgnoreCase))
            {
                return new AudioFileReader(path);
            }

            return new MediaFoundationReader(path);
        }
    }
}
