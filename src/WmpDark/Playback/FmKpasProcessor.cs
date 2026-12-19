using System;

namespace WmpDark.Playback
{
    /// <summary>Stereo decoder mode of the FM KPAS simulator.</summary>
    public enum FmKpasStereo
    {
        Auto = 0,
        Stereo = 1,
        Mono = 2
    }

    /// <summary>
    /// Parameters of the FM KPAS simulator. The defaults are the values picked for
    /// WmpDark: Signal 30 dBuV, Emphasis 75 us, Stereo, Mix 100 %.
    /// </summary>
    public sealed class FmKpasOptions
    {
        public double Signal { get; set; } = 30.0;

        public int Emphasis { get; set; } = 75;

        public FmKpasStereo Stereo { get; set; } = FmKpasStereo.Stereo;

        public double Mix { get; set; } = 100.0;

        public ulong NoiseSeed { get; set; } = FmKpasProcessor.DefaultNoiseSeed;

        public FmKpasOptions Clone() => (FmKpasOptions)MemberwiseClone();
    }

    /// <summary>
    /// FM KPAS processor core, ported to C# from the EffeTune "FM Radio Simulator"
    /// JavaScript reference processor (Copyright (c) 2025-2026, Yoshiyuki Kobayashi,
    /// MIT License; see THIRD_PARTY_NOTICES.md). The signal path is identical to the
    /// fm-kpas prototype: 15 kHz broadcast band-limit and pre-emphasis, station limiter
    /// and MPX peak limiter, stereo MPX with 19 kHz pilot, 75 kHz FM modulation, antenna
    /// noise, tuned quadrature IF filter, hard limiter, FM discriminator, pilot PLL
    /// stereo decoder, de-emphasis, DC cut and dry/wet mix.
    ///
    /// The arithmetic mirrors the reference's float32 rounding on purpose: the buffers
    /// and per-sample operations round to float, the control ramps and oscillators stay
    /// double, and the noise generator is the same 64-bit xorshift with a fixed seed, so
    /// the same block input gives the same output every run.
    /// </summary>
    internal sealed class FmKpasProcessor
    {
        public static readonly int[] SupportedSampleRates =
        {
            44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000
        };

        public const int MaxBlockFrames = 8192;

        public const ulong DefaultNoiseSeed = 0x9e3779b97f4a7c15UL;

        private const double PI = 3.141592653589793;
        private const double HALF_PI = 0.5 * PI;
        private const double QUARTER_PI = 0.25 * PI;
        private const double TWO_PI = 2 * PI;
        private const double INV_TWO_PI = 1 / TWO_PI;
        private const float DC_CUT_HZ = 5f;
        private const float PI_F = (float)PI;
        private const float HALF_PI_F = (float)HALF_PI;
        private const float QUARTER_PI_F = (float)QUARTER_PI;
        private const double KAISER_BETA = 10.06126;
        private const int PEAK_LOOKAHEAD = 16;
        private const int MAX_FRAMES = 8192;
        private const double FLOAT53 = 9007199254740992.0;
        private const float C045 = 0.45f;
        private const float C009 = 0.09f;
        private const float C098 = 0.98f;
        private const float C002 = 0.02f;
        private const float C001 = 0.01f;
        private const float C06 = 0.6f;
        private const float LOCK_KEEP = 0.9995f;
        private const float LOCK_GAIN = 0.0005f;
        private const float NOISE_SIGMA = 0.0005f;
        private const float INV09 = 1f / 0.9f;
        private const float TAU50 = 50.0e-6f;
        private const float TAU75 = 75.0e-6f;
        private const float ATAN_KNEE = 0.41421356237f;
        private const float ATAN_TINY = 1.0e-20f;
        private const float MAG_FLOOR = 1.0e-20f;
        private const float RS_FLOOR = 1.0e-12f;
        private const float LN2_F = 0.6931471805599453f;
        private const float L3 = 1f / 3f, L5 = 1f / 5f, L7 = 1f / 7f, L9 = 1f / 9f;
        private const float A3 = -1f / 3f, A5 = 1f / 5f, A7 = -1f / 7f, A9 = 1f / 9f;
        private const float A11 = -1f / 11f, A13 = 1f / 13f, A15 = -1f / 15f;

        private readonly FmState _state;
        private readonly int _sampleRate;

        public int SampleRate => _sampleRate;

        public int LatencySamples => _state.LatencySamples;

        public double LatencyMs => _state.LatencySamples * 1000.0 / _sampleRate;

        public static bool IsSupportedSampleRate(int rate)
        {
            foreach (int supported in SupportedSampleRates)
            {
                if (supported == rate)
                {
                    return true;
                }
            }

            return false;
        }

        public FmKpasProcessor(int sampleRate, FmKpasOptions? options = null)
        {
            options ??= new FmKpasOptions();

            if (!IsSupportedSampleRate(sampleRate))
            {
                throw new ArgumentOutOfRangeException(nameof(sampleRate),
                    "unsupported sample rate " + sampleRate + " Hz");
            }

            if (options.Emphasis != 50 && options.Emphasis != 75)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "emphasis must be 50 or 75");
            }

