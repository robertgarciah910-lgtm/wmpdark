using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WmpDark.Metadata;

namespace WmpDark
{
    /// <summary>
    /// Review surface for a disc that is not in the library. It shows external candidates
    /// with their label and facet, links to the source and to a YouTube search for human
    /// confirmation, and compares two local files by Chromaprint. Nothing here writes
    /// library.json or any tag: the owner confirms first.
    ///
    /// Every string goes through <see cref="Loc"/>; the English keys live in the constants
    /// below so the A6 check can prove all of them exist in the 13 language entries.
    /// </summary>
    public sealed class MetadataReviewWindow : Window
    {
        private const string TextTitle = "Missing disc - WmpDark";
        private const string TextHeader = "MISSING DISC  ·  METADATA REVIEW";
        private const string TextCardResolver = "Disc that is not in the library";
        private const string TextCardResolverNote =
            "Ask MusicBrainz, Discogs, iTunes and Deezer by album, by track and by free text. "
            + "Each candidate carries its source, label and facet; confirm before tagging.";
        private const string TextNoCover = "No cover";
        private const string TextBarcode = "Bar code or disc text";
        private const string TextLookupBarcode = "Look up bar code";
        private const string TextBarcodeSearching = "Searching by bar code {0}…";
        private const string TextBarcodeFound = "{0} release(s) for {1}";
        private const string TextBarcodeNone = "No release found for bar code {0}.";
        private const string TextSearchOnline = "Search online";
        private const string TextOpenSource = "Open source page";
        private const string TextVerifyYouTube = "Verify on YouTube";
        private const string TextResolverNote =
            "Nothing is written to the library. The resolver returns evidence, never a verdict; "
            + "a disc with only a recording match is marked as such and sent to human review.";
        private const string TextSearching = "Searching MusicBrainz, Discogs, iTunes and Deezer…";
        private const string TextNoCandidate = "No candidate.";
        private const string TextCandidates = "{0} candidates  ·  {1} with a matching album  ·  {2} recording-only";
        private const string TextNothingToConfirm =
            "Nothing to confirm. Check the artist, album and track spelling.";
        private const string TextSearchFailed = "Search failed: {0}";
        private const string TextModeOff = "Metadata mode is off: no request was sent.";
        private const string TextMatchesProposal = "matches your proposal (album {0})";
        private const string TextDoesNotMatchProposal = "does not match your proposal (album {0})";
        private const string TextTrackInList = "track in tracklist";
        private const string TextTrackNotInList = "track not in tracklist";
        private const string TextLabel = "Label: {0}";
        private const string TextFacet = "Facet: {0}";
        private const string TextSource = "Source: {0}";
        private const string TextNone = "(none)";
        private const string TextNoLabel = "no label";
        private const string TextTrackListMatch = "tracklist match";
        private const string TextAlbumOnly = "album only";
        private const string TextCardAudio = "Compare two local files";
        private const string TextCardAudioNote =
            "Chromaprint fingerprint of the first 120 seconds, best alignment inside ±90 s. "
            + "Threshold 0.35. No network, no AcoustID key.";
        private const string TextFileA = "File A";
        private const string TextFileB = "File B";
        private const string TextBrowse = "Browse…";
        private const string TextCompare = "Compare";
        private const string TextFpcalcMissing = "fpcalc: NOT FOUND";
        private const string TextFingerprinting = "Fingerprinting both files…";
        private const string TextNoComparison = "No comparison: {0}";
        private const string TextSimilarity =
            "Similarity {0}  ·  {1}  ·  offset {2} s  ·  {3} / {4} frames  ·  threshold 0.35";
        private const string TextSameRecording = "same recording (probable)";
        private const string TextDifferent = "different";
        private const string TextSameProbable = "Same recording (probable): {0}";
        private const string TextYes = "Yes";
        private const string TextNo = "No";
        private const string TextComparisonFailed = "Comparison failed: {0}";

