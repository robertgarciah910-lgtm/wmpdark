using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WmpDark
{
    /// <summary>One indexed root, as shown in the folder manager.</summary>
    internal sealed class LibraryFolderInfo
    {
        public string Path { get; set; } = string.Empty;

        public int Tracks { get; set; }

        public bool Missing { get; set; }
    }

    /// <summary>
    /// The library's folder list, so the user decides what gets indexed instead of the app
    /// picking a root. Adding and removing go through the owner's callbacks, which also update
    /// the index and the cache.
    /// </summary>
    internal static class LibraryFoldersWindow
    {
        public static void Show(
            Window owner,
            Func<List<LibraryFolderInfo>> folders,
            Action addFolder,
            Action<string> removeFolder)
        {
            Brush bg = ThemeService.Get("SurfaceAltBrush");
            Brush border = ThemeService.Get("BorderBrush2");
            Brush text = ThemeService.Get("TextBrush");
            Brush dim = ThemeService.Get("TextDimBrush");
            Brush warn = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x60));
            Brush accent = ThemeService.Get("AccentBrush");

            var window = new Window
            {
                Title = "Library folders",
                Owner = owner,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                SizeToContent = SizeToContent.Height,
                Width = 700,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false
            };

            var list = new StackPanel();

            var scroll = new ScrollViewer
            {
                Content = list,
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 12, 0, 14)
            };

            void Rebuild()
            {
                list.Children.Clear();

                List<LibraryFolderInfo> items = folders();

                if (items.Count == 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "The library has no folders. Use Add folder to choose what gets indexed.",
                        Foreground = dim,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 4)
                    });

                    return;
                }

                foreach (LibraryFolderInfo folder in items)
                {
                    list.Children.Add(BuildRow(folder));
                }
            }

            FrameworkElement BuildRow(LibraryFolderInfo folder)
            {
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 7) };

                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var path = new TextBlock
                {
                    Text = folder.Path,
                    Foreground = text,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = folder.Path
                };
                Grid.SetColumn(path, 0);

                var count = new TextBlock
                {
                    Text = folder.Missing
                        ? "folder missing"
                        : folder.Tracks == 1 ? "1 track" : folder.Tracks + " tracks",
                    Foreground = folder.Missing ? warn : dim,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 12, 0)
                };
                Grid.SetColumn(count, 1);

                Button remove = MakeButton("Remove", dim, border, false);
                remove.ToolTip = "Stop indexing this folder and drop its tracks from the library";
                remove.Click += (_, _) =>
                {
                    removeFolder(folder.Path);
                    Rebuild();
                };
                Grid.SetColumn(remove, 2);

                grid.Children.Add(path);
                grid.Children.Add(count);
                grid.Children.Add(remove);

                return grid;
            }

            Button MakeButton(string label, Brush foreground, Brush borderBrush, bool filled)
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

            var add = MakeButton("Add folder\u2026", accent, accent, true);
            var close = MakeButton("Close", text, border, false);
            close.Margin = new Thickness(10, 0, 0, 0);

            add.Click += (_, _) =>
            {
                addFolder();
                Rebuild();
            };
            close.Click += (_, _) => window.Close();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            buttons.Children.Add(add);
            buttons.Children.Add(close);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Library folders",
                Foreground = text,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Only these folders are indexed, including their subfolders. "
                       + "Remove a folder to drop its tracks from the library; the files stay on disk.",
                Foreground = dim,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0)
            });
            stack.Children.Add(scroll);
            stack.Children.Add(buttons);

            window.Content = new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(20, 16, 20, 16),
                Child = stack
            };

            // Counts move while a scan runs, so keep the list live.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => Rebuild();
            window.Closed += (_, _) => timer.Stop();

            Rebuild();
            timer.Start();

            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    window.Close();
                }
            };

            window.ShowDialog();
        }
    }
}
