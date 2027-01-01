using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Polyline = System.Windows.Shapes.Polyline;
using WmpDark.Metadata;
using WmpDark.Playback;
using WmpDark.Tools;

namespace WmpDark
{
    /// <summary>
    /// Glue between the shell, the native audio engine and the Tools window. Kept in its
    /// own partial so the original transport code stays readable.
    /// </summary>
    public partial class MainWindow
    {
        private readonly AppSettings _settings = SettingsStore.Current;
        private NativePlayer? _native;
        private bool _nativeActive;
        private int _queuedIndex = -1;
        private ToolsWindow? _toolsWindow;

        private readonly StringBuilder _transportTrace = new();
        private readonly object _transportTraceGate = new object();

        /// <summary>Where the transport log lives between sessions, capped at 128 KB.</summary>
        private static readonly string TransportLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WmpDark",
            "transport.log");

        private const long TransportLogLimit = 128 * 1024;

        private void TraceLine(string line)
        {
            string text = DateTime.Now.ToString("HH:mm:ss.fff") + " " + line;

            lock (_transportTraceGate)
            {
                if (_transportTrace.Length < 64 * 1024)
                {
                    _transportTrace.AppendLine(text);
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(TransportLogPath)!);

                    var info = new FileInfo(TransportLogPath);
                    if (info.Exists && info.Length > TransportLogLimit)
                    {
                        string previous = TransportLogPath + ".old";
                        File.Delete(previous);
                        File.Move(TransportLogPath, previous);
                    }

                    File.AppendAllText(TransportLogPath, text + Environment.NewLine);
                }
                catch (Exception)
                {
                    // Logging must never break playback.
                }
            }
        }

        private string TraceText()
        {
            lock (_transportTraceGate)
            {
                return _transportTrace.ToString();
            }
        }

        private DispatcherTimer? _waveTimer;
        private Polyline? _waveLine;
        private readonly float[] _waveBuffer = new float[1024];

        private void InitializeProFeatures()
        {
            _native = new NativePlayer();
            _native.Trace = TraceLine;
            _native.HiResOutput = _settings.HiResOutput;
            _native.Host = AudioHosts.Parse(_settings.AudioHost);
            _native.Ended += Native_Ended;
            _native.TrackAdvanced += Native_TrackAdvanced;
            _native.Volume = _volume;
            _native.ApplyEqualizer(_settings.Equalizer);
            // Mutual exclusion: FM and AM are independent original effects; keep one active to avoid muddled output.
            if (_settings.FmKpasEnabled && _settings.AmRadioEnabled) _settings.AmRadioEnabled = false;
            _native.ApplyFmKpas(_settings.FmKpasEnabled);
            _native.ApplyAmRadio(_settings.AmRadioEnabled, BuildAmRadioOptions());
            UpdateFmKpasVisual();
            UpdateAmRadioVisual();

            BuildWaveform();

            _waveTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(66)
            };
            _waveTimer.Tick += (_, _) => DrawWaveform();

            UpdateEngineLabel();

            UpdatePartyMode();
        }

        private void UpdateEngineLabel()
        {
            AudioHost host = AudioHosts.Parse(_settings.AudioHost);

            EngineLabel.Text = !_settings.NativeAudio
                ? "Engine: wmp.dll (Windows Media Player 12)"
                : _settings.HiResOutput && host == AudioHost.Wasapi
                    ? "Engine: WASAPI exclusive (hi-res, EQ at source rate) · WMP for video/other"
                    : "Engine: " + AudioHosts.Label(host) + " · WMP for video/other";
        }

        /// <summary>
        /// The audio host the samples actually go through: the host chosen in Settings
        /// (WASAPI shared, DirectSound or MME) with the name the device reported, WASAPI
        /// exclusive on the hi-res path, and the WMP engine when native audio is off.
        /// </summary>
        private string OutputHostText
        {
            get
            {
                if (!_settings.NativeAudio)
                {
                    return "WMP engine (WASAPI shared)";
                }

                string name = _native?.OutputName ?? string.Empty;

                return name.Length > 0 ? name : "WASAPI / WaveOut";
            }
        }

        /// <summary>
        /// Fills the status bar's technical line for one file: container, codec, bit depth,
        /// sample rate, channels and bitrate, with the output host in its tooltip. Called on
        /// every track change, so the line always describes what is playing now.
        /// </summary>
        private void UpdateFormatLabel(string? path)
        {
            AudioFormat? format = string.IsNullOrEmpty(path) ? null : AudioFormat.TryRead(path);

            if (format is null)
            {
                FormatLabel.Text = string.Empty;
                FormatLabel.ToolTip = null;
                return;
            }

            string line = format.Describe();
            FormatLabel.Text = line;
            FormatLabel.ToolTip = line + Environment.NewLine + path + Environment.NewLine +
                                  "Output: " + OutputHostText;
        }

        // ==================== player abstraction ====================

        private int PlayerState => _nativeActive && _native is not null ? _native.PlayState : _engine?.PlayState ?? 0;

        private double PlayerPosition => _nativeActive && _native is not null ? _native.Position : _engine?.Position ?? 0;

        private double PlayerDuration => _nativeActive && _native is not null ? _native.Duration : _engine?.Duration ?? 0;

        private string PlayerUrl =>
            _nativeActive && _native is not null ? _native.CurrentPath : _engine?.CurrentUrl ?? string.Empty;

        private string PlayerTitle
        {
            get
            {
                if (_nativeActive)
                {
                    return CurrentTrack()?.Title ?? string.Empty;
                }

                return _engine?.CurrentTitle ?? string.Empty;
            }
        }

        private string PlayerArtist
        {
            get
            {
                if (_nativeActive)
                {
                    return CurrentTrack()?.Artist ?? string.Empty;
                }

                return _engine?.CurrentArtist ?? string.Empty;
            }
        }

        private Track? CurrentTrack()
        {
            return _currentIndex >= 0 && _currentIndex < _tracks.Count ? _tracks[_currentIndex] : null;
        }

        /// <summary>
        /// Opens a file in the native engine when it can handle it, otherwise WMP.
        /// <paramref name="fadeIn"/> is true only when the listener starts a track;
        /// automatic hand-offs must not ramp the volume.
        /// </summary>
        private void PlayerOpen(string path, bool fadeIn = true)
        {
            _queuedIndex = -1;
            TraceLine("main.open path='" + Path.GetFileName(path) + "' fade=" + fadeIn +
                      " nativeActiveBefore=" + _nativeActive + " stateBefore=" + PlayerState);

            if (_settings.NativeAudio && _native is not null && NativePlayer.CanPlay(path))
            {
                _engine?.Stop();

                _native.Volume = _volume;
                _native.Mute = _muted;
                _native.ApplyEqualizer(_settings.Equalizer);
                _native.TrackGainDb = TrackGain(path);

                if (_native.Open(path, 0, fadeIn))
                {
                    _nativeActive = true;
                    StartWaveTimer();
                    return;
                }

                _nativeActive = false;

                if (_native.LastError.Length > 0)
                {
                    StatusText.Text = "Native engine could not open that file; using WMP.";
                }
            }

            _native?.Stop();
            _nativeActive = false;
            StopWaveTimer();

            _engine?.Open(path);
            _engine?.Play();
        }

        private void PlayerPause()
        {
            TraceLine("main.pause state=" + PlayerState + " pos=" + PlayerPosition.ToString("0.00") +
                      " nativeActive=" + _nativeActive);

            if (_nativeActive)
            {
                _native?.Pause();
            }
            else
            {
                _engine?.Pause();
            }
        }

        private void PlayerResume()
        {
            TraceLine("main.resume state=" + PlayerState + " pos=" + PlayerPosition.ToString("0.00") +
                      " nativeActive=" + _nativeActive);

            if (_nativeActive)
            {
                _native?.Play();
            }
            else
            {
                _engine?.Play();
            }
        }

        private void PlayerStop()
        {
            TraceLine("main.stop state=" + PlayerState + " pos=" + PlayerPosition.ToString("0.00") +
                      " url='" + PlayerUrl + "'");
            _native?.Stop();
            _nativeActive = false;
            _queuedIndex = -1;
            StopWaveTimer();
            _engine?.Stop();
        }

        private void PlayerSeek(double seconds)
        {
            if (_nativeActive)
            {
                _native?.Seek(seconds);
            }
            else
            {
                _engine?.Seek(seconds);
            }
        }

        private void PlayerSetVolume(int volume)
        {
            if (_nativeActive)
            {
                _native!.Volume = volume;
            }

            if (_engine is not null)
            {
                _engine.Volume = volume;
            }
        }

        private void PlayerSetMute(bool mute)
        {
            if (_nativeActive)
            {
                _native!.Mute = mute;
            }

            if (_engine is not null)
            {
                _engine.Mute = mute;
            }
        }

        private void PlayerSetEqualizer()
        {
            _native?.ApplyEqualizer(_settings.Equalizer);
        }

        // ==================== native engine events ====================

        private void Native_Ended(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(OnMediaEnded));
        }

        private void Native_TrackAdvanced(object? sender, EventArgs e)
        {
            if (Dispatcher.HasShutdownStarted)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(OnNativeTrackAdvanced));
        }

        /// <summary>
        /// The engine crossed into the pre-queued track on its own. The audio never
        /// stopped, so this only updates the index and the now-playing surface.
        /// </summary>
        private void OnNativeTrackAdvanced()
        {
            TraceLine("main.trackAdvanced queued=" + _queuedIndex + " nativePath='" +
                      System.IO.Path.GetFileName(_native?.CurrentPath ?? string.Empty) + "'");

            int index = _queuedIndex;
            _queuedIndex = -1;

            if (_native is null)
            {
                return;
            }

            // The queue can change while the previous track plays, so trust the path the
            // engine actually moved to over the index it was given earlier.
            string path = _native.CurrentPath;

            if (index < 0 || index >= _tracks.Count
                || !string.Equals(_tracks[index].Path, path, StringComparison.OrdinalIgnoreCase))
            {
                index = -1;

                for (int i = 0; i < _tracks.Count; i++)
                {
                    if (string.Equals(_tracks[i].Path, path, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
            }

            if (index < 0)
            {
                return;
            }

            _currentIndex = index;
            _lastState = -1;
            TrackStatsStore.CountPlay(_tracks[index].Path);
            ShowCurrentTrack(index);
            QueueContinuation();
        }

        /// <summary>
        /// Hands the engine the track that will follow the current one, so a live album
        /// runs straight through. Anything that picks its next track only when the
        /// current one ends (shuffle, Auto DJ, repeat-one) is left to the normal path.
        /// </summary>
        private void QueueContinuation()
        {
            _queuedIndex = -1;

            if (!_nativeActive || _native is null || _currentIndex < 0 || _tracks.Count == 0)
            {
                return;
            }

            if (_settings.AutoDj || _shuffle || _repeat == 2)
            {
                return;
            }

            int next = _currentIndex + 1;
            if (next >= _tracks.Count)
            {
                next = _repeat == 1 ? 0 : -1;
            }

            if (next < 0 || next >= _tracks.Count)
            {
                return;
            }

            string path = _tracks[next].Path;
            if (!NativePlayer.CanPlay(path))
            {
                return;
            }

            if (_native.QueueNext(path, TrackGain(path)))
            {
                _queuedIndex = next;
            }
        }

        private void BuildWaveform()
        {
            _waveLine = new Polyline
            {
                StrokeThickness = 1.6,
                Opacity = 0.9,
                StrokeLineJoin = PenLineJoin.Round
            };

            _waveLine.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");

            WaveCanvas.Children.Add(_waveLine);
        }

        private void StartWaveTimer()
        {
            _waveTimer?.Start();
            DrawWaveform();
        }

        private void StopWaveTimer()
        {
            _waveTimer?.Stop();

            if (_waveLine is not null)
            {
                _waveLine.Points = new PointCollection();
            }
        }

        private void DrawWaveform()
        {
            if (!_nativeActive || _native is null || _waveLine is null)
            {
                return;
            }

            double width = WaveCanvas.ActualWidth;
            double height = WaveCanvas.ActualHeight;

            if (width < 20 || height < 10)
            {
                return;
            }

            _native.ReadWaveform(_waveBuffer);

            const int points = 260;
            int step = Math.Max(1, _waveBuffer.Length / points);
            var collection = new PointCollection(points);
            double middle = height / 2.0;

            for (int i = 0; i < points; i++)
            {
                float sample = _waveBuffer[Math.Min(i * step, _waveBuffer.Length - 1)];
                double y = middle - Math.Clamp(sample, -1f, 1f) * middle * 0.92;
                collection.Add(new Point(width * i / (points - 1.0), y));
            }

            _waveLine.Points = collection;
        }

        // ==================== appearance ====================

        /// <summary>Mirrors the active palette in the caption row and the window title.</summary>
        internal void RefreshThemeChrome()
        {
            ThemePalette palette = ThemeService.Current;
            TitleThemeLabel.Text = palette.Tag;
            Title = Loc.T("Media Player") + " - " + palette.Name;
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var window = new AboutWindow { Owner = this };
            window.ShowDialog();
        }

        private void Theme_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };

            foreach (ThemePalette palette in ThemeService.Palettes)
            {
                var item = new MenuItem
                {
                    Header = (palette.Name == ThemeService.Current.Name ? "\u2713  " : "     ") + palette.Name,
                    Style = (Style)FindResource("DarkMenuItem"),
                    Tag = palette,
                    ToolTip = palette.Description
                };

                item.Click += ThemeMenu_Click;
                menu.Items.Add(item);
            }

            if (sender is UIElement anchor)
            {
                menu.PlacementTarget = anchor;
            }

            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void ThemeMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: ThemePalette palette })
            {
                return;
            }

            ThemeService.Apply(palette);
            _settings.Theme = palette.Name;
            SettingsStore.Save(_settings);
            RefreshThemeChrome();
            StatusText.Text = "Palette: " + palette.Name;
        }

        /// <summary>
        /// <c>--langtest &lt;report&gt;</c>: opens the Tools window once, switches the interface
        /// through every language and records what the navigation actually shows. Proves
        /// that a switch reaches an already-open window without a restart.
        /// </summary>
        private void RunLanguageTest(string reportPath)
        {
            var report = new StringBuilder();
            string original = Loc.Requested;

            try
            {
                var window = new ToolsWindow(this, _settings);
                window.Show();
                window.UpdateLayout();
                report.AppendLine("tools=ok");

                foreach (UiLanguage language in Loc.Languages)
                {
                    Loc.Initialize(language.Code);
                    window.UpdateLayout();

                    string expected = Loc.T("Tag & metadata");
                    string actual = window.FirstNavText;
                    string expectedTitle = Loc.T("Tools - Media Player Dark");
                    string label = language.Code.Length == 0 ? "system" : language.Code;

                    // The caption proves the walker reaches Window.Title, not just the tree.
                    report.AppendLine("lang '" + label + "'=" + (actual == expected ? "ok" : "MISMATCH") +
                                      " nav='" + actual + "' expected='" + expected + "'" +
                                      " title='" + window.Title + "' titleok=" +
                                      (window.Title == expectedTitle ? "true" : "false"));

                    // Pictures of the Settings panel: German for the longest words, Arabic
                    // for the mirrored layout, Chinese for the fallback font.
                    if (language.Code == "de" || language.Code == "ar" || language.Code == "zh")
                    {
                        string picture = reportPath + "." + language.Code + ".png";

                        try
                        {
                            window.SelectTool(9);
                            CaptureWindow(window, picture);
                            report.AppendLine("capture=" + picture + " dir=" +
                                              (window.FlowDirection == FlowDirection.LeftToRight ? "ltr" : "rtl"));
                        }
                        catch (Exception captureError)
                        {
                            report.AppendLine("capture=FAILED " + captureError.Message);
                        }
                    }
                }

                Loc.Initialize(original);
                window.UpdateLayout();
                report.AppendLine("restore='" + window.FirstNavText + "'");
                report.AppendLine(Loc.Report());

                window.Close();
            }
            catch (Exception ex)
            {
                report.AppendLine("langtest=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Loc.Initialize(original);
            }

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown();
        }

        /// <summary>Renders a window's client area to a PNG for visual review.</summary>
        // ==================== hi-res diagnostic ====================

        /// <summary>
        /// <c>--transporttest &lt;report&gt;</c> drives the real transport handlers — the same
        /// methods the Play/Pause, Stop and resume paths call — and proves that pause holds
        /// the position, resume continues and stop ends playback. It runs in whatever
        /// settings.json says, so with hi-res on it exercises the exclusive device.
        /// </summary>
        internal async void RunTransportTest(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-transport-" + Guid.NewGuid().ToString("N"));

            bool pauseOk = false;
            bool resumeOk = false;
            bool stopOk = false;

            try
            {
                Directory.CreateDirectory(folder);
                string wav = WriteSineWav(Path.Combine(folder, "transport-44k.wav"), 44100, 16, 12);

                PlayerOpen(wav);
                await Task.Delay(900);

                int opened = PlayerState;
                report.AppendLine("config hiRes=" + _settings.HiResOutput + " native=" + _nativeActive +
                                  " engine=" + (_engine is null ? "missing" : "ok"));
                report.AppendLine("opened=" + (opened == 3) + " state=" + opened +
                                  " exclusive=" + (_native?.OutputExclusive ?? false) +
                                  " rate=" + (_native?.OutputSampleRate ?? 0) +
                                  " dsp=" + (_native?.DspActive ?? false) +
                                  " output='" + (_native?.OutputName ?? string.Empty) + "'");

                // Pause through the same call the button makes, then watch the clock.
                TogglePlay();
                await Task.Delay(300);
                double held = PlayerPosition;
                int paused = PlayerState;
                await Task.Delay(700);
                double drift = Math.Abs(PlayerPosition - held);

                pauseOk = opened == 3 && paused == 2 && PlayerState == 2 && drift < 0.1;
                report.AppendLine("pause=" + (pauseOk ? "PASS" : "FAILED") + " state=" + paused +
                                  " drift=" + drift.ToString("0.00") + "s");

                TogglePlay();
                await Task.Delay(700);
                double after = PlayerPosition;
                int resumed = PlayerState;

                resumeOk = resumed == 3 && after > held + 0.2;
                report.AppendLine("resume=" + (resumeOk ? "PASS" : "FAILED") + " state=" + resumed +
                                  " pos=" + after.ToString("0.00"));

                PlayerStop();
                _lastState = -1;
                await Task.Delay(400);
                int stopped = PlayerState;

                stopOk = stopped != 3 && string.IsNullOrEmpty(PlayerUrl);
                report.AppendLine("stop=" + (stopOk ? "PASS" : "FAILED") + " state=" + stopped +
                                  " url='" + PlayerUrl + "' native=" + _nativeActive);
            }
            catch (Exception ex)
            {
                report.AppendLine("transport=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }
            }

            bool pass = pauseOk && resumeOk && stopOk;
            report.AppendLine("transport=" + (pass ? "PASS" : "FAILED") +
                              " pause=" + pauseOk + " resume=" + resumeOk + " stop=" + stopOk);

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>
        /// <c>--hiratestest &lt;report&gt;</c>: proves the hi-res path keeps the file's own
        /// rate, takes the device exclusively, leaves the DSP out while the curve is flat,
        /// carries the equaliser at the source rate when it is not, falls back honestly when
        /// a rate is refused, and that the normal engine still resamples to 48 kHz.
        /// </summary>
        private void RunHiResTest(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-hires-" + Guid.NewGuid().ToString("N"));

            bool hiOk = false;
            bool cdOk = false;
            bool topOk = false;
            bool studioOk = false;
            bool fallbackOk = false;
            bool eqOk = false;

            string hiLine = string.Empty;
            string cdLine = string.Empty;
            string topLine = string.Empty;
            string studioLine = string.Empty;
            string fallbackLine = string.Empty;
            string eqLine = string.Empty;

            try
            {
                Directory.CreateDirectory(folder);

                string hi = WriteSineWav(Path.Combine(folder, "hi-96k-24.wav"), 96000, 24, 1.6);
                string cd = WriteSineWav(Path.Combine(folder, "cd-44k-16.wav"), 44100, 16, 1.0);
                string top = WriteSineWav(Path.Combine(folder, "top-192k-24.wav"), 192000, 24, 1.0);
                string refused = WriteSineWav(Path.Combine(folder, "rate-768k-24.wav"), 768000, 24, 0.4);

                // Hi-res: exclusive at 96 kHz, with nothing but the passthrough in the path.
                using (var hiRes = new NativePlayer { HiResOutput = true })
                {
                    bool opened = hiRes.Open(hi, 0, false);
                    Thread.Sleep(900);
                    double position = hiRes.Position;

                    hiLine = "opened=" + opened + " exclusive=" + hiRes.OutputExclusive +
                             " rate=" + hiRes.OutputSampleRate + " dsp=" + hiRes.DspActive +
                             " pos=" + position.ToString("0.00") + " output='" + hiRes.OutputName + "'" +
                             " fallback='" + hiRes.HiResFallbackReason + "'";

                    hiOk = opened && hiRes.OutputExclusive && hiRes.OutputSampleRate == 96000 &&
                           !hiRes.DspActive && position > 0.3;
                }

                // 44.1 kHz: the same path must not lift or drop the rate either.
                using (var cdPlayer = new NativePlayer { HiResOutput = true })
                {
                    bool opened = cdPlayer.Open(cd, 0, false);
                    Thread.Sleep(600);

                    cdLine = "opened=" + opened + " exclusive=" + cdPlayer.OutputExclusive +
                             " rate=" + cdPlayer.OutputSampleRate + " dsp=" + cdPlayer.DspActive;

                    cdOk = opened && cdPlayer.OutputSampleRate == 44100 &&
                           cdPlayer.OutputExclusive && !cdPlayer.DspActive;
                }

                // The top rate a consumer endpoint advertises: the same path must take it.
                using (var topPlayer = new NativePlayer { HiResOutput = true })
                {
                    bool opened = topPlayer.Open(top, 0, false);
                    Thread.Sleep(600);

                    topLine = "opened=" + opened + " exclusive=" + topPlayer.OutputExclusive +
                              " rate=" + topPlayer.OutputSampleRate + " dsp=" + topPlayer.DspActive +
                              " fallback='" + topPlayer.HiResFallbackReason + "'";

                    topOk = opened && topPlayer.OutputExclusive &&
                            topPlayer.OutputSampleRate == 192000 && !topPlayer.DspActive;
                }

                // The equaliser must ride the hi-res path: a non-flat curve has to put the
                // DSP in the path at the file's own rate instead of being skipped, which is
                // what made the EQ look dead whenever hi-res output was selected.
                using (var eqPlayer = new NativePlayer { HiResOutput = true })
                {
                    var curve = new EqualizerState { Enabled = true, Preset = "Custom" };
                    curve.Gains[5] = 12f;
                    eqPlayer.ApplyEqualizer(curve);

                    bool opened = eqPlayer.Open(cd, 0, false);
                    Thread.Sleep(600);

                    eqLine = "opened=" + opened + " exclusive=" + eqPlayer.OutputExclusive +
                             " rate=" + eqPlayer.OutputSampleRate + " dsp=" + eqPlayer.DspActive +
                             " eqInPath=" + eqPlayer.EqualizerInPath;

                    eqOk = opened && eqPlayer.OutputExclusive &&
                           eqPlayer.OutputSampleRate == 44100 &&
                           eqPlayer.EqualizerInPath && eqPlayer.DspActive;
                }

                // The normal engine keeps the old behaviour: 48 kHz and the DSP chain.
                using (var studio = new NativePlayer { HiResOutput = false })
                {
                    bool opened = studio.Open(hi, 0, false);
                    Thread.Sleep(500);

                    studioLine = "opened=" + opened + " rate=" + studio.OutputSampleRate +
                                 " exclusive=" + studio.OutputExclusive + " dsp=" + studio.DspActive;

                    studioOk = opened && studio.OutputSampleRate == 48000 && studio.DspActive;
                }

                // A rate no endpoint advertises: it must decline and say so, not throw and
                // not silently pretend the device took it.
                using (var impossible = new NativePlayer { HiResOutput = true })
                {
                    bool opened = impossible.Open(refused, 0, false);
                    Thread.Sleep(500);

                    fallbackLine = "opened=" + opened + " rate=" + impossible.OutputSampleRate +
                                   " exclusive=" + impossible.OutputExclusive +
                                   " dsp=" + impossible.DspActive +
                                   " reason='" + impossible.HiResFallbackReason + "'";

                    fallbackOk = opened && impossible.OutputSampleRate != 768000 &&
                                 impossible.HiResFallbackReason.Length > 0;
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("hires=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Temp files only.
                }
            }

            bool pass = hiOk && cdOk && topOk && studioOk && fallbackOk && eqOk;

            report.AppendLine("hires96=" + (hiOk ? "ok" : "FAILED") + " " + hiLine);
            report.AppendLine("hires44=" + (cdOk ? "ok" : "FAILED") + " " + cdLine);
            report.AppendLine("hires192=" + (topOk ? "ok" : "FAILED") + " " + topLine);
            report.AppendLine("hiresStudio=" + (studioOk ? "ok" : "FAILED") + " " + studioLine);
            report.AppendLine("hiresFallback=" + (fallbackOk ? "ok" : "FAILED") + " " + fallbackLine);
            report.AppendLine("hiresEq=" + (eqOk ? "ok" : "FAILED") + " " + eqLine);
            report.AppendLine(pass
                ? "hiRes=PASS exclusive='44.1/96/192 kHz, DSP bypassed when flat' studio='48 kHz' eq='in path at source rate' fallback=graceful"
                : "hiRes=FAILED 96k=" + hiOk + " 44k=" + cdOk + " 192k=" + topOk +
                  " studio=" + studioOk + " fallback=" + fallbackOk + " eq=" + eqOk);

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            // The exit code carries the verdict, so a scripted run cannot read a PASS
            // off a report and miss that a check failed.
            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>
        /// <c>--cfatest &lt;report&gt;</c>: proves the player can actually create a file in the
        /// folder its library lives in. Windows' controlled folder access is the usual reason
        /// it cannot, so the report names that state and the executable a fix would allow.
        /// </summary>
        private void RunFolderAccessTest(string reportPath)
        {
            var report = new StringBuilder();

            string exe = Environment.ProcessPath ?? string.Empty;
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

            LibraryTrack? track = LibraryTracks.FirstOrDefault();
            if (track is not null)
            {
                string? trackFolder = Path.GetDirectoryName(track.Path);
                if (!string.IsNullOrEmpty(trackFolder) && Directory.Exists(trackFolder))
                {
                    folder = trackFolder!;
                }
            }

            bool enabled = FolderAccess.IsEnabled();

            // The Music root plus the folders the library actually scans: controlled folder
            // access protects the tree, so one refused folder is enough to fail. The switch
            // exists so the same check can be pointed at a folder that is known to refuse.
            var folders = new List<string> { folder };

            if (!string.IsNullOrEmpty(App.CfaFolder))
            {
                folders.Clear();
                folders.Add(App.CfaFolder);
            }
            else
            {
                try
                {
                    folders.AddRange(Directory.GetDirectories(folder).Take(3));
                }
                catch (Exception)
                {
                    // No subfolders to probe.
                }
            }

            bool writable = true;

            report.AppendLine("cfaEnabled=" + enabled);
            report.AppendLine("exe='" + exe + "'");

            foreach (string candidate in folders)
            {
                bool allowed = FolderAccess.CanWrite(candidate);
                writable &= allowed;
                report.AppendLine("probe '" + candidate + "'=" + allowed);
            }

            bool pass = writable;

            report.AppendLine("folder='" + folder + "' writable=" + writable +
                              " folderExists=" + Directory.Exists(folder));
            report.AppendLine(pass
                ? "controlledFolderAccess=PASS writes='tag folder accepts a file' enabled=" + enabled
                : "controlledFolderAccess=FAILED writable=False enabled=" + enabled +
                  " exe='" + exe + "'");

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>
        /// <c>--hosttest &lt;report&gt;</c>: opens the same generated WAV through each audio host
        /// the Settings list offers (WASAPI, DirectSound, MME), records which one the device
        /// actually took, and proves the hi-res switch stays a WASAPI-only exclusive path.
        /// </summary>
        private void RunHostTest(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-hosts-" + Guid.NewGuid().ToString("N"));

            bool wasapiOk = false;
            bool directOk = false;
            bool mmeOk = false;
            bool gateOk = false;

            string wasapiLine = string.Empty;
            string directLine = string.Empty;
            string mmeLine = string.Empty;
            string gateLine = string.Empty;

            try
            {
                Directory.CreateDirectory(folder);
                string wav = WriteSineWav(Path.Combine(folder, "host-44k-16.wav"), 44100, 16, 2.0);

                using (var player = new NativePlayer { Host = AudioHost.Wasapi })
                {
                    bool opened = player.Open(wav, 0, false);
                    Thread.Sleep(700);

                    wasapiLine = HostLine(player, opened);
                    wasapiOk = opened && player.Position > 0.2 &&
                               player.OutputName.StartsWith("WASAPI", StringComparison.Ordinal);
                }

                using (var player = new NativePlayer { Host = AudioHost.DirectSound })
                {
                    bool opened = player.Open(wav, 0, false);
                    Thread.Sleep(700);

                    directLine = HostLine(player, opened);
                    directOk = opened && player.Position > 0.2 &&
                               player.OutputName.StartsWith("DirectSound", StringComparison.Ordinal);
                }

                using (var player = new NativePlayer { Host = AudioHost.Mme })
                {
                    bool opened = player.Open(wav, 0, false);
                    Thread.Sleep(700);

                    mmeLine = HostLine(player, opened);
                    mmeOk = opened && player.Position > 0.2 &&
                            player.OutputName.StartsWith("MME", StringComparison.Ordinal);
                }

                // The hi-res switch is exclusive WASAPI. On a legacy host it must not try
                // exclusive mode even while it is on: the shared 48 kHz chain still runs.
                using (var player = new NativePlayer { Host = AudioHost.DirectSound, HiResOutput = true })
                {
                    bool opened = player.Open(wav, 0, false);
                    Thread.Sleep(600);

                    gateLine = HostLine(player, opened);
                    gateOk = opened && !player.OutputExclusive && player.OutputSampleRate == 48000 &&
                             player.OutputName.StartsWith("DirectSound", StringComparison.Ordinal);
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("hosts=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Temp files only.
                }
            }

            bool pass = wasapiOk && directOk && mmeOk && gateOk;

            report.AppendLine("hostWasapi=" + (wasapiOk ? "ok" : "FAILED") + " " + wasapiLine);
            report.AppendLine("hostDirectSound=" + (directOk ? "ok" : "FAILED") + " " + directLine);
            report.AppendLine("hostMme=" + (mmeOk ? "ok" : "FAILED") + " " + mmeLine);
            report.AppendLine("hostHiResGate=" + (gateOk ? "ok" : "FAILED") + " " + gateLine);
            report.AppendLine(pass
                ? "outputHost=PASS wasapi='WASAPI shared' directsound='DirectSound' mme='MME (WinMM)' hiRes='WASAPI only'"
                : "outputHost=FAILED wasapi=" + wasapiOk + " directsound=" + directOk +
                  " mme=" + mmeOk + " hiResGate=" + gateOk);

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        private static string HostLine(NativePlayer player, bool opened) =>
            "opened=" + opened + " output='" + player.OutputName + "'" +
            " exclusive=" + player.OutputExclusive + " rate=" + player.OutputSampleRate +
            " dsp=" + player.DspActive + " pos=" + player.Position.ToString("0.00") +
            " error='" + player.LastError + "'";

        /// <summary>
        /// <c>--volumetest &lt;report&gt;</c>: proves the transport's volume and mute reach the
        /// samples that leave the app — on the hi-res path (where Windows' per-app mixer is
        /// unavailable because the device is taken exclusively) and on the normal chain —
        /// and that leveling still rides only the normal chain.
        /// </summary>
        private void RunVolumeTest(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-volume-" + Guid.NewGuid().ToString("N"));

            bool hiOk = false;
            bool muteOk = false;
            bool liveOk = false;
            bool studioOk = false;

            string hiLine = string.Empty;
            string muteLine = string.Empty;
            string liveLine = string.Empty;
            string studioLine = string.Empty;

            try
            {
                Directory.CreateDirectory(folder);
                string wav = WriteSineWav(Path.Combine(folder, "volume-44k.wav"), 44100, 16, 2.4);

                using (var hiRes = new NativePlayer { HiResOutput = true })
                {
                    hiRes.Volume = 100;
                    bool opened = hiRes.Open(wav, 0, false);
                    Thread.Sleep(500);

                    float at100 = hiRes.AppliedGain;
                    hiRes.Volume = 40;
                    float at40 = hiRes.AppliedGain;
                    hiRes.Volume = 0;
                    float at0 = hiRes.AppliedGain;
                    double pos = hiRes.Position;

                    hiLine = "opened=" + opened + " exclusive=" + hiRes.OutputExclusive +
                             " rate=" + hiRes.OutputSampleRate + " stage=" + hiRes.VolumeStage +
                             " at100=" + GainText(at100) + " at40=" + GainText(at40) +
                             " at0=" + GainText(at0) + " pos=" + pos.ToString("0.00") +
                             " fallback='" + hiRes.HiResFallbackReason + "'";

                    hiOk = opened && hiRes.VolumeStage && Near(at100, 1f) && Near(at40, 0.4f) &&
                           Near(at0, 0f) && pos > 0.1;

                    hiRes.Volume = 70;
                    hiRes.Mute = true;
                    float muted = hiRes.AppliedGain;
                    hiRes.Mute = false;
                    float unmuted = hiRes.AppliedGain;

                    muteLine = "muteGain=" + GainText(muted) + " afterUnmute=" + GainText(unmuted) +
                               " hires=" + hiRes.HiResActive;

                    muteOk = Near(muted, 0f) && Near(unmuted, 0.7f);

                    // Changing volume must not tear the device down: the clock keeps moving.
                    double before = hiRes.Position;
                    Thread.Sleep(500);
                    double after = hiRes.Position;
                    int state = hiRes.PlayState;

                    liveLine = "state=" + state + " moved=" + (after - before).ToString("0.00") +
                               "s at=" + after.ToString("0.00");

                    liveOk = state == 3 && after > before + 0.15;
                }

                // The normal chain: volume, and leveling still multiplied in on top of it.
                using (var studio = new NativePlayer { HiResOutput = false })
                {
                    studio.Volume = 50;
                    studio.TrackGainDb = 0;
                    bool opened = studio.Open(wav, 0, false);
                    Thread.Sleep(400);

                    float flat = studio.AppliedGain;
                    studio.TrackGainDb = -6.0206;
                    float leveled = studio.AppliedGain;

                    studioLine = "opened=" + opened + " rate=" + studio.OutputSampleRate +
                                 " dsp=" + studio.DspActive + " flat=" + GainText(flat) +
                                 " leveled=" + GainText(leveled);

                    studioOk = opened && studio.VolumeStage && Near(flat, 0.5f) && Near(leveled, 0.25f);
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("volume=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Temp files only.
                }
            }

            bool pass = hiOk && muteOk && liveOk && studioOk;

            report.AppendLine("volumeHiRes=" + (hiOk ? "ok" : "FAILED") + " " + hiLine);
            report.AppendLine("volumeMute=" + (muteOk ? "ok" : "FAILED") + " " + muteLine);
            report.AppendLine("volumeLive=" + (liveOk ? "ok" : "FAILED") + " " + liveLine);
            report.AppendLine("volumeStudio=" + (studioOk ? "ok" : "FAILED") + " " + studioLine);
            report.AppendLine(pass
                ? "volume=PASS hiRes='volume/mute applied' studio='volume+leveling'"
                : "volume=FAILED hiRes=" + hiOk + " mute=" + muteOk + " live=" + liveOk +
                  " studio=" + studioOk);

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        private static bool Near(float value, float expected) => Math.Abs(value - expected) < 0.002f;

        private static string GainText(float value) => value < 0 ? "none" : value.ToString("0.000");

        /// <summary>A stereo sine WAV at an exact rate and bit depth, for the output tests.</summary>
        /// <summary>
        /// <c>--audiotest &lt;report&gt;</c>: writes WAVs whose format is known to the byte (CD
        /// 16-bit stereo, 24-bit 96 kHz stereo, 16-bit 8 kHz mono), reads them back through the
        /// same reader the status bar uses, checks every fact against the header that was just
        /// written, then plays two of them through the real UI and checks the status line names
        /// each one's format. Fails when the line is missing, stale or wrong.
        /// </summary>
        private async void RunAudioFormatTest(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-audio-" + Guid.NewGuid().ToString("N"));

            bool readerOk = true;
            bool labelOk = false;
            bool labelFollowsTrack = false;

            try
            {
                Directory.CreateDirectory(folder);

                // Long enough that the queue cannot advance to the next probe mid-measurement.
                string cd = WriteSineWav(Path.Combine(folder, "cd-44k-16.wav"), 44100, 16, 5);
                string hi = WriteSineWav(Path.Combine(folder, "hi-96k-24.wav"), 96000, 24, 5);
                string mono = WriteMonoWav(Path.Combine(folder, "mono-8k-16.wav"), 8000, 16);

                // Every header below was written by this run, so the expected facts are known
                // independently of the reader that now has to find them again.
                foreach ((string probe, int rate, int bits, int channels, string expected) in new[]
                         {
                             (cd, 44100, 16, 2, "WAV | PCM | 16-bit | 44.1 kHz | Stereo"),
                             (hi, 96000, 24, 2, "WAV | PCM | 24-bit | 96 kHz | Stereo"),
                             (mono, 8000, 16, 1, "WAV | PCM | 16-bit | 8 kHz | Mono")
                         })
                {
                    AudioFormat? format = AudioFormat.TryRead(probe);
                    int expectedKbps = (int)Math.Round(rate * (double)bits * channels / 1000.0);
                    bool match = format is not null
                                 && format.SampleRate == rate
                                 && format.BitsPerSample == bits
                                 && format.Channels == channels
                                 && format.Describe().StartsWith(expected, StringComparison.Ordinal)
                                 && Math.Abs(format.BitrateKbps - expectedKbps) <= 2;

                    readerOk &= match;

                    report.AppendLine("file='" + Path.GetFileName(probe) + "'" +
                                      " expected='" + expected + "'" +
                                      " actual='" + (format?.Describe() ?? "null") + "'" +
                                      " match=" + match);
                }

                // The same files through the real window: the status line has to name the format
                // of the file that is playing, not the one before it.
                _tracks.Clear();
                _tracks.Add(new Track(hi) { Title = "Audio format probe 96k", Artist = "WmpDark" });
                _tracks.Add(new Track(cd) { Title = "Audio format probe 44k", Artist = "WmpDark" });

                PlayIndex(0);
                await Task.Delay(1400);
                UpdateLayout();
                PumpDispatcher();

                string first = FormatLabel.Text;
                double firstWidth = FormatLabel.ActualWidth;
                string firstTip = FormatLabel.ToolTip as string ?? string.Empty;

                labelOk = first.StartsWith("WAV | PCM | 24-bit | 96 kHz | Stereo |", StringComparison.Ordinal)
                          && firstWidth > 0
                          && FormatLabel.Visibility == Visibility.Visible
                          && firstTip.Contains("Output:", StringComparison.Ordinal)
                          && firstTip.Contains(hi, StringComparison.OrdinalIgnoreCase);

                report.AppendLine("statusBar='" + first + "'" +
                                  " width=" + firstWidth.ToString("0.0") +
                                  " visible=" + (FormatLabel.Visibility == Visibility.Visible) +
                                  " tooltip='" + firstTip.Replace(Environment.NewLine, " / ") + "'");

                PlayIndex(1);
                await Task.Delay(1400);
                UpdateLayout();
                PumpDispatcher();

                string second = FormatLabel.Text;
                labelFollowsTrack =
                    second.StartsWith("WAV | PCM | 16-bit | 44.1 kHz | Stereo |", StringComparison.Ordinal)
                    && !string.Equals(first, second, StringComparison.Ordinal);

                report.AppendLine("statusBarAfterNext='" + second + "'" +
                                  " followsTrack=" + labelFollowsTrack +
                                  " host='" + OutputHostText + "'");

                PlayerStop();
            }
            catch (Exception ex)
            {
                report.AppendLine("audioFormat=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }
            }

            bool pass = readerOk && labelOk && labelFollowsTrack;

            if (!report.ToString().Contains("audioFormat=", StringComparison.Ordinal))
            {
                report.AppendLine("audioFormat=" + (pass ? "PASS" : "FAILED") +
                                  " reader=" + readerOk + " statusBar=" + labelOk +
                                  " followsTrack=" + labelFollowsTrack);
            }

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>One channel at 8 kHz, which is a mono file no stereo writer can fake.</summary>
        private static string WriteMonoWav(string path, int rate, int bits)
        {
            var format = new NAudio.Wave.WaveFormat(rate, bits, 1);

            using (var writer = new NAudio.Wave.WaveFileWriter(path, format))
            {
                int frames = Math.Max(rate / 2, 1);
                var buffer = new float[frames];

                for (int frame = 0; frame < frames; frame++)
                {
                    buffer[frame] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * frame / rate));
                }

                writer.WriteSamples(buffer, 0, buffer.Length);
            }

            return path;
        }

        private static string WriteSineWav(string path, int rate, int bits, double seconds)
        {
            var format = new NAudio.Wave.WaveFormat(rate, bits, 2);

            using (var writer = new NAudio.Wave.WaveFileWriter(path, format))
            {
                int frames = (int)(rate * seconds);
                var buffer = new float[frames * 2];

                for (int frame = 0; frame < frames; frame++)
                {
                    float value = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * frame / rate));
                    buffer[frame * 2] = value;
                    buffer[(frame * 2) + 1] = value;
                }

                writer.WriteSamples(buffer, 0, buffer.Length);
            }

            return path;
        }

        private static void CaptureWindow(Window window, string path)
        {
            window.UpdateLayout();

            int width = (int)Math.Max(window.ActualWidth, 1);
            int height = (int)Math.Max(window.ActualHeight, 1);

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        }

        // ==================== FM KPAS diagnostics ====================

        /// <summary>
        /// <c>--fmtest &lt;report&gt; --fm-in &lt;wav&gt; --fm-ref &lt;wav&gt;</c>: proves the FM toolbar
        /// button is on screen and toggles the native chain, that the C# port matches the JS
        /// reference fixture, that block splits and repeated runs are stable, and that both
        /// playback chains carry the stage. Exits 0 only when every check passes.
        /// </summary>
        private void RunFmKpasTest(string reportPath, string inputPath, string referencePath)
        {
            var report = new StringBuilder();
            bool pass = true;

            void Check(string name, bool ok, string detail)
            {
                report.AppendLine(name + "=" + (ok ? "PASS" : "FAILED") + " " + detail);
                if (!ok) pass = false;
            }

            try
            {
                UpdateLayout();

                // 1. The button sits in the main toolbar, visible without opening Settings.
                bool inToolbar = FmKpasBtn is not null && ToolbarRow.IsAncestorOf(FmKpasBtn) &&
                                 FmKpasBtn.IsVisible && FmKpasBtn.ActualWidth > 0 && FmKpasBtn.ActualHeight > 0;
                string label = (FmKpasBtn?.Content as System.Windows.Controls.TextBlock)?.Text ?? "?";
                Check("buttonInToolbar", inToolbar && label == "FM",
                    "visible=" + (FmKpasBtn?.IsVisible ?? false) +
                    " width=" + (FmKpasBtn?.ActualWidth ?? 0).ToString("0.0") +
                    " label='" + label + "'");

                bool initial = _settings.FmKpasEnabled;
                try
                {
                    _settings.FmKpasEnabled = false;
                    _native?.ApplyFmKpas(false);
                    UpdateFmKpasVisual();
                    UpdateLayout();

                    Brush? textBrush = FmKpasBtn.Foreground;
                    bool offBefore = !_settings.FmKpasEnabled && !(_native?.FmKpasEnabled ?? false);

                    FmKpasBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    UpdateLayout();
                    Brush? accentBrush = FmKpasBtn.Foreground;
                    bool onState = _settings.FmKpasEnabled && (_native?.FmKpasEnabled ?? false) &&
                                   !SameBrush(accentBrush, textBrush) &&
                                   StatusText.Text.Contains("FM KPAS on");
                    Check("buttonOn", offBefore && onState,
                        "settings=" + _settings.FmKpasEnabled + " native=" + (_native?.FmKpasEnabled ?? false) +
                        " brush='" + accentBrush + "' before='" + textBrush + "' status='" + StatusText.Text + "'");

                    FmKpasBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    UpdateLayout();
                    bool offState = !_settings.FmKpasEnabled && !(_native?.FmKpasEnabled ?? false) &&
                                    SameBrush(FmKpasBtn.Foreground, textBrush) &&
                                    StatusText.Text.Contains("FM KPAS off");
                    Check("buttonOff", offState,
                        "settings=" + _settings.FmKpasEnabled + " native=" + (_native?.FmKpasEnabled ?? false) +
                        " status='" + StatusText.Text + "'");
                }
                finally
                {
                    _settings.FmKpasEnabled = initial;
                    _native?.ApplyFmKpas(initial);
                    UpdateFmKpasVisual();
                }

                if (!File.Exists(inputPath) || !File.Exists(referencePath))
                {
                    Check("fixtures", false, "missing input='" + inputPath + "' ref='" + referencePath + "'");
                }
                else
                {
                    ReadStereoWav(inputPath, out int inputRate, out float[] inLeft, out float[] inRight);
                    ReadStereoWav(referencePath, out int refRate, out float[] refLeft, out float[] refRight);

                    float[] outLeft = ProcessFmFixture(inLeft, inRight, inputRate, 30, 8192, out float[] outRight);
                    float[] splitLeft = ProcessFmFixture(inLeft, inRight, inputRate, 30, 3001, out float[] splitRight);
                    float[] sig40Left = ProcessFmFixture(inLeft, inRight, inputRate, 40, 8192, out float[] sig40Right);

                    float maxDiff = CompareStereo(outLeft, outRight, refLeft, refRight, out int comparedFrames);
                    float splitDiff = CompareStereo(outLeft, outRight, splitLeft, splitRight, out _);
                    float signal40Diff = CompareStereo(sig40Left, sig40Right, refLeft, refRight, out _);

                    Check("fixtureFormat", inputRate == refRate && inputRate == 44100 &&
                                          inLeft.Length == refLeft.Length && refLeft.Length == 52920,
                        "rate=" + inputRate + "/" + refRate + " frames=" + inLeft.Length + "/" + refLeft.Length);
                    Check("dspMatchesReference", comparedFrames == inLeft.Length && maxDiff <= 0.0002f,
                        "frames=" + comparedFrames + " maxDiff=" + maxDiff.ToString("0.0000000") +
                        " threshold=0.0002 rmsRef=" + RmsStereo(refLeft, refRight).ToString("0.0000") +
                        " outFrames=" + outLeft.Length + "/" + refLeft.Length);
                    Check("blockSplitStable", splitDiff <= 0.0002f,
                        "maxDiff8192vs3001=" + splitDiff.ToString("0.0000000"));
                    Check("signal40Differs", signal40Diff > 0.001f,
                        "maxDiffVsRef30=" + signal40Diff.ToString("0.0000000") + " threshold=0.001");

                    float[] againLeft = ProcessFmFixture(inLeft, inRight, inputRate, 30, 8192, out float[] againRight);
                    bool identical = true;
                    for (int i = 0; i < outLeft.Length && identical; i++)
                    {
                        if (BitConverter.SingleToInt32Bits(outLeft[i]) != BitConverter.SingleToInt32Bits(againLeft[i]) ||
                            BitConverter.SingleToInt32Bits(outRight[i]) != BitConverter.SingleToInt32Bits(againRight[i]))
                        {
                            identical = false;
                        }
                    }
                    Check("deterministic", identical, "secondRunBitIdentical=" + identical);

                    float[] badRef = (float[])refLeft.Clone();
                    badRef[badRef.Length / 2] += 0.02f;
                    float badDiff = CompareStereo(outLeft, outRight, badRef, refRight, out _);
                    Check("comparatorRejectsMismatch", badDiff > 0.0002f,
                        "perturbedMaxDiff=" + badDiff.ToString("0.0000000"));

                    // 3. Both native chains carry the FM stage; bypass stays a pass-through.
                    using (var studio = new NativePlayer { HiResOutput = false })
                    {
                        studio.ApplyFmKpas(true);
                        bool opened = studio.Open(inputPath, 0, false);
                        Thread.Sleep(450);
                        Check("nativeStudioChain",
                            opened && studio.FmKpasInPath && studio.FmKpasEnabled && studio.DspActive &&
                            studio.Position > 0.05 && studio.OutputSampleRate == 48000,
                            "opened=" + opened + " inPath=" + studio.FmKpasInPath +
                            " enabled=" + studio.FmKpasEnabled + " dsp=" + studio.DspActive +
                            " rate=" + studio.OutputSampleRate + " pos=" + studio.Position.ToString("0.00") +
                            " err='" + studio.LastError + "'");
                    }

                    using (var hiRes = new NativePlayer { HiResOutput = true })
                    {
                        hiRes.ApplyFmKpas(true);
                        bool opened = hiRes.Open(inputPath, 0, false);
                        Thread.Sleep(450);
                        Check("nativeHiResChain",
                            opened && hiRes.FmKpasInPath && hiRes.FmKpasEnabled && hiRes.DspActive &&
                            hiRes.OutputSampleRate == 44100 && hiRes.Position > 0.05,
                            "opened=" + opened + " inPath=" + hiRes.FmKpasInPath +
                            " enabled=" + hiRes.FmKpasEnabled + " dsp=" + hiRes.DspActive +
                            " rate=" + hiRes.OutputSampleRate + " pos=" + hiRes.Position.ToString("0.00") +
                            " fallback='" + hiRes.HiResFallbackReason + "'");
                    }

                    using (var bypass = new NativePlayer { HiResOutput = false })
                    {
                        bypass.ApplyFmKpas(false);
                        bool opened = bypass.Open(inputPath, 0, false);
                        Thread.Sleep(350);
                        Check("nativeBypass",
                            opened && bypass.FmKpasInPath && !bypass.FmKpasEnabled &&
                            bypass.Position > 0.02 && bypass.OutputSampleRate == 48000,
                            "opened=" + opened + " inPath=" + bypass.FmKpasInPath +
                            " enabled=" + bypass.FmKpasEnabled + " pos=" + bypass.Position.ToString("0.00"));
                    }
                }
            }
            catch (Exception ex)
            {
                pass = false;
                report.AppendLine("exception=" + ex.GetType().Name + ": " + ex.Message);
            }

            report.AppendLine("fmkpas=" + (pass ? "PASS" : "FAILED"));

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        // ==================== AM Radio diagnostics ====================
        /// <summary>
        /// Self-contained AM Radio check (original feature): proves DSP invariants and UI toggle.
        /// No third-party assets/reference files.
        /// </summary>
        private void RunAmRadioTest(string reportPath)
        {
            var report = new StringBuilder();
            bool pass = true;
            void Check(string name, bool ok, string detail)
            {
                report.AppendLine(name + "=" + (ok ? "PASS" : "FAILED") + " " + detail);
                if (!ok) pass = false;
            }

            try
            {
                UpdateLayout();
                bool inToolbar = AmRadioBtn is not null && ToolbarRow.IsAncestorOf(AmRadioBtn) &&
                                 AmRadioBtn.IsVisible && AmRadioBtn.ActualWidth > 0 && AmRadioBtn.ActualHeight > 0;
                string label = (AmRadioBtn?.Content as System.Windows.Controls.TextBlock)?.Text ?? "?";
                Check("buttonInToolbar", inToolbar && label == "AM",
                    "visible=" + (AmRadioBtn?.IsVisible ?? false) + " width=" + (AmRadioBtn?.ActualWidth ?? 0).ToString("0.0") + " label='" + label + "'");

                bool initialAm = _settings.AmRadioEnabled;
                bool initialFm = _settings.FmKpasEnabled;
                try
                {
                    _settings.AmRadioEnabled = false;
                    _settings.FmKpasEnabled = false;
                    _native?.ApplyFmKpas(false);
                    _native?.ApplyAmRadio(false, BuildAmRadioOptions());
                    UpdateFmKpasVisual(); UpdateAmRadioVisual(); UpdateLayout();

                    Brush? textBrush = AmRadioBtn.Foreground;
                    AmRadioBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    UpdateLayout();
                    bool onState = _settings.AmRadioEnabled && (_native?.AmRadioEnabled ?? false) && !_settings.FmKpasEnabled &&
                                   !SameBrush(AmRadioBtn.Foreground, textBrush) && StatusText.Text.Contains("AM Radio on");
                    Check("buttonOn", onState, "settings=" + _settings.AmRadioEnabled + " native=" + (_native?.AmRadioEnabled ?? false) + " status='" + StatusText.Text + "'");

                    AmRadioBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    UpdateLayout();
                    bool offState = !_settings.AmRadioEnabled && !(_native?.AmRadioEnabled ?? false) && SameBrush(AmRadioBtn.Foreground, textBrush) && StatusText.Text.Contains("AM Radio off");
                    Check("buttonOff", offState, "settings=" + _settings.AmRadioEnabled + " native=" + (_native?.AmRadioEnabled ?? false) + " status='" + StatusText.Text + "'");
                }
                finally
                {
                    _settings.AmRadioEnabled = initialAm;
                    _settings.FmKpasEnabled = initialFm;
                    _native?.ApplyFmKpas(_settings.FmKpasEnabled);
                    _native?.ApplyAmRadio(_settings.AmRadioEnabled, BuildAmRadioOptions());
                    UpdateFmKpasVisual(); UpdateAmRadioVisual();
                }

                const int sr = 48000;
                const int frames = sr; // 1 second
                float[] left = new float[frames];
                float[] right = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    double t = (double)i / sr;
                    float v = (float)(0.35 * Math.Sin(2 * Math.PI * 440.0 * t) + 0.20 * Math.Sin(2 * Math.PI * 2200.0 * t));
                    left[i] = v; right[i] = v * 0.9f;
                }

                float[] dryL = (float[])left.Clone();
                float[] dryR = (float[])right.Clone();
                // passthrough when disabled
                var offProc = new AmRadioProcessor(sr, new AmRadioOptions { TuningOffset = 0, Mix = 100, NoiseSeed = 123 });
                var offOutL = (float[])left.Clone();
                var offOutR = (float[])right.Clone();
                // Disabled path is handled by provider; processor itself is only used when enabled.
                // So verify enabled processor changes signal but preserves count/range.
                var tuned = new AmRadioOptions { TuningOffset = 0.0, Mix = 100, NoiseSeed = 123, Preset = AmRadioPreset.Table, Room = 10 };
                var detuned = new AmRadioOptions { TuningOffset = 1.0, Mix = 100, NoiseSeed = 123, Preset = AmRadioPreset.Table, Room = 10 };
                float[] tunedL = (float[])left.Clone(); float[] tunedR = (float[])right.Clone();
                float[] tunedL2 = (float[])left.Clone(); float[] tunedR2 = (float[])right.Clone();
                float[] detunedL = (float[])left.Clone(); float[] detunedR = (float[])right.Clone();
                new AmRadioProcessor(sr, tuned).ProcessBlock(tunedL, tunedR, tunedL, tunedR);
                new AmRadioProcessor(sr, tuned).ProcessBlock(tunedL2, tunedR2, tunedL2, tunedR2);
                new AmRadioProcessor(sr, detuned).ProcessBlock(detunedL, detunedR, detunedL, detunedR);

                double diffDryTuned = MaxAbsDiff(left, right, tunedL, tunedR);
                double diffDetunedDry = MaxAbsDiff(left, right, detunedL, detunedR);
                double diffTunedDetuned = MaxAbsDiff(tunedL, tunedR, detunedL, detunedR);
                double deterministic = MaxAbsDiff(tunedL, tunedR, tunedL2, tunedR2);
                bool finite = AllFinite(tunedL) && AllFinite(tunedR) && AllFinite(detunedL) && AllFinite(detunedR);
                bool inRange = MaxAbs(tunedL, tunedR) <= 1.6 && MaxAbs(detunedL, detunedR) <= 1.6;

                Check("dspChangesWhenTuned", diffDryTuned > 0.001, "maxDiffVsDry=" + diffDryTuned.ToString("0.000000"));
                Check("dspDetunedDiffersFromTuned", diffTunedDetuned > 0.01, "maxDiff=" + diffTunedDetuned.ToString("0.000000"));
                Check("deterministic", deterministic == 0.0, "maxDiff=" + deterministic.ToString("0.000000"));
                Check("finite", finite, "finite=" + finite);
                Check("range", inRange, "maxAbsTuned=" + MaxAbs(tunedL, tunedR).ToString("0.000") + " maxAbsDetuned=" + MaxAbs(detunedL, detunedR).ToString("0.000"));

                // block-split stability (whole buffer processed in MaxBlockFrames chunks vs arbitrary chunks)
                float[] wholeL = (float[])left.Clone(); float[] wholeR = (float[])right.Clone();
                var pWhole = new AmRadioProcessor(sr, tuned);
                for (int pos = 0; pos < frames; pos += AmRadioProcessor.MaxBlockFrames)
                {
                    int n = Math.Min(AmRadioProcessor.MaxBlockFrames, frames - pos);
                    pWhole.ProcessBlock(wholeL.AsSpan(pos, n), wholeR.AsSpan(pos, n), wholeL.AsSpan(pos, n), wholeR.AsSpan(pos, n));
                }
                float[] splitL = (float[])left.Clone(); float[] splitR = (float[])right.Clone();
                var p2 = new AmRadioProcessor(sr, tuned);
                int pos2 = 0;
                int[] chunks = new[] { 3001, 8192, 17, 4096, 1024, 2048, 7777, 8192, 8192, 999 };
                int ci = 0;
                while (pos2 < frames)
                {
                    int n = Math.Min(chunks[ci % chunks.Length], frames - pos2);
                    p2.ProcessBlock(splitL.AsSpan(pos2, n), splitR.AsSpan(pos2, n), splitL.AsSpan(pos2, n), splitR.AsSpan(pos2, n));
                    pos2 += n; ci++;
                }
                double splitDiff = MaxAbsDiff(wholeL, wholeR, splitL, splitR);
                Check("blockSplitStable", splitDiff <= 0.0001, "maxDiff=" + splitDiff.ToString("0.000000"));

                // detuned should be noisier (higher residual vs dry high-frequency/noise proxy) and less correlated
                double corrTuned = Correlation(left, tunedL);
                double corrDetuned = Correlation(left, detunedL);
                Check("detunedLessCorrelatedThanTuned", corrDetuned < corrTuned - 0.01, "corrTuned=" + corrTuned.ToString("0.0000") + " corrDetuned=" + corrDetuned.ToString("0.0000"));

                // provider passthrough when disabled
                var src = new StaticSampleProvider(left, right, sr);
                var prov = new AmRadioSampleProvider(src);
                prov.Update(false, tuned);
                float[] buf = new float[frames * 2];
                int read = prov.Read(buf);
                bool passthrough = read == frames * 2 && BufferEqualsInterleaved(left, right, buf, read);
                Check("providerPassthroughWhenOff", passthrough, "read=" + read + " equals=" + passthrough);

                report.AppendLine("amradio=" + (pass ? "PASS" : "FAILED"));
            }
            catch (Exception ex)
            {
                pass = false;
                report.AppendLine("amtest=FAILED " + ex.Message);
            }

            try { File.WriteAllText(reportPath, report.ToString()); } catch { }
            Application.Current.Shutdown(pass ? 0 : 1);
        }

        private static double MaxAbsDiff(float[] aL, float[] aR, float[] bL, float[] bR)
        {
            double m = 0;
            for (int i = 0; i < aL.Length && i < bL.Length; i++) { m = Math.Max(m, Math.Abs(aL[i] - bL[i])); m = Math.Max(m, Math.Abs(aR[i] - bR[i])); }
            return m;
        }
        private static double MaxAbs(float[] l, float[] r)
        {
            double m = 0; for (int i = 0; i < l.Length; i++) { m = Math.Max(m, Math.Abs(l[i])); m = Math.Max(m, Math.Abs(r[i])); } return m;
        }
        private static bool AllFinite(float[] a) { for (int i = 0; i < a.Length; i++) if (!float.IsFinite(a[i])) return false; return true; }
        private static double Correlation(float[] a, float[] b)
        {
            double ma=0,mb=0; int n=Math.Min(a.Length,b.Length); for(int i=0;i<n;i++){ma+=a[i];mb+=b[i];} ma/=n; mb/=n;
            double num=0,da=0,db=0; for(int i=0;i<n;i++){ double x=a[i]-ma,y=b[i]-mb; num+=x*y; da+=x*x; db+=y*y; }
            return da<=0||db<=0 ? 0 : num/Math.Sqrt(da*db);
        }
        private static bool BufferEqualsInterleaved(float[] l, float[] r, float[] interleaved, int count)
        {
            int frames = count/2; for(int i=0;i<frames;i++){ if(interleaved[i*2]!=l[i] || interleaved[i*2+1]!=r[i]) return false; } return true;
        }

        private sealed class StaticSampleProvider : ISampleProvider
        {
            private readonly float[] _l; private readonly float[] _r; private int _pos;
            public StaticSampleProvider(float[] l, float[] r, int sr) { _l=l; _r=r; WaveFormat=WaveFormat.CreateIeeeFloatWaveFormat(sr,2); }
            public WaveFormat WaveFormat { get; }
            public int Read(Span<float> buffer)
            {
                int frames = Math.Min(buffer.Length/2, _l.Length-_pos); for(int i=0;i<frames;i++){ buffer[i*2]=_l[_pos+i]; buffer[i*2+1]=_r[_pos+i]; } _pos+=frames; return frames*2;
            }
        }
        private static bool SameBrush(Brush? first, Brush? second)
        {
            if (first is null || second is null) return false;
            return ReferenceEquals(first, second) || first.ToString() == second.ToString();
        }

        private static void ReadStereoWav(string path, out int sampleRate, out float[] left, out float[] right)
        {
            using var reader = new WaveFileReader(path);
            ISampleProvider provider = reader.ToSampleProvider();
            sampleRate = provider.WaveFormat.SampleRate;
            int channels = provider.WaveFormat.Channels;
            var samples = new List<float>();
            float[] buffer = new float[8192 * channels];
            int read;
            while ((read = provider.Read(buffer.AsSpan())) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    samples.Add(buffer[i]);
                }
            }

            int frames = samples.Count / channels;
            left = new float[frames];
            right = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                left[i] = samples[i * channels];
                right[i] = samples[i * channels + (channels > 1 ? 1 : 0)];
            }
        }

        private static float[] ProcessFmFixture(
            float[] inLeft, float[] inRight, int rate, double signal, int blockFrames, out float[] outRight)
        {
            var processor = new FmKpasProcessor(rate, new FmKpasOptions
            {
                Signal = signal,
                Emphasis = 75,
                Stereo = FmKpasStereo.Stereo,
                Mix = 100
            });
            int frames = inLeft.Length;
            float[] outLeft = new float[frames];
            outRight = new float[frames];
            for (int offset = 0; offset < frames; offset += blockFrames)
            {
                int count = Math.Min(blockFrames, frames - offset);
                processor.ProcessBlock(
                    inLeft.AsSpan(offset, count), inRight.AsSpan(offset, count),
                    outLeft.AsSpan(offset, count), outRight.AsSpan(offset, count));
            }

            return outLeft;
        }

        private static float CompareStereo(
            float[] leftA, float[] rightA, float[] leftB, float[] rightB, out int comparedFrames)
        {
            int frames = Math.Min(Math.Min(leftA.Length, rightA.Length), Math.Min(leftB.Length, rightB.Length));
            float maxDiff = 0;
            for (int i = 0; i < frames; i++)
            {
                float dl = Math.Abs(leftA[i] - leftB[i]);
                float dr = Math.Abs(rightA[i] - rightB[i]);
                if (dl > maxDiff) maxDiff = dl;
                if (dr > maxDiff) maxDiff = dr;
            }

            comparedFrames = frames;
            return maxDiff;
        }

        private static float RmsStereo(float[] left, float[] right)
        {
            double sum = 0;
            int frames = Math.Min(left.Length, right.Length);
            for (int i = 0; i < frames; i++)
            {
                sum += (double)left[i] * left[i] + (double)right[i] * right[i];
            }

            return frames > 0 ? (float)Math.Sqrt(sum / (frames * 2.0)) : 0f;
        }

        // ==================== diagnostics ====================

        private void RunToolsTest(string reportPath)
        {
            var report = new StringBuilder();

            try
            {
                var window = new ToolsWindow(this, _settings);
                window.Show();
                report.AppendLine("tools=ok");
                report.AppendLine("navItems=" + window.NavItemCount);
                report.AppendLine("width=" + (int)window.ActualWidth + " height=" + (int)window.ActualHeight);

                // Walk every panel so their refresh paths run, not just their constructors.
                for (int i = 0; i < window.NavItemCount; i++)
                {
                    try
                    {
                        window.SelectTool(i);
                        report.AppendLine("panel" + i + "=ok");
                    }
                    catch (Exception panelError)
                    {
                        report.AppendLine("panel" + i + "=FAILED " + panelError.Message);
                    }
                }

                // The Settings panel is the last nav item, so it is on screen by now.
                report.AppendLine(window.HiResSettingReport());
                report.AppendLine(window.HiResAutoSaveReport());
                report.AppendLine(window.OutputHostReport());
                report.AppendLine(window.FolderAccessReport());

                (int brushSetters, int invalidSetters) = AuditButtonTemplates();
                report.AppendLine("theme=background setters " + brushSetters + " invalid " + invalidSetters);
                report.AppendLine(ThemeService.Check());
                report.AppendLine(Loc.Report());
                report.AppendLine(GaplessCheck());
                report.AppendLine(PlaylistScanCheck());
                report.AppendLine(ParentalTagCheck());

                window.Close();
            }
            catch (Exception ex)
            {
                report.AppendLine("tools=FAILED " + ex.GetType().Name + ": " + ex.Message);
                report.AppendLine(ex.StackTrace ?? string.Empty);
            }

            // Leveling: a 1 kHz sine at half scale has an RMS of about -9 dBFS, so the
            // measured correction should land near -9 dB against the -18 dB target.
            string probe = Path.Combine(Path.GetTempPath(), "WmpDark-level-probe.wav");

            try
            {
                var format = new NAudio.Wave.WaveFormat(44100, 16, 2);
                using (var writer = new NAudio.Wave.WaveFileWriter(probe, format))
                {
                    var sine = new float[4410];
                    for (int i = 0; i < sine.Length; i++)
                    {
                        sine[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / 44100.0));
                    }

                    for (int block = 0; block < 20; block++)
                    {
                        writer.WriteSamples(sine, 0, sine.Length);
                    }
                }

                LevelingEntry measured = LevelAnalyzer.Measure(probe, CancellationToken.None);
                report.AppendLine("leveling=gain " + measured.GainDb.ToString("0.00") +
                                  " dB peak " + measured.PeakDb.ToString("0.00") +
                                  " dB silent=" + measured.Silent);
            }
            catch (Exception ex)
            {
                report.AppendLine("leveling=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    File.Delete(probe);
                }
                catch (Exception)
                {
                    // Temp file only.
                }
            }

            try
            {
                var rock = new LibraryTrack
                {
                    Title = "Song",
                    Artist = "Band",
                    Genre = "Soft Rock",
                    Year = "1975",
                    Path = "x.mp3"
                };

                var jazz = new LibraryTrack { Genre = "Jazz", Year = "1962", Path = "y.mp3" };

                var collection = new CollectionDef
                {
                    Name = "Seventies rock",
                    Rules =
                    {
                        new CollectionRule { Field = "Genre", Operator = "contains", Value = "rock" },
                        new CollectionRule { Field = "Year", Operator = "at least", Value = "1970" }
                    }
                };

                report.AppendLine("collections=match " + collection.Matches(rock) +
                                  " reject " + (!collection.Matches(jazz)) +
                                  " name=" + collection.Name);
            }
            catch (Exception ex)
            {
                report.AppendLine("collections=FAILED " + ex.Message);
            }

            try
            {
                string root = Path.Combine(Path.GetTempPath(), "WmpDark-missing-probe");
                string inner = Path.Combine(root, "moved");
                Directory.CreateDirectory(inner);

                // Same filename, same size, new folder: the relink has to find it through
                // the nested search and leave the other entry alone.
                string moved = Path.Combine(inner, "gone.mp3");
                File.WriteAllBytes(moved, new byte[256]);

                var track = new LibraryTrack
                {
                    Path = Path.Combine(root, "gone.mp3"),
                    Size = 256,
                    Title = "Moved"
                };

                int relinked = MissingFileFinder.Relink(
                    new[] { new MissingFile(track) }, root, out int unmatched);

                report.AppendLine("relink=" + relinked +
                                  " unmatched=" + unmatched +
                                  " found=" + string.Equals(track.Path, moved, StringComparison.OrdinalIgnoreCase));

                Directory.Delete(root, true);
            }
            catch (Exception ex)
            {
                report.AppendLine("relink=FAILED " + ex.Message);
            }

            try
            {
                StartSleepTimer(1);
                report.AppendLine("sleep=" + SleepTimerRunning + " text='" + SleepTimerText + "'");
                CancelSleepTimer();
                report.AppendLine("sleepCancel=" + (!SleepTimerRunning));
            }
            catch (Exception ex)
            {
                report.AppendLine("sleep=FAILED " + ex.Message);
            }

            string text = report.ToString();

            try
            {
                File.WriteAllText(reportPath, text);
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            // The verdict travels in the exit code too, so a scripted run cannot pass a
            // failed report by accident.
            Application.Current.Shutdown(text.Contains("=FAILED", StringComparison.Ordinal) ? 1 : 0);
        }

        /// <summary>
        /// Synthetic junction check for the gapless chain: two 100 ms tones queued back to
        /// back must read as one continuous block, with exactly one hand-off and no
        /// silence inserted at the seam.
        /// </summary>
        private static string GaplessCheck()
        {
            const int rate = 48000;
            const int perTrack = rate / 10;

            var first = new OffsetSampleProvider(new SignalGenerator(rate, 2) { Gain = 0.5 })
            {
                Take = TimeSpan.FromMilliseconds(100)
            };

            var second = new OffsetSampleProvider(new SignalGenerator(rate, 2) { Gain = 0.5 })
            {
                Take = TimeSpan.FromMilliseconds(100)
            };

            var chain = new GaplessSampleProvider(first);
            int advanced = 0;
            chain.Advanced += (_, _) => advanced++;
            bool queued = chain.Queue(second);

            var buffer = new float[1024];
            int total = 0;
            int silentRuns = 0;
            int silentRunLength = 0;
            float peak = 0;

            int read;
            while ((read = chain.Read(buffer)) > 0)
            {
                total += read;

                for (int i = 0; i < read; i++)
                {
                    peak = Math.Max(peak, Math.Abs(buffer[i]));

                    if (buffer[i] == 0f)
                    {
                        silentRunLength++;
                        if (silentRunLength >= 480)
                        {
                            silentRuns++;
                            silentRunLength = 0;
                        }
                    }
                    else
                    {
                        silentRunLength = 0;
                    }
                }
            }

            // Same provider NativePlayer builds: with no ramp requested it must be open
            // from the first sample, and with a ramp requested it must start near silence.
            float openPeak = FirstPeak(new FadeInOutSampleProvider(new SignalGenerator(rate, 2) { Gain = 0.5 }, false));
            var ramp = new FadeInOutSampleProvider(new SignalGenerator(rate, 2) { Gain = 0.5 }, true);
            ramp.BeginFadeIn(220);
            float rampPeak = FirstPeak(ramp);

            int expected = perTrack * 2 * 2; // two 100 ms stereo tones
            bool continuous = Math.Abs(total - expected) <= 8;
            bool fadePolicy = openPeak > 0.1f && rampPeak < 0.1f;
            bool ok = queued && advanced == 1 && continuous && peak > 0.1f && silentRuns == 0 && fadePolicy;

            return "gapless=" + (ok ? "ok" : "FAILED")
                + " queued=" + queued
                + " advanced=" + advanced
                + " samples=" + total + "/" + expected
                + " peak=" + peak.ToString("0.00")
                + " silentRuns=" + silentRuns
                + " fadeOffPeak=" + openPeak.ToString("0.00")
                + " fadeOnPeak=" + rampPeak.ToString("0.00");
        }

        /// <summary>
        /// A saved playlist is not a track: indexing one added a nameless 0:00 row to the library,
        /// so a folder scan must list the audio beside it and nothing else.
        /// </summary>
        private static string PlaylistScanCheck()
        {
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-media-probe");

            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "probe.m3u"), "#EXTM3U");
                File.WriteAllText(Path.Combine(folder, "probe.wav"), string.Empty);

                List<string> files = MediaFiles.FromFolder(folder, false).ToList();
                bool ok = files.Count == 1
                          && Path.GetFileName(files[0]).Equals("probe.wav", StringComparison.OrdinalIgnoreCase);

                return "playlists=" + (ok ? "skipped" : "FAILED " + string.Join(",", files.Select(Path.GetFileName)));
            }
            catch (Exception ex)
            {
                return "playlists=FAILED " + ex.GetType().Name;
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Temp folder only.
                }
            }
        }

        /// <summary>
        /// Writes an ID3v2 advisory into a temporary WAV, reads it back through TagStore and
        /// checks that a file without the tag stays empty — the Parental rating column only
        /// fills from data the file itself carries.
        /// </summary>
        private static string ParentalTagCheck()
        {
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-parental-probe");

            try
            {
                Directory.CreateDirectory(folder);

                string tagged = Path.Combine(folder, "tagged.wav");
                string plain = Path.Combine(folder, "plain.wav");
                var format = new WaveFormat(44100, 16, 2);
                var silence = new float[4410];

                foreach (string path in new[] { tagged, plain })
                {
                    using var writer = new WaveFileWriter(path, format);
                    writer.WriteSamples(silence, 0, silence.Length);
                }

                using (TagLib.File file = TagLib.File.Create(tagged))
                {
                    var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2, true);
                    TagLib.Id3v2.UserTextInformationFrame frame =
                        TagLib.Id3v2.UserTextInformationFrame.Get(id3, "ITUNESADVISORY", true);
                    frame.Text = new[] { "1" };
                    file.Save();
                }

                string value = TagStore.Read(tagged).ParentalRating;
                string none = TagStore.Read(plain).ParentalRating;

                return "parentalTag=" + (value == "Explicit" && none.Length == 0 ? "ok" : "FAILED") +
                       " value='" + value + "' plain='" + none + "'";
            }
            catch (Exception ex)
            {
                return "parentalTag=FAILED " + ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Temp folder only.
                }
            }
        }

        private static float[] ReadAll(ISampleProvider provider, int count)
        {
            var buffer = new float[count];
            int read = 0;

            while (read < count)
            {
                int got = provider.Read(buffer.AsSpan(read));

                if (got <= 0)
                {
                    break;
                }

                read += got;
            }

            return buffer[..read];
        }

        /// <summary>
        /// <c>--separatetest &lt;report&gt; --separate-file &lt;audio&gt;</c>: installs the model if it
        /// is missing, separates one real file and measures the stems it produced.
        /// </summary>
        private async void RunSeparateTest(string reportPath, string file)
        {
            var report = new StringBuilder();

            try
            {
                report.AppendLine("file=" + file);
                report.AppendLine("model=" + (VocalSeparator.FindModel() ?? "missing"));

                if (!File.Exists(file))
                {
                    report.AppendLine("stage=noFile");
                    return;
                }

                if (VocalSeparator.FindModel() is null)
                {
                    report.AppendLine("downloaded=" +
                                      await VocalSeparator.DownloadModelAsync(null, CancellationToken.None));
                }

                SeparationResult result = await Task.Run(
                    () => VocalSeparator.Separate(file, CancellationToken.None));

                Stem mix = Measure(file);
                Stem vocals = Measure(result.VocalsPath);
                Stem instrumental = Measure(result.InstrumentalPath);

                // The instrumental keeps the kick and the bass, so its energy below 150 Hz is
                // far higher than the isolated voice's. That, rather than the file name, is
                // what tells the two stems apart.
                bool ok = Math.Abs(vocals.Seconds - mix.Seconds) < 1.5
                    && Math.Abs(instrumental.Seconds - mix.Seconds) < 1.5
                    && vocals.Rms > 0.001 && instrumental.Rms > vocals.Rms
                    && instrumental.LowBand > vocals.LowBand * 1.5
                    && instrumental.LowBand > mix.LowBand * 0.6
                    && vocals.Rate == 44100 && instrumental.Rate == 44100;

                report.AppendLine("vocals=" + result.VocalsPath);
                report.AppendLine("instrumental=" + result.InstrumentalPath);
                report.AppendLine("seconds=" + result.Seconds.ToString("0.0") +
                                  " rtf=" + result.RealTimeFactor.ToString("0.00"));
                report.AppendLine("mix=" + Describe(mix));
                report.AppendLine("vocalsStem=" + Describe(vocals));
                report.AppendLine("instStem=" + Describe(instrumental));
                report.AppendLine("verdict=" + (ok ? "PASS" : "FAIL"));
            }
            catch (Exception ex)
            {
                report.AppendLine("thrown=" + ex);
            }
            finally
            {
                SaveReport(reportPath, report);
                Application.Current.Shutdown();
            }
        }

        /// <summary>What the separation check measures in one pass over a file.</summary>
        private readonly record struct Stem(double Seconds, double Rms, double LowBand, int Rate);

        private static string Describe(Stem stem) =>
            "rms=" + stem.Rms.ToString("0.0000") +
            " low=" + stem.LowBand.ToString("0.000") +
            " seconds=" + stem.Seconds.ToString("0.0") +
            " rate=" + stem.Rate;

        /// <summary>Duration, RMS, share of energy below 150 Hz and sample rate, in one read.</summary>
        private static Stem Measure(string path)
        {
            using var reader = new AudioFileReader(path);
            ISampleProvider samples = reader.ToSampleProvider();
            var low = NAudio.Dsp.BiQuadFilter.LowPassFilter(reader.WaveFormat.SampleRate, 150f, 0.7f);
            var buffer = new float[32768];
            double sum = 0;
            double lowSum = 0;
            long count = 0;
            int read;

            while ((read = samples.Read(buffer)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    float sample = buffer[i];
                    double filtered = low.Transform(sample);

                    sum += sample * (double)sample;
                    lowSum += filtered * filtered;
                }

                count += read;
            }

            return new Stem(
                reader.TotalTime.TotalSeconds,
                count > 0 ? Math.Sqrt(sum / count) : 0,
                sum > 0 ? Math.Sqrt(lowSum / sum) : 0,
                reader.WaveFormat.SampleRate);
        }

        /// <summary>A fixed buffer as a sample provider, for the synthetic DSP checks.</summary>
        private sealed class BufferSampleProvider : ISampleProvider
        {
            private readonly float[] _samples;
            private int _position;

            public BufferSampleProvider(float[] samples, int channels)
            {
                _samples = samples;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(Span<float> buffer)
            {
                int available = Take(buffer.Length);

                if (available <= 0)
                {
                    return 0;
                }

                _samples.AsSpan(_position, available).CopyTo(buffer);
                _position += available;
                return available;
            }

            private int Take(int wanted) => Math.Min(wanted, _samples.Length - _position);
        }

        private static float FirstPeak(ISampleProvider provider)
        {
            var probe = new float[256];
            int read = provider.Read(probe);
            float peak = 0;

            for (int i = 0; i < read; i++)
            {
                peak = Math.Max(peak, Math.Abs(probe[i]));
            }

            return peak;
        }

        /// <summary>
        /// Guards the crash class that terminated the app: a trigger setter that hands a
        /// Color (or any non-Brush) to Background only detonates when the trigger fires,
        /// so nothing catches it until a user presses the button.
        /// </summary>
        private static (int Setters, int Invalid) AuditButtonTemplates()
        {
            int total = 0;
            int invalid = 0;

            string[] keys = { "PlayButton", "AccentButton", "IconButton", "ToolButton", "CrumbButton", "ViewToggle" };

            foreach (string key in keys)
            {
                if (Application.Current?.TryFindResource(key) is not Style style)
                {
                    continue;
                }

                foreach (SetterBase setterBase in style.Setters)
                {
                    if (setterBase is not Setter { Value: ControlTemplate template })
                    {
                        continue;
                    }

                    foreach (TriggerBase triggerBase in template.Triggers)
                    {
                        if (triggerBase is not Trigger trigger)
                        {
                            continue;
                        }

                        foreach (SetterBase innerBase in trigger.Setters)
                        {
                            if (innerBase is not Setter inner || inner.Property != Border.BackgroundProperty)
                            {
                                continue;
                            }

                            total++;

                            // Palette setters use DynamicResource so a theme switch repaints them;
                            // the audit has to resolve the key instead of expecting a Brush instance.
                            bool paints = inner.Value switch
                            {
                                Brush => true,
                                DynamicResourceExtension dynamicResource =>
                                    Application.Current?.TryFindResource(dynamicResource.ResourceKey as string ?? string.Empty) is Brush,
                                _ => false
                            };

                            if (!paints)
                            {
                                invalid++;
                            }
                        }
                    }
                }
            }

            return (total, invalid);
        }

        private async void RunMetadataDiagnostic(string reportPath)
        {
            var report = new StringBuilder();
            var query = new MetadataQuery
            {
                Title = App.MetadataTitle ?? string.Empty,
                Artist = App.MetadataArtist ?? string.Empty,
                Album = App.MetadataAlbum ?? string.Empty
            };

            report.AppendLine("query=" + query.Title + " / " + query.Artist + " / " + query.Album);

            try
            {
                // A diagnostic asked for these results explicitly; it is not the owner's
                // saved mode that decides, or the report would be empty by default.
                MetadataResult result;
                using (Metadata.MetadataMode.Scope(Metadata.MetadataMode.Verify))
                {
                    result = await MetadataService.SearchAsync(
                        query,
                        new[] { "MusicBrainz", "Discogs", "iTunes", "Deezer" },
                        _settings,
                        CancellationToken.None);
                }

                report.AppendLine("count=" + result.Candidates.Count);
                report.AppendLine("notes=" + string.Join(" | ", result.Notes));

                int index = 0;
                foreach (TagCandidate candidate in result.Candidates.Take(12))
                {
                    report.AppendLine(
                        "hit" + (++index) + "=" + candidate.Provider + " | " + candidate.ScoreText + " | " +
                        candidate.Title + " | " + candidate.Artist + " | " + candidate.Album + " | " +
                        candidate.Year + " | track " + candidate.Track + " | " + candidate.CoverUrl);
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("error=" + ex.GetType().Name + ": " + ex.Message);
            }

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown();
        }

        private async void RunTagDiagnostic(string reportPath)
        {
            var report = new StringBuilder();
            string file = App.TagTestFile ?? string.Empty;
            report.AppendLine("file=" + file);

            if (!File.Exists(file))
            {
                report.AppendLine("error=file not found");
                File.WriteAllText(reportPath, report.ToString());
                Application.Current.Shutdown();
                return;
            }

            TagSnapshot before = TagStore.Read(file);
            report.AppendLine("before=" + before.Title + " / " + before.Artist + " / " + before.Album +
                              " / " + before.Genre + " / " + before.Year + " / track " + before.Track);

            var candidate = new TagCandidate
            {
                Provider = "diagnostic",
                Title = string.IsNullOrWhiteSpace(before.Title) ? "WmpDark probe" : before.Title + " (probe)",
                Artist = "WmpDark Probe Artist",
                AlbumArtist = "WmpDark Probe Artist",
                Album = "WmpDark Probe Album",
                Genre = "Probe",
                Year = "2026",
                Track = "7",
                Disc = "1",
                CoverUrl = App.TagTestCover ?? string.Empty
            };

            string error = await TagStore.ApplyAsync(
                file, candidate, App.TagTestCover is not null, CancellationToken.None);
            TagSnapshot after = TagStore.Read(file);

            report.AppendLine("writeError=" + error);
            report.AppendLine("after=" + after.Title + " / " + after.Artist + " / " + after.Album +
                              " / " + after.Genre + " / " + after.Year + " / track " + after.Track +
                              " / disc " + after.Disc + " / cover " + after.HasCover);
            string? folder = Path.GetDirectoryName(file);
            report.AppendLine("folderCover=" + (folder is not null && File.Exists(Path.Combine(folder, "Folder.jpg"))));
            report.AppendLine("result=" + (error.Length == 0
                && after.Artist == candidate.Artist
                && after.Album == candidate.Album
                && after.Genre == candidate.Genre
                && after.Year == candidate.Year
                && after.Track == candidate.Track
                ? "ok" : "FAILED"));

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown();
        }

        // ==================== playlists ====================

        private void SavePlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_tracks.Count == 0)
            {
                StatusText.Text = "The playlist is empty.";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Loc.T("Save playlist"),
                Filter = "M3U playlist|*.m3u|WPL playlist|*.wpl",
                FileName = "Playlist"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                if (Path.GetExtension(dialog.FileName).Equals(".wpl", StringComparison.OrdinalIgnoreCase))
                {
                    Playlists.SaveWpl(dialog.FileName, _tracks, Path.GetFileNameWithoutExtension(dialog.FileName));
                }
                else
                {
                    Playlists.SaveM3u(dialog.FileName, _tracks, true);
                }

                StatusText.Text = "Playlist saved: " + Path.GetFileName(dialog.FileName);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not save the playlist: " + ex.Message;
            }
        }

        private void LoadPlaylist_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("Load playlist"),
                Filter = "Playlists|*.m3u;*.m3u8;*.wpl|All files|*.*"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                List<string> files = Playlists.Load(dialog.FileName);

                if (files.Count == 0)
                {
                    StatusText.Text = "That playlist has no readable media paths.";
                    return;
                }

                AddFiles(files);
                StatusText.Text = "Loaded " + files.Count + " item(s) from " + Path.GetFileName(dialog.FileName);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not read the playlist: " + ex.Message;
            }
        }

        // ==================== tools window ====================

        // ==================== AI vocal remover ====================

        private void OpenVocalRemover(Track track)
        {
            var window = new VocalRemoverWindow(track, this) { Owner = this };
            window.Show();
        }

        /// <summary>Adds a separated stem to the playlist and starts it.</summary>
        internal void PlaySeparatedFile(string path)
        {
            AddFiles(new[] { path });

            for (int i = 0; i < _tracks.Count; i++)
            {
                if (string.Equals(_tracks[i].Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    PlayIndex(i);
                    break;
                }
            }
        }

        internal void AddSeparatedFiles(params string[] paths) => AddFiles(paths);

        /// <summary>The Tools button opens a menu: the missing-disc lookup comes first, then one
        /// item per Tools panel. The panel names are the same keys the Tools window nav uses.</summary>
        private void Tools_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement anchor)
            {
                OpenTools(0);
                return;
            }

            var menu = new ContextMenu
            {
                Style = (Style)FindResource("DarkContextMenu"),
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom
            };

            var missing = new MenuItem
            {
                Header = Loc.T("Missing disc…"),
                Style = (Style)FindResource("DarkMenuItem"),
                ToolTip = Loc.T("Search a disc that is not in the library; nothing is written.")
            };
            missing.Click += (_, _) => OpenMissingDisc();
            menu.Items.Add(missing);
            menu.Items.Add(new Separator());

            string[] panels =
            {
                "Tag & metadata",
                "Equalizer",
                "Auto-organize",
                "Duplicates",
                "Volume leveling",
                "Missing files",
                "Collections",
                "Media sharing",
                "CD metadata (freedb)",
                "Album check",
                "Tag assistant",
                "Settings"
            };

            for (int i = 0; i < panels.Length; i++)
            {
                int panel = i;
                var item = new MenuItem
                {
                    Header = Loc.T(panels[i]),
                    Style = (Style)FindResource("DarkMenuItem")
                };
                item.Click += (_, _) => OpenTools(panel);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        }

        /// <summary>Opens the bar code review window for a disc that is not in the library.
        /// It shows evidence only; nothing is written.</summary>
        internal void OpenMissingDisc()
        {
            var window = new MetadataReviewWindow(_settings, CurrentTrackForTools()) { Owner = this };
            window.Show();
            window.Activate();
        }

        private void Equalizer_Click(object sender, RoutedEventArgs e) => OpenTools(1);

        /// <summary>
        /// The FM toolbar button: one click switches the FM KPAS reception simulator on
        /// the native playback chain, with the values picked for WmpDark (Signal 30 dBuV,
        /// Emphasis 75 us, Stereo, Mix 100 %). No settings window is involved.
        /// </summary>
        private void FmKpas_Click(object sender, RoutedEventArgs e)
        {
            _settings.FmKpasEnabled = !_settings.FmKpasEnabled;
            if (_settings.FmKpasEnabled) _settings.AmRadioEnabled = false;
            SettingsStore.Save(_settings);
            _native?.ApplyFmKpas(_settings.FmKpasEnabled);
            _native?.ApplyAmRadio(_settings.AmRadioEnabled, BuildAmRadioOptions());
            UpdateFmKpasVisual();
            UpdateAmRadioVisual();

            StatusText.Text = _settings.FmKpasEnabled
                ? "FM KPAS on - Signal 30 dBuV, Emphasis 75 us, Stereo, Mix 100%"
                : "FM KPAS off";
        }

        private void UpdateFmKpasVisual()
        {
            FmKpasBtn.SetResourceReference(ForegroundProperty, _settings.FmKpasEnabled ? "AccentBrush" : "TextBrush");
        }

        private void AmRadio_Click(object sender, RoutedEventArgs e)
        {
            _settings.AmRadioEnabled = !_settings.AmRadioEnabled;
            if (_settings.AmRadioEnabled) _settings.FmKpasEnabled = false;
            SettingsStore.Save(_settings);
            _native?.ApplyFmKpas(_settings.FmKpasEnabled);
            _native?.ApplyAmRadio(_settings.AmRadioEnabled, BuildAmRadioOptions());
            UpdateFmKpasVisual();
            UpdateAmRadioVisual();

            StatusText.Text = _settings.AmRadioEnabled
                ? $"AM Radio on - tuning {_settings.AmRadioTuning:0.00}, mix {_settings.AmRadioMix:0}%, preset {(AmRadioPreset)Math.Clamp(_settings.AmRadioPreset,0,2)}, room {_settings.AmRadioRoom:0}%"
                : "AM Radio off";
        }

        private void AmRadio_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            var dlg = new AmRadioWindow(_settings) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                SettingsStore.Save(_settings);
                if (_settings.AmRadioEnabled) _settings.FmKpasEnabled = false;
                _native?.ApplyFmKpas(_settings.FmKpasEnabled);
                _native?.ApplyAmRadio(_settings.AmRadioEnabled, BuildAmRadioOptions());
                UpdateFmKpasVisual();
                UpdateAmRadioVisual();
                StatusText.Text = _settings.AmRadioEnabled
                    ? $"AM Radio on - tuning {_settings.AmRadioTuning:0.00}, mix {_settings.AmRadioMix:0}%, preset {(AmRadioPreset)Math.Clamp(_settings.AmRadioPreset,0,2)}, room {_settings.AmRadioRoom:0}%"
                    : "AM Radio off";
            }
        }

        private void UpdateAmRadioVisual()
        {
            AmRadioBtn.SetResourceReference(ForegroundProperty, _settings.AmRadioEnabled ? "AccentBrush" : "TextBrush");
        }

        private AmRadioOptions BuildAmRadioOptions()
        {
            return new AmRadioOptions
            {
                TuningOffset = Math.Clamp(_settings.AmRadioTuning, 0, 1),
                Mix = Math.Clamp(_settings.AmRadioMix, 0, 100),
                Preset = (AmRadioPreset)Math.Clamp(_settings.AmRadioPreset, 0, 2),
                Room = Math.Clamp(_settings.AmRadioRoom, 0, 100),
                Drive = 1.0
            };
        }

        private void OpenTools(int panel)
        {
            if (_toolsWindow is not null)
            {
                _toolsWindow.Activate();
                _toolsWindow.SelectTool(panel);
                return;
            }

            _toolsWindow = new ToolsWindow(this, _settings) { Owner = this };
            _toolsWindow.Show();
            _toolsWindow.SelectTool(panel);
        }

        internal void OnToolsClosed() => _toolsWindow = null;

        internal AppSettings Settings => _settings;

        internal IReadOnlyList<LibraryTrack> LibraryTracks => _library;

        /// <summary>Tools windows work from the index even when the Library view was never
        /// opened in this session, so make sure it is loaded before they read it.</summary>
        internal void EnsureLibraryLoadedForTools() => EnsureLibraryLoaded();

        internal IReadOnlyList<Track> PlaylistTracks => _tracks;

        internal string? DefaultLibraryRoot
        {
            get
            {
                string? folder = _libraryFolders.FirstOrDefault(Directory.Exists);
                return folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            }
        }

        internal LibraryTrack? FindLibraryTrack(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            return _library.FirstOrDefault(
                track => string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        internal LibraryTrack? CurrentTrackForTools()
        {
            string? path = _nativeActive
                ? _native?.CurrentPath
                : LocalPathOf(_engine?.CurrentUrl ?? string.Empty);

            LibraryTrack? found = FindLibraryTrack(path);
            if (found is not null)
            {
                return found;
            }

            Track? current = CurrentTrack();
            if (current is not null)
            {
                found = FindLibraryTrack(current.Path);
                if (found is not null)
                {
                    return found;
                }

                return new LibraryTrack
                {
                    Path = current.Path,
                    Title = current.Title,
                    Artist = current.Artist,
                    Duration = ParseDuration(current.DurationText)
                };
            }

            return SelectedLibraryTracks().FirstOrDefault();
        }

        internal List<LibraryTrack> SelectedLibraryTracks()
        {
            ListBox active = GridList.Visibility == Visibility.Visible ? GridList : LibraryList;
            var tracks = new List<LibraryTrack>();

            foreach (LibraryRow row in active.SelectedItems.OfType<LibraryRow>())
            {
                if (row.Track is not null && !tracks.Contains(row.Track))
                {
                    tracks.Add(row.Track);
                }
                else if (row.IsGroup)
                {
                    foreach (LibraryTrack track in TracksInGroup(row.GroupKey))
                    {
                        if (!tracks.Contains(track))
                        {
                            tracks.Add(track);
                        }
                    }
                }
            }

            return tracks;
        }

        /// <summary>
        /// WMP's parser is the primary source, but it returns nothing for some containers
        /// (FLAC in particular) and misses the ID3 fields inside WAV files: it reports a title
        /// and a length while reading neither artist nor album. TagLib# fills every field WMP
        /// left empty, so a tagged WAV indexes with its own album instead of the folder-name
        /// guess (which reads "Highest Place - Bob Fitts (1991)" backwards and titles the album
        /// "Bob Fitts").
        /// </summary>
        private MediaInfo DescribeMedia(string path, TagSnapshot? snapshot = null)
        {
            MediaInfo info = _engine?.Describe(path) ?? default;

            // WMP reads the RIFF INFO strings inside a WAV as Latin-1, so "Adoración" comes
            // back as "AdoraciÃ³n". The bytes are UTF-8, so repair the text before anything
            // groups or compares it.
            info = new MediaInfo(
                RepairTagText(info.Title),
                RepairTagText(info.Artist),
                RepairTagText(info.Album),
                RepairTagText(info.Genre),
                RepairTagText(info.Year),
                info.Duration);

            TagSnapshot tag = snapshot ?? TagStore.Read(path);
            if (tag.Error.Length > 0)
            {
                return info;
            }

            // WMP keeps its own metadata cache for WAV files, so a retagged file can keep
            // reporting the old artist, album or title (and its RIFF INFO reader is shaky).
            // The tags on disk are what the app writes and what other players show, so for
            // WAV the tag values win and WMP only fills what the file does not carry.
            if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                return new MediaInfo(
                    string.IsNullOrWhiteSpace(tag.Title) ? info.Title : tag.Title,
                    string.IsNullOrWhiteSpace(tag.Artist) ? info.Artist : tag.Artist,
                    string.IsNullOrWhiteSpace(tag.Album) ? info.Album : tag.Album,
                    string.IsNullOrWhiteSpace(tag.Genre) ? info.Genre : tag.Genre,
                    string.IsNullOrWhiteSpace(tag.Year) ? info.Year : tag.Year,
                    info.Duration > 0 ? info.Duration : tag.Duration);
            }

            bool complete = !string.IsNullOrWhiteSpace(info.Title)
                            && !string.IsNullOrWhiteSpace(info.Artist)
                            && !string.IsNullOrWhiteSpace(info.Album)
                            && info.Duration > 0;

            if (complete)
            {
                return info;
            }

            return new MediaInfo(
                string.IsNullOrWhiteSpace(info.Title) ? tag.Title : info.Title,
                string.IsNullOrWhiteSpace(info.Artist) ? tag.Artist : info.Artist,
                string.IsNullOrWhiteSpace(info.Album) ? tag.Album : info.Album,
                string.IsNullOrWhiteSpace(info.Genre) ? tag.Genre : info.Genre,
                string.IsNullOrWhiteSpace(info.Year) ? tag.Year : info.Year,
                info.Duration > 0 ? info.Duration : tag.Duration);
        }

        /// <summary>
        /// Text that reached us through WMP's ANSI decoding, decoded again as the UTF-8 it was
        /// stored as. Anything without the tell-tale "Ã" / "Â" sequences is left untouched,
        /// and a repair that does not produce clean text is discarded. WMP uses Windows-1252
        /// rather than ISO-8859-1, so "Él" arrives as "Ã‰" and not as "Ã".
        /// </summary>
        private static string RepairTagText(string value)
        {
            if (string.IsNullOrEmpty(value)
                || (!value.Contains('\u00C3') && !value.Contains('\u00C2')))
            {
                return value;
            }

            foreach (byte[]? bytes in new[] { Latin1Bytes(value), Cp1252Bytes(value) })
            {
                if (bytes is null)
                {
                    continue;
                }

                string repaired = Encoding.UTF8.GetString(bytes);

                if (!repaired.Contains('\uFFFD')
                    && !repaired.Contains('\u00C3') && !repaired.Contains('\u00C2'))
                {
                    return repaired;
                }
            }

            return value;
        }

        /// <summary>The bytes an ANSI reader saw, or null when a character is not Latin-1.</summary>
        private static byte[]? Latin1Bytes(string value)
        {
            var bytes = new List<byte>(value.Length);

            foreach (char c in value)
            {
                if (c > '\u00FF')
                {
                    return null;
                }

                bytes.Add((byte)c);
            }

            return bytes.ToArray();
        }

        private static readonly Dictionary<char, byte> Cp1252High = new Dictionary<char, byte>
        {
            ['\u20AC'] = 0x80, ['\u201A'] = 0x82, ['\u0192'] = 0x83, ['\u201E'] = 0x84, ['\u2026'] = 0x85,
            ['\u2020'] = 0x86, ['\u2021'] = 0x87, ['\u02C6'] = 0x88, ['\u2030'] = 0x89, ['\u0160'] = 0x8A,
            ['\u2039'] = 0x8B, ['\u0152'] = 0x8C, ['\u017D'] = 0x8E, ['\u2018'] = 0x91, ['\u2019'] = 0x92,
            ['\u201C'] = 0x93, ['\u201D'] = 0x94, ['\u2022'] = 0x95, ['\u2013'] = 0x96, ['\u2014'] = 0x97,
            ['\u02DC'] = 0x98, ['\u2122'] = 0x99, ['\u0161'] = 0x9A, ['\u203A'] = 0x9B, ['\u0153'] = 0x9C,
            ['\u017E'] = 0x9E, ['\u0178'] = 0x9F
        };

        /// <summary>The bytes a Windows-1252 reader saw, or null when a character is not in it.</summary>
        private static byte[]? Cp1252Bytes(string value)
        {
            var bytes = new List<byte>(value.Length);

            foreach (char c in value)
            {
                if (c < '\u0080' || (c >= '\u00A0' && c <= '\u00FF'))
                {
                    bytes.Add((byte)c);
                }
                else if (Cp1252High.TryGetValue(c, out byte high))
                {
                    bytes.Add(high);
                }
                else
                {
                    return null;
                }
            }

            return bytes.ToArray();
        }

        internal void ApplyEqualizerSettings(AppSettings settings) => PlayerSetEqualizer();

        /// <summary>The leveling correction to use for a file, honouring the setting.</summary>
        private double TrackGain(string path)
        {
            if (!_settings.ApplyLeveling || string.IsNullOrEmpty(path))
            {
                return 0;
            }

            return LevelingStore.TryGet(path, out double gainDb) ? gainDb : 0;
        }

        /// <summary>Re-applies leveling after analysis or a settings change, without restarting.</summary>
        internal void RefreshLevelingForCurrentTrack()
        {
            if (_native is not null && _nativeActive)
            {
                _native.TrackGainDb = TrackGain(_native.CurrentPath);
            }
        }

        /// <summary>The host the running engine will open the next track through.</summary>
        internal AudioHost NativeAudioHost => _native?.Host ?? AudioHosts.Parse(_settings.AudioHost);

        internal void ApplySettingsChanged()
        {
            if (_native is not null)
            {
                _native.HiResOutput = _settings.HiResOutput;
                _native.Host = AudioHosts.Parse(_settings.AudioHost);
            }

            UpdateEngineLabel();

            PlayerSetEqualizer();
            UpdatePartyMode();
            RefreshLevelingForCurrentTrack();

            StatusText.Text = "Settings saved";
        }

        /// <summary>Writes happened in the Tools window; refresh one entry in place.</summary>
        internal void NotifyTagsChanged(LibraryTrack track, bool persist = true)
        {
            TagSnapshot snapshot = TagStore.Read(track.Path);

            if (snapshot.Title.Length > 0)
            {
                track.Title = snapshot.Title;
            }

            track.Artist = snapshot.Artist;
            track.AlbumArtist = snapshot.AlbumArtist;
            track.Album = snapshot.Album;
            track.Genre = snapshot.Genre;
            track.Year = snapshot.Year;
            track.Compilation = snapshot.Compilation;
            track.DiscNumber = ParseNumber(snapshot.Disc);
            track.TrackNumber = ParseNumber(snapshot.Track);

            try
            {
                var file = new FileInfo(track.Path);
                if (file.Exists)
                {
                    track.Size = file.Length;
                    track.ModifiedTicks = file.LastWriteTimeUtc.Ticks;
                }
            }
            catch (Exception)
            {
                // A file that vanished keeps its old stamp.
            }

            FolderTags.Fill(track);

            foreach (Track listed in _tracks.Where(
                         listed => string.Equals(listed.Path, track.Path, StringComparison.OrdinalIgnoreCase)))
            {
                listed.Title = string.IsNullOrWhiteSpace(track.Title)
                    ? Path.GetFileNameWithoutExtension(track.Path)
                    : track.Title;
                listed.Artist = track.Artist;
            }

            if (persist)
            {
                NotifyLibraryChanged();
            }

            if (_nativeActive && string.Equals(_native?.CurrentPath, track.Path, StringComparison.OrdinalIgnoreCase))
            {
                NativeTitle.Text = track.Title;
                NativeArtist.Text = track.ArtistLine;
                NowTitle.Text = track.Title;
                NowArtist.Text = track.ArtistLine;
            }

            if (string.Equals(_native?.CurrentPath, track.Path, StringComparison.OrdinalIgnoreCase)
                || string.Equals(LocalPathOf(_engine?.CurrentUrl ?? string.Empty), track.Path, StringComparison.OrdinalIgnoreCase))
            {
                SetNowArt(track.Path);
            }
        }

        /// <summary>
        /// Auto-organize can move files outside the indexed folders. Adding the destination
        /// keeps them in the library on the next start instead of silently dropping them.
        /// </summary>
        internal void EnsureLibraryRoot(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return;
            }

            if (_libraryFolders.Any(existing => string.Equals(existing, folder, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            _libraryFolders.Add(folder);
            NotifyLibraryChanged();
        }

        internal void NotifyLibraryChanged()
        {
            LibraryStore.Save(new LibraryCache
            {
                Version = LibraryCache.CurrentVersion,
                Folders = _libraryFolders,
                Tracks = _library
            });

            RefreshLibraryView();
        }

        internal void RemoveLibraryTracks(IEnumerable<string> paths)
        {
            var removed = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            if (removed.Count == 0)
            {
                return;
            }

            _library.RemoveAll(track => removed.Contains(track.Path));
            Artwork.Clear();
            NotifyLibraryChanged();

            if (_currentIndex >= 0
                && _currentIndex < _tracks.Count
                && removed.Contains(_tracks[_currentIndex].Path))
            {
                PlayerStop();
                _currentIndex = -1;
            }
        }

        internal void ApplyVisualizationAndRestart()
        {
            try
            {
                _engine?.Stop();

                if (_ax is not null)
                {
                    Host.Child = null;
                    _ax.Dispose();
                    _ax = null;
                }

                _ax = new AxWmp();
                Host.Child = _ax;

                object? ocx = _ax.OcxObject;
                if (ocx is null)
                {
                    throw new InvalidOperationException("The WMP control did not return a COM object.");
                }

                _engine = new WmpEngine(ocx);
                _engine.Initialize();
                _engine.Volume = _volume;
                _engine.Mute = _muted;

                StatusText.Text = "WMP engine restarted with the new visualisation";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not restart the WMP engine: " + ex.Message;
            }
        }

        internal void OpenWmpLegacy() => OpenFullPlayer();

        private void UpdatePartyMode()
        {
            bool locked = _settings.PartyMode;

            if (PlaylistRemoveBtn is not null)
            {
                PlaylistRemoveBtn.IsEnabled = !locked;
            }

            if (ClearPlaylistBtn is not null)
            {
                ClearPlaylistBtn.IsEnabled = !locked;
            }

            if (PlaylistList is not null)
            {
                PlaylistList.ToolTip = locked ? "Party mode: playlist editing is locked" : null;
            }
        }

        private static double ParseDuration(string text)
        {
            string[] parts = text.Split(':');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int minutes)
                && int.TryParse(parts[1], out int seconds))
            {
                return minutes * 60 + seconds;
            }

            return 0;
        }

        /// <summary>
        /// <c>--playbacktrace &lt;report&gt;</c>: follows the path a library double-click takes —
        /// an album queue with gapless hand-offs — through the real Play/Pause and Stop
        /// handlers, and records what the transport and the native device actually did.
        /// </summary>
        internal async void RunPlaybackTrace(string reportPath)
        {
            var report = new StringBuilder();
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-trace-" + Guid.NewGuid().ToString("N"));
            bool pass = false;

            try
            {
                Directory.CreateDirectory(folder);

                string album = @"C:\Users\adminstrators1\Music\A y A\CD Rips\Prince Of Peace";
                var files = new List<string>();

                if (Directory.Exists(album))
                {
                    files.AddRange(Directory.GetFiles(album, "*.wav").OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                }

                if (files.Count == 0)
                {
                    files.Add(WriteSineWav(Path.Combine(folder, "trace-44k.wav"), 44100, 16, 45));
                }

                // PlayTrackList rebuilds the queue and starts at the clicked row; reproduce it.
                _tracks.Clear();
                foreach (string path in files)
                {
                    _tracks.Add(new Track(path)
                    {
                        Title = Path.GetFileNameWithoutExtension(path),
                        Artist = "Dave Bell",
                        DurationText = "--:--"
                    });
                }

                UpdatePlaylistCount();

                report.AppendLine("config hiRes=" + _settings.HiResOutput +
                                  " nativeAudio=" + _settings.NativeAudio +
                                  " eq=" + _settings.Equalizer.Enabled +
                                  " leveling=" + _settings.ApplyLeveling);
                report.AppendLine("queue=" + _tracks.Count + " first='" + Path.GetFileName(_tracks[0].Path) + "'");

                double last = double.NaN;
                int rewinds = 0;

                string Snapshot(string label)
                {
                    double position = PlayerPosition;

                    if (!double.IsNaN(last) && position < last - 1.0)
                    {
                        rewinds++;
                    }

                    last = position;

                    return label +
                           " state=" + PlayerState +
                           " pos=" + position.ToString("0.00") +
                           " dur=" + PlayerDuration.ToString("0.00") +
                           " nativeActive=" + _nativeActive +
                           " nativeState=" + (_native?.PlayState ?? 0) +
                           " hiResActive=" + (_native?.HiResActive ?? false) +
                           " exclusive=" + (_native?.OutputExclusive ?? false) +
                           " dsp=" + (_native?.DspActive ?? false) +
                           " engineState=" + (_engine?.PlayState ?? 0) +
                           " nativeError='" + (_native?.LastError ?? string.Empty) + "'" +
                           " hiResReason='" + (_native?.HiResFallbackReason ?? string.Empty) + "'" +
                           " file='" + Path.GetFileName(PlayerUrl) + "'";
                }

                PlayIndex(0);
                await Task.Delay(1200);
                report.AppendLine(Snapshot("playing"));
                bool opened = PlayerState == 3 && PlayerPosition > 0.2;

                // The exact handler the Play/Pause button calls, mid-track.
                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(400);
                double held1 = PlayerPosition;
                int pausedState = PlayerState;
                report.AppendLine(Snapshot("pausedA"));
                await Task.Delay(2200);
                double held2 = PlayerPosition;
                int pausedState2 = PlayerState;
                report.AppendLine(Snapshot("pausedB"));

                bool pauseHeld = held1 > 0.2 && pausedState == 2 && pausedState2 == 2 &&
                                 Math.Abs(held2 - held1) < 0.12;

                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(1600);
                double resumedAt = PlayerPosition;
                int resumedState = PlayerState;
                report.AppendLine(Snapshot("resumed"));

                bool resumeOk = resumedState == 3 && resumedAt > held2 + 0.3;

                // A few seconds later, press Pause again: the state the screenshots show.
                await Task.Delay(5000);
                report.AppendLine(Snapshot("deep"));

                int trackAtPause = _currentIndex;
                int unforcedBeforePause = TraceText().Split("deviceStop manual=False").Length - 1;

                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(400);
                double late1 = PlayerPosition;
                int lateState1 = PlayerState;
                report.AppendLine(Snapshot("pausedC"));
                await Task.Delay(2200);
                double late2 = PlayerPosition;
                int lateState2 = PlayerState;
                report.AppendLine(Snapshot("pausedD"));

                int unforcedAfterPause = TraceText().Split("deviceStop manual=False").Length - 1;

                // The pause stops and releases the device on purpose, so a manual stop is
                // expected. What must not happen is a device stop the app did not ask for, a
                // jump to another track, or a clock that keeps moving.
                bool pauseQuiet = unforcedAfterPause == unforcedBeforePause && _currentIndex == trackAtPause;

                bool lateHeld = late1 > held2 + 1.0 && lateState1 == 2 && lateState2 == 2 &&
                                Math.Abs(late2 - late1) < 0.12 && pauseQuiet;

                report.AppendLine("pauseQuiet=" + pauseQuiet + " unforcedStops=" + unforcedAfterPause +
                                  " track=" + _currentIndex);

                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(1200);
                report.AppendLine(Snapshot("resumedLate"));

                // A device reset or a finished track leaves the transport saying "not
                // playing" with the file still loaded. Play must continue from where it is
                // instead of restarting the song from zero.
                double beforeSim = PlayerPosition;
                _native?.SimulateStateForDiagnostics(8);
                await Task.Delay(150);
                int simulated = PlayerState;
                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(900);
                double afterSim = PlayerPosition;
                report.AppendLine(Snapshot("playFromStopped"));

                bool playFromStopped = simulated == 8 && afterSim >= beforeSim + 0.3;

                // The media keys on a keyboard arrive as WM_APPCOMMAND, not as clicks.
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                MediaKey(hwnd, 14);
                await Task.Delay(500);
                bool keyPaused = PlayerState == 2;
                report.AppendLine(Snapshot("mediaKeyPause"));

                MediaKey(hwnd, 14);
                await Task.Delay(900);
                bool keyResumed = PlayerState == 3;
                report.AppendLine(Snapshot("mediaKeyPlay"));

                last = double.NaN;
                MediaKey(hwnd, 13);
                await Task.Delay(600);
                bool keyStopped = PlayerState != 3 && string.IsNullOrEmpty(PlayerUrl);
                report.AppendLine(Snapshot("mediaKeyStop"));

                bool stopOk = PlayerState != 3 && string.IsNullOrEmpty(PlayerUrl);

                // The case from the screenshots: the native engine is enabled, but its open
                // failed and the track is coming out of WMP, which has no filter chain.
                _settings.NativeAudio = true;
                _native?.Stop();
                _nativeActive = false;
                _engine?.Open(files[0]);
                _engine?.Play();
                await Task.Delay(2000);
                report.AppendLine(Snapshot("wmpPlaying"));
                bool wmpPlaying = !_nativeActive && PlayerState == 3;

                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(700);
                bool wmpPaused = PlayerState == 2;
                report.AppendLine(Snapshot("wmpPaused"));

                PlayPause_Click(this, new RoutedEventArgs());
                await Task.Delay(900);
                bool wmpResumed = PlayerState == 3;
                report.AppendLine(Snapshot("wmpResumed"));

                last = double.NaN;
                MediaKey(hwnd, 13);
                await Task.Delay(700);
                bool wmpStopped = PlayerState != 3;
                report.AppendLine(Snapshot("wmpStopped"));

                Stop_Click(this, new RoutedEventArgs());
                await Task.Delay(600);
                report.AppendLine(Snapshot("stopped"));

                pass = opened && pauseHeld && resumeOk && lateHeld && playFromStopped &&
                       keyPaused && keyResumed && keyStopped && stopOk && rewinds == 0 &&
                       wmpPlaying && wmpPaused && wmpResumed && wmpStopped;
                report.AppendLine("checks opened=" + opened + " pauseHeld=" + pauseHeld +
                                  " resume=" + resumeOk + " latePauseHeld=" + lateHeld +
                                  " playFromStopped=" + playFromStopped +
                                  " keyPaused=" + keyPaused + " keyResumed=" + keyResumed +
                                  " keyStopped=" + keyStopped +
                                  " stop=" + stopOk + " rewinds=" + rewinds);
                report.AppendLine("wmpChecks wmpPlaying=" + wmpPlaying +
                                  " wmpPaused=" + wmpPaused + " wmpResumed=" + wmpResumed +
                                  " wmpStopped=" + wmpStopped);
            }
            catch (Exception ex)
            {
                report.AppendLine("trace=FAILED " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }
            }

            report.AppendLine("playback=" + (pass ? "PASS" : "FAILED"));
            report.AppendLine("--- trace ---");
            report.AppendLine(TraceText());

            try
            {
                File.WriteAllText(reportPath, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }

            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>Auto-DJ: continue with a related track from the library instead of stopping.</summary>
        private bool TryAutoDj()
        {
            if (!_settings.AutoDj || _library.Count == 0)
            {
                return false;
            }

            LibraryTrack? current = FindLibraryTrack(CurrentTrack()?.Path);
            IEnumerable<LibraryTrack> pool = _library;

            if (current is not null)
            {
                pool = pool.Where(track => !string.Equals(track.Path, current.Path, StringComparison.OrdinalIgnoreCase));

                List<LibraryTrack> related = pool
                    .Where(track =>
                        (!string.IsNullOrWhiteSpace(current.Genre)
                         && track.Genre.Equals(current.Genre, StringComparison.CurrentCultureIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(current.Artist)
                            && track.Artist.Equals(current.Artist, StringComparison.CurrentCultureIgnoreCase)))
                    .OrderByDescending(track =>
                        track.Genre.Equals(current.Genre, StringComparison.CurrentCultureIgnoreCase) ? 2 : 0)
                    .ThenByDescending(track =>
                        track.Artist.Equals(current.Artist, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0)
                    .ThenBy(_ => Random.Shared.Next())
                    .ToList();

                if (related.Count > 0)
                {
                    pool = related;
                }
                else
                {
                    pool = pool.OrderBy(_ => Random.Shared.Next());
                }
            }

            LibraryTrack? pick = pool.FirstOrDefault();
            if (pick is null)
            {
                return false;
            }

            int added = AddToPlaylist(new[] { pick });
            if (added == 0 && _tracks.Count > 0)
            {
                return false;
            }

            int index = _tracks.ToList().FindIndex(
                track => string.Equals(track.Path, pick.Path, StringComparison.OrdinalIgnoreCase));

            if (index < 0)
            {
                return false;
            }

            PlayIndex(index, false);
            StatusText.Text = "Auto-DJ: " + pick.Title;
            return true;
        }
    }
}