        /// <summary>Every English key this window uses, for the localization check.</summary>
        public static readonly string[] UiStrings =
        {
            TextTitle, TextHeader, TextCardResolver, TextCardResolverNote, TextSearchOnline,
            TextBarcode, TextLookupBarcode, TextBarcodeSearching, TextBarcodeFound, TextBarcodeNone,
            TextNoCover,
            BarcodeLookup.InvalidMessage, BarcodeLookup.TextMessage, BarcodeLookup.OffMessage,
            TextOpenSource, TextVerifyYouTube, TextResolverNote, TextSearching, TextNoCandidate,
            TextCandidates, TextNothingToConfirm, TextSearchFailed, TextMatchesProposal,
            TextDoesNotMatchProposal, TextTrackInList, TextTrackNotInList, TextLabel, TextFacet,
            TextSource, TextNone, TextNoLabel, TextTrackListMatch, TextAlbumOnly,
            TextCardAudio, TextCardAudioNote, TextFileA, TextFileB,
            TextBrowse, TextCompare, TextFpcalcMissing, TextFingerprinting, TextNoComparison,
            TextSimilarity, TextSameRecording, TextDifferent, TextComparisonFailed, TextModeOff,
            TextSameProbable, TextYes, TextNo
        };

        private readonly AppSettings _settings;
        private readonly TextBox _artistBox;
        private readonly TextBox _albumBox;
        private readonly TextBox _titleBox;
        private readonly TextBox _barcodeBox;
        private readonly Button _barcodeButton;
        private readonly Image _cover;
        private readonly TextBlock _noCover;
        private readonly Border _coverFrame;
        private string _coverUrl = string.Empty;
        private Task _coverTask = Task.CompletedTask;
        private readonly ListBox _candidates;
        private readonly TextBlock _resolverStatus;
        private readonly TextBlock _detail;
        private readonly TextBlock _audioStatus;
        private readonly Button _searchButton;
        private readonly Button _openSourceButton;
        private readonly Button _youtubeButton;
        private readonly Button _compareButton;
        private readonly TextBox _fileA;
        private readonly TextBox _fileB;

        private ResolvedCandidate? _selected;

        private readonly string _albumKey;

        public MetadataReviewWindow(AppSettings settings, LibraryTrack? track)
        {
            _settings = settings;

            Title = Loc.T(TextTitle);
            Width = 980;
            Height = 800;
            MinWidth = 820;
            MinHeight = 640;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = ThemeService.Get("BgBrush");
            Foreground = ThemeService.Get("TextBrush");
            FontFamily = new FontFamily("Segoe UI");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _artistBox = MakeBox(track?.Artist ?? string.Empty);
            _albumBox = MakeBox(track?.Album ?? string.Empty);
            _titleBox = MakeBox(track?.Title ?? string.Empty);
            _barcodeBox = MakeBox(string.Empty);
            _albumKey = track?.AlbumKey ?? string.Empty;

            _cover = new Image
            {
                Width = 150,
                Height = 150,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            _noCover = new TextBlock
            {
                Text = Loc.T(TextNoCover),
                FontSize = 10,
                Foreground = ThemeService.Get("FaintBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var coverBody = new Grid();
            coverBody.Children.Add(_noCover);
            coverBody.Children.Add(_cover);

            _coverFrame = new Border
            {
                Width = 160,
                Height = 160,
                Margin = new Thickness(10, 8, 0, 8),
                Background = ThemeService.Get("SurfaceBrush"),
                BorderBrush = ThemeService.Get("BorderBrush2"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = coverBody
            };

            _candidates = new ListBox
            {
                Height = 210,
                Background = ThemeService.Get("SurfaceBrush"),
                Foreground = ThemeService.Get("TextBrush"),
                BorderBrush = ThemeService.Get("BorderBrush2"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 8, 0, 8)
            };
            _candidates.SelectionChanged += Candidate_SelectionChanged;

            _resolverStatus = MakeStatus();
            _detail = MakeStatus();
            _detail.TextWrapping = TextWrapping.Wrap;

            _searchButton = MakeButton(Loc.T(TextSearchOnline), true);
            _searchButton.IsEnabled = MetadataMode.AllowsCatalog();
            _searchButton.Click += Search_Click;

            _barcodeButton = MakeButton(Loc.T(TextLookupBarcode), false);
            _barcodeButton.IsEnabled = MetadataMode.AllowsCatalog();
            _barcodeButton.ToolTip = Loc.T(TextBarcode);
            _barcodeButton.Click += Barcode_Click;
            _barcodeBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && _barcodeButton.IsEnabled)
                {
                    e.Handled = true;
                    _ = LookupBarcodeAsync();
                }
            };

            _openSourceButton = MakeButton(Loc.T(TextOpenSource), false);
            _openSourceButton.IsEnabled = false;
            _openSourceButton.Click += (_, _) => OpenUrl(_selected?.Candidate.Url);

            _youtubeButton = MakeButton(Loc.T(TextVerifyYouTube), false);
            // The link belongs to verify mode: search alone does not offer it.
            _youtubeButton.IsEnabled = MetadataMode.AllowsVerificationLink();
            _youtubeButton.ToolTip = Loc.T(TextVerifyYouTube);
            _youtubeButton.Click += (_, _) => OpenUrl(TrackResolver.SearchUrl(
                _artistBox.Text.Trim(), _titleBox.Text.Trim(), _albumBox.Text.Trim()));

            _fileA = MakeBox(string.Empty);
            _fileB = MakeBox(string.Empty);

            _compareButton = MakeButton(Loc.T(TextCompare), true);
            _compareButton.Click += Compare_Click;

            _audioStatus = MakeStatus();
            _audioStatus.TextWrapping = TextWrapping.Wrap;

            var content = new StackPanel { Margin = new Thickness(20, 14, 20, 20) };
            content.Children.Add(MakeCard(
                Loc.T(TextCardResolver),
                Loc.T(TextCardResolverNote),
                BuildResolverBody()));
            content.Children.Add(MakeCard(
                Loc.T(TextCardAudio),
                Loc.T(TextCardAudioNote),
                BuildAudioBody()));

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = content
            };

            root.Children.Add(BuildTitleBar());
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);
            Content = root;
        }

