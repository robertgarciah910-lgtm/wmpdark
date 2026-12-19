using System;
using System.Threading;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>
    /// NAudio sample-provider stage for the FM KPAS simulator. It sits in the native
    /// playback chain after the equaliser and passes the stream through untouched while
    /// the toolbar button is off. When it is on, the stereo frames go through the
    /// <see cref="FmKpasProcessor"/> in blocks of at most 8192 frames and come back with
    /// the same frame count, so track length, seeking and gapless hand-offs do not change.
    /// </summary>
    internal sealed class FmKpasSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _sampleRate;
        private readonly int _channels;
        private readonly bool _supported;

        private readonly float[] _left = new float[FmKpasProcessor.MaxBlockFrames];
        private readonly float[] _right = new float[FmKpasProcessor.MaxBlockFrames];
        private readonly float[] _outLeft = new float[FmKpasProcessor.MaxBlockFrames];
        private readonly float[] _outRight = new float[FmKpasProcessor.MaxBlockFrames];

        private volatile bool _enabled;
        private FmKpasOptions _options = new FmKpasOptions();
        private int _reset = 1;
        private FmKpasProcessor? _processor;

        public FmKpasSampleProvider(ISampleProvider source)
        {
            _source = source;
            _sampleRate = source.WaveFormat.SampleRate;
            _channels = source.WaveFormat.Channels;
            _supported = _channels == 2 && FmKpasProcessor.IsSupportedSampleRate(_sampleRate);
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public bool Supported => _supported;

        public bool Active => _supported && _enabled;

        public int SampleRate => _sampleRate;

        /// <summary>Publishes the switch and the parameters. Safe to call from the UI thread.</summary>
        public void Update(bool enabled, FmKpasOptions options)
        {
            bool wasEnabled = _enabled;
            _options = options.Clone();
            _enabled = enabled && _supported;

            if (_enabled)
            {
                // A fresh start after being off (or a parameter change) rebuilds the DSP
                // state on the audio thread instead of carrying stale resampler history.
                Interlocked.Exchange(ref _reset, 1);
            }
            else
            {
                Interlocked.Exchange(ref _reset, 0);
                if (wasEnabled)
                {
                    _processor = null;
                }
            }
        }

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);
            if (read <= 0 || !_enabled || !_supported)
            {
                return read;
            }

            if (Interlocked.Exchange(ref _reset, 0) == 1 || _processor is null)
            {
                _processor = new FmKpasProcessor(_sampleRate, _options);
            }

            int frames = read / 2;
            int offset = 0;

            while (frames > 0)
            {
                int count = Math.Min(frames, FmKpasProcessor.MaxBlockFrames);

                for (int i = 0; i < count; i++)
                {
                    _left[i] = buffer[(offset + i) * 2];
                    _right[i] = buffer[(offset + i) * 2 + 1];
                }

                _processor.ProcessBlock(
                    _left.AsSpan(0, count),
                    _right.AsSpan(0, count),
                    _outLeft.AsSpan(0, count),
                    _outRight.AsSpan(0, count));

                for (int i = 0; i < count; i++)
                {
                    buffer[(offset + i) * 2] = _outLeft[i];
                    buffer[(offset + i) * 2 + 1] = _outRight[i];
                }

                offset += count;
                frames -= count;
            }

            return read;
        }
    }
}
