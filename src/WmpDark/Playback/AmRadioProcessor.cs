using System;

namespace WmpDark.Playback
{
    /// <summary>Original radio color presets for WmpDark's AM Radio mode (not based on any third-party product).</summary>
    public enum AmRadioPreset
    {
        Table = 0,
        Portable = 1,
        Car = 2
    }

    /// <summary>
    /// Parameters for the AM Radio simulator. Defaults are "tuned in, clean radio color".
    /// Deterministic when <see cref="NoiseSeed"/> is fixed.
    /// </summary>
    public sealed class AmRadioOptions
    {
        /// <summary>0 = fully tuned. 1 = fully off-tune/static.</summary>
        public double TuningOffset { get; set; } = 0.0;

        /// <summary>Wet/dry mix in percent.</summary>
        public double Mix { get; set; } = 100.0;

        public AmRadioPreset Preset { get; set; } = AmRadioPreset.Table;

        /// <summary>Simple room/distance feel, 0..100.</summary>
        public double Room { get; set; } = 15.0;

        /// <summary>Signal drive before limiting, 0.5..2.0.</summary>
        public double Drive { get; set; } = 1.0;

        public ulong NoiseSeed { get; set; } = 0xC0FFEE1234ABCDEFUL;

        public AmRadioOptions Clone() => (AmRadioOptions)MemberwiseClone();
    }

    /// <summary>
    /// Original AM-radio-style DSP. It does not model a real broadcast chain and does not
    /// use any third-party assets. The effect is: band-limited radio color + soft drive +
    /// mild flutter/fading, blended with procedural static/hum when detuned.
    /// </summary>
    internal sealed class AmRadioProcessor
    {
        public const int MaxBlockFrames = 8192;

        public static bool IsSupportedSampleRate(int rate) =>
            rate == 44100 || rate == 48000 || rate == 88200 || rate == 96000 ||
            rate == 176400 || rate == 192000 || rate == 352800 || rate == 384000;

        private readonly int _sampleRate;
        private readonly AmRadioOptions _options;

        // state
        private ulong _noise;
        private float _lpL, _lpR;
        private float _hpL, _hpR;
        private float _hp2L, _hp2R;
        private float _flutterPhase;
        private float _humPhase;
        private float _noiseLp;
        private float _crackle;
        private float _fade;

        public AmRadioProcessor(int sampleRate, AmRadioOptions options)
        {
            if (!IsSupportedSampleRate(sampleRate))
                throw new ArgumentOutOfRangeException(nameof(sampleRate), "Unsupported sample rate for AM radio mode.");
            _sampleRate = sampleRate;
            _options = options.Clone();
            _noise = _options.NoiseSeed == 0 ? 0xC0FFEE1234ABCDEFUL : _options.NoiseSeed;
            _fade = 1f;
        }

