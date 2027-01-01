using System;
using System.Threading;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>
    /// NAudio sample-provider stage for WmpDark's original AM radio mode.
    /// When off it passes audio through untouched. When on it processes stereo blocks
    /// with <see cref="AmRadioProcessor"/> and returns the same frame count.
    /// </summary>
    internal sealed class AmRadioSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _sampleRate;
        private readonly int _channels;
        private readonly bool _supported;

        private readonly float[] _left = new float[AmRadioProcessor.MaxBlockFrames];
        private readonly float[] _right = new float[AmRadioProcessor.MaxBlockFrames];
        private readonly float[] _outLeft = new float[AmRadioProcessor.MaxBlockFrames];
        private readonly float[] _outRight = new float[AmRadioProcessor.MaxBlockFrames];

        private volatile bool _enabled;
        private AmRadioOptions _options = new AmRadioOptions();
        private int _reset = 1;
        private AmRadioProcessor? _processor;

        public AmRadioSampleProvider(ISampleProvider source)
        {
            _source = source;
            _sampleRate = source.WaveFormat.SampleRate;
            _channels = source.WaveFormat.Channels;
            _supported = _channels == 2 && AmRadioProcessor.IsSupportedSampleRate(_sampleRate);
        }

        public WaveFormat WaveFormat => _source.WaveFormat;
        public bool Supported => _supported;
        public bool Active => _supported && _enabled;

        public void Update(bool enabled, AmRadioOptions options)
        {
            bool wasEnabled = _enabled;
            _options = options.Clone();
            _enabled = enabled && _supported;
            if (_enabled)
            {
                Interlocked.Exchange(ref _reset, 1);
            }
            else
            {
                Interlocked.Exchange(ref _reset, 0);
                if (wasEnabled) _processor = null;
            }
        }

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);
            if (read <= 0 || !_enabled || !_supported) return read;

            if (Interlocked.Exchange(ref _reset, 0) == 1 || _processor is null)
            {
                _processor = new AmRadioProcessor(_sampleRate, _options);
            }

            int frames = read / 2;
            int offset = 0;
            while (frames > 0)
            {
                int count = Math.Min(frames, AmRadioProcessor.MaxBlockFrames);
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
