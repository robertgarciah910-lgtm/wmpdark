using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using WmpDark.Tools;

namespace WmpDark
{
    /// <summary>
    /// Runs the AI vocal remover on one playlist entry. The model and the stems live under
    /// %LOCALAPPDATA%\WmpDark; nothing is ever written next to the user's music.
    /// </summary>
    public partial class VocalRemoverWindow : Window
    {
        private readonly Track _track;
        private readonly MainWindow _owner;

        private CancellationTokenSource? _cancel;
        private SeparationResult? _result;
        private bool _busy;

        internal VocalRemoverWindow(Track track, MainWindow owner)
        {
            _track = track;
            _owner = owner;

            InitializeComponent();

            TrackTitle.Text = track.Title;
            TrackArtist.Text = string.IsNullOrWhiteSpace(track.Artist) ? track.Path : track.Artist;

            UpdateState();
        }

        /// <summary>One source of truth for what the buttons may do right now.</summary>
        private void UpdateState()
        {
            bool installed = VocalSeparator.FindModel() is not null;

            ModelText.Text = installed
                ? "Model: " + VocalSeparator.ModelFile + " (installed)"
                : "Model: " + VocalSeparator.ModelFile + " is not installed (" + VocalSeparator.ModelSize +
                  ", one download). It is UVR's MDX-Net instrumental model and runs offline.";

            DownloadButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            DownloadButton.IsEnabled = !_busy;
            SeparateButton.IsEnabled = installed && !_busy;
            CancelButton.IsEnabled = _busy;
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            _busy = true;
            UpdateState();

            StatusText.Text = "Downloading the model...";
            Progress.Value = 0;

            var report = new Progress<double>(fraction => Progress.Value = fraction * 100);

            try
            {
                await VocalSeparator.DownloadModelAsync(report, CancellationToken.None);
                Progress.Value = 100;
                StatusText.Text = "Model installed. Ready to separate.";
            }
            catch (Exception ex)
            {
                Progress.Value = 0;
                StatusText.Text = "Download failed: " + ex.Message;
            }
            finally
            {
                _busy = false;
                UpdateState();
            }
        }

        private async void Separate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || VocalSeparator.FindModel() is null)
            {
                return;
            }

            _cancel = new CancellationTokenSource();
            _result = null;
            ResultCard.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = true;

            _busy = true;
            UpdateState();

            StatusText.Text = "Running the model on the CPU. A three minute song takes about a minute and a half here.";

            try
            {
                _result = await Task.Run(() => VocalSeparator.Separate(_track.Path, _cancel.Token), _cancel.Token);

                ResultText.Text = "Done in " + _result.Seconds.ToString("0") + " s (real time factor " +
                                  _result.RealTimeFactor.ToString("0.00") + ").\n" +
                                  Path.GetFileName(_result.InstrumentalPath) + "\n" +
                                  Path.GetFileName(_result.VocalsPath);

                ResultCard.Visibility = Visibility.Visible;
                Progress.Value = 100;
                StatusText.Text = "Stems written to " + VocalSeparator.StemFolder;
            }
            catch (OperationCanceledException)
            {
                Progress.Value = 0;
                StatusText.Text = "Cancelled.";
            }
            catch (Exception ex)
            {
                Progress.Value = 0;
                StatusText.Text = "Separation failed: " + ex.Message;
            }
            finally
            {
                Progress.IsIndeterminate = false;
                _busy = false;
                _cancel.Dispose();
                _cancel = null;
                UpdateState();
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _cancel?.Cancel();
            StatusText.Text = "Cancelling: the model finishes the current run before it stops.";
        }

        private void PlayInstrumental_Click(object sender, RoutedEventArgs e)
        {
            if (_result is not null)
            {
                _owner.PlaySeparatedFile(_result.InstrumentalPath);
                StatusText.Text = "Playing the instrumental from the playlist.";
            }
        }

        private void AddToPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_result is not null)
            {
                _owner.AddSeparatedFiles(_result.InstrumentalPath, _result.VocalsPath);
                StatusText.Text = "Instrumental and vocals added to the playlist.";
            }
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(VocalSeparator.StemFolder);
            ShellReveal.Show(_result?.InstrumentalPath ?? VocalSeparator.StemFolder, VocalSeparator.StemFolder);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            _cancel?.Cancel();
            Close();
        }
    }
}