        public void ProcessBlock(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> outLeft, Span<float> outRight)
        {
            int count = Math.Min(left.Length, Math.Min(right.Length, Math.Min(outLeft.Length, outRight.Length)));
            if (count > MaxBlockFrames) count = MaxBlockFrames;

            float tuning = Clamp01((float)_options.TuningOffset);
            float mix = Clamp01((float)_options.Mix / 100.0f);
            float room = Clamp01((float)_options.Room / 100.0f);
            float drive = Clamp((float)_options.Drive, 0.5f, 2.0f);

            // Preset shapes (original values).
            float lowpassHz, highpassHz, noiseTone, flutterDepth, driveMul, roomDamp;
            switch (_options.Preset)
            {
                case AmRadioPreset.Portable:
                    lowpassHz = 3200f; highpassHz = 260f; noiseTone = 0.55f; flutterDepth = 0.10f; driveMul = 1.15f; roomDamp = 0.65f;
                    break;
                case AmRadioPreset.Car:
                    lowpassHz = 4500f; highpassHz = 120f; noiseTone = 0.35f; flutterDepth = 0.06f; driveMul = 1.0f; roomDamp = 0.45f;
                    break;
                default: // Table
                    lowpassHz = 5000f; highpassHz = 160f; noiseTone = 0.45f; flutterDepth = 0.08f; driveMul = 1.05f; roomDamp = 0.55f;
                    break;
            }

            float lpA = ExpA(lowpassHz);
            float hpA = ExpA(highpassHz);
            float roomLpA = ExpA(1800f + (1f - room) * 4500f);
            float noiseLpA = 0.02f + noiseTone * 0.25f;

            // Tuning: tuned => strong signal, little noise. Off-tune => weak/noisy.
            float signalGain = 1.0f - 0.78f * tuning;
            float noiseGain = 0.008f + 0.45f * tuning;
            float clarity = 1.0f - tuning;
            float flutterAmount = flutterDepth * (0.25f + 0.75f * tuning);

            float humHz = 60f;
            float flutterHz = 2.2f + 1.3f * tuning;
            float humInc = 2f * (float)Math.PI * humHz / _sampleRate;
            float flutterInc = 2f * (float)Math.PI * flutterHz / _sampleRate;

            for (int i = 0; i < count; i++)
            {
                float inL = left[i];
                float inR = right[i];
                float dryL = inL;
                float dryR = inR;

                // band limit (simple one-pole HP + one-pole LP)
                _hpL += hpA * (inL - _hpL);
                _hpR += hpA * (inR - _hpR);
                float hL = inL - _hpL;
                float hR = inR - _hpR;
                // second HP pass for a bit more radio thinness
                _hp2L += hpA * (hL - _hp2L);
                _hp2R += hpA * (hR - _hp2R);
                hL -= _hp2L;
                hR -= _hp2R;

                _lpL += lpA * (hL - _lpL);
                _lpR += lpA * (hR - _lpR);
                float sL = _lpL;
                float sR = _lpR;

                // mild drive + soft clip
                float d = drive * driveMul;
                sL = SoftClip(sL * d);
                sR = SoftClip(sR * d);

                // flutter/fading (AM-like amplitude wobble), deterministic
                _flutterPhase += flutterInc;
                if (_flutterPhase > 2f * (float)Math.PI) _flutterPhase -= 2f * (float)Math.PI;
                float flutter = 1f - flutterAmount * (0.5f + 0.5f * (float)Math.Sin(_flutterPhase));
                // slow random-ish fade when detuned
                float n0 = NextNoise();
                _fade += (0.995f * (1f - _fade) + (n0 * 0.0008f * tuning));
                _fade = Clamp(_fade, 0.70f, 1.0f);
                float gain = signalGain * flutter * (_fade * (0.85f + 0.15f * clarity));
                sL *= gain;
                sR *= gain;

                // procedural static/hum/crackle
                float white = NextNoise();
                _noiseLp += noiseLpA * (white - _noiseLp);
                float hiss = _noiseLp;
                _humPhase += humInc;
                if (_humPhase > 2f * (float)Math.PI) _humPhase -= 2f * (float)Math.PI;
                float hum = (float)Math.Sin(_humPhase) * (0.02f + 0.05f * tuning);
                // sparse crackle
                float crack = 0f;
                float r = NextNoise01();
                if (r > 0.9965f - tuning * 0.01f)
                {
                    _crackle = (NextNoise() * (0.08f + 0.35f * tuning));
                }
                _crackle *= 0.92f;
                crack = _crackle;
                float noise = (hiss * 0.7f + crack + hum) * noiseGain;
                sL += noise;
                sR += noise * 0.92f; // slight decorrelation feel

                // room/distance: damp highs and tuck signal a bit
                float roomMixAmt = room * roomDamp;
                if (roomMixAmt > 0.001f)
                {
                    // simple extra LP on a portion
                    float wetL = sL;
                    float wetR = sR;
                    // reuse lp state approximation by blending toward a lower-passed copy
                    float lp2L = _lpL; // already lowpassed
                    float lp2R = _lpR;
                    wetL = wetL * (1f - roomMixAmt) + lp2L * roomMixAmt;
                    wetR = wetR * (1f - roomMixAmt) + lp2R * roomMixAmt;
                    float level = 1f - roomMixAmt * 0.25f;
                    sL = wetL * level;
                    sR = wetR * level;
                }

                // output mix
                outLeft[i] = dryL + (sL - dryL) * mix;
                outRight[i] = dryR + (sR - dryR) * mix;

                // safety clamp
                outLeft[i] = Clamp(outLeft[i], -1.5f, 1.5f);
                outRight[i] = Clamp(outRight[i], -1.5f, 1.5f);
            }
        }

        private float ExpA(float hz)
        {
            double x = -2.0 * Math.PI * Math.Max(20.0, hz) / _sampleRate;
            return (float)(1.0 - Math.Exp(x));
        }

        private float NextNoise()
        {
            // xorshift64* -> [-1,1)
            _noise ^= _noise >> 12;
            _noise ^= _noise << 25;
            _noise ^= _noise >> 27;
            ulong v = _noise * 2685821657736338717UL;
            // top 24 bits to float
            uint mant = (uint)(v >> 40);
            return (mant / (float)(1 << 24)) * 2f - 1f;
        }

        private float NextNoise01()
        {
            float n = NextNoise();
            return n * 0.5f + 0.5f;
        }

        private static float SoftClip(float x)
        {
            // fast soft saturation
            if (x > 1.2f) return 1f;
            if (x < -1.2f) return -1f;
            return x - (x * x * x) / 3f;
        }

        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
        private static float Clamp01(float v) => Clamp(v, 0f, 1f);
    }
}