            if (double.IsNaN(options.Signal) || options.Signal < 0 || options.Signal > 70)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "signal must be between 0 and 70 dBuV");
            }

            if (double.IsNaN(options.Mix) || options.Mix < 0 || options.Mix > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "mix must be between 0 and 100");
            }

            if (options.NoiseSeed == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "noise seed must not be zero");
            }

            _sampleRate = sampleRate;
            _state = CreateState(sampleRate, options.NoiseSeed)
                ?? throw new InvalidOperationException("cannot create FM processing state at " + sampleRate + " Hz");

            ConfigureControls(_state, new FmParams
            {
                Rd = true,
                Em = options.Emphasis == 75 ? 1.0 : 0.0,
                Pr = 0.0,
                St = (float)options.Signal,
                Tn = 0.0,
                Bw = 230f,
                Mp = 0f,
                Dl = 5f,
                Fd = 0.0,
                Sm = (int)options.Stereo,
                Og = 0f,
                Mx = (float)options.Mix
            });
        }

        /// <summary>
        /// Processes one block. The block length must be at most <see cref="MaxBlockFrames"/>
        /// frames; both outputs receive the same number of frames as the input. The block
        /// size may vary from call to call: the streaming state lives in the processor.
        /// </summary>
        public void ProcessBlock(
            ReadOnlySpan<float> leftInput,
            ReadOnlySpan<float> rightInput,
            Span<float> outLeft,
            Span<float> outRight)
        {
            int frameCount = leftInput.Length;
            if (rightInput.Length != frameCount)
            {
                throw new ArgumentException("leftInput and rightInput must have the same length");
            }

            if (outLeft.Length < frameCount || outRight.Length < frameCount)
            {
                throw new ArgumentException("output buffers are shorter than the block");
            }

            if (frameCount == 0)
            {
                return;
            }

            if (frameCount > MAX_FRAMES)
            {
                throw new ArgumentOutOfRangeException(nameof(leftInput),
                    "block is " + frameCount + " frames; maximum is " + MAX_FRAMES);
            }

            FmState state = _state;

            for (int frame = 0; frame < frameCount; frame++)
            {
                float inputLeft = leftInput[frame];
                float inputRight = rightInput[frame];
                state.DryBlockLeft[frame] = inputLeft;
                state.DryBlockRight[frame] = inputRight;
                state.HostLeft[frame] = ProcessPreEmphasis(state,
                    ProcessCascade(state.HostInputLeft, inputLeft), state.PreLeft);
                state.HostRight[frame] = ProcessPreEmphasis(state,
                    ProcessCascade(state.HostInputRight, inputRight), state.PreRight);
            }

            int mpxCount = ProcessResampler(state.HostToMpx,
                state.HostToMpxInputs, frameCount,
                state.HostToMpxOutputs, state.TxLeft.Length);

            for (int index = 0; index < mpxCount; index++)
            {
                state.ProcessingDriveCurrent += state.ControlAlphaMpx *
                    (state.ProcessingDriveTarget - state.ProcessingDriveCurrent);
                state.ProcessingAmountCurrent += state.ControlAlphaMpx *
                    (state.ProcessingAmountTarget - state.ProcessingAmountCurrent);
                float processingDrive = (float)state.ProcessingDriveCurrent;
                float processingAmount = (float)state.ProcessingAmountCurrent;
                float left = ProcessLimiter(state, state.TxLeft[index], state.LimiterLeft,
                    processingDrive, processingAmount);
                float right = ProcessLimiter(state, state.TxRight[index], state.LimiterRight,
                    processingDrive, processingAmount);
                left = ProcessPeak(state.PeakLeft, ProcessCascade(state.TxFinalLeft, left));
                right = ProcessPeak(state.PeakRight, ProcessCascade(state.TxFinalRight, right));
                float sum = left + right;
                float difference = left - right;
                float subcarrier = (float)(2.0 * state.PilotTx.Sine * state.PilotTx.Cosine);
                state.TxMpx[index] = (float)((float)(C045 * sum) +
                    (float)((float)(C045 * difference) * subcarrier)) +
                    (float)(C009 * (float)state.PilotTx.Sine);
                AdvanceOscillator(state.PilotTx);
            }

            int coreCount = ProcessResampler(state.MpxToCore, state.MpxToCoreInputs, mpxCount,
                state.MpxToCoreOutputs, state.CoreInput.Length);

            for (int index = 0; index < coreCount; index++)
            {
                state.CoreOutput[index] = ProcessCore(state, state.CoreInput[index]);
            }

            int recoveredCount = ProcessResampler(state.CoreToMpx, state.CoreToMpxInputs, coreCount,
                state.CoreToMpxOutputs, state.RxMpx.Length);

            for (int index = 0; index < recoveredCount; index++)
            {
                float mpx = state.RxMpx[index];
                Oscillator pilot = state.PilotRx;
                float phaseError = (float)(mpx * pilot.Cosine);
                state.PllIntegrator += state.PllKi * phaseError;
                double correction = state.PllIntegrator + state.PllKp * phaseError;
                if (correction > 0.002) correction = 0.002;
                else if (correction < -0.002) correction = -0.002;
                pilot.StepSine = state.PilotBaseSine + correction * state.PilotBaseCosine;
                pilot.StepCosine = state.PilotBaseCosine - correction * state.PilotBaseSine;
                float inPhase = (float)(mpx * pilot.Sine);
                state.PllLock = (float)((float)(LOCK_KEEP * state.PllLock) +
                    (float)(LOCK_GAIN * (inPhase < 0 ? -inPhase : inPhase)));
                float sum = ProcessCascade(state.RxSum, mpx);
                float carrier = (float)(2.0 * pilot.Sine * pilot.Cosine);
                float difference = ProcessCascade(state.RxDifference, (float)((float)(2 * mpx) * carrier));
                if (state.StereoMode == 2)
                {
                    difference = 0f;
                }
                else if (state.StereoMode == 0)
                {
                    float blend = (float)(state.PllLock * 24);
                    if (blend > 1) blend = 1;
                    difference = (float)(difference * (float)(blend * state.CnrBlend));
                }

                state.RxLeft[index] = (float)((float)(sum + difference) * INV09);
                state.RxRight[index] = (float)((float)(sum - difference) * INV09);
                AdvanceOscillator(pilot);
            }

            int hostCount = ProcessResampler(state.MpxToHost,
                state.MpxToHostInputs, recoveredCount,
                state.MpxToHostOutputs, state.WetLeft.Length);

            for (int frame = 0; frame < frameCount; frame++)
            {
                state.OutputGainCurrent += state.ControlAlphaHost *
                    (state.OutputGainTarget - state.OutputGainCurrent);
                state.MixCurrent += state.ControlAlphaHost *
                    (state.MixTarget - state.MixCurrent);
                float outputGain = (float)state.OutputGainCurrent;
                float mix = (float)state.MixCurrent;
                state.DryLeft[state.DryPosition] = state.DryBlockLeft[frame];
                state.DryRight[state.DryPosition] = state.DryBlockRight[frame];
                int dryRead = state.DryPosition + 1 == state.DrySize ? 0 : state.DryPosition + 1;
                float delayedLeft = state.DryLeft[dryRead];
                float delayedRight = state.DryRight[dryRead];
                float left = frame < hostCount ? state.WetLeft[frame] : 0f;
                float right = frame < hostCount ? state.WetRight[frame] : left;
                left = (float)(ProcessDcCut(state, ProcessDeEmphasis(state, left, state.DeLeft),
                    state.DcLeft) * outputGain);
                right = (float)(ProcessDcCut(state, ProcessDeEmphasis(state, right, state.DeRight),
                    state.DcRight) * outputGain);
                left = (float)(delayedLeft + (float)(mix * (float)(left - delayedLeft)));
                right = (float)(delayedRight + (float)(mix * (float)(right - delayedRight)));
                outLeft[frame] = left;
                outRight[frame] = right;
                state.DryPosition = state.DryPosition + 1 == state.DrySize ? 0 : state.DryPosition + 1;
            }
        }

        // ==================== helper functions ====================

        private static void FastSinCos(double phase, out float sin, out float cos)
        {
            while (phase > PI) phase -= TWO_PI;
            while (phase < -PI) phase += TWO_PI;
            double scaled = phase / HALF_PI;
            double quadrantD = Math.Truncate(scaled + (scaled >= 0 ? 0.5 : -0.5));
            int quadrant = (int)quadrantD;
            double reduced = phase - quadrantD * HALF_PI;
            double squared = reduced * reduced;
            double reducedSine = reduced *
                (1 + squared * (-1.0 / 6 + squared * (1.0 / 120 + squared * (-1.0 / 5040 +
                    squared * (1.0 / 362880 + squared * (-1.0 / 39916800))))));
            double reducedCosine = 1 + squared * (-1.0 / 2 + squared * (1.0 / 24 +
                squared * (-1.0 / 720 + squared * (1.0 / 40320 + squared * (-1.0 / 3628800)))));
            switch (quadrant & 3)
            {
                case 0:
                    sin = (float)reducedSine;
                    cos = (float)reducedCosine;
                    break;
                case 1:
                    sin = (float)reducedCosine;
                    cos = (float)(-reducedSine);
                    break;
                case 2:
                    sin = (float)(-reducedSine);
                    cos = (float)(-reducedCosine);
                    break;
                default:
                    sin = (float)(-reducedCosine);
                    cos = (float)reducedSine;
                    break;
            }
        }

        private static float FastInverseSqrt(float value)
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            bits = 0x5f375a86u - (bits >> 1);
            float estimate = BitConverter.UInt32BitsToSingle(bits);
            float half = (float)(0.5 * value);
            estimate = (float)(estimate * (float)(1.5 - (float)((float)(half * estimate) * estimate)));
            estimate = (float)(estimate * (float)(1.5 - (float)((float)(half * estimate) * estimate)));
            return estimate;
        }

        private static float FastLog(float value)
        {
            uint bits = BitConverter.SingleToUInt32Bits(value);
            int exponent = (int)((bits >> 23) & 0xff) - 127;
            bits = (bits & 0x007fffffu) | 0x3f800000u;
            float mantissa = BitConverter.UInt32BitsToSingle(bits);
            float y = (float)((float)(mantissa - 1f) / (float)(mantissa + 1f));
            float squared = (float)(y * y);
            float series = (float)(y * (1f + (float)(squared * (L3 + (float)(squared * (L5 +
                (float)(squared * (L7 + (float)(squared * L9)))))))));
            return (float)((float)(2 * series) + (float)(exponent * LN2_F));
        }

        private static float AtanSmall(float value)
        {
            float squared = (float)(value * value);
            float t = (float)(squared * A15);
            t = A13 + t; t = (float)(squared * t);
            t = A11 + t; t = (float)(squared * t);
            t = A9 + t; t = (float)(squared * t);
            t = A7 + t; t = (float)(squared * t);
            t = A5 + t; t = (float)(squared * t);
            t = A3 + t; t = (float)(squared * t);
            t = 1f + t;
            return (float)(value * t);
        }

        private static float FastAtanUnit(float value)
        {
            if (value > ATAN_KNEE)
            {
                return (float)(QUARTER_PI_F + AtanSmall((float)((float)(value - 1f) / (float)(value + 1f))));
            }

            return AtanSmall(value);
        }

        private static float FastAtan2(float y, float x)
        {
            float absoluteX = x < 0 ? -x : x;
            float absoluteY = y < 0 ? -y : y;
            if ((float)(absoluteX + absoluteY) < ATAN_TINY)
            {
                return 0f;
            }

            float angle;
            if (absoluteX >= absoluteY)
            {
                angle = FastAtanUnit((float)(absoluteY / absoluteX));
            }
            else
            {
                angle = (float)(HALF_PI_F - FastAtanUnit((float)(absoluteX / absoluteY)));
            }

            if (x < 0)
            {
                angle = (float)(PI_F - angle);
            }

            return y < 0 ? -angle : angle;
        }

        private static double BesselI0(double value)
        {
            double half = value * 0.5;
            double sum = 1;
            double term = 1;
            for (int index = 1; index <= 24; index++)
            {
                term *= half / index;
                double addition = term * term;
                sum += addition;
                if (addition < sum * 1.0e-16)
                {
                    break;
                }
            }

            return sum;
        }

        private static double NormalizedSinc(double value)
        {
            double absolute = value < 0 ? -value : value;
            return absolute < 1.0e-12 ? 1 : Math.Sin(PI * value) / (PI * value);
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }

            return a;
        }

        private static float ProcessBiquad(Biquad filter, float input)
        {
            float output = (float)((float)(filter.B0 * input) + filter.S1);
            filter.S1 = (float)((float)((float)(filter.B1 * input) - (float)(filter.A1 * output)) + filter.S2);
            filter.S2 = (float)((float)(filter.B2 * input) - (float)(filter.A2 * output));
            return output;
        }

        private static Biquad[] MakeCascade(int rate)
        {
            float[][] table = Elliptic15k(rate);
            var filters = new Biquad[5];
            for (int section = 0; section < 5; section++)
            {
                var filter = new Biquad
                {
                    B0 = table[section][0],
                    B1 = table[section][1],
                    B2 = table[section][2],
                    A1 = table[section][3],
                    A2 = table[section][4]
                };
                filters[section] = filter;
            }

            return filters;
        }

        private static float ProcessCascade(Biquad[] filters, float input)
        {
            float output = input;
            for (int index = 0; index < 5; index++)
            {
                output = ProcessBiquad(filters[index], output);
            }

            return output;
        }

        // scipy.signal.ellip(10, 0.1, 90, 15000, fs=rate, output='sos'), same table as kernel.cpp.
        private static float[][] Elliptic15k(int rate)
        {
            switch (rate)
            {
                case 44100:
                    return new[]
                    {
                        new[] { 0.0420168499f, 0.0827391790f, 0.0420168499f, -0.359724107f, 0.117568170f },
                        new[] { 1f, 1.77649254f, 1f, 0.215642997f, 0.442965361f },
                        new[] { 1f, 1.56008794f, 1f, 0.693893110f, 0.716853892f },
                        new[] { 1f, 1.41631250f, 1f, 0.951321918f, 0.872596049f },
                        new[] { 1f, 1.35082567f, 1f, 1.07086568f, 0.963422260f }
                    };
                case 48000:
                    return new[]
                    {
                        new[] { 0.0237371392f, 0.0463957353f, 0.0237371392f, -0.561249044f, 0.156596567f },
                        new[] { 1f, 1.67780479f, 1f, -0.0654565122f, 0.438833606f },
                        new[] { 1f, 1.38149779f, 1f, 0.388621814f, 0.701349775f },
                        new[] { 1f, 1.19259173f, 1f, 0.649333438f, 0.862144622f },
                        new[] { 1f, 1.10855418f, 1f, 0.770892315f, 0.959948393f }
                    };
                case 88200:
                    return new[]
                    {
                        new[] { 0.00102728240f, 0.00177318967f, 0.00102728240f, -1.31148696f, 0.461709853f },
                        new[] { 1f, 0.563311146f, 1f, -1.19262368f, 0.589658264f },
                        new[] { 1f, -0.156858886f, 1f, -1.05149093f, 0.748185648f },
                        new[] { 1f, -0.472121084f, 1f, -0.956922291f, 0.872835949f },
                        new[] { 1f, -0.588921070f, 1f, -0.925263235f, 0.961556600f }
                    };
                case 96000:
                    return new[]
                    {
                        new[] { 0.000742915758f, 0.00124027328f, 0.000742915758f, -1.37040948f, 0.497175060f },
                        new[] { 1f, 0.371350870f, 1f, -1.27779750f, 0.614634718f },
                        new[] { 1f, -0.356579649f, 1f, -1.16715097f, 0.761998832f },
                        new[] { 1f, -0.658921123f, 1f, -1.09394515f, 0.879299104f },
                        new[] { 1f, -0.768554389f, 1f, -1.07372117f, 0.963462591f }
                    };
                case 176400:
                    return new[]
                    {
                        new[] { 0.000133696875f, 0.000130638214f, 0.000133696875f, -1.65958281f, 0.698501825f },
                        new[] { 1f, -0.894927144f, 1f, -1.66151762f, 0.766168535f },
                        new[] { 1f, -1.38171518f, 1f, -1.66617084f, 0.853566587f },
                        new[] { 1f, -1.53284740f, 1f, -1.67578578f, 0.925150692f },
                        new[] { 1f, -1.58226156f, 1f, -1.69530475f, 0.977377415f }
                    };
                case 192000:
                    return new[]
                    {
                        new[] { 0.000113042507f, 0.0000945661520f, 0.000113042507f, -1.68696082f, 0.720036924f },
                        new[] { 1f, -1.03085256f, 1f, -1.69399297f, 0.782914460f },
                        new[] { 1f, -1.46875286f, 1f, -1.70492756f, 0.864101112f },
                        new[] { 1f, -1.60111928f, 1f, -1.71887314f, 0.930571914f },
                        new[] { 1f, -1.64403939f, 1f, -1.73978341f, 0.979034722f }
                    };
                case 352800:
                    return new[]
                    {
                        new[] { 0.0000495974835f, -0.0000173955670f, 0.0000495974835f, -1.82813382f, 0.838377059f },
                        new[] { 1f, -1.66294730f, 1f, -1.84789634f, 0.875297725f },
                        new[] { 1f, -1.83115244f, 1f, -1.87373781f, 0.922458291f },
                        new[] { 1f, -1.87643921f, 1f, -1.89625585f, 0.960638940f },
                        new[] { 1f, -1.89063430f, 1f, -1.91591382f, 0.988193035f }
                    };
                case 384000:
                    return new[]
                    {
                        new[] { 0.0000462230629f, -0.0000237570176f, 0.0000462230629f, -1.84190464f, 0.850596011f },
                        new[] { 1f, -1.71220565f, 1f, -1.86159253f, 0.884822845f },
                        new[] { 1f, -1.85678959f, 1f, -1.88720131f, 0.928460121f },
                        new[] { 1f, -1.89538801f, 1f, -1.90924978f, 0.963720202f },
                        new[] { 1f, -1.90745807f, 1f, -1.92802572f, 0.989126265f }
                    };
                default:
                    throw new ArgumentOutOfRangeException(nameof(rate));
            }
        }

        private static void ConfigureLowPass(Biquad filter, double frequency, double q, int sampleRate)
        {
            double omega = TWO_PI * frequency / sampleRate;
            double cosine = Math.Cos(omega);
            double sine = Math.Sin(omega);
            double alpha = sine / (2 * q);
            double inverseA0 = 1 / (1 + alpha);
            double half = 0.5 * (1 - cosine);
            filter.B0 = (float)(half * inverseA0);
            filter.B1 = (float)((1 - cosine) * inverseA0);
            filter.B2 = (float)(half * inverseA0);
            filter.A1 = (float)(-2 * cosine * inverseA0);
            filter.A2 = (float)((1 - alpha) * inverseA0);
        }

        private static Resampler MakeResampler(int channels)
        {
            return new Resampler
            {
                Channels = channels,
                Interpolation = 1,
                Decimation = 1,
                TapsPerPhase = 1,
                Coefficients = new[] { 1f },
                Rings = Array.Empty<float[]>(),
                RingPosition = 0,
                InputIndex = 0,
                OutputIndex = 0
            };
        }

        private static void ConfigureResampler(Resampler resampler, int inputRate, int outputRate, double passHz, int totalTaps)
        {
            int divisor = Gcd(inputRate, outputRate);
            resampler.Interpolation = outputRate / divisor;
            resampler.Decimation = inputRate / divisor;
            resampler.RingPosition = 0;
            resampler.InputIndex = 0;
            resampler.OutputIndex = 0;

            if (resampler.Interpolation == 1 && resampler.Decimation == 1)
            {
                resampler.TapsPerPhase = 1;
                resampler.Coefficients = new[] { 1f };
                resampler.Rings = new float[resampler.Channels][];
                for (int channel = 0; channel < resampler.Channels; channel++)
                {
                    resampler.Rings[channel] = new float[1];
                }

                return;
            }

            int tapsPerPhase = (int)Math.Floor((double)(totalTaps + resampler.Interpolation - 1) /
                resampler.Interpolation);
            if (tapsPerPhase < 2) tapsPerPhase = 2;
            resampler.TapsPerPhase = tapsPerPhase;
            resampler.Coefficients = new float[resampler.Interpolation * tapsPerPhase];
            resampler.Rings = new float[resampler.Channels][];
            for (int channel = 0; channel < resampler.Channels; channel++)
            {
                resampler.Rings[channel] = new float[tapsPerPhase];
            }

            int lowerRate = inputRate < outputRate ? inputRate : outputRate;
            double stopHz = lowerRate - passHz;
            double cutoff = 0.5 * (passHz + stopHz) / inputRate;
            double delay = 0.5 * (tapsPerPhase - 1);
            double inverseI0 = 1 / BesselI0(KAISER_BETA);

            for (int phase = 0; phase < resampler.Interpolation; phase++)
            {
                double fraction = (double)phase / resampler.Interpolation;
                double sum = 0;
                for (int tap = 0; tap < tapsPerPhase; tap++)
                {
                    double distance = fraction - delay + tap;
                    double windowPosition = delay > 0 ? distance / delay : 0;
                    double radicand = 1 - windowPosition * windowPosition;
                    if (radicand < 0) radicand = 0;
                    double window = BesselI0(KAISER_BETA * Math.Sqrt(radicand)) * inverseI0;
                    double coefficient = 2 * cutoff * NormalizedSinc(2 * cutoff * distance) * window;
                    resampler.Coefficients[phase * tapsPerPhase + tap] = (float)coefficient;
                    sum += coefficient;
                }

                if (sum != 0)
                {
                    float inverseSum = (float)(1 / sum);
                    for (int tap = 0; tap < tapsPerPhase; tap++)
                    {
                        int index = phase * tapsPerPhase + tap;
                        resampler.Coefficients[index] = (float)(resampler.Coefficients[index] * inverseSum);
                    }
                }
            }
        }

        private static int ProcessResampler(
            Resampler resampler,
            float[][] inputs,
            int inputCount,
            float[][] outputs,
            int outputCapacity)
        {
            if (resampler.Interpolation == 1 && resampler.Decimation == 1)
            {
                int count = inputCount < outputCapacity ? inputCount : outputCapacity;
                for (int channel = 0; channel < resampler.Channels; channel++)
                {
                    float[] input = inputs[channel];
                    float[] output = outputs[channel];
                    for (int index = 0; index < count; index++)
                    {
                        output[index] = input[index];
                    }
                }

                resampler.InputIndex += inputCount;
                resampler.OutputIndex += count;
                return count;
            }

            int produced = 0;
            int taps = resampler.TapsPerPhase;

            for (int input = 0; input < inputCount; input++)
            {
                for (int channel = 0; channel < resampler.Channels; channel++)
                {
                    resampler.Rings[channel][resampler.RingPosition] = inputs[channel][input];
                }

                while ((resampler.OutputIndex * resampler.Decimation) / resampler.Interpolation == resampler.InputIndex)
                {
                    if (produced >= outputCapacity)
                    {
                        return produced;
                    }

                    int phase = (int)((resampler.OutputIndex * resampler.Decimation) % resampler.Interpolation);
                    int baseIndex = phase * taps;

                    for (int channel = 0; channel < resampler.Channels; channel++)
                    {
                        float[] ring = resampler.Rings[channel];
                        float sum = 0;
                        int readPosition = (int)resampler.RingPosition;
                        for (int tap = 0; tap < taps; tap++)
                        {
                            sum = (float)(sum + (float)(ring[readPosition] *
                                resampler.Coefficients[baseIndex + tap]));
                            readPosition = readPosition == 0 ? taps - 1 : readPosition - 1;
                        }

                        outputs[channel][produced] = sum;
                    }

                    produced++;
                    resampler.OutputIndex++;
                }

                resampler.RingPosition = resampler.RingPosition + 1 == taps ? 0 : resampler.RingPosition + 1;
                resampler.InputIndex++;
            }

            return produced;
        }

        private static Oscillator MakeOscillator() => new Oscillator();

        private static void ConfigureOscillator(Oscillator oscillator, double frequency, int sampleRate)
        {
            double step = TWO_PI * frequency / sampleRate;
            oscillator.StepSine = Math.Sin(step);
            oscillator.StepCosine = Math.Cos(step);
        }

        private static void AdvanceOscillator(Oscillator oscillator)
        {
            double nextSine = oscillator.Sine * oscillator.StepCosine +
                oscillator.Cosine * oscillator.StepSine;
            double nextCosine = oscillator.Cosine * oscillator.StepCosine -
                oscillator.Sine * oscillator.StepSine;
            oscillator.Sine = nextSine;
            oscillator.Cosine = nextCosine;
            oscillator.Counter = unchecked(oscillator.Counter + 1);
            if ((oscillator.Counter & 0xffff) == 0)
            {
                double normSquared = oscillator.Sine * oscillator.Sine +
                    oscillator.Cosine * oscillator.Cosine;
                double correction = 1.5 - 0.5 * normSquared;
                oscillator.Sine *= correction;
                oscillator.Cosine *= correction;
            }
        }

        private static ulong NextXorShift(ulong value)
        {
            value ^= value << 13;
            value ^= value >> 7;
            value ^= value << 17;
            return value;
        }

        private static float NoiseNext(Noise noise)
        {
            if (noise.HasSpare)
            {
                noise.HasSpare = false;
                return noise.Spare;
            }

            float first, second, radiusSquared;
            do
            {
                noise.State = NextXorShift(noise.State);
                first = (float)((double)(noise.State >> 11) / FLOAT53 * 2 - 1);
                noise.State = NextXorShift(noise.State);
                second = (float)((double)(noise.State >> 11) / FLOAT53 * 2 - 1);
                radiusSquared = (float)((float)(first * first) + (float)(second * second));
            }
            while (radiusSquared >= 1f || radiusSquared < RS_FLOOR);

            float magnitudeSquared = (float)(-2 * FastLog(radiusSquared));
            float magnitude = (float)(magnitudeSquared * FastInverseSqrt(magnitudeSquared));
            float multiplier = (float)(magnitude * FastInverseSqrt(radiusSquared));
            noise.Spare = (float)(second * multiplier);
            noise.HasSpare = true;
            return (float)(first * multiplier);
        }

        private static Peak MakePeak(int mpxRate)
        {
            return new Peak
            {
                Delay = new float[PEAK_LOOKAHEAD],
                Position = 0,
                Gain = 1f,
                Release = (float)Math.Exp(-1.0 / (0.050 * mpxRate))
            };
        }

        private static float ProcessPeak(Peak peak, float input)
        {
            peak.Delay[peak.Position] = input;
            float highest = 0;
            for (int index = 0; index < PEAK_LOOKAHEAD; index++)
            {
                float sample = peak.Delay[index];
                float absolute = sample < 0 ? -sample : sample;
                if (absolute > highest) highest = absolute;
            }

            float target = highest > C098 ? (float)(C098 / highest) : 1f;
            peak.Gain = target < peak.Gain
                ? target
                : (float)((float)(peak.Release * peak.Gain) +
                    (float)((float)(1.0 - peak.Release) * target));
            peak.Position = peak.Position + 1 == PEAK_LOOKAHEAD ? 0 : peak.Position + 1;
            return (float)(peak.Delay[peak.Position] * peak.Gain);
        }

        private static float ProcessLimiter(FmState state, float input, Limiter limiter, float drive, float amount)
        {
            float driven = (float)(input * drive);
            float absolute = driven < 0 ? -driven : driven;
            limiter.Envelope = absolute > limiter.Envelope
                ? absolute
                : (float)(state.LimiterRelease * limiter.Envelope);
            float target = limiter.Envelope > C098 ? (float)(C098 / limiter.Envelope) : 1f;
            limiter.Gain = target < limiter.Gain
                ? target
                : (float)((float)(state.LimiterRelease * limiter.Gain) +
                    (float)((float)(1.0 - state.LimiterRelease) * target));
            float limited = (float)(driven * limiter.Gain);
            float cubic = (float)((float)(limited * limited) * limited);
            return (float)(limited - (float)((float)(C002 * amount) * cubic));
        }

        private static float ProcessPreEmphasis(FmState state, float input, PreFilter filter)
        {
            float output = (float)((float)(input - (float)(state.DeCoefficient * filter.PreviousInput)) *
                state.PreInverse);
            filter.PreviousInput = input;
            return output;
        }

        private static float ProcessDeEmphasis(FmState state, float input, DeFilter filter)
        {
            float output = (float)((float)((float)(1.0 - state.DeCoefficient) * input) +
                (float)(state.DeCoefficient * filter.PreviousOutput));
            filter.PreviousOutput = output;
            return output;
        }

        private static float ProcessDcCut(FmState state, float input, DcFilter filter)
        {
            float output = (float)((float)(input - filter.PreviousInput) +
                (float)(state.DcCoefficient * filter.PreviousOutput));
            filter.PreviousInput = input;
            filter.PreviousOutput = output;
            return output;
        }

        private static FmState? CreateState(int sampleRate, ulong noiseSeed)
        {
            int host = (int)Math.Floor(sampleRate + 0.5);
            int mpx, core, hostMpxTaps, mpxCoreTaps;
            switch (host)
            {
                case 44100: mpx = 176400; core = 441000; hostMpxTaps = 80; mpxCoreTaps = 80; break;
                case 48000: mpx = 192000; core = 480000; hostMpxTaps = 80; mpxCoreTaps = 72; break;
                case 88200: mpx = 176400; core = 441000; hostMpxTaps = 20; mpxCoreTaps = 80; break;
                case 96000: mpx = 192000; core = 480000; hostMpxTaps = 20; mpxCoreTaps = 72; break;
                case 176400: mpx = 176400; core = 529200; hostMpxTaps = 1; mpxCoreTaps = 80; break;
                case 192000: mpx = 192000; core = 576000; hostMpxTaps = 1; mpxCoreTaps = 72; break;
                case 352800: mpx = 352800; core = 705600; hostMpxTaps = 1; mpxCoreTaps = 80; break;
                case 384000: mpx = 384000; core = 768000; hostMpxTaps = 1; mpxCoreTaps = 72; break;
                default: return null;
            }

            int mpxCapacity = (int)Math.Floor((double)MAX_FRAMES * mpx / host) + 8;
            int coreCapacity = MAX_FRAMES * 10 + 32;

            var state = new FmState
            {
                SampleRate = sampleRate,
                HostRate = host,
                MpxRate = mpx,
                CoreRate = core,
                HostInputLeft = MakeCascade(host),
                HostInputRight = MakeCascade(host),
                TxFinalLeft = MakeCascade(mpx),
                TxFinalRight = MakeCascade(mpx),
                RxSum = MakeCascade(mpx),
                RxDifference = MakeCascade(mpx),
                IfReal = new[] { new Biquad(), new Biquad(), new Biquad(), new Biquad() },
                IfImag = new[] { new Biquad(), new Biquad(), new Biquad(), new Biquad() },
                PreLeft = new PreFilter(),
                PreRight = new PreFilter(),
                DeLeft = new DeFilter(),
                DeRight = new DeFilter(),
                DcLeft = new DcFilter(),
                DcRight = new DcFilter(),
                LimiterLeft = new Limiter(),
                LimiterRight = new Limiter(),
                PeakLeft = MakePeak(mpx),
                PeakRight = MakePeak(mpx),
                HostToMpx = MakeResampler(2),
                MpxToHost = MakeResampler(2),
                MpxToCore = MakeResampler(1),
                CoreToMpx = MakeResampler(1),
                PilotTx = MakeOscillator(),
                PilotRx = MakeOscillator(),
                Tuning = MakeOscillator(),
                FadingFirst = MakeOscillator(),
                FadingSecond = MakeOscillator(),
                Noise = new Noise { State = noiseSeed, HasSpare = false, Spare = 0 },
                HostLeft = new float[MAX_FRAMES],
                HostRight = new float[MAX_FRAMES],
                DryBlockLeft = new float[MAX_FRAMES],
                DryBlockRight = new float[MAX_FRAMES],
                WetLeft = new float[MAX_FRAMES + 8],
                WetRight = new float[MAX_FRAMES + 8],
                TxLeft = new float[mpxCapacity],
                TxRight = new float[mpxCapacity],
                RxLeft = new float[mpxCapacity],
                RxRight = new float[mpxCapacity],
                TxMpx = new float[mpxCapacity],
                RxMpx = new float[mpxCapacity],
                CoreInput = new float[coreCapacity],
                CoreOutput = new float[coreCapacity],
                PreviousLimitedReal = 1f,
                PreviousLimitedImag = 0f,
                EmphasisTau = TAU50,
                DeCoefficient = 0,
                PreInverse = 1,
                DcCoefficient = (float)Math.Exp(-TWO_PI * DC_CUT_HZ / host),
                ProcessingAmountTarget = 0,
                ProcessingDriveTarget = 1,
                LimiterRelease = 0.999f,
                SignalAmplitudeTarget = 1,
                TuningKhz = 0,
                IfBandKhz = 230f,
                MultipathTarget = 0,
                PathDelayTargetUs = 5f,
                FadingHz = 0,
                StereoMode = 0,
                OutputGainTarget = 1,
                MixTarget = 1,
                CnrBlend = 1,
                DemodScale = 1,
                ControlAlphaHost = (float)(1 - Math.Exp(-1.0 / (0.020 * host))),
                ControlAlphaMpx = (float)(1 - Math.Exp(-1.0 / (0.020 * mpx))),
                ControlAlphaCore = (float)(1 - Math.Exp(-1.0 / (0.020 * core))),
                ProcessingAmountCurrent = 0,
                ProcessingDriveCurrent = 1,
                SignalAmplitudeCurrent = 1,
                MultipathCurrent = 0,
                PathDelayCurrentUs = 5,
                OutputGainCurrent = 1,
                MixCurrent = 1,
                TuningCurrentKhz = 0,
                TuningRampStepKhz = 0,
                TuningStepDeltaSine = 0,
                TuningStepDeltaCosine = 1,
                TuningTargetStepSine = 0,
                TuningTargetStepCosine = 1,
                TuningRampSamples = (int)Math.Floor(0.020 * core + 0.5),
                TuningRampRemaining = 0
            };

            ConfigureResampler(state.HostToMpx, host, mpx, 15000, hostMpxTaps);
            ConfigureResampler(state.MpxToHost, mpx, host, 15000, hostMpxTaps);
            ConfigureResampler(state.MpxToCore, mpx, core, 53000, mpxCoreTaps);
            ConfigureResampler(state.CoreToMpx, core, mpx, 53000, mpxCoreTaps);

            state.MultipathSize = (int)Math.Ceiling(50.0e-6 * 2.7 * 768000) + 8;
            state.MultipathReal = new float[state.MultipathSize];
            state.MultipathImag = new float[state.MultipathSize];

            double latencySeconds =
                (0.5 * (state.HostToMpx.TapsPerPhase - 1)) / host +
                (PEAK_LOOKAHEAD - 1 + 0.5 * (state.MpxToCore.TapsPerPhase - 1)) / mpx +
                (0.5 * (state.CoreToMpx.TapsPerPhase - 1)) / core +
                (0.5 * (state.MpxToHost.TapsPerPhase - 1)) / mpx;
            state.LatencySamples = (int)Math.Ceiling(latencySeconds * host);
            state.DrySize = state.LatencySamples + 1;
            state.DryLeft = new float[state.DrySize];
            state.DryRight = new float[state.DrySize];

            state.HostToMpxInputs = new[] { state.HostLeft, state.HostRight };
            state.HostToMpxOutputs = new[] { state.TxLeft, state.TxRight };
            state.MpxToCoreInputs = new[] { state.TxMpx };
            state.MpxToCoreOutputs = new[] { state.CoreInput };
            state.CoreToMpxInputs = new[] { state.CoreOutput };
            state.CoreToMpxOutputs = new[] { state.RxMpx };
            state.MpxToHostInputs = new[] { state.RxLeft, state.RxRight };
            state.MpxToHostOutputs = new[] { state.WetLeft, state.WetRight };

            return state;
        }

        private static void ConfigureControls(FmState state, FmParams p)
        {
            state.EmphasisTau = p.Em >= 0.5 ? TAU75 : TAU50;
            state.DeCoefficient = (float)Math.Exp(-1.0 / (state.HostRate * (double)state.EmphasisTau));
            state.PreInverse = (float)(1.0 / (float)(1.0 - state.DeCoefficient));
            state.ProcessingAmountTarget = (float)(p.Pr / 18);
            state.ProcessingDriveTarget = (float)Math.Pow(10, (double)(float)(p.Pr / 20));
            state.LimiterRelease = (float)Math.Exp(-1.0 / (0.050 * state.MpxRate));
            state.SignalAmplitudeTarget = p.Rd
                ? (float)Math.Pow(10, (double)(float)((float)(p.St - 60) / 20))
                : 0f;
            bool ifBandChanged = !state.ControlsConfigured || state.IfBandKhz != (float)p.Bw;
            state.IfBandKhz = (float)p.Bw;
            state.MultipathTarget = (float)(p.Mp * C001);
            state.PathDelayTargetUs = (float)p.Dl;
            state.FadingHz = p.Fd;
            state.StereoMode = (int)p.Sm;
            state.OutputGainTarget = (float)Math.Pow(10, (double)(float)(p.Og / 20));
            state.MixTarget = (float)(p.Mx * C001);

            if (!state.ControlsConfigured)
            {
                state.ProcessingAmountCurrent = state.ProcessingAmountTarget;
                state.ProcessingDriveCurrent = state.ProcessingDriveTarget;
                state.SignalAmplitudeCurrent = state.SignalAmplitudeTarget;
                state.MultipathCurrent = state.MultipathTarget;
                state.PathDelayCurrentUs = state.PathDelayTargetUs;
                state.OutputGainCurrent = state.OutputGainTarget;
                state.MixCurrent = state.MixTarget;
            }

            if (ifBandChanged)
            {
                double[] q8 = { 0.5097955791, 0.6013448869, 0.8999762231, 2.5629154477 };
                double cutoff = 500 * state.IfBandKhz;
                for (int index = 0; index < 4; index++)
                {
                    ConfigureLowPass(state.IfReal[index], cutoff, q8[index], state.CoreRate);
                    ConfigureLowPass(state.IfImag[index], cutoff, q8[index], state.CoreRate);
                }
            }

            ConfigureOscillator(state.PilotTx, 19000, state.MpxRate);
            ConfigureOscillator(state.PilotRx, 19000, state.MpxRate);
            state.PilotBaseSine = state.PilotRx.StepSine;
            state.PilotBaseCosine = state.PilotRx.StepCosine;

            if (!state.ControlsConfigured)
            {
                state.TuningKhz = p.Tn;
                state.TuningCurrentKhz = p.Tn;
                state.TuningRampRemaining = 0;
                ConfigureOscillator(state.Tuning, -1000 * p.Tn, state.CoreRate);
            }
            else if (p.Tn != state.TuningKhz)
            {
                state.TuningKhz = p.Tn;
                int samples = state.TuningRampSamples > 0 ? state.TuningRampSamples : 1;
                state.TuningRampStepKhz = (p.Tn - state.TuningCurrentKhz) / samples;
                double deltaStep = TWO_PI * (-1000 * state.TuningRampStepKhz) / state.CoreRate;
                state.TuningStepDeltaSine = Math.Sin(deltaStep);
                state.TuningStepDeltaCosine = Math.Cos(deltaStep);
                double targetStep = TWO_PI * (-1000 * p.Tn) / state.CoreRate;
                state.TuningTargetStepSine = Math.Sin(targetStep);
                state.TuningTargetStepCosine = Math.Cos(targetStep);
                state.TuningRampRemaining = samples;
            }

            ConfigureOscillator(state.FadingFirst, state.FadingHz, state.CoreRate);
            ConfigureOscillator(state.FadingSecond, -1.61803398875 * state.FadingHz, state.CoreRate);
            double natural = TWO_PI * 35 / state.MpxRate;
            state.PllKp = 1.4 * natural;
            state.PllKi = natural * natural;

            double cnrDb = p.St + 5.6 + 10 * Math.Log10(230.0 / state.IfBandKhz);
            double position = p.Rd ? (cnrDb - 18) / (36 - 18) : 0;
            if (position < 0) position = 0;
            else if (position > 1) position = 1;
            state.CnrBlend = (float)(position * position * (3 - 2 * position));
            state.DemodScale = (float)(state.CoreRate * INV_TWO_PI / 75000);
            state.ControlsConfigured = true;
        }

        private static void ReadMultipath(FmState state, double delaySamples, out float real, out float imag)
        {
            int size = state.MultipathSize;
            double read = state.MultipathPosition - delaySamples;
            while (read < 0) read += size;
            int first = (int)Math.Truncate(read) % size;
            int second = first + 1 == size ? 0 : first + 1;
            float fraction = (float)(read - first);
            real = (float)(state.MultipathReal[first] +
                (float)(fraction * (float)(state.MultipathReal[second] - state.MultipathReal[first])));
            imag = (float)(state.MultipathImag[first] +
                (float)(fraction * (float)(state.MultipathImag[second] - state.MultipathImag[first])));
        }

        private static float ProcessCore(FmState state, float mpx)
        {
            state.MultipathCurrent += state.ControlAlphaCore *
                (state.MultipathTarget - state.MultipathCurrent);
            state.PathDelayCurrentUs += state.ControlAlphaCore *
                (state.PathDelayTargetUs - state.PathDelayCurrentUs);
            state.SignalAmplitudeCurrent += state.ControlAlphaCore *
                (state.SignalAmplitudeTarget - state.SignalAmplitudeCurrent);
            float multipathAmount = (float)state.MultipathCurrent;

            if (state.TuningRampRemaining > 0)
            {
                state.TuningRampRemaining--;
                if (state.TuningRampRemaining == 0)
                {
                    state.Tuning.StepSine = state.TuningTargetStepSine;
                    state.Tuning.StepCosine = state.TuningTargetStepCosine;
                    state.TuningCurrentKhz = state.TuningKhz;
                }
                else
                {
                    double nextStepSine = state.Tuning.StepSine * state.TuningStepDeltaCosine +
                        state.Tuning.StepCosine * state.TuningStepDeltaSine;
                    double nextStepCosine = state.Tuning.StepCosine * state.TuningStepDeltaCosine -
                        state.Tuning.StepSine * state.TuningStepDeltaSine;
                    state.Tuning.StepSine = nextStepSine;
                    state.Tuning.StepCosine = nextStepCosine;
                    state.TuningCurrentKhz += state.TuningRampStepKhz;
                }
            }

            state.FmPhase += TWO_PI * 75000 * mpx / state.CoreRate;
            if (state.FmPhase > PI) state.FmPhase -= TWO_PI;
            else if (state.FmPhase < -PI) state.FmPhase += TWO_PI;
            FastSinCos(state.FmPhase, out float phaseSin, out float phaseCos);
            float real = phaseCos;
            float imag = phaseSin;
            state.MultipathReal[state.MultipathPosition] = real;
            state.MultipathImag[state.MultipathPosition] = imag;
            double firstDelay = state.PathDelayCurrentUs * 1.0e-6 * state.CoreRate;
            ReadMultipath(state, firstDelay, out float firstReal, out float firstImag);
            ReadMultipath(state, 2.7 * firstDelay, out float secondReal, out float secondImag);
            float fadeFirstSine = (float)state.FadingFirst.Sine;
            float fadeFirstCosine = (float)state.FadingFirst.Cosine;
            real = (float)(real + (float)(multipathAmount *
                (float)((float)(firstReal * fadeFirstCosine) - (float)(firstImag * fadeFirstSine))));
            imag = (float)(imag + (float)(multipathAmount *
                (float)((float)(firstReal * fadeFirstSine) + (float)(firstImag * fadeFirstCosine))));
            float fadeSecondSine = (float)state.FadingSecond.Sine;
            float fadeSecondCosine = (float)state.FadingSecond.Cosine;
            float secondAmount = (float)(C06 * multipathAmount);
            real = (float)(real + (float)(secondAmount *
                (float)((float)(secondReal * fadeSecondCosine) - (float)(secondImag * fadeSecondSine))));
            imag = (float)(imag + (float)(secondAmount *
                (float)((float)(secondReal * fadeSecondSine) + (float)(secondImag * fadeSecondCosine))));
            AdvanceOscillator(state.FadingFirst);
            AdvanceOscillator(state.FadingSecond);
            state.MultipathPosition = state.MultipathPosition + 1 == state.MultipathSize
                ? 0
                : state.MultipathPosition + 1;

            float signalAmplitude = (float)state.SignalAmplitudeCurrent;
            real = (float)(real * signalAmplitude);
            imag = (float)(imag * signalAmplitude);
            real = (float)(real + (float)(NOISE_SIGMA * NoiseNext(state.Noise)));
            imag = (float)(imag + (float)(NOISE_SIGMA * NoiseNext(state.Noise)));
            float tuneSine = (float)state.Tuning.Sine;
            float tuneCosine = (float)state.Tuning.Cosine;
            float tunedReal = (float)((float)(real * tuneCosine) - (float)(imag * tuneSine));
            float tunedImag = (float)((float)(real * tuneSine) + (float)(imag * tuneCosine));
            AdvanceOscillator(state.Tuning);
            real = tunedReal;
            imag = tunedImag;
            for (int index = 0; index < 4; index++)
            {
                real = ProcessBiquad(state.IfReal[index], real);
                imag = ProcessBiquad(state.IfImag[index], imag);
            }

            float magnitudeSquared = (float)((float)(real * real) + (float)(imag * imag));
            if (magnitudeSquared < MAG_FLOOR) magnitudeSquared = MAG_FLOOR;
            float inverseMagnitude = FastInverseSqrt(magnitudeSquared);
            real = (float)(real * inverseMagnitude);
            imag = (float)(imag * inverseMagnitude);
            float cross = (float)((float)(imag * state.PreviousLimitedReal) -
                (float)(real * state.PreviousLimitedImag));
            float dot = (float)((float)(real * state.PreviousLimitedReal) +
                (float)(imag * state.PreviousLimitedImag));
            state.PreviousLimitedReal = real;
            state.PreviousLimitedImag = imag;
            return (float)(FastAtan2(cross, dot) * state.DemodScale);
        }

        // ==================== state ====================

        private sealed class Biquad
        {
            public float B0 = 1, B1, B2, A1, A2, S1, S2;
        }

        private sealed class PreFilter
        {
            public float PreviousInput;
        }

        private sealed class DeFilter
        {
            public float PreviousOutput;
        }

        private sealed class DcFilter
        {
            public float PreviousInput;
            public float PreviousOutput;
        }

        private sealed class Limiter
        {
            public float Envelope;
            public float Gain = 1f;
        }

        private sealed class Peak
        {
            public float[] Delay = new float[PEAK_LOOKAHEAD];
            public int Position;
            public float Gain = 1f;
            public float Release = 1f;
        }

        private sealed class Resampler
        {
            public int Channels;
            public int Interpolation = 1;
            public int Decimation = 1;
            public int TapsPerPhase = 1;
            public float[] Coefficients = { 1f };
            public float[][] Rings = Array.Empty<float[]>();
            public long RingPosition;
            public long InputIndex;
            public long OutputIndex;
        }

        private sealed class Oscillator
        {
            public double Sine;
            public double Cosine = 1;
            public double StepSine;
            public double StepCosine = 1;
            public uint Counter;
        }

        private sealed class Noise
        {
            public ulong State;
            public bool HasSpare;
            public float Spare;
        }

        private sealed class FmParams
        {
            public bool Rd;
            public double Em;
            public double Pr;
            public double St;
            public double Tn;
            public double Bw;
            public double Mp;
            public double Dl;
            public double Fd;
            public double Sm;
            public double Og;
            public double Mx;
        }

        private sealed class FmState
        {
            public int SampleRate;
            public int HostRate;
            public int MpxRate;
            public int CoreRate;
            public Biquad[] HostInputLeft = Array.Empty<Biquad>();
            public Biquad[] HostInputRight = Array.Empty<Biquad>();
            public Biquad[] TxFinalLeft = Array.Empty<Biquad>();
            public Biquad[] TxFinalRight = Array.Empty<Biquad>();
            public Biquad[] RxSum = Array.Empty<Biquad>();
            public Biquad[] RxDifference = Array.Empty<Biquad>();
            public Biquad[] IfReal = Array.Empty<Biquad>();
            public Biquad[] IfImag = Array.Empty<Biquad>();
            public PreFilter PreLeft = new PreFilter();
            public PreFilter PreRight = new PreFilter();
            public DeFilter DeLeft = new DeFilter();
            public DeFilter DeRight = new DeFilter();
            public DcFilter DcLeft = new DcFilter();
            public DcFilter DcRight = new DcFilter();
            public Limiter LimiterLeft = new Limiter();
            public Limiter LimiterRight = new Limiter();
            public Peak PeakLeft = new Peak();
            public Peak PeakRight = new Peak();
            public Resampler HostToMpx = new Resampler();
            public Resampler MpxToHost = new Resampler();
            public Resampler MpxToCore = new Resampler();
            public Resampler CoreToMpx = new Resampler();
            public Oscillator PilotTx = new Oscillator();
            public Oscillator PilotRx = new Oscillator();
            public Oscillator Tuning = new Oscillator();
            public Oscillator FadingFirst = new Oscillator();
            public Oscillator FadingSecond = new Oscillator();
            public Noise Noise = new Noise();
            public float[] HostLeft = Array.Empty<float>();
            public float[] HostRight = Array.Empty<float>();
            public float[] DryBlockLeft = Array.Empty<float>();
            public float[] DryBlockRight = Array.Empty<float>();
            public float[] WetLeft = Array.Empty<float>();
            public float[] WetRight = Array.Empty<float>();
            public float[] TxLeft = Array.Empty<float>();
            public float[] TxRight = Array.Empty<float>();
            public float[] RxLeft = Array.Empty<float>();
            public float[] RxRight = Array.Empty<float>();
            public float[] TxMpx = Array.Empty<float>();
            public float[] RxMpx = Array.Empty<float>();
            public float[] CoreInput = Array.Empty<float>();
            public float[] CoreOutput = Array.Empty<float>();
            public float[][] HostToMpxInputs = Array.Empty<float[]>();
            public float[][] HostToMpxOutputs = Array.Empty<float[]>();
            public float[][] MpxToCoreInputs = Array.Empty<float[]>();
            public float[][] MpxToCoreOutputs = Array.Empty<float[]>();
            public float[][] CoreToMpxInputs = Array.Empty<float[]>();
            public float[][] CoreToMpxOutputs = Array.Empty<float[]>();
            public float[][] MpxToHostInputs = Array.Empty<float[]>();
            public float[][] MpxToHostOutputs = Array.Empty<float[]>();
            public float[] MultipathReal = Array.Empty<float>();
            public float[] MultipathImag = Array.Empty<float>();
            public int MultipathSize;
            public int MultipathPosition;
            public float PreviousLimitedReal = 1f;
            public float PreviousLimitedImag;
            public double FmPhase;
            public double PllIntegrator;
            public float PllLock;
            public double PllKp;
            public double PllKi;
            public double PilotBaseSine;
            public double PilotBaseCosine = 1;
            public float[] DryLeft = Array.Empty<float>();
            public float[] DryRight = Array.Empty<float>();
            public int DrySize;
            public int DryPosition;
            public int LatencySamples;
            public bool ControlsConfigured;
            public float EmphasisTau = TAU50;
            public float DeCoefficient;
            public float PreInverse = 1f;
            public float DcCoefficient;
            public float ProcessingAmountTarget;
            public float ProcessingDriveTarget = 1f;
            public float LimiterRelease = 0.999f;
            public float SignalAmplitudeTarget = 1f;
            public double TuningKhz;
            public float IfBandKhz = 230f;
            public float MultipathTarget;
            public float PathDelayTargetUs = 5f;
            public double FadingHz;
            public int StereoMode;
            public float OutputGainTarget = 1f;
            public float MixTarget = 1f;
            public float CnrBlend = 1f;
            public float DemodScale = 1f;
            public double ControlAlphaHost;
            public double ControlAlphaMpx;
            public double ControlAlphaCore;
            public double ProcessingAmountCurrent;
            public double ProcessingDriveCurrent = 1;
            public double SignalAmplitudeCurrent = 1;
            public double MultipathCurrent;
            public double PathDelayCurrentUs = 5;
            public double OutputGainCurrent = 1;
            public double MixCurrent = 1;
            public double TuningCurrentKhz;
            public double TuningRampStepKhz;
            public double TuningStepDeltaSine;
            public double TuningStepDeltaCosine = 1;
            public double TuningTargetStepSine;
            public double TuningTargetStepCosine = 1;
            public int TuningRampSamples;
            public int TuningRampRemaining;
        }
    }
}
