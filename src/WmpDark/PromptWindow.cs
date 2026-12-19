using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WmpDark
{
    /// <summary>Minimal dark text prompt, used for "Open URL".</summary>
    internal static class PromptWindow
    {
        public static string? Ask(Window owner, string title, string caption, string initial)
        {
            var window = new Window
            {
                Title = title,
                Owner = owner,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                SizeToContent = SizeToContent.Height,
                Width = 520,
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
                Text = caption,
                Foreground = dim,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var box = new TextBox
            {
                Text = initial,
                Foreground = text,
                Background = ThemeService.Get("SurfaceBrush"),
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CaretBrush = accent,
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 14)
            };

            stack.Children.Add(box);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var cancel = MakeButton("Cancel", text, border, false);
            var ok = MakeButton("Open", accent, accent, true);
            ok.Margin = new Thickness(8, 0, 0, 0);

            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            stack.Children.Add(buttons);
            root.Child = stack;
            window.Content = root;

            cancel.Click += (_, _) => window.DialogResult = false;
            ok.Click += (_, _) => window.DialogResult = true;
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) window.DialogResult = true;
                else if (e.Key == Key.Escape) window.DialogResult = false;
            };

            window.Loaded += (_, _) =>
            {
                box.Focus();
                box.SelectAll();
            };

            bool? result = window.ShowDialog();
            return result == true ? box.Text.Trim() : null;
        }

        private static Button MakeButton(string label, Brush foreground, Brush borderBrush, bool filled)
        {
            var button = new Button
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

            return button;
        }
    }
}
