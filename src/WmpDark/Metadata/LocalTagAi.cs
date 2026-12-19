using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.Logging.Abstractions;

namespace WmpDark.Metadata
{
    /// <summary>What the local model answered, with the cost of asking it.</summary>
    public sealed class LocalAnswer
    {
        public string Text { get; set; } = string.Empty;

        public int Tokens { get; set; }

        public double Seconds { get; set; }

        public string Model { get; set; } = string.Empty;

        public double TokensPerSecond => Seconds > 0 ? Tokens / Seconds : 0;
    }

    /// <summary>
    /// The tag assistant's own model: a GGUF file in the app's models folder, run on this
    /// machine with llama.cpp. No network, no key, no account.
    ///
    /// It only ever produces text. Its answer goes through TagExchange.Parse exactly like a
    /// pasted one, so a model that invents a title cannot write anything by itself.
    /// </summary>
    public sealed class LocalTagAi : IDisposable
    {
        private static readonly Lazy<LocalTagAi> Instance = new Lazy<LocalTagAi>(() => new LocalTagAi());

        private LLamaWeights? _weights;
        private StatelessExecutor? _executor;
        private string _loadedPath = string.Empty;

        public static LocalTagAi Shared => Instance.Value;

        /// <summary>Where the app looks for the model it runs itself.</summary>
        public static string ModelFolder => Path.Combine(ProfilePaths.Directory, "models");

        /// <summary>
        /// The model the assistant runs: the pinned build when it is present, else the first
        /// file by name. Never "the biggest one", so the choice does not change by accident.
        /// </summary>
        public static string? FindModel() => ModelInstaller.Select()?.Path;

        public bool IsLoaded => _executor is not null;

        public string LoadedModel => _loadedPath.Length == 0 ? string.Empty : Path.GetFileName(_loadedPath);

        /// <summary>Loads the weights once; a second call with the same file is free.</summary>
        public async Task LoadAsync(string path, CancellationToken token)
        {
            if (_executor is not null && string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // The assistant only ever runs the build the calibration measured. A file that
            // does not match the pinned bytes is refused here, not silently used.
            ModelCheckResult check = ModelInstaller.Verify(path, ModelInstaller.Pinned);
            if (!check.Ok)
            {
                throw new ModelRejectedException(
                    "This file is not the pinned model build, so it will not be loaded. " + check.Detail);
            }

            Dispose();

            var parameters = new ModelParams(path)
            {
                ContextSize = 4096,
                // CPU only: the app ships no CUDA runtime, so this must not depend on a GPU.
                GpuLayerCount = 0,
                Threads = Math.Max(2, Environment.ProcessorCount / 2)
            };

            _weights = await LLamaWeights.LoadFromFileAsync(parameters, token).ConfigureAwait(false);
            _executor = new StatelessExecutor(_weights, parameters, NullLogger.Instance)
            {
                ApplyTemplate = true
            };
            _loadedPath = path;
        }

        /// <summary>Runs the prompt and returns the raw answer, still unvalidated.</summary>
        public async Task<LocalAnswer> AskAsync(string prompt, CancellationToken token)
        {
            if (_executor is null)
            {
                throw new InvalidOperationException("No local model is loaded.");
            }

            var inference = new InferenceParams
            {
                MaxTokens = 900,
                AntiPrompts = new[] { "<|im_end|>", "<|endoftext|>" },
                SamplingPipeline = new DefaultSamplingPipeline
                {
                    // Near-greedy: tags are a lookup, not a poem.
                    Temperature = 0.1f,
                    TopP = 0.9f,
                    RepeatPenalty = 1.05f
                }
            };

            var text = new StringBuilder();
            int tokens = 0;
            var watch = Stopwatch.StartNew();

            await foreach (string piece in _executor.InferAsync(prompt, inference, token).ConfigureAwait(false))
            {
                text.Append(piece);
                tokens++;
            }

            watch.Stop();

            return new LocalAnswer
            {
                Text = text.ToString(),
                Tokens = tokens,
                Seconds = watch.Elapsed.TotalSeconds,
                Model = LoadedModel
            };
        }

        public void Dispose()
        {
            _executor = null;
            _weights?.Dispose();
            _weights = null;
            _loadedPath = string.Empty;
        }
    }
}
