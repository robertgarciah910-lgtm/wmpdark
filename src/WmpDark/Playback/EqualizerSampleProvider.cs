using System;
using System.Threading;
using NAudio.Dsp;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>
    /// Passes the stream through untouched and keeps the newest samples for the waveform
    /// view. The hi-res path taps the stream after the equaliser, so the scope shows what
    /// the device is about to receive.
    /// </summary>
    internal sealed class WaveformTapSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly float[] _wave = new float[2048];
        private int _wavePos;

        public WaveformTapSampleProvider(ISampleProvider source)
        {
            _source = source;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);

            for (int i = 0; i < read; i++)
            {
                _wave[_wavePos] = buffer[i];
                _wavePos = (_wavePos + 1) % _wave.Length;
            }

            return read;
        }

        /// <summary>Most recent samples, oldest first, for the waveform view.</summary>
        public void Snapshot(Span<float> destination)
        {
            int length = Math.Min(destination.Length, _wave.Length);
            int start = (_wavePos - length + _wave.Length) % _wave.Length;

            for (int i = 0; i < length; i++)
            {
                destination[i] = _wave[(start + i) % _wave.Length];
            }
        }
    }

    /// <summary>
    /// A real 10-band peaking equaliser plus a preamp stage, implemented as a streaming
    /// sample provider. The hosted WMP control has no equaliser API on this build, so this
    /// is what makes a graphic EQ possible at all.
    ///
    /// The filter coefficient rebuild happens on the audio thread whenever the UI publishes
    /// a new curve, which avoids locking the render callback.
    /// </summary>
    internal sealed class EqualizerSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly BiQuadFilter[][] _filters;
        private readonly float[] _applied = new float[EqualizerPresets.BandCount];

        private float[] _gains = new float[EqualizerPresets.BandCount];
        private float _preampDb;
        private float _preamp = 1f;
        private bool _dirty = true;

        private readonly float[] _wave;
        private int _wavePos;

        public EqualizerSampleProvider(ISampleProvider source)
        {
            _source = source;
            WaveFormat format = source.WaveFormat;
            int channels = Math.Clamp(format.Channels, 1, 2);

            _filters = new BiQuadFilter[EqualizerPresets.BandCount][];
            for (int band = 0; band < _filters.Length; band++)
            {
                _filters[band] = new BiQuadFilter[channels];
                for (int channel = 0; channel < channels; channel++)
                {
                    _filters[band][channel] = BiQuadFilter.PeakingEQ(format.SampleRate, EqualizerPresets.Frequencies[band], 1.1f, 0f);
                }
            }

            _wave = new float[2048];
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        /// <summary>Copies the published curve; safe to call from the UI thread.</summary>
        public void Update(float[] gains, float preampDb, bool enabled)
        {
            var copy = new float[EqualizerPresets.BandCount];
            for (int i = 0; i < copy.Length && i < gains.Length; i++)
            {
                copy[i] = enabled ? Math.Clamp(gains[i], -15f, 15f) : 0f;
            }

            _gains = copy;
            _preampDb = enabled ? Math.Clamp(preampDb, -15f, 15f) : 0f;
            _dirty = true;
        }

        /// <summary>Most recent output samples, oldest first, for the waveform view.</summary>
        public void Snapshot(Span<float> destination)
        {
            int length = Math.Min(destination.Length, _wave.Length);
            int start = (_wavePos - length + _wave.Length) % _wave.Length;

            for (int i = 0; i < length; i++)
            {
                destination[i] = _wave[(start + i) % _wave.Length];
            }

            if (length < destination.Length)
            {
                destination.Slice(length).Clear();
            }
        }

        public int Read(Span<float> buffer)
        {
            int read = _source.Read(buffer);
            if (read <= 0)
            {
                return read;
            }

            if (_dirty)
            {
                Rebuild();
            }

            WaveFormat format = WaveFormat;
            int channels = Math.Clamp(format.Channels, 1, 2);
            int stride = format.Channels;

            for (int i = 0; i < read; i++)
            {
                int channel = i % stride;
                if (channel < channels)
                {
                    float sample = buffer[i];
                    for (int band = 0; band < _filters.Length; band++)
                    {
                        sample = _filters[band][channel].Transform(sample);
                    }

                    buffer[i] = sample * _preamp;
                }
            }

            // Mono fold-down for the scope, one point per frame.
            for (int i = 0; i + stride <= read; i += stride)
            {
                float sum = 0;
                for (int c = 0; c < stride; c++)
                {
                    sum += buffer[i + c];
                }

                _wave[_wavePos] = sum / stride;
                _wavePos = (_wavePos + 1) % _wave.Length;
            }

            return read;
        }

        private void Rebuild()
        {
            float rate = WaveFormat.SampleRate;
            int channels = Math.Clamp(WaveFormat.Channels, 1, 2);

            for (int band = 0; band < _filters.Length; band++)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    _filters[band][channel].SetPeakingEq(rate, EqualizerPresets.Frequencies[band], 1.1f, _gains[band]);
                }

                _applied[band] = _gains[band];
            }

            _preamp = (float)Math.Pow(10.0, _preampDb / 20.0);
            _dirty = false;
        }
    }
}
