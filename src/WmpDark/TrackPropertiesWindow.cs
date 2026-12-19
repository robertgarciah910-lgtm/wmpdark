using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WmpDark.Tools;

namespace WmpDark
{
    /// <summary>
    /// Read-only properties sheet for a library row, in the shape of WMP's Properties dialog:
    /// tags first, then where the files actually live.
    /// </summary>
    internal static class TrackPropertiesWindow
    {
        public static void Show(
            Window owner,
            string heading,
            string subtitle,
            IReadOnlyList<KeyValuePair<string, string>> fields,
            IReadOnlyList<string> files,
            IReadOnlyList<string> folders)
        {
            var window = new Window
            {
                Title = "Properties",
                Owner = owner,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                SizeToContent = SizeToContent.Height,
                Width = 600,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false
            };

            Brush bg = ThemeService.Get("SurfaceAltBrush");
            Brush border = ThemeService.Get("BorderBrush2");
            Brush text = ThemeService.Get("TextBrush");
            Brush dim = ThemeService.Get("TextDimBrush");
            Brush accent = ThemeService.Get("AccentBrush");

            var root = new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(20, 16, 20, 16)
            };

            var stack = new StackPanel();

            stack.Children.Add(new TextBlock
            {
                Text = heading,
                Foreground = text,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (subtitle.Length > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    Foreground = dim,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 2, 0, 12),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var grid = new Grid { Margin = new Thickness(0, 6, 0, 14) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < fields.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = fields[i].Key,
                    Foreground = dim,
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 10, 6)
                };

                var value = new TextBlock
                {
                    Text = string.IsNullOrEmpty(fields[i].Value) ? "\u2014" : fields[i].Value,
                    Foreground = text,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6)
                };

                Grid.SetRow(label, i);
                Grid.SetRow(value, i);
                Grid.SetColumn(value, 1);

                grid.Children.Add(label);
                grid.Children.Add(value);
            }

            stack.Children.Add(grid);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            if (folders.Count > 0 || files.Count > 0)
            {
                Button open = MakeButton("Open folder", text, border, false);
                open.Click += (_, _) => ShellReveal.Show(
                    files.Count > 0 ? files[0] : null,
                    folders.Count > 0 ? folders[0] : null);

                buttons.Children.Add(open);
            }

            Button copy = MakeButton("Copy paths", text, border, false);
            copy.Margin = new Thickness(8, 0, 0, 0);
            copy.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(string.Join(Environment.NewLine,
                        folders.Count > 0 ? folders : files));
                }
                catch (Exception)
                {
                    // Clipboard can be locked by another process; nothing else to do.
                }
            };

            buttons.Children.Add(copy);

            Button close = MakeButton("Close", accent, accent, true);
            close.Margin = new Thickness(8, 0, 0, 0);
            close.Click += (_, _) => window.DialogResult = true;

            buttons.Children.Add(close);
            stack.Children.Add(buttons);

            root.Child = stack;
            window.Content = root;

            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    window.DialogResult = false;
                }
            };

            window.ShowDialog();
        }

        private static Button MakeButton(string label, Brush foreground, Brush borderBrush, bool filled)
        {
            return new Button
            {
                Content = label,
                Foreground = filled ? ThemeService.Get("AccentInkBrush") : foreground,
                Background = filled ? borderBrush : Brushes.Transparent,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 5, 14, 5),
                FontSize = 12,
                Cursor = Cursors.Hand,
                Focusable = false
            };
        }
    }
}
