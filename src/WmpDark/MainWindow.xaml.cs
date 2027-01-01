using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using WmpDark.Metadata;
using WmpDark.Tools;

namespace WmpDark
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<Track> _tracks = new ObservableCollection<Track>();
        private readonly DispatcherTimer _tick;

        private AxWmp? _ax;
        private WmpEngine? _engine;
        private WindowChrome? _normalChrome;

        private bool _userSeeking;
        private int _currentIndex = -1;
        private int _lastState = -1;

        private bool _shuffle;
        private int _repeat;          // 0 = off, 1 = repeat all, 2 = repeat one
        private bool _muted;
        private int _volume = 70;

        private string _artUrl = string.Empty;

        /// <summary>The URL the pane's selection was last moved for, so it is not moved on every tick.</summary>
        private string _selectionSyncUrl = string.Empty;

        private bool _fullscreen;
        private WindowState _restoreState = WindowState.Normal;
        private Rect _restoreBounds;
        private ChromeMetrics _normalMetrics;

        public MainWindow()
        {
            ThemeService.Initialize();
            InitializeComponent();
            RefreshThemeChrome();

            _normalChrome = WindowChrome.GetWindowChrome(this);
            _normalMetrics = new ChromeMetrics(
                TitleRowDef.Height,
                ToolbarRowDef.Height,
                TransportRowDef.Height,
                StatusRowDef.Height,
                PlaylistColDef.Width);
            PlaylistList.ItemsSource = _tracks;

            InitializeProFeatures();

            _tick = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _tick.Tick += (_, _) => RefreshUi();

            Loaded += MainWindow_Loaded;

            // A reel runs in a second copy of the app beside the player: it must not show a
            // taskbar button or take the focus away from the window the user is using.
            if (!string.IsNullOrEmpty(App.ReelPath))
            {
                ShowActivated = false;
                ShowInTaskbar = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = SystemParameters.VirtualScreenLeft - 1600;
                Top = SystemParameters.VirtualScreenTop - 200;
            }

            UpdateShuffleVisual();
            UpdateRepeatVisual();
            UpdateMuteVisual();
            UpdatePlaylistCount();
            SetupLibrary();
        }

        // ==================== startup ====================

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Windows.Forms.Application.OleRequired();

                _ax = new AxWmp();
                Host.Child = _ax;

                object? ocx = _ax.OcxObject;
                if (ocx is null)
                {
                    throw new InvalidOperationException("The Windows Media Player control did not return a COM object.");
                }

                _engine = new WmpEngine(ocx);
                _engine.Initialize();
                _engine.Volume = _volume;

                _tick.Start();

                // Media keys go to the focused window as WM_APPCOMMAND; WPF does not turn
                // them into Click events, so the transport has to read them itself.
                var hwndSource = System.Windows.Interop.HwndSource.FromHwnd(
                    new System.Windows.Interop.WindowInteropHelper(this).Handle);
                hwndSource?.AddHook(WindowMessageHook);

                StatusText.Text = "WMP engine " + _engine.Version;
            }
            catch (Exception ex)
            {
                _engine = null;
                HintTitle.Text = "Windows Media Player engine unavailable";
                HintBody.Text =
                    "Add \"Windows Media Player Legacy\" from Settings > Apps > Optional features, " +
                    "then restart this app.\n\n" + ex.Message;
                StatusText.Text = "engine unavailable";
            }

            if (!string.IsNullOrEmpty(App.ProbePath))
            {
                string report = _engine is null ? "engine=FAILED" : _engine.Probe();

                try
                {
                    File.WriteAllText(App.ProbePath, report);
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrEmpty(App.AbTestPath))
            {
                RunAbCheck(App.AbTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.AbUiPath))
            {
                RunAbUiCheck(App.AbUiPath, App.AbUiPngPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.ModeCheckPath))
            {
                RunModeCheck(App.ModeCheckPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.FacetUiPath))
            {
                RunFacetUiCheck(App.FacetUiPath, App.AbUiPngPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.ResolveCheckPath))
            {
                RunResolveCheck(App.ResolveCheckPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.IntegrationCheckPath))
            {
                RunIntegrationCheck(App.IntegrationCheckPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.ToolsTestPath))
            {
                RunToolsTest(App.ToolsTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.FmTestPath))
            {
                RunFmKpasTest(App.FmTestPath, App.FmTestInput ?? string.Empty, App.FmTestReference ?? string.Empty);
                return;
            }
            if (!string.IsNullOrEmpty(App.AmTestPath))
            {
                RunAmRadioTest(App.AmTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.NowPlayingTestPath))
            {
                RunNowPlayingHighlightTest(App.NowPlayingTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.FullscreenTestPath))
            {
                RunFullscreenCheck(App.FullscreenTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.HiResTestPath))
            {
                RunHiResTest(App.HiResTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.HostTestPath))
            {
                RunHostTest(App.HostTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.CfaTestPath))
            {
                RunFolderAccessTest(App.CfaTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.DeviceTestPath))
            {
                RunDeviceTest(App.DeviceTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.VolumeTestPath))
            {
                RunVolumeTest(App.VolumeTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.TransportTestPath))
            {
                RunTransportTest(App.TransportTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.PlaybackTracePath))
            {
                RunPlaybackTrace(App.PlaybackTracePath);
                return;
            }

            if (!string.IsNullOrEmpty(App.LanguageTestPath))
            {
                RunLanguageTest(App.LanguageTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.MetadataReportPath))
            {
                RunMetadataDiagnostic(App.MetadataReportPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.TagTestReportPath))
            {
                RunTagDiagnostic(App.TagTestReportPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.LibraryReportPath))
            {
                WriteLibraryReport(App.LibraryReportPath);
                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrEmpty(App.LibraryRebuildPath))
            {
                RunLibraryUiCheck(App.LibraryRebuildPath, true);
                return;
            }

            if (!string.IsNullOrEmpty(App.LibraryUiReportPath))
            {
                RunLibraryUiCheck(App.LibraryUiReportPath, false);
                return;
            }

            if (!string.IsNullOrEmpty(App.ReelPath))
            {
                RunReel(App.ReelPath, App.ReelSeconds);
                return;
            }

            if (!string.IsNullOrEmpty(App.RowMenuReportPath))
            {
                RunRowMenuCheck(App.RowMenuReportPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.WindowShotPath))
            {
                RunWindowShot(App.WindowShotPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.AudioTestPath))
            {
                RunAudioFormatTest(App.AudioTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.LayoutTestPath))
            {
                RunLayoutTest(App.LayoutTestPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.QueueMenuReportPath))
            {
                RunQueueMenuCheck(App.QueueMenuReportPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.QueueCheckPath))
            {
                RunQueueCheck(App.QueueCheckPath);
                return;
            }

            if (!string.IsNullOrEmpty(App.SeparateTestPath))
            {
                RunSeparateTest(App.SeparateTestPath, App.SeparateFile ?? string.Empty);
                return;
            }

            if (!string.IsNullOrEmpty(App.TagDumpPath))
            {
                RunTagDump(App.TagDumpPath, App.DiagnosticRoots ?? string.Empty);
                return;
            }

            if (!string.IsNullOrEmpty(App.AlbumReportPath))
            {
                RunAlbumReport(App.AlbumReportPath, App.DiagnosticRoots ?? string.Empty);
                return;
            }

            if (!string.IsNullOrEmpty(App.AlbumAuditReportPath))
            {
                RunAlbumAuditReport(App.AlbumAuditReportPath);
                return;
            }

            RunSelfTestIfRequested();
        }

        // ==================== work area ====================

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public int Flags;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public NativePoint Reserved;
            public NativePoint MaxSize;
            public NativePoint MaxPosition;
            public NativePoint MinTrackSize;
            public NativePoint MaxTrackSize;
        }

        private const int WmGetMinMaxInfo = 0x0024;
        private const int MonitorDefaultToNearest = 0x00000002;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        /// <summary>
        /// Rewrites the maximized bounds in a WM_GETMINMAXINFO message so the window ends at the
        /// monitor work area instead of the raw monitor rect. Values are physical pixels, which is
        /// what the message carries in a per-monitor DPI-aware process.
        /// </summary>
        private static void ClampMaximizeToWorkArea(IntPtr hwnd, IntPtr lParam)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);

            if (monitor == IntPtr.Zero || lParam == IntPtr.Zero)
            {
                return;
            }

            var info = new MonitorInfo
            {
                Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()
            };

            if (!GetMonitorInfo(monitor, ref info))
            {
                return;
            }

            var limits = System.Runtime.InteropServices.Marshal.PtrToStructure<MinMaxInfo>(lParam);

            limits.MaxPosition.X = info.Work.Left - info.Monitor.Left;
            limits.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
            limits.MaxSize.X = info.Work.Right - info.Work.Left;
            limits.MaxSize.Y = info.Work.Bottom - info.Work.Top;

            System.Runtime.InteropServices.Marshal.StructureToPtr(limits, lParam, true);
        }

        /// <summary>
        /// <c>--layouttest &lt;report&gt;</c>: maximizes the real window and proves the transport and the
        /// "Playing / Engine" status line sit inside the monitor work area instead of running under
        /// the taskbar, which is what a maximized <c>WindowStyle=None</c> window does by default.
        /// </summary>
        private void RunLayoutTest(string reportPath)
        {
            WindowState = WindowState.Maximized;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };

            timer.Tick += (_, _) =>
            {
                timer.Stop();

                var report = new StringBuilder();
                bool pass = false;

                try
                {
                    UpdateLayout();
                    PumpDispatcher();

                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    GetWindowRect(hwnd, out NativeRect window);

                    var info = new MonitorInfo
                    {
                        Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()
                    };

                    IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                    bool monitorOk = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);

                    NativeRect work = monitorOk ? info.Work : default;
                    NativeRect screen = monitorOk ? info.Monitor : default;

                    Point statusTop = StatusRow.PointToScreen(new Point(0, 0));
                    Point statusBottom = StatusRow.PointToScreen(
                        new Point(StatusRow.ActualWidth, StatusRow.ActualHeight));
                    Point transportTop = TransportRow.PointToScreen(new Point(0, 0));
                    Point transportBottom = TransportRow.PointToScreen(
                        new Point(TransportRow.ActualWidth, TransportRow.ActualHeight));

                    report.AppendLine("state=" + WindowState);
                    report.AppendLine($"window={window.Left},{window.Top},{window.Right},{window.Bottom}");
                    report.AppendLine($"screen={screen.Left},{screen.Top},{screen.Right},{screen.Bottom}");
                    report.AppendLine($"work={work.Left},{work.Top},{work.Right},{work.Bottom}");
                    report.AppendLine($"transport={transportTop.Y:0.0}..{transportBottom.Y:0.0}" +
                                      $" height={TransportRow.ActualHeight:0.0}" +
                                      $" visible={TransportRow.Visibility}");
                    report.AppendLine($"status={statusTop.Y:0.0}..{statusBottom.Y:0.0}" +
                                      $" height={StatusRow.ActualHeight:0.0}" +
                                      $" visible={StatusRow.Visibility}" +
                                      $" text='{StatusText.Text}'");

                    bool statusShown = StatusRow.Visibility == Visibility.Visible &&
                                       StatusRow.ActualHeight >= 18;
                    bool transportShown = TransportRow.Visibility == Visibility.Visible &&
                                          TransportRow.ActualHeight >= 60;
                    bool windowInWork = window.Bottom <= work.Bottom && window.Top >= work.Top &&
                                        window.Right <= work.Right;
                    bool rowsInWork = statusBottom.Y <= work.Bottom + 0.5 &&
                                      statusTop.Y >= work.Top &&
                                      transportBottom.Y <= work.Bottom + 0.5;
                    bool rowsInWindow = statusBottom.Y <= window.Bottom + 0.5 &&
                                        transportBottom.Y <= window.Bottom + 0.5;

                    report.AppendLine($"inWorkArea window={windowInWork} rows={rowsInWork}");
                    report.AppendLine($"inWindow rows={rowsInWindow}");
                    report.AppendLine($"shown status={statusShown} transport={transportShown}");
                    report.AppendLine($"missingBelow={Math.Max(0, statusBottom.Y - work.Bottom):0.0}" +
                                      $" windowOverflow={Math.Max(0, window.Bottom - work.Bottom):0.0}");

                    pass = monitorOk && statusShown && transportShown && windowInWork &&
                           rowsInWork && rowsInWindow;
                }
                catch (Exception ex)
                {
                    report.AppendLine("layout=FAILED " + ex.GetType().Name + ": " + ex.Message);
                }

                if (!report.ToString().Contains("layout=", StringComparison.Ordinal))
                {
                    report.AppendLine("layout=" + (pass ? "PASS" : "FAILED"));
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
            };

            timer.Start();
        }

        /// <summary>
        /// <c>--selftest &lt;file&gt;</c>: report whether the engine hosted, then quit.
        /// </summary>
        private void RunSelfTestIfRequested()
        {
            string? path = App.SelfTestPath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();

                string? media = App.SelfTestMedia;
                if (media is not null)
                {
                    AddFiles(new[] { media });
                }

                var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                settle.Tick += (_, _) =>
                {
                    settle.Stop();

                    string version = _engine is null ? "engine=FAILED" : "engine=" + _engine.Version;
                    string playback = _engine is null
                        ? "play=unavailable"
                        : $"play=state:{PlayerState} pos:{PlayerPosition:0.0}s dur:{PlayerDuration:0.0}s native:{_nativeActive}";

                    string report = version + Environment.NewLine +
                                    "status=" + StatusText.Text + Environment.NewLine +
                                    "host=" + (Host.Child is null ? "none" : "ok") + Environment.NewLine +
                                    playback + Environment.NewLine +
                                    "detail=" + HintBody.Text.Replace(Environment.NewLine, " ") + Environment.NewLine;

                    try
                    {
                        File.WriteAllText(path, report);
                    }
                    catch (Exception)
                    {
                        // Diagnostics only; a failed write must not keep the app running.
                    }

                    Application.Current.Shutdown();
                };
                settle.Start();
            };
            timer.Start();
        }

        // ==================== ui refresh ====================

        private void RefreshUi()
        {
            if (_engine is null && _native is null)
            {
                return;
            }

            int state = PlayerState;
            PlayPauseGlyph.Text = state == 3 ? "\uE769" : "\uE768";

            double duration = PlayerDuration;
            double position = PlayerPosition;

            if (!_userSeeking)
            {
                Seek.Maximum = duration > 0 ? duration : 1;
                Seek.Value = duration > 0 ? Math.Min(position, duration) : 0;
                TimeText.Text = MediaFiles.FormatTime(position) + " / " + MediaFiles.FormatTime(duration);
            }

            string url = PlayerUrl;
            bool hasMedia = !string.IsNullOrEmpty(url);
            bool native = _nativeActive && hasMedia;

            NativeSurface.Visibility = native ? Visibility.Visible : Visibility.Collapsed;
            HostGrid.Visibility = !native && hasMedia ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Visibility = hasMedia ? Visibility.Collapsed : Visibility.Visible;

            if (hasMedia)
            {
                string title = PlayerTitle;
                string artist = PlayerArtist;
                NowTitle.Text = string.IsNullOrWhiteSpace(title) ? "Unknown title" : title;
                NowArtist.Text = artist ?? string.Empty;
                NativeTitle.Text = NowTitle.Text;
                NativeArtist.Text = NowArtist.Text;
                SyncSelectionToCurrent(MediaFiles.ToUrl(url));

                string artKey = native ? url : MediaFiles.ToUrl(url);
                if (!string.Equals(artKey, _artUrl, StringComparison.OrdinalIgnoreCase))
                {
                    _artUrl = artKey;
                    SetNowArt(native ? url : LocalPathOf(url));
                }
            }

            if (!native && state == 8 && _lastState != 8)
            {
                OnMediaEnded();
            }

            _lastState = state;
        }

        private void SetNowArt(string? path)
        {
            ImageSource? art = Artwork.ForTrack(path, 132);
            NowArt.Source = art;
            NowArtGlyph.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;

            ImageSource? large = Artwork.ForTrack(path, 320);
            NativeArt.Source = large;
            NativeBackdrop.Source = large;
        }

        private static string? LocalPathOf(string url)
        {
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.IsFile)
                {
                    return uri.LocalPath;
                }
            }
            catch (Exception)
            {
                // A stream URL simply has no local cover to look up.
            }

            return null;
        }

        /// <summary>
        /// Follows the playing track, but only when it changes. Doing this on every 250 ms
        /// refresh took the selection back from the row the user had just clicked, so a
        /// right-click never stayed marked and the reorder buttons acted on the playing row.
        /// </summary>
        private void SyncSelectionToCurrent(string url)
        {
            bool changed = !string.Equals(url, _selectionSyncUrl, StringComparison.OrdinalIgnoreCase);
            _selectionSyncUrl = url;

            int index = IndexOfUrl(url);
            if (!changed || index < 0 || PlaylistList.SelectedIndex == index)
            {
                return;
            }

            PlaylistList.SelectedIndex = index;
            PlaylistList.ScrollIntoView(_tracks[index]);
        }

        private int IndexOfUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return -1;
            }

            for (int i = 0; i < _tracks.Count; i++)
            {
                if (string.Equals(MediaFiles.ToUrl(_tracks[i].Path), url, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private void UpdatePlaylistCount()
        {
            PlaylistCount.Text = _tracks.Count == 1 ? "1 item" : _tracks.Count + " items";
        }

        // ==================== playback ====================

        private void AddFiles(IEnumerable<string> paths)
        {
            if (_engine is null)
            {
                return;
            }

            List<string> candidates = paths.ToList();
            List<string> media = candidates
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p) && MediaFiles.IsMedia(p))
                .ToList();

            int skipped = candidates.Count - media.Count;
            int added = 0;
            int firstNew = _tracks.Count;

            System.Windows.Input.Cursor previous = this.Cursor;
            this.Cursor = Cursors.Wait;

            try
            {
                foreach (string path in media)
                {
                    if (_tracks.Any(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    MediaInfo info = DescribeMedia(path);
                    string fallback = System.IO.Path.GetFileNameWithoutExtension(path);

                    _tracks.Add(new Track(path)
                    {
                        Title = string.IsNullOrWhiteSpace(info.Title) ? fallback : info.Title,
                        Artist = info.Artist ?? string.Empty,
                        DurationText = info.Duration > 0 ? MediaFiles.FormatTime(info.Duration) : "--:--"
                    });

                    added++;
                }
            }
            finally
            {
                this.Cursor = previous;
            }

            UpdatePlaylistCount();

            if (added > 0)
            {
                StatusText.Text = skipped > 0
                    ? $"Added {added}, skipped {skipped} unsupported"
                    : $"Added {added} to playlist";

                if (_currentIndex < 0)
                {
                    PlayIndex(firstNew);
                }
            }
            else
            {
                StatusText.Text = skipped > 0 ? "No supported media in that selection" : "Nothing new added";
            }
        }

        private void PlayIndex(int index, bool fadeIn = true)
        {
            if (_engine is null || index < 0 || index >= _tracks.Count)
            {
                return;
            }

            _currentIndex = index;
            TraceLine("main.playIndex i=" + index + " path='" + System.IO.Path.GetFileName(_tracks[index].Path) + "'");
            TrackStatsStore.CountPlay(_tracks[index].Path);
            PlayerOpen(_tracks[index].Path, fadeIn);
            _lastState = -1;

            ShowCurrentTrack(index);
            QueueContinuation();
        }

        /// <summary>Puts the now-playing surfaces on a track without touching the engine.</summary>
        private void ShowCurrentTrack(int index)
        {
            if (index < 0 || index >= _tracks.Count)
            {
                return;
            }

            NowTitle.Text = _tracks[index].Title;
            NowArtist.Text = _tracks[index].ArtistLine;

            _artUrl = MediaFiles.ToUrl(_tracks[index].Path);
            SetNowArt(_tracks[index].Path);

            PlaylistList.SelectedIndex = index;
            PlaylistList.ScrollIntoView(_tracks[index]);
            StatusText.Text = "Playing " + System.IO.Path.GetFileName(_tracks[index].Path);
            UpdateFormatLabel(_tracks[index].Path);
        }

        private void TogglePlay()
        {
            if (_engine is null)
            {
                return;
            }

            int state = PlayerState;
            TraceLine("main.toggle state=" + state + " pos=" + PlayerPosition.ToString("0.00") +
                      " url='" + PlayerUrl + "'");

            if (state == 3)
            {
                PlayerPause();
                return;
            }

            if (state == 2)
            {
                PlayerResume();
                return;
            }

            // A finished track, a device reset or the WMP control reporting "not playing"
            // while the file is still loaded: continue where it is. Restarting here is what
            // made Play look like a skip back to 0:00 in the middle of a song.
            if (_currentIndex >= 0 && _currentIndex < _tracks.Count
                && !string.IsNullOrEmpty(PlayerUrl)
                && PlayerPosition > 0.5
                && PlayerPosition < Math.Max(PlayerDuration - 1.0, 0.5))
            {
                PlayerResume();
                return;
            }

            if (_currentIndex >= 0 && _currentIndex < _tracks.Count)
            {
                PlayIndex(_currentIndex);
            }
            else if (_tracks.Count > 0)
            {
                PlayIndex(0);
            }
        }

        private const int WmAppCommand = 0x0319;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>Sends a media-key command the way the keyboard driver does.</summary>
        private static void MediaKey(IntPtr hwnd, int command) =>
            PostMessage(hwnd, WmAppCommand, IntPtr.Zero, (IntPtr)(command << 16));

        /// <summary>
        /// APPCOMMAND_MEDIA_PLAY_PAUSE (14), STOP (13), NEXTTRACK (11) and PREVIOUSTRACK (12)
        /// from a keyboard or a headset. WPF turns none of these into a Click, so without
        /// this hook the media keys did nothing at all.
        /// </summary>
        private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo)
            {
                // A WindowStyle=None window is maximized to the whole monitor by Windows, which
                // puts the transport and the Playing/Engine line under the taskbar. Both handlers
                // are left to run so the edited bounds are the ones DefWindowProc applies.
                ClampMaximizeToWorkArea(hwnd, lParam);
                return IntPtr.Zero;
            }

            if (msg != WmAppCommand)
            {
                return IntPtr.Zero;
            }

            int command = (int)((long)lParam >> 16) & 0x0FFF;
            TraceLine("main.appcommand " + command);

            switch (command)
            {
                case 14:
                    TogglePlay();
                    break;
                case 13:
                    PlayerStop();
                    _lastState = -1;
                    StatusText.Text = "Stopped";
                    break;
                case 11:
                    Advance();
                    break;
                case 12:
                    GoPrevious();
                    break;
                default:
                    return IntPtr.Zero;
            }

            handled = true;
            return IntPtr.Zero;
        }

        private void OnMediaEnded()
        {
            TraceLine("main.mediaEnded repeat=" + _repeat + " index=" + _currentIndex +
                      " pos=" + PlayerPosition.ToString("0.00"));

            if (_repeat == 2 && _currentIndex >= 0)
            {
                PlayIndex(_currentIndex, false);
                return;
            }

            if (TryAutoDj())
            {
                return;
            }

            Advance();
        }

        private void Advance()
        {
            if (_engine is null || _tracks.Count == 0)
            {
                return;
            }

            if (_shuffle && _tracks.Count > 1)
            {
                int pick;
                do
                {
                    pick = Random.Shared.Next(_tracks.Count);
                }
                while (pick == _currentIndex);

                PlayIndex(pick, false);
                return;
            }

            int next = _currentIndex + 1;
            if (next < _tracks.Count)
            {
                PlayIndex(next, false);
                return;
            }

            if (_repeat == 1)
            {
                PlayIndex(0, false);
                return;
            }

            PlayerStop();
            _lastState = -1;
            StatusText.Text = "End of playlist";
        }

        private void GoPrevious()
        {
            if (_engine is null || _tracks.Count == 0)
            {
                return;
            }

            // Restart the track first if we are more than three seconds in, like the real player.
            if (PlayerPosition > 3 && _currentIndex >= 0)
            {
                PlayIndex(_currentIndex);
                return;
            }

            int previous = _currentIndex - 1;
            if (previous < 0)
            {
                previous = _repeat == 1 ? _tracks.Count - 1 : 0;
            }

            PlayIndex(previous, false);
        }

        private void RemoveSelected()
        {
            if (_settings.PartyMode)
            {
                StatusText.Text = "Party mode: playlist editing is locked";
                return;
            }

            int index = PlaylistList.SelectedIndex;
            if (index < 0 || index >= _tracks.Count)
            {
                return;
            }

            bool wasCurrent = index == _currentIndex;
            _tracks.RemoveAt(index);

            if (index == _queuedIndex)
            {
                // The track the engine was going to run into is gone.
                _native?.DropQueued();
                _queuedIndex = -1;
            }
            else if (index < _queuedIndex)
            {
                _queuedIndex--;
            }

            if (wasCurrent)
            {
                _currentIndex = -1;
                PlayerStop();
            }
            else if (index < _currentIndex)
            {
                _currentIndex--;
            }

            UpdatePlaylistCount();
        }

        // ==================== playlist pane context menu ====================

        /// <summary>The queue entry the context menu was opened on.</summary>
        private static Track? TrackFromMenu(object sender)
        {
            DependencyObject? node = sender as DependencyObject;

            // Sub-menu items parent to the MenuItem that owns them, not to the ContextMenu,
            // so walk up until a DataContext or the menu's placement target answers.
            while (node is not null)
            {
                if (node is FrameworkElement { DataContext: Track track })
                {
                    return track;
                }

                if (node is ContextMenu menu)
                {
                    return menu.PlacementTarget is FrameworkElement target
                        ? target.DataContext as Track
                        : null;
                }

                node = node is MenuItem item
                    ? item.Parent ?? LogicalTreeHelper.GetParent(item)
                    : LogicalTreeHelper.GetParent(node);
            }

            return null;
        }

        private int QueueMenuIndex(object sender) =>
            TrackFromMenu(sender) is { } track ? _tracks.IndexOf(track) : -1;

        private void QueueMenuPlay_Click(object sender, RoutedEventArgs e)
        {
            int index = QueueMenuIndex(sender);

            if (index >= 0)
            {
                PlayIndex(index);
            }
        }

        private void QueueMenuRemove_Click(object sender, RoutedEventArgs e)
        {
            int index = QueueMenuIndex(sender);

            if (index < 0)
            {
                return;
            }

            // Remove acts on the selection, so the right-clicked row becomes it first.
            PlaylistList.SelectedIndex = index;
            RemoveSelected();
        }

        private void QueueMenuMoveUp_Click(object sender, RoutedEventArgs e) => MoveQueueRow(sender, -1);

        private void QueueMenuMoveDown_Click(object sender, RoutedEventArgs e) => MoveQueueRow(sender, 1);

        private void QueueMenuSeparate_Click(object sender, RoutedEventArgs e)
        {
            if (TrackFromMenu(sender) is { } track)
            {
                OpenVocalRemover(track);
            }
        }

        private void QueueMenuMoveToTop_Click(object sender, RoutedEventArgs e) => MoveQueueRowToEdge(sender, true);

        private void QueueMenuMoveToEnd_Click(object sender, RoutedEventArgs e) => MoveQueueRowToEdge(sender, false);

        private void MoveQueueRow(object sender, int delta)
        {
            int index = QueueMenuIndex(sender);

            if (index < 0)
            {
                return;
            }

            PlaylistList.SelectedIndex = index;
            MoveQueueSelection(delta);
        }

        /// <summary>Jumps the right-clicked row to the first or the last queue place.</summary>
        private void MoveQueueRowToEdge(object sender, bool toTop)
        {
            int index = QueueMenuIndex(sender);

            if (index < 0)
            {
                return;
            }

            PlaylistList.SelectedIndex = index;
            MoveQueueRowTo(index, toTop ? 0 : _tracks.Count - 1);
        }

        private void QueueMenuRate_Click(object sender, RoutedEventArgs e)
        {
            if (TrackFromMenu(sender) is not { } track)
            {
                return;
            }

            int rating = sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int parsed)
                ? parsed
                : 0;

            TrackStatsStore.SetRating(track.Path, rating);

            StatusText.Text = rating == 0
                ? "Rating cleared for " + track.Title
                : "Rated " + track.Title + " " + rating + " of 5";
        }

        private void QueueMenuOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (TrackFromMenu(sender) is not { } track)
            {
                return;
            }

            string folder = Path.GetDirectoryName(track.Path) ?? string.Empty;

            ShellReveal.Show(track.Path, folder.Length == 0 ? null : folder);
            StatusText.Text = folder.Length == 0
                ? "Opened " + track.Path
                : "Opened " + folder;
        }

        private void QueueMenuCopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (TrackFromMenu(sender) is not { } track)
            {
                return;
            }

            try
            {
                Clipboard.SetText(track.Path);
                StatusText.Text = "File path copied";
            }
            catch (Exception)
            {
                // Another process can hold the clipboard; report it instead of failing.
                StatusText.Text = "Clipboard is busy; try again";
            }
        }

        private void QueueMenuProperties_Click(object sender, RoutedEventArgs e)
        {
            if (TrackFromMenu(sender) is not { } track)
            {
                return;
            }

            TrackStat stat = TrackStatsStore.Get(track.Path);
            string folder = Path.GetDirectoryName(track.Path) ?? string.Empty;

            var fields = new List<KeyValuePair<string, string>>
            {
                new("Title", track.Title),
                new("Artist", track.ArtistLine),
                new("Length", string.IsNullOrWhiteSpace(track.DurationText) ? "\u2014" : track.DurationText),
                new("Rating", stat.Rating == 0 ? "Not rated" : TrackStatsStore.Stars(stat.Rating)),
                new("Audio", AudioFormat.TryRead(track.Path)?.Describe() ?? string.Empty),
                new("Plays", stat.Plays.ToString()),
                new("File", track.Path),
                new("Folder", folder.Length == 0 ? "\u2014" : folder)
            };

            TrackPropertiesWindow.Show(
                this,
                track.Title,
                track.ArtistLine,
                fields,
                new[] { track.Path },
                folder.Length == 0 ? Array.Empty<string>() : new[] { folder });
        }

        // ==================== visual state ====================

        private void UpdateShuffleVisual()
        {
            // Resource references, not captured brushes, so a palette switch recolours them.
            ShuffleBtn.SetResourceReference(ForegroundProperty, _shuffle ? "AccentBrush" : "TextDimBrush");
        }

        private void UpdateRepeatVisual()
        {
            RepeatGlyph.Text = _repeat == 2 ? "\uE8ED" : "\uE8EE";
            RepeatBtn.SetResourceReference(ForegroundProperty, _repeat == 0 ? "TextDimBrush" : "AccentBrush");
        }

        private void UpdateMuteVisual()
        {
            VolumeGlyph.Text = _muted ? "\uE74F" : "\uE767";
            MuteBtn.SetResourceReference(ForegroundProperty, _muted ? "AccentBrush" : "TextBrush");
        }

        // ==================== commands ====================

        private void OpenFiles()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("Open media"),
                Multiselect = true,
                Filter = "Media files|*.mp3;*.wma;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wmv;*.asf;*.avi;*.mp4;*.m4v;*.mov;" +
                           "*.mpg;*.mpeg;*.m2ts;*.3gp;*.mid;*.aif;*.aiff|All files|*.*"
            };

            if (dialog.ShowDialog(this) == true)
            {
                AddFiles(dialog.FileNames);
            }
        }

        private void OpenFolder()
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.T("Add every supported media file in a folder"),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            {
                return;
            }

            AddFiles(MediaFiles.FromFolder(dialog.SelectedPath, true));
        }

        private void OpenUrl()
        {
            string? url = PromptWindow.Ask(this, "Open URL", "Stream or file URL", "http://");
            if (string.IsNullOrWhiteSpace(url) || _engine is null)
            {
                return;
            }

            PlayerStop();
            _currentIndex = -1;
            _lastState = -1;
            _engine.Open(url);
            _engine.Play();
            StatusText.Text = "Streaming " + url;
            UpdateFormatLabel(null);
        }

        private void OpenFullPlayer()
        {
            string? executable = FindWmpExecutable();
            if (executable is null)
            {
                StatusText.Text = "Windows Media Player Legacy is not installed";
                return;
            }

            try
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = true };

                if (_currentIndex >= 0 && _currentIndex < _tracks.Count)
                {
                    start.Arguments = "\"" + _tracks[_currentIndex].Path + "\"";
                }

                Process.Start(start);
                StatusText.Text = "Opened Windows Media Player Legacy full mode";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not start the full player: " + ex.Message;
            }
        }

        private static string? FindWmpExecutable()
        {
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root))
                {
                    continue;
                }

                string candidate = System.IO.Path.Combine(root, "Windows Media Player", "wmplayer.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private void Nudge(double seconds)
        {
            if (_engine is null)
            {
                return;
            }

            double target = Math.Clamp(PlayerPosition + seconds, 0, Math.Max(PlayerDuration, 0));
            PlayerSeek(target);
        }

        private void NudgeVolume(int delta)
        {
            VolumeSlider.Value = Math.Clamp(_volume + delta, 0, 100);
        }

        private void ToggleMute()
        {
            _muted = !_muted;
            PlayerSetMute(_muted);
            UpdateMuteVisual();
        }

        /// <summary>
        /// Writes the captured normal chrome metrics to the root rows and the playlist
        /// column. Fullscreen zeroes them: collapsing the borders alone leaves the fixed
        /// rows (38/46/24) and the 332 px playlist column behind as empty bands.
        /// </summary>
        private void ApplyChromeMetrics(ChromeMetrics metrics)
        {
            TitleRowDef.Height = metrics.TitleRow;
            ToolbarRowDef.Height = metrics.ToolbarRow;
            TransportRowDef.Height = metrics.TransportRow;
            StatusRowDef.Height = metrics.StatusRow;
            PlaylistColDef.Width = metrics.PlaylistColumn;
        }

        private void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;

            if (_fullscreen)
            {
                _restoreState = WindowState;
                _restoreBounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, Width, Height)
                    : RestoreBounds;

                WindowState = WindowState.Normal;

                TitleBar.Visibility = Visibility.Collapsed;
                ToolbarRow.Visibility = Visibility.Collapsed;
                TransportRow.Visibility = Visibility.Collapsed;
                StatusRow.Visibility = Visibility.Collapsed;
                PlaylistPane.Visibility = Visibility.Collapsed;
                ApplyChromeMetrics(_normalMetrics.For(fullscreen: true));

                WindowChrome.SetWindowChrome(this, new WindowChrome
                {
                    CaptionHeight = 0,
                    ResizeBorderThickness = new Thickness(0),
                    GlassFrameThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0)
                });

                var dpi = VisualTreeHelper.GetDpi(this);
                var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                var screen = System.Windows.Forms.Screen.FromHandle(handle);
                var bounds = screen.Bounds;

                Topmost = true;
                Left = bounds.Left / dpi.DpiScaleX;
                Top = bounds.Top / dpi.DpiScaleY;
                Width = bounds.Width / dpi.DpiScaleX;
                Height = bounds.Height / dpi.DpiScaleY;

                FullscreenGlyph.Text = "\uE73F";
                FullscreenHint.Visibility = Visibility.Visible;

                // The transport bar that owned the keyboard focus is gone; hand the focus
                // to the visible exit button so keyboard users are never left without one.
                UpdateLayout();
                FullscreenExitBtn.Focus();
            }
            else
            {
                Topmost = false;
                FullscreenHint.Visibility = Visibility.Collapsed;
                WindowChrome.SetWindowChrome(this, _normalChrome);

                TitleBar.Visibility = Visibility.Visible;
                ToolbarRow.Visibility = Visibility.Visible;
                TransportRow.Visibility = Visibility.Visible;
                StatusRow.Visibility = Visibility.Visible;
                PlaylistPane.Visibility = Visibility.Visible;
                ApplyChromeMetrics(_normalMetrics.For(fullscreen: false));

                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
                WindowState = _restoreState;

                FullscreenGlyph.Text = "\uE740";
            }
        }

        // ==================== event handlers ====================

        private void OpenFiles_Click(object sender, RoutedEventArgs e) => OpenFiles();

        private void OpenFolder_Click(object sender, RoutedEventArgs e) => OpenFolder();

        private void OpenUrl_Click(object sender, RoutedEventArgs e) => OpenUrl();

        private void ClearPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.PartyMode)
            {
                StatusText.Text = "Party mode: playlist editing is locked";
                return;
            }

            _tracks.Clear();
            _currentIndex = -1;
            _lastState = -1;
            PlayerStop();
            UpdatePlaylistCount();
            StatusText.Text = "Playlist cleared";
        }

        /// <summary>
        /// Runs the local A/B comparison check (<c>--abtest</c>) without opening a window,
        /// writes its JSON report and exits with 0 only when every comparison passed.
        /// </summary>
        private void RunAbCheck(string path)
        {
            int code;

            try
            {
                code = System.Threading.Tasks.Task.Run(() => WmpDark.Metadata.AbCheck.RunAsync(
                        path,
                        App.AudioSamePath,
                        App.AudioTrim20Path,
                        App.AudioTrim45Path,
                        App.AudioDifferentPath))
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                code = 1;
            }

            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Runs the card's Compare through the review window (<c>--abui</c>), renders the
        /// window to a PNG and exits with 0 only when the visible line and the PNG pass.
        /// </summary>
        private async void RunAbUiCheck(string path, string? png)
        {
            int code;

            try
            {
                code = await WmpDark.Metadata.AbUiCheck.RunAsync(
                    path,
                    png,
                    App.AudioSamePath,
                    App.AudioTrim20Path);
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                code = 1;
            }

            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Runs the metadata mode check (<c>--modetest</c>) without opening a window, writes
        /// its JSON report and exits with 0 only when every check passed.
        /// </summary>
        private void RunModeCheck(string path)
        {
            int code;

            try
            {
                code = System.Threading.Tasks.Task.Run(() => WmpDark.Metadata.ModeCheck.RunAsync(path))
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                code = 1;
            }

            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Runs the facet evidence through the review window (<c>--facetui</c>): two
        /// deterministic candidates, the same row and detail lines a search shows, a PNG.
        /// </summary>
        private void RunFacetUiCheck(string path, string? png)
        {
            int code;

            try
            {
                code = WmpDark.Metadata.FacetUiCheck.Run(path, png);
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                code = 1;
            }

            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Runs the online resolver check (<c>--resolvertest</c>) without opening a window,
        /// writes its JSON report and exits with 0 only when every check passed.
        /// </summary>
        private void RunResolveCheck(string path)
        {
            int code;

            try
            {
                code = System.Threading.Tasks.Task.Run(() => WmpDark.Metadata.ResolveCheck.RunAsync(
                        path,
                        App.IntegrationFixture ?? System.IO.Path.Combine(
                            AppContext.BaseDirectory, "a6_online_16.json"),
                        App.ResolveRows,
                        App.ResolveNetHost,
                        System.Threading.CancellationToken.None))
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // Diagnostics only.
                }

                code = 1;
            }

            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Runs the integration check without opening any window, writes its JSON report and
        /// exits with 0 only when every check passed.
        /// </summary>
        private void RunIntegrationCheck(string path)
        {
            int code;

            try
            {
                // Task.Run matters: blocking the dispatcher while the check awaits would
                // deadlock, because its continuations would be posted back to this thread.
                code = System.Threading.Tasks.Task.Run(() => WmpDark.Metadata.IntegrationCheck.RunAsync(
                    path,
                    App.IntegrationFixture,
                    App.AudioSamePath,
                    App.AudioTrim20Path,
                    App.AudioTrim45Path,
                    App.AudioDifferentPath,
                    App.DiagnosticLimit,
                    System.Threading.CancellationToken.None)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(
                        path,
                        "{\"pass\":false,\"verdict\":\"VERDICT: FAIL  exception\",\"error\":" +
                        System.Text.Json.JsonSerializer.Serialize(ex.ToString()) + "}");
                }
                catch (Exception)
                {
                    // The exit code still reports the failure.
                }

                code = 2;
            }

            Application.Current.Shutdown(code);
        }

        private void RemoveSelected_Click(object sender, RoutedEventArgs e) => RemoveSelected();

        private void OpenFullPlayer_Click(object sender, RoutedEventArgs e) => OpenFullPlayer();

        private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlay();

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            PlayerStop();
            _lastState = -1;
        }

        private void Next_Click(object sender, RoutedEventArgs e) => Advance();

        private void Previous_Click(object sender, RoutedEventArgs e) => GoPrevious();

        private void Shuffle_Click(object sender, RoutedEventArgs e)
        {
            _shuffle = !_shuffle;
            UpdateShuffleVisual();
            StatusText.Text = _shuffle ? "Shuffle on" : "Shuffle off";
        }

        private void Repeat_Click(object sender, RoutedEventArgs e)
        {
            _repeat = (_repeat + 1) % 3;
            UpdateRepeatVisual();
            StatusText.Text = _repeat switch
            {
                0 => "Repeat off",
                1 => "Repeat all",
                _ => "Repeat one"
            };
        }

        private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();

        private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

        private void FullscreenExit_Click(object sender, RoutedEventArgs e)
        {
            if (_fullscreen)
            {
                ToggleFullscreen();
            }
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // The slider drives the native engine as well as WMP, so it must keep working
            // when the hosted WMP control is unavailable.
            _volume = (int)Math.Round(e.NewValue);
            PlayerSetVolume(_volume);

            if (_volume > 0 && _muted)
            {
                _muted = false;
                PlayerSetMute(false);
                UpdateMuteVisual();
            }
        }

        private void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_engine is null || !_userSeeking)
            {
                return;
            }

            PlayerSeek(e.NewValue);
            TimeText.Text = MediaFiles.FormatTime(e.NewValue) + " / " + MediaFiles.FormatTime(PlayerDuration);
        }

        private void Seek_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _userSeeking = true;

        private void Seek_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            PlayerSeek(Seek.Value);
            _userSeeking = false;
        }

        private void Seek_LostMouseCapture(object sender, MouseEventArgs e) => _userSeeking = false;

        /// <summary>
        /// Right-clicking a row selects it, the way WMP and Explorer do. Hooks the tunnelling
        /// PreviewMouseDown rather than the right-button-specific event, which WPF only
        /// delivers to the element under the pointer (a Direct route), so nothing upstream
        /// can see it.
        /// </summary>
        private long _menuOpenStarted;

        private void LibraryMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (_menuOpenStarted == 0)
            {
                return;
            }

            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - _menuOpenStarted) * 1000.0 /
                        System.Diagnostics.Stopwatch.Frequency;
            _menuOpenStarted = 0;

            TraceLine("menu.opened ms=" + ms.ToString("0.0") +
                      " rows=" + _rows.Count + " selected=" + LibraryList.SelectedItems.Count);
        }

        private void List_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Right
                || sender is not ListBox list
                || e.OriginalSource is not DependencyObject origin)
            {
                return;
            }

            // Time the popup from the press, so "the right-click takes a while" can be read
            // from the transport log instead of guessed at.
            _menuOpenStarted = System.Diagnostics.Stopwatch.GetTimestamp();

            if (ItemsControl.ContainerFromElement(list, origin) is ListBoxItem row)
            {
                SelectRowForContextMenu(list, row);
            }
        }

        /// <summary>
        /// A right-click inside an existing multi-selection keeps it; anywhere else the row
        /// under the cursor becomes the selection, so the menu acts on what was clicked.
        /// </summary>
        private static void SelectRowForContextMenu(ListBox list, ListBoxItem row)
        {
            if (row.IsSelected)
            {
                return;
            }

            // SelectedItems only accepts changes in the multiple-selection modes.
            if (list.SelectionMode == SelectionMode.Single)
            {
                list.SelectedItem = row.DataContext;
            }
            else
            {
                list.SelectedItems.Clear();
                row.IsSelected = true;
            }
        }

        private void PlaylistList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (PlaylistList.SelectedIndex >= 0)
            {
                PlayIndex(PlaylistList.SelectedIndex);
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped)
            {
                return;
            }

            var files = new List<string>();
            foreach (string path in dropped)
            {
                if (Directory.Exists(path))
                {
                    files.AddRange(MediaFiles.FromFolder(path, true));
                }
                else
                {
                    files.Add(path);
                }
            }

            AddFiles(files);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            ModifierKeys mods = Keyboard.Modifiers;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            // Fullscreen entries and exits are resolved before the TextBox guard: a search
            // box that keeps the focus must not be able to swallow F11 or the only way out
            // of a fullscreen window. Esc while fullscreen also wins over the drill-down
            // "go back" rule, which otherwise traps the user inside an album.
            FullscreenKeyAction fullscreenAction = FullscreenRules.Resolve(
                key,
                mods,
                _fullscreen,
                LibrarySurface.Visibility == Visibility.Visible,
                _drillKey is not null);

            if (fullscreenAction == FullscreenKeyAction.ToggleFullscreen
                || fullscreenAction == FullscreenKeyAction.ExitFullscreen)
            {
                ToggleFullscreen();
                e.Handled = true;
                return;
            }

            if (Keyboard.FocusedElement is TextBox)
            {
                return;
            }

            if (mods == ModifierKeys.Control && e.Key == Key.O)
            {
                OpenFiles();
                e.Handled = true;
                return;
            }

            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O)
            {
                OpenFolder();
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.Control && e.Key == Key.U)
            {
                OpenUrl();
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.Control && e.Key == Key.T)
            {
                OpenTools(0);
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.Control && e.Key == Key.E)
            {
                OpenTools(1);
                e.Handled = true;
                return;
            }

            // Alt+Left is the usual "up one level"; Escape leaves a drill-down too.
            if (fullscreenAction == FullscreenKeyAction.GoBack)
            {
                GoBack();
                e.Handled = true;
                return;
            }

            // Alt+Up / Alt+Down reorder the queue, like the other players.
            if (mods == ModifierKeys.Alt && PlaylistList.IsKeyboardFocusWithin
                && (key == Key.Up || key == Key.Down))
            {
                MoveQueueSelection(key == Key.Up ? -1 : 1);
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.Space:
                    TogglePlay();
                    e.Handled = true;
                    break;
                case Key.Left:
                    Nudge(-5);
                    e.Handled = true;
                    break;
                case Key.Right:
                    Nudge(5);
                    e.Handled = true;
                    break;
                case Key.Up:
                    NudgeVolume(5);
                    e.Handled = true;
                    break;
                case Key.Down:
                    NudgeVolume(-5);
                    e.Handled = true;
                    break;
                case Key.M:
                    ToggleMute();
                    e.Handled = true;
                    break;
                case Key.Delete:
                    if (!_settings.PartyMode)
                    {
                        RemoveSelected();
                    }

                    e.Handled = true;
                    break;
            }
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            StopLibraryWork();
            _tick.Stop();
            _waveTimer?.Stop();
            SettingsStore.Save(_settings);

            if (_engine is not null)
            {
                _engine.Stop();
            }

            _native?.Dispose();
            _ax?.Dispose();
        }
    }
}
