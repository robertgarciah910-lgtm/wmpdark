using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WmpDark
{
    public partial class MainWindow
    {
        /// <summary>
        /// <c>--fullscreentest &lt;report&gt;</c>: reproduces the user report from beta.13
        /// (entering fullscreen inside an album drill-down emptied the window and left no
        /// way out with the keyboard) and proves the fix: the chrome rows and the playlist
        /// column collapse to zero, the library fills the monitor, a visible exit affordance
        /// stays on top, and Esc leaves fullscreen before navigating back. Writes a PNG of
        /// the fullscreen window next to the report and exits 0 only when every check passes.
        /// </summary>
        private async void RunFullscreenCheck(string reportPath)
        {
            var report = new StringBuilder();
            bool pass = true;

            void Check(string name, bool ok, string detail)
            {
                report.AppendLine(name + "=" + (ok ? "PASS" : "FAILED") + " " + detail);

                if (!ok)
                {
                    pass = false;
                }
            }

            void Pump()
            {
                UpdateLayout();
                PumpDispatcher();
            }

            void SendKey(Key key)
            {
                PresentationSource? source = PresentationSource.FromVisual(this);

                if (source is null)
                {
                    throw new InvalidOperationException("the window has no presentation source");
                }

                var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };

                RaiseEvent(args);
            }

            string RectText(FrameworkElement element)
            {
                Point origin = element.TranslatePoint(new Point(0, 0), this);
                return $"{origin.X:0.0},{origin.Y:0.0} {element.ActualWidth:0.0}x{element.ActualHeight:0.0}";
            }

            string NativeRectText()
            {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                GetWindowRect(handle, out NativeRect rect);
                return $"{rect.Left},{rect.Top},{rect.Right},{rect.Bottom}";
            }

            bool WindowCoversScreen(out string detail)
            {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                GetWindowRect(handle, out NativeRect rect);
                System.Drawing.Rectangle screen = System.Windows.Forms.Screen.FromHandle(handle).Bounds;

                bool covers = Math.Abs(rect.Left - screen.Left) <= 2 &&
                              Math.Abs(rect.Top - screen.Top) <= 2 &&
                              Math.Abs(rect.Right - screen.Right) <= 2 &&
                              Math.Abs(rect.Bottom - screen.Bottom) <= 2;

                detail = $"window={rect.Left},{rect.Top},{rect.Right},{rect.Bottom}" +
                         $" screen={screen.Left},{screen.Top},{screen.Right},{screen.Bottom}";

                return covers;
            }

            bool FocusedIsVisible(out string detail)
            {
                var focused = Keyboard.FocusedElement as DependencyObject;
                string name = focused switch
                {
                    FrameworkElement fe when !string.IsNullOrEmpty(fe.Name) => fe.Name,
                    FrameworkElement fe => fe.GetType().Name,
                    null => "null",
                    _ => focused.GetType().Name
                };

                bool visible = focused is UIElement element && element.IsVisible && element.IsDescendantOf(this);
                detail = "focused=" + name + " visible=" + visible;
                return visible;
            }

            bool NormalLayoutRestored(out string detail)
            {
                Grid root = (Grid)Content;
                double title = root.RowDefinitions[0].ActualHeight;
                double toolbar = root.RowDefinitions[1].ActualHeight;
                double status = root.RowDefinitions[4].ActualHeight;
                double playlist = BodyRow.ColumnDefinitions[1].ActualWidth;
                bool visible = TitleBar.Visibility == Visibility.Visible &&
                               ToolbarRow.Visibility == Visibility.Visible &&
                               TransportRow.Visibility == Visibility.Visible &&
                               StatusRow.Visibility == Visibility.Visible &&
                               PlaylistPane.Visibility == Visibility.Visible;
                bool restored = visible && title >= 30 && toolbar >= 40 && status >= 20 && playlist >= 300 &&
                                WindowState == WindowState.Normal && Math.Abs(Width - 1200) < 2 && Math.Abs(Height - 740) < 2;

                detail = $"rows={title:0.0}/{toolbar:0.0}/{status:0.0} playlist={playlist:0.0}" +
                         $" visible={visible} state={WindowState} size={Width:0}x{Height:0}";
                return restored;
            }

            try
            {
                Activate();
                ShowLibrary();
                NavigateToSection(LibSection.Albums);

                DateTime started = DateTime.UtcNow;

                while (_scanQueue is not null && (DateTime.UtcNow - started).TotalSeconds < 240)
                {
                    await Task.Delay(250);
                }

                // An empty scratch profile still gets two stand-in albums; no audio is
                // needed and nothing is written to disk.
                if (_library.Count < 6)
                {
                    for (int album = 1; album <= 2; album++)
                    {
                        for (int number = 1; number <= 3; number++)
                        {
                            _library.Add(new LibraryTrack
                            {
                                Path = Path.Combine(AppContext.BaseDirectory, "FullscreenFixture",
                                    "disc-" + album, number.ToString("00") + ".wav"),
                                Title = "Fullscreen track " + album + "-" + number,
                                Artist = "Fixture artist " + album,
                                AlbumArtist = "Fixture artist " + album,
                                Album = "Fixture album " + album,
                                Duration = 90 + number,
                                TrackNumber = number
                            });
                        }
                    }
                }

                RefreshLibraryView();
                await Task.Delay(150);
                Pump();

                LibraryRow? albumRow = _rows.FirstOrDefault(row => row.IsGroup && row.GroupKey.Length > 0);
                string albumKey = albumRow?.GroupKey ?? string.Empty;
                string albumTitle = albumRow?.Title ?? string.Empty;

                Check("fixture", albumKey.Length > 0, "albums=" + _rows.Count(row => row.IsGroup) +
                      " tracks=" + _library.Count + " picking='" + albumTitle + "'");

                if (albumKey.Length > 0)
                {
                    SetDrill(albumKey, albumTitle);
                    await Task.Delay(150);
                    Pump();

                    Check("drilledIntoAlbum", _drillKey == albumKey && _rows.Any(row => row.Track is not null),
                        "drill='" + _drillLabel + "' rows=" + _rows.Count);
                }

                // 1. F11 must reach fullscreen even when the search box owns the focus,
                //    which is the state a keyboard user is in right after typing a search.
                SearchBox.Focus();
                Pump();
                bool searchFocused = Keyboard.FocusedElement == SearchBox;
                SendKey(Key.F11);
                await Task.Delay(250);
                Pump();

                Check("f11FromSearchBox", searchFocused && _fullscreen,
                    "searchFocused=" + searchFocused + " fullscreen=" + _fullscreen);

                if (!_fullscreen)
                {
                    // Keep measuring fullscreen even on a build where the first F11 was
                    // swallowed, so the layout lines below show the real damage.
                    Keyboard.ClearFocus();
                    Pump();
                    SendKey(Key.F11);
                    await Task.Delay(250);
                    Pump();
                }

                Check("fullscreenEntered", _fullscreen, "fullscreen=" + _fullscreen +
                      " window=" + NativeRectText() + " topmost=" + Topmost);

                // 2. The chrome rows and the playlist column must take no space: the library
                //    has to cover the whole monitor instead of leaving black bands and a
                //    332 px empty column on the right.
                {
                    Grid root = (Grid)Content;
                    double[] rows = root.RowDefinitions.Select(row => row.ActualHeight).ToArray();
                    double playlist = BodyRow.ColumnDefinitions[1].ActualWidth;
                    bool rowsZero = rows[0] <= 0.5 && rows[1] <= 0.5 && rows[3] <= 0.5 && rows[4] <= 0.5;
                    Check("chromeRowsCollapsed", rowsZero,
                        $"rows={string.Join("/", rows.Select(value => value.ToString("0.0")))} playlist={playlist:0.0}");

                    bool chromeHidden = TitleBar.Visibility == Visibility.Collapsed &&
                                        ToolbarRow.Visibility == Visibility.Collapsed &&
                                        TransportRow.Visibility == Visibility.Collapsed &&
                                        StatusRow.Visibility == Visibility.Collapsed &&
                                        PlaylistPane.Visibility == Visibility.Collapsed;
                    Check("chromeHidden", chromeHidden && playlist <= 0.5,
                        "playlistColumn=" + playlist.ToString("0.0") + " chromeHidden=" + chromeHidden);

                    string coversDetail;
                    bool covers = WindowCoversScreen(out coversDetail);
                    Check("windowCoversScreen", covers, coversDetail);

                    Point origin = LibrarySurface.TranslatePoint(new Point(0, 0), this);
                    bool fills = LibrarySurface.Visibility == Visibility.Visible &&
                                 Math.Abs(origin.X) <= 0.5 && Math.Abs(origin.Y) <= 0.5 &&
                                 LibrarySurface.ActualWidth >= ActualWidth - 1 &&
                                 LibrarySurface.ActualHeight >= root.ActualHeight - 1;
                    Check("libraryFillsScreen", fills,
                        $"origin={origin.X:0.0},{origin.Y:0.0} size={LibrarySurface.ActualWidth:0.0}x{LibrarySurface.ActualHeight:0.0}" +
                        $" windowContent={ActualWidth:0.0}x{ActualHeight:0.0} library={RectText(LibrarySurface)}");
                }

                // 3. With the transport bar hidden, a visible affordance must say how to
                //    leave and give mouse users a button they can click.
                {
                    var hint = FindName("FullscreenHint") as FrameworkElement;
                    var exitButton = FindName("FullscreenExitBtn") as Button;
                    bool shown = hint is not null && hint.Visibility == Visibility.Visible && hint.IsVisible &&
                                 hint.ActualWidth > 0 && hint.ActualHeight > 0;
                    bool clickable = exitButton is not null && exitButton.IsVisible && exitButton.IsEnabled &&
                                     exitButton.ActualWidth >= 16 && exitButton.ActualHeight >= 16;

                    string bounds = "none";
                    if (exitButton is not null && exitButton.IsVisible)
                    {
                        Point topLeft = exitButton.TranslatePoint(new Point(0, 0), this);
                        bounds = $"{topLeft.X:0.0},{topLeft.Y:0.0} {exitButton.ActualWidth:0.0}x{exitButton.ActualHeight:0.0}";
                    }

                    Check("exitAffordanceVisible", shown && clickable,
                        "hint=" + (hint is not null ? hint.Visibility.ToString() : "missing") +
                        " button=" + (exitButton is not null ? exitButton.Visibility + " " + bounds : "missing"));
                }

                {
                    // The floating exit hint must not block the search/collection controls
                    // (user report: maximized/fullscreen, could not search "up top by the balloon").
                    var hint = FindName("FullscreenHint") as FrameworkElement;
                    Rect hintRect = hint is not null && hint.IsVisible
                        ? new Rect(hint.TranslatePoint(new Point(0, 0), this),
                                   new Size(hint.ActualWidth, hint.ActualHeight))
                        : Rect.Empty;
                    Rect searchRect = SearchBox.IsVisible
                        ? new Rect(SearchBox.TranslatePoint(new Point(0, 0), this),
                                   new Size(SearchBox.ActualWidth, SearchBox.ActualHeight))
                        : Rect.Empty;
                    var coll = FindName("CollectionBtn") as FrameworkElement;
                    Rect collRect = coll is not null && coll.IsVisible
                        ? new Rect(coll.TranslatePoint(new Point(0, 0), this),
                                   new Size(coll.ActualWidth, coll.ActualHeight))
                        : Rect.Empty;
                    bool searchBlocked = hintRect != Rect.Empty && searchRect != Rect.Empty && hintRect.IntersectsWith(searchRect);
                    bool collBlocked = hintRect != Rect.Empty && collRect != Rect.Empty && hintRect.IntersectsWith(collRect);
                    string fmt(Rect r) => r == Rect.Empty ? "Empty" : $"{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
                    Check("searchNotBlockedByFullscreenHint",
                        hintRect != Rect.Empty && searchRect != Rect.Empty && !searchBlocked && !collBlocked,
                        "hint=" + fmt(hintRect) + " search=" + fmt(searchRect) +
                        " collection=" + fmt(collRect) +
                        " searchBlocked=" + searchBlocked + " collBlocked=" + collBlocked);
                }

                {
                    string focusDetail;
                    bool focusVisible = FocusedIsVisible(out focusDetail);
                    Check("focusOnVisibleControl", focusVisible, focusDetail);
                }

                string shot = Path.ChangeExtension(reportPath, ".png");
                await Task.Delay(200);
                Pump();
                RenderWindow(shot);
                long shotBytes = File.Exists(shot) ? new FileInfo(shot).Length : 0;
                report.AppendLine("shot=" + shot + " bytes=" + shotBytes);
                Check("screenshotWritten", shotBytes > 5000, "path='" + shot + "' bytes=" + shotBytes);

                // 4. Esc inside the album drill-down must leave fullscreen first and keep the
                //    album open; only the next Esc navigates back to the album list.
                string drillBefore = _drillKey ?? string.Empty;
                SendKey(Key.Escape);
                await Task.Delay(250);
                Pump();

                Check("escapeLeavesFullscreenWhileDrilled",
                    !_fullscreen && drillBefore.Length > 0 && _drillKey == drillBefore,
                    "fullscreen=" + _fullscreen + " drillBefore='" + drillBefore + "' drillAfter='" + (_drillKey ?? "null") + "'");

                string layoutDetail;
                bool layoutRestored = NormalLayoutRestored(out layoutDetail);
                Check("normalLayoutRestored", layoutRestored, layoutDetail);

                if (_fullscreen)
                {
                    // Old build: still stuck in fullscreen after Esc; leave it so the rest of
                    // the check can run.
                    ToggleFullscreen();
                    Pump();
                }

                if (_drillKey != albumKey && albumKey.Length > 0)
                {
                    SetDrill(albumKey, albumTitle);
                    await Task.Delay(150);
                    Pump();
                }

                SendKey(Key.Escape);
                await Task.Delay(150);
                Pump();
                Check("escapeGoesBackOutsideFullscreen", !_fullscreen && _drillKey is null,
                    "fullscreen=" + _fullscreen + " drill='" + (_drillKey ?? "null") + "'");

                // 5. The transport button enters fullscreen, F11 leaves it and keeps the
                //    drill-down, and the on-screen exit button also leaves.
                if (albumKey.Length > 0)
                {
                    SetDrill(albumKey, albumTitle);
                    await Task.Delay(150);
                    Pump();
                }

                var fullscreenButton = FindName("FullscreenBtn") as Button;

                if (fullscreenButton is not null)
                {
                    fullscreenButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                else
                {
                    ToggleFullscreen();
                }

                await Task.Delay(250);
                Pump();
                Check("transportButtonEntersFullscreen", _fullscreen,
                    "button=" + (fullscreenButton is not null ? "clicked" : "missing, used key path") +
                    " fullscreen=" + _fullscreen);

                SendKey(Key.F11);
                await Task.Delay(250);
                Pump();
                Check("f11LeavesFullscreenKeepsDrill",
                    !_fullscreen && albumKey.Length > 0 && _drillKey == albumKey,
                    "fullscreen=" + _fullscreen + " drill='" + (_drillKey ?? "null") + "'");

                SendKey(Key.F11);
                await Task.Delay(250);
                Pump();

                var exit = FindName("FullscreenExitBtn") as Button;
                bool exitClicked = false;

                if (exit is not null && _fullscreen)
                {
                    exit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    exitClicked = true;
                    await Task.Delay(250);
                    Pump();
                }

                Check("exitButtonLeavesFullscreen", exitClicked && !_fullscreen,
                    "clicked=" + exitClicked + " fullscreen=" + _fullscreen);

                string finalLayout;
                bool finalRestored = NormalLayoutRestored(out finalLayout);
                Check("finalLayoutRestored", !_fullscreen && finalRestored,
                    "fullscreen=" + _fullscreen + " " + finalLayout);

                if (_fullscreen)
                {
                    ToggleFullscreen();
                    Pump();
                }

                GoToSectionRoot();
            }
            catch (Exception ex)
            {
                pass = false;
                report.AppendLine("exception=" + ex.GetType().Name + ": " + ex.Message);
            }

            report.AppendLine("fullscreen=" + (pass ? "PASS" : "FAILED"));
            SaveReport(reportPath, report);
            Application.Current.Shutdown(pass ? 0 : 1);
        }
    }
}
