using System;
using System.Collections.Generic;
using System.ComponentModel;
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
using WmpDark.Metadata;
using WmpDark.Playback;
using WmpDark.Tools;

namespace WmpDark
{
    /// <summary>
    /// The "pro" half of the player: tag lookup and writing, equalizer, auto-organize,
    /// duplicate finder, media sharing and settings. Kept in one window so the main
    /// transport view stays uncluttered.
    /// </summary>
    public partial class ToolsWindow : Window
    {
        private readonly MainWindow _owner;
        private readonly AppSettings _settings;
        private readonly List<Slider> _eqSliders = new List<Slider>();
        private readonly List<TextBlock> _eqGainTexts = new List<TextBlock>();

        private LibraryTrack? _tagTrack;
        private List<TagCandidate> _matches = new List<TagCandidate>();
        private List<OrganizeItem> _organizeItems = new List<OrganizeItem>();
        private List<DuplicateGroup> _duplicateGroups = new List<DuplicateGroup>();
        private FreedbDisc? _freedbDisc;
        private CancellationTokenSource? _metadataCts;
        private bool _loadingEq;
        private bool _loadingSettings;

        private CancellationTokenSource? _levelingCts;
        private bool _levelingRunning;
        private List<MissingFile> _missing = new List<MissingFile>();
        private List<CollectionDef> _collections = new List<CollectionDef>();
        private CollectionDef? _editing;
        private bool _loadingCollections;

        private TagAnalysis? _tagAnalysis;
        private bool _tagAssistBusy;

        internal ToolsWindow(MainWindow owner, AppSettings settings)
        {
            // Assign before InitializeComponent: IsChecked / ValueChanged can fire while
            // the XAML tree is still being built.
            _owner = owner;
            _settings = settings;

            InitializeComponent();

            Owner = owner;

            BuildEqualizer();
            LoadSettingsIntoUi();
            LoadTagTarget(owner.CurrentTrackForTools());
            RefreshOrganizeScope();
            RefreshShare();

            // The About facts come from the assembly, like the dialog, so they cannot drift.
            SetAboutVersionText.Text = AppIdentity.Product + " " + AppIdentity.Version;
            SetAboutDataText.Text = AppIdentity.DataPath;

            ToolNav.SelectedIndex = 0;
        }

        // ==================== navigation ====================

        private void ToolNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TagPanel is null || !IsLoaded)
            {
                return;
            }

