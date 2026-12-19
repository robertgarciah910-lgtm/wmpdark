using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WmpDark.Metadata;

namespace WmpDark
{
    /// <summary>
    /// Carries one album to whichever AI the user trusts. The window never writes tags:
    /// it returns review rows that the Tools window applies only when the user asks.
    /// </summary>
    public partial class AiTagWindow : Window
    {
        private readonly IReadOnlyList<LibraryTrack> _library;
        private readonly AppSettings _settings;
        private readonly List<AlbumChoice> _albums;

        private TagImportResult? _parsed;

        private bool _syncingLocal;

        private bool _installing;

        internal AiTagWindow(IReadOnlyList<LibraryTrack> library, AppSettings settings, string? albumKey)
        {
            _library = library;
            _settings = settings;

            InitializeComponent();

            _albums = library
                .GroupBy(track => track.AlbumKey)
                .Select(group => new AlbumChoice(group.Key, group.ToList()))
                .OrderBy(choice => choice.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            AlbumList.ItemsSource = _albums;

            EndpointUrlBox.Text = string.IsNullOrWhiteSpace(settings.AiEndpointUrl)
                ? TagExchange.DefaultEndpoint
                : settings.AiEndpointUrl;
            EndpointModelBox.Text = settings.AiEndpointModel;
            EndpointKeyBox.Text = settings.AiEndpointKey;

            int index = _albums.FindIndex(choice => choice.Key == albumKey);
            AlbumList.SelectedIndex = index >= 0 ? index : (_albums.Count > 0 ? 0 : -1);

            RefreshModels();
            SyncLocalMark();
        }

        /// <summary>The rows the user approved, or null when the window was closed.</summary>
        internal List<TagProposal>? Result { get; private set; }

        private AlbumChoice? Current => AlbumList.SelectedItem as AlbumChoice;

        private void AlbumList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            AlbumChoice? choice = Current;
            bool local = choice is not null && LocalAlbums.IsLocal(choice.Key, choice.Title);

            PromptBox.Text = choice is null
                ? string.Empty
                : TagExchange.BuildPrompt(choice.Tracks, _library, local);

            AnswerBox.Text = string.Empty;
            UseButton.IsEnabled = false;
            StatusText.Text = string.Empty;
            _parsed = null;
            SyncLocalMark();
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(PromptBox.Text);
                StatusText.Text = "Prompt copied. Paste it into the AI you use and bring the answer back.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "The clipboard is busy: " + ex.Message;
            }
        }

        private async void Ask_Click(object sender, RoutedEventArgs e)
        {
            if (Current is null)
            {
                return;
            }

            _settings.AiEndpointUrl = EndpointUrlBox.Text.Trim();
            _settings.AiEndpointModel = EndpointModelBox.Text.Trim();
            _settings.AiEndpointKey = EndpointKeyBox.Text.Trim();

            // Keep the endpoint the owner just used. The key goes to its DPAPI blob, never
            // into settings.json, and the store skips the write when nothing changed.
            SettingsStore.Save(_settings);

            AskButton.IsEnabled = false;
            StatusText.Text = "Asking the endpoint…";

            try
            {
                string answer = await TagExchange.AskAsync(
                    _settings.AiEndpointUrl,
                    _settings.AiEndpointModel,
                    _settings.AiEndpointKey,
                    PromptBox.Text,
                    CancellationToken.None);

                AnswerBox.Text = answer;
                CheckAnswer();
            }
            catch (Exception ex)
            {
                StatusText.Text = "The endpoint failed: " + ex.Message;
            }
            finally
            {
                AskButton.IsEnabled = true;
            }
        }

