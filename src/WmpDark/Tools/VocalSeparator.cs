using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Vorbis;
using NAudio.Wave;
using SherpaOnnx;

namespace WmpDark.Tools
{
    /// <summary>What one separation run produced.</summary>
    internal sealed class SeparationResult
    {
        public string VocalsPath { get; init; } = string.Empty;

        public string InstrumentalPath { get; init; } = string.Empty;

        public double Seconds { get; init; }

        public double RealTimeFactor { get; init; }
    }

    /// <summary>
    /// The AI vocal remover: UVR's MDX-Net instrumental model, run on this machine through
    /// sherpa-onnx. No account, no upload, no network at run time once the weights are on
    /// disk. Stems go to %LOCALAPPDATA%\WmpDark\stems and the original file is never written.
    /// </summary>
    internal static class VocalSeparator
    {
        public const string ModelFile = "UVR-MDX-NET-Inst_HQ_3.onnx";

        /// <summary>Published size, for the download prompt.</summary>
        public const string ModelSize = "64 MB";

        private const string ModelSha256 = "c207b845d51dc1303c543503f6f5a8b596da5d7de97bead77b3e16ec38e8d5b3";

        private const string ModelUrl =
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/source-separation-models/" + ModelFile;

        private static readonly HttpClient Http = CreateHttp();

        public static string DataFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WmpDark");

        public static string ModelFolder => Path.Combine(DataFolder, "models");

        public static string StemFolder => Path.Combine(DataFolder, "stems");

        /// <summary>The weights, when they have been downloaded.</summary>
        public static string? FindModel()
        {
            string path = Path.Combine(ModelFolder, ModelFile);
            return File.Exists(path) ? path : null;
        }

        private static HttpClient CreateHttp()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WmpDark/1.0");
            return client;
        }

        /// <summary>
        /// Downloads the model once, verifying its published SHA-256, and returns its path.
        /// </summary>
        public static async Task<string> DownloadModelAsync(IProgress<double>? progress, CancellationToken token)
        {
            Directory.CreateDirectory(ModelFolder);

            string target = Path.Combine(ModelFolder, ModelFile);
            string partial = target + ".part";

            using (var response = await Http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();

                long total = response.Content.Headers.ContentLength ?? 0;
                long copied = 0;

                await using (Stream input = await response.Content.ReadAsStreamAsync(token))
                await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
                {
                    var buffer = new byte[1 << 20];
                    int read;

                    while ((read = await input.ReadAsync(buffer, token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        copied += read;

                        if (total > 0)
                        {
                            progress?.Report((double)copied / total);
                        }
                    }
                }
            }

            string hash;

            await using (var file = File.OpenRead(partial))
            {
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token)).ToLowerInvariant();
            }

            if (!string.Equals(hash, ModelSha256, StringComparison.Ordinal))
            {
                File.Delete(partial);
                throw new InvalidOperationException("The downloaded model did not match its published SHA-256.");
            }

            File.Move(partial, target, true);
            return target;
        }

        /// <summary>
        /// Separates one file into vocals and instrumental, overwriting the previous stems for
        /// that name. Blocking and CPU heavy: call it from a background task. Cancellation is
        /// honoured while the file is read, not in the middle of the model run.
        /// </summary>
        public static SeparationResult Separate(string path, CancellationToken token)
        {
            string model = FindModel()
                ?? throw new InvalidOperationException("The separation model is not installed yet.");

            (float[][] channels, int sampleRate) = ReadChannels(path, token);

            if (channels.Length == 0 || channels[0].Length == 0)
            {
                throw new InvalidOperationException("That file has no audio this engine can read.");
            }

            var config = new OfflineSourceSeparationConfig();
            config.Model.Uvr.Model = model;
            config.Model.NumThreads = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);

            Directory.CreateDirectory(StemFolder);

            string stem = Path.GetFileNameWithoutExtension(path);
            string vocals = Path.Combine(StemFolder, stem + " - vocals.wav");
            string instrumental = Path.Combine(StemFolder, stem + " - instrumental.wav");

            var stopwatch = Stopwatch.StartNew();

            using (var separator = new OfflineSourceSeparation(config))
            {
                using SourceSeparationOutput output = separator.Process(channels, sampleRate);

                // sherpa returns the model's own stem first and the residual second. This
                // model separates the instrumental, so stem 0 is the mix without the voice
                // and stem 1 is the voice (measured: 85% vs 31% of its energy under 150 Hz).
                // Both come back at the model's 44.1 kHz.
                if (!output.SaveStemToWaveFile(1, vocals) || !output.SaveStemToWaveFile(0, instrumental))
                {
                    throw new InvalidOperationException("The model ran but its stems could not be written.");
                }
            }

            stopwatch.Stop();

            double audio = channels[0].Length / (double)Math.Max(sampleRate, 1);

            return new SeparationResult
            {
                VocalsPath = vocals,
                InstrumentalPath = instrumental,
                Seconds = stopwatch.Elapsed.TotalSeconds,
                RealTimeFactor = audio > 0 ? stopwatch.Elapsed.TotalSeconds / audio : 0
            };
        }

        /// <summary>Reads the file into one float array per channel (the first two at most).</summary>
        private static (float[][] Channels, int SampleRate) ReadChannels(string path, CancellationToken token)
        {
            using WaveStream reader = OpenReader(path);

            int channels = Math.Max(1, reader.WaveFormat.Channels);
            ISampleProvider samples = reader.ToSampleProvider();

            var interleaved = new List<float>();
            var buffer = new float[32768];
            int read;

            while ((read = samples.Read(buffer)) > 0)
            {
                interleaved.AddRange(buffer.AsSpan(0, read));
                token.ThrowIfCancellationRequested();
            }

            int frames = interleaved.Count / channels;
            int used = Math.Min(2, channels);
            var result = new float[used][];

            for (int c = 0; c < used; c++)
            {
                result[c] = new float[frames];
            }

            for (int frame = 0; frame < frames; frame++)
            {
                for (int c = 0; c < used; c++)
                {
                    result[c][frame] = interleaved[frame * channels + c];
                }
            }

            return (result, reader.WaveFormat.SampleRate);
        }

        /// <summary>The same decoder rules the native player uses.</summary>
        private static WaveStream OpenReader(string path)
        {
            string extension = Path.GetExtension(path);

            if (extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".opus", StringComparison.OrdinalIgnoreCase))
            {
                return new VorbisWaveReader(path);
            }

            if (extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".aiff", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".aif", StringComparison.OrdinalIgnoreCase))
            {
                return new AudioFileReader(path);
            }

            return new MediaFoundationReader(path);
        }
    }
}
