using System;
using System.Windows;
using System.Windows.Controls;
using WmpDark.Playback;

namespace WmpDark
{
    /// <summary>Small settings dialog for the original AM Radio mode (no third-party assets/presets).</summary>
    internal sealed class AmRadioWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly CheckBox _enabled;
        private readonly Slider _tuning;
        private readonly Slider _mix;
        private readonly Slider _room;
        private readonly ComboBox _preset;
        private readonly TextBlock _status;

        public AmRadioWindow(AppSettings settings)
        {
            _settings = settings;
            Title = "AM Radio";
            Width = 420;
            Height = 320;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = System.Windows.Media.Brushes.Black;
            Foreground = System.Windows.Media.Brushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new TextBlock { Text = "Original AM radio effect (procedural)", Opacity = 0.8, Margin = new Thickness(0,0,0,12), TextWrapping = TextWrapping.Wrap });

            _enabled = new CheckBox { Content = "Enabled", IsChecked = _settings.AmRadioEnabled, Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0,0,0,10) };
            root.Children.Add(_enabled);

            root.Children.Add(new TextBlock { Text = "Tuning offset (0 = tuned, 1 = off-tune/static)" });
            _tuning = MakeSlider(0, 1, _settings.AmRadioTuning);
            root.Children.Add(_tuning);

            root.Children.Add(new TextBlock { Text = "Mix %" });
            _mix = MakeSlider(0, 100, _settings.AmRadioMix);
            root.Children.Add(_mix);

            root.Children.Add(new TextBlock { Text = "Room / distance %" });
            _room = MakeSlider(0, 100, _settings.AmRadioRoom);
            root.Children.Add(_room);

            root.Children.Add(new TextBlock { Text = "Radio profile (original)" , Margin = new Thickness(0,6,0,2)});
            _preset = new ComboBox { SelectedIndex = Math.Clamp(_settings.AmRadioPreset, 0, 2), Margin = new Thickness(0,0,0,10) };
            _preset.Items.Add("Table");
            _preset.Items.Add("Portable");
            _preset.Items.Add("Car");
            root.Children.Add(_preset);

            _status = new TextBlock { Opacity = 0.8, Margin = new Thickness(0,4,0,10) };
            root.Children.Add(_status);
            UpdateStatus();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "OK", Width = 80, Margin = new Thickness(0,0,8,0), IsDefault = true };
            ok.Click += (_, _) => { Apply(); DialogResult = true; };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);

            Content = root;

            _tuning.ValueChanged += (_, _) => UpdateStatus();
            _mix.ValueChanged += (_, _) => UpdateStatus();
            _room.ValueChanged += (_, _) => UpdateStatus();
            _preset.SelectionChanged += (_, _) => UpdateStatus();
        }

        private static Slider MakeSlider(double min, double max, double value)
        {
            return new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Margin = new Thickness(0,2,0,8) };
        }

        private void UpdateStatus()
        {
            _status.Text = $"tuning={_tuning.Value:0.00} mix={_mix.Value:0}% room={_room.Value:0}% preset={(AmRadioPreset)Math.Clamp(_preset.SelectedIndex,0,2)}";
        }

        private void Apply()
        {
            _settings.AmRadioEnabled = _enabled.IsChecked == true;
            _settings.AmRadioTuning = _tuning.Value;
            _settings.AmRadioMix = _mix.Value;
            _settings.AmRadioRoom = _room.Value;
            _settings.AmRadioPreset = Math.Clamp(_preset.SelectedIndex, 0, 2);
        }
    }
}
