using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace WmpDark.Tools
{
    /// <summary>Listening data for one file: rating, play count and the last time it played.</summary>
    public sealed class TrackStat
    {
        public int Rating { get; set; }

        public int Plays { get; set; }

        public long LastPlayedTicks { get; set; }
    }

    /// <summary>
    /// Ratings and play counts keyed by file path, stored beside the library cache but in their
    /// own file. A rebuild re-reads tags and throws the index away; it must not throw away what
    /// the listener marked or how often a track has played.
    /// </summary>
    public static class TrackStatsStore
    {
        private const string FileName = "trackstats.json";

        private static readonly object Gate = new object();
        private static Dictionary<string, TrackStat>? _stats;

        public static string StatsFile => ProfilePaths.File(FileName);

        private static Dictionary<string, TrackStat> Stats
        {
            get
            {
                if (_stats is null)
                {
                    _stats = Load();
                }

                return _stats;
            }
        }

        private static Dictionary<string, TrackStat> Load()
        {
            var loaded = new Dictionary<string, TrackStat>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(StatsFile))
                {
                    return loaded;
                }

                var parsed = JsonSerializer.Deserialize<Dictionary<string, TrackStat>>(
                    File.ReadAllText(StatsFile));

                if (parsed is null)
                {
                    return loaded;
                }

                foreach (KeyValuePair<string, TrackStat> pair in parsed)
                {
                    if (!string.IsNullOrEmpty(pair.Key) && pair.Value is not null)
                    {
                        loaded[pair.Key] = pair.Value;
                    }
                }
            }
            catch (Exception)
            {
                // Unreadable stats must not stop the app; start from empty.
            }

            return loaded;
        }

        /// <summary>A copy, so callers cannot mutate the store by accident.</summary>
        public static TrackStat Get(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return new TrackStat();
            }

            lock (Gate)
            {
                return Stats.TryGetValue(path, out TrackStat? stat)
                    ? new TrackStat
                    {
                        Rating = stat.Rating,
                        Plays = stat.Plays,
                        LastPlayedTicks = stat.LastPlayedTicks
                    }
                    : new TrackStat();
            }
        }

        public static int Rating(string path) => Get(path).Rating;

        public static void SetRating(string path, int rating)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            lock (Gate)
            {
                if (!Stats.TryGetValue(path, out TrackStat? stat))
                {
                    if (rating <= 0)
                    {
                        return;
                    }

                    stat = new TrackStat();
                    Stats[path] = stat;
                }

                stat.Rating = Math.Clamp(rating, 0, 5);
                Save();
            }
        }

        public static void CountPlay(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            lock (Gate)
            {
                if (!Stats.TryGetValue(path, out TrackStat? stat))
                {
                    stat = new TrackStat();
                    Stats[path] = stat;
                }

                stat.Plays++;
                stat.LastPlayedTicks = DateTime.UtcNow.Ticks;
                Save();
            }
        }

        /// <summary>Drops an entry entirely; used by the diagnostics probe.</summary>
        public static void Forget(string path)
        {
            lock (Gate)
            {
                if (Stats.Remove(path))
                {
                    Save();
                }
            }
        }

        /// <summary>Filled and empty stars, or an empty string when the user never rated it.</summary>
        public static string Stars(int rating)
        {
            int filled = Math.Clamp(rating, 0, 5);
            return filled == 0
                ? string.Empty
                : new string('\u2605', filled) + new string('\u2606', 5 - filled);
        }

        private static void Save()
        {
            try
            {
                string? directory = Path.GetDirectoryName(StatsFile);

                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(StatsFile, JsonSerializer.Serialize(_stats));
            }
            catch (Exception)
            {
                // Stats are a convenience; a failed write must not break playback.
            }
        }
    }
}
