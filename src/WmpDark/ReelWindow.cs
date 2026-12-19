using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace WmpDark
{
    /// <summary>What the share dialog was asked to record.</summary>
    internal sealed class ReelRequest
    {
        public ReelMode Mode { get; init; }

        public int Seconds { get; init; }

        public string Path { get; init; } = string.Empty;
    }

    /// <summary>
    /// The form behind Share reel: which wall to record, how long, and where the MP4 goes.
    /// The recording itself runs in a second copy of the app, so this window only asks.
    /// </summary>
    internal static class ReelWindow
    {
        public static ReelRequest? Ask(Window owner, ReelMode initial)
        {
            ReelMode mode = initial;
            int seconds = 90;
            bool chosen = false;
            ReelRequest? request = null;

            Brush surface = ThemeService.Get("SurfaceAltBrush");
            Brush field = ThemeService.Get("SurfaceBrush");
            Brush border = ThemeService.Get("BorderBrush2");
            Brush text = ThemeService.Get("TextBrush");
            Brush dim = ThemeService.Get("TextDimBrush");
            Brush accent = ThemeService.Get("AccentBrush");
            Brush ink = ThemeService.Get("AccentInkBrush");

            var window = new Window
            {
                Title = "Share a reel",
                Owner = owner,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                SizeToContent = SizeToContent.Height,
                Width = 560,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false
            };

            var root = new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(22, 18, 22, 18)
            };

            var stack = new StackPanel();
            root.Child = stack;
            window.Content = root;

            stack.Children.Add(new TextBlock
            {
                Text = "Share a reel",
                Foreground = text,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold
            });

            stack.Children.Add(new TextBlock
            {
                Text = "Portrait 1440 × 2560 video, panned from top to bottom, with no audio.",
                Foreground = dim,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 18)
            });

            stack.Children.Add(Section("What to show", dim));

            var pathText = new TextBlock
            {
                Foreground = text,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            };

            var modes = new List<(Button Button, ReelMode Mode)>();
            var lengths = new List<(Button Button, int Seconds)>();
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };

            foreach ((string label, ReelMode value) in new[]
                     {
                         ("Albums", ReelMode.Albums),
                         ("Artists", ReelMode.Artists),
                         ("Songs", ReelMode.Songs)
                     })
            {
                Button button = Choice(label, field, text, border);
                button.Margin = new Thickness(0, 0, 8, 0);
                button.Click += (_, _) =>
                {
                    mode = value;
                    Refresh();
                };

                modes.Add((button, value));
                modeRow.Children.Add(button);
            }

            stack.Children.Add(modeRow);

            stack.Children.Add(Section("Length", dim));

            var lengthRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };

            foreach (int value in new[] { 30, 60, 90 })
            {
                Button button = Choice(value + " s", field, text, border);
                button.Margin = new Thickness(0, 0, 8, 0);
                button.Click += (_, _) =>
                {
                    seconds = value;
                    Refresh();
                };

                lengths.Add((button, value));
                lengthRow.Children.Add(button);
            }

            stack.Children.Add(lengthRow);

            stack.Children.Add(Section("Save to", dim));

            var pathRow = new Grid { Margin = new Thickness(0, 0, 0, 20) };
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button choose = Choice("Choose…", field, text, border);
            choose.Click += (_, _) =>
            {
                var dialog = new SaveFileDialog
                {
                    Title = Loc.T("Save the reel"),
                    FileName = Path.GetFileName(pathText.Text),
                    InitialDirectory = Path.GetDirectoryName(pathText.Text),
                    Filter = "Video (*.mp4)|*.mp4",
                    DefaultExt = ".mp4",
                    AddExtension = true,
                    OverwritePrompt = true
                };

                if (dialog.ShowDialog(owner) == true)
                {
                    chosen = true;
                    pathText.Text = dialog.FileName;
                    pathText.ToolTip = dialog.FileName;
                }
            };

            Grid.SetColumn(pathText, 0);
            Grid.SetColumn(choose, 1);
            pathRow.Children.Add(pathText);
            pathRow.Children.Add(choose);
            stack.Children.Add(pathRow);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            Button cancel = Choice("Cancel", Brushes.Transparent, dim, border);
            Button create = Choice("Create reel", accent, ink, accent);
            create.Margin = new Thickness(8, 0, 0, 0);
            create.IsDefault = true;
            cancel.IsCancel = true;

            buttons.Children.Add(cancel);
            buttons.Children.Add(create);
            stack.Children.Add(buttons);

            void Paint()
            {
                foreach ((Button button, ReelMode value) in modes)
                {
                    Pick(button, value == mode, accent, field, ink, text);
                }

                foreach ((Button button, int value) in lengths)
                {
                    Pick(button, value == seconds, accent, field, ink, text);
                }
            }

            void Refresh()
            {
                if (!chosen)
                {
                    pathText.Text = DefaultPath(mode, seconds);
                    pathText.ToolTip = pathText.Text;
                }

                Paint();
            }

            create.Click += (_, _) =>
            {
                string target = chosen ? pathText.Text : UniquePath(pathText.Text);

                if (string.IsNullOrWhiteSpace(target))
                {
                    return;
                }

                request = new ReelRequest { Mode = mode, Seconds = seconds, Path = target };
                window.DialogResult = true;
            };

            cancel.Click += (_, _) => window.DialogResult = false;

            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    window.DialogResult = false;
                }
            };

            Refresh();
            Loc.Apply(window);

            return window.ShowDialog() == true ? request : null;
        }

        private static TextBlock Section(string label, Brush dim) =>
            new()
            {
                Text = label,
                Foreground = dim,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };

        private static Button Choice(string label, Brush background, Brush foreground, Brush border) =>
            new()
            {
                Content = label,
                Background = background,
                Foreground = foreground,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 6, 14, 6),
                FontSize = 12,
                Cursor = Cursors.Hand,
                Focusable = false
            };

        private static void Pick(Button button, bool selected, Brush accent, Brush field, Brush ink, Brush text)
        {
            button.Background = selected ? accent : field;
            button.Foreground = selected ? ink : text;
        }

        /// <summary>Where a reel goes when the user does not pick a folder.</summary>
        private static string DefaultPath(ReelMode mode, int seconds)
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            }

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                folder = Path.GetTempPath();
            }

            string view = mode switch
            {
                ReelMode.Artists => "artists",
                ReelMode.Songs => "songs",
                _ => "albums"
            };

            return Path.Combine(folder, "WmpDark-" + view + "-" + seconds + "s.mp4");
        }

        /// <summary>Keeps an earlier reel of the same name instead of overwriting it.</summary>
        private static string UniquePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return path;
            }

            string folder = Path.GetDirectoryName(path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);

            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(folder, name + " (" + i + ")" + extension);

                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return path;
        }
    }
}
