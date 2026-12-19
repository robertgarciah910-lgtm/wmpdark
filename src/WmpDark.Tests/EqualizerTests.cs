using System;
using NAudio.Wave;
using WmpDark.Playback;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// Measures the 10-band equaliser on its own: flat must be bit-exact, a band gain must
    /// move that band by the decibels it asks for, neighbouring bands must stay put, and the
    /// preamp must scale by its own decibels. The same stage runs on the 48 kHz chain and on
    /// the hi-res path at the file's rate, so both rates are measured.
    /// </summary>
    public class EqualizerTests
    {
        private const int Bands = EqualizerPresets.BandCount;

        [Fact]
        public void FlatCurveIsUnity()
        {
            const int samples = 16384;

            float[] input = Render(new ToneSource(44100, 1000, 0.5), samples);
            var eq = new EqualizerSampleProvider(new ToneSource(44100, 1000, 0.5));
            eq.Update(new float[Bands], 0f, enabled: true);

            float[] output = Render(eq, samples);

            // Ten cascaded biquads at 0 dB are the identity curve; what is left is float
            // rounding, far below the smallest step of 24-bit audio (about -140 dB).
            double peak = 0;
            for (int i = 0; i < samples; i++)
            {
                peak = Math.Max(peak, Math.Abs(output[i] - input[i]));
            }

            Assert.True(peak < 1e-6, "flat curve deviated by " + peak);
        }

        [Theory]
        [InlineData(44100)]
        [InlineData(96000)]
        public void BoostMovesTheBandByItsDecibels(int rate)
        {
            double measured = MeasureRatio(rate, 1000, 1000, 12f, 0f);
            Assert.InRange(measured, 11.5, 12.5);
        }

        [Fact]
        public void CutMovesTheBandByItsDecibels()
        {
            double measured = MeasureRatio(44100, 1000, 1000, -12f, 0f);
            Assert.InRange(measured, -12.5, -11.5);
        }

        [Fact]
        public void BoostInAnotherBandLeavesTheToneAlone()
        {
            double measured = MeasureRatio(44100, 1000, 31, 12f, 0f);
            Assert.InRange(measured, -0.5, 0.5);
        }

        [Fact]
        public void PreampScalesTheWholeSignal()
        {
            double measured = MeasureRatio(44100, 1000, 0, 0f, -6f);
            Assert.InRange(measured, -6.3, -5.7);
        }

        [Fact]
        public void DisabledCurveIsIgnored()
        {
            double measured = MeasureRatio(44100, 1000, 1000, 12f, 0f, enabled: false);
            Assert.InRange(measured, -0.01, 0.01);
        }

        /// <summary>Band gain (or preamp) in dB, against the same tone with no equaliser.</summary>
        private static double MeasureRatio(int rate, int toneHz, int bandHz, float bandGain, float preampDb, bool enabled = true)
        {
            const int samples = 32768;
            const int skip = 8192;

            float[] plain = Render(new ToneSource(rate, toneHz, 0.25), samples);

            var gains = new float[Bands];
            int band = Array.IndexOf(EqualizerPresets.Frequencies, (float)bandHz);
            if (band >= 0)
            {
                gains[band] = bandGain;
            }

            var eq = new EqualizerSampleProvider(new ToneSource(rate, toneHz, 0.25));
            eq.Update(gains, preampDb, enabled);

            float[] shaped = Render(eq, samples);

            return Decibels(Rms(shaped, skip) / Rms(plain, skip));
        }

        private static double Decibels(double ratio) => 20 * Math.Log10(ratio);

        private static double Rms(float[] samples, int skip)
        {
            double sum = 0;

            for (int i = skip; i < samples.Length; i++)
            {
                sum += (double)samples[i] * samples[i];
            }

            return Math.Sqrt(sum / (samples.Length - skip));
        }

        private static float[] Render(ISampleProvider source, int count)
        {
            var buffer = new float[count];
            int total = 0;

            while (total < count)
            {
                int read = source.Read(buffer.AsSpan(total));
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            return buffer;
        }

        /// <summary>A mono sine computed from the sample index, so two runs are identical.</summary>
        private sealed class ToneSource : ISampleProvider
        {
            private readonly double _step;
            private long _position;

            public ToneSource(int rate, double frequency, double amplitude)
            {
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
                _step = 2 * Math.PI * frequency / rate;
                Amplitude = amplitude;
            }

            public WaveFormat WaveFormat { get; }

            public double Amplitude { get; }

            public int Read(Span<float> buffer)
            {
                for (int i = 0; i < buffer.Length; i++)
                {
                    buffer[i] = (float)(Amplitude * Math.Sin(_step * _position));
                    _position++;
                }

                return buffer.Length;
            }
        }
    }
}