        /// <summary>
        /// Runs the model that lives on this PC. The answer lands in the same box a pasted
        /// one does, so it goes through the same validation before it can be applied.
        /// </summary>
        private async void Local_Click(object sender, RoutedEventArgs e)
        {
            if (Current is null)
            {
                return;
            }

            ModelFileInfo? model = ModelList.SelectedItem as ModelFileInfo ?? ModelInstaller.Select();
            if (model is null)
            {
                StatusText.Text = ModelInstaller.NoModelMessage;
                return;
            }

            string path = model.Path;

            LocalButton.IsEnabled = false;
            AskButton.IsEnabled = false;

            try
            {
                if (!LocalTagAi.Shared.IsLoaded || LocalTagAi.Shared.LoadedModel != Path.GetFileName(path))
                {
                    StatusText.Text = "Loading " + Path.GetFileName(path) + "…";
                    await LocalTagAi.Shared.LoadAsync(path, CancellationToken.None);
                }

                StatusText.Text = "Thinking on this PC…";
                LocalAnswer answer = await LocalTagAi.Shared.AskAsync(PromptBox.Text, CancellationToken.None);

                AnswerBox.Text = answer.Text;
                CheckAnswer();
                StatusText.Text = answer.TokensPerSecond.ToString("0.0") + " tok/s · " +
                                  answer.Tokens + " tokens in " + answer.Seconds.ToString("0.0") + "s · " +
                                  StatusText.Text;
            }
            catch (Exception ex)
            {
                StatusText.Text = "The local model failed: " + ex.Message;
            }
            finally
            {
                LocalButton.IsEnabled = true;
                AskButton.IsEnabled = true;
            }
        }

        private void Check_Click(object sender, RoutedEventArgs e) => CheckAnswer();

        private void CheckAnswer()
        {
            AlbumChoice? choice = Current;
            if (choice is null)
            {
                return;
            }

            TagImportResult parsed = TagExchange.Parse(
                AnswerBox.Text, choice.Tracks, LocalAlbums.IsLocal(choice.Key, choice.Title));
            if (parsed.Proposals.Count == 0)
            {
                _parsed = null;
                UseButton.IsEnabled = false;
                StatusText.Text = parsed.Error;
                return;
            }

            _parsed = parsed;
            UseButton.IsEnabled = true;
            StatusText.Text = parsed.ChangedFiles + " file(s) would change · " + parsed.Proposals.Count +
                              " row(s) for review. Nothing is written until you apply them.";
        }

        private void Use_Click(object sender, RoutedEventArgs e)
        {
            if (_parsed is null)
            {
                return;
            }

            Result = _parsed.Proposals;
            DialogResult = true;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>
        /// Diagnostics: runs the same no-model branch the owner sees and returns the status
        /// text. The gate checks that the window asks for nothing when no model is installed.
        /// </summary>
        internal string ProbeNoModelStatus()
        {
            ModelFileInfo? model = ModelInstaller.Select();
            StatusText.Text = model is null
                ? ModelInstaller.NoModelMessage
                : "Model present: " + model.Display;
            return StatusText.Text;
        }


        // ==================== F7: the local album mark ====================

        private void SyncLocalMark()
        {
            AlbumChoice? choice = Current;

            _syncingLocal = true;
            LocalAlbumCheck.IsEnabled = choice is not null;
            LocalAlbumCheck.IsChecked = choice is not null && LocalAlbums.IsLocal(choice.Key, choice.Title);
            _syncingLocal = false;
        }

        private void LocalAlbumCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncingLocal)
            {
                return;
            }

            AlbumChoice? choice = Current;
            if (choice is null)
            {
                return;
            }

