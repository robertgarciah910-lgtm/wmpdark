using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace WmpDark
{
    /// <summary>
    /// One complete colour palette for the shell. Every colour is an ARGB string so a
    /// palette reads like a stylesheet instead of a pile of brush objects.
    /// </summary>
    public sealed class ThemePalette
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>Short word shown in the title bar.</summary>
        public string Tag { get; init; } = string.Empty;

        public string Description { get; init; } = string.Empty;

        /// <summary>Light palettes flip the now-playing scrim from black to white.</summary>
        public bool IsLight { get; init; }

        public string Bg { get; init; } = "#FF0B0C10";

        public string Surface { get; init; } = "#FF121419";

        public string SurfaceAlt { get; init; } = "#FF1B1E26";

        public string SurfaceHot { get; init; } = "#FF242833";

        public string Border { get; init; } = "#FF23262F";

        public string Text { get; init; } = "#FFE9EBF2";

        public string TextDim { get; init; } = "#FF8B91A3";

        public string Accent { get; init; } = "#FF4CC2FF";

        public string AccentDeep { get; init; } = "#FF0F6FA8";

        public string AccentHover { get; init; } = "#FF6FD0FF";

        /// <summary>Text and glyphs drawn on top of the accent colour.</summary>
        public string AccentInk { get; init; } = "#FF04151F";

        public string Track { get; init; } = "#FF2E3340";

        public string Scroll { get; init; } = "#FF353B49";

        /// <summary>Status bar and help text.</summary>
        public string Faint { get; init; } = "#FF565C6B";

        public string Muted { get; init; } = "#FF5F6675";

        /// <summary>Durations and secondary metadata.</summary>
        public string Meta { get; init; } = "#FF6B7284";

        /// <summary>Placeholder artwork glyphs.</summary>
        public string Ghost { get; init; } = "#FF3E4452";

        public string Star { get; init; } = "#FFD8A940";

        /// <summary>Backdrop behind the cover art in the now-playing view.</summary>
        public string PlayerBg { get; init; } = "#FF000000";

        public Color BackgroundColor => Parse(Bg);

        public Color AccentColor => Parse(Accent);

        public static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);
    }

    /// <summary>
    /// Recolours the shell at runtime. Every brush the XAML uses is created here once and
    /// then edited in place, so open windows follow the palette without being rebuilt.
    /// Resources are only overridden, never removed: the dark values in Theme.xaml stay as
    /// the fallback for the designer and for anything loaded before <see cref="Initialize"/>.
    /// </summary>
    public static class ThemeService
    {
        /// <summary>The palettes offered in the title bar and in Settings.</summary>
        public static IReadOnlyList<ThemePalette> Palettes { get; } = new[]
        {
            new ThemePalette
            {
                Name = "Midnight",
                Tag = "MIDNIGHT",
                Description = "WmpDark's own dark shell with the ice-blue accent.",
                Bg = "#FF0B0C10",
                Surface = "#FF121419",
                SurfaceAlt = "#FF1B1E26",
                SurfaceHot = "#FF242833",
                Border = "#FF23262F",
                Text = "#FFE9EBF2",
                TextDim = "#FF8B91A3",
                Accent = "#FF4CC2FF",
                AccentDeep = "#FF0F6FA8",
                AccentHover = "#FF6FD0FF",
                AccentInk = "#FF04151F",
                Track = "#FF2E3340",
                Scroll = "#FF353B49",
                PlayerBg = "#FF000000"
            },
            new ThemePalette
            {
                Name = "iTunes Light",
                Tag = "iTUNES LIGHT",
                Description = "iTunes 12 on Windows: white content, pale grey chrome, system blue.",
                IsLight = true,
                Bg = "#FFFFFFFF",
                Surface = "#FFF3F3F5",
                SurfaceAlt = "#FFEDEDF0",
                SurfaceHot = "#FFDCDCE2",
                Border = "#FFD6D6DC",
                Text = "#FF1D1D1F",
                TextDim = "#FF6E6E73",
                Accent = "#FF007AFF",
                AccentDeep = "#FF0057C8",
                AccentHover = "#FF3395FF",
                AccentInk = "#FFFFFFFF",
                Track = "#FFDEDEE3",
                Scroll = "#FFC4C4CB",
                Faint = "#FF86868B",
                Muted = "#FF86868B",
                Meta = "#FF86868B",
                Ghost = "#FFC7C7CC",
                Star = "#FFE0A100",
                PlayerBg = "#FFFFFFFF"
            },
            new ThemePalette
            {
                Name = "iTunes Silver",
                Tag = "iTUNES SILVER",
                Description = "The brushed-metal graphite of iTunes 8 to 10.",
                IsLight = true,
                Bg = "#FFEDEDEA",
                Surface = "#FFE4E4E1",
                SurfaceAlt = "#FFDADAD6",
                SurfaceHot = "#FFC9C9C4",
                Border = "#FFB8B8B3",
                Text = "#FF1E1E1E",
                TextDim = "#FF5F5F5C",
                Accent = "#FF3C6E9E",
                AccentDeep = "#FF2A506F",
                AccentHover = "#FF5589B8",
                AccentInk = "#FFFFFFFF",
                Track = "#FFC2C2BD",
                Scroll = "#FFA8A8A3",
                Faint = "#FF76766F",
                Muted = "#FF76766F",
                Meta = "#FF6F6F69",
                Ghost = "#FFB4B4AE",
                Star = "#FFB07D00",
                PlayerBg = "#FFF7F7F4"
            },
            new ThemePalette
            {
                Name = "iTunes Aqua",
                Tag = "iTUNES AQUA",
                Description = "Early-2000s Aqua: pale glass panels and deep blue highlights.",
                IsLight = true,
                Bg = "#FFF2F5F8",
                Surface = "#FFE3EAF1",
                SurfaceAlt = "#FFD6E0EA",
                SurfaceHot = "#FFC2D2E3",
                Border = "#FFA9BACD",
                Text = "#FF16212C",
                TextDim = "#FF5C6B7A",
                Accent = "#FF2E6DB4",
                AccentDeep = "#FF1E4E86",
                AccentHover = "#FF4C8ACD",
                AccentInk = "#FFFFFFFF",
                Track = "#FFC4D1DE",
                Scroll = "#FF9FB0C2",
                Faint = "#FF6D7C8C",
                Muted = "#FF6D7C8C",
                Meta = "#FF6D7C8C",
                Ghost = "#FFB4C2D0",
                Star = "#FFC88A00",
                PlayerBg = "#FFFBFDFF"
            },
            new ThemePalette
            {
                Name = "iTunes Dark",
                Tag = "iTUNES DARK",
                Description = "Apple Music dark: near-black panels with the pink-red accent.",
                Bg = "#FF1C1C1E",
                Surface = "#FF232326",
                SurfaceAlt = "#FF2C2C2E",
                SurfaceHot = "#FF3A3A3D",
                Border = "#FF3A3A3C",
                Text = "#FFF5F5F7",
                TextDim = "#FFA1A1A6",
                Accent = "#FFFA2D48",
                AccentDeep = "#FFB30F27",
                AccentHover = "#FFFF5468",
                AccentInk = "#FFFFFFFF",
                Track = "#FF3A3A3C",
                Scroll = "#FF48484A",
                Faint = "#FF8E8E93",
                Muted = "#FF8E8E93",
                Meta = "#FF8E8E93",
                Ghost = "#FF48484A",
                Star = "#FFFFB340",
                PlayerBg = "#FF141416"
            },
            new ThemePalette
            {
                Name = "RealPlayer",
                Tag = "REALPLAYER",
                Description = "RealPlayer 10: navy chrome, steel-blue edges, the Real blue transport.",
                Bg = "#FF0A1220",
                Surface = "#FF101B2E",
                SurfaceAlt = "#FF17253C",
                SurfaceHot = "#FF20314C",
                Border = "#FF24334B",
                Text = "#FFE8EEF8",
                TextDim = "#FF93A3BC",
                Accent = "#FF2C8CE8",
                AccentDeep = "#FF11538F",
                AccentHover = "#FF57A6F2",
                AccentInk = "#FFFFFFFF",
                Track = "#FF26354E",
                Scroll = "#FF32435F",
                Faint = "#FF5B6B85",
                Muted = "#FF667692",
                Meta = "#FF6E7E99",
                Ghost = "#FF3B4B66",
                Star = "#FFD9A63C",
                PlayerBg = "#FF060B14"
            },
            new ThemePalette
            {
                Name = "Winamp",
                Tag = "WINAMP",
                Description = "Winamp 2: graphite metal, beveled silver chrome, green LCD accent.",
                Bg = "#FF141414",
                Surface = "#FF1C1C1C",
                SurfaceAlt = "#FF252525",
                SurfaceHot = "#FF303030",
                Border = "#FF383838",
                Text = "#FFE6E6E6",
                TextDim = "#FF9A9A9A",
                Accent = "#FF2FD44B",
                AccentDeep = "#FF127A28",
                AccentHover = "#FF5BEA70",
                AccentInk = "#FF06170A",
                Track = "#FF333333",
                Scroll = "#FF454545",
                Faint = "#FF6E6E6E",
                Muted = "#FF757575",
                Meta = "#FF7C7C7C",
                Ghost = "#FF3E3E3E",
                Star = "#FFE0B33A",
                PlayerBg = "#FF0A0A0A"
            },
            new ThemePalette
            {
                Name = "Spotify",
                Tag = "SPOTIFY",
                Description = "Spotify's near-black shell with the green accent.",
                Bg = "#FF121212",
                Surface = "#FF181818",
                SurfaceAlt = "#FF1F1F1F",
                SurfaceHot = "#FF2A2A2A",
                Border = "#FF2A2A2A",
                Text = "#FFFFFFFF",
                TextDim = "#FFB3B3B3",
                Accent = "#FF1DB954",
                AccentDeep = "#FF14833B",
                AccentHover = "#FF1ED760",
                AccentInk = "#FF000000",
                Track = "#FF2A2A2A",
                Scroll = "#FF4D4D4D",
                Faint = "#FF7A7A7A",
                Muted = "#FF8A8A8A",
                Meta = "#FFA7A7A7",
                Ghost = "#FF3E3E3E",
                Star = "#FFFFC400",
                PlayerBg = "#FF000000"
            }
        };

        private static readonly string[] BrushKeys =
        {
            "BgBrush", "SurfaceBrush", "SurfaceAltBrush", "SurfaceHotBrush", "BorderBrush2",
            "TextBrush", "TextDimBrush", "AccentBrush", "AccentDeepBrush", "TrackBrush",
            "AccentHoverBrush", "AccentInkBrush", "ScrollThumbBrush", "FaintBrush", "MutedBrush",
            "MetaBrush", "GhostBrush", "StarBrush", "PlayerBgBrush", "NowPlayingBrush"
        };

        private static readonly Dictionary<string, SolidColorBrush> _brushes =
            new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);

        private static bool _initialized;

        public static ThemePalette Current { get; private set; } = Palettes[0];

        /// <summary>Creates the live brushes and applies the saved palette. Safe to call twice.</summary>
        public static void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;

            var app = Application.Current;
            if (app is null)
            {
                return;
            }

            foreach (string key in BrushKeys)
            {
                app.Resources[key] = new SolidColorBrush(Colors.Transparent);
            }

            Apply(App.ThemeOverride ?? SettingsStore.Current.Theme);
        }

        public static ThemePalette Find(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                foreach (ThemePalette palette in Palettes)
                {
                    if (palette.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return palette;
                    }
                }
            }

            return Palettes[0];
        }

        public static void Apply(string? name) => Apply(Find(name));

        public static void Apply(ThemePalette palette)
        {
            Current = palette;

            if (!_initialized)
            {
                return;
            }

            Set("BgBrush", palette.Bg);
            Set("SurfaceBrush", palette.Surface);
            Set("SurfaceAltBrush", palette.SurfaceAlt);
            Set("SurfaceHotBrush", palette.SurfaceHot);
            Set("BorderBrush2", palette.Border);
            Set("TextBrush", palette.Text);
            Set("TextDimBrush", palette.TextDim);
            Set("AccentBrush", palette.Accent);
            Set("AccentDeepBrush", palette.AccentDeep);
            Set("TrackBrush", palette.Track);
            Set("AccentHoverBrush", palette.AccentHover);
            Set("AccentInkBrush", palette.AccentInk);
            Set("ScrollThumbBrush", palette.Scroll);
            Set("FaintBrush", palette.Faint);
            Set("MutedBrush", palette.Muted);
            Set("MetaBrush", palette.Meta);
            Set("GhostBrush", palette.Ghost);
            Set("StarBrush", palette.Star);
            Set("PlayerBgBrush", palette.PlayerBg);

            // Tint of the library row for the track selected in the playlist pane: the palette
            // accent at 28 % over whatever surface sits beneath it, so the mark reads as
            // "now playing" in both the dark and the light palettes.
            Color rowAccent = ThemePalette.Parse(palette.Accent);
            SetColor("NowPlayingBrush", Color.FromArgb(0x47, rowAccent.R, rowAccent.G, rowAccent.B));

            Application? app = Application.Current;
            if (app is null)
            {
                return;
            }

            Color backdrop = ThemePalette.Parse(palette.PlayerBg);
            (byte high, byte mid, byte low) = palette.IsLight ? ((byte)0xE8, (byte)0x99, (byte)0xF2) : ((byte)0xCC, (byte)0x66, (byte)0xEE);

            app.Resources["PlayerScrimBrush"] = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(high, backdrop.R, backdrop.G, backdrop.B), 0),
                    new GradientStop(Color.FromArgb(mid, backdrop.R, backdrop.G, backdrop.B), 0.5),
                    new GradientStop(Color.FromArgb(low, backdrop.R, backdrop.G, backdrop.B), 1)
                },
                new Point(0, 0),
                new Point(0, 1));
        }

        /// <summary>A live palette brush, for windows that build their UI in code.</summary>
        public static Brush Get(string key)
        {
            if (_brushes.TryGetValue(key, out SolidColorBrush? brush))
            {
                return brush;
            }

            return Application.Current?.TryFindResource(key) as Brush ?? System.Windows.Media.Brushes.Transparent;
        }

        /// <summary>
        /// Resources are replaced, not edited: WPF freezes a Freezable once it is in a
        /// resource dictionary, and every consumer in the XAML uses DynamicResource, so a
        /// fresh brush is all a palette switch needs.
        /// </summary>
        private static void Set(string key, string hex) => SetColor(key, ThemePalette.Parse(hex));

        private static void SetColor(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            _brushes[key] = brush;

            if (Application.Current is { } app)
            {
                app.Resources[key] = brush;
            }
        }

        /// <summary>Diagnostics: apply every palette and confirm the brushes really changed.</summary>
        public static string Check()
        {
            var report = new StringBuilder();
            ThemePalette original = Current;

            foreach (ThemePalette palette in Palettes)
            {
                try
                {
                    Apply(palette);

                    var bg = Application.Current?.Resources["BgBrush"] as SolidColorBrush;
                    var accent = Application.Current?.Resources["AccentBrush"] as SolidColorBrush;
                    var nowPlaying = Application.Current?.Resources["NowPlayingBrush"] as SolidColorBrush;
                    Color expectedTint = Color.FromArgb(0x47, palette.AccentColor.R, palette.AccentColor.G, palette.AccentColor.B);

                    bool ok = bg is not null
                              && accent is not null
                              && bg.Color == palette.BackgroundColor
                              && accent.Color == palette.AccentColor
                              && nowPlaying is not null
                              && nowPlaying.Color == expectedTint
                              && Application.Current?.Resources["PlayerScrimBrush"] is LinearGradientBrush;

                    report.AppendLine("theme " + palette.Name + "=" + (ok ? "ok" : "MISMATCH"));
                }
                catch (Exception ex)
                {
                    report.AppendLine("theme " + palette.Name + "=FAILED " + ex.Message);
                }
            }

            Apply(original);
            return report.ToString().TrimEnd();
        }
    }
}
