using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WmpDark.Metadata;
using WmpDark.Tools;


namespace WmpDark
{
    /// <summary>
    /// Library half of the window: an own index of the user's media folders, driven off
    /// WMP's tag parser, plus the Rip / Burn / Sync navigation entries.
    /// </summary>
    public partial class MainWindow
    {
        private readonly ObservableCollection<LibraryRow> _rows = new ObservableCollection<LibraryRow>();
        private readonly List<LibraryTrack> _library = new List<LibraryTrack>();
        private List<string> _libraryFolders = new List<string>();

        private bool _libraryStarted;
        private LibSection _section = LibSection.Songs;
        private string? _drillKey;
        private string _drillLabel = string.Empty;

        /// <summary>Albums shown for one performer, opened from the now-playing artist link.</summary>
        private string? _artistKey;
        private string _artistLabel = string.Empty;
        private bool _tiles = true;
        private bool _syncingView;
        private bool _syncingSearch;
        private string _search = string.Empty;
        private CollectionDef? _collection;
        private string _sortColumn = "Title";
        private bool _sortAscending = true;

        // Albums open grouped by artist (then by album title), which is how a shelf is read.
        // A click on a column header takes over from there.
        private bool _albumArtistFirst = true;

        private DispatcherTimer? _scanTimer;
        private Queue<string>? _scanQueue;
        private int _scanTotal;

        /// <summary>True when the scan started from an empty index, so the wall is painted as it fills.</summary>
        private bool _scanFillsView;

        private long _scanPaintedAt;

        private bool _auditRunning;
        private CancellationTokenSource? _auditCts;
        private AlbumAuditCache? _auditCache;

        // ==================== setup ====================

        private void SetupLibrary()
        {
            LibraryList.ItemsSource = _rows;
            GridList.ItemsSource = _rows;

            // The album table is wider than its pane, so the headers follow the rows sideways.
            LibraryList.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler(LibraryList_ScrollChanged));

            _syncingView = true;
            DetailsToggle.IsChecked = !_tiles;
            TilesToggle.IsChecked = _tiles;
            _syncingView = false;

            NavList.ItemsSource = BuildNavEntries();

            NavList.SelectedIndex = 0;
            UpdateNavPills();

            Loc.Changed += (_, _) =>
            {
                RefreshNavLabels();
                RefreshDevicePanelLanguage();

                // The caption is composed in code ("Media Player - <palette>"), so the
                // walker cannot re-translate it on its own.
                RefreshThemeChrome();
            };
        }

        /// <summary>
        /// The navigation labels are bound rather than set as window text, so a language
        /// change rebuilds this one list instead of going through the window walker.
        /// </summary>
        private List<NavEntry> BuildNavEntries()
        {
            return new List<NavEntry>
            {
                new NavEntry(Loc.T("Songs"), "\uE8D6", LibSection.Songs),
                new NavEntry(Loc.T("Artists"), "\uE77B", LibSection.Artists),
                new NavEntry(Loc.T("Albums"), "\uE93C", LibSection.Albums),
                new NavEntry(Loc.T("Genres"), "\uE8FD", LibSection.Genres),
                new NavEntry(Loc.T("Recently added"), "\uE81C", LibSection.Recent),
                new NavEntry(Loc.T("Most played"), "\uE735", LibSection.MostPlayed),
                new NavEntry(Loc.T("Rip"), "\uE958", LibSection.Rip),
                new NavEntry(Loc.T("Burn"), "\uE8E9", LibSection.Burn),
                new NavEntry(Loc.T("Sync"), "\uE895", LibSection.Sync)
            };
        }

        private static string NavKey(LibSection section)
        {
            switch (section)
            {
                case LibSection.Songs: return "Songs";
                case LibSection.Artists: return "Artists";
                case LibSection.Albums: return "Albums";
                case LibSection.Genres: return "Genres";
                case LibSection.Recent: return "Recently added";
                case LibSection.MostPlayed: return "Most played";
                case LibSection.Rip: return "Rip";
                case LibSection.Burn: return "Burn";
                default: return "Sync";
            }
        }

        private string _navLanguage = Loc.Resolved;

        private void RefreshNavLabels()
        {
            if (_navLanguage == Loc.Resolved)
            {
                return;
            }

            _navLanguage = Loc.Resolved;

            // Labels are updated in place so the selected section and any drill-down stay put.
            foreach (NavEntry entry in NavList.Items.OfType<NavEntry>())
            {
                entry.Label = Loc.T(NavKey(entry.Section));
            }

            NavList.Items.Refresh();

            // The breadcrumb and the collection button are built in code, so rebuild them.
            UpdateBreadcrumb();
            UpdateCollectionButton();
        }

        private void StopLibraryWork()
        {
            _scanTimer?.Stop();
        }

        // ==================== view switching ====================

        private void NowPlaying_Click(object sender, RoutedEventArgs e) => ShowNowPlaying();

        private void Library_Click(object sender, RoutedEventArgs e) => ShowLibrary();

        private void ShowNowPlaying()
        {
            PlayerSurface.Visibility = Visibility.Visible;
            LibrarySurface.Visibility = Visibility.Collapsed;
            UpdateNavPills();
        }

        private void ShowLibrary()
        {
            PlayerSurface.Visibility = Visibility.Collapsed;
            LibrarySurface.Visibility = Visibility.Visible;

            EnsureLibraryLoaded();
            RefreshLibraryView();
            UpdateNavPills();
        }

        private void UpdateNavPills()
        {
            bool library = LibrarySurface.Visibility == Visibility.Visible;

            ApplyNavPill(NowPlayingBtn, active: !library);
            ApplyNavPill(LibraryBtn, active: library);
        }