            bool wanted = LocalAlbumCheck.IsChecked == true;
            try
            {
                LocalAlbums.SetLocal(choice.Key, wanted, choice.Title, choice.Artist);

                PromptBox.Text = TagExchange.BuildPrompt(choice.Tracks, _library, wanted);
                AnswerBox.Text = string.Empty;
                UseButton.IsEnabled = false;
                _parsed = null;
                StatusText.Text = wanted
                    ? "Marked local / not catalogable. No album or catalogue credit will be proposed and no catalogue is searched for it."
                    : "Mark removed. This album can use the catalogue again.";
            }
            catch (Exception ex)
            {
                SyncLocalMark();
                StatusText.Text = "The mark was not saved: " + ex.Message;
            }
        }

        // ==================== F6: the optional local model ====================

        private void RefreshModels()
        {
            IReadOnlyList<ModelFileInfo> files = ModelInstaller.List();

            ModelList.ItemsSource = null;
            ModelList.ItemsSource = files;

            if (files.Count > 0)
            {
                ModelList.SelectedItem = files.FirstOrDefault(file => file.IsPinned) ?? files[0];
            }

            ModelNoteText.Text = ModelInstaller.OriginNote(ModelInstaller.Pinned) +
                                 (files.Count == 0
                                     ? " No model is installed yet; the local button stays idle."
                                     : string.Empty);
        }

        private async void ImportModel_Click(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose the .gguf this build needs",
                Filter = "GGUF model (*.gguf)|*.gguf|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (picker.ShowDialog(this) != true)
            {
                return;
            }

            await RunModelInstallAsync(
                "Import",
                progress => ModelInstaller.ImportAsync(
                    picker.FileName, ModelInstaller.Pinned, progress, CancellationToken.None));
        }

        private async void DownloadModel_Click(object sender, RoutedEventArgs e)
        {
            string text = ModelUrlBox.Text.Trim();

            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? url) ||
                (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            {
                StatusText.Text = "Paste an http:// or https:// address you trust. The app has no default download.";
                return;
            }

            await RunModelInstallAsync(
                "Download",
                progress => ModelInstaller.DownloadAsync(
                    url, ModelInstaller.Pinned, progress, CancellationToken.None));
        }

        /// <summary>
        /// Both install paths land here: the file is only kept when its size and SHA-256 match
        /// the pinned build, and a refusal leaves nothing behind.
        /// </summary>
        private async Task RunModelInstallAsync(
            string phase,
            Func<IProgress<ModelProgress>, Task<ModelFileInfo>> work)
        {
            if (_installing)
            {
                return;
            }

            _installing = true;
            ImportButton.IsEnabled = false;
            DownloadButton.IsEnabled = false;
            ModelProgressBar.Visibility = Visibility.Visible;
            ModelProgressBar.Value = 0;
            StatusText.Text = phase + ": reading and checking the bytes against the pinned SHA-256…";

            var progress = new Progress<ModelProgress>(update =>
            {
                ModelProgressBar.Value = update.Fraction * 100;
                StatusText.Text = phase + ": " + update.Done + " / " + update.Total + " bytes";
            });

            try
            {
                ModelFileInfo info = await work(progress);

                RefreshModels();
                ModelList.SelectedItem = ModelInstaller.List().FirstOrDefault(
                    file => string.Equals(file.Path, info.Path, StringComparison.OrdinalIgnoreCase));

                StatusText.Text = "Accepted " + info.Name + " (" + info.SizeText +
                                  "). Its SHA-256 matches the pinned build.";
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Cancelled. No model was installed.";
            }
            catch (ModelRejectedException ex)
            {
                StatusText.Text = "Refused: " + ex.Message + " Nothing was installed.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "The model was not installed: " + ex.Message;
            }
            finally
            {
                ModelProgressBar.Visibility = Visibility.Collapsed;
                ImportButton.IsEnabled = true;
                DownloadButton.IsEnabled = true;
                _installing = false;
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }
    }

    /// <summary>One album as the list shows it.</summary>
    internal sealed class AlbumChoice
    {
        public AlbumChoice(string key, List<LibraryTrack> tracks)
        {
            Key = key;
            Tracks = tracks;

            string album = Dominant(tracks.Select(track => track.Album));
            string folder = FolderOf(tracks.Count > 0 ? tracks[0].Path : string.Empty);
            Title = album.Length > 0 ? album : (folder.Length > 0 ? folder : "Unknown album");

            string artist = Dominant(tracks.Select(track => track.AlbumArtist));
            if (artist.Length == 0)
            {
                artist = Dominant(tracks.Select(track => track.Artist));
            }

            Artist = artist;
            Subtitle = (artist.Length > 0 ? artist + " · " : string.Empty) + tracks.Count + " file(s)";
        }

        public string Key { get; }

        public List<LibraryTrack> Tracks { get; }

        public string Title { get; }

        public string Artist { get; }

        public string Subtitle { get; }

        private static string Dominant(IEnumerable<string> values) =>
            values
                .Select(value => (value ?? string.Empty).Trim())
                .Where(value => value.Length > 0)
                .GroupBy(value => value, StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key)
                .FirstOrDefault() ?? string.Empty;

        private static string FolderOf(string path)
        {
            try
            {
                string? folder = Path.GetDirectoryName(path);
                return folder is null ? string.Empty : Path.GetFileName(folder);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }
}