        private UIElement BuildTitleBar()
        {
            var bar = new Border
            {
                Background = ThemeService.Get("SurfaceBrush"),
                BorderBrush = ThemeService.Get("BorderBrush2"),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = Loc.T(TextHeader),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0)
            };

            var close = MakeButton(Loc.T("Close"), false);
            close.Margin = new Thickness(0, 0, 8, 0);
            close.Click += (_, _) => Close();

            Grid.SetColumn(close, 1);

            grid.Children.Add(label);
            grid.Children.Add(close);
            bar.Child = grid;
            bar.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    DragMove();
                }
            };

            return bar;
        }

        private UIElement BuildResolverBody()
        {
            var stack = new StackPanel();

            var barcode = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            barcode.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barcode.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            AddField(barcode, 0, Loc.T(TextBarcode), _barcodeBox);
            _barcodeButton.VerticalAlignment = VerticalAlignment.Bottom;
            _barcodeButton.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_barcodeButton, 1);
            barcode.Children.Add(_barcodeButton);
            stack.Children.Add(barcode);

            var fields = new Grid();
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddField(fields, 0, Loc.T("Artist"), _artistBox);
            AddField(fields, 2, Loc.T("Album"), _albumBox);
            AddField(fields, 4, Loc.T("Track"), _titleBox);
            stack.Children.Add(fields);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0)
            };
            actions.Children.Add(_searchButton);

            _openSourceButton.Margin = new Thickness(8, 0, 0, 0);
            _youtubeButton.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(_openSourceButton);
            actions.Children.Add(_youtubeButton);
            stack.Children.Add(actions);

            stack.Children.Add(_resolverStatus);

            // The cover of the selected release sits beside the list, as a ripper shows it:
            // the bar code names a release, and the picture is what confirms it by eye.
            var listRow = new Grid();
            listRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            listRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(_candidates, 0);
            listRow.Children.Add(_candidates);
            Grid.SetColumn(_coverFrame, 1);
            listRow.Children.Add(_coverFrame);
            stack.Children.Add(listRow);

            stack.Children.Add(_detail);

            var note = new TextBlock
            {
                Text = Loc.T(TextResolverNote),
                FontSize = 10,
                Foreground = ThemeService.Get("FaintBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };
            stack.Children.Add(note);

            return stack;
        }

        private UIElement BuildAudioBody()
        {
            var stack = new StackPanel();

            var rowA = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            rowA.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            rowA.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowA.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelA = new TextBlock
            {
                Text = Loc.T(TextFileA),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeService.Get("TextDimBrush")
            };
            Grid.SetColumn(labelA, 0);

            Grid.SetColumn(_fileA, 1);
            _fileA.Margin = new Thickness(0, 0, 8, 0);

            var browseA = MakeButton(Loc.T(TextBrowse), false);
            browseA.Click += (_, _) => BrowseInto(_fileA);
            Grid.SetColumn(browseA, 2);

            rowA.Children.Add(labelA);
            rowA.Children.Add(_fileA);
            rowA.Children.Add(browseA);
            stack.Children.Add(rowA);

            var rowB = new Grid();
            rowB.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            rowB.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowB.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelB = new TextBlock
            {
                Text = Loc.T(TextFileB),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeService.Get("TextDimBrush")
            };
            Grid.SetColumn(labelB, 0);

            Grid.SetColumn(_fileB, 1);
            _fileB.Margin = new Thickness(0, 0, 8, 0);

            var browseB = MakeButton(Loc.T(TextBrowse), false);
            browseB.Click += (_, _) => BrowseInto(_fileB);
            Grid.SetColumn(browseB, 2);

            rowB.Children.Add(labelB);
            rowB.Children.Add(_fileB);
            rowB.Children.Add(browseB);
            stack.Children.Add(rowB);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0)
            };
            actions.Children.Add(_compareButton);

            string? fpcalc = AudioFingerprint.FindFpcalc();
            var fpcalcText = new TextBlock
            {
                Text = fpcalc is null ? Loc.T(TextFpcalcMissing) : "fpcalc: " + fpcalc,
                FontSize = 10,
                Foreground = fpcalc is null ? ThemeService.Get("TextBrush") : ThemeService.Get("FaintBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            actions.Children.Add(fpcalcText);
            stack.Children.Add(actions);
            stack.Children.Add(_audioStatus);

            return stack;
        }

        private async void Search_Click(object sender, RoutedEventArgs e)
        {
            if (!MetadataMode.AllowsCatalog())
            {
                _resolverStatus.Text = Loc.T(TextModeOff);
                return;
            }

            _searchButton.IsEnabled = false;
            _resolverStatus.Text = Loc.T(TextSearching);
            _detail.Text = string.Empty;
            _selected = null;
            ShowCover(string.Empty);
            _candidates.Items.Clear();
            _openSourceButton.IsEnabled = false;

            try
            {
                ResolverResult result = await TrackResolver.SearchAsync(
                    _artistBox.Text,
                    _albumBox.Text,
                    _titleBox.Text,
                    _settings,
                    CancellationToken.None,
                    _albumKey);

                int edition = 0;
                int recording = 0;

                foreach (ResolvedCandidate candidate in result.Candidates)
                {
                    if (candidate.AlbumMatch >= TrackResolver.ProposalMatch)
                    {
                        edition++;
                    }
                    else if (candidate.TrackConfirmed)
                    {
                        recording++;
                    }

                    AddCandidateItem(candidate);
                }

                _resolverStatus.Text = result.Candidates.Count == 0
                    ? Loc.T(TextNoCandidate) + " " + string.Join("  ", result.Notes)
                    : Loc.F(TextCandidates, result.Candidates.Count, edition, recording);

                if (_candidates.Items.Count > 0)
                {
                    _candidates.SelectedIndex = 0;
                }
                else
                {
                    _detail.Text = Loc.T(TextNothingToConfirm);
                }
            }
            catch (Exception ex)
            {
                _resolverStatus.Text = Loc.F(TextSearchFailed, ex.Message);
            }
            finally
            {
                _searchButton.IsEnabled = true;
            }
        }

        private void Candidate_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selected = _candidates.SelectedItem is ListBoxItem item
                ? item.Tag as ResolvedCandidate
                : null;

            _openSourceButton.IsEnabled = _selected is not null
                                          && !string.IsNullOrWhiteSpace(_selected.Candidate.Url);

            if (_selected is null)
            {
                _detail.Text = string.Empty;
                ShowCover(string.Empty);
                return;
            }

            TagCandidate candidate = _selected.Candidate;
            ShowCover(candidate.CoverUrl);

            // Only the album the owner typed was compared here, so the window says that and
            // not "edition confirmed": a release edition needs the tracklist, not one name.
            string proposal = _selected.AlbumMatch >= TrackResolver.ProposalMatch
                ? Loc.F(TextMatchesProposal, _selected.AlbumMatch.ToString("0.00"))
                : Loc.F(TextDoesNotMatchProposal, _selected.AlbumMatch.ToString("0.00"));

            // The release's own titles, as the source lists them: this is what tells the
            // owner that the release found is the disc in front of them.
            string titles = candidate.Tracklist.Count == 0
                ? string.Empty
                : Environment.NewLine + string.Join(
                    Environment.NewLine,
                    candidate.Tracklist.Select((title, index) => (index + 1) + ".  " + title));

            _detail.Text =
                proposal + "  ·  " + Loc.T(_selected.TrackConfirmed ? TextTrackInList : TextTrackNotInList)
                + Environment.NewLine
                + Loc.F(TextLabel, candidate.Label.Length > 0 ? candidate.Label.Trim() : Loc.T(TextNone))
                + "  ·  " + Loc.F(TextFacet, candidate.Facet.Length > 0 ? candidate.Facet : FacetRules.Undetermined)
                + Environment.NewLine
                + Loc.F(TextSource, candidate.Provider)
                + (candidate.Url.Length > 0 ? "  ·  " + candidate.Url : string.Empty)
                + titles;
        }

        /// <summary>
        /// Loads the cover of the selected release through the same transport as the
        /// metadata, so off mode refuses it too, and a refused picture leaves the frame
        /// empty instead of failing the window.
        /// </summary>
        private void ShowCover(string url)
        {
            _coverTask = ShowCoverCoreAsync(url);
        }

        private async Task ShowCoverCoreAsync(string url)
        {
            _coverUrl = url ?? string.Empty;
            _cover.Source = null;
            _noCover.Visibility = Visibility.Visible;

            if (_coverUrl.Length == 0 || !MetadataMode.AllowsCatalog())
            {
                return;
            }

            try
            {
                using HttpResponseMessage response = await MetadataHttp.Client.GetAsync(
                    _coverUrl, HttpCompletionOption.ResponseHeadersRead);

                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                byte[] bytes = await response.Content.ReadAsByteArrayAsync();
                if (bytes.Length == 0 || !string.Equals(_coverUrl, url, StringComparison.Ordinal))
                {
                    return;
                }

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 320;
                bitmap.StreamSource = new MemoryStream(bytes);
                bitmap.EndInit();
                bitmap.Freeze();

                if (string.Equals(_coverUrl, url, StringComparison.Ordinal))
                {
                    _cover.Source = bitmap;
                    _noCover.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception)
            {
                // A broken or missing picture is no cover, not a failed lookup.
            }
        }

        private async void Barcode_Click(object sender, RoutedEventArgs e)
        {
            await LookupBarcodeAsync();
        }

        /// <summary>
        /// What the bar code button does: normalise the code, ask the sources that can
        /// answer, and list the releases that carry it. The check awaits this same method,
        /// so the lines it reads are the lines a click produces.
        /// </summary>
        internal async Task<string> LookupBarcodeAsync()
        {
            if (!MetadataMode.AllowsCatalog())
            {
                _resolverStatus.Text = Loc.T(BarcodeLookup.OffMessage);
                return _resolverStatus.Text;
            }

            _barcodeButton.IsEnabled = false;
            _detail.Text = string.Empty;
            _selected = null;
            ShowCover(string.Empty);
            _candidates.Items.Clear();
            _openSourceButton.IsEnabled = false;

            string typed = _barcodeBox.Text.Trim();
            string code = BarcodeLookup.Normalize(typed);
            _resolverStatus.Text = Loc.F(TextBarcodeSearching, code.Length > 0 ? code : typed);

            try
            {
                BarcodeResult result = await BarcodeLookup.SearchAsync(
                    typed, _settings, CancellationToken.None);

                if (!result.Ok)
                {
                    _resolverStatus.Text = Loc.T(result.Error);
                    return _resolverStatus.Text;
                }

                // A bar code or the matrix text: both name one release, and the list says
                // which one was searched.

                foreach (TagCandidate candidate in result.Candidates)
                {
                    AddCandidateItem(new ResolvedCandidate
                    {
                        Candidate = candidate,
                        AlbumMatch = AlbumMatchFor(candidate.Album),
                        TrackConfirmed = candidate.TrackConfirmed,
                        Rank = candidate.Score
                    });
                }

                if (_candidates.Items.Count == 0)
                {
                    _resolverStatus.Text = Loc.F(TextBarcodeNone, result.Label)
                        + (result.Notes.Count > 0 ? "  " + string.Join("  ", result.Notes) : string.Empty);
                    _detail.Text = Loc.T(TextNothingToConfirm);
                    return _resolverStatus.Text;
                }

                _resolverStatus.Text = Loc.F(TextBarcodeFound, result.Candidates.Count, result.Label)
                    + (result.Notes.Count > 0 ? "  " + string.Join("  ", result.Notes) : string.Empty);

                _candidates.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                _resolverStatus.Text = Loc.F(TextSearchFailed, ex.Message);
            }
            finally
            {
                _barcodeButton.IsEnabled = true;
            }

            return _resolverStatus.Text;
        }

        /// <summary>
        /// The bar code is the evidence, so an empty album field is no disagreement. When the
        /// owner typed an album, the usual word comparison decides, as in a text search.
        /// </summary>
        private double AlbumMatchFor(string album)
        {
            string proposal = _albumBox.Text.Trim();
            if (proposal.Length == 0)
            {
                return 1.0;
            }

            return Math.Round(Math.Max(
                NameTokens.Score(proposal, album),
                NameTokens.Coverage(proposal, album)), 3);
        }

        /// <summary>Types a code into the field, as scanning into the box would.</summary>
        internal void SetBarcodeForCheck(string barcode)
        {
            _barcodeBox.Text = barcode;
        }

        /// <summary>The line under the bar code field, as the window shows it.</summary>
        internal string StatusTextForCheck => _resolverStatus.Text;

        /// <summary>True while the button the owner presses is usable.</summary>
        internal bool BarcodeButtonEnabledForCheck => _barcodeButton.IsEnabled;

        /// <summary>The cover download of the selected release, so the test waits for it.</summary>
        internal Task CoverTaskForCheck => _coverTask;

        /// <summary>The picture really decoded and is on screen in the frame.</summary>
        internal bool CoverLoadedForCheck => _cover.Source is not null;

        internal string CoverUrlForCheck => _coverUrl;

        private async void Compare_Click(object sender, RoutedEventArgs e)
        {
            await CompareCoreAsync();
        }

        /// <summary>
        /// What the Compare button does. <c>--abui</c> awaits this same method, so the
        /// line the check reads is the line a click produces, and returns it.
        /// </summary>
        internal async Task<string> CompareCoreAsync()
        {
            _compareButton.IsEnabled = false;
            _audioStatus.Text = Loc.T(TextFingerprinting);

            try
            {
                FingerprintComparison comparison = await AudioFingerprint.CompareAsync(
                    _fileA.Text.Trim(),
                    _fileB.Text.Trim(),
                    CancellationToken.None);

                if (!comparison.Available)
                {
                    _audioStatus.Text = Loc.F(TextNoComparison, comparison.Reason);
                    return _audioStatus.Text;
                }

                _audioStatus.Text = Loc.F(
                        TextSimilarity,
                        comparison.Similarity.ToString("0.000"),
                        Loc.T(comparison.Same ? TextSameRecording : TextDifferent),
                        comparison.OffsetSeconds.ToString("0.0"),
                        comparison.FramesA,
                        comparison.FramesB)
                    + Environment.NewLine
                    + Loc.F(TextSameProbable, Loc.T(comparison.Same ? TextYes : TextNo));
            }
            catch (Exception ex)
            {
                _audioStatus.Text = Loc.F(TextComparisonFailed, ex.Message);
            }
            finally
            {
                _compareButton.IsEnabled = true;
            }

            return _audioStatus.Text;
        }

        /// <summary>Puts two paths in the selectors, as browsing each file would.</summary>
        internal void SetAbFilesForCheck(string a, string b)
        {
            _fileA.Text = a;
            _fileB.Text = b;
        }

        internal (string A, string B) AbFilesForCheck => (_fileA.Text, _fileB.Text);

        internal bool AbButtonEnabledForCheck => _compareButton.IsEnabled;

        /// <summary>The two secondary buttons, so the review check can prove they stay readable.</summary>
        internal Button OpenSourceButtonForCheck => _openSourceButton;

        internal Button YoutubeButtonForCheck => _youtubeButton;

        /// <summary>
        /// One row of the candidate list. Shared by the search and by <c>--facetui</c>, so the
        /// check reads exactly the line a real search produces.
        /// </summary>
        private void AddCandidateItem(ResolvedCandidate candidate)
        {
            var item = new ListBoxItem { Tag = candidate };
            var lines = new StackPanel();
            lines.Children.Add(new TextBlock
            {
                Text = candidate.Display,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            lines.Children.Add(new TextBlock
            {
                Text = CandidateLine(candidate),
                FontSize = 10,
                Foreground = ThemeService.Get("TextDimBrush"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            item.Content = lines;
            _candidates.Items.Add(item);
        }

        /// <summary>Fills the candidate list without a network search (facet UI evidence).</summary>
        internal void ShowCandidatesForCheck(IEnumerable<ResolvedCandidate> candidates)
        {
            _selected = null;
            _candidates.Items.Clear();
            _openSourceButton.IsEnabled = false;

            foreach (ResolvedCandidate candidate in candidates)
            {
                AddCandidateItem(candidate);
            }

            if (_candidates.Items.Count > 0)
            {
                _candidates.SelectedIndex = 0;
            }
        }

        /// <summary>The visible text of every candidate row, top line and facet line.</summary>
        internal IReadOnlyList<string> CandidateRowsForCheck => _candidates.Items
            .Cast<ListBoxItem>()
            .Select(item => string.Join(
                "  |  ",
                ((StackPanel)item.Content).Children.OfType<TextBlock>().Select(block => block.Text)))
            .ToList();

        /// <summary>The line under the list, as the window shows it.</summary>
        internal string DetailTextForCheck => _detail.Text;

        internal void SelectCandidateForCheck(int index)
        {
            if (index >= 0 && index < _candidates.Items.Count)
            {
                _candidates.SelectedIndex = index;
            }
        }

        /// <summary>
        /// Source, label, facet and the kind of match, each in the chosen language instead
        /// of the English fragments the resolver keeps in its own summary.
        /// </summary>
        private static string CandidateLine(ResolvedCandidate candidate)
        {
            string label = candidate.Candidate.Label.Length > 0
                ? candidate.Candidate.Label
                : Loc.T(TextNoLabel);
            string facet = candidate.Candidate.Facet.Length > 0
                ? candidate.Candidate.Facet
                : FacetRules.Undetermined;

            // The carrier is what tells one edition from another when a disc and a cassette
            // share the same title, label and catalogue number.
            string format = string.IsNullOrWhiteSpace(candidate.Candidate.Format)
                ? string.Empty
                : candidate.Candidate.Format + "  ·  ";

            return candidate.Candidate.Provider + "  ·  " + label + "  ·  " + facet + "  ·  "
                   + format
                   + Loc.T(candidate.TrackConfirmed ? TextTrackListMatch : TextAlbumOnly);
        }

        private static void OpenUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // The browser is the user's; a refused launch changes nothing in the app.
            }
        }

        private static void BrowseInto(TextBox box)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Audio|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma|All files|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() == true)
            {
                box.Text = dialog.FileName;
            }
        }

        private static TextBox MakeBox(string value)
        {
            return new TextBox
            {
                Text = value,
                Height = 28,
                Padding = new Thickness(7, 4, 7, 4),
                FontSize = 12,
                Background = ThemeService.Get("SurfaceBrush"),
                Foreground = ThemeService.Get("TextBrush"),
                BorderBrush = ThemeService.Get("BorderBrush2"),
                BorderThickness = new Thickness(1),
                CaretBrush = ThemeService.Get("AccentBrush")
            };
        }

        private static TextBlock MakeStatus()
        {
            return new TextBlock
            {
                FontSize = 10.5,
                Foreground = ThemeService.Get("TextDimBrush"),
                Margin = new Thickness(0, 8, 0, 0)
            };
        }

        private static void AddField(Grid grid, int column, string label, TextBox box)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                Foreground = ThemeService.Get("TextDimBrush"),
                Margin = new Thickness(0, 0, 0, 3)
            });
            stack.Children.Add(box);
            Grid.SetColumn(stack, column);
            grid.Children.Add(stack);
        }

        /// <summary>
        /// A button whose colours come from a Style, not from local values, so the disabled
        /// state can override them. With the theme's own template a disabled button painted
        /// its chrome light and its near-white text disappeared; this template draws only the
        /// brushes it is given, and the trigger dims them to Surface / BorderBrush2 / TextDim.
        /// </summary>
        private static Button MakeButton(string label, bool accent)
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 30.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14, 4, 14, 4)));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(Control.ForegroundProperty,
                accent ? ThemeService.Get("AccentInkBrush") : ThemeService.Get("TextBrush")));
            style.Setters.Add(new Setter(Control.BackgroundProperty,
                accent ? ThemeService.Get("AccentBrush") : Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderBrushProperty,
                accent ? ThemeService.Get("AccentBrush") : ThemeService.Get("BorderBrush2")));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            style.Setters.Add(new Setter(Control.TemplateProperty, ButtonTemplate()));

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Control.BackgroundProperty, ThemeService.Get("SurfaceBrush")));
            disabled.Setters.Add(new Setter(Control.BorderBrushProperty, ThemeService.Get("BorderBrush2")));
            disabled.Setters.Add(new Setter(Control.ForegroundProperty, ThemeService.Get("TextDimBrush")));
            disabled.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Arrow));
            style.Triggers.Add(disabled);

            return new Button
            {
                Content = label,
                Style = style
            };
        }

        private const string ButtonTemplateXaml =
            "<ControlTemplate TargetType=\"Button\" "
            + "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">"
            + "<Border Background=\"{TemplateBinding Background}\" "
            + "BorderBrush=\"{TemplateBinding BorderBrush}\" "
            + "BorderThickness=\"{TemplateBinding BorderThickness}\" "
            + "CornerRadius=\"5\" SnapsToDevicePixels=\"True\">"
            + "<ContentPresenter Margin=\"{TemplateBinding Padding}\" "
            + "HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" "
            + "TextElement.Foreground=\"{TemplateBinding Foreground}\"/>"
            + "</Border></ControlTemplate>";

        private static System.Windows.Controls.ControlTemplate? _buttonTemplate;

        private static System.Windows.Controls.ControlTemplate ButtonTemplate()
        {
            return _buttonTemplate ??= (System.Windows.Controls.ControlTemplate)
                System.Windows.Markup.XamlReader.Parse(ButtonTemplateXaml);
        }

        private static Border MakeCard(string title, string subtitle, UIElement body)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                Foreground = ThemeService.Get("TextBrush")
            });
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = ThemeService.Get("TextDimBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 10)
            });

            var divider = new Border
            {
                Height = 1,
                Background = ThemeService.Get("BorderBrush2"),
                Margin = new Thickness(0, 0, 0, 12)
            };
            stack.Children.Add(divider);
            stack.Children.Add(body);

            return new Border
            {
                Background = ThemeService.Get("SurfaceAltBrush"),
                BorderBrush = ThemeService.Get("BorderBrush2"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 14),
                Child = stack
            };
        }
    }
}
