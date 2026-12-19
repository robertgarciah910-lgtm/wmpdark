using System;
using System.Windows.Threading;

namespace WmpDark
{
    /// <summary>
    /// MediaMonkey-style sleep timer: counts down, fades the last ten seconds, then stops
    /// playback and puts the volume back where the user left it.
    /// </summary>
    public partial class MainWindow
    {
        private const int SleepFadeSeconds = 10;

        private DispatcherTimer? _sleepTimer;
        private int _sleepSecondsLeft;
        private int _sleepBaseVolume;

        internal bool SleepTimerRunning => _sleepTimer is not null;

        internal string SleepTimerText =>
            _sleepTimer is null ? string.Empty : FormatSleep(_sleepSecondsLeft);

        internal void StartSleepTimer(int minutes)
        {
            CancelSleepTimer(silent: true);

            if (minutes <= 0)
            {
                StatusText.Text = "Sleep timer needs at least one minute";
                return;
            }

            _sleepBaseVolume = _volume;
            _sleepSecondsLeft = minutes * 60;

            _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _sleepTimer.Tick += SleepTimer_Tick;
            _sleepTimer.Start();

            StatusText.Text = "Sleep timer: " + FormatSleep(_sleepSecondsLeft);
        }

        internal void CancelSleepTimer(bool silent = false)
        {
            if (_sleepTimer is null)
            {
                return;
            }

            _sleepTimer.Stop();
            _sleepTimer.Tick -= SleepTimer_Tick;
            _sleepTimer = null;

            if (_volume != _sleepBaseVolume && VolumeSlider is not null)
            {
                VolumeSlider.Value = _sleepBaseVolume;
            }

            if (!silent)
            {
                StatusText.Text = "Sleep timer cancelled";
            }
        }

        private void SleepTimer_Tick(object? sender, EventArgs e)
        {
            _sleepSecondsLeft--;

            if (_sleepSecondsLeft <= 0)
            {
                CancelSleepTimer(silent: true);
                PlayerStop();
                _lastState = -1;
                StatusText.Text = "Sleep timer stopped playback";
                return;
            }

            if (_sleepSecondsLeft <= SleepFadeSeconds)
            {
                int faded = (int)Math.Round(_sleepBaseVolume * _sleepSecondsLeft / (double)SleepFadeSeconds);

                if (VolumeSlider is not null && (int)Math.Round(VolumeSlider.Value) != faded)
                {
                    VolumeSlider.Value = faded;
                }
            }

            StatusText.Text = "Sleep timer: " + FormatSleep(_sleepSecondsLeft);
        }

        private static string FormatSleep(int seconds)
        {
            int minutes = Math.Max(0, seconds) / 60;
            int rest = Math.Max(0, seconds) % 60;

            return minutes + ":" + rest.ToString("00") + " left";
        }
    }
}