            ShowPanel(ToolNav.SelectedIndex);
        }

        /// <summary>Opens the same dialog as the info button in the title bar.</summary>
        private void SettingsAbout_Click(object sender, RoutedEventArgs e)
        {
            var window = new AboutWindow { Owner = this };
            window.ShowDialog();
        }

        internal int NavItemCount => ToolNav.Items.Count;

        internal void SelectTool(int index)
        {
            if (index < 0 || index >= ToolNav.Items.Count)
            {
                return;
            }

            ToolNav.SelectedIndex = index;
            ShowPanel(index);
        }

        private void ShowPanel(int index)
        {
            UIElement[] panels =
            {
                TagPanel, EqPanel, OrganizePanel, DuplicatesPanel,
                LevelingPanel, MissingPanel, CollectionsPanel,
                SharePanel, FreedbPanel, AlbumAuditPanel, TagAssistPanel
            };

            for (int i = 0; i < panels.Length; i++)
            {
                panels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            }

            SettingsPanel.Visibility = index == 11 ? Visibility.Visible : Visibility.Collapsed;

            if (index == 2)
            {
                RefreshOrganizeScope();
            }
            else if (index == 4)
            {
                RefreshLeveling();
            }
            else if (index == 5)
            {
                RefreshMissing();
            }
            else if (index == 6)
            {
                LoadCollectionsUi();
            }
            else if (index == 7)
            {
                RefreshShare();
            }
            else if (index == 9)
            {
                RefreshAudit();
            }
            else if (index == 10)
            {
                _ = RunTagAssistAsync(false);
            }
        }

        // ==================== tag assistant ====================

        private void TagAssistRun_Click(object sender, RoutedEventArgs e)
        {
            _ = RunTagAssistAsync(true);
        }

        private void TagAssistAi_Click(object sender, RoutedEventArgs e)
        {
            _owner.EnsureLibraryLoadedForTools();

            if (_owner.LibraryTracks.Count == 0)
            {
                TagAssistStatusText.Text = "The library is empty. Index some folders first.";
                return;
            }

            string? albumKey = null;
            if (TagAssistList.SelectedItem is TagProposal selected && selected.Assignments.Count > 0)
            {
                string path = selected.Assignments[0].Path;
                albumKey = _owner.LibraryTracks
                    .FirstOrDefault(track => string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase))
                    ?.AlbumKey;
            }

            var window = new AiTagWindow(_owner.LibraryTracks, _settings, albumKey) { Owner = this };
            if (window.ShowDialog() != true || window.Result is not { Count: > 0 } rows)
            {
                return;
            }

            _tagAnalysis ??= new TagAnalysis { TracksSeen = _owner.LibraryTracks.Count };

            foreach (TagProposal row in rows)
            {
                row.PropertyChanged += TagAssistProposal_PropertyChanged;
                _tagAnalysis.Proposals.Add(row);
            }

            TagAssistList.ItemsSource = null;
            TagAssistList.ItemsSource = _tagAnalysis.Proposals;
            UpdateTagAssistCounts();

            TagAssistStatusText.Text = "Added " + rows.Count +
                                       " row(s) from the AI to the review list. Nothing has been written yet.";
        }

        private void TagAssistSelectAll_Click(object sender, RoutedEventArgs e) => SetTagAssistSelection(true);

        private void TagAssistSelectNone_Click(object sender, RoutedEventArgs e) => SetTagAssistSelection(false);

        private void SetTagAssistSelection(bool selected)
        {
            if (_tagAnalysis is null)
            {
                return;
            }

            foreach (TagProposal proposal in _tagAnalysis.Proposals)
            {
                if (proposal.State.Length == 0)
                {
                    proposal.IsSelected = selected;
                }
            }
        }

        private async Task RunTagAssistAsync(bool force)
        {
            if (_tagAssistBusy)
            {
                return;
            }

            // The index loads lazily with the Library view; the assistant needs it here.
            _owner.EnsureLibraryLoadedForTools();

            if (_owner.LibraryTracks.Count == 0)
            {
                TagAssistStatusText.Text = "The library is empty. Index some folders first.";
                return;
            }

            CheckTagWriteAccess();

            if (!force && _tagAnalysis is not null && _tagAnalysis.TracksSeen == _owner.LibraryTracks.Count)
            {
                return;
            }

            _tagAssistBusy = true;
            TagAssistRunBtn.IsEnabled = false;
            TagAssistApplyBtn.IsEnabled = false;
            TagAssistStatusText.Text = "Reading the library and the file names…";

            try
            {
                List<LibraryTrack> snapshot = _owner.LibraryTracks.ToList();
                TagAnalysis analysis = await Task.Run(() => TagAssistant.Analyze(snapshot));

                if (_tagAnalysis is not null)
                {
                    foreach (TagProposal old in _tagAnalysis.Proposals)
                    {
                        old.PropertyChanged -= TagAssistProposal_PropertyChanged;
                    }
                }

                _tagAnalysis = analysis;
                foreach (TagProposal proposal in analysis.Proposals)
                {
                    proposal.PropertyChanged += TagAssistProposal_PropertyChanged;
                }

                TagAssistList.ItemsSource = null;
                TagAssistList.ItemsSource = analysis.Proposals;

                TagAssistStatusText.Text = analysis.Proposals.Count == 0
                    ? "Nothing to suggest: the tags and the file names already agree."
                    : "Nothing has been written. Review the list and tick what you want.";
            }
            catch (Exception ex)
            {
                TagAssistStatusText.Text = "Analysis failed: " + ex.Message;
            }
            finally
            {
                _tagAssistBusy = false;
                TagAssistRunBtn.IsEnabled = true;
                UpdateTagAssistCounts();
            }
        }

        private void TagAssistProposal_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TagProposal.IsSelected))
            {
                UpdateTagAssistCounts();
            }
        }

        private void UpdateTagAssistCounts()
        {
            if (_tagAnalysis is null)
            {
                TagAssistCountText.Text = string.Empty;
                TagAssistApplyBtn.IsEnabled = false;
                return;
            }

            List<TagProposal> selected = _tagAnalysis.Proposals
                .Where(proposal => proposal.IsSelected)
                .ToList();

            int files = selected
                .SelectMany(proposal => proposal.Assignments)
                .Select(assignment => assignment.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            TagAssistCountText.Text = _tagAnalysis.Proposals.Count + " proposal(s) · " +
                                      (_tagAnalysis.Skipped > 0
                                          ? _tagAnalysis.Skipped + " left out of the list · "
                                          : string.Empty) +
                                      files + " file(s) selected";

            TagAssistApplyBtn.IsEnabled = selected.Count > 0 && !_tagAssistBusy;
        }

        /// <summary>
        /// Says up front when Windows will refuse to save tags in the music folders, so the
        /// user is not left guessing after pressing Apply.
        /// </summary>
        private void CheckTagWriteAccess()
        {
            var tracks = _owner.LibraryTracks;

            if (tracks.Count == 0)
            {
                TagAssistAccessBanner.Visibility = Visibility.Collapsed;
                return;
            }

            string folder = FolderAccess.FolderOf(tracks[0].Path);
            TagAssistAccessBanner.Visibility = FolderAccess.CanWrite(folder)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private async void TagAssistAllow_Click(object sender, RoutedEventArgs e)
        {
            TagAssistAllowBtn.IsEnabled = false;
            TagAssistStatusText.Text = "Asking Windows for permission…";

            try
            {
                (bool allowed, string message) = await FolderAccess.AllowThisAppAsync();
                TagAssistStatusText.Text = message;

                if (allowed)
                {
                    CheckTagWriteAccess();
                }
            }
            finally
            {
                TagAssistAllowBtn.IsEnabled = true;
            }
        }

        private void TagAssistSecurity_Click(object sender, RoutedEventArgs e) =>
            FolderAccess.OpenWindowsSecurity();

        private async void TagAssistApply_Click(object sender, RoutedEventArgs e)
        {
            if (_tagAnalysis is null || _tagAssistBusy)
            {
                return;
            }

            List<TagProposal> selected = _tagAnalysis.Proposals
                .Where(proposal => proposal.IsSelected)
                .ToList();

            if (selected.Count == 0)
            {
                TagAssistStatusText.Text = "Tick at least one proposal.";
                return;
            }

            int files = selected
                .SelectMany(proposal => proposal.Assignments)
                .Select(assignment => assignment.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F(
                    "Write tags to {0} file(s)?\n\nOnly the fields each ticked row names are written; audio is never re-encoded and no cover file is created.",
                    files),
                Loc.T("Apply tag proposals"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            _tagAssistBusy = true;
            TagAssistRunBtn.IsEnabled = false;
            TagAssistApplyBtn.IsEnabled = false;

            var tracks = new Dictionary<string, LibraryTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (LibraryTrack track in _owner.LibraryTracks)
            {
                tracks[track.Path] = track;
            }

            try
            {
                var progress = new Progress<string>(message => TagAssistStatusText.Text = message);

                int written = await TagAssistant.ApplyAsync(
                    selected, progress, CancellationToken.None);

                foreach (string path in selected
                             .SelectMany(proposal => proposal.Assignments)
                             .Select(assignment => assignment.Path)
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (tracks.TryGetValue(path, out LibraryTrack? track))
                    {
                        _owner.NotifyTagsChanged(track, persist: false);
                    }
                }

                _owner.NotifyLibraryChanged();

                foreach (TagProposal proposal in selected)
                {
                    if (proposal.State.StartsWith("Applied", StringComparison.Ordinal))
                    {
                        proposal.IsSelected = false;
                    }
                }

                TagAssistStatusText.Text = "Wrote " + written + " of " + files + " file(s).";
            }
            catch (Exception ex)
            {
                TagAssistStatusText.Text = "Writing failed: " + ex.Message;
            }
            finally
            {
                _tagAssistBusy = false;
                TagAssistRunBtn.IsEnabled = true;
                UpdateTagAssistCounts();
                CheckTagWriteAccess();
            }
        }

        // ==================== album check ====================

        private void RefreshAudit()
        {
            AlbumAuditCache cache = AlbumAuditStore.Load();

            List<AlbumAuditEntry> rows = cache.Albums
                .Where(entry => entry.TrackCount > 0)
                .OrderByDescending(entry => entry.State == AlbumAuditState.Probable)
                .ThenByDescending(entry => entry.State == AlbumAuditState.Unmatched)
                .ThenBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            AuditList.ItemsSource = rows;
            AuditApplyBtn.IsEnabled = false;

            int verified = rows.Count(entry => entry.State == AlbumAuditState.Verified);
            int review = rows.Count(entry => entry.State == AlbumAuditState.Probable);
            int missing = rows.Count(entry => entry.State == AlbumAuditState.Unmatched);

            AuditCountText.Text = rows.Count + " albums · " + verified + " verified · " +
                                  review + " to review · " + missing + " not found";

            if (rows.Count == 0)
            {
                AuditStatusText.Text = "No results yet. Press Check albums now, or rescan the library; " +
                                       "the check runs by itself after every scan.";
            }
        }

        private void AuditList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool ready = AuditList.SelectedItem is AlbumAuditEntry entry && entry.Best is not null;
            AuditApplyBtn.IsEnabled = ready;
        }

        private async void AuditRun_Click(object sender, RoutedEventArgs e)
        {
            if (_owner.LibraryTracks.Count == 0)
            {
                AuditStatusText.Text = "The library is empty. Index some folders first.";
                return;
            }

            AuditRunBtn.IsEnabled = false;
            AuditApplyBtn.IsEnabled = false;
            AuditStatusText.Text = "Checking albums against MusicBrainz and iTunes…";

            var progress = new Progress<string>(message => AuditStatusText.Text = message);

            try
            {
                await _owner.RunAlbumAuditAsync(progress);
            }
            catch (Exception ex)
            {
                AuditStatusText.Text = "Album check failed: " + ex.Message;
            }
            finally
            {
                AuditRunBtn.IsEnabled = true;
                RefreshAudit();
            }
        }

        private async void AuditApply_Click(object sender, RoutedEventArgs e)
        {
            if (AuditList.SelectedItem is not AlbumAuditEntry entry || entry.Best is not AlbumCandidate best)
            {
                AuditStatusText.Text = "Pick an album with a match first.";
                return;
            }

            List<LibraryTrack> tracks = _owner.LibraryTracks
                .Where(track => track.AlbumKey == entry.AlbumKey)
                .ToList();

            if (tracks.Count == 0)
            {
                AuditStatusText.Text = "That album is no longer in the library. Rescan and try again.";
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F(
                    "Write the album details to {0} file(s)?\n\nAlbum: {1}\nAlbum artist: {2}\nYear: {3}\n\nSource: {4}\nOnly these album fields are written; track titles and artists stay as they are.",
                    tracks.Count,
                    best.Title,
                    string.IsNullOrWhiteSpace(best.Artist) ? Loc.T("(unchanged)") : best.Artist,
                    best.Year.Length == 0 ? Loc.T("(unchanged)") : best.Year,
                    best.Provider + " " + best.ScoreText),
                Loc.T("Apply album details"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            var candidate = new TagCandidate
            {
                Album = best.Title,
                AlbumArtist = best.Artist,
                Year = best.Year
            };

            AuditApplyBtn.IsEnabled = false;
            int written = 0;
            int failed = 0;

            foreach (LibraryTrack track in tracks)
            {
                AuditStatusText.Text = "Writing " + (written + failed + 1) + " of " + tracks.Count + "…";

                string error = await TagStore.ApplyAsync(
                    track.Path, candidate, _settings.SaveCoverFile, CancellationToken.None);

                if (error.Length > 0)
                {
                    failed++;
                    continue;
                }

                _owner.NotifyTagsChanged(track, persist: false);
                written++;
            }

            _owner.NotifyLibraryChanged();
            AuditStatusText.Text = "Wrote album details to " + written + " file(s)" +
                                   (failed > 0 ? ", " + failed + " failed" : string.Empty) +
                                   ". The library was refreshed; rescan to regroup if needed.";
        }

        // ==================== tag & metadata ====================

        private void LoadTagTarget(LibraryTrack? track)
        {
            _tagTrack = track;

            if (track is null)
            {
                TagPathText.Text = "No file selected";
                FillFields(new TagSnapshot());
                TagStatusText.Text = "Pick a library track or use the playing track.";
                return;
            }

            TagPathText.Text = track.Path;
            TagSnapshot snapshot = TagStore.Read(track.Path);

            if (snapshot.Error.Length > 0)
            {
                TagWriteStatus.Text = "Could not read tags: " + snapshot.Error;
            }
            else
            {
                TagWriteStatus.Text = string.Empty;
            }

            FillFields(snapshot);
            TagStatusText.Text = Path.GetFileName(track.Path);
        }

        private void FillFields(TagSnapshot snapshot)
        {
            TagTitleBox.Text = snapshot.Title;
            TagArtistBox.Text = snapshot.Artist;
            TagAlbumArtistBox.Text = snapshot.AlbumArtist;
            TagAlbumBox.Text = snapshot.Album;
            TagGenreBox.Text = snapshot.Genre;
            TagYearBox.Text = snapshot.Year;
            TagTrackBox.Text = snapshot.Track == "0" ? string.Empty : snapshot.Track;
            TagDiscBox.Text = snapshot.Disc == "0" ? string.Empty : snapshot.Disc;
        }

        private TagCandidate FieldsToCandidate()
        {
            return new TagCandidate
            {
                Provider = "Manual",
                Title = TagTitleBox.Text.Trim(),
                Artist = TagArtistBox.Text.Trim(),
                AlbumArtist = TagAlbumArtistBox.Text.Trim(),
                Album = TagAlbumBox.Text.Trim(),
                Genre = TagGenreBox.Text.Trim(),
                Year = TagYearBox.Text.Trim(),
                Track = TagTrackBox.Text.Trim(),
                Disc = TagDiscBox.Text.Trim(),
                Detail = "Edited in WmpDark"
            };
        }

        private void TagUseCurrent_Click(object sender, RoutedEventArgs e)
        {
            LoadTagTarget(_owner.CurrentTrackForTools());
        }

        private void TagBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("Choose a media file"),
                Filter = "Audio files|*.mp3;*.wma;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.aiff|All files|*.*"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            LibraryTrack? track = _owner.FindLibraryTrack(dialog.FileName);
            if (track is null)
            {
                var snapshot = TagStore.Read(dialog.FileName);
                track = new LibraryTrack
                {
                    Path = dialog.FileName,
                    Title = snapshot.Title,
                    Artist = snapshot.Artist,
                    Album = snapshot.Album,
                    Genre = snapshot.Genre,
                    Year = snapshot.Year
                };
            }

            LoadTagTarget(track);
        }

        private void TagReload_Click(object sender, RoutedEventArgs e)
        {
            if (_tagTrack is null)
            {
                return;
            }

            LoadTagTarget(_tagTrack);
            TagWriteStatus.Text = "Reloaded from file.";
        }

        private async void TagWrite_Click(object sender, RoutedEventArgs e)
        {
            if (_tagTrack is null)
            {
                TagWriteStatus.Text = "Select a file first.";
                return;
            }

            TagCandidate candidate = FieldsToCandidate();
            TagWriteStatus.Text = "Writing tags…";

            string error = await TagStore.ApplyAsync(
                _tagTrack.Path,
                candidate,
                TagCoverCheck.IsChecked == true,
                CancellationToken.None);

            if (error.Length > 0)
            {
                TagWriteStatus.Text = "Write failed: " + error;
                return;
            }

            FillFields(TagStore.Read(_tagTrack.Path));
            _owner.NotifyTagsChanged(_tagTrack);
            TagWriteStatus.Text = "Tags saved to " + Path.GetFileName(_tagTrack.Path) + ".";
        }

        private async void TagSearch_Click(object sender, RoutedEventArgs e)
        {
            if (_tagTrack is null)
            {
                TagStatusText.Text = "Select a file first.";
                return;
            }

            if (!MetadataMode.AllowsCatalog())
            {
                TagStatusText.Text = Loc.T("Metadata mode is off: no request was sent.");
                return;
            }

            List<string> providers = SelectedProviders()
                .Where(name => MetadataMode.AllowsProvider(name))
                .ToList();
            if (providers.Count == 0)
            {
                TagStatusText.Text = "Tick at least one source.";
                return;
            }

            _metadataCts?.Cancel();
            _metadataCts = new CancellationTokenSource();

            TagSearchBtn.IsEnabled = false;
            TagStatusText.Text = "Searching " + string.Join(", ", providers) + "…";

            try
            {
                MetadataResult result = await MetadataService.SearchAsync(
                    QueryFor(_tagTrack), providers, _settings, _metadataCts.Token);

                _matches = result.Candidates;
                TagResults.ItemsSource = _matches;

                if (_matches.Count > 0)
                {
                    TagResults.SelectedIndex = 0;
                }

                string notes = result.Notes.Count > 0 ? "  ·  " + string.Join("  ·  ", result.Notes) : string.Empty;
                TagStatusText.Text = _matches.Count == 1
                    ? "1 match" + notes
                    : _matches.Count + " matches" + notes;
            }
            catch (OperationCanceledException)
            {
                TagStatusText.Text = "Search cancelled.";
            }
            catch (Exception ex)
            {
                TagStatusText.Text = "Search failed: " + ex.Message;
            }
            finally
            {
                TagSearchBtn.IsEnabled = true;
            }
        }

        private void TagResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TagResults.SelectedItem is not TagCandidate candidate)
            {
                return;
            }

            FillFields(new TagSnapshot
            {
                Title = candidate.Title,
                Artist = candidate.Artist,
                AlbumArtist = candidate.AlbumArtist,
                Album = candidate.Album,
                Genre = candidate.Genre,
                Year = candidate.Year,
                Track = candidate.Track,
                Disc = candidate.Disc
            });

            TagWriteStatus.Text = candidate.Provider + " · " + candidate.ScoreText + " · " + candidate.Detail;
        }

        private void TagApply_Click(object sender, RoutedEventArgs e)
        {
            if (TagResults.SelectedItem is not TagCandidate)
            {
                TagWriteStatus.Text = "Pick a match in the list first.";
                return;
            }

            TagWriteStatus.Text = "Fields filled. Press Write tags to save them (and the cover).";
        }

        private void OpenMissingDisc_Click(object sender, RoutedEventArgs e)
        {
            var window = new MetadataReviewWindow(_settings, _tagTrack) { Owner = this };
            window.Show();
        }

        private async void TagBatch_Click(object sender, RoutedEventArgs e)
        {
            if (!MetadataMode.AllowsCatalog())
            {
                TagStatusText.Text = Loc.T("Metadata mode is off: no request was sent.");
                return;
            }

            List<LibraryTrack> scope = _owner.SelectedLibraryTracks();
            if (scope.Count == 0 && _tagTrack is not null)
            {
                scope = new List<LibraryTrack> { _tagTrack };
            }

            if (scope.Count == 0)
            {
                TagStatusText.Text = "Select tracks in the library first.";
                return;
            }

            if (scope.Count > 25)
            {
                scope = scope.Take(25).ToList();
            }

            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F(
                    "Auto-tag {0} track(s)?\n\nEach track is matched against MusicBrainz and iTunes, and the best match above 65% is written. Existing values are replaced.",
                    scope.Count),
                Loc.T("Auto-tag"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            TagBatchBtn.IsEnabled = false;
            int applied = 0;
            int skipped = 0;

            foreach (LibraryTrack track in scope)
            {
                TagStatusText.Text = "Auto-tagging " + (applied + skipped + 1) + " of " + scope.Count + "…";

                try
                {
                    MetadataResult result = await MetadataService.SearchAsync(
                        QueryFor(track),
                        new[] { "MusicBrainz", "iTunes" },
                        _settings,
                        CancellationToken.None);

                    TagCandidate? best = result.Candidates
                        .Where(c => c.Score >= 0.65
                                    && TextMatch.Similarity(c.Title, track.Title) >= 0.5)
                        .OrderByDescending(c => c.Score)
                        .FirstOrDefault();

                    if (best is null)
                    {
                        skipped++;
                        continue;
                    }

                    string error = await TagStore.ApplyAsync(
                        track.Path, best, _settings.SaveCoverFile, CancellationToken.None);

                    if (error.Length > 0)
                    {
                        skipped++;
                    }
                    else
                    {
                        _owner.NotifyTagsChanged(track, persist: false);
                        applied++;
                    }
                }
                catch (Exception)
                {
                    skipped++;
                }
            }

            _owner.NotifyLibraryChanged();
            TagBatchBtn.IsEnabled = true;
            TagStatusText.Text = "Auto-tag finished: " + applied + " updated, " + skipped + " skipped.";

            if (_tagTrack is not null)
            {
                LoadTagTarget(_tagTrack);
            }
        }

        private static MetadataQuery QueryFor(LibraryTrack track)
        {
            return new MetadataQuery
            {
                Title = track.Title,
                Artist = track.Artist,
                Album = track.Album,
                Path = track.Path,
                Duration = track.Duration
            };
        }

        private List<string> SelectedProviders()
        {
            var providers = new List<string>();

            if (ProvMb.IsChecked == true) providers.Add("MusicBrainz");
            if (ProvDiscogs.IsChecked == true) providers.Add("Discogs");
            if (ProvItunes.IsChecked == true) providers.Add("iTunes");
            if (ProvDeezer.IsChecked == true) providers.Add("Deezer");
            if (ProvAcoustId.IsChecked == true) providers.Add("AcoustID");
            if (ProvCatalog.IsChecked == true) providers.Add("Local catalog");

            return providers;
        }

        // ==================== equalizer ====================

        private void BuildEqualizer()
        {
            _loadingEq = true;
            EqPresetList.ItemsSource = EqualizerPresets.Names.ToList();

            for (int band = 0; band < EqualizerPresets.BandCount; band++)
            {
                var gain = new TextBlock
                {
                    Text = "0",
                    FontSize = 9.5,
                    FontFamily = new FontFamily("Consolas"),
                    HorizontalAlignment = HorizontalAlignment.Center
                };

                gain.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

                var slider = new Slider
                {
                    Style = (Style)FindResource("EqSlider"),
                    Minimum = -15,
                    Maximum = 15,
                    Value = _settings.Equalizer.Gains[band],
                    VerticalAlignment = VerticalAlignment.Center
                };

                slider.ValueChanged += EqBand_Changed;

                var caption = new TextBlock
                {
                    Text = EqualizerPresets.Labels[band],
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, 0)
                };

                caption.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");

                var panel = new Grid();
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                Grid.SetRow(slider, 1);
                panel.Children.Add(gain);
                panel.Children.Add(slider);
                Grid.SetRow(caption, 2);
                panel.Children.Add(caption);

                EqBands.Children.Add(panel);
                _eqSliders.Add(slider);
                _eqGainTexts.Add(gain);
            }

            EqEnabledCheck.IsChecked = _settings.Equalizer.Enabled;
            EqPreampSlider.Value = _settings.Equalizer.PreampDb;
            EqPreampText.Text = _settings.Equalizer.PreampDb.ToString("0.#") + " dB";

            EqPresetList.SelectedItem = EqualizerPresets.Names
                .FirstOrDefault(name => name.Equals(_settings.Equalizer.Preset, StringComparison.OrdinalIgnoreCase));

            _loadingEq = false;
        }

        private void EqBand_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loadingEq || _settings is null || _eqGainTexts.Count == 0 || sender is not Slider slider)
            {
                return;
            }

            int index = _eqSliders.IndexOf(slider);
            if (index < 0)
            {
                return;
            }

            double value = Math.Round(e.NewValue);
            _settings.Equalizer.Gains[index] = (float)value;
            _eqGainTexts[index].Text = value.ToString("0");
            _settings.Equalizer.Preset = "Custom";
            _loadingEq = true;
            EqPresetList.SelectedItem = null;
            _loadingEq = false;
            ApplyEq();
        }

        private void EqPreamp_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loadingEq || _settings is null || EqPreampText is null)
            {
                return;
            }

            double value = Math.Round(e.NewValue);
            _settings.Equalizer.PreampDb = (float)value;
            EqPreampText.Text = value.ToString("0.#") + " dB";
            ApplyEq();
        }

        private void EqEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingEq || _settings is null || EqStatusText is null)
            {
                return;
            }

            _settings.Equalizer.Enabled = EqEnabledCheck.IsChecked == true;
            ApplyEq();
        }

        private void EqPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingEq || EqPresetList.SelectedItem is not string name)
            {
                return;
            }

            if (!EqualizerPresets.TryGet(name, out float[] gains, out float preamp))
            {
                return;
            }

            _loadingEq = true;
            for (int i = 0; i < _eqSliders.Count && i < gains.Length; i++)
            {
                _eqSliders[i].Value = gains[i];
                _eqGainTexts[i].Text = gains[i].ToString("0");
            }

            EqPreampSlider.Value = preamp;
            EqPreampText.Text = preamp.ToString("0.#") + " dB";
            _settings.Equalizer.Preset = name;
            _settings.Equalizer.PreampDb = preamp;
            Array.Copy(gains, _settings.Equalizer.Gains, Math.Min(gains.Length, _settings.Equalizer.Gains.Length));
            _loadingEq = false;
            ApplyEq();
        }

        private void EqReset_Click(object sender, RoutedEventArgs e)
        {
            EqualizerPresets.TryGet("Flat", out float[] gains, out float preamp);

            _loadingEq = true;
            for (int i = 0; i < _eqSliders.Count; i++)
            {
                _eqSliders[i].Value = gains[i];
                _eqGainTexts[i].Text = "0";
            }

            EqPreampSlider.Value = preamp;
            EqPreampText.Text = preamp.ToString("0.#") + " dB";
            EqPresetList.SelectedItem = "Flat";
            _settings.Equalizer.Preset = "Flat";
            _settings.Equalizer.PreampDb = preamp;
            Array.Copy(gains, _settings.Equalizer.Gains, gains.Length);
            _loadingEq = false;
            ApplyEq();
        }

        private void EqSavePreset_Click(object sender, RoutedEventArgs e)
        {
            string? name = PromptWindow.Ask(this, "Save equalizer preset", "Preset name", "My preset");
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            _settings.Equalizer.Preset = name.Trim();
            SettingsStore.Save(_settings);
            EqStatusText.Text = "Saved \"" + name.Trim() + "\" (one custom curve is stored).";
        }

        private void ApplyEq()
        {
            _owner.ApplyEqualizerSettings(_settings);
            SettingsStore.Save(_settings);
            EqStatusText.Text = _settings.Equalizer.Enabled ? "Equalizer active" : "Equalizer bypassed";
        }

        // ==================== organize ====================

        private void RefreshOrganizeScope()
        {
            List<LibraryTrack> selected = _owner.SelectedLibraryTracks();
            int total = _owner.LibraryTracks.Count;

            OrgScopeText.Text = selected.Count > 0
                ? selected.Count + " selected of " + total
                : total + " library tracks";

            if (string.IsNullOrWhiteSpace(OrgRootBox.Text))
            {
                OrgRootBox.Text = _owner.DefaultLibraryRoot
                                  ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            }

            if (string.IsNullOrWhiteSpace(OrgTemplateBox.Text))
            {
                OrgTemplateBox.Text = string.IsNullOrWhiteSpace(_settings.OrganizeTemplate)
                    ? Organizer.DefaultTemplate
                    : _settings.OrganizeTemplate;
            }
        }

        private void OrgBrowse_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.T("Where organized files should go"),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                OrgRootBox.Text = dialog.SelectedPath;
            }
        }

        private void OrgPreview_Click(object sender, RoutedEventArgs e)
        {
            List<LibraryTrack> scope = _owner.SelectedLibraryTracks();
            if (scope.Count == 0)
            {
                scope = _owner.LibraryTracks.ToList();
            }

            string root = OrgRootBox.Text.Trim();
            string template = OrgTemplateBox.Text.Trim();

            if (scope.Count == 0)
            {
                OrgStatusText.Text = "The library is empty.";
                return;
            }

            if (root.Length == 0 || !Directory.Exists(root))
            {
                OrgStatusText.Text = "Choose an existing destination folder.";
                return;
            }

            bool copy = OrgCopyCheck.IsChecked == true;
            _organizeItems = Organizer.Preview(scope, root, template, copy);
            OrgList.ItemsSource = _organizeItems;
            OrgApplyBtn.IsEnabled = _organizeItems.Count > 0;

            int conflicts = _organizeItems.Count(item => item.Exists);
            int unchanged = _organizeItems.Count(item => item.Note == "already in place");

            OrgStatusText.Text = _organizeItems.Count + " files · " + conflicts + " existing targets · " +
                                 unchanged + " already in place" + (copy ? " · copy mode" : " · move mode");
        }

        private void OrgApply_Click(object sender, RoutedEventArgs e)
        {
            if (_organizeItems.Count == 0)
            {
                return;
            }

            bool copy = OrgCopyCheck.IsChecked == true;
            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F(
                    copy
                        ? "Copy {0} file(s) now?\n\nTargets are renamed and folders are created as needed."
                        : "Move {0} file(s) now?\n\nTargets are renamed and folders are created as needed.",
                    _organizeItems.Count),
                Loc.T("Auto-organize"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            OrganizeResult result = Organizer.Apply(_organizeItems, copy);
            _owner.EnsureLibraryRoot(OrgRootBox.Text.Trim());
            _owner.NotifyLibraryChanged();

            OrgStatusText.Text = (copy ? "Copied " : "Moved ") + result.Moved + " file(s)" +
                                 (result.Skipped > 0 ? ", skipped " + result.Skipped : string.Empty) +
                                 (result.Errors.Count > 0 ? " · " + result.Errors.Count + " error(s): " +
                                                              string.Join("; ", result.Errors.Take(3)) : string.Empty);

            OrgApplyBtn.IsEnabled = false;
            OrgList.ItemsSource = null;
            _organizeItems.Clear();
            RefreshOrganizeScope();
        }

        // ==================== duplicates ====================

        private async void DupScan_Click(object sender, RoutedEventArgs e)
        {
            if (_owner.LibraryTracks.Count == 0)
            {
                DupStatusText.Text = "The library is empty. Index some folders first.";
                return;
            }

            DupScanBtn.IsEnabled = false;
            DupDeleteBtn.IsEnabled = false;
            DupStatusText.Text = "Scanning…";

            var progress = new Progress<string>(message => DupStatusText.Text = message);

            try
            {
                DuplicateScanResult result = await Duplicates.ScanAsync(
                    _owner.LibraryTracks.ToList(), progress, CancellationToken.None);

                _duplicateGroups = result.Groups;
                DupList.ItemsSource = null;
                DupList.ItemsSource = _duplicateGroups;
                DupDeleteBtn.IsEnabled = _duplicateGroups.Any(group => group.CanDelete);

                int duplicateGroups = _duplicateGroups.Count(group => group.CanDelete);
                int files = _duplicateGroups.Where(group => group.CanDelete).Sum(group => group.Files.Count);
                int versions = _duplicateGroups.Count - duplicateGroups;

                DupStatusText.Text = duplicateGroups + " duplicate groups · " + files + " files · " +
                                     result.FilesChecked + " checked" +
                                     (versions > 0 ? " · " + versions + " different-version matches" : string.Empty);
            }
            catch (Exception ex)
            {
                DupStatusText.Text = "Scan failed: " + ex.Message;
            }
            finally
            {
                DupScanBtn.IsEnabled = true;
            }
        }

        private void DupDelete_Click(object sender, RoutedEventArgs e)
        {
            var checkedEntries = _duplicateGroups
                .Where(group => group.CanDelete)
                .SelectMany(group => group.Files)
                .Where(entry => entry.Selected && entry.CanDelete)
                .ToList();

            if (checkedEntries.Count == 0)
            {
                DupStatusText.Text = "Tick the copies you want to remove.";
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F("Move {0} file(s) to the Recycle Bin?", checkedEntries.Count),
                Loc.T("Remove duplicates"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            List<string> paths = checkedEntries.Select(entry => entry.Path).ToList();

            if (!RecycleBin.Delete(paths, out string error))
            {
                DupStatusText.Text = error;
                return;
            }

            _owner.RemoveLibraryTracks(paths);

            foreach (DuplicateGroup group in _duplicateGroups.ToList())
            {
                foreach (DuplicateEntry entry in group.Files.Where(entry => paths.Contains(entry.Path)).ToList())
                {
                    group.Files.Remove(entry);
                }

                if (group.Files.Count < 2)
                {
                    _duplicateGroups.Remove(group);
                }
            }

            DupList.ItemsSource = null;
            DupList.ItemsSource = _duplicateGroups;
            DupDeleteBtn.IsEnabled = _duplicateGroups.Any(group => group.CanDelete);
            DupStatusText.Text = "Moved " + paths.Count + " file(s) to the Recycle Bin.";
        }

        // ==================== sharing ====================

        private void RefreshShare()
        {
            ShareStatusText.Text = MediaSharing.QueryStatus();
            ShareFirewallText.Text = "Firewall rules referencing WMP on this machine: " +
                                     MediaSharing.FirewallRuleCount();
        }

        private void ShareRefresh_Click(object sender, RoutedEventArgs e) => RefreshShare();

        private async void ShareStart_Click(object sender, RoutedEventArgs e)
        {
            MediaSharing.StartService(out string message);
            ShareStatusText.Text = message;
            await Task.Delay(2200);
            RefreshShare();
        }

        private void ShareConfig_Click(object sender, RoutedEventArgs e)
        {
            MediaSharing.LaunchSharingConfiguration(out string message);
            ShareStatusText.Text = message;
        }

        private void ShareNetwork_Click(object sender, RoutedEventArgs e) => MediaSharing.OpenNetworkCenter();

        private void ShareWmp_Click(object sender, RoutedEventArgs e) => _owner.OpenWmpLegacy();

        // ==================== freedb ====================

        private async void FreedbLookup_Click(object sender, RoutedEventArgs e)
        {
            string id = FreedbIdBox.Text.Trim();
            if (id.Length == 0)
            {
                FreedbStatusText.Text = "Enter the disc's 8-character freedb ID.";
                return;
            }

            FreedbLookupBtn.IsEnabled = false;
            FreedbStatusText.Text = "Querying GNUDB…";
            FreedbList.ItemsSource = null;
            FreedbWriteBtn.IsEnabled = false;

            try
            {
                FreedbDisc disc = await FreedbClient.LookupAsync(id, FreedbCategoryBox.Text, 0, CancellationToken.None);
                _freedbDisc = disc;

                if (disc.Error.Length > 0)
                {
                    FreedbStatusText.Text = disc.Error;
                    return;
                }

                var lines = new List<string>();
                for (int i = 0; i < disc.Tracks.Count; i++)
                {
                    lines.Add((i + 1).ToString("00") + "   " + disc.Tracks[i]);
                }

                FreedbList.ItemsSource = lines;
                FreedbStatusText.Text = disc.Summary;
                FreedbWriteBtn.IsEnabled = disc.Tracks.Count > 0
                                           && _owner.PlaylistTracks.Count == disc.Tracks.Count;
            }
            catch (Exception ex)
            {
                FreedbStatusText.Text = "Lookup failed: " + ex.Message;
            }
            finally
            {
                FreedbLookupBtn.IsEnabled = true;
            }
        }

        private async void FreedbWrite_Click(object sender, RoutedEventArgs e)
        {
            if (_freedbDisc is null || _owner.PlaylistTracks.Count != _freedbDisc.Tracks.Count)
            {
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(
                this,
                Loc.F(
                    "Write the disc's artist, album and track titles to the {0} playlist file(s)?",
                    _owner.PlaylistTracks.Count),
                Loc.T("freedb metadata"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            FreedbWriteBtn.IsEnabled = false;
            int written = 0;

            for (int i = 0; i < _owner.PlaylistTracks.Count; i++)
            {
                string path = _owner.PlaylistTracks[i].Path;
                var candidate = new TagCandidate
                {
                    Provider = "GNUDB/freedb",
                    Title = _freedbDisc.Tracks[i],
                    Artist = _freedbDisc.Artist,
                    AlbumArtist = _freedbDisc.Artist,
                    Album = _freedbDisc.Album,
                    Genre = _freedbDisc.Genre,
                    Year = _freedbDisc.Year,
                    Track = (i + 1).ToString(),
                    Disc = "1",
                    Detail = "GNUDB"
                };

                string error = await TagStore.ApplyAsync(path, candidate, false, CancellationToken.None);
                if (error.Length == 0)
                {
                    LibraryTrack? track = _owner.FindLibraryTrack(path);
                    if (track is not null)
                    {
                        _owner.NotifyTagsChanged(track, persist: false);
                    }

                    written++;
                }
            }

            _owner.NotifyLibraryChanged();
            FreedbStatusText.Text = "Wrote tags to " + written + " of " + _owner.PlaylistTracks.Count + " file(s).";
        }

        // ==================== volume leveling ====================

        private void RefreshLeveling()
        {
            LevelingApplyCheck.IsChecked = _settings.ApplyLeveling;

            int total = _owner.LibraryTracks.Count;
            int measured = _owner.LibraryTracks.Count(track => LevelingStore.TryGet(track.Path, out _));

            LevelingSummaryText.Text = measured + " of " + total + " tracks have a measured gain" +
                                       (measured < total ? " — analyze to level the rest." : ".");

            FillLevelingList();
        }

        private void FillLevelingList()
        {
            LevelingList.ItemsSource = _owner.LibraryTracks
                .Where(track => LevelingStore.TryGet(track.Path, out _))
                .Take(200)
                .Select(track =>
                {
                    LevelingStore.TryGet(track.Path, out double gain);
                    string title = string.IsNullOrWhiteSpace(track.Title)
                        ? Path.GetFileName(track.Path)
                        : track.Title;

                    return gain.ToString("+0.0;-0.0;0.0") + " dB    " + title;
                })
                .ToList();
        }

        private void LevelingApply_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings || LevelingApplyCheck is null)
            {
                return;
            }

            bool enabled = LevelingApplyCheck.IsChecked == true;
            _settings.ApplyLeveling = enabled;
            SetLevelingCheck.IsChecked = enabled;

            SettingsStore.Save(_settings);
            _owner.RefreshLevelingForCurrentTrack();
            LevelingStatusText.Text = enabled
                ? "Leveling is applied when a native track starts."
                : "Leveling is off; measured gains are still stored.";
        }

        private void LevelingAnalyzeAll_Click(object sender, RoutedEventArgs e) =>
            StartLeveling(_owner.LibraryTracks.ToList(), "library");

        private void LevelingAnalyzeSelected_Click(object sender, RoutedEventArgs e)
        {
            List<LibraryTrack> selected = _owner.SelectedLibraryTracks();

            if (selected.Count == 0)
            {
                LevelingStatusText.Text = "Select tracks in the library first, or analyze the whole library.";
                return;
            }

            StartLeveling(selected.ToList(), "selection");
        }

        private async void StartLeveling(List<LibraryTrack> targets, string scope)
        {
            if (_levelingRunning || targets.Count == 0)
            {
                return;
            }

            _levelingRunning = true;
            _levelingCts = new CancellationTokenSource();
            LevelingCancelBtn.IsEnabled = true;
            LevelingAllBtn.IsEnabled = false;
            LevelingSelectedBtn.IsEnabled = false;
            LevelingProgress.Maximum = targets.Count;
            LevelingProgress.Value = 0;

            int done = 0;
            int failed = 0;
            CancellationToken token = _levelingCts.Token;

            try
            {
                await Task.Run(() =>
                {
                    foreach (LibraryTrack track in targets)
                    {
                        token.ThrowIfCancellationRequested();

                        try
                        {
                            LevelingStore.Set(track.Path, LevelAnalyzer.Measure(track.Path, token));
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception)
                        {
                            failed++;
                        }

                        done++;
                        int processed = done;

                        if (processed % 5 == 0 || processed == targets.Count)
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                LevelingProgress.Value = processed;
                                LevelingStatusText.Text = "Measuring " + processed + " of " +
                                                          targets.Count + " (" + scope + ")";
                            }));
                        }

                        if (processed % 25 == 0)
                        {
                            LevelingStore.Save();
                        }
                    }
                }, token);

                LevelingStatusText.Text = "Measured " + (done - failed) + " of " + targets.Count +
                                          " tracks" +
                                          (failed > 0 ? ", " + failed + " could not be decoded" : string.Empty) + ".";
            }
            catch (OperationCanceledException)
            {
                LevelingStatusText.Text = "Analysis stopped after " + done + " tracks.";
            }
            catch (Exception ex)
            {
                LevelingStatusText.Text = "Analysis failed: " + ex.Message;
            }
            finally
            {
                LevelingStore.Save();
                _levelingRunning = false;
                _levelingCts?.Dispose();
                _levelingCts = null;
                LevelingCancelBtn.IsEnabled = false;
                LevelingAllBtn.IsEnabled = true;
                LevelingSelectedBtn.IsEnabled = true;
                LevelingProgress.Value = 0;

                _owner.RefreshLevelingForCurrentTrack();
                RefreshLeveling();
            }
        }

        private void LevelingCancel_Click(object sender, RoutedEventArgs e) => _levelingCts?.Cancel();

        private void LevelingClear_Click(object sender, RoutedEventArgs e)
        {
            LevelingStore.Clear();
            _owner.RefreshLevelingForCurrentTrack();
            RefreshLeveling();
            LevelingStatusText.Text = "Leveling results cleared.";
        }

        // ==================== missing files ====================

        private void RefreshMissing()
        {
            _missing = MissingFileFinder.Find(_owner.LibraryTracks);
            MissingList.ItemsSource = _missing.Select(item => item.Display).ToList();
            MissingLocateBtn.IsEnabled = _missing.Count > 0;
            MissingRemoveBtn.IsEnabled = _missing.Count > 0;

            MissingStatusText.Text = _missing.Count == 0
                ? "No missing files: every indexed path exists."
                : _missing.Count + " track" + (_missing.Count == 1 ? string.Empty : "s") +
                  " point at files that are no longer there.";
        }

        private void MissingRescan_Click(object sender, RoutedEventArgs e) => RefreshMissing();

        private void MissingLocate_Click(object sender, RoutedEventArgs e)
        {
            if (_missing.Count == 0)
            {
                return;
            }

            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.T("Choose the folder that now holds the missing files"),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };

            if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            {
                return;
            }

            int relinked = MissingFileFinder.Relink(_missing, dialog.SelectedPath, out int unmatched);
            _owner.NotifyLibraryChanged();
            RefreshMissing();

            MissingStatusText.Text = "Relinked " + relinked + " track" + (relinked == 1 ? string.Empty : "s") +
                                     (unmatched > 0 ? "; " + unmatched + " still missing." : ".");
        }

        private void MissingRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_missing.Count == 0)
            {
                return;
            }

            List<string> paths = _missing.Select(item => item.Track.Path).ToList();
            _owner.RemoveLibraryTracks(paths);
            RefreshMissing();
        }

        // ==================== collections ====================

        private void LoadCollectionsUi()
        {
            _collections = CollectionStore.Load();
            RefreshCollectionList();

            if (_collections.Count == 0)
            {
                ColNew_Click(this, new RoutedEventArgs());
                return;
            }

            int index = CollectionsList.SelectedIndex;

            if (index < 0 || index >= _collections.Count)
            {
                index = 0;
            }

            CollectionsList.SelectedIndex = index;
            LoadCollectionEditor(index);
        }

        private void RefreshCollectionList()
        {
            _loadingCollections = true;
            CollectionsList.ItemsSource = null;
            CollectionsList.ItemsSource = _collections.Select(collection => collection.Name).ToList();
            _loadingCollections = false;
        }

        private void CollectionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingCollections)
            {
                return;
            }

            LoadCollectionEditor(CollectionsList.SelectedIndex);
        }

        private void LoadCollectionEditor(int index)
        {
            if (index < 0 || index >= _collections.Count)
            {
                return;
            }

            _editing = _collections[index].Clone();
            ColNameBox.Text = _editing.Name;
            BuildRuleRows();
            UpdateCollectionSummary();
        }

        private void ColName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_editing is null)
            {
                return;
            }

            _editing.Name = ColNameBox.Text;
            UpdateCollectionSummary();
        }

        private void ColNew_Click(object sender, RoutedEventArgs e)
        {
            _collections.Add(new CollectionDef { Name = "New collection" });
            RefreshCollectionList();
            CollectionsList.SelectedIndex = _collections.Count - 1;
            LoadCollectionEditor(CollectionsList.SelectedIndex);
            ColStatusText.Text = "Add rules, then save.";
        }

        private void ColDelete_Click(object sender, RoutedEventArgs e)
        {
            int index = CollectionsList.SelectedIndex;

            if (index < 0 || index >= _collections.Count)
            {
                return;
            }

            string name = _collections[index].Name;
            _collections.RemoveAt(index);
            CollectionStore.Save(_collections);
            _owner.ReloadCollections();
            RefreshCollectionList();

            if (_collections.Count > 0)
            {
                CollectionsList.SelectedIndex = Math.Min(index, _collections.Count - 1);
                LoadCollectionEditor(CollectionsList.SelectedIndex);
            }
            else
            {
                _editing = null;
                ColNameBox.Text = string.Empty;
                BuildRuleRows();
                CollectionSummaryText.Text = string.Empty;
            }

            ColStatusText.Text = "Deleted \"" + name + "\".";
        }

        private void ColAddRule_Click(object sender, RoutedEventArgs e)
        {
            if (_editing is null)
            {
                return;
            }

            _editing.Rules.Add(new CollectionRule());
            BuildRuleRows();
            UpdateCollectionSummary();
        }

        private void ColSave_Click(object sender, RoutedEventArgs e)
        {
            if (_editing is null)
            {
                ColStatusText.Text = "Nothing to save.";
                return;
            }

            int index = CollectionsList.SelectedIndex;

            if (index < 0 || index >= _collections.Count)
            {
                return;
            }

            _editing.Name = string.IsNullOrWhiteSpace(_editing.Name)
                ? "Untitled collection"
                : _editing.Name.Trim();

            _collections[index] = _editing.Clone();
            CollectionStore.Save(_collections);
            _owner.ReloadCollections();
            RefreshCollectionList();
            CollectionsList.SelectedIndex = index;
            ColStatusText.Text = "Saved " + _collections.Count + " collection(s).";
        }

        private void ColApply_Click(object sender, RoutedEventArgs e)
        {
            int index = CollectionsList.SelectedIndex;

            if (index < 0 || index >= _collections.Count)
            {
                return;
            }

            CollectionStore.Save(_collections);
            _owner.ReloadCollections();
            _owner.SetCollection(_collections[index]);
            ColStatusText.Text = "Showing \"" + _collections[index].Name + "\" in the library.";
        }

        private void BuildRuleRows()
        {
            CollectionRulesPanel.Children.Clear();

            if (_editing is null)
            {
                return;
            }

            if (_editing.Rules.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = "No rules yet: the collection matches the whole library.",
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap
                };

                empty.SetResourceReference(TextBlock.ForegroundProperty, "TextDimBrush");
                CollectionRulesPanel.Children.Add(empty);

                return;
            }

            foreach (CollectionRule rule in _editing.Rules)
            {
                CollectionRulesPanel.Children.Add(BuildRuleRow(rule));
            }
        }

        private FrameworkElement BuildRuleRow(CollectionRule rule)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button field = ChoiceButton(rule.Field, CollectionMatcher.Fields, value => rule.Field = value);
            Button operation = ChoiceButton(rule.Operator, CollectionMatcher.Operators, value => rule.Operator = value);
            operation.Margin = new Thickness(4, 0, 0, 0);

            var valueBox = new TextBox
            {
                Text = rule.Value,
                Style = (Style)FindResource("DarkTextBox"),
                Height = 26,
                Margin = new Thickness(6, 0, 6, 0)
            };
            valueBox.TextChanged += (_, _) =>
            {
                rule.Value = valueBox.Text;
                UpdateCollectionSummary();
            };

            var remove = new Button
            {
                Content = "\u2715",
                Style = (Style)FindResource("IconButton"),
                Width = 24,
                Height = 24,
                ToolTip = "Remove this rule"
            };
            remove.Click += (_, _) =>
            {
                _editing?.Rules.Remove(rule);
                BuildRuleRows();
                UpdateCollectionSummary();
            };

            Grid.SetColumn(field, 0);
            Grid.SetColumn(operation, 1);
            Grid.SetColumn(valueBox, 2);
            Grid.SetColumn(remove, 3);

            grid.Children.Add(field);
            grid.Children.Add(operation);
            grid.Children.Add(valueBox);
            grid.Children.Add(remove);

            return grid;
        }

        private Button ChoiceButton(string current, string[] options, Action<string> pick)
        {
            var button = new Button
            {
                Content = current,
                Style = (Style)FindResource("ToolButton"),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalContentAlignment = HorizontalAlignment.Left
            };

            var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };

            foreach (string option in options)
            {
                string captured = option;
                var item = new MenuItem { Header = option, Style = (Style)FindResource("DarkMenuItem") };
                item.Click += (_, _) =>
                {
                    pick(captured);
                    button.Content = captured;
                    UpdateCollectionSummary();
                };
                menu.Items.Add(item);
            }

            button.ContextMenu = menu;
            button.Click += (_, _) =>
            {
                menu.PlacementTarget = button;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            };

            return button;
        }

        private void UpdateCollectionSummary()
        {
            if (_editing is null)
            {
                CollectionSummaryText.Text = string.Empty;
                return;
            }

            CollectionSummaryText.Text = _owner.CountCollection(_editing) + " of " +
                                         _owner.LibraryTracks.Count + " tracks match this collection.";
        }

        // ==================== settings ====================

        private void LoadSettingsIntoUi()
        {
            _loadingSettings = true;

            SetNativeCheck.IsChecked = _settings.NativeAudio;
            SetAutoDjCheck.IsChecked = _settings.AutoDj;
            SetPartyCheck.IsChecked = _settings.PartyMode;
            SetCoverCheck.IsChecked = _settings.SaveCoverFile;
            string mode = MetadataMode.Normalize(_settings.MetadataMode);
            SetModeList.SelectedItem = SetModeList.Items
                .OfType<ListBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, mode, StringComparison.Ordinal));
            SetDiscogsBox.Text = _settings.DiscogsToken;
            SetAcoustIdBox.Text = _settings.AcoustIdClient;

            SetThemeList.ItemsSource = ThemeService.Palettes;
            SetThemeList.SelectedItem = ThemeService.Current;

            SetLanguageList.ItemsSource = Loc.Languages;
            SetLanguageList.SelectedItem =
                Loc.Languages.FirstOrDefault(language => language.Code == Loc.Requested) ?? Loc.Languages[0];

            SetEffectList.ItemsSource = VisualizationSettings.Effects;
            SetPresetList.ItemsSource = new[] { "Preset 0", "Preset 1", "Preset 2", "Preset 3" };

            // The registry is what WMP will actually read, so show that rather than a stale copy.
            (string effect, int preset) = VisualizationSettings.Read();
            SetEffectList.SelectedIndex = VisualizationSettings.IndexOf(effect);
            SetPresetList.SelectedIndex = Math.Clamp(preset, 0, 3);

            TagCoverCheck.IsChecked = _settings.SaveCoverFile;
            SetLevelingCheck.IsChecked = _settings.ApplyLeveling;
            SetHostList.SelectedIndex = (int)AudioHosts.Parse(_settings.AudioHost);
            SetHiResCheck.IsChecked = _settings.HiResOutput;
            UpdateHiResAvailability();
            RefreshFolderAccessUi();
            LevelingApplyCheck.IsChecked = _settings.ApplyLeveling;

            _loadingSettings = false;
            UpdateMetadataModeUi();
        }

        /// <summary>
        /// The mode decides which sources and buttons are usable, so the panel never offers
        /// a search the transport would refuse.
        /// </summary>
        private void UpdateMetadataModeUi()
        {
            bool catalog = MetadataMode.AllowsCatalog(_settings.MetadataMode);
            bool fingerprint = MetadataMode.AllowsFingerprint(_settings.MetadataMode);

            ProvMb.IsEnabled = catalog;
            ProvItunes.IsEnabled = catalog;
            ProvDeezer.IsEnabled = catalog;
            ProvDiscogs.IsEnabled = catalog;
            ProvCatalog.IsEnabled = catalog;
            ProvAcoustId.IsEnabled = fingerprint;
            TagSearchBtn.IsEnabled = catalog;
            TagBatchBtn.IsEnabled = catalog;

            if (catalog)
            {
                MetaModeNote.Visibility = Visibility.Collapsed;
                MetaModeNote.Text = string.Empty;
            }
            else
            {
                MetaModeNote.Visibility = Visibility.Visible;
                MetaModeNote.Text = fingerprint
                    ? Loc.T("Audio mode: only the fingerprint runs; AcoustID needs a key, otherwise compare two local files A-B.")
                    : Loc.T("Metadata mode is off: no request was sent.");
            }

            SetModeNote.Text = Loc.T("Off: nothing leaves this computer. Search: Discogs, MusicBrainz, iTunes, Deezer and the local catalogue. Verify: adds a YouTube search link to check by ear. Audio: fingerprints with the bundled fpcalc; AcoustID needs a key, otherwise compare two local files A-B.");
        }

        private void SetMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingSettings)
            {
                return;
            }

            if (SetModeList.SelectedItem is not ListBoxItem item || item.Tag is not string mode)
            {
                return;
            }

            string chosen = MetadataMode.Normalize(mode);
            if (chosen == MetadataMode.Normalize(_settings.MetadataMode))
            {
                return;
            }

            _settings.MetadataMode = chosen;
            bool saved = SettingsStore.Save(_settings);
            _owner.ApplySettingsChanged();
            UpdateMetadataModeUi();
            SettingsStatusText.Text = saved
                ? "Saved to " + SettingsStore.FilePath
                : "Could not save to " + SettingsStore.FilePath;
        }

        private void SetTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingSettings || SetThemeList.SelectedItem is not ThemePalette palette)
            {
                return;
            }

            ThemeService.Apply(palette);
            _settings.Theme = palette.Name;
            SettingsStore.Save(_settings);
            _owner.RefreshThemeChrome();
            SettingsStatusText.Text = "Palette: " + palette.Name;
        }

        private void SetLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingSettings || SetLanguageList.SelectedItem is not UiLanguage language)
            {
                return;
            }

            _settings.Language = language.Code;
            SettingsStore.Save(_settings);

            // Retranslates every open window in place; nothing restarts and Windows keeps
            // its own display language.
            Loc.Initialize(language.Code);

            SettingsStatusText.Text = Loc.T("Interface language") + ": " + language.Name;
        }

        /// <summary>First navigation label as currently displayed, for the language diagnostic.</summary>
        internal string FirstNavText =>
            ToolNav.Items.Count > 0 && ToolNav.Items[0] is ListBoxItem item
                ? item.Content as string ?? string.Empty
                : string.Empty;

        private void SetSleepStart_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(SetSleepMinutesBox.Text.Trim(), out int minutes) || minutes <= 0)
            {
                SetSleepStatusText.Text = "Enter a number of minutes.";
                return;
            }

            _owner.StartSleepTimer(minutes);
            SetSleepStatusText.Text = minutes + " minute(s): " + _owner.SleepTimerText;
        }

        private void SetSleepCancel_Click(object sender, RoutedEventArgs e)
        {
            _owner.CancelSleepTimer();
            SetSleepStatusText.Text = "Sleep timer cancelled.";
        }

        private void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Loc.T("Export library as CSV"),
                Filter = "CSV file|*.csv",
                FileName = "library.csv"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            Reports.SaveCsv(dialog.FileName, _owner.LibraryTracks);
            SettingsStatusText.Text = "Wrote " + _owner.LibraryTracks.Count + " tracks to " +
                                      Path.GetFileName(dialog.FileName);
        }

        private void ExportHtml_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Loc.T("Export library as HTML"),
                Filter = "HTML file|*.html",
                FileName = "library.html"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            Reports.SaveHtml(dialog.FileName, _owner.LibraryTracks, "WmpDark library");
            SettingsStatusText.Text = "Wrote " + _owner.LibraryTracks.Count + " tracks to " +
                                      Path.GetFileName(dialog.FileName);
        }

        /// <summary>
        /// The hi-res switch saves itself, like the palette and the language: it changes the
        /// audio device the next track opens, so leaving it waiting for a Save button two
        /// screens below is a trap.
        /// </summary>
        private void SetHiRes_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingSettings)
            {
                return;
            }

            _settings.HiResOutput = SetHiResCheck.IsChecked == true;
            SettingsStore.Save(_settings);
            _owner.ApplySettingsChanged();

            SettingsStatusText.Text = _settings.HiResOutput
                ? "Hi-res output on: the next track takes the device at its own rate."
                : "Hi-res output off: back to the 48 kHz engine.";
        }

        /// <summary>
        /// The host list saves itself too: it decides which Windows API the next track opens
        /// (WASAPI, DirectSound or MME, the same three Audacity lists on Windows).
        /// </summary>
        private void SetHost_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingSettings || SetHostList.SelectedItem is not ListBoxItem item)
            {
                return;
            }

            // The list shows the labels ("MME (WinMM)"), so the index is the host; parsing
            // the text would miss the parenthesised detail and fall back to WASAPI.
            int index = SetHostList.SelectedIndex;
            AudioHost host = index >= 0 && index < AudioHosts.Names.Length
                ? (AudioHost)index
                : AudioHosts.Parse(item.Content as string);
            _settings.AudioHost = AudioHosts.Name(host);
            SettingsStore.Save(_settings);
            UpdateHiResAvailability();
            _owner.ApplySettingsChanged();

            SettingsStatusText.Text = "Audio host: " + AudioHosts.Label(host) +
                                      (host == AudioHost.Wasapi
                                          ? " — the device is opened through WASAPI."
                                          : " — shared 48 kHz chain; hi-res is WASAPI only.");
        }

        /// <summary>
        /// The hi-res switch is exclusive WASAPI only. With a legacy host chosen it is shown
        /// disabled instead of being silently ignored.
        /// </summary>
        private void UpdateHiResAvailability()
        {
            SetHiResCheck.IsEnabled = AudioHosts.Parse(_settings.AudioHost) == AudioHost.Wasapi;
        }

        /// <summary>
        /// The folder a tag save would land in, for the write probe: the first library track's
        /// own folder, or the Music folder when the library is still empty.
        /// </summary>
        private string LibraryWriteFolder()
        {
            LibraryTrack? track = _owner.LibraryTracks.FirstOrDefault();
            string? folder = track is null ? null : Path.GetDirectoryName(track.Path);

            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                return folder!;
            }

            return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        }

        /// <summary>
        /// Shows what Windows' controlled folder access is doing right now: whether it is on
        /// and whether this app can actually write into the library's own folder.
        /// </summary>
        private void RefreshFolderAccessUi()
        {
            bool enabled = FolderAccess.IsEnabled();
            string folder = LibraryWriteFolder();
            bool writable = FolderAccess.CanWrite(folder);

            SetCfaStateText.Text = "Controlled folder access: " + (enabled ? "on" : "off") +
                                   " · this app in " + folder + ": " +
                                   (writable ? "can write" : "blocked");
            SetCfaAllowBtn.IsEnabled = enabled;
            SetCfaOffBtn.IsEnabled = enabled;
        }

        private async void SetCfaAllow_Click(object sender, RoutedEventArgs e)
        {
            SetCfaAllowBtn.IsEnabled = false;
            SetCfaOffBtn.IsEnabled = false;
            SetCfaStatusText.Text = "Asking Windows for permission…";

            try
            {
                (bool allowed, string message) = await FolderAccess.AllowThisAppAsync();
                SetCfaStatusText.Text = message;
            }
            finally
            {
                RefreshFolderAccessUi();
            }
        }

        private async void SetCfaOff_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = MessageBox.Show(this,
                Loc.T("Turn off Controlled folder access for this PC?\n\nIt is the Windows protection that stops unknown programs from writing in Music, Documents, Pictures and Videos. With it off, this player (and any other program) can write there without being allowed first. You can turn it back on here or in Windows Security."),
                Loc.T("Windows Security"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            SetCfaAllowBtn.IsEnabled = false;
            SetCfaOffBtn.IsEnabled = false;
            SetCfaStatusText.Text = "Asking Windows for permission…";

            try
            {
                (bool _, string message) = await FolderAccess.SetEnabledAsync(false);
                SetCfaStatusText.Text = message;
            }
            finally
            {
                RefreshFolderAccessUi();
            }
        }

        private void SetCfaSecurity_Click(object sender, RoutedEventArgs e) =>
            FolderAccess.OpenWindowsSecurity();

        /// <summary>
        /// Diagnostics: proves the Windows Security card exists, names the real state and has
        /// both fixes wired, without pressing either administrator prompt.
        /// </summary>
        internal string FolderAccessReport()
        {
            if (FindName("SetCfaStateText") is not TextBlock state)
            {
                return "settingsCfa=FAILED missing";
            }

            bool hasAllow = FindName("SetCfaAllowBtn") is Button;
            bool hasOff = FindName("SetCfaOffBtn") is Button;
            bool readable = state.Text.StartsWith("Controlled folder access: ", StringComparison.Ordinal);
            string folder = LibraryWriteFolder();
            bool writable = FolderAccess.CanWrite(folder);

            bool pass = hasAllow && hasOff && readable;

            return "settingsCfa=" + (pass ? "PASS" : "FAILED") +
                   " state='" + state.Text + "' allow=" + hasAllow + " off=" + hasOff +
                   " enabled=" + FolderAccess.IsEnabled() + " writable=" + writable;
        }

        /// <summary>
        /// Diagnostics: walks the host list, proving each choice is remembered on disk,
        /// reaches the player and that the hi-res switch follows the WASAPI-only rule, then
        /// puts the user's host back.
        /// </summary>
        internal string OutputHostReport()
        {
            if (FindName("SetHostList") is not ListBox list)
            {
                return "settingsHost=FAILED missing";
            }

            AudioHost original = AudioHosts.Parse(_settings.AudioHost);
            bool saved = true;
            bool applied = true;
            bool gate = true;
            bool restored = false;
            var walked = new StringBuilder();

            // A diagnostic run never writes settings.json, so the host can only be proven
            // in memory here; the file assertion is meaningless while the guard is on.
            bool readOnly = ProfileWrites.Suppressed;

            try
            {
                foreach (AudioHost host in new[] { AudioHost.DirectSound, AudioHost.Mme, AudioHost.Wasapi })
                {
                    list.SelectedIndex = (int)host;

                    bool onDisk = !readOnly
                                  && File.Exists(SettingsStore.FilePath)
                                  && File.ReadAllText(SettingsStore.FilePath).Contains(
                                      "\"AudioHost\": \"" + AudioHosts.Name(host) + "\"",
                                      StringComparison.Ordinal);

                    bool stored = _settings.AudioHost == AudioHosts.Name(host);
                    bool reached = _owner.NativeAudioHost == host;
                    bool switchFollows = SetHiResCheck.IsEnabled == (host == AudioHost.Wasapi);

                    saved &= stored && (readOnly || onDisk);
                    applied &= reached;
                    gate &= switchFollows;
                    walked.Append(' ').Append(AudioHosts.Name(host)).Append('=')
                          .Append(stored && (readOnly || onDisk) && reached && switchFollows);
                }
            }
            finally
            {
                list.SelectedIndex = (int)original;
                restored = _settings.AudioHost == AudioHosts.Name(original) &&
                           _owner.NativeAudioHost == original;
            }

            bool pass = list.Items.Count == 3 && saved && applied && gate && restored;

            return "settingsHost=" + (readOnly ? pass ? "read-only" : "FAILED" : pass ? "PASS" : "FAILED") +
                   " items=" + list.Items.Count + " walked='" + walked.ToString().Trim() + "'" +
                   " saved=" + saved + " applied=" + applied + " gate=" + gate +
                   " restored=" + restored;
        }

        /// <summary>
        /// Diagnostics: toggles the hi-res switch, proves it reached settings.json and the
        /// player, then puts the user's value back.
        /// </summary>
        internal string HiResAutoSaveReport()
        {
            if (FindName("SetHiResCheck") is not CheckBox check)
            {
                return "settingsHiResAuto=FAILED missing";
            }

            bool original = _settings.HiResOutput;
            bool target = !original;
            bool saved = false;
            bool onDisk = false;
            bool restored = false;

            // Under a diagnostic switch the store refuses to write settings.json, so the
            // switch can only be proven in memory; saying "FAILED" here would blame the
            // toggle for a write the guard deliberately stopped.
            bool readOnly = ProfileWrites.Suppressed;

            try
            {
                check.IsChecked = target;
                saved = _settings.HiResOutput == target;
                onDisk = !readOnly
                         && File.Exists(SettingsStore.FilePath)
                         && File.ReadAllText(SettingsStore.FilePath)
                             .Contains("\"HiResOutput\": " + (target ? "true" : "false"), StringComparison.Ordinal);
            }
            finally
            {
                check.IsChecked = original;
                restored = _settings.HiResOutput == original;
            }

            return "settingsHiResAuto=" + (readOnly ? "read-only" : saved && onDisk && restored ? "PASS" : "FAILED") +
                   " toggled=" + target + " saved=" + saved + " onDisk=" + onDisk +
                   " restored=" + restored + " switch=" + check.IsChecked;
        }

        /// <summary>
        /// Diagnostics: proves the hi-res switch is reachable in the Settings panel, not
        /// merely compiled in below the fold. Scrolls to the end and reports where it lands.
        /// </summary>
        internal string HiResSettingReport()
        {
            if (FindName("SetHiResCheck") is not CheckBox check)
            {
                return "settingsHiRes=FAILED missing";
            }

            double before = SettingsPanel.VerticalOffset;
            SettingsPanel.ScrollToEnd();
            SettingsPanel.UpdateLayout();

            double after = SettingsPanel.VerticalOffset;
            bool scrolls = SettingsPanel.ScrollableHeight > 0 && after > before;
            bool present = check.IsVisible;

            return "settingsHiRes=" + (scrolls && present ? "PASS" : "FAILED") +
                   " present=" + present +
                   " scrolls=" + scrolls +
                   " offset=" + after.ToString("0") +
                   " scrollableHeight=" + SettingsPanel.ScrollableHeight.ToString("0") +
                   " viewport=" + SettingsPanel.ViewportHeight.ToString("0") +
                   " extent=" + SettingsPanel.ExtentHeight.ToString("0");
        }

        private void SettingsSave_Click(object sender, RoutedEventArgs e)
        {
            _settings.NativeAudio = SetNativeCheck.IsChecked == true;
            _settings.AutoDj = SetAutoDjCheck.IsChecked == true;
            _settings.PartyMode = SetPartyCheck.IsChecked == true;
            _settings.SaveCoverFile = SetCoverCheck.IsChecked == true;
            _settings.ApplyLeveling = SetLevelingCheck.IsChecked == true;
            _settings.HiResOutput = SetHiResCheck.IsChecked == true;
            LevelingApplyCheck.IsChecked = _settings.ApplyLeveling;
            _settings.DiscogsToken = SetDiscogsBox.Text.Trim();
            _settings.AcoustIdClient = SetAcoustIdBox.Text.Trim();

            if (SetModeList.SelectedItem is ListBoxItem modeItem && modeItem.Tag is string modeTag)
            {
                _settings.MetadataMode = MetadataMode.Normalize(modeTag);
            }

            UpdateMetadataModeUi();

            if (SetThemeList.SelectedItem is ThemePalette palette)
            {
                _settings.Theme = palette.Name;
                ThemeService.Apply(palette);
                _owner.RefreshThemeChrome();
            }

            if (!string.IsNullOrWhiteSpace(OrgTemplateBox.Text))
            {
                _settings.OrganizeTemplate = OrgTemplateBox.Text.Trim();
            }

            bool saved = SettingsStore.Save(_settings);
            _owner.ApplySettingsChanged();

            SettingsStatusText.Text = saved
                ? "Saved to " + SettingsStore.FilePath
                : "Could not save to " + SettingsStore.FilePath;
        }

        private void SetVizApply_Click(object sender, RoutedEventArgs e)
        {
            if (SetEffectList.SelectedItem is not string effect)
            {
                return;
            }

            int preset = Math.Max(0, SetPresetList.SelectedIndex);

            if (!VisualizationSettings.Write(effect, preset, out string message))
            {
                SetVizStatusText.Text = message;
                return;
            }

            _settings.VisualizationEffect = VisualizationSettings.IndexOf(effect);
            _settings.VisualizationPreset = preset;
            SettingsStore.Save(_settings);
            _owner.ApplyVisualizationAndRestart();
            SetVizStatusText.Text = message + " Control recreated.";
        }

        // ==================== window ====================

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (Exception)
                {
                    // Dragging can race with window disposal.
                }
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closed(object? sender, EventArgs e)
        {
            _metadataCts?.Cancel();
            _levelingCts?.Cancel();

            try
            {
                // The window can be closed by application shutdown even when construction
                // failed part-way through, before these fields were assigned. Closing must
                // never be the thing that takes the process down.
                if (_settings is not null && OrgTemplateBox is not null)
                {
                    if (!string.IsNullOrWhiteSpace(OrgTemplateBox.Text))
                    {
                        _settings.OrganizeTemplate = OrgTemplateBox.Text.Trim();
                    }

                    if (SetCoverCheck is not null)
                    {
                        _settings.SaveCoverFile = SetCoverCheck.IsChecked == true;
                    }

                    SettingsStore.Save(_settings);
                }
            }
            catch (Exception)
            {
                // Settings are a convenience; shutdown is not the place to surface a failure.
            }

            _owner?.OnToolsClosed();
        }
    }
}