        private static void ApplyNavPill(Button button, bool active)
        {
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, "SurfaceHotBrush");
                button.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.SetResourceReference(Control.ForegroundProperty, "TextDimBrush");
            }
        }

        // ==================== navigation ====================

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NavList.SelectedItem is not NavEntry entry)
            {
                return;
            }

            ApplySection(entry.Section);
        }

        /// <summary>Shows one sidebar section at its top level.</summary>
        private void ApplySection(LibSection section)
        {
            _section = section;
            ClearSearch();
            ClearDrill();

            // An artist page belongs to the section that opened it.
            _artistKey = null;
            _artistLabel = string.Empty;

            if (section == LibSection.Recent)
            {
                _sortColumn = "Added";
                _sortAscending = false;
            }
            else if (section == LibSection.MostPlayed)
            {
                _sortColumn = "Plays";
                _sortAscending = false;
            }
            else if (section == LibSection.Albums)
            {
                _albumArtistFirst = true;

                // Opening Albums after Most played must not leave albums ordered by plays:
                // an album page reads in track order, as WMP's does.
                if (_sortColumn is "Added" or "Plays")
                {
                    _sortColumn = "Title";
                    _sortAscending = true;
                }
            }
            else if (_sortColumn is "Added" or "Plays")
            {
                _sortColumn = "Title";
                _sortAscending = true;
            }

            bool device = IsDeviceSection(section);

            LibraryContent.Visibility = device ? Visibility.Collapsed : Visibility.Visible;
            DevicePanel.Visibility = device ? Visibility.Visible : Visibility.Collapsed;

            UpdateBreadcrumb();

            if (device)
            {
                ShowDevicePanel(section);
                return;
            }

            EnsureLibraryLoaded();
            RefreshLibraryView();
        }

        private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

        /// <summary>Back: leaves a drill-down first, then returns to the top of the library.</summary>
        private void GoBack()
        {
            if (_drillKey is not null)
            {
                GoToSectionRoot();
                return;
            }

            if (_artistKey is not null)
            {
                ClearArtistFilter();
                return;
            }

            if (_search.Length > 0)
            {
                ClearSearch();
                UpdateBreadcrumb();
                RefreshLibraryView();
                return;
            }

            if (_section != LibSection.Songs)
            {
                NavigateToSection(LibSection.Songs);
            }
        }

        /// <summary>Selects a sidebar section, resetting any drill-down left open in it.</summary>
        private void NavigateToSection(LibSection section)
        {
            NavEntry? target = NavList.Items.OfType<NavEntry>()
                .FirstOrDefault(entry => entry.Section == section);

            if (target is null)
            {
                return;
            }

            NavList.SelectedItem = target;

            // Re-selecting the highlighted entry raises no SelectionChanged, so apply the
            // view state directly when the selection event did not get there on its own.
            if (_section != section)
            {
                ApplySection(section);
            }
        }

        /// <summary>Clicking the highlighted section again goes back to that section's top list.</summary>
        private void NavList_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject origin)
            {
                return;
            }

            if (ItemsControl.ContainerFromElement(NavList, origin) is not ListBoxItem container
                || container.DataContext is not NavEntry entry
                || NavList.SelectedItem is not NavEntry selected
                || selected.Section != entry.Section)
            {
                return;
            }

            if (_drillKey is not null)
            {
                GoToSectionRoot();
                e.Handled = true;
                return;
            }

            if (_search.Length > 0)
            {
                ClearSearch();
                UpdateBreadcrumb();
                RefreshLibraryView();
                e.Handled = true;
            }
        }

        private void SetDrill(string key, string label)
        {
            _drillKey = key;
            _drillLabel = label;
            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        private void ClearDrill()
        {
            _drillKey = null;
            _drillLabel = string.Empty;
        }

        private void GoToSectionRoot()
        {
            ClearDrill();
            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        /// <summary>Section crumb: drops the drill-down and the search filter.</summary>
        private void GoToSectionTop()
        {
            ClearSearch();
            _artistKey = null;
            _artistLabel = string.Empty;
            GoToSectionRoot();
        }

        /// <summary>
        /// Opens the album wall for one performer, which is what clicking the artist under the
        /// now-playing cover asks for. It is a level of its own: Back and the breadcrumb both
        /// return to every album, and switching sections drops it.
        /// </summary>
        private void ShowArtistAlbums(string artist)
        {
            string label = (artist ?? string.Empty).Trim();

            if (label.Length == 0 || string.Equals(label, "Unknown artist", StringComparison.Ordinal))
            {
                return;
            }

            string key = AlbumGrouping.ArtistKey(label);

            if (key.Length == 0)
            {
                return;
            }

            ClearSearch();
            ClearDrill();
            NavigateToSection(LibSection.Albums);

            _artistKey = key;
            _artistLabel = label;
            _tiles = true;

            UpdateBreadcrumb();
            RefreshLibraryView();

            StatusText.Text = "Albums by " + label;
        }

        private void ClearArtistFilter()
        {
            _artistKey = null;
            _artistLabel = string.Empty;
            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        /// <summary>The artist under the now-playing cover links to that artist's albums.</summary>
        private void ArtistLink_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            string? path = _native?.CurrentPath ?? LocalPathOf(_engine?.CurrentUrl ?? string.Empty);

            LibraryTrack? playing = string.IsNullOrEmpty(path)
                ? null
                : _library.FirstOrDefault(track =>
                    string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase));

            string artist = playing?.Artist
                            ?? (PlaylistList.SelectedItem as Track)?.Artist
                            ?? NowArtist.Text;

            if (string.IsNullOrWhiteSpace(artist))
            {
                return;
            }

            e.Handled = true;
            ShowLibrary();
            ShowArtistAlbums(artist);
        }

        /// <summary>Empties the search box without going through its change handler.</summary>
        private void ClearSearch()
        {
            _search = string.Empty;

            if (SearchBox is null)
            {
                return;
            }

            _syncingSearch = true;
            SearchBox.Text = string.Empty;
            _syncingSearch = false;

            SearchHint.Visibility = Visibility.Visible;
            SearchClear.Visibility = Visibility.Collapsed;
        }

        // ==================== collections ====================

        private void CollectionBtn_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                Style = (Style)FindResource("DarkContextMenu"),
                PlacementTarget = CollectionBtn,
                Placement = PlacementMode.Bottom
            };

            menu.Items.Add(MakeCollectionItem(Loc.T("All tracks"), null, "The whole library"));
            menu.Items.Add(new Separator());

            List<CollectionDef> saved = CollectionStore.Load();

            if (saved.Count == 0)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = "No collections yet",
                    Style = (Style)FindResource("DarkMenuItem"),
                    IsEnabled = false
                });
            }

            foreach (CollectionDef collection in saved)
            {
                menu.Items.Add(MakeCollectionItem(collection.Name, collection, collection.Summary));
            }

            menu.Items.Add(new Separator());

            var edit = new MenuItem
            {
                Header = "Edit collections\u2026",
                Style = (Style)FindResource("DarkMenuItem")
            };
            edit.Click += (_, _) => OpenTools(6);
            menu.Items.Add(edit);

            menu.IsOpen = true;
        }

        private MenuItem MakeCollectionItem(string header, CollectionDef? collection, string tip)
        {
            bool active = collection is null
                ? _collection is null
                : _collection is not null
                  && string.Equals(_collection.Name, collection.Name, StringComparison.CurrentCultureIgnoreCase);

            var item = new MenuItem
            {
                Header = (active ? "\u2713  " : "     ") + header,
                ToolTip = tip,
                Style = (Style)FindResource("DarkMenuItem")
            };

            item.Click += (_, _) => SetCollection(collection);
            return item;
        }

        internal void SetCollection(CollectionDef? collection)
        {
            _collection = collection;
            ClearDrill();
            UpdateCollectionButton();
            UpdateBreadcrumb();
            RefreshLibraryView();

            StatusText.Text = collection is null
                ? "Showing every track"
                : "Collection: " + collection.Name;
        }

        /// <summary>Re-resolves the active collection after the Tools window edited the list.</summary>
        internal void ReloadCollections()
        {
            if (_collection is null)
            {
                return;
            }

            string active = _collection.Name;

            _collection = CollectionStore.Load().FirstOrDefault(collection =>
                string.Equals(collection.Name, active, StringComparison.CurrentCultureIgnoreCase));

            UpdateCollectionButton();
            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        internal int CountCollection(CollectionDef collection) => _library.Count(collection.Matches);

        private void UpdateCollectionButton()
        {
            if (CollectionBtnText is null)
            {
                return;
            }

            CollectionBtnText.Text = _collection?.Name ?? Loc.T("All tracks");
            CollectionBtn.ToolTip = _collection is null
                ? "Show only one saved collection"
                : "Collection: " + _collection.Summary;
        }

        private bool MatchesCollection(LibraryTrack track) => _collection is null || _collection.Matches(track);

        private static bool IsDeviceSection(LibSection section) =>
            section == LibSection.Rip || section == LibSection.Burn || section == LibSection.Sync;

        private static string SectionName(LibSection section) => Loc.T(NavKey(section));

        /// <summary>Builds the clickable Library \u203A Section \u203A Album trail.</summary>
        private void UpdateBreadcrumb()
        {
            if (BreadcrumbBar is null)
            {
                return;
            }

            BreadcrumbBar.Children.Clear();

            bool drilled = _drillKey is not null;
            bool searched = _search.Length > 0;
            bool atLibrary = _section == LibSection.Songs && !drilled && !searched && _collection is null;

            BreadcrumbBar.Children.Add(MakeCrumb(Loc.T("Library"), atLibrary,
                () =>
                {
                    SetCollection(null);
                    NavigateToSection(LibSection.Songs);
                }, "Back to the whole library"));
            BreadcrumbBar.Children.Add(MakeCrumbSeparator());

            if (_collection is not null)
            {
                BreadcrumbBar.Children.Add(MakeCrumb(_collection.Name, false, () => SetCollection(null),
                    "Show the whole library again"));
                BreadcrumbBar.Children.Add(MakeCrumbSeparator());
            }

            BreadcrumbBar.Children.Add(MakeCrumb(SectionName(_section),
                !drilled && !searched && _artistKey is null,
                GoToSectionTop, "Back to " + SectionName(_section)));

            if (_artistKey is not null)
            {
                BreadcrumbBar.Children.Add(MakeCrumbSeparator());
                BreadcrumbBar.Children.Add(MakeCrumb(_artistLabel, !searched && !drilled,
                    ClearArtistFilter, "Show every album again"));
            }

            if (searched)
            {
                string term = _search.Length > 24 ? _search.Substring(0, 24) + "\u2026" : _search;

                BreadcrumbBar.Children.Add(MakeCrumbSeparator());
                BreadcrumbBar.Children.Add(MakeCrumb("Search \u201C" + term + "\u201D", !drilled,
                    GoToSectionRoot, "Show every search result"));
            }

            if (drilled)
            {
                BreadcrumbBar.Children.Add(MakeCrumbSeparator());
                BreadcrumbBar.Children.Add(new TextBlock
                {
                    Text = _drillLabel,
                    FontSize = 13,
                    Foreground = (Brush)FindResource("TextBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 260
                });
            }

            BackBtn.Visibility = drilled || searched || (_section != LibSection.Songs && !IsDeviceSection(_section))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        /// <summary>One breadcrumb segment; the current page is disabled and drawn brighter.</summary>
        private Button MakeCrumb(string text, bool current, Action? go, string tip)
        {
            var button = new Button
            {
                Content = text,
                Style = (Style)FindResource("CrumbButton"),
                IsEnabled = !current,
                ToolTip = current ? null : tip
            };

            if (!current && go is not null)
            {
                button.Click += (_, _) => go();
            }

            return button;
        }

        private TextBlock MakeCrumbSeparator() => new TextBlock
        {
            Text = "\u203A",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextDimBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 7, 0)
        };

        // ==================== indexing ====================

        private void EnsureLibraryLoaded()
        {
            if (_libraryStarted || _engine is null)
            {
                return;
            }

            _libraryStarted = true;

            LibraryCache cache = LibraryStore.Load();

            // The folder list belongs to the user: nothing is indexed unless it is named here.
            _libraryFolders = cache.Folders.ToList();

            _libraryFolders = _libraryFolders
                .Where(folder => !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (cache.Version != LibraryCache.CurrentVersion && cache.Tracks.Count > 0)
            {
                // The catalog gained album artist, disc and compilation fields; keep a dated
                // copy of the old one before it is rebuilt from the files.
                LibraryStore.Backup();
            }

            var cached = new Dictionary<string, LibraryTrack>(StringComparer.OrdinalIgnoreCase);
            if (cache.Version == LibraryCache.CurrentVersion)
            {
                foreach (LibraryTrack track in cache.Tracks)
                {
                    if (!string.IsNullOrEmpty(track.Path))
                    {
                        cached[track.Path] = track;
                    }
                }
            }

            var pending = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string folder in _libraryFolders)
            {
                foreach (string file in MediaFiles.FromFolder(folder, true))
                {
                    if (!seen.Add(file))
                    {
                        continue;
                    }

                    if (cached.TryGetValue(file, out LibraryTrack? hit) && IsUnchanged(hit, file))
                    {
                        // Re-apply the folder fallback so a cache written before it existed
                        // gains albums without forcing a full rescan.
                        FolderTags.Fill(hit);
                        _library.Add(hit);
                    }
                    else
                    {
                        pending.Add(file);
                    }
                }
            }

            StartScan(pending);
        }

        private static bool IsUnchanged(LibraryTrack track, string path)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists
                       && info.Length == track.Size
                       && info.LastWriteTimeUtc.Ticks == track.ModifiedTicks;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void StartScan(List<string> pending)
        {
            _scanQueue = new Queue<string>(pending);
            _scanTotal = _library.Count + pending.Count;
            _scanFillsView = _library.Count == 0 && pending.Count > 0;
            _scanPaintedAt = 0;

            RefreshLibraryView();
            UpdateScanProgress();

            if (pending.Count == 0)
            {
                FinishScan();
                return;
            }

            if (_scanTimer is null)
            {
                _scanTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(1)
                };
                _scanTimer.Tick += (_, _) => ScanChunk();
            }

            _scanTimer.Start();
        }

        private void ScanChunk()
        {
            if (_engine is null || _scanQueue is null)
            {
                FinishScan();
                return;
            }

            // Time-budgeted rather than fixed-batch: tag reads cost ~16 ms each here, so a
            // fixed batch would freeze the window for hundreds of milliseconds per tick.
            var budget = Stopwatch.StartNew();

            while (_scanQueue.Count > 0 && budget.ElapsedMilliseconds < 60)
            {
                string path = _scanQueue.Dequeue();

                // Read the tags once: the album view needs album artist, disc and the
                // compilation flag, which the WMP parser does not hand out separately.
                TagSnapshot tag = TagStore.Read(path);
                MediaInfo info = DescribeMedia(path, tag);

                var track = new LibraryTrack
                {
                    Path = path,
                    Title = info.Title,
                    Artist = info.Artist,
                    AlbumArtist = tag.AlbumArtist,
                    Album = info.Album,
                    Composer = tag.Composer,
                    ParentalRating = tag.ParentalRating,
                    Genre = info.Genre,
                    Year = info.Year,
                    Duration = info.Duration,
                    Compilation = tag.Compilation,
                    DiscNumber = ParseNumber(tag.Disc),
                    TrackNumber = ParseNumber(tag.Track)
                };

                try
                {
                    var file = new FileInfo(path);
                    track.Size = file.Length;
                    track.ModifiedTicks = file.LastWriteTimeUtc.Ticks;
                    track.AddedTicks = file.CreationTimeUtc.Ticks;
                }
                catch (Exception)
                {
                    // A file that vanished mid-scan is simply indexed without a stamp.
                }

                // The audio columns read the file once, here, so opening the table never has
                // to touch every file again just to fill three numbers.
                AudioFormat? audio = AudioFormat.TryRead(path);

                if (audio is not null)
                {
                    track.BitsPerSample = audio.BitsPerSample;
                    track.SampleRate = audio.SampleRate;
                    track.Channels = audio.Channels;
                }

                FolderTags.Fill(track);
                _library.Add(track);
            }

            UpdateScanProgress();

            if (_scanQueue.Count == 0)
            {
                FinishScan();
            }
        }

        private void FinishScan()
        {
            _scanTimer?.Stop();
            _scanQueue = null;
            _scanFillsView = false;

            LibraryProgressPanel.Visibility = Visibility.Collapsed;

            LibraryStore.Save(new LibraryCache
            {
                Version = LibraryCache.CurrentVersion,
                Folders = _libraryFolders,
                Tracks = _library
            });
            RefreshLibraryView();

            if (_engine is not null)
            {
                StatusText.Text = "Library indexed: " + _library.Count + " tracks";
            }

            // MediaMonkey-style album check: verify each album against free sources in the
            // background. Only albums that changed or aged out of the cache are queried.
            // The headless diagnostics keep their old, offline behaviour.
            // Every diagnostic switch counts: no album audit is started on its behalf.
            bool diagnostic = App.DiagnosticMode;

            if (_settings.AlbumAuditOnScan && !diagnostic && Metadata.MetadataMode.AllowsCatalog())
            {
                _ = RunAlbumAuditAsync();
            }
        }

        /// <summary>
        /// Checks every album against MusicBrainz / iTunes and links albums that are versions
        /// of each other. Writes nothing but the audit cache; the result is a review list.
        /// </summary>
        internal async Task RunAlbumAuditAsync(IProgress<string>? callerProgress = null)
        {
            if (_auditRunning || _library.Count == 0)
            {
                return;
            }

            if (!Metadata.MetadataMode.AllowsCatalog())
            {
                StatusText.Text = "Album check needs search or verify mode (Tools → Settings → Metadata).";
                callerProgress?.Report(StatusText.Text);
                return;
            }

            _auditRunning = true;
            _auditCts?.Cancel();
            _auditCts = new CancellationTokenSource();
            CancellationToken token = _auditCts.Token;

            try
            {
                List<AlbumSnapshot> albums = AlbumAudit.Snapshot(_library);
                AlbumAuditCache cache = _auditCache ??= AlbumAuditStore.Load();

                var progress = new Progress<string>(message =>
                {
                    StatusText.Text = message;
                    callerProgress?.Report(message);
                });

                int queried = await AlbumAudit.RefreshAsync(albums, cache, progress, token);

                int review = cache.Albums.Count(entry => entry.State == AlbumAuditState.Probable);
                int missing = cache.Albums.Count(entry => entry.State == AlbumAuditState.Unmatched);

                StatusText.Text = "Album check: " + queried + " queried · " + review + " need review · " +
                                  missing + " not found · " + albums.Count + " albums";
            }
            catch (OperationCanceledException)
            {
                // A rebuild started; the next scan audits the fresh library.
            }
            catch (Exception ex)
            {
                StatusText.Text = "Album check failed: " + ex.Message;
            }
            finally
            {
                _auditRunning = false;
            }
        }

        /// <summary>
        /// Throws the index away and re-reads every file in the library folders, so changes made
        /// outside the app (new or deleted files, retagged tracks, replaced covers) show up.
        /// </summary>
        private void RebuildLibrary_Click(object sender, RoutedEventArgs e) => RebuildLibrary();

        private void RebuildLibrary()
        {
            if (_engine is null)
            {
                return;
            }

            _auditCts?.Cancel();
            _scanTimer?.Stop();
            _scanQueue = null;

            _libraryStarted = true;
            _library.Clear();
            _rows.Clear();
            Artwork.Clear();
            LibraryProgressPanel.Visibility = Visibility.Collapsed;

            _libraryFolders = _libraryFolders
                .Where(folder => !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (_libraryFolders.Count == 0)
            {
                StatusText.Text = "No library folders. Use Add folder to choose what gets indexed.";
                RefreshLibraryView();
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<string>();

            foreach (string folder in _libraryFolders)
            {
                foreach (string file in MediaFiles.FromFolder(folder, true))
                {
                    if (seen.Add(file))
                    {
                        pending.Add(file);
                    }
                }
            }

            StatusText.Text = "Rebuilding library...";
            StartScan(pending);
        }

        private void UpdateScanProgress()
        {
            // The album count grows while the scan runs, so it is refreshed with the bar.
            UpdateLibraryTotals();

            if (_scanQueue is null || _scanQueue.Count == 0 || _scanTotal == 0)
            {
                LibraryProgressPanel.Visibility = Visibility.Collapsed;
                return;
            }

            LibraryProgressPanel.Visibility = Visibility.Visible;
            LibraryProgress.Value = 100.0 * _library.Count / Math.Max(_scanTotal, 1);
            LibraryProgressText.Text = "Indexing library... " + _library.Count + " of " + _scanTotal;

            // An empty index used to leave the wall blank for the whole first scan, which reads
            // as a frozen window. Repaint it as the files come in, at most twice a second.
            if (_scanFillsView && _library.Count > 0)
            {
                long now = Stopwatch.GetTimestamp();

                if (now - _scanPaintedAt > Stopwatch.Frequency * 7 / 10)
                {
                    _scanPaintedAt = now;
                    RefreshLibraryView();
                }
            }
        }

        private void AddLibraryFolder_Click(object sender, RoutedEventArgs e) => AddLibraryFolder();

        /// <summary>Asks for a folder and indexes it. False when the user cancelled.</summary>
        private bool AddLibraryFolder()
        {
            if (_engine is null)
            {
                return false;
            }

            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.T("Add a folder to the library"),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            {
                return false;
            }

            return AddLibraryFolder(dialog.SelectedPath);
        }

        /// <summary>Adds one root and indexes it, without touching any other root.</summary>
        internal bool AddLibraryFolder(string folder)
        {
            if (_engine is null || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return false;
            }

            folder = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (!_libraryFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                _libraryFolders.Add(folder);
            }

            var known = new HashSet<string>(_library.Select(t => t.Path), StringComparer.OrdinalIgnoreCase);
            List<string> pending = MediaFiles.FromFolder(folder, true).Where(known.Add).ToList();

            StartScan(pending);
            return true;
        }

        private void LibraryFolders_Click(object sender, RoutedEventArgs e) => OpenLibraryFolders();

        /// <summary>Opens the folder manager, which is the one place the library roots are edited.</summary>
        private void OpenLibraryFolders()
        {
            EnsureLibraryLoaded();
            LibraryFoldersWindow.Show(this, DescribeLibraryFolders, () => AddLibraryFolder(), RemoveLibraryFolder);
        }

        private List<LibraryFolderInfo> DescribeLibraryFolders()
        {
            var items = new List<LibraryFolderInfo>();

            foreach (string folder in _libraryFolders)
            {
                string prefix = FolderPrefix(folder);

                items.Add(new LibraryFolderInfo
                {
                    Path = folder,
                    Tracks = _library.Count(track =>
                        track.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
                    Missing = !Directory.Exists(folder)
                });
            }

            return items;
        }

        /// <summary>Drops a root and its tracks. Files still covered by another root stay indexed.</summary>
        internal void RemoveLibraryFolder(string folder)
        {
            _libraryFolders.RemoveAll(existing =>
                string.Equals(existing, folder, StringComparison.OrdinalIgnoreCase));

            string prefix = FolderPrefix(folder);

            int removed = _library.RemoveAll(track =>
                track.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && !_libraryFolders.Any(root => track.Path.StartsWith(
                    FolderPrefix(root), StringComparison.OrdinalIgnoreCase)));

            if (removed > 0)
            {
                Artwork.Clear();
            }

            NotifyLibraryChanged();

            StatusText.Text = removed == 0
                ? "Folder removed from the library"
                : "Folder removed from the library: " + removed + " tracks dropped";
        }

        private static string FolderPrefix(string folder) =>
            folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        // ==================== list ====================

        /// <summary>
        /// The track the playlist pane on the right holds: its selected row, or the playing
        /// track when nothing is selected there.
        /// </summary>
        private string PaneSelectedPath()
        {
            if (PlaylistList?.SelectedItem is Track selected && !string.IsNullOrEmpty(selected.Path))
            {
                return selected.Path;
            }

            return CurrentTrack()?.Path ?? string.Empty;
        }

        private void PlaylistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateLibraryNowPlaying(reveal: true);
        }

        /// <summary>
        /// Marks in the library table the row of the track the right pane shows, the way
        /// MediaMonkey and WMP Legacy do; the other rows lose the mark.
        /// </summary>
        private void UpdateLibraryNowPlaying(bool reveal)
        {
            if (LibraryList is null)
            {
                return;
            }

            string path = PaneSelectedPath();
            LibraryRow? match = null;

            foreach (LibraryRow row in _rows)
            {
                bool current = path.Length > 0 && row.Track is not null
                    && string.Equals(row.Track.Path, path, StringComparison.OrdinalIgnoreCase);
                row.IsCurrent = current;

                if (current)
                {
                    match = row;
                }
            }

            if (reveal && match is not null && LibraryList.Visibility == Visibility.Visible)
            {
                LibraryList.ScrollIntoView(match);
            }
        }

        private void RefreshLibraryView()
        {
            UpdateLibraryTotals();

            _rows.Clear();

            List<LibraryTrack> source = _library
                .Where(MatchesCollection)
                .Where(MatchesSearch)
                .ToList();

            // The artist page is a filter over Albums: every album that credits the performer,
            // not only the ones filed under the album artist.
            if (_artistKey is not null)
            {
                source = source.Where(track => AlbumGrouping.ArtistMatches(track, _artistKey)).ToList();
            }

            List<LibraryTrack>? openAlbum = null;

            switch (_section)
            {
                case LibSection.Artists:
                    if (_drillKey is null)
                    {
                        AddArtistRows(source);
                    }
                    else
                    {
                        AddSongRows(source.Where(track => AlbumGrouping.ArtistMatches(track, _drillKey)));
                    }

                    break;

                case LibSection.Albums:
                    if (_drillKey is null)
                    {
                        AddAlbumRows(source);
                    }
                    else
                    {
                        openAlbum = source.Where(track => Same(track.AlbumKey, _drillKey)).ToList();
                        AddSongRows(openAlbum, albumOrder: true);
                    }

                    break;

                case LibSection.Genres:
                    if (_drillKey is null)
                    {
                        AddGenreRows(source);
                    }
                    else
                    {
                        AddSongRows(source.Where(track => AlbumGrouping.GenreMatches(track, _drillKey)));
                    }

                    break;

                default:
                    AddSongRows(source);
                    break;
            }

            bool tileSection = _section == LibSection.Albums || _section == LibSection.Artists;
            bool tiles = _tiles && tileSection && _drillKey is null;

            ViewSwitch.Visibility = tileSection && _drillKey is null
                ? Visibility.Visible
                : Visibility.Collapsed;

            GridList.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
            LibraryList.Visibility = tiles ? Visibility.Collapsed : Visibility.Visible;
            ColumnHeaderRow.Height = new GridLength(tiles ? 0 : 26);

            if (_rows.Count == 0)
            {
                LibraryEmpty.Visibility = Visibility.Visible;
                LibraryEmpty.Text = _libraryFolders.Count == 0
                    ? "No library folders yet. Use Add folder to choose what gets indexed."
                    : _scanQueue is not null
                        ? "Indexing library... " + _library.Count + " of " + _scanTotal
                        : _library.Count == 0
                            ? "No tracks indexed yet. Use Add folder to index your music."
                            : "Nothing matches this view.";
            }
            else
            {
                LibraryEmpty.Visibility = Visibility.Collapsed;
            }

            UpdateLibraryColumns();
            ShowAlbumCover(openAlbum);
            UpdateLibraryNowPlaying(false);
        }

        /// <summary>
        /// Collapses the columns no row in this view can fill: a Composer column that is empty
        /// for every track says nothing, so it only earns its width when a file carries it.
        /// </summary>
        private void UpdateLibraryColumns()
        {
            var hidden = new List<string>();

            if (!_rows.Any(row => row.Number.Length > 0)) hidden.Add("Number");
            if (!_rows.Any(row => row.Meta.Length > 0)) hidden.Add("Length");
            if (!_rows.Any(row => row.RatingStars.Length > 0)) hidden.Add("Rating");
            if (!_rows.Any(row => row.Secondary.Length > 0)) hidden.Add("Artist");
            if (!_rows.Any(row => row.Album.Length > 0)) hidden.Add("Album");
            if (!_rows.Any(row => row.Composer.Length > 0)) hidden.Add("Composer");
            if (!_rows.Any(row => row.SizeText.Length > 0)) hidden.Add("Size");
            if (!_rows.Any(row => row.ParentalRating.Length > 0)) hidden.Add("Parental");
            if (!_rows.Any(row => row.TypeText.Length > 0)) hidden.Add("Type");
            if (!_rows.Any(row => row.BitRateText.Length > 0)) hidden.Add("BitRate");
            if (!_rows.Any(row => row.SampleRateText.Length > 0)) hidden.Add("SampleRate");
            if (!_rows.Any(row => row.BitsText.Length > 0)) hidden.Add("Bits");
            if (!_rows.Any(row => row.ChannelsText.Length > 0)) hidden.Add("Channels");

            LibraryColumns.Current.Hide(hidden);
        }

        /// <summary>
        /// Puts the open album's own cover beside its track list, the way WMP's album page does:
        /// the rows only hold 32 px thumbnails, too small to appreciate the artwork.
        /// </summary>
        private void ShowAlbumCover(List<LibraryTrack>? album)
        {
            if (album is null || album.Count == 0)
            {
                AlbumCoverPanel.Visibility = Visibility.Collapsed;
                AlbumCoverImage.Source = null;
                AlbumCoverGenre.Visibility = Visibility.Collapsed;
                AlbumCoverYear.Visibility = Visibility.Collapsed;
                return;
            }

            double seconds = album.Sum(track => track.Duration);

            List<string> genres = album
                .SelectMany(AlbumGrouping.GenreNames)
                .GroupBy(AlbumGrouping.GenreKey, StringComparer.Ordinal)
                .Select(group => group.First())
                .Take(3)
                .ToList();

            // The year most of the files agree on; a stray tag on one track must not win.
            string year = album
                .Select(track => (track.Year ?? string.Empty).Trim())
                .Where(text => text.Length > 0)
                .GroupBy(text => text, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .Select(group => group.Key)
                .FirstOrDefault() ?? string.Empty;

            AlbumCoverImage.Source = Artwork.ForTrack(album[0].Path, 320);
            AlbumCoverTitle.Text = AlbumGrouping.AlbumTitle(album);
            AlbumCoverArtist.Text = AlbumGrouping.DisplayArtist(album);
            AlbumCoverGenre.Text = string.Join(", ", genres);
            AlbumCoverGenre.Visibility = genres.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AlbumCoverYear.Text = year;
            AlbumCoverYear.Visibility = year.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AlbumCoverMeta.Text = album.Count + (album.Count == 1 ? " track" : " tracks")
                + (seconds > 0 ? " \u00B7 " + MediaFiles.FormatTime(seconds) : string.Empty);
            AlbumCoverPanel.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// An album's tracks in listening order: disc, then track number, then title. A file
        /// whose tag carries no track number takes the number its own file name starts with
        /// ("08 ... "), which is the order the folder and the playlist already have, instead
        /// of falling to the front of the album as if it were track 0.
        /// </summary>
        private static IEnumerable<LibraryTrack> AlbumTrackOrder(IEnumerable<LibraryTrack> tracks) =>
            tracks
                .OrderBy(track => track.DiscNumber > 0 ? track.DiscNumber : 1)
                .ThenBy(TrackNumberOrFileName)
                .ThenBy(track => track.Title, StringComparer.CurrentCultureIgnoreCase);

        private static int TrackNumberOrFileName(LibraryTrack track)
        {
            if (track.TrackNumber > 0)
            {
                return track.TrackNumber;
            }

            string name = Path.GetFileNameWithoutExtension(track.Path).TrimStart();
            int digits = 0;

            while (digits < name.Length && digits < 3 && char.IsDigit(name[digits]))
            {
                digits++;
            }

            if (digits > 0 && (digits == name.Length || name[digits] == ' ' || name[digits] == '.'
                               || name[digits] == '-' || name[digits] == '_'))
            {
                return int.Parse(name.Substring(0, digits), CultureInfo.InvariantCulture);
            }

            return int.MaxValue;
        }

        private void AddSongRows(IEnumerable<LibraryTrack> tracks, bool albumOrder = false)
        {
            bool byAlbum = albumOrder && string.Equals(_sortColumn, "Title", StringComparison.Ordinal);

            IEnumerable<LibraryTrack> ordered;

            if (byAlbum)
            {
                // Disc then track, so a multi-disc album reads in listening order.
                ordered = AlbumTrackOrder(tracks);
            }
            else
            {
                ordered = _sortColumn switch
                {
                    "Artist" => tracks.OrderBy(t => t.ArtistLine, StringComparer.CurrentCultureIgnoreCase),
                    "Album" => tracks.OrderBy(t => t.AlbumLine, StringComparer.CurrentCultureIgnoreCase),
                    "Composer" => tracks.OrderBy(t => t.Composer, StringComparer.CurrentCultureIgnoreCase),
                    "Parental" => tracks.OrderBy(t => t.ParentalRating, StringComparer.Ordinal),
                    "Size" => tracks.OrderBy(t => t.Size),
                    "Type" => tracks.OrderBy(t => FormatType(t.Path), StringComparer.Ordinal),
                    "BitRate" => tracks.OrderBy(t => t.Duration > 0 ? t.Size / t.Duration : 0),
                    "SampleRate" => tracks.OrderBy(t => t.SampleRate),
                    "Bits" => tracks.OrderBy(t => t.BitsPerSample),
                    "Channels" => tracks.OrderBy(t => t.Channels),
                    "Number" => tracks
                        .OrderBy(t => t.DiscNumber)
                        .ThenBy(t => t.TrackNumber)
                        .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase),
                    "Time" => tracks.OrderBy(t => t.Duration),
                    "Added" => tracks.OrderBy(t => t.AddedTicks),
                    "Plays" => tracks.OrderBy(t => TrackStatsStore.Get(t.Path).Plays),
                    "Rating" => tracks.OrderBy(t => TrackStatsStore.Rating(t.Path)),
                    _ => tracks.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                };
            }

            if (!_sortAscending)
            {
                ordered = ordered.Reverse();
            }

            int ordinal = 0;
            string paneTrack = PaneSelectedPath();

            foreach (LibraryTrack track in ordered)
            {
                ordinal++;

                _rows.Add(new LibraryRow
                {
                    // An album page numbers 1..N in listening order, like WMP; elsewhere the
                    // tag's own track number is shown, and nothing when the file carries none.
                    Number = byAlbum
                        ? ordinal.ToString(CultureInfo.InvariantCulture)
                        : track.TrackNumber > 0
                            ? track.TrackNumber.ToString(CultureInfo.InvariantCulture)
                            : string.Empty,
                    Title = string.IsNullOrWhiteSpace(track.Title)
                        ? System.IO.Path.GetFileNameWithoutExtension(track.Path)
                        : track.Title,
                    Secondary = track.ArtistLine,
                    Album = track.AlbumLine,
                    Composer = track.Composer,
                    ParentalRating = track.ParentalRating,
                    Meta = track.DurationText,
                    SizeText = FormatSize(track.Size),
                    TypeText = FormatType(track.Path),
                    BitRateText = FormatBitRate(track.Size, track.Duration),
                    SampleRateText = track.SampleRate > 0 ? AudioFormat.DescribeRate(track.SampleRate) : string.Empty,
                    BitsText = track.BitsPerSample > 0 ? AudioFormat.DescribeBits(track.BitsPerSample) : string.Empty,
                    ChannelsText = track.Channels > 0 ? AudioFormat.DescribeChannels(track.Channels) : string.Empty,
                    ArtPath = track.Path,
                    RatingStars = TrackStatsStore.Stars(TrackStatsStore.Rating(track.Path)),
                    Track = track,
                    IsCurrent = paneTrack.Length > 0
                        && string.Equals(track.Path, paneTrack, StringComparison.OrdinalIgnoreCase)
                });
            }

        }

        /// <summary>
        /// The headers sit above the rows and scroll with them: when the album table is wider
        /// than its pane, the columns would otherwise slide out from under their labels.
        /// </summary>
        private void LibraryList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (HeaderShift is not null)
            {
                HeaderShift.X = -e.HorizontalOffset;
            }
        }

        /// <summary>Container type: the extension without its dot, as WMP lists it.</summary>
        private static string FormatType(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Length > 1 ? extension.Substring(1).ToLowerInvariant() : string.Empty;
        }

        /// <summary>Average bit rate implied by the file size and its length.</summary>
        private static string FormatBitRate(long bytes, double seconds)
        {
            if (bytes <= 0 || seconds <= 0)
            {
                return string.Empty;
            }

            return Math.Round(bytes * 8.0 / seconds / 1000.0)
                .ToString("0", CultureInfo.InvariantCulture) + " kbps";
        }

        /// <summary>
        /// One row per performer. A track is listed under every artist it credits, and the
        /// spellings the tags use for one performer ("DANILO MONTERO", "Palabra En Acción")
        /// meet in one row, titled with the spelling most of the files carry.
        /// </summary>
        private void AddArtistRows(IEnumerable<LibraryTrack> tracks) =>
            AddNameRows(tracks, AlbumGrouping.ArtistNames);

        /// <summary>One row per genre, the same way: a track sits under each style it names.</summary>
        private void AddGenreRows(IEnumerable<LibraryTrack> tracks) =>
            AddNameRows(tracks, AlbumGrouping.GenreNames);

        /// <summary>
        /// Shared half of the artist and genre views: a track counts under each name it
        /// carries, and one row shows all the spellings of a name under the one most files use.
        /// </summary>
        private void AddNameRows(IEnumerable<LibraryTrack> tracks, Func<LibraryTrack, List<string>> namesOf)
        {
            var byKey = new Dictionary<string, List<LibraryTrack>>(StringComparer.Ordinal);
            var spellings = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);

            foreach (LibraryTrack track in tracks)
            {
                foreach (string name in namesOf(track))
                {
                    string key = AlbumGrouping.NameKey(name);

                    if (key.Length == 0)
                    {
                        continue;
                    }

                    if (!byKey.TryGetValue(key, out List<LibraryTrack>? songs))
                    {
                        songs = new List<LibraryTrack>();
                        byKey[key] = songs;
                        spellings[key] = new Dictionary<string, int>(StringComparer.Ordinal);
                    }

                    songs.Add(track);

                    Dictionary<string, int> counts = spellings[key];
                    counts[name] = counts.TryGetValue(name, out int seen) ? seen + 1 : 1;
                }
            }

            var groups = byKey
                .Select(pair => (Key: pair.Key, Tracks: pair.Value, Name: CommonSpelling(spellings[pair.Key])))
                .ToList();

            IEnumerable<(string Key, List<LibraryTrack> Tracks, string Name)> ordered =
                string.Equals(_sortColumn, "Rating", StringComparison.Ordinal)
                    ? groups.OrderBy(group => RatingOf(group.Tracks))
                    : groups.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase);

            if (!_sortAscending)
            {
                ordered = ordered.Reverse();
            }

            foreach (var group in ordered)
            {
                _rows.Add(new LibraryRow
                {
                    Title = AlbumGrouping.TitleCase(group.Name),
                    Secondary = string.Empty,
                    Album = string.Empty,
                    Meta = group.Tracks.Count == 1 ? "1 track" : group.Tracks.Count + " tracks",
                    ArtPath = group.Tracks[0].Path,
                    IsGroup = true,
                    GroupKey = group.Key
                });
            }
        }

        /// <summary>
        /// The spelling an artist's row is titled with: the one most of the files carry, and
        /// on a tie the one written in mixed case, so a shouty tag never wins over a name.
        /// </summary>
        private static string CommonSpelling(Dictionary<string, int> spellings)
        {
            string best = string.Empty;
            int bestCount = 0;
            int bestLower = -1;

            foreach (var pair in spellings)
            {
                int lower = pair.Key.Count(char.IsLower);

                if (pair.Value > bestCount || (pair.Value == bestCount && lower > bestLower))
                {
                    best = pair.Key;
                    bestCount = pair.Value;
                    bestLower = lower;
                }
            }

            return best;
        }

        /// <summary>
        /// Album, track and file-size totals for the whole library, not just what the current
        /// search or filter left visible, shown under the folder buttons so the size of the
        /// catalog reads at a glance.
        /// </summary>
        private void UpdateLibraryTotals()
        {
            int albums = _library
                .Select(track => track.AlbumKey)
                .Distinct(StringComparer.Ordinal)
                .Count();

            LibraryAlbumCount.Text = albums.ToString();
            LibraryTrackCount.Text = _library.Count.ToString();
            LibrarySizeText.Text = FormatGigabytes(_library.Sum(track => track.Size));
            LibraryTotalsRow.Visibility = _library.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Library size in whole decimal gigabytes (10^9), as in "12GB".</summary>
        private static string FormatGigabytes(long bytes)
        {
            double gigabytes = bytes / 1_000_000_000.0;
            return Math.Round(gigabytes, MidpointRounding.AwayFromZero).ToString("0") + "GB";
        }

        private void AddAlbumRows(IEnumerable<LibraryTrack> tracks)
        {
            var groups = tracks.GroupBy(t => t.AlbumKey).ToList();

            IEnumerable<IGrouping<string, LibraryTrack>> ordered = _sortColumn switch
            {
                _ when _albumArtistFirst => groups
                    .OrderBy(AlbumGrouping.DisplayArtist, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(g => AlbumGrouping.AlbumTitle(g), StringComparer.CurrentCultureIgnoreCase),
                "Artist" => groups
                    .OrderBy(AlbumGrouping.DisplayArtist, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(g => AlbumGrouping.AlbumTitle(g), StringComparer.CurrentCultureIgnoreCase),
                "Time" => groups.OrderBy(g => g.Sum(t => t.Duration)),
                "Rating" => groups.OrderBy(RatingOf),
                _ => groups
                    .OrderBy(g => AlbumGrouping.AlbumTitle(g), StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(AlbumGrouping.DisplayArtist, StringComparer.CurrentCultureIgnoreCase)
            };

            if (!_sortAscending)
            {
                ordered = ordered.Reverse();
            }

            foreach (var group in ordered)
            {
                LibraryTrack first = group.First();
                double rating = RatingOf(group);

                _rows.Add(new LibraryRow
                {
                    Title = AlbumGrouping.AlbumTitle(group),
                    Secondary = AlbumGrouping.DisplayArtist(group),
                    Album = string.Empty,
                    Meta = group.Count() == 1 ? "1 track" : group.Count() + " tracks",
                    ArtPath = first.Path,
                    RatingStars = rating > 0 ? TrackStatsStore.Stars((int)Math.Round(rating)) : string.Empty,
                    IsGroup = true,
                    GroupKey = group.Key
                });
            }
        }

        /// <summary>Average of the stars actually given to a group's tracks; 0 when unrated.</summary>
        private static double RatingOf(IEnumerable<LibraryTrack> tracks)
        {
            List<int> rated = tracks
                .Select(track => TrackStatsStore.Rating(track.Path))
                .Where(rating => rating > 0)
                .ToList();

            return rated.Count == 0 ? 0 : rated.Average();
        }

        private bool MatchesSearch(LibraryTrack track)
        {
            if (_search.Length == 0)
            {
                return true;
            }

            // Folded once per keystroke, not once per track: accents and case are ignored, so
            // "En Tí" finds the album tagged "En Ti".
            string needle = SearchText.Fold(_search);

            return SearchText.ContainsFolded(track.Title, needle)
                   || SearchText.ContainsFolded(track.Artist, needle)
                   || SearchText.ContainsFolded(track.Album, needle)
                   || SearchText.ContainsFolded(track.Genre, needle);
        }

        private static bool Same(string? a, string? b) =>
            string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.CurrentCultureIgnoreCase);

        private static int ParseNumber(string? value) =>
            int.TryParse((value ?? string.Empty).Trim(), out int number) && number > 0 ? number : 0;

        // ==================== commands ====================

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SearchHint is null || _syncingSearch)
            {
                return;
            }

            _search = SearchBox.Text.Trim();
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            SearchClear.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        private void SearchClear_Click(object sender, RoutedEventArgs e)
        {
            ClearSearch();
            UpdateBreadcrumb();
            RefreshLibraryView();
        }

        private void SortHeader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string column)
            {
                return;
            }

            if (string.Equals(_sortColumn, column, StringComparison.Ordinal))
            {
                _sortAscending = !_sortAscending;
            }
            else
            {
                _sortColumn = column;
                _sortAscending = true;
            }

            // An explicit column choice replaces the album view's artist-then-title default.
            _albumArtistFirst = false;

            RefreshLibraryView();
        }

        /// <summary>
        /// Dragging the right edge of a column header resizes that column in the header and
        /// in every row at once; the shared width book keeps both in step.
        /// </summary>
        private void ColumnResize_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (sender is FrameworkElement grip && grip.Tag is string column)
            {
                LibraryColumns.Current.SetWidth(column,
                    LibraryColumns.Current.WidthValue(column) + e.HorizontalChange);
            }
        }

        /// <summary>Finds the row's table grid by its column count, for the resize check.</summary>
        private static Grid? FindRowGrid(DependencyObject root, int columnCount)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is Grid grid && grid.ColumnDefinitions.Count == columnCount)
                {
                    return grid;
                }

                Grid? nested = FindRowGrid(child, columnCount);
                if (nested is not null)
                {
                    return nested;
                }
            }

            return null;
        }

        private void LibraryList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is not ListBox list || list.SelectedItem is not LibraryRow row)
            {
                return;
            }

            // A double click on empty space must not act on whatever happens to be selected.
            if (e.OriginalSource is DependencyObject origin
                && ItemsControl.ContainerFromElement(list, origin) is null)
            {
                return;
            }

            if (row.IsGroup)
            {
                SetDrill(row.GroupKey, row.Title);
                return;
            }

            if (row.Track is null)
            {
                return;
            }

            PlayRowsStartingAt(row.Track.Path);
        }

        private void PlayAll_Click(object sender, RoutedEventArgs e)
        {
            PlayTrackList(VisibleTracks(), null);
        }

        // ---------- details / tiles switch ----------

        private void ViewMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncingView || LibraryList is null || GridList is null)
            {
                return;
            }

            if (sender is not ToggleButton button)
            {
                return;
            }

            // The two buttons act as one radio group: exactly one is always on.
            if (button.IsChecked != true)
            {
                _syncingView = true;
                button.IsChecked = true;
                _syncingView = false;
                return;
            }

            _tiles = ReferenceEquals(button, TilesToggle);

            _syncingView = true;
            (ReferenceEquals(button, TilesToggle) ? DetailsToggle : TilesToggle).IsChecked = false;
            _syncingView = false;

            RefreshLibraryView();
        }

        // ---------- row context menu ----------

        private void RowMenuPlay_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is { } row)
            {
                PlayRow(row);
            }
        }

        private void RowMenuPlayNext_Click(object sender, RoutedEventArgs e) => QueueRow(sender, playNext: true);

        private void RowMenuQueue_Click(object sender, RoutedEventArgs e) => QueueRow(sender, playNext: false);

        // ---------- rating, location and properties ----------

        private void RowMenuRate_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            int rating = sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int parsed)
                ? parsed
                : 0;

            List<LibraryTrack> songs = RowTracks(row);

            if (songs.Count == 0)
            {
                return;
            }

            // Rating an album rates its tracks; nothing is written to the files' tags.
            foreach (LibraryTrack song in songs)
            {
                TrackStatsStore.SetRating(song.Path, rating);
            }

            RefreshLibraryView();

            StatusText.Text = rating == 0
                ? "Rating cleared for " + row.Title
                : "Rated " + row.Title + " " + rating + " of 5";
        }

        private void RowMenuOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            List<LibraryTrack> songs = RowTracks(row);

            if (songs.Count == 0)
            {
                return;
            }

            List<string> folders = DistinctFolders(songs);

            ShellReveal.Show(songs[0].Path, folders.Count > 0 ? folders[0] : null);

            StatusText.Text = folders.Count > 1
                ? "Album spans " + folders.Count + " folders; opened " + folders[0]
                : "Opened " + (folders.Count > 0 ? folders[0] : System.IO.Path.GetDirectoryName(songs[0].Path));
        }

        private void RowMenuCopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            List<string> folders = DistinctFolders(RowTracks(row));

            if (folders.Count == 0)
            {
                return;
            }

            CopyText(string.Join(Environment.NewLine, folders));
            StatusText.Text = folders.Count == 1
                ? "Folder path copied"
                : folders.Count + " folder paths copied";
        }

        private void RowMenuCopyFiles_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            List<string> files = RowTracks(row)
                .Select(song => song.Path)
                .Where(path => !string.IsNullOrEmpty(path))
                .ToList();

            if (files.Count == 0)
            {
                return;
            }

            CopyText(string.Join(Environment.NewLine, files));
            StatusText.Text = files.Count == 1
                ? "File path copied"
                : files.Count + " file paths copied";
        }

        private void RowMenuProperties_Click(object sender, RoutedEventArgs e)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            List<LibraryTrack> songs = RowTracks(row);

            if (songs.Count == 0)
            {
                return;
            }

            LibraryTrack first = songs[0];
            var fields = new List<KeyValuePair<string, string>>();

            void Add(string label, string value) =>
                fields.Add(new KeyValuePair<string, string>(label, value));

            Add("Title", SongTitle(first));
            Add("Artist", first.ArtistLine);
            Add("Album", first.AlbumLine);
            Add("Genre", JoinValues(songs.Select(song => song.Genre)));
            Add("Year", JoinValues(songs.Select(song => song.Year)));

            Add(row.IsGroup ? "Tracks" : "Length", row.IsGroup
                ? songs.Count + (songs.Count == 1 ? " track" : " tracks")
                : first.DurationText);

            if (row.IsGroup)
            {
                Add("Total time", MediaFiles.FormatTime(songs.Sum(song => song.Duration)));
            }

            List<int> rated = songs
                .Select(song => TrackStatsStore.Get(song.Path))
                .Where(stat => stat.Rating > 0)
                .Select(stat => stat.Rating)
                .ToList();

            Add("Rating", rated.Count == 0
                ? "Not rated"
                : row.IsGroup
                    ? TrackStatsStore.Stars((int)Math.Round(rated.Average())) + "  (average of " + rated.Count + ")"
                    : TrackStatsStore.Stars(rated[0]));

            // One file's technical facts; for an album or an artist the formats can differ
            // per track, so the sheet leaves that row out rather than picking one.
            if (!row.IsGroup)
            {
                Add("Audio", AudioFormat.TryRead(first.Path)?.Describe() ?? string.Empty);
            }

            List<TrackStat> stats = songs.Select(song => TrackStatsStore.Get(song.Path)).ToList();
            Add("Plays", stats.Sum(stat => stat.Plays).ToString());

            long lastPlayed = stats.Max(stat => stat.LastPlayedTicks);
            Add("Last played", lastPlayed == 0
                ? "Never"
                : new DateTime(lastPlayed, DateTimeKind.Utc).ToLocalTime().ToString("g"));

            long bytes = 0;
            DateTime added = DateTime.MaxValue;

            foreach (LibraryTrack song in songs)
            {
                try
                {
                    var file = new FileInfo(song.Path);

                    if (!file.Exists)
                    {
                        continue;
                    }

                    bytes += file.Length;

                    if (file.CreationTime < added)
                    {
                        added = file.CreationTime;
                    }
                }
                catch (Exception)
                {
                    // A vanished file simply contributes nothing to the totals.
                }
            }

            if (bytes > 0)
            {
                Add("Size", FormatSize(bytes));
            }

            if (added != DateTime.MaxValue)
            {
                Add("Added", added.ToString("g"));
            }

            List<string> folders = DistinctFolders(songs);
            Add("Folders", folders.Count == 0 ? "\u2014" : string.Join(Environment.NewLine, folders));

            if (!row.IsGroup)
            {
                Add("File", first.Path);
            }

            TrackPropertiesWindow.Show(
                this,
                row.Title,
                row.Secondary,
                fields,
                songs.Select(song => song.Path).ToList(),
                folders);
        }

        private List<LibraryTrack> RowTracks(LibraryRow row) => row.Track is not null
            ? new List<LibraryTrack> { row.Track }
            : TracksInGroup(row.GroupKey);

        private static List<string> DistinctFolders(IEnumerable<LibraryTrack> tracks)
        {
            return tracks
                .Select(track => System.IO.Path.GetDirectoryName(track.Path) ?? string.Empty)
                .Where(folder => folder.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string SongTitle(LibraryTrack track) =>
            string.IsNullOrWhiteSpace(track.Title)
                ? System.IO.Path.GetFileNameWithoutExtension(track.Path)
                : track.Title;

        private static string JoinValues(IEnumerable<string> values)
        {
            List<string> distinct = values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (distinct.Count == 0)
            {
                return "\u2014";
            }

            return distinct.Count <= 3
                ? string.Join(", ", distinct)
                : string.Join(", ", distinct.Take(3)) + " +" + (distinct.Count - 3);
        }

        /// <summary>
        /// Size in binary units, the way WMP's Size column reads it: 55.4 MB of bytes shows
        /// as 52.8 MB, matching the file's properties.
        /// </summary>
        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return string.Empty;
            }

            if (bytes >= 1024L * 1024 * 1024)
            {
                return (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            }

            return bytes >= 1024 * 1024
                ? (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
                : Math.Max(1, (long)Math.Round(bytes / 1024.0)).ToString(CultureInfo.InvariantCulture) + " KB";
        }

        /// <summary>Round-trips a clipboard write and puts the previous contents back.</summary>
        private static bool ClipboardWorks()
        {
            try
            {
                IDataObject? previous = Clipboard.GetDataObject();
                Clipboard.SetText("WmpDark clipboard probe");
                bool ok = Clipboard.GetText() == "WmpDark clipboard probe";

                if (previous is not null)
                {
                    Clipboard.SetDataObject(previous, true);
                }

                return ok;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception)
            {
                // Another process can hold the clipboard; report it instead of failing.
                StatusText.Text = "Clipboard is busy; try again";
            }
        }

        private static LibraryRow? RowFromMenu(object sender)
        {
            if (sender is not MenuItem item)
            {
                return null;
            }

            // Sub-menu items parent to the MenuItem that owns them, not to the ContextMenu,
            // so walk up until a DataContext or the menu's placement target answers.
            DependencyObject? node = item;

            while (node is not null)
            {
                if (node is FrameworkElement element && element.DataContext is LibraryRow direct)
                {
                    return direct;
                }

                if (node is ContextMenu menu)
                {
                    // The list owns one menu, so the placement target is the list itself:
                    // List_PreviewMouseDown has already selected the row under the cursor.
                    if (menu.PlacementTarget is ListBox list)
                    {
                        return list.SelectedItem as LibraryRow;
                    }

                    return menu.PlacementTarget is FrameworkElement target
                        ? target.DataContext as LibraryRow
                        : null;
                }

                node = node is MenuItem menuItem
                    ? menuItem.Parent ?? LogicalTreeHelper.GetParent(menuItem)
                    : LogicalTreeHelper.GetParent(node);
            }

            return null;
        }

        /// <summary>Plays an album / artist / genre row as a whole, or a single song row in list context.</summary>
        private void PlayRow(LibraryRow row)
        {
            if (row.Track is not null)
            {
                PlayRowsStartingAt(row.Track.Path);
                return;
            }

            PlayTrackList(TracksInGroup(row.GroupKey), null);
        }

        /// <summary>
        /// The clicked row — plus the rest of the selection when the click is inside it — as
        /// tracks, with album, artist and genre rows expanded to their songs.
        /// </summary>
        private List<LibraryTrack> TracksForMenu(LibraryRow row)
        {
            ListBox? active = GridList is { Visibility: Visibility.Visible } ? GridList : LibraryList;
            List<LibraryRow> selected = active?.SelectedItems.OfType<LibraryRow>().ToList()
                                       ?? new List<LibraryRow>();

            var songs = new List<LibraryTrack>();

            if (selected.Count > 1 && selected.Any(item => ReferenceEquals(item, row)))
            {
                foreach (LibraryRow item in selected)
                {
                    songs.AddRange(RowTracks(item));
                }

                return songs;
            }

            songs.AddRange(RowTracks(row));
            return songs;
        }

        /// <summary>
        /// Queues the clicked row after the current track (<paramref name="playNext"/>) or at
        /// the end of the queue. The engine's pre-queued track is dropped first, so the queue
        /// itself decides the next boundary instead of the order it had before the insert.
        /// </summary>
        private void QueueRow(object sender, bool playNext)
        {
            if (RowFromMenu(sender) is not { } row)
            {
                return;
            }

            if (_settings.PartyMode)
            {
                StatusText.Text = "Party mode: queue editing is locked";
                return;
            }

            List<LibraryTrack> songs = TracksForMenu(row);

            if (songs.Count == 0)
            {
                return;
            }

            bool idle = _currentIndex < 0 || _currentIndex >= _tracks.Count;

            EnqueueTracks(songs, playNext);

            string label = songs.Count == 1 ? row.Title : row.Title + " (" + songs.Count + " tracks)";

            StatusText.Text = !playNext
                ? "Queued " + label
                : idle
                    ? "Playing " + label
                    : "Playing next: " + label;
        }

        /// <summary>
        /// Inserts tracks into the queue and returns the index the first one landed on. With
        /// nothing playing, "Play next" starts the queue there; otherwise the next track is
        /// handed to the engine again so the new order still plays gapless.
        /// </summary>
        private int EnqueueTracks(List<LibraryTrack> songs, bool playNext)
        {
            bool idle = _currentIndex < 0 || _currentIndex >= _tracks.Count;
            int first = playNext && !idle ? _currentIndex + 1 : _tracks.Count;
            int at = first;

            if (_queuedIndex >= 0)
            {
                _native?.DropQueued();
                _queuedIndex = -1;
            }

            foreach (LibraryTrack song in songs)
            {
                _tracks.Insert(at++, song.CloneForPlaylist());
            }

            UpdatePlaylistCount();
            PlaylistList.ScrollIntoView(_tracks[first]);

            if (playNext && idle)
            {
                PlayIndex(first);
            }
            else if (!idle)
            {
                QueueContinuation();
            }

            return first;
        }

        // ---------- queue order ----------

        private void MoveQueueUp_Click(object sender, RoutedEventArgs e) => MoveQueueSelection(-1);

        private void MoveQueueDown_Click(object sender, RoutedEventArgs e) => MoveQueueSelection(1);

        /// <summary>Moves the selected queue row one place and keeps playback on the same track.</summary>
        private void MoveQueueSelection(int delta) =>
            MoveQueueRowTo(PlaylistList.SelectedIndex, PlaylistList.SelectedIndex + delta);

        /// <summary>
        /// Moves the row at <paramref name="index"/> to <paramref name="target"/>, however far
        /// away, and keeps playback on the same track.
        /// </summary>
        private void MoveQueueRowTo(int index, int target)
        {
            if (_settings.PartyMode)
            {
                StatusText.Text = "Party mode: queue editing is locked";
                return;
            }

            if (index == target || index < 0 || index >= _tracks.Count
                || target < 0 || target >= _tracks.Count)
            {
                return;
            }

            if (_queuedIndex >= 0)
            {
                _native?.DropQueued();
                _queuedIndex = -1;
            }

            Track item = _tracks[index];
            _tracks.RemoveAt(index);
            _tracks.Insert(target, item);

            if (_currentIndex == index)
            {
                _currentIndex = target;
            }
            else if (index < _currentIndex && target >= _currentIndex)
            {
                _currentIndex--;
            }
            else if (index > _currentIndex && target <= _currentIndex)
            {
                _currentIndex++;
            }

            PlaylistList.SelectedIndex = target;
            PlaylistList.ScrollIntoView(item);
            QueueContinuation();
        }

        /// <summary>Every track the current view stands for, with group rows expanded.</summary>
        private List<LibraryTrack> VisibleTracks()
        {
            var tracks = new List<LibraryTrack>();

            foreach (LibraryRow row in _rows)
            {
                if (row.Track is not null)
                {
                    tracks.Add(row.Track);
                }
                else if (row.IsGroup)
                {
                    tracks.AddRange(TracksInGroup(row.GroupKey));
                }
            }

            return tracks;
        }

        private List<LibraryTrack> TracksInGroup(string key)
        {
            IEnumerable<LibraryTrack> source = _library.Where(MatchesCollection).Where(MatchesSearch);

            return _section switch
            {
                LibSection.Artists => source.Where(track => AlbumGrouping.ArtistMatches(track, key)).ToList(),
                LibSection.Albums => AlbumViewTracks(source.Where(track => Same(track.AlbumKey, key))),
                LibSection.Genres => source.Where(track => AlbumGrouping.GenreMatches(track, key)).ToList(),
                _ => new List<LibraryTrack>()
            };
        }

        /// <summary>The tracks of an album group in the order the open album table shows them.</summary>
        private List<LibraryTrack> AlbumViewTracks(IEnumerable<LibraryTrack> tracks)
        {
            List<LibraryTrack> list = tracks.ToList();

            if (!string.Equals(_sortColumn, "Title", StringComparison.Ordinal))
            {
                return list;
            }

            IEnumerable<LibraryTrack> ordered = AlbumTrackOrder(list);
            return (_sortAscending ? ordered : ordered.Reverse()).ToList();
        }

        private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
        {
            ListBox active = GridList.Visibility == Visibility.Visible ? GridList : LibraryList;

            List<LibraryRow> targets = active.SelectedItems
                .OfType<LibraryRow>()
                .Where(row => row.Track is not null)
                .ToList();

            List<LibraryTrack> songs = targets.Count > 0
                ? targets.Select(row => row.Track!).ToList()
                : VisibleTracks();

            if (songs.Count == 0)
            {
                return;
            }

            int added = AddToPlaylist(songs);
            StatusText.Text = added == 0
                ? "Already in the playlist"
                : "Added " + added + " to playlist";
        }

        /// <summary>Appends tracks that are not already listed and returns how many were new.</summary>
        private int AddToPlaylist(IEnumerable<LibraryTrack> songs)
        {
            var existing = new HashSet<string>(_tracks.Select(track => track.Path), StringComparer.OrdinalIgnoreCase);
            int added = 0;

            foreach (LibraryTrack song in songs)
            {
                if (!existing.Add(song.Path))
                {
                    continue;
                }

                _tracks.Add(song.CloneForPlaylist());
                added++;
            }

            UpdatePlaylistCount();
            return added;
        }

        /// <summary>Replaces the playlist with everything the current view lists and plays from <paramref name="path"/>.</summary>
        private void PlayRowsStartingAt(string path)
        {
            PlayTrackList(VisibleTracks(), path);
        }

        private void PlayTrackList(List<LibraryTrack> songs, string? startPath)
        {
            if (songs.Count == 0)
            {
                return;
            }

            _tracks.Clear();
            foreach (LibraryTrack song in songs)
            {
                _tracks.Add(song.CloneForPlaylist());
            }

            UpdatePlaylistCount();

            int index = startPath is null
                ? 0
                : songs.FindIndex(song => Same(song.Path, startPath));

            PlayIndex(index < 0 ? 0 : index);
        }

        // ==================== rip / burn / sync ====================

        private void ShowDevicePanel(LibSection section)
        {
            List<DriveInfo> optical = DriveInfo.GetDrives()
                .Where(drive => drive.DriveType == DriveType.CDRom)
                .ToList();

            List<DriveInfo> removable = DriveInfo.GetDrives()
                .Where(drive => drive.DriveType == DriveType.Removable)
                .ToList();

            switch (section)
            {
                case LibSection.Rip:
                    DeviceTitle.Text = Loc.T("Rip a CD");
                    DeviceBody.Text = Loc.T(
                        "Ripping needs the disc session and encoder that live in the full-mode player. " +
                        "The embedded playback engine does not expose a rip interface, so this build hands " +
                        "the job to Windows Media Player Legacy instead of pretending to do it.");
                    DeviceList.ItemsSource = optical.Count == 0
                        ? new[] { Loc.T("No optical drive detected on this machine.") }
                        : optical.Select(DescribeDrive).ToArray();
                    break;

                case LibSection.Burn:
                    DeviceTitle.Text = Loc.T("Burn a disc");
                    DeviceBody.Text = Loc.T(
                        "Burning is a full-mode operation in the WMP engine. This build lists the optical " +
                        "drives it can see and hands the burn to Windows Media Player Legacy.");
                    DeviceList.ItemsSource = optical.Count == 0
                        ? new[] { Loc.T("No optical drive detected on this machine.") }
                        : optical.Select(DescribeDrive).ToArray();
                    break;

                default:
                    DeviceTitle.Text = Loc.T("Sync to a device");
                    DeviceBody.Text = Loc.T(
                        "Device sync uses the WMP portable-device stack, which is only available in full mode. " +
                        "Removable drives visible to this app are listed below.");
                    DeviceList.ItemsSource = removable.Count == 0
                        ? new[] { Loc.T("No removable drives detected on this machine.") }
                        : removable.Select(DescribeDrive).ToArray();
                    break;
            }
        }

        /// <summary>
        /// The panel text is written in code, so the window walker leaves it alone; a language
        /// change has to rebuild the visible section by hand.
        /// </summary>
        private void RefreshDevicePanelLanguage()
        {
            if (DevicePanel.Visibility == Visibility.Visible)
            {
                ShowDevicePanel(_section);
            }
        }

        private static string DescribeDrive(DriveInfo drive)
        {
            try
            {
                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? Loc.T("Removable") : drive.VolumeLabel;
                string media = drive.IsReady ? Loc.T("ready") : Loc.T("no media");
                return drive.Name + "   " + label + "   (" + media + ")";
            }
            catch (Exception)
            {
                return drive.Name;
            }
        }

        private void DeviceOpenPlayer_Click(object sender, RoutedEventArgs e) => OpenFullPlayer();

        /// <summary>
        /// <c>--devicetest</c>: picks Rip, Burn and Sync from the sidebar the way a click does
        /// and checks that each section actually puts its panel in front of the user. The panel
        /// living inside the collapsed library content looked like an empty section, so what is
        /// measured here is what is on screen, not the code that fills it.
        /// </summary>
        private void RunDeviceTest(string reportPath)
        {
            PlayerSurface.Visibility = Visibility.Collapsed;
            LibrarySurface.Visibility = Visibility.Visible;
            UpdateNavPills();

            LibSection[] sections = { LibSection.Rip, LibSection.Burn, LibSection.Sync };
            var report = new StringBuilder();
            bool pass = true;
            int step = 0;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };

            timer.Tick += (_, _) =>
            {
                LibSection section = sections[step / 2];

                // Even steps select the section, odd steps measure the layout it produced.
                if (step % 2 == 0)
                {
                    NavEntry? entry = NavList.Items.OfType<NavEntry>()
                        .FirstOrDefault(item => item.Section == section);

                    if (entry is null)
                    {
                        report.AppendLine("section=" + section + " navEntry=MISSING => FAILED");
                        pass = false;
                    }
                    else
                    {
                        NavList.SelectedItem = entry;
                        ApplySection(section);
                    }

                    UpdateLayout();
                    step++;
                    return;
                }

                bool shown = DevicePanel.Visibility == Visibility.Visible
                             && DevicePanel.IsVisible
                             && DevicePanel.ActualWidth > 1
                             && DevicePanel.ActualHeight > 1;

                bool titled = DeviceTitle.Text.Trim().Length > 0;
                bool explained = DeviceBody.Text.Trim().Length > 40;
                int items = DeviceList.Items.Count;
                bool contentHidden = !LibraryContent.IsVisible;
                bool ok = shown && titled && explained && items > 0 && contentHidden;

                pass &= ok;

                RenderLibrarySurface(Path.ChangeExtension(reportPath, "." + section + ".png"));

                report.AppendLine("section=" + section
                    + " panel=" + (shown ? "shown" : "HIDDEN")
                    + " isVisible=" + DevicePanel.IsVisible
                    + " width=" + (int)DevicePanel.ActualWidth
                    + " height=" + (int)DevicePanel.ActualHeight
                    + " title=\"" + DeviceTitle.Text + "\""
                    + " bodyChars=" + DeviceBody.Text.Length
                    + " items=" + items
                    + " first=\"" + (items > 0 ? DeviceList.Items[0] : string.Empty) + "\""
                    + " libraryContent=" + (LibraryContent.IsVisible ? "SHOWN" : "hidden")
                    + " => " + (ok ? "ok" : "FAILED"));

                step++;

                if (step < sections.Length * 2)
                {
                    return;
                }

                timer.Stop();

                report.AppendLine("sections=" + sections.Length);
                report.AppendLine("verdict=" + (pass ? "PASS" : "FAILED"));
                SaveReport(reportPath, report);
                Application.Current.Shutdown(pass ? 0 : 1);
            };

            timer.Start();
        }

        // ==================== diagnostics ====================

        /// <summary>Whether the library header for this column tag is on show.</summary>
        private static bool HeaderShown(IEnumerable<Button> headers, string tag) =>
            headers.Any(button => button.Visibility == Visibility.Visible
                                  && string.Equals(button.Tag as string, tag, StringComparison.Ordinal));

        /// <summary>
        /// The folder a library or reel diagnostic indexes when the profile has no folders
        /// yet: the first <c>--roots</c> entry when one is given, so a test can point at a
        /// scratch folder, else the owner's Music folder.
        /// </summary>
        private static string DiagnosticSeedFolder
        {
            get
            {
                // --roots separates folders with '|', the same way the tag dump reads it.
                string first = SplitRoots(App.DiagnosticRoots ?? string.Empty).FirstOrDefault()
                               ?? string.Empty;

                return first.Length > 0
                    ? first
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            }
        }

        /// <summary>
        /// <c>--library-ui</c>: opens the Library view and waits for indexing to finish, proving
        /// the real UI path (nav, grouping, scan timer) works without clicking anything.
        /// </summary>
        private void RunLibraryUiCheck(string path, bool rebuild)
        {
            // The app no longer defaults to Music, so give the harness a root to measure.
            LibraryCache seeded = LibraryStore.Load();

            if (seeded.Folders.Count == 0)
            {
                // Seeded in memory: this diagnostic must not write library.json.
                LibraryStore.Seed(new[] { DiagnosticSeedFolder });
            }

            ShowLibrary();

            if (rebuild)
            {
                RebuildLibrary();
            }

            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

            timer.Tick += (_, _) =>
            {
                bool finished = _scanQueue is null;
                bool timedOut = (DateTime.UtcNow - started).TotalSeconds > 240;

                if (!finished && !timedOut)
                {
                    return;
                }

                timer.Stop();

                var report = new StringBuilder();
                report.AppendLine("trackCount=" + _library.Count);
                report.AppendLine("visibleRows=" + _rows.Count);
                report.AppendLine("rowsWithArt=" + _rows.Count(row => row.Art is not null));
                report.AppendLine("artists=" + AlbumGrouping.CountArtists(_library));
                report.AppendLine("albums=" + _library.Select(t => t.AlbumKey).Distinct().Count());
                report.AppendLine("albumsWithArt=" + _library.GroupBy(t => t.AlbumKey)
                    .Count(group => Artwork.Find(group.First().Path) is not null));
                report.AppendLine("unknownArtist=" + _library.Count(t => string.IsNullOrWhiteSpace(t.Artist)));
                report.AppendLine("unknownAlbum=" + _library.Count(t => string.IsNullOrWhiteSpace(t.Album)));
                report.AppendLine("genres=" + AlbumGrouping.CountGenres(_library));
                report.AppendLine("parentalRated=" + _library.Count(t => t.ParentalRating.Length > 0)
                    + " explicit=" + _library.Count(t => t.ParentalRating == "Explicit")
                    + " clean=" + _library.Count(t => t.ParentalRating == "Clean"));
                report.AppendLine("mojibake=" + _library.Count(track =>
                    new[] { track.Title, track.Artist, track.Album, track.Genre }.Any(text =>
                        text.IndexOf('\u00C3') >= 0 || text.IndexOf('\u00C2') >= 0)));
                report.AppendLine("scan=" + (finished ? "finished" : "timeout"));
                report.AppendLine("elapsedMs=" + (int)(DateTime.UtcNow - started).TotalMilliseconds);
                report.AppendLine("cacheFile=" + LibraryStore.CacheFile);
                report.AppendLine("backupError=" + (LibraryStore.LastBackupError.Length > 0
                    ? LibraryStore.LastBackupError : "none"));
                report.AppendLine("quarantined=" + (LibraryStore.LastQuarantinePath.Length > 0
                    ? LibraryStore.LastQuarantinePath : "none"));
                report.AppendLine("quarantineError=" + (LibraryStore.LastQuarantineError.Length > 0
                    ? LibraryStore.LastQuarantineError : "none"));
                report.AppendLine("saveBlocked=" + (LibraryStore.SaveBlocked ? "yes" : "no"));
                report.AppendLine("rebuilt=" + rebuild);
                report.AppendLine("folders=" + _libraryFolders.Count);
                report.AppendLine("totalsLabel=" + LibraryAlbumCount.Text + " | " + LibraryTrackCount.Text
                    + " | " + LibrarySizeText.Text + " shown=" + LibraryTotalsRow.Visibility);

                foreach (LibraryFolderInfo folder in DescribeLibraryFolders().Take(4))
                {
                    report.AppendLine("folder=" + folder.Path + " tracks=" + folder.Tracks);
                }

                report.AppendLine("stage=numbers");
                SaveReport(path, report);

                // Album-level Play, i.e. what the row context menu does: no drilling in first.
                _section = LibSection.Albums;
                ClearDrill();
                UpdateBreadcrumb();
                RefreshLibraryView();

                LibraryRow? album = _rows.FirstOrDefault(row => row.IsGroup && row.TileArt is not null)
                                    ?? _rows.FirstOrDefault(row => row.IsGroup);
                report.AppendLine("albumRows=" + _rows.Count);
                report.AppendLine("viewSwitch=" + (ViewSwitch.Visibility == Visibility.Visible) +
                                  " details=" + (DetailsToggle.IsChecked == true) +
                                  " tilesToggle=" + (TilesToggle.IsChecked == true));
                report.AppendLine("gridVisible=" + (GridList.Visibility == Visibility.Visible) +
                                  " tiles=" + GridList.Items.Count +
                                  " headerHidden=" + (ColumnHeaderRow.Height.Value == 0));
                report.AppendLine("artInFirst40Tiles=" + _rows.Take(40).Count(row => row.TileArt is not null));
                report.AppendLine("tile0=" + (album?.Title ?? string.Empty) +
                                  " art=" + (album?.TileArt is not null) +
                                  " caption=" + (album?.TileCaption ?? string.Empty));
                report.AppendLine("firstAlbum=" + (album?.Title ?? string.Empty) +
                                  " / " + (album?.Secondary ?? string.Empty));
                report.AppendLine("firstAlbumTracks=" +
                                  (album is null ? 0 : TracksInGroup(album.GroupKey).Count));
                report.AppendLine("albumOrder=" + string.Join("  |  ", _rows
                    .Where(row => row.IsGroup)
                    .Take(40)
                    .Select(row => row.Secondary + " - " + row.Title)));

                // The two statistics nodes: newest first, and most played first.
                NavigateToSection(LibSection.Recent);
                long newest = _rows.Count > 0 ? _rows[0].Track?.AddedTicks ?? 0 : 0;
                long next = _rows.Count > 1 ? _rows[1].Track?.AddedTicks ?? 0 : 0;
                report.AppendLine("recentRows=" + _rows.Count +
                                  " newestFirst=" + (_rows.Count < 2 || newest >= next) +
                                  " section='" + SectionName(_section) + "'");

                NavigateToSection(LibSection.MostPlayed);
                int topPlays = _rows.Count > 0 ? TrackStatsStore.Get(_rows[0].Track!.Path).Plays : 0;
                report.AppendLine("mostPlayedRows=" + _rows.Count +
                                  " topPlays=" + topPlays +
                                  " section='" + SectionName(_section) + "'");

                NavigateToSection(LibSection.Albums);

                // Row menu path lookup and per-file stats, without opening Explorer.
                List<LibraryTrack> albumTracks = album is null
                    ? new List<LibraryTrack>()
                    : TracksInGroup(album.GroupKey);
                List<string> albumFolders = DistinctFolders(albumTracks);
                string statsProbe = albumTracks.Count == 0 ? string.Empty : albumTracks[0].Path;

                TrackStatsStore.SetRating(statsProbe, 4);
                TrackStatsStore.CountPlay(statsProbe);
                TrackStat probeStat = TrackStatsStore.Get(statsProbe);

                report.AppendLine("stats=rating " + probeStat.Rating +
                                  " plays " + probeStat.Plays +
                                  " stars='" + TrackStatsStore.Stars(probeStat.Rating) + "'" +
                                  " saved=" + File.Exists(TrackStatsStore.StatsFile) +
                                  " file=" + Path.GetFileName(TrackStatsStore.StatsFile));

                TrackStatsStore.Forget(statsProbe);

                report.AppendLine("rowPaths=folders " + albumFolders.Count +
                                  " openable=" + (albumFolders.Count > 0 && Directory.Exists(albumFolders[0])) +
                                  " folder='" + (albumFolders.Count == 0 ? string.Empty : albumFolders[0]) + "'" +
                                  " clipboard=" + ClipboardWorks());

                // Drill into an album and walk back out through the new navigation.
                if (album is not null)
                {
                    SetDrill(album.GroupKey, album.Title);
                    report.AppendLine("drilledSongs=" + _rows.Count +
                                      " drilled=" + (_drillKey is not null) +
                                      " backVisible=" + (BackBtn.Visibility == Visibility.Visible) +
                                      " crumbs=" + BreadcrumbBar.Children.Count);

                    // The open album must show its own cover beside the rows, not just thumbnails.
                    int coverWidth = AlbumCoverImage.Source is BitmapSource shot ? shot.PixelWidth : 0;
                    bool coverOk = AlbumCoverPanel.Visibility == Visibility.Visible
                                   && coverWidth >= 150
                                   && AlbumCoverTitle.Text.Length > 0
                                   && AlbumCoverMeta.Text.Contains("tracks", StringComparison.Ordinal);

                    report.AppendLine("albumCover=" + (coverOk ? "PASS" : "FAILED") +
                                      " panel=" + (AlbumCoverPanel.Visibility == Visibility.Visible) +
                                      " image=" + coverWidth + "px" +
                                      " title='" + AlbumCoverTitle.Text + "'" +
                                      " artist='" + AlbumCoverArtist.Text + "'" +
                                      " meta='" + AlbumCoverMeta.Text + "'");

                    // The WMP album table: every column present, with the file facts filled in
                    // on a real row, and the header wired to follow the horizontal scroll.
                    var headerButtons = ColumnHeaderGrid.Children.OfType<Button>().ToList();
                    string headers = string.Join(" | ", headerButtons
                        .Select(button => button.Content?.ToString() ?? string.Empty));
                    string visibleHeaders = string.Join(" | ", headerButtons
                        .Where(button => button.Visibility == Visibility.Visible)
                        .Select(button => button.Content?.ToString() ?? string.Empty));
                    string hiddenHeaders = string.Join(" | ", headerButtons
                        .Where(button => button.Visibility != Visibility.Visible)
                        .Select(button => button.Content?.ToString() ?? string.Empty));

                    LibraryRow? firstSong = _rows.FirstOrDefault(row => row.Track is not null);

                    bool columnsOk = visibleHeaders.Contains("Title", StringComparison.Ordinal)
                                     && visibleHeaders.Contains("Length", StringComparison.Ordinal)
                                     && visibleHeaders.Contains("Size", StringComparison.Ordinal)
                                     && visibleHeaders.Contains("Type", StringComparison.Ordinal)
                                     && visibleHeaders.Contains("Bit rate", StringComparison.Ordinal)
                                     && ScrollViewer.GetHorizontalScrollBarVisibility(LibraryList)
                                         == ScrollBarVisibility.Auto;

                    // Auto-hide: a column is on show exactly when some row in this view has
                    // a value for it, and the table width is the sum of what is left.
                    bool composerShown = visibleHeaders.Contains("Composer", StringComparison.Ordinal);
                    bool parentalShown = visibleHeaders.Contains("Parental rating", StringComparison.Ordinal);
                    bool anyComposer = _rows.Any(row => row.Composer.Length > 0);
                    bool anyParental = _rows.Any(row => row.ParentalRating.Length > 0);
                    bool widthsOk = Math.Abs(ColumnHeaderGrid.Width - LibraryColumns.Current.TotalWidth) < 0.5;
                    bool anySampleRate = _rows.Any(row => row.SampleRateText.Length > 0);
                    bool anyBits = _rows.Any(row => row.BitsText.Length > 0);
                    bool anyChannels = _rows.Any(row => row.ChannelsText.Length > 0);
                    // Read by Tag, not by caption: the headers are translated to the chosen
                    // interface language, so their text is no stable identifier.
                    bool rateShown = HeaderShown(headerButtons, "SampleRate");
                    bool bitsShown = HeaderShown(headerButtons, "Bits");
                    bool channelsShown = HeaderShown(headerButtons, "Channels");
                    bool autoHideOk = composerShown == anyComposer
                                      && parentalShown == anyParental
                                      && rateShown == anySampleRate
                                      && bitsShown == anyBits
                                      && channelsShown == anyChannels
                                      && widthsOk;
                    bool rowFactsOk = firstSong is not null
                                      && firstSong.Number.Length > 0
                                      && firstSong.SizeText.Length > 0
                                      && firstSong.TypeText.Length > 0
                                      && firstSong.BitRateText.Length > 0;
                    bool albumFactsOk = AlbumCoverGenre.Visibility == Visibility.Visible
                                        && AlbumCoverGenre.Text.Length > 0
                                        && AlbumCoverYear.Visibility == Visibility.Visible
                                        && AlbumCoverYear.Text.Length > 0;

                    report.AppendLine("albumColumns=" + (columnsOk && rowFactsOk ? "PASS" : "FAILED") +
                                      " headers='" + headers + "'" +
                                      " row='" + (firstSong?.Number ?? "?") + " | " +
                                      (firstSong?.SizeText ?? string.Empty) + " | " +
                                      (firstSong?.TypeText ?? string.Empty) + " | " +
                                      (firstSong?.BitRateText ?? string.Empty) + " | " +
                                      (firstSong?.Composer ?? string.Empty) + " | " +
                                      (firstSong?.ParentalRating ?? string.Empty) + "'" +
                                      " horizontalScroll=" +
                                      ScrollViewer.GetHorizontalScrollBarVisibility(LibraryList));

                    // The three technical columns: shown exactly when the files carry them,
                    // and printing the same words the status bar uses for the same track.
                    LibraryRow? audioRow = _rows.FirstOrDefault(row => row.Track is not null
                        && row.SampleRateText.Length > 0);
                    bool audioText = audioRow is not null
                                     && audioRow.SampleRateText == AudioFormat.DescribeRate(audioRow.Track!.SampleRate)
                                     && (audioRow.Track.Channels <= 0
                                         || audioRow.ChannelsText == AudioFormat.DescribeChannels(audioRow.Track.Channels))
                                     && (audioRow.Track.BitsPerSample <= 0
                                         || audioRow.BitsText == AudioFormat.DescribeBits(audioRow.Track.BitsPerSample));
                    bool audioColumnsOk = audioText
                                          && rateShown == anySampleRate
                                          && bitsShown == anyBits
                                          && channelsShown == anyChannels;
                    report.AppendLine("audioColumns=" + (audioColumnsOk ? "PASS" : "FAILED") +
                                      " visible=" + rateShown + "/" + bitsShown + "/" + channelsShown +
                                      " any=" + anySampleRate + "/" + anyBits + "/" + anyChannels +
                                      " sample='" + (audioRow?.Title ?? string.Empty) + "'" +
                                      " rate='" + (audioRow?.SampleRateText ?? string.Empty) + "'" +
                                      " bits='" + (audioRow?.BitsText ?? string.Empty) + "'" +
                                      " channels='" + (audioRow?.ChannelsText ?? string.Empty) + "'");
                    report.AppendLine("albumFacts=" + (albumFactsOk ? "PASS" : "FAILED") +
                                      " genre='" + AlbumCoverGenre.Text + "'" +
                                      " year='" + AlbumCoverYear.Text + "'");
                    report.AppendLine("columnsAutoHide=" + (autoHideOk ? "PASS" : "FAILED") +
                                      " visible='" + visibleHeaders + "'" +
                                      " hidden='" + hiddenHeaders + "'" +
                                      " width=" + ColumnHeaderGrid.Width.ToString("0", CultureInfo.InvariantCulture) +
                                      "/" + LibraryColumns.Current.TotalWidth.ToString("0", CultureInfo.InvariantCulture) +
                                      " anyComposer=" + anyComposer +
                                      " anyParental=" + anyParental +
                                      " anySampleRate=" + anySampleRate +
                                      " anyBits=" + anyBits +
                                      " anyChannels=" + anyChannels);

                    // Column resizing: every header edge carries a drag grip, and dragging it
                    // widens or narrows that column in the header and in every row at once.
                    var grips = ColumnHeaderGrid.Children.OfType<Thumb>()
                        .Where(grip => grip.Tag is string)
                        .ToDictionary(grip => (string)grip.Tag, grip => grip, StringComparer.Ordinal);
                    int taggedHeaders = headerButtons.Count(button => button.Tag is string);
                    bool gripsOk = taggedHeaders > 0 && grips.Count == taggedHeaders;

                    Thumb? titleGrip = grips.TryGetValue("Title", out Thumb? foundTitle) ? foundTitle : null;
                    Thumb? lengthGrip = grips.TryGetValue("Length", out Thumb? foundLength) ? foundLength : null;

                    double titleDefault = LibraryColumns.Current.WidthValue("Title");
                    double lengthDefault = LibraryColumns.Current.WidthValue("Length");
                    bool lengthShown = LibraryColumns.Current.IsVisible("Length");

                    double titleWide = 0, titleNarrow = 0, titleFloor = 0, titleRowWide = 0, titleRowNarrow = 0;
                    double lengthWide = 0, lengthRowWide = 0;
                    int headerColumnCount = ColumnHeaderGrid.ColumnDefinitions.Count;

                    if (titleGrip is not null)
                    {
                        titleGrip.RaiseEvent(new DragDeltaEventArgs(80, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                        UpdateLayout();
                        LibraryList.UpdateLayout();
                        titleWide = LibraryColumns.Current.WidthValue("Title");
                        Grid? wideRow = LibraryList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem wideItem
                            ? FindRowGrid(wideItem, headerColumnCount) : null;
                        titleRowWide = wideRow is null ? -1 : wideRow.ColumnDefinitions[2].ActualWidth;
                        RenderLibrarySurface(Path.ChangeExtension(path, ".resized.png"));

                        titleGrip.RaiseEvent(new DragDeltaEventArgs(-120, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                        UpdateLayout();
                        LibraryList.UpdateLayout();
                        titleNarrow = LibraryColumns.Current.WidthValue("Title");
                        Grid? narrowRow = LibraryList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem narrowItem
                            ? FindRowGrid(narrowItem, headerColumnCount) : null;
                        titleRowNarrow = narrowRow is null ? -1 : narrowRow.ColumnDefinitions[2].ActualWidth;

                        titleGrip.RaiseEvent(new DragDeltaEventArgs(-1000, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                        UpdateLayout();
                        titleFloor = LibraryColumns.Current.WidthValue("Title");

                        LibraryColumns.Current.SetWidth("Title", titleDefault);
                        UpdateLayout();
                    }

                    if (lengthGrip is not null && lengthShown)
                    {
                        lengthGrip.RaiseEvent(new DragDeltaEventArgs(30, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                        UpdateLayout();
                        LibraryList.UpdateLayout();
                        lengthWide = LibraryColumns.Current.WidthValue("Length");
                        Grid? lengthRow = LibraryList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem lengthItem
                            ? FindRowGrid(lengthItem, headerColumnCount) : null;
                        lengthRowWide = lengthRow is null ? -1 : lengthRow.ColumnDefinitions[3].ActualWidth;

                        LibraryColumns.Current.SetWidth("Length", lengthDefault);
                        UpdateLayout();
                    }

                    bool titleResizeOk = titleGrip is not null
                        && Math.Abs(titleWide - (titleDefault + 80)) < 0.5
                        && Math.Abs(titleRowWide - titleWide) < 0.5
                        && Math.Abs(titleNarrow - (titleDefault - 40)) < 0.5
                        && Math.Abs(titleRowNarrow - titleNarrow) < 0.5
                        && Math.Abs(titleFloor - 80) < 0.5;
                    bool lengthResizeOk = lengthGrip is not null && lengthShown
                        && Math.Abs(lengthWide - (lengthDefault + 30)) < 0.5
                        && Math.Abs(lengthRowWide - lengthWide) < 0.5;
                    bool widthRestoredOk = Math.Abs(LibraryColumns.Current.WidthValue("Title") - titleDefault) < 0.5
                        && Math.Abs(ColumnHeaderGrid.Width - LibraryColumns.Current.TotalWidth) < 0.5;
                    bool resizeOk = gripsOk && titleResizeOk && lengthResizeOk && widthRestoredOk;

                    report.AppendLine("columnResize=" + (resizeOk ? "PASS" : "FAILED") +
                                      " grips=" + grips.Count + "/" + taggedHeaders +
                                      " title=" + titleDefault.ToString("0", CultureInfo.InvariantCulture) +
                                      "->" + titleWide.ToString("0", CultureInfo.InvariantCulture) +
                                      "->" + titleNarrow.ToString("0", CultureInfo.InvariantCulture) +
                                      "->" + titleFloor.ToString("0", CultureInfo.InvariantCulture) +
                                      " rowWide=" + titleRowWide.ToString("0", CultureInfo.InvariantCulture) +
                                      " rowNarrow=" + titleRowNarrow.ToString("0", CultureInfo.InvariantCulture) +
                                      " length=" + lengthDefault.ToString("0", CultureInfo.InvariantCulture) +
                                      "->" + lengthWide.ToString("0", CultureInfo.InvariantCulture) +
                                      " rowLength=" + lengthRowWide.ToString("0", CultureInfo.InvariantCulture) +
                                      " restored=" + widthRestoredOk);

                    RenderLibrarySurface(System.IO.Path.ChangeExtension(path, ".album.png"));

                    GoBack();
                    report.AppendLine("albumCoverAfterBack=" +
                                      (AlbumCoverPanel.Visibility == Visibility.Collapsed));

                    report.AppendLine("afterBackRows=" + _rows.Count +
                                      " drilled=" + (_drillKey is not null) +
                                      " backVisible=" + (BackBtn.Visibility == Visibility.Visible) +
                                      " allGroups=" + _rows.All(row => row.IsGroup));

                    NavigateToSection(LibSection.Songs);
                    report.AppendLine("libraryCrumb=" + (_section == LibSection.Songs) +
                                      " crumbs=" + BreadcrumbBar.Children.Count);

                    // The table only shows what the file carries: a row built for a track
                    // that has a composer must display exactly that value, not a placeholder.
                    LibraryRow? composerRow = _rows.FirstOrDefault(row =>
                        row.Track is not null && row.Composer.Length > 0);

                    bool composerColumn = headerButtons.Any(button =>
                        button.Visibility == Visibility.Visible
                        && string.Equals(button.Content?.ToString(), "Composer", StringComparison.Ordinal));

                    report.AppendLine("metadataShown=" + (composerRow is null
                        ? "SKIPPED no track carries a composer"
                        : composerRow.Composer == composerRow.Track!.Composer && composerColumn
                            ? "PASS"
                            : "FAILED") +
                        " sample='" + (composerRow?.Title ?? string.Empty) + "'" +
                        " composer='" + (composerRow?.Composer ?? string.Empty) + "'" +
                        " size='" + (composerRow?.SizeText ?? string.Empty) + "'" +
                        " type='" + (composerRow?.TypeText ?? string.Empty) + "'" +
                        " bitRate='" + (composerRow?.BitRateText ?? string.Empty) + "'");

                    NavigateToSection(LibSection.Albums);
                }

                // Artists: one card per performer, with the tag variants and the "A, B & C"
                // line-ups merged, and a drill-down that opens the songs credited to it.
                _section = LibSection.Artists;
                ClearDrill();
                UpdateBreadcrumb();
                RefreshLibraryView();

                LibraryRow? artistCard = _rows.FirstOrDefault(row =>
                    string.Equals(row.Title, "Marcos Witt", StringComparison.Ordinal));

                report.AppendLine("artistRows=" + _rows.Count +
                                  " allGroups=" + _rows.All(row => row.IsGroup) +
                                  " marcosWitt='" + (artistCard?.Meta ?? string.Empty) + "'" +
                                  " luisEnrique='" + (_rows
                                      .FirstOrDefault(row => AlbumGrouping.ArtistKey(row.Title)
                                          == AlbumGrouping.ArtistKey("Luis Enrique Espinosa"))?.Meta ?? string.Empty) +
                                  "' shouty=" + _rows.Count(row => row.Title.Length > 1
                                      && row.Title == row.Title.ToUpperInvariant() && row.Title.Any(char.IsLetter)) +
                                  " lineUps=" + _rows.Count(row => row.Title.Contains(',') || row.Title.Contains('&')));

                if (artistCard is not null)
                {
                    SetDrill(artistCard.GroupKey, artistCard.Title);
                    report.AppendLine("artistDrillSongs=" + _rows.Count +
                                      " drilled=" + (_drillKey is not null) +
                                      " label='" + _drillLabel + "'");

                    GoBack();
                    report.AppendLine("artistBackRows=" + _rows.Count +
                                      " allGroups=" + _rows.All(row => row.IsGroup));
                }

                // Genres: the same merge of "Gospel" / "GOSPEL" and of "A, B" genre lists.
                _section = LibSection.Genres;
                ClearDrill();
                UpdateBreadcrumb();
                RefreshLibraryView();

                LibraryRow? genreCard = _rows.FirstOrDefault(row =>
                    AlbumGrouping.NameKey(row.Title) == AlbumGrouping.NameKey("Gospel"));

                report.AppendLine("genreRows=" + _rows.Count +
                                  " allGroups=" + _rows.All(row => row.IsGroup) +
                                  " gospel='" + (genreCard?.Meta ?? string.Empty) + "'" +
                                  " shouty=" + _rows.Count(row => row.Title.Length > 1
                                      && row.Title == row.Title.ToUpperInvariant() && row.Title.Any(char.IsLetter)));

                if (genreCard is not null)
                {
                    SetDrill(genreCard.GroupKey, genreCard.Title);
                    report.AppendLine("genreDrillSongs=" + _rows.Count +
                                      " drilled=" + (_drillKey is not null) +
                                      " label='" + _drillLabel + "'");

                    GoBack();
                    report.AppendLine("genreBackRows=" + _rows.Count +
                                      " allGroups=" + _rows.All(row => row.IsGroup));
                }

                // A search is its own navigation level: Back has to clear it.
                SearchBox.Text = album is null || album.Title.Length == 0
                    ? "a"
                    : album.Title.Split(' ')[0];
                report.AppendLine("searchTerm='" + _search + "'" +
                                  " searchRows=" + _rows.Count +
                                  " backVisible=" + (BackBtn.Visibility == Visibility.Visible) +
                                  " crumbs=" + BreadcrumbBar.Children.Count +
                                  " clearVisible=" + (SearchClear.Visibility == Visibility.Visible));

                GoBack();
                report.AppendLine("afterSearchBackRows=" + _rows.Count +
                                  " search='" + _search + "'" +
                                  " clearVisible=" + (SearchClear.Visibility == Visibility.Visible) +
                                  " crumbs=" + BreadcrumbBar.Children.Count);

                // Collections filter the whole library and clearing one restores every row.
                int allRows = _rows.Count;
                var probeCollection = new CollectionDef
                {
                    Name = "Probe",
                    Rules = { new CollectionRule { Field = "Title", Operator = "contains", Value = "a" } }
                };

                SetCollection(probeCollection);
                int filteredRows = _rows.Count;
                int collectionMatches = CountCollection(probeCollection);
                SetCollection(null);

                report.AppendLine("collectionFilter rows=" + filteredRows +
                                  " matches=" + collectionMatches +
                                  " restored=" + (_rows.Count == allRows) +
                                  " narrower=" + (filteredRows < allRows));

                // Folder control: a root can be added and removed without disturbing the rest.
                string probe = Path.Combine(Path.GetTempPath(), "WmpDark-folder-probe");
                Directory.CreateDirectory(probe);

                int beforeAdd = _libraryFolders.Count;
                int tracksBefore = _library.Count;

                bool added = AddLibraryFolder(probe);
                report.AppendLine("folderAdd=" + added +
                                  " listed=" + (_libraryFolders.Count == beforeAdd + 1));

                RemoveLibraryFolder(probe);
                report.AppendLine("folderRemove=" +
                                  (!_libraryFolders.Contains(probe, StringComparer.OrdinalIgnoreCase)) +
                                  " listed=" + (_libraryFolders.Count == beforeAdd) +
                                  " tracksKept=" + (_library.Count == tracksBefore));

                Directory.Delete(probe, true);

                RenderLibrarySurface(System.IO.Path.ChangeExtension(path, ".tiles.png"));
                report.AppendLine("stage=renderedTiles");
                SaveReport(path, report);

                DetailsToggle.IsChecked = true;
                report.AppendLine("switchDetails=grid:" + (GridList.Visibility == Visibility.Visible) +
                                  " list:" + (LibraryList.Visibility == Visibility.Visible) +
                                  " header:" + (ColumnHeaderRow.Height.Value > 0));
                RenderLibrarySurface(System.IO.Path.ChangeExtension(path, ".details.png"));

                TilesToggle.IsChecked = true;
                report.AppendLine("switchTiles=grid:" + (GridList.Visibility == Visibility.Visible) +
                                  " list:" + (LibraryList.Visibility == Visibility.Visible) +
                                  " header:" + (ColumnHeaderRow.Height.Value > 0));

                if (album is not null)
                {
                    PlayRow(album);
                }

                report.AppendLine("playlistTracks=" + _tracks.Count);
                report.AppendLine("stage=played");
                SaveReport(path, report);

                var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                settle.Tick += (_, _) =>
                {
                    settle.Stop();

                    report.AppendLine("playState=" + PlayerState);
                    report.AppendLine("playingTitle=" + NowTitle.Text);
                    report.AppendLine("nowArt=" + (NowArt.Source is null ? "none" : "set"));


                    report.AppendLine("stage=settled");
                    SaveReport(path, report);

                    // A column that disagrees with the track it describes, or a header edge
                    // that does not resize its column, is a failed check, so the gate can go
                    // red instead of only printing a line.
                    string finalText = report.ToString();
                    bool uiBroken = finalText.Contains("audioColumns=FAILED", StringComparison.Ordinal)
                                    || finalText.Contains("columnResize=FAILED", StringComparison.Ordinal);

                    Application.Current.Shutdown(uiBroken ? 1 : 0);
                };
                settle.Start();
            };

            timer.Start();
        }

        // ==================== reel recording ====================

        // The shelf is laid out at this width, which is the five-covers-across framing the
        // album view was tuned at; the frame is rasterised larger so the covers and titles
        // carry more detail than a 1080 recording can.
        private const int ReelLayoutWidth = 1080;
        private const int ReelWidth = 1440;
        private const int ReelHeight = 2560;

        /// <summary>
        /// <c>--reel &lt;file.mp4&gt; [--reel-view albums|artists|songs]</c>: lays the window out
        /// portrait, opens the chosen library wall and scrolls it from its first row to its
        /// last, encoding the frames with ffmpeg. Nothing is captured from the desktop, so no
        /// other window can appear in it.
        /// </summary>
        private void RunReel(string path, int seconds)
        {
            // A folder that refuses writes (Controlled Folder Access protects Videos,
            // Documents, Pictures, Music and Desktop) would fail the encode after the whole
            // wall had been rendered; settle the target first, exactly as the button does.
            path = ReelTarget(path, out string? moved);

            if (moved is not null)
            {
                SaveReelReport(moved + Environment.NewLine + "wanted=" + App.ReelPath);
            }

            // Same seeding as the diagnostics: a fresh profile still has somewhere to look.
            LibraryCache seeded = LibraryStore.Load();

            if (seeded.Folders.Count == 0)
            {
                // Seeded in memory: this diagnostic must not write library.json.
                LibraryStore.Seed(new[] { DiagnosticSeedFolder });
            }

            // The window is parked off-screen while it renders: only its library wall is read,
            // so nobody has to watch a 1080-wide player scroll by itself.
            WindowState = WindowState.Normal;
            ShowInTaskbar = false;
            MinWidth = 0;
            MinHeight = 0;
            Width = ReelLayoutWidth;
            Height = ReelHeight;
            Left = SystemParameters.VirtualScreenLeft - ReelLayoutWidth - 400;
            Top = SystemParameters.VirtualScreenTop - 400;

            // The playlist would take a third of a portrait frame; the albums are the subject.
            PlaylistPane.Visibility = Visibility.Collapsed;
            BodyRow.ColumnDefinitions[1].Width = new GridLength(0);

            ShowLibrary();

            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };

            timer.Tick += (_, _) =>
            {
                bool timedOut = (DateTime.UtcNow - started).TotalSeconds > 240;

                if ((_scanQueue is not null || _rows.Count == 0) && !timedOut)
                {
                    return;
                }

                timer.Stop();

                try
                {
                    RecordReel(path, seconds, App.ReelView);
                }
                catch (Exception ex)
                {
                    SaveReelReport("reel=FAILED" + Environment.NewLine + ex);

                    Application.Current.Shutdown();
                }
            };

            timer.Start();
        }

        /// <summary>Renders the chosen portrait library wall frame by frame and encodes it.</summary>
        private void RecordReel(string path, int seconds, ReelMode mode)
        {
            _section = mode switch
            {
                ReelMode.Artists => LibSection.Artists,
                ReelMode.Songs => LibSection.Songs,
                _ => LibSection.Albums
            };

            ClearDrill();
            UpdateBreadcrumb();

            // Covers are drawn at 150 px in the grid; the reel rasterises the wall at 1440,
            // so decode them large enough that no cover is ever enlarged on the way in.
            Artwork.TileWidth = 512;
            _tiles = true;

            if (mode == ReelMode.Songs)
            {
                // The song list virtualises by default; the strip has to hold every row for
                // the pan to travel over.
                VirtualizingPanel.SetIsVirtualizing(LibraryList, false);
                VirtualizingPanel.SetVirtualizationMode(LibraryList, VirtualizationMode.Standard);
                ScrollViewer.SetCanContentScroll(LibraryList, false);
            }

            RefreshLibraryView();
            UpdateLayout();
            PumpDispatcher();

            // The wall is panned, not the window: Windows clamps a window to the screen, and a
            // portrait frame has to come from a visual that is taller than any monitor.
            FrameworkElement wall = mode == ReelMode.Songs
                ? FindItemsPanel(LibraryList) ?? throw new InvalidOperationException(
                    "The song list has no items panel.")
                : FindWrapPanel(GridList) ?? throw new InvalidOperationException(
                    "The album grid has no wrapping panel.");

            // Laid out at its natural height the wall becomes one long strip to pan over: a
            // wrapping shelf already is that tall, a list only is once nothing clips it.
            double width = Math.Max(1, wall.ActualWidth);

            if (width < 100)
            {
                width = Math.Max(100, LibraryList.ActualWidth);
            }

            wall.Measure(new Size(width, double.PositiveInfinity));
            wall.Arrange(new Rect(0, 0, width, Math.Max(1, wall.DesiredSize.Height)));
            wall.UpdateLayout();

            int sourceWidth = (int)Math.Ceiling(Math.Max(1, wall.ActualWidth));
            int sourceHeight = (int)Math.Ceiling(Math.Max(1, wall.ActualHeight));

            if (sourceHeight < 64)
            {
                throw new InvalidOperationException("The library has nothing tall enough to record.");
            }

            // Rasterise the wall at the frame's own width, not at its on-screen width: text
            // and covers are then drawn once at the output size instead of being blown up
            // afterwards, which is what keeps them sharp.
            double scale = ReelWidth / (double)sourceWidth;
            int wallHeight = (int)Math.Ceiling(sourceHeight * scale);

            var wallBrush = new VisualBrush(wall) { Stretch = Stretch.Fill };

            // A song list can be hundreds of thousands of pixels tall, far more than a single
            // render target holds, so strips are drawn as the pan reaches them and dropped
            // again once they have scrolled past.
            const int bandHeight = 6144;
            const int bandStride = 4096;

            var bands = new Dictionary<int, RenderTargetBitmap>();

            RenderTargetBitmap BandAt(int top)
            {
                if (bands.TryGetValue(top, out RenderTargetBitmap? cached))
                {
                    return cached;
                }

                int height = Math.Max(1, Math.Min(bandHeight, wallHeight - top));
                var band = new RenderTargetBitmap(ReelWidth, height, 96, 96, PixelFormats.Pbgra32);
                var bandDrawing = new DrawingVisual();

                using (DrawingContext dc = bandDrawing.RenderOpen())
                {
                    dc.PushTransform(new TranslateTransform(0, -top));
                    dc.PushTransform(new ScaleTransform(scale, scale));
                    dc.DrawRectangle(wallBrush, null, new Rect(0, 0, sourceWidth, sourceHeight));
                    dc.Pop();
                    dc.Pop();
                }

                band.Render(bandDrawing);
                bands[top] = band;
                return band;
            }

            // The wall fills the frame's width; the crop is a 9:16 slice of it.
            int crop = Math.Min(ReelHeight, wallHeight);
            int travel = Math.Max(0, wallHeight - crop);

            Brush background = (Brush)FindResource("BgBrush");
            var composed = new DrawingVisual();
            var frame = new RenderTargetBitmap(ReelWidth, ReelHeight, 96, 96, PixelFormats.Pbgra32);

            int fps = App.ReelFps;

            const double holdTop = 1.2;
            const double holdBottom = 1.8;
            const double speed = 150;

            double duration = seconds > 0
                ? Math.Max(seconds, holdTop + holdBottom + 1)
                : Math.Clamp(holdTop + holdBottom + travel / speed, 20, 120);

            double scrollTime = Math.Max(0.5, duration - holdTop - holdBottom);
            int totalFrames = (int)Math.Round(duration * fps);

            string frames = Path.Combine(Path.GetTempPath(), "wmpdark-reel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(frames);

            try
            {
                for (int i = 0; i < totalFrames; i++)
                {
                    double time = i / (double)fps - holdTop;
                    double progress = Math.Clamp(time / scrollTime, 0, 1);

                    // Ease in and out over the whole pan, so it starts and ends like a scroll
                    // a hand would make instead of snapping into motion.
                    double eased = progress * progress * (3 - 2 * progress);
                    int offset = Math.Clamp((int)Math.Round(travel * eased), 0, travel);

                    using (DrawingContext dc = composed.RenderOpen())
                    {
                        dc.DrawRectangle(background, null, new Rect(0, 0, ReelWidth, ReelHeight));

                        for (int top = offset / bandStride * bandStride;
                             top < offset + ReelHeight && top < wallHeight;
                             top += bandStride)
                        {
                            RenderTargetBitmap band = BandAt(top);
                            dc.DrawImage(band, new Rect(0, top - offset, ReelWidth, band.PixelHeight));
                        }
                    }

                    frame.Clear();
                    frame.Render(composed);

                    // The stills feed a second encode, so they are kept near-lossless.
                    var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
                    encoder.Frames.Add(BitmapFrame.Create(frame));

                    using FileStream stream = File.Create(
                        Path.Combine(frames, "frame" + i.ToString("D5") + ".jpg"));
                    encoder.Save(stream);

                    // Strips the pan has left behind would add up to gigabytes on a big
                    // library; the pan only moves forward, so releasing them is safe. Their
                    // pixels are unmanaged, so the collector has to be asked to take them.
                    List<int> stale = bands.Keys
                        .Where(top => top + bandHeight < offset)
                        .ToList();

                    if (stale.Count > 0)
                    {
                        foreach (int top in stale)
                        {
                            bands.Remove(top);
                        }

                        GC.Collect(2, GCCollectionMode.Optimized, false);
                    }
                }

                string report = EncodeReel(frames, path, totalFrames, duration, travel, ReelWidth,
                    wallHeight, fps, App.ReelAudioPath, mode);

                SaveReelReport(report);
            }
            finally
            {
                try
                {
                    Directory.Delete(frames, true);
                }
                catch (Exception)
                {
                    // Frames in the temp folder are harmless.
                }
            }

            Application.Current.Shutdown();
        }

        /// <summary>
        /// Where reel diagnostics go. They used to sit beside the MP4, but a folder protected
        /// by Controlled Folder Access refuses that write and records the app as blocked, so
        /// the report lives with the rest of this app's state instead.
        /// </summary>
        private static string ReelLogPath => ProfilePaths.File("reel.log");

        /// <summary>Appends one reel report. Diagnostics must never fail the recording.</summary>
        private static void SaveReelReport(string note)
        {
            try
            {
                string log = ReelLogPath;
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.AppendAllText(log,
                    DateTime.Now.ToString("s") + "  " + (App.ReelPath ?? "(no path)") +
                    Environment.NewLine + note + Environment.NewLine + Environment.NewLine);
            }
            catch (Exception)
            {
                // Diagnostics only.
            }
        }

        /// <summary>
        /// A target this app can really write. Videos, Documents, Pictures, Music and Desktop
        /// are protected by Controlled Folder Access on a default Windows install, and it
        /// blocks the app rather than the user. Rather than lose a minute of rendering to a
        /// refused write, the reel moves into this app's own folder and says where it went.
        /// </summary>
        private static string ReelTarget(string path, out string? note)
        {
            note = null;

            string target;

            try
            {
                target = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                target = path;
            }

            string folder = Path.GetDirectoryName(target) ?? string.Empty;

            if (folder.Length == 0 || CanWrite(folder))
            {
                return target;
            }

            string fallback = Path.Combine(ProfilePaths.Directory, "Reels");

            try
            {
                Directory.CreateDirectory(fallback);
            }
            catch (Exception)
            {
                // No better place to offer; let the encode report the real problem.
                return target;
            }

            string moved = Path.Combine(fallback, Path.GetFileName(target));
            note = "that folder refused the write, so the reel goes to " + moved;

            return moved;
        }

        /// <summary>True when a small probe file can be created and removed in this folder.</summary>
        private static bool CanWrite(string folder)
        {
            string probe = Path.Combine(folder, ".wmpdark-write-" + Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                using (File.Create(probe))
                {
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                try
                {
                    File.Delete(probe);
                }
                catch (Exception)
                {
                    // A leftover probe is harmless; the folder already refused the write.
                }
            }
        }

        /// <summary>Encodes the rendered frames into an H.264 MP4 and reports what it did.</summary>
        private static string EncodeReel(string frames, string output, int totalFrames,
            double duration, double travel, int frameWidth, int frameHeight, int fps, string? audio,
            ReelMode mode)
        {
            string target = Path.GetFullPath(output);
            string? folder = Path.GetDirectoryName(target);

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var start = new ProcessStartInfo("ffmpeg")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            var arguments = new List<string>
            {
                "-y",
                "-framerate", fps.ToString(CultureInfo.InvariantCulture),
                "-i", Path.Combine(frames, "frame%05d.jpg")
            };

            if (!string.IsNullOrWhiteSpace(audio))
            {
                arguments.Add("-i");
                arguments.Add(audio);
            }

            arguments.AddRange(new[]
            {
                // Covers come from full-range JPEGs; convert once so the MP4 is the
                // limited-range yuv420p that phones and social apps expect.
                "-vf", "scale=out_range=tv,format=yuv420p",
                "-c:v", "libx264",
                "-preset", "slow",
                "-crf", "17",
                "-profile:v", "high",
                "-level", "5.1",
                "-pix_fmt", "yuv420p",
                "-movflags", "+faststart",
                "-t", duration.ToString("0.000", CultureInfo.InvariantCulture)
            });

            if (!string.IsNullOrWhiteSpace(audio))
            {
                string fadeOut = Math.Max(0, duration - 3).ToString("0.0", CultureInfo.InvariantCulture);

                arguments.AddRange(new[]
                {
                    "-map", "0:v:0",
                    "-map", "1:a:0",
                    "-c:a", "aac",
                    "-b:a", "192k",
                    "-ar", "48000",
                    "-af", "afade=t=in:st=0:d=1.5,afade=t=out:st=" + fadeOut + ":d=3"
                });
            }
            else
            {
                arguments.Add("-an");
            }

            arguments.Add(target);

            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)
                ?? throw new InvalidOperationException("ffmpeg could not be started.");

            string log = process.StandardError.ReadToEnd();
            process.WaitForExit();

            var report = new StringBuilder();
            report.AppendLine("reel=" + (process.ExitCode == 0 ? "ok" : "FAILED"));
            report.AppendLine("view=" + mode.ToString().ToLowerInvariant());
            report.AppendLine("size=" + frameWidth + "x" + ReelHeight);
            report.AppendLine("wall=" + frameWidth + "x" + frameHeight);
            report.AppendLine("fps=" + fps);
            report.AppendLine("frames=" + totalFrames);
            report.AppendLine("seconds=" + duration.ToString("0.0", CultureInfo.InvariantCulture));
            report.AppendLine("scroll=" + (int)Math.Round(travel) + "px");
            report.AppendLine("audio=" + (string.IsNullOrWhiteSpace(audio) ? "none" : audio));
            report.AppendLine("file=" + target);

            if (File.Exists(target))
            {
                report.AppendLine("bytes=" + new FileInfo(target).Length);
            }

            if (process.ExitCode != 0)
            {
                string[] lines = log.Split('\n');
                report.AppendLine("ffmpeg=" + string.Join(" | ", lines.Skip(Math.Max(0, lines.Length - 6))).Trim());
            }

            return report.ToString();
        }

        /// <summary>The wrapping panel a tile ListBox lays its covers out in.</summary>
        private static WrapPanel? FindWrapPanel(DependencyObject root)
        {
            if (root is WrapPanel panel)
            {
                return panel;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);

            for (int i = 0; i < count; i++)
            {
                if (FindWrapPanel(VisualTreeHelper.GetChild(root, i)) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>The panel a ListBox lays its rows out in, virtualising or not.</summary>
        private static Panel? FindItemsPanel(DependencyObject root)
        {
            if (root is Panel { IsItemsHost: true } panel)
            {
                return panel;
            }

            int count = VisualTreeHelper.GetChildrenCount(root);

            for (int i = 0; i < count; i++)
            {
                if (FindItemsPanel(VisualTreeHelper.GetChild(root, i)) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private Process? _reelProcess;

        private DispatcherTimer? _reelTicker;

        private DispatcherTimer? _reelHide;

        private DateTime _reelStarted;

        private string _reelName = string.Empty;

        /// <summary>
        /// Records the library as a portrait video in a second copy of the app, so the player
        /// keeps playing while a long reel renders. That copy reads the same library cache and
        /// writes nothing but the MP4 and its report.
        /// </summary>
        private void ShareReel_Click(object sender, RoutedEventArgs e)
        {
            if (_reelProcess is { HasExited: false })
            {
                // The button is disabled while it renders; this is the keyboard path.
                StatusText.Text = "A reel is already being recorded.";
                return;
            }

            if (_library.Count == 0)
            {
                StatusText.Text = "Nothing to share yet: index some music first.";
                return;
            }

            ReelMode current = _section switch
            {
                LibSection.Artists => ReelMode.Artists,
                LibSection.Songs => ReelMode.Songs,
                _ => ReelMode.Albums
            };

            ReelRequest? request = ReelWindow.Ask(this, current);

            if (request is null)
            {
                return;
            }

            // Settle the destination before the child renders anything: a protected folder
            // would only refuse the MP4 once the entire wall had been rasterised.
            string target = ReelTarget(request.Path, out string? note);

            string? executable = Environment.ProcessPath;

            if (string.IsNullOrEmpty(executable))
            {
                StatusText.Text = "The reel needs the player's own executable to run.";
                return;
            }

            var start = new ProcessStartInfo(executable) { UseShellExecute = false };

            start.ArgumentList.Add("--reel");
            start.ArgumentList.Add(target);
            start.ArgumentList.Add("--reel-seconds");
            start.ArgumentList.Add(request.Seconds.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--reel-view");
            start.ArgumentList.Add(request.Mode.ToString().ToLowerInvariant());

            try
            {
                Process process = Process.Start(start)
                    ?? throw new InvalidOperationException("The player could not be started.");

                _reelProcess = process;
                _reelName = Path.GetFileName(target);
                process.EnableRaisingEvents = true;

                process.Exited += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    bool saved = process.ExitCode == 0;

                    _reelProcess = null;
                    EndReelBusy(saved);
                    process.Dispose();

                    StatusText.Text = saved
                        ? "Reel saved: " + target
                        : "The reel could not be recorded. Details: " + ReelLogPath;
                }));

                BeginReelBusy();
                StatusText.Text = "Recording the reel in the background: " + target +
                                  (note is null ? string.Empty : " (" + note + ")");
            }
            catch (Exception ex)
            {
                ResetReelBusy();
                StatusText.Text = "The reel could not be started: " + ex.Message;
            }
        }

        /// <summary>
        /// Puts the sidebar into its recording state: the button stays disabled but says
        /// what it is doing, and a sweeping bar counts the time, so a long render is not
        /// mistaken for a button that stopped working.
        /// </summary>
        private void BeginReelBusy()
        {
            _reelHide?.Stop();
            _reelHide = null;

            _reelStarted = DateTime.UtcNow;

            ShareReelBtn.IsEnabled = false;
            ShareReelBtn.ToolTip = Loc.T("Recording reel…");
            ShareReelLabel.Text = Loc.T("Recording reel…");

            ReelBusyBar.Visibility = Visibility.Visible;
            ReelBusyPanel.Visibility = Visibility.Visible;
            UpdateReelBusy();

            _reelTicker?.Stop();
            _reelTicker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _reelTicker.Tick += (_, _) => UpdateReelBusy();
            _reelTicker.Start();
        }

        private void UpdateReelBusy()
        {
            TimeSpan elapsed = DateTime.UtcNow - _reelStarted;

            ReelBusyText.Text = (int)elapsed.TotalMinutes + ":" + elapsed.Seconds.ToString("00") +
                                " · " + _reelName;
        }

        private void EndReelBusy(bool saved)
        {
            _reelTicker?.Stop();
            _reelTicker = null;

            ShareReelBtn.IsEnabled = true;
            ShareReelBtn.ToolTip = Loc.T("Record this library as a portrait video you can share");
            ShareReelLabel.Text = Loc.T("Share reel");

            ReelBusyBar.Visibility = Visibility.Collapsed;
            ReelBusyText.Text = saved
                ? Loc.T("Reel saved:") + " " + _reelName
                : Loc.T("The reel could not be recorded. Details:") + " " + ReelLogPath;
            ReelBusyPanel.Visibility = Visibility.Visible;

            // Keep the answer on screen long enough to read, then let the sidebar shrink.
            _reelHide?.Stop();
            _reelHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _reelHide.Tick += (_, _) =>
            {
                _reelHide?.Stop();
                _reelHide = null;
                ReelBusyPanel.Visibility = Visibility.Collapsed;
            };
            _reelHide.Start();
        }

        private void ResetReelBusy()
        {
            _reelTicker?.Stop();
            _reelTicker = null;

            ShareReelBtn.IsEnabled = true;
            ShareReelBtn.ToolTip = Loc.T("Record this library as a portrait video you can share");
            ShareReelLabel.Text = Loc.T("Share reel");
            ReelBusyPanel.Visibility = Visibility.Collapsed;
            ReelBusyBar.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// <c>--rowmenu &lt;report&gt;</c>: opens the real album context menus (tiles, then
        /// details) the way a right-click does, records any exception the popup raises,
        /// and reports which row each item would act on. Explorer is never launched.
        /// </summary>
        private void RunRowMenuCheck(string path)
        {
            ShowLibrary();

            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

            timer.Tick += (_, _) =>
            {
                bool finished = _scanQueue is null;
                bool timedOut = (DateTime.UtcNow - started).TotalSeconds > 240;

                if (!finished && !timedOut)
                {
                    return;
                }

                timer.Stop();

                var report = new StringBuilder();
                report.AppendLine("scan=" + (finished ? "finished" : "timeout"));
                report.AppendLine("tracks=" + _library.Count);

                int exceptions = 0;

                DispatcherUnhandledExceptionEventHandler capture = (_, args) =>
                {
                    exceptions++;

                    if (exceptions <= 3)
                    {
                        report.AppendLine("dispatcherException=" + args.Exception);
                    }

                    args.Handled = true;
                    SaveReport(path, report);
                };

                Application.Current.DispatcherUnhandledException += capture;

                try
                {
                    _tiles = true;
                    NavigateToSection(LibSection.Albums);
                    UpdateLayout();

                    report.AppendLine("albumRows=" + _rows.Count);
                    report.Append(ProbeRowMenu(GridList, "tiles"));

                    DetailsToggle.IsChecked = true;
                    UpdateLayout();
                    report.Append(ProbeRowMenu(LibraryList, "details"));

                    NavigateToSection(LibSection.Artists);
                    UpdateLayout();
                    report.AppendLine("artistRows=" + _rows.Count);
                    report.Append(ProbeRowMenu(LibraryList, "artists"));

                    NavigateToSection(LibSection.Genres);
                    UpdateLayout();
                    report.AppendLine("genreRows=" + _rows.Count);
                    report.Append(ProbeRowMenu(LibraryList, "genres"));

                    TilesToggle.IsChecked = true;
                }
                catch (Exception ex)
                {
                    report.AppendLine("thrown=" + ex);
                }
                finally
                {
                    Application.Current.DispatcherUnhandledException -= capture;
                }

                report.AppendLine("exceptions=" + exceptions);
                report.AppendLine("stage=done");
                SaveReport(path, report);

                // The gate has to be able to fail: a menu that no longer resolves the row
                // under the cursor is a broken right-click, not a pass.
                string text = report.ToString();
                bool menuBroken = text.Contains("=noMenuOwner") || text.Contains("=noContainer") ||
                                  text.Contains("menuRow='<null>'") ||
                                  text.Contains("matchesFirst=False");

                Application.Current.Shutdown(exceptions > 0 || menuBroken ? 1 : 0);
            };

            timer.Start();
        }

        /// <summary>
        /// <c>--queuemenu &lt;report&gt;</c>: fills the playlist, opens its context menu the way a
        /// right-click does and exercises every item that does not play audio or launch
        /// Explorer. Reports what each one actually did.
        /// </summary>
        private void RunQueueMenuCheck(string path)
        {
            ShowLibrary();
            DetailsToggle.IsChecked = true;
            NavigateToSection(LibSection.Songs);

            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

            timer.Tick += (_, _) =>
            {
                bool finished = _scanQueue is null;
                bool timedOut = (DateTime.UtcNow - started).TotalSeconds > 240;

                if (!finished && !timedOut)
                {
                    return;
                }

                timer.Stop();

                var report = new StringBuilder();
                report.AppendLine("scan=" + (finished ? "finished" : "timeout"));
                report.AppendLine("library=" + _library.Count);

                int exceptions = 0;

                DispatcherUnhandledExceptionEventHandler capture = (_, args) =>
                {
                    exceptions++;

                    if (exceptions <= 3)
                    {
                        report.AppendLine("dispatcherException=" + args.Exception);
                    }

                    args.Handled = true;
                    SaveReport(path, report);
                };

                Application.Current.DispatcherUnhandledException += capture;

                try
                {
                    List<LibraryTrack> songs = _library.Take(4).ToList();

                    if (songs.Count < 3)
                    {
                        report.AppendLine("stage=notEnoughTracks");
                    }
                    else
                    {
                        _tracks.Clear();
                        AddToPlaylist(songs);
                        UpdateLayout();
                        PlaylistList.UpdateLayout();

                        report.AppendLine("queue=" + _tracks.Count);
                        report.Append(ProbeQueueMenu());
                    }
                }
                catch (Exception ex)
                {
                    report.AppendLine("thrown=" + ex);
                }
                finally
                {
                    Application.Current.DispatcherUnhandledException -= capture;
                }

                report.AppendLine("exceptions=" + exceptions);
                report.AppendLine("stage=done");
                SaveReport(path, report);

                // The gate has to be able to fail: a menu that no longer resolves the row
                // under the cursor is a broken right-click, not a pass.
                string text = report.ToString();
                bool menuBroken = text.Contains("=noMenuOwner") || text.Contains("=noContainer") ||
                                  text.Contains("menuRow='<null>'") ||
                                  text.Contains("matchesFirst=False");

                Application.Current.Shutdown(exceptions > 0 || menuBroken ? 1 : 0);
            };

            timer.Start();
        }

        /// <summary>Opens the playlist row's menu, clicks one item and closes it again.</summary>
        private bool ClickQueueMenu(int row, string header)
        {
            if (PlaylistList.ItemContainerGenerator.ContainerFromIndex(row) is not ListBoxItem container)
            {
                return false;
            }

            container.UpdateLayout();

            ContextMenu? menu = PlaylistList.ContextMenu ?? FindContextMenuOwner(container)?.ContextMenu;

            if (menu is null)
            {
                return false;
            }

            if (ReferenceEquals(PlaylistList.ContextMenu, menu))
            {
                PlaylistList.SelectedIndex = row;
                menu.PlacementTarget = PlaylistList;
            }
            else
            {
                menu.PlacementTarget = container;
            }

            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            PumpDispatcher();

            bool clicked = ClickMenuItem(menu, header);

            menu.IsOpen = false;
            PumpDispatcher();

            return clicked;
        }

        /// <summary>Opens the playlist row's menu and exercises its items one by one.</summary>
        private string ProbeQueueMenu()
        {
            var lines = new StringBuilder();

            if (PlaylistList.Items.Count < 3)
            {
                return "queueMenu=notEnoughItems" + Environment.NewLine;
            }

            if (PlaylistList.ItemContainerGenerator.ContainerFromIndex(1) is not ListBoxItem container)
            {
                return "queueMenu=noContainer" + Environment.NewLine;
            }

            container.UpdateLayout();

            if (FindContextMenuOwner(container)?.ContextMenu is not { } menu)
            {
                return "queueMenu=noMenuOwner" + Environment.NewLine;
            }

            menu.PlacementTarget = container;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            PumpDispatcher();

            lines.AppendLine("queueMenu.open=" + menu.IsOpen +
                             " items=" + menu.Items.Count +
                             " styled=" + (menu.Style is not null));
            lines.AppendLine("queueMenu.headers=" + string.Join("|", menu.Items.OfType<MenuItem>()
                .Select(item => item.Header as string ?? string.Empty)));

            menu.IsOpen = false;
            PumpDispatcher();

            // A right-click moves the selection to the row under the cursor. Raise the real
            // tunnelling event on a leaf inside that row, so the handler and its container
            // lookup are exercised, not just the helper it ends up calling.
            if (PlaylistList.ItemContainerGenerator.ContainerFromIndex(2) is ListBoxItem rightClickRow)
            {
                rightClickRow.UpdateLayout();

                DependencyObject leaf = rightClickRow;

                while (VisualTreeHelper.GetChildrenCount(leaf) > 0)
                {
                    leaf = VisualTreeHelper.GetChild(leaf, 0);
                }

                PlaylistList.SelectedIndex = 0;
                ((UIElement)leaf).RaiseEvent(RightDown());
            }

            lines.AppendLine("queueMenu.rightClickSelects=" + (PlaylistList.SelectedIndex == 2));

            string moved = _tracks[1].Path;

            lines.AppendLine("queueMenu.moveDownClick=" + ClickQueueMenu(1, "Move down"));
            lines.AppendLine("queueMenu.moveDown=" +
                             (_tracks.Count > 2 &&
                              string.Equals(_tracks[2].Path, moved, StringComparison.OrdinalIgnoreCase) &&
                              PlaylistList.SelectedIndex == 2));

            lines.AppendLine("queueMenu.moveUpClick=" + ClickQueueMenu(2, "Move up"));
            lines.AppendLine("queueMenu.moveUp=" +
                             (string.Equals(_tracks[1].Path, moved, StringComparison.OrdinalIgnoreCase) &&
                              PlaylistList.SelectedIndex == 1));

            // Copy acts on the right-clicked row, whatever the selection happens to be.
            string expected = _tracks[1].Path;
            lines.AppendLine("queueMenu.copyClick=" + ClickQueueMenu(1, "Copy file path"));

            bool clipboard = false;

            try
            {
                clipboard = string.Equals(Clipboard.GetText(), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                // Clipboard unavailable in this session.
            }

            lines.AppendLine("queueMenu.copyPath=" + clipboard);

            // Rating round-trips to the value the track already had, so the run changes nothing.
            int before = TrackStatsStore.Get(expected).Rating;
            int rated = -1;

            if (PlaylistList.ItemContainerGenerator.ContainerFromIndex(1) is ListBoxItem ratingRow &&
                FindContextMenuOwner(ratingRow)?.ContextMenu is { } ratingMenu)
            {
                ratingRow.UpdateLayout();
                ratingMenu.PlacementTarget = ratingRow;
                ratingMenu.Placement = PlacementMode.Bottom;
                ratingMenu.IsOpen = true;
                PumpDispatcher();

                MenuItem? rating = ratingMenu.Items.OfType<MenuItem>().FirstOrDefault(item =>
                    string.Equals(item.Header as string, "Rating", StringComparison.Ordinal));

                if (rating is not null)
                {
                    rating.IsSubmenuOpen = true;
                    PumpDispatcher();

                    // The submenu only exists if the template carries a popup for it.
                    var popup = rating.Template.FindName("PART_Popup", rating)
                        as System.Windows.Controls.Primitives.Popup;
                    var panel = popup?.Child as FrameworkElement;

                    lines.AppendLine("queueMenu.submenuPopup=" + (popup is not null) +
                                     " open=" + (popup?.IsOpen == true) +
                                     " height=" + (panel?.ActualHeight.ToString("0") ?? "-") +
                                     " items=" + rating.Items.Count);

                    MenuItem? five = rating.Items.OfType<MenuItem>().FirstOrDefault(item =>
                        string.Equals(item.Tag as string, "5", StringComparison.Ordinal));

                    if (five is not null)
                    {
                        five.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, five));
                        PumpDispatcher();
                        rated = TrackStatsStore.Get(expected).Rating;
                    }

                    rating.IsSubmenuOpen = false;
                }

                ratingMenu.IsOpen = false;
                PumpDispatcher();
            }

            lines.AppendLine("queueMenu.rating=" + (rated == 5));

            TrackStatsStore.SetRating(expected, before);

            // The jump commands cross the whole queue in one go.
            string toEnd = _tracks[1].Path;

            lines.AppendLine("queueMenu.moveToEndClick=" + ClickQueueMenu(1, "Move to end"));
            lines.AppendLine("queueMenu.moveToEnd=" +
                             (string.Equals(_tracks[^1].Path, toEnd, StringComparison.OrdinalIgnoreCase) &&
                              PlaylistList.SelectedIndex == _tracks.Count - 1));

            string toTop = _tracks[1].Path;

            lines.AppendLine("queueMenu.moveToTopClick=" + ClickQueueMenu(1, "Move to top"));
            lines.AppendLine("queueMenu.moveToTop=" +
                             (string.Equals(_tracks[0].Path, toTop, StringComparison.OrdinalIgnoreCase) &&
                              PlaylistList.SelectedIndex == 0));

            int count = _tracks.Count;
            string removed = _tracks[1].Path;

            lines.AppendLine("queueMenu.removeClick=" + ClickQueueMenu(1, "Remove from list"));
            lines.AppendLine("queueMenu.remove=" +
                             (_tracks.Count == count - 1 &&
                              _tracks.All(track => !string.Equals(track.Path, removed, StringComparison.OrdinalIgnoreCase))));

            // The AI item opens its own window; close it again so the run stays unattended.
            bool opened = ClickQueueMenu(0, "Separate vocals (AI)...");
            PumpDispatcher();

            VocalRemoverWindow? ai = Application.Current.Windows
                .OfType<VocalRemoverWindow>()
                .LastOrDefault();

            lines.AppendLine("queueMenu.separateWindow=" + (opened && ai is not null));

            if (ai is not null)
            {
                ai.UpdateLayout();
                PumpDispatcher();

                string shot = Path.Combine(
                    Path.GetDirectoryName(App.QueueMenuReportPath ?? ".") ?? ".",
                    "ai-window.png");

                RenderVisual(ai, shot);
                lines.AppendLine("queueMenu.windowShot=" + File.Exists(shot));
                ai.Close();
            }

            return lines.ToString();
        }

        /// <summary>
        /// <c>--windowshot &lt;png&gt; [--searchtext text]</c>: fills the playlist, renders the whole
        /// window and exits, so a toolbar or text box that clips can actually be looked at.
        /// </summary>
        private void RunWindowShot(string path)
        {
            ShowLibrary();
            DetailsToggle.IsChecked = true;
            NavigateToSection(LibSection.Songs);

            DateTime started = DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

            timer.Tick += (_, _) =>
            {
                bool finished = _scanQueue is null;

                if (!finished && (DateTime.UtcNow - started).TotalSeconds < 240)
                {
                    return;
                }

                timer.Stop();

                try
                {
                    if (_library.Count > 0)
                    {
                        _tracks.Clear();
                        AddToPlaylist(_library.Take(6).ToList());
                    }

                    if (!string.IsNullOrEmpty(App.WindowShotSearch))
                    {
                        SearchBox.Text = App.WindowShotSearch;
                    }

                    UpdateLayout();
                    PumpDispatcher();
                    RenderWindow(path);
                }
                catch (Exception ex)
                {
                    SaveReport(path + ".txt", new StringBuilder(ex.ToString()));
                }

                Application.Current.Shutdown();
            };

            timer.Start();
        }

        // ==================== now-playing highlight diagnostic ====================

        /// <summary>
        /// <c>--nowplayingtest &lt;report&gt;</c>: proves the library table on the left marks the
        /// track selected in the playlist pane on the right, the way MediaMonkey and WMP do:
        /// the row is tinted and framed across every column with an accent semibold title,
        /// the other rows stay plain, the mark moves with the selection and follows the
        /// palette. Writes a PNG next to the report and exits 0 only when every check passes.
        /// </summary>
        private async void RunNowPlayingHighlightTest(string reportPath)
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

            try
            {
                ShowLibrary();
                DetailsToggle.IsChecked = true;
                NavigateToSection(LibSection.Songs);

                DateTime started = DateTime.UtcNow;

                while (_scanQueue is not null && (DateTime.UtcNow - started).TotalSeconds < 240)
                {
                    await Task.Delay(250);
                }

                // An empty scratch profile still has to paint the table: five stand-in
                // tracks in the app folder, no audio needed and nothing written to disk.
                if (_library.Count < 5)
                {
                    for (int i = 0; i < 5; i++)
                    {
                        _library.Add(new LibraryTrack
                        {
                            Path = Path.Combine(AppContext.BaseDirectory, "highlight-" + (i + 1) + ".wav"),
                            Title = "Highlight track " + (i + 1),
                            Artist = "Fixture artist",
                            Album = "Fixture album",
                            Duration = 120 + i * 10,
                            TrackNumber = i + 1
                        });
                    }

                    RefreshLibraryView();
                    await Task.Delay(150);
                }

                // Album order fixture: "02 ..." has no track number in its tag, so the
                // album must still read 1..4 from the file names, not put it first.
                foreach ((string file, int number, string title) in new[]
                         {
                             ("01 First.wav", 1, "First"),
                             ("03 Third.wav", 3, "Third"),
                             ("02 El anhelo.wav", 0, "El anhelo"),
                             ("04 Fourth.wav", 4, "Fourth")
                         })
                {
                    _library.Add(new LibraryTrack
                    {
                        Path = Path.Combine(AppContext.BaseDirectory, "OrderFixture", file),
                        Title = title,
                        Artist = "Order fixture",
                        AlbumArtist = "Order fixture",
                        Album = "Order fixture",
                        Duration = 100 + number,
                        TrackNumber = number
                    });
                }

                RefreshLibraryView();
                await Task.Delay(150);

                _tracks.Clear();
                AddToPlaylist(_library.Take(5).ToList());
                List<Track> queue = _tracks.Take(5).ToList();

                LibraryRow? RowFor(Track? track)
                {
                    if (track is null)
                    {
                        return null;
                    }

                    return _rows.FirstOrDefault(row => row.Track is not null &&
                        string.Equals(row.Track.Path, track.Path, StringComparison.OrdinalIgnoreCase));
                }

                static T? ChildOf<T>(DependencyObject root) where T : DependencyObject
                {
                    int children = VisualTreeHelper.GetChildrenCount(root);

                    for (int i = 0; i < children; i++)
                    {
                        DependencyObject child = VisualTreeHelper.GetChild(root, i);

                        if (child is T match)
                        {
                            return match;
                        }

                        T? nested = ChildOf<T>(child);

                        if (nested is not null)
                        {
                            return nested;
                        }
                    }

                    return null;
                }

                int Marked() => _rows.Count(row => row.IsCurrent);

                Color NowColor() =>
                    (Application.Current.TryFindResource("NowPlayingBrush") as SolidColorBrush)?.Color ?? Colors.Transparent;

                Color AccentColor() =>
                    (Application.Current.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Colors.Transparent;

                ListBoxItem? ItemFor(LibraryRow? row)
                {
                    if (row is null)
                    {
                        return null;
                    }

                    LibraryList.UpdateLayout();
                    LibraryList.ScrollIntoView(row);
                    LibraryList.UpdateLayout();
                    PumpDispatcher();

                    if (LibraryList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
                    {
                        item.ApplyTemplate();
                        item.UpdateLayout();
                        return item;
                    }

                    return null;
                }

                Check("rowsReady", _rows.Count >= 5 && queue.Count >= 4 &&
                                   queue.All(track => RowFor(track) is not null),
                    "rows=" + _rows.Count + " queue=" + queue.Count);

                // 1. Nothing selected in the right pane: no row is marked on the left.
                PlaylistList.SelectedIndex = -1;
                await Task.Delay(150);
                PumpDispatcher();
                Check("noneWhenNothingSelected", Marked() == 0, "marked=" + Marked());

                // 2. Selecting a row in the right pane marks its library row, and only it.
                PlaylistList.SelectedIndex = 1;
                await Task.Delay(250);
                UpdateLayout();
                PumpDispatcher();

                LibraryRow? first = RowFor(queue[0]);
                LibraryRow? second = RowFor(queue[1]);
                Check("selectedRowMarked",
                    second is { IsCurrent: true } && first is { IsCurrent: false } && Marked() == 1,
                    "marked=" + Marked() + " second=" + (second?.IsCurrent ?? false) +
                    " first=" + (first?.IsCurrent ?? false) + " selected=" + PlaylistList.SelectedIndex);

                Color nowColor = NowColor();
                Color accentColor = AccentColor();

                ListBoxItem? secondItem = ItemFor(second);
                Border? secondBd = secondItem?.Template.FindName("Bd", secondItem) as Border;
                ContentPresenter? secondPresenter = secondItem is null ? null : ChildOf<ContentPresenter>(secondItem);
                FrameworkElement? secondContent = secondPresenter is null ? null : ChildOf<Grid>(secondPresenter);
                TextBlock? secondTitle = secondPresenter?.ContentTemplate?.FindName("RowTitle", secondPresenter) as TextBlock;
                Color? secondBg = (secondBd?.Background as SolidColorBrush)?.Color;
                Color? secondFrame = (secondBd?.BorderBrush as SolidColorBrush)?.Color;
                Color? secondInk = (secondTitle?.Foreground as SolidColorBrush)?.Color;

                // The band must cover the whole row, from the # column to the last one.
                bool spansColumns = secondBd is not null && secondContent is not null &&
                                    secondContent.ActualWidth > 200 &&
                                    secondBd.ActualWidth + 1 >= secondContent.ActualWidth;

                Check("rowMarkedAcrossColumns",
                    secondBd is not null && secondBg == nowColor && secondBg != Colors.Transparent &&
                    secondFrame == accentColor && secondInk == accentColor &&
                    secondTitle?.FontWeight == FontWeights.SemiBold && spansColumns,
                    "bg=" + secondBg + " tint=" + nowColor + " frame=" + secondFrame + " accent=" + accentColor +
                    " titleInk=" + secondInk + " titleWeight=" + secondTitle?.FontWeight +
                    " rowWidth=" + (secondBd?.ActualWidth ?? 0).ToString("0") +
                    " contentWidth=" + (secondContent?.ActualWidth ?? 0).ToString("0"));

                ListBoxItem? firstItem = ItemFor(first);
                Border? firstBd = firstItem?.Template.FindName("Bd", firstItem) as Border;
                ContentPresenter? firstPresenter = firstItem is null ? null : ChildOf<ContentPresenter>(firstItem);
                TextBlock? firstTitle = firstPresenter?.ContentTemplate?.FindName("RowTitle", firstPresenter) as TextBlock;

                Check("otherRowsPlain",
                    firstBd is not null && (firstBd.Background as SolidColorBrush)?.Color != nowColor &&
                    firstTitle?.FontWeight != FontWeights.SemiBold &&
                    (firstTitle?.Foreground as SolidColorBrush)?.Color != accentColor,
                    "bg=" + (firstBd?.Background as SolidColorBrush)?.Color + " tint=" + nowColor +
                    " titleInk=" + (firstTitle?.Foreground as SolidColorBrush)?.Color +
                    " titleWeight=" + firstTitle?.FontWeight);

                // 3. Moving the selection in the right pane moves the mark on the left.
                PlaylistList.SelectedIndex = 2;
                await Task.Delay(250);
                UpdateLayout();
                PumpDispatcher();

                LibraryRow? third = RowFor(queue[2]);
                Check("markFollowsSelection",
                    third is { IsCurrent: true } && second is { IsCurrent: false } && Marked() == 1,
                    "third=" + (third?.IsCurrent ?? false) + " second=" + (second?.IsCurrent ?? false) +
                    " marked=" + Marked() + " selected=" + PlaylistList.SelectedIndex);

                ListBoxItem? thirdItem = ItemFor(third);
                ContentPresenter? thirdPresenter = thirdItem is null ? null : ChildOf<ContentPresenter>(thirdItem);

                // 4. A palette switch repaints the mark: tint and frame come from the palette.
                ThemePalette original = ThemeService.Current;

                try
                {
                    ThemeService.Apply("iTunes Light");
                    await Task.Delay(150);
                    UpdateLayout();
                    PumpDispatcher();

                    Color lightTint = NowColor();
                    Color lightAccent = AccentColor();
                    Border? thirdBd = thirdItem?.Template.FindName("Bd", thirdItem) as Border;
                    TextBlock? thirdTitle = thirdPresenter?.ContentTemplate?.FindName("RowTitle", thirdPresenter) as TextBlock;
                    Color? movedBg = (thirdBd?.Background as SolidColorBrush)?.Color;
                    Color? movedFrame = (thirdBd?.BorderBrush as SolidColorBrush)?.Color;
                    Color? movedInk = (thirdTitle?.Foreground as SolidColorBrush)?.Color;

                    Check("markFollowsPalette",
                        lightTint != nowColor && lightTint != Colors.Transparent &&
                        movedBg == lightTint && movedFrame == lightAccent && movedInk == lightAccent,
                        "palette=" + ThemeService.Current.Name + " bg=" + movedBg + " tint=" + lightTint +
                        " frame=" + movedFrame + " accent=" + lightAccent + " oldTint=" + nowColor);
                }
                finally
                {
                    ThemeService.Apply(original);
                    UpdateLayout();
                    PumpDispatcher();
                }

                string shot = Path.ChangeExtension(reportPath, ".png");
                PlaylistList.SelectedIndex = 2;
                await Task.Delay(200);
                UpdateLayout();
                PumpDispatcher();
                RenderWindow(shot);
                long shotBytes = File.Exists(shot) ? new FileInfo(shot).Length : 0;
                report.AppendLine("shot=" + shot + " bytes=" + shotBytes);
                Check("screenshotWritten", shotBytes > 5000, "path='" + shot + "' bytes=" + shotBytes);

                // 5. The album table and its playlist share one track order: a file without a
                // track tag takes the number its file name starts with instead of going first.
                LibraryTrack? fixture = _library.FirstOrDefault(track => track.Album == "Order fixture");

                if (fixture is not null)
                {
                    DetailsToggle.IsChecked = true;
                    NavigateToSection(LibSection.Albums);
                    SetDrill(fixture.AlbumKey, "Order fixture");
                    await Task.Delay(150);
                    UpdateLayout();
                    PumpDispatcher();

                    string want = "First | El anhelo | Third | Fourth";
                    string tableOrder = string.Join(" | ",
                        _rows.Where(row => row.Track is not null).Select(row => row.Track!.Title));
                    string groupOrder = string.Join(" | ",
                        TracksInGroup(fixture.AlbumKey).Select(track => track.Title));

                    _tracks.Clear();

                    foreach (LibraryTrack song in VisibleTracks())
                    {
                        _tracks.Add(song.CloneForPlaylist());
                    }

                    string listOrder = string.Join(" | ", _tracks.Select(track => track.Title));
                    string numbers = string.Join(",",
                        _rows.Where(row => row.Track is not null).Select(row => row.Number));

                    Check("albumOrder",
                        tableOrder == want && groupOrder == want && listOrder == want && numbers == "1,2,3,4",
                        "table='" + tableOrder + "' group='" + groupOrder + "' playlist='" + listOrder +
                        "' numbers=" + numbers);

                    GoToSectionRoot();
                }
            }
            catch (Exception ex)
            {
                pass = false;
                report.AppendLine("exception=" + ex.GetType().Name + ": " + ex.Message);
            }

            report.AppendLine("nowplaying=" + (pass ? "PASS" : "FAILED"));
            SaveReport(reportPath, report);
            Application.Current.Shutdown(pass ? 0 : 1);
        }

        /// <summary>Renders the whole window, chrome and playlist included.</summary>
        private void RenderWindow(string path) => RenderVisual(this, path);

        /// <summary>Renders any laid-out window or element to a PNG.</summary>
        private static void RenderVisual(FrameworkElement element, string path)
        {
            int width = (int)Math.Max(element.ActualWidth, 1);
            int height = (int)Math.Max(element.ActualHeight, 1);

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        }

        /// <summary>
        /// Plays the first song, queues the next one with <b>Play next</b> from its row menu and
        /// follows the boundary the engine crosses into. Audio really plays: that is the only way
        /// to see that the inserted track is the one that comes on.
        /// </summary>
        private async void RunQueueCheck(string path)
        {
            var report = new StringBuilder();

            try
            {
                ShowLibrary();
                DetailsToggle.IsChecked = true;
                NavigateToSection(LibSection.Songs);

                DateTime started = DateTime.UtcNow;

                while ((_scanQueue is not null || _rows.Count < 3) &&
                       (DateTime.UtcNow - started).TotalSeconds < 240)
                {
                    await Task.Delay(250);
                }

                report.AppendLine("rows=" + _rows.Count + " scan=" + (_scanQueue is null ? "finished" : "timeout"));

                if (_rows.Count < 3 || _rows[0].Track is null || _rows[1].Track is null || _rows[2].Track is null)
                {
                    report.AppendLine("stage=noRows");
                    return;
                }

                LibraryTrack first = _rows[0].Track!;
                LibraryTrack second = _rows[1].Track!;
                LibraryTrack third = _rows[2].Track!;

                report.AppendLine("first='" + SongTitle(first) + "'");
                report.AppendLine("second='" + SongTitle(second) + "'");
                report.AppendLine("third='" + SongTitle(third) + "'");

                PlayTrackList(new List<LibraryTrack> { first }, first.Path);
                await Task.Delay(1500);

                report.AppendLine("native=" + _nativeActive +
                                  " playing=" + (_native?.IsPlaying == true) +
                                  " state=" + (_native?.PlayState.ToString() ?? "-") +
                                  " duration=" + PlayerDuration.ToString("0.0") +
                                  " position=" + PlayerPosition.ToString("0.0"));

                // Play next on the second row, through the real menu item.
                bool clickedNext = ClickRowMenuItem(LibraryList, 1, "Play next");

                report.AppendLine("clickedPlayNext=" + clickedNext +
                                  " queue=" + _tracks.Count +
                                  " secondIsNext=" + (_tracks.Count > 1 &&
                                                      string.Equals(_tracks[1].Path, second.Path, StringComparison.OrdinalIgnoreCase)) +
                                  " preQueued=" + (_queuedIndex >= 0 && _queuedIndex < _tracks.Count &&
                                                   string.Equals(_tracks[_queuedIndex].Path, second.Path, StringComparison.OrdinalIgnoreCase)));

                // Add to queue on the third row belongs at the end, after the two.
                bool clickedQueue = ClickRowMenuItem(LibraryList, 2, "Add to queue");

                report.AppendLine("clickedAddToQueue=" + clickedQueue +
                                  " queue=" + _tracks.Count +
                                  " thirdIsLast=" + (_tracks.Count > 2 &&
                                                     string.Equals(_tracks[^1].Path, third.Path, StringComparison.OrdinalIgnoreCase)));

                // Jump to the end of the first track and let the engine cross on its own.
                double duration = PlayerDuration;

                if (duration > 3)
                {
                    PlayerSeek(duration - 1.5);
                    await Task.Delay(100);

                    report.AppendLine("seekedTo=" + PlayerPosition.ToString("0.0"));

                    DateTime wait = DateTime.UtcNow;

                    while (_currentIndex < 1 && (DateTime.UtcNow - wait).TotalSeconds < 20)
                    {
                        await Task.Delay(100);
                    }

                    string current = _native?.CurrentPath ?? LocalPathOf(_engine?.CurrentUrl ?? string.Empty);

                    report.AppendLine("advanced=" + (_currentIndex >= 1) +
                                      " index=" + _currentIndex +
                                      " playingSecond=" + string.Equals(current, second.Path, StringComparison.OrdinalIgnoreCase) +
                                      " playing=" + (_native?.IsPlaying == true));

                    // Move the row that is playing, the case that drifts the index if the
                    // queue bookkeeping is wrong: the sound must not restart or jump.
                    if (_currentIndex >= 0 && _tracks.Count > 2)
                    {
                        int from = _currentIndex;
                        int to = from + 1 < _tracks.Count ? from + 1 : from - 1;
                        string playingPath = _tracks[from].Path;

                        PlaylistList.SelectedIndex = from;
                        MoveQueueSelection(to - from);
                        await Task.Delay(400);

                        string still = _native?.CurrentPath ?? LocalPathOf(_engine?.CurrentUrl ?? string.Empty);

                        report.AppendLine("movedWhilePlaying=" + (_currentIndex == to) +
                                          " index=" + _currentIndex +
                                          " selected=" + PlaylistList.SelectedIndex +
                                          " sameTrack=" + string.Equals(still, playingPath, StringComparison.OrdinalIgnoreCase) +
                                          " playing=" + (_native?.IsPlaying == true));

                        // The pane's refresh used to reclaim the selection for the playing row
                        // every 250 ms: a row the user picked never stayed marked, and the
                        // reorder buttons kept moving the playing row instead of the chosen
                        // one. Hold a selection across refreshes, then walk it to the end the
                        // way the ↓ button does, waiting a refresh between each step.
                        // A longer queue, so "walk it to the end" means real distance.
                        AddToPlaylist(_library.Skip(3).Take(5).ToList());
                        UpdatePlaylistCount();

                        if (_tracks.Count > 2)
                        {
                            PlaylistList.SelectedIndex = 0;
                            string chosen = _tracks[0].Path;

                            await Task.Delay(700);

                            report.AppendLine("selectionHeld=" +
                                              (PlaylistList.SelectedIndex == 0 &&
                                               string.Equals(_tracks[0].Path, chosen, StringComparison.OrdinalIgnoreCase)));

                            // Paused, so the track cannot end in the middle of the walk and
                            // legitimately hand the selection to a new playing row.
                            PlayerPause();

                            for (int step = 0; step < _tracks.Count && PlaylistList.SelectedIndex < _tracks.Count - 1; step++)
                            {
                                MoveQueueSelection(1);
                                await Task.Delay(320);
                            }

                            int end = _tracks.Count - 1;

                            report.AppendLine("walkedToEnd=" +
                                              (PlaylistList.SelectedIndex == end &&
                                               string.Equals(_tracks[end].Path, chosen, StringComparison.OrdinalIgnoreCase)) +
                                              " selected=" + PlaylistList.SelectedIndex +
                                              " end=" + end);
                        }
                    }
                }
                else
                {
                    report.AppendLine("advanced=skipped duration=" + duration.ToString("0.0"));
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("thrown=" + ex);
            }
            finally
            {
                PlayerStop();
                report.AppendLine("stage=done");
                SaveReport(path, report);
                Application.Current.Shutdown();
            }
        }

        /// <summary>A synthetic right-button press for <c>--queuemenu</c>.</summary>
        private static MouseButtonEventArgs RightDown() =>
            new(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            };

        /// <summary>Opens one list row's context menu and clicks the named item.</summary>
        private bool ClickRowMenuItem(ListBox list, int index, string header)
        {
            list.UpdateLayout();

            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem container)
            {
                return false;
            }

            container.UpdateLayout();

            // The list may own the menu instead of the row template.
            ContextMenu? menu = list.ContextMenu ?? FindContextMenuOwner(container)?.ContextMenu;

            if (menu is null)
            {
                return false;
            }

            if (ReferenceEquals(list.ContextMenu, menu))
            {
                list.SelectedIndex = index;
                menu.PlacementTarget = list;
            }
            else
            {
                menu.PlacementTarget = container;
            }

            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            PumpDispatcher();

            bool clicked = ClickMenuItem(menu, header);

            menu.IsOpen = false;
            PumpDispatcher();

            return clicked;
        }

        /// <summary>Opens the first row's context menu and exercises its items.</summary>
        private string ProbeRowMenu(ListBox list, string label)
        {
            var lines = new StringBuilder();

            list.UpdateLayout();

            if (list.Items.Count == 0)
            {
                return label + "=empty" + Environment.NewLine;
            }

            if (list.ItemContainerGenerator.ContainerFromIndex(0) is not ListBoxItem container)
            {
                return label + "=noContainer" + Environment.NewLine;
            }

            container.UpdateLayout();

            ContextMenu? menu = list.ContextMenu ?? FindContextMenuOwner(container)?.ContextMenu;

            if (menu is null)
            {
                return label + "=noMenuOwner" + Environment.NewLine;
            }

            // A right-click on the list leaves the list as the placement target, with the
            // clicked row selected. Forcing the container here would hide a menu that no
            // longer resolves its row.
            if (ReferenceEquals(list.ContextMenu, menu))
            {
                list.SelectedIndex = 0;
                menu.PlacementTarget = list;
            }
            else
            {
                menu.PlacementTarget = container;
            }

            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            PumpDispatcher();

            lines.AppendLine(label + ".open=" + menu.IsOpen +
                             " items=" + menu.Items.Count +
                             " styled=" + (menu.Style is not null));

            if (menu.Items.OfType<Separator>().FirstOrDefault() is { } divider &&
                menu.ItemContainerGenerator.ContainerFromItem(divider) is FrameworkElement dividerElement)
            {
                lines.AppendLine(label + ".dividerHeight=" + dividerElement.ActualHeight);
            }
            else
            {
                lines.AppendLine(label + ".dividerHeight=<none>");
            }

            MenuItem? open = menu.Items.OfType<MenuItem>().FirstOrDefault(item =>
                string.Equals(item.Header as string, "Open folder location", StringComparison.Ordinal));

            LibraryRow? target = open is null ? null : RowFromMenu(open);
            List<string> folders = target is null
                ? new List<string>()
                : DistinctFolders(RowTracks(target));

            lines.AppendLine(label + ".menuRow='" + (target?.Title ?? "<null>") + "'" +
                             " matchesFirst=" + (target is not null && _rows.Count > 0 && ReferenceEquals(target, _rows[0])) +
                             " folders=" + folders.Count);

            lines.AppendLine(label + ".headers=" + string.Join("|", menu.Items.OfType<MenuItem>()
                .Select(item => item.Header as string ?? string.Empty)));

            // Click Add to queue the way the menu does it, and see the queue grow by the
            // whole album row instead of only its first track.
            int before = _tracks.Count;
            ClickMenuItem(menu, "Add to queue");
            PumpDispatcher();

            lines.AppendLine(label + ".queueAdd=" + (_tracks.Count - before) +
                             " total=" + _tracks.Count);

            // Move a middle row up and check the queue kept every track and the new order.
            if (_tracks.Count > 2)
            {
                PlaylistList.SelectedIndex = 1;
                string moved = _tracks[1].Path;
                int count = _tracks.Count;

                MoveQueueSelection(-1);
                PumpDispatcher();

                lines.AppendLine(label + ".reorder=" + (PlaylistList.SelectedIndex == 0 &&
                                                         string.Equals(_tracks[0].Path, moved, StringComparison.OrdinalIgnoreCase) &&
                                                         _tracks.Count == count));
            }

            MenuItem? rating = menu.Items.OfType<MenuItem>().FirstOrDefault(item =>
                string.Equals(item.Header as string, "Rating", StringComparison.Ordinal));

            if (rating is not null)
            {
                rating.IsSubmenuOpen = true;
                PumpDispatcher();
                lines.AppendLine(label + ".submenuOpen=" + rating.IsSubmenuOpen +
                                 " children=" + rating.Items.Count);
                rating.IsSubmenuOpen = false;
                PumpDispatcher();
            }

            menu.IsOpen = false;
            PumpDispatcher();

            return lines.ToString();
        }

        private static bool ClickMenuItem(ContextMenu menu, string header)
        {
            MenuItem? item = menu.Items.OfType<MenuItem>().FirstOrDefault(candidate =>
                string.Equals(candidate.Header as string, header, StringComparison.Ordinal));

            if (item is null)
            {
                return false;
            }

            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            return true;
        }

        /// <summary>First element in the visual tree that carries a ContextMenu.</summary>
        private static FrameworkElement? FindContextMenuOwner(DependencyObject root)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                DependencyObject node = queue.Dequeue();

                if (node is FrameworkElement element && element.ContextMenu is not null)
                {
                    return element;
                }

                if (node is not Visual && node is not System.Windows.Media.Media3D.Visual3D)
                {
                    continue;
                }

                int count = VisualTreeHelper.GetChildrenCount(node);

                for (int i = 0; i < count; i++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(node, i));
                }
            }

            return null;
        }

        /// <summary>Runs pending layout and render work so popup failures surface here.</summary>
        private static void PumpDispatcher()
        {
            for (int i = 0; i < 4; i++)
            {
                Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
        }

        private static void SaveReport(string path, StringBuilder report)
        {
            try
            {
                File.WriteAllText(path, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }
        }

        /// <summary>Writes what the library surface currently looks like, for visual review.</summary>
        private void RenderLibrarySurface(string path)
        {
            LibrarySurface.UpdateLayout();

            int width = (int)Math.Max(LibrarySurface.ActualWidth, 1);
            int height = (int)Math.Max(LibrarySurface.ActualHeight, 1);

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(LibrarySurface);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        }

        // ==================== album / tag diagnostics ====================

        // Folder names here legitimately contain ";" ("Album; Subtitle"), so roots are
        // separated by "|", which Windows does not allow inside a path.
        private static List<string> SplitRoots(string roots) =>
            (roots ?? string.Empty)
                .Split('|')
                .Select(root => root.Trim().Trim('"'))
                .Where(root => root.Length > 0)
                .ToList();

        /// <summary>Reads a folder the way the scan does, without touching the catalog.</summary>
        private List<LibraryTrack> ReadTracksFrom(string root)
        {
            var tracks = new List<LibraryTrack>();

            foreach (string file in MediaFiles.FromFolder(root, true))
            {
                TagSnapshot tag = TagStore.Read(file);
                MediaInfo info = DescribeMedia(file, tag);

                var track = new LibraryTrack
                {
                    Path = file,
                    Title = info.Title,
                    Artist = info.Artist,
                    AlbumArtist = tag.AlbumArtist,
                    Album = info.Album,
                    Composer = tag.Composer,
                    ParentalRating = tag.ParentalRating,
                    Genre = info.Genre,
                    Year = info.Year,
                    Duration = info.Duration,
                    Compilation = tag.Compilation,
                    DiscNumber = ParseNumber(tag.Disc),
                    TrackNumber = ParseNumber(tag.Track)
                };

                AudioFormat? audio = AudioFormat.TryRead(file);

                if (audio is not null)
                {
                    track.BitsPerSample = audio.BitsPerSample;
                    track.SampleRate = audio.SampleRate;
                    track.Channels = audio.Channels;
                }

                FolderTags.Fill(track);
                tracks.Add(track);
            }

            return tracks;
        }

        /// <summary>
        /// <c>--albumreport &lt;report&gt; --roots "a;b"</c>: counts albums per folder with the
        /// old (title + track artist) key and with the album-group key, and names the performer
        /// each album shows.
        /// </summary>
        private void RunAlbumReport(string reportPath, string roots)
        {
            var report = new StringBuilder();
            List<string> folders = SplitRoots(roots);

            report.AppendLine("roots=" + folders.Count);

            foreach (string folder in folders)
            {
                List<LibraryTrack> tracks = ReadTracksFrom(folder);

                int oldAlbums = tracks
                    .Select(track => track.AlbumLine + "\u0001" + track.ArtistLine)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .Count();

                int newAlbums = tracks
                    .Select(track => track.AlbumKey)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .Count();

                report.AppendLine("folder=" + folder);
                report.AppendLine("  files=" + tracks.Count +
                                  " oldAlbums=" + oldAlbums +
                                  " newAlbums=" + newAlbums);

                foreach (var group in tracks.GroupBy(track => track.AlbumKey))
                {
                    LibraryTrack first = group.First();

                    report.AppendLine(
                        "  album='" + AlbumGrouping.AlbumTitle(first) + "'" +
                        " tagAlbum='" + first.AlbumLine + "'" +
                        " artist='" + AlbumGrouping.DisplayArtist(group) + "'" +
                        " tracks=" + group.Count() +
                        " albumArtist='" + (string.IsNullOrWhiteSpace(first.AlbumArtist) ? "-" : first.AlbumArtist) + "'" +
                        " compilation=" + group.Any(track => track.Compilation) +
                        " discs=" + string.Join("/", group.Select(track => track.DiscNumber).Distinct().OrderBy(n => n)));
                }

                foreach (string split in AlbumGrouping.FindDiscSuffixSplits(tracks))
                {
                    report.AppendLine("  reportedNotMerged='" + split + "'");
                }
            }

            SaveReport(reportPath, report);
            Application.Current.Shutdown();
        }

        /// <summary>
        /// <c>--albumaudit &lt;report&gt;</c>: checks every cached album against MusicBrainz and
        /// the iTunes Search API (no key, no account) and writes what it found, then exits.
        /// </summary>
        private void RunAlbumAuditReport(string reportPath)
        {
            var report = new StringBuilder();
            LibraryCache cache = LibraryStore.Load();
            IEnumerable<LibraryTrack> tracks = cache.Tracks;
            List<string> folders = SplitRoots(App.DiagnosticRoots ?? string.Empty);

            if (folders.Count > 0)
            {
                tracks = tracks.Where(track => folders.Any(folder =>
                    track.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)));
            }

            List<AlbumSnapshot> albums = AlbumAudit.Snapshot(tracks);

            if (App.DiagnosticLimit > 0)
            {
                albums = albums.Take(App.DiagnosticLimit).ToList();
            }

            AlbumAuditCache audit = AlbumAuditStore.Load();
            int queried = 0;
            string error = string.Empty;

            try
            {
                // Off the UI thread: the HTTP continuations must not wait for a blocked
                // dispatcher, which is what a synchronous wait here would cause.
                bool subset = App.DiagnosticLimit > 0 || folders.Count > 0;

                // A diagnostic asked for the report; it runs under verify so the owner's
                // saved mode cannot turn every album into "not found".
                queried = Task.Run(() =>
                    {
                        using (Metadata.MetadataMode.Scope(Metadata.MetadataMode.Verify))
                        {
                            return AlbumAudit.RefreshAsync(
                                albums, audit, null, CancellationToken.None, prune: !subset);
                        }
                    })
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            report.AppendLine("albums=" + albums.Count);
            report.AppendLine("queried=" + queried);
            report.AppendLine("cache=" + AlbumAuditStore.CacheFile);

            if (error.Length > 0)
            {
                report.AppendLine("error=" + error);
            }

            foreach (AlbumAuditEntry entry in audit.Albums
                .OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                AlbumCandidate? best = entry.Best;

                report.AppendLine("album='" + entry.Title + "'" +
                                  " artist='" + entry.Artist + "'" +
                                  " tracks=" + entry.TrackCount +
                                  " state=" + entry.State +
                                  " ms=" + entry.LookupMs +
                                  " score=" + (best?.ScoreText ?? "-") +
                                  " source=" + (best?.Provider ?? "-") +
                                  " candidate='" + (best?.Title ?? "-") + "'" +
                                  " year='" + (best?.Year ?? string.Empty) + "'" +
                                  (entry.Versions.Count > 0
                                      ? " versions='" + string.Join(" | ", entry.Versions) + "'"
                                      : string.Empty) +
                                  (entry.Note.Length > 0 ? " note='" + entry.Note + "'" : string.Empty));
            }

            report.AppendLine("verified=" + audit.Albums.Count(entry => entry.State == AlbumAuditState.Verified) +
                              " review=" + audit.Albums.Count(entry => entry.State == AlbumAuditState.Probable) +
                              " notFound=" + audit.Albums.Count(entry => entry.State == AlbumAuditState.Unmatched));

            SaveReport(reportPath, report);
            Application.Current.Shutdown();
        }

        /// <summary>
        /// <c>--tagdump &lt;report&gt; --roots "a;b"</c>: every file's tag blocks and album fields,
        /// plus per-folder value counts that expose conflicting or near-duplicate tags.
        /// </summary>
        private void RunTagDump(string reportPath, string roots)
        {
            var report = new StringBuilder();

            foreach (string folder in SplitRoots(roots))
            {
                var snapshots = new List<(string File, TagSnapshot Tag)>();

                foreach (string file in MediaFiles.FromFolder(folder, true))
                {
                    snapshots.Add((file, TagStore.Read(file)));
                }

                report.AppendLine("folder=" + folder);
                report.AppendLine("  files=" + snapshots.Count);
                report.AppendLine("  formats=" + DistinctSummary(snapshots.Select(s => s.Tag.Formats)));
                report.AppendLine("  album=" + DistinctSummary(snapshots.Select(s => s.Tag.Album)));
                report.AppendLine("  artist=" + DistinctSummary(snapshots.Select(s => s.Tag.Artist)));
                report.AppendLine("  albumArtist=" + DistinctSummary(snapshots.Select(s => s.Tag.AlbumArtist)));
                report.AppendLine("  disc=" + DistinctSummary(snapshots.Select(s => s.Tag.Disc)));
                report.AppendLine("  compilationFiles=" + snapshots.Count(s => s.Tag.Compilation));
                report.AppendLine("  tagAlbumConflicts=" + snapshots.Count(s => TagAlbumsConflict(s.Tag.TagAlbums)));
                report.AppendLine("  albumNearDuplicates=" + NearDuplicates(snapshots.Select(s => s.Tag.Album)));
                report.AppendLine("  artistNearDuplicates=" + NearDuplicates(snapshots.Select(s => s.Tag.Artist)));

                foreach ((string file, TagSnapshot tag) in snapshots)
                {
                    report.AppendLine(
                        "  file=" + Path.GetFileName(file) +
                        " formats=" + tag.Formats +
                        " album='" + tag.Album + "'" +
                        " artist='" + tag.Artist + "'" +
                        " albumArtist='" + tag.AlbumArtist + "'" +
                        " compilation=" + tag.Compilation +
                        " disc=" + tag.Disc +
                        " track=" + tag.Track +
                        " tagAlbums='" + tag.TagAlbums + "'" +
                        (tag.Error.Length > 0 ? " error='" + tag.Error + "'" : string.Empty));
                }
            }

            SaveReport(reportPath, report);
            Application.Current.Shutdown();
        }

        private static string DistinctSummary(IEnumerable<string> values, int max = 10)
        {
            List<string> distinct = values
                .Select(value => (value ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (distinct.Count == 0)
            {
                return "0 []";
            }

            string list = string.Join(" | ", distinct.Take(max));
            if (distinct.Count > max)
            {
                list += " | +" + (distinct.Count - max);
            }

            return distinct.Count + " [" + list + "]";
        }

        /// <summary>Raw spellings that differ but normalize to the same title.</summary>
        private static string NearDuplicates(IEnumerable<string> values)
        {
            List<string> spellings = values
                .Select(value => (value ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            List<string> groups = spellings
                .GroupBy(AlbumGrouping.Fold)
                .Where(group => group.Count() > 1)
                .Select(group => string.Join(" | ", group))
                .ToList();

            return groups.Count == 0 ? "none" : string.Join(" ;; ", groups);
        }

        /// <summary>True when two tag blocks in one file report different albums.</summary>
        private static bool TagAlbumsConflict(string tagAlbums)
        {
            if (string.IsNullOrWhiteSpace(tagAlbums) || !tagAlbums.Contains(" ; "))
            {
                return false;
            }

            int distinct = tagAlbums
                .Split(new[] { " ; " }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part =>
                {
                    int at = part.IndexOf("='", StringComparison.Ordinal);
                    return at >= 0 ? part.Substring(at + 2).TrimEnd('\'') : part;
                })
                .Select(AlbumGrouping.Fold)
                .Distinct()
                .Count();

            return distinct > 1;
        }

        private void WriteLibraryReport(string path)
        {
            var report = new StringBuilder();
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

            report.AppendLine("musicFolder=" + folder);

            List<string> files = MediaFiles.FromFolder(folder, true).ToList();
            report.AppendLine("found=" + files.Count);

            int limit = Math.Min(files.Count, 120);
            int withDuration = 0;
            DateTime started = DateTime.UtcNow;

            for (int i = 0; i < limit; i++)
            {
                MediaInfo info = _engine?.Describe(files[i]) ?? default;
                if (info.Duration > 0)
                {
                    withDuration++;
                }

                if (i < 3)
                {
                    report.AppendLine(
                        "sample=" + System.IO.Path.GetFileName(files[i]) +
                        " | title='" + info.Title + "'" +
                        " artist='" + info.Artist + "'" +
                        " album='" + info.Album + "'" +
                        " genre='" + info.Genre + "'" +
                        " dur=" + info.Duration.ToString("0.0"));
                }
            }

            report.AppendLine("read=" + limit + " withDuration=" + withDuration +
                              " elapsedMs=" + (int)(DateTime.UtcNow - started).TotalMilliseconds);

            try
            {
                File.WriteAllText(path, report.ToString());
            }
            catch (Exception)
            {
                // Diagnostics only.
            }
        }
    }
}
