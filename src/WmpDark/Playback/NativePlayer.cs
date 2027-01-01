using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WmpDark.Playback
{
    /// <summary>
    /// Audio playback through WASAPI with a real DSP chain: 10-band equaliser, preamp,
    /// fade-in, software volume and a waveform tap. The hosted WMP ActiveX control is
    /// still used for video and for any format this engine cannot open.
    /// </summary>
    internal sealed class NativePlayer : IDisposable
    {
        private static readonly string[] Extensions =
        {
            ".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma", ".ogg", ".opus", ".aiff", ".aif", ".alac", ".ape"
        };

        private const int FadeInMilliseconds = 220;

        private WaveStream? _reader;
        private readonly List<WaveStream> _openReaders = new();
        private readonly object _queueGate = new object();
        private WaveStream? _pendingReader;
        private string _pendingPath = string.Empty;
        private double _pendingGainDb;

        private IWavePlayer? _output;
        private GaplessSampleProvider? _chain;
        private EqualizerSampleProvider? _eq;
        private FmKpasSampleProvider? _fm;
        private AmRadioSampleProvider? _am;
        private FadeInOutSampleProvider? _fade;
        private VolumeSampleProvider? _volume;
        private WaveformTapSampleProvider? _tap;

        private bool _hiResActive;
        private bool _exclusive;
        private int _outputRate;

        private string _path = string.Empty;
        private bool _paused;

        /// <summary>
        /// The frame the listener last paused or seeked on. A device that drops mid-track
        /// has to reopen here: the reader's own position is gone once Close disposes it,
        /// and reopening at 0 is what made a failed resume replay the song from the top.
        /// </summary>
        private double _resumeAt;
        private bool _ended;
        private bool _manualStop;
        private int _endedRaised;

        private int _volumePercent = 70;
        private bool _muted;
        private double _trackGainDb;

        private readonly EqualizerState _equalizer = new EqualizerState();
        private bool _fmEnabled;
        private FmKpasOptions _fmOptions = new FmKpasOptions();
        private bool _amEnabled;
        private AmRadioOptions _amOptions = new AmRadioOptions();

        public event EventHandler? Ended;

        /// <summary>Diagnostic sink: one line per transport or device event.</summary>
        public Action<string>? Trace { get; set; }

        private void TraceLine(string message)
        {
            try
            {
                Trace?.Invoke(message);
            }
            catch (Exception)
            {
                // Diagnostics must never break playback.
            }
        }

        /// <summary>Raised when playback continues into a pre-queued track.</summary>
        public event EventHandler? TrackAdvanced;

        public string CurrentPath => _path;

        public string LastError { get; private set; } = string.Empty;

        public string OutputName { get; private set; } = "WASAPI";

        /// <summary>
        /// Hi-res output: WASAPI exclusive at the file's own rate, with leveling and fade out
        /// of the path and the equaliser running at that same rate. The device gets float
        /// samples it converts to its own format and nothing resamples to 48 kHz. The transport's volume and
        /// mute are still applied here in software: an exclusive device has no Windows
        /// per-app mixer, so the slider and the Mute button need this stage to be heard.
        /// At 100% the gain is exactly 1.0, so the samples reach the device unchanged.
        /// </summary>
        public bool HiResOutput { get; set; }

        /// <summary>
        /// Host the studio chain opens: WASAPI (default), DirectSound or MME. The hi-res path
        /// is exclusive WASAPI, so a legacy host plays the normal 48 kHz chain even when the
        /// hi-res switch is on.
        /// </summary>
        public AudioHost Host { get; set; } = AudioHost.Wasapi;

        /// <summary>True while the current track plays through the hi-res path.</summary>
        public bool HiResActive => _hiResActive;

        public bool OutputExclusive => _exclusive;

        public int OutputSampleRate => _outputRate;

        /// <summary>
        /// True when a DSP stage is shaping what reaches the device. On the hi-res path the
        /// equaliser rides along at the file's own rate, so this is true there only while the
        /// curve is actually non-flat; a flat or disabled curve passes the samples through
        /// untouched.
        /// </summary>
        public bool DspActive { get; private set; } = true;

        /// <summary>True when the current hi-res chain has the equaliser stage in it.</summary>
        public bool EqualizerInPath => _eq is not null;

        /// <summary>True when the running chain has the FM KPAS stage in it.</summary>
        public bool FmKpasInPath => _fm is not null;

        /// <summary>True while the FM KPAS simulator is switched on.</summary>
        public bool FmKpasEnabled => _fmEnabled;

        /// <summary>True when the running chain has the AM Radio stage in it.</summary>
        public bool AmRadioInPath => _am is not null;

        /// <summary>True while the AM Radio mode is switched on.</summary>
        public bool AmRadioEnabled => _amEnabled;

        /// <summary>Why the hi-res path gave up, when it did (exclusive mode refused, etc.).</summary>
        public string HiResFallbackReason { get; private set; } = string.Empty;

        public static bool CanPlay(string path)
        {
            string extension = Path.GetExtension(path);
            foreach (string candidate in Extensions)
            {
                if (string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public int PlayState
        {
            get
            {
                if (_ended)
                {
                    return 8;
                }

                if (_paused)
                {
                    return 2;
                }

                return _output?.PlaybackState == PlaybackState.Playing ? 3 : 1;
            }
        }

        public bool IsPlaying => PlayState == 3;

        public double Duration
        {
            get
            {
                try
                {
                    return _reader?.TotalTime.TotalSeconds ?? 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        public double Position
        {
            get
            {
                try
                {
                    return _reader?.CurrentTime.TotalSeconds ?? 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        public int Volume
        {
            get => _volumePercent;
            set
            {
                _volumePercent = Math.Clamp(value, 0, 100);
                ApplyVolume();
                TraceLine("volume=" + _volumePercent + " gain=" + GainText(AppliedGain) +
                          " hires=" + _hiResActive + " stage=" + VolumeStage);
            }
        }

        public bool Mute
        {
            get => _muted;
            set
            {
                _muted = value;
                ApplyVolume();
                TraceLine("mute=" + _muted + " gain=" + GainText(AppliedGain) +
                          " hires=" + _hiResActive + " stage=" + VolumeStage);
            }
        }

        /// <summary>
        /// The gain the running chain is applying, or -1 when the chain has no volume stage
        /// (which is what the diagnostics read to prove the slider reaches the device).
        /// </summary>
        public float AppliedGain => _volume?.Volume ?? -1f;

        /// <summary>True when the running chain has a volume stage in it (diagnostics).</summary>
        public bool VolumeStage => _volume is not null;

        /// <summary>Leveling correction for the current track, in dB (0 = untouched).</summary>
        public double TrackGainDb
        {
            get => _trackGainDb;
            set
            {
                _trackGainDb = Math.Clamp(value, -24.0, 12.0);
                ApplyVolume();
            }
        }

        /// <summary>Publishes an equaliser curve to the running filter chain.</summary>
        public void ApplyEqualizer(EqualizerState state)
        {
            _equalizer.Enabled = state.Enabled;
            _equalizer.PreampDb = state.PreampDb;
            Array.Copy(state.Gains, _equalizer.Gains, Math.Min(state.Gains.Length, _equalizer.Gains.Length));

            _eq?.Update(_equalizer.Gains, _equalizer.PreampDb, _equalizer.Enabled);

            if (_hiResActive)
            {
                DspActive = EqualizerShaping;
            }
        }

        /// <summary>True when the published curve is enabled and not flat.</summary>
        private bool EqualizerShaping
        {
            get
            {
                if (!_equalizer.Enabled)
                {
                    return false;
                }

                if (Math.Abs(_equalizer.PreampDb) > 0.01f)
                {
                    return true;
                }

                foreach (float gain in _equalizer.Gains)
                {
                    if (Math.Abs(gain) > 0.01f)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public void SetEqualizerState(EqualizerState state)
        {
            _equalizer.Enabled = state.Enabled;
            _equalizer.PreampDb = state.PreampDb;
            Array.Copy(state.Gains, _equalizer.Gains, Math.Min(state.Gains.Length, _equalizer.Gains.Length));
        }

        /// <summary>Publishes the FM KPAS switch and parameters to the running chain.</summary>
        public void ApplyFmKpas(bool enabled, FmKpasOptions? options = null)
        {
            _fmEnabled = enabled;
            if (options is not null)
            {
                _fmOptions = options.Clone();
            }

            _fm?.Update(_fmEnabled, _fmOptions);

            if (_hiResActive)
            {
                DspActive = EqualizerShaping || (_fmEnabled && FmKpasProcessor.IsSupportedSampleRate(_outputRate))
                    || (_amEnabled && AmRadioProcessor.IsSupportedSampleRate(_outputRate));
            }

            TraceLine("fmkpas enabled=" + _fmEnabled + " inPath=" + FmKpasInPath +
                      " signal=" + _fmOptions.Signal + " dsp=" + DspActive);
        }

        /// <summary>Publishes the AM Radio switch and parameters to the running chain.</summary>
        public void ApplyAmRadio(bool enabled, AmRadioOptions? options = null)
        {
            _amEnabled = enabled;
            if (options is not null)
            {
                _amOptions = options.Clone();
            }

            _am?.Update(_amEnabled, _amOptions);

            if (_hiResActive)
            {
                DspActive = EqualizerShaping || (_amEnabled && AmRadioProcessor.IsSupportedSampleRate(_outputRate))
                    || (_fmEnabled && FmKpasProcessor.IsSupportedSampleRate(_outputRate));
            }

            TraceLine("amradio enabled=" + _amEnabled + " inPath=" + AmRadioInPath +
                      " tuning=" + _amOptions.TuningOffset.ToString("0.00") + " mix=" + _amOptions.Mix.ToString("0") + " dsp=" + DspActive);
        }

        /// <summary>Opens and starts a file. Returns false when the format has no decoder here.</summary>
        /// <param name="fadeIn">
        /// A short ramp only makes sense when the listener starts a track. Automatic
        /// hand-offs pass false: a live album must not ramp up between its tracks.
        /// </param>
        public bool Open(string path, double startSeconds = 0, bool fadeIn = true)
        {
            Close();

            LastError = string.Empty;
            HiResFallbackReason = string.Empty;
            _manualStop = false;
            _ended = false;
            _paused = false;
            _endedRaised = 0;
            _resumeAt = startSeconds;
            TraceLine("open path='" + Path.GetFileName(path) + "' start=" + startSeconds.ToString("0.0") +
                      " hiRes=" + HiResOutput);

            try
            {
                _reader = CreateReader(path);
                _openReaders.Add(_reader);
                _path = path;

                if (startSeconds > 0.2 && _reader.CanSeek)
                {
                    _reader.CurrentTime = TimeSpan.FromSeconds(Math.Min(startSeconds, _reader.TotalTime.TotalSeconds));
                }

                if (HiResOutput && Host == AudioHost.Wasapi && OpenHiRes())
                {
                    return true;
                }

                return OpenStudioChain(fadeIn);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Close();
                return false;
            }
        }

        /// <summary>
        /// The pure path: the file's own rate, no 48 kHz stage, no leveling and no fade. The
        /// equaliser runs here at the file's rate; a flat or disabled curve is the identity,
        /// and the transport's own volume and mute are the only gain the chain applies.
        /// Exclusive mode is tried first; when the endpoint refuses that format, the same
        /// stream goes out through shared WASAPI at the file's rate, and the reason is
        /// published in <see cref="HiResFallbackReason"/>.
        /// </summary>
        private bool OpenHiRes()
        {
            if (_reader is null)
            {
                return false;
            }

            try
            {
                ISampleProvider source = ToPlaybackStereo(_reader);

                // FM KPAS has a fixed core rate plan for these sample rates. A file at any
                // other rate goes down the 48 kHz shared chain instead of blocking FM.
                if (_fmEnabled && !FmKpasProcessor.IsSupportedSampleRate(source.WaveFormat.SampleRate))
                {
                    HiResFallbackReason = "FM KPAS has no core for " + source.WaveFormat.SampleRate +
                                          " Hz; using the 48 kHz shared chain";
                    return false;
                }
                if (_amEnabled && !AmRadioProcessor.IsSupportedSampleRate(source.WaveFormat.SampleRate))
                {
                    HiResFallbackReason = "AM Radio has no core for " + source.WaveFormat.SampleRate +
                                          " Hz; using the 48 kHz shared chain";
                    return false;
                }

                _chain = new GaplessSampleProvider(source);
                _chain.Advanced += Chain_Advanced;

                // The equaliser rides here too, at the file's own rate. This path used to
                // skip it entirely, which is why turning the EQ on did nothing whenever
                // hi-res output was selected. A flat or disabled curve is a 0 dB peaking
                // filter per band, and that is the identity curve up to float rounding, so
                // the path still delivers the decoded samples untouched when the EQ is idle.
                _eq = new EqualizerSampleProvider(_chain);
                _eq.Update(_equalizer.Gains, _equalizer.PreampDb, _equalizer.Enabled);

                _fm = new FmKpasSampleProvider(_eq);
                _fm.Update(_fmEnabled, _fmOptions);

                _am = new AmRadioSampleProvider(_fm);
                _am.Update(_amEnabled, _amOptions);

                _tap = new WaveformTapSampleProvider(_am);
                WaveFormat format = _tap.WaveFormat;

                // Exclusive mode leaves the transport without Windows' per-app volume, so the
                // slider and Mute have to act here, at the file's rate. Unity gain is an exact
                // multiply, so at 100% the DAC still receives the decoded samples.
                _hiResActive = true;
                _volume = new VolumeSampleProvider(_tap);
                ApplyVolume();

                IWaveProvider wave = new SampleToWaveProvider(_volume);
                _output = CreateHiResOutput(wave, format);
                _output.Play();

                _outputRate = format.SampleRate;
                DspActive = EqualizerShaping || (_fmEnabled && _fm.Supported) || (_amEnabled && _am.Supported);
                TraceLine("hires ok exclusive=" + _exclusive + " rate=" + _outputRate +
                          " dsp=" + DspActive + " eq=" + EqualizerInPath +
                          " fm=" + FmKpasInPath + " fmOn=" + _fmEnabled +
                          " am=" + AmRadioInPath + " amOn=" + _amEnabled);
                return true;
            }
            catch (Exception ex)
            {
                HiResFallbackReason = ex.Message;
                ReleaseChain();
                return false;
            }
        }

        /// <summary>
        /// The normal path: one fixed format (48 kHz, stereo) for gapless hand-offs, with
        /// the equaliser, fade and leveling in front of the device.
        /// </summary>
        private bool OpenStudioChain(bool fadeIn)
        {
            try
            {
                _chain = new GaplessSampleProvider(ConvertToPlaybackFormat(_reader!));
                _chain.Advanced += Chain_Advanced;

                _eq = new EqualizerSampleProvider(_chain);
                _eq.Update(_equalizer.Gains, _equalizer.PreampDb, _equalizer.Enabled);

                _fm = new FmKpasSampleProvider(_eq);
                _fm.Update(_fmEnabled, _fmOptions);

                _am = new AmRadioSampleProvider(_fm);
                _am.Update(_amEnabled, _amOptions);

                _fade = new FadeInOutSampleProvider(_am, fadeIn);
                _volume = new VolumeSampleProvider(_fade);
                ApplyVolume();

                IWaveProvider wave = Host == AudioHost.DirectSound
                    ? new SampleToWaveProvider16(_volume)
                    : new SampleToWaveProvider(_volume);
                _output = CreateOutput(wave);
                _output.Play();

                if (fadeIn)
                {
                    _fade.BeginFadeIn(FadeInMilliseconds);
                }

                _outputRate = wave.WaveFormat.SampleRate;
                _hiResActive = false;
                DspActive = true;
                TraceLine("studio ok host=" + Host + " rate=" + _outputRate + " dsp=True" +
                          " fm=" + FmKpasInPath + " fmOn=" + _fmEnabled +
                          " am=" + AmRadioInPath + " amOn=" + _amEnabled);
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Close();
                return false;
            }
        }

        /// <summary>
        /// Opens the next file ahead of time and lets the running device continue into it.
        /// Returns false when the file cannot be opened here, in which case the caller
        /// simply falls back to opening it at the boundary.
        /// </summary>
        public bool QueueNext(string path, double gainDb)
        {
            if (_chain is null || _reader is null || string.IsNullOrEmpty(path))
            {
                return false;
            }

            WaveStream reader;
            ISampleProvider source;

            try
            {
                reader = CreateReader(path);
                source = _hiResActive ? ToPlaybackStereo(reader) : ConvertToPlaybackFormat(reader);

                // Hi-res keeps the device at the file's rate, so a track at another rate
                // cannot ride the same stream: the caller opens it at the boundary.
                if (_hiResActive && source.WaveFormat.SampleRate != _outputRate)
                {
                    reader.Dispose();
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }

            lock (_queueGate)
            {
                if (_pendingReader is not null)
                {
                    reader.Dispose();
                    return false;
                }

                _pendingReader = reader;
                _pendingPath = path;
                _pendingGainDb = Math.Clamp(gainDb, -24.0, 12.0);
                _openReaders.Add(reader);
            }

            if (_chain.Queue(source))
            {
                return true;
            }

            lock (_queueGate)
            {
                if (ReferenceEquals(_pendingReader, reader))
                {
                    _pendingReader = null;
                    _pendingPath = string.Empty;
                }
            }

            lock (_queueGate)
            {
                _openReaders.Remove(reader);
            }

            try
            {
                reader.Dispose();
            }
            catch (Exception)
            {
                // Best effort.
            }

            return false;
        }

        /// <summary>
        /// Abandons a pre-queued track that was removed from the queue. The decoder is left
        /// for Close: the audio thread may already be crossing into it, and disposing a
        /// stream that is being read would be worse than holding one extra file handle.
        /// </summary>
        public void DropQueued()
        {
            _chain?.CancelQueued();

            lock (_queueGate)
            {
                _pendingReader = null;
                _pendingPath = string.Empty;
            }
        }

        private void Chain_Advanced(object? sender, EventArgs e)
        {
            string path;
            double gain;
            WaveStream? finished;

            lock (_queueGate)
            {
                if (_pendingReader is null)
                {
                    return;
                }

                finished = _reader;
                _reader = _pendingReader;
                _pendingReader = null;
                path = _pendingPath;
                _pendingPath = string.Empty;
                gain = _pendingGainDb;

                if (finished is not null)
                {
                    _openReaders.Remove(finished);
                }
            }

            // The finished decoder sits at EOF; release its handle now rather than holding
            // one open file per track for the length of the queue.
            try
            {
                finished?.Dispose();
            }
            catch (Exception)
            {
                // Best effort.
            }

            _path = path;
            _trackGainDb = gain;
            TraceLine("advanced path='" + Path.GetFileName(path) + "'");
            ApplyVolume();

            TrackAdvanced?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Stereo samples at the file's own rate; the hi-res path stops here.</summary>
        private static ISampleProvider ToPlaybackStereo(WaveStream reader)
        {
            ISampleProvider samples = reader.ToSampleProvider();

            if (samples.WaveFormat.Channels == 1)
            {
                samples = new MonoToStereoSampleProvider(samples);
            }
            else if (samples.WaveFormat.Channels > 2)
            {
                samples = new MonoToStereoSampleProvider(new StereoToMonoSampleProvider(samples));
            }

            return samples;
        }

        /// <summary>One format for the whole chain, so a queued track can take over mid-read.</summary>
        private static ISampleProvider ConvertToPlaybackFormat(WaveStream reader)
        {
            ISampleProvider samples = ToPlaybackStereo(reader);

            if (samples.WaveFormat.SampleRate != 48000)
            {
                samples = new WdlResamplingSampleProvider(samples, 48000);
            }

            return samples;
        }

        public void Play()
        {
            if (_output is null || _reader is null)
            {
                if (!string.IsNullOrEmpty(_path))
                {
                    TraceLine("play reopen output=" + (_output is null ? "null" : "ok") +
                              " reader=" + (_reader is null ? "null" : "ok") +
                              " resumeAt=" + _resumeAt.ToString("0.00"));
                    Open(_path, _resumeAt);
                }

                return;
            }

            _ended = false;
            _paused = false;
            _resumeAt = Position;
            TraceLine("play output=" + _output.PlaybackState + " pos=" + Position.ToString("0.00"));

            // A device that was reset under us must leave the transport usable, not throw
            // out of the button and skip the state change.
            try
            {
                _output.Play();
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        /// <summary>
        /// Diagnostic hook: reports a transport state the device is not in, so Play can be
        /// exercised at a finished track or after a device reset without waiting minutes.
        /// Only the playback diagnostics call it.
        /// </summary>
        internal void SimulateStateForDiagnostics(int state)
        {
            if (string.IsNullOrEmpty(global::WmpDark.App.PlaybackTracePath))
            {
                throw new InvalidOperationException(
                    "SimulateStateForDiagnostics is only available to --playbacktrace.");
            }

            _ended = state == 8;
            _paused = state == 2;
            TraceLine("simulateState " + state);
        }

        public void Pause()
        {
            if (_output is null)
            {
                return;
            }

            _paused = true;
            _resumeAt = Position;
            TraceLine("pause requested output=" + _output.PlaybackState + " pos=" + Position.ToString("0.00") +
                      " resumeAt=" + _resumeAt.ToString("0.00"));

            // Stop and release the device instead of leaving it paused. In exclusive mode a
            // paused client keeps its last buffer looping on the endpoint, and that repeat
            // is what you hear as a second-long skip. Play() reopens at _resumeAt, so the
            // position survives; only the device is rebuilt.
            _manualStop = true;

            try
            {
                _output.Stop();
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }

            ReleaseChain();
            TraceLine("pause released output=" + (_output is null ? "null" : "ok") +
                      " at=" + _resumeAt.ToString("0.00"));

            // _manualStop stays set until the next Open: Stop() raises PlaybackStopped on a
            // device thread, and clearing the flag here made that expected stop look like a
            // device failure (and, near the end of a file, like the end of the track).
        }

        public void Stop()
        {
            _manualStop = true;
            TraceLine("stop requested pos=" + Position.ToString("0.00") + " state=" + PlayState);
            _paused = false;
            _ended = false;
            _path = string.Empty;

            try
            {
                _output?.Stop();
            }
            catch (Exception)
            {
                // A device that disappeared must not throw out of the transport button.
            }

            Close();
        }

        public void Seek(double seconds)
        {
            if (_reader is null || !_reader.CanSeek)
            {
                return;
            }

            try
            {
                double duration = _reader.TotalTime.TotalSeconds;
                _reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, duration)));
                _ended = false;
            }
            catch (Exception)
            {
                // Some streams cannot seek; the slider simply snaps back.
            }
        }

        /// <summary>Fills <paramref name="destination"/> with the latest mixed samples.</summary>
        public void ReadWaveform(Span<float> destination)
        {
            if (_tap is not null)
            {
                _tap.Snapshot(destination);
                return;
            }

            _eq?.Snapshot(destination);
        }

        public void Dispose() => Close();

        private static WaveStream CreateReader(string path)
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

        /// <summary>
        /// Opens the host chosen in Settings. DirectSound and MME are the two legacy hosts
        /// Audacity also lists; a host that refuses the stream is reported in
        /// <see cref="LastError"/> and the same chain continues through MME instead of going
        /// silent.
        /// </summary>
        private IWavePlayer CreateOutput(IWaveProvider wave)
        {
            switch (Host)
            {
                case AudioHost.DirectSound:
                    try
                    {
                        var direct = new DirectSoundOut(150);
                        direct.PlaybackStopped += Output_PlaybackStopped;
                        direct.Init(wave);
                        OutputName = "DirectSound";
                        _exclusive = false;
                        _outputRate = wave.WaveFormat.SampleRate;
                        return direct;
                    }
                    catch (Exception directError)
                    {
                        LastError = "DirectSound unavailable (" + directError.Message + "); using MME.";
                        return CreateMmeOutput(wave);
                    }

                case AudioHost.Mme:
                    return CreateMmeOutput(wave);

                default:
                    try
                    {
                        var wasapi = new WasapiOut(AudioClientShareMode.Shared, false, 150);
                        wasapi.PlaybackStopped += Output_PlaybackStopped;
                        wasapi.Init(wave);
                        OutputName = "WASAPI shared";
                        _exclusive = false;
                        _outputRate = wave.WaveFormat.SampleRate;
                        return wasapi;
                    }
                    catch (Exception first)
                    {
                        LastError = "WASAPI unavailable (" + first.Message + "); using MME.";
                        return CreateMmeOutput(wave);
                    }
            }
        }

        /// <summary>The WinMM waveOut mapper, the host Audacity calls MME.</summary>
        private IWavePlayer CreateMmeOutput(IWaveProvider wave)
        {
            var mme = new WaveOutEvent();
            mme.PlaybackStopped += Output_PlaybackStopped;
            mme.Init(wave);
            OutputName = "MME (WinMM)";
            _exclusive = false;
            _outputRate = wave.WaveFormat.SampleRate;
            return mme;
        }

        /// <summary>
        /// Exclusive first: the device is taken at the file's rate and converts float to its
        /// own PCM width. Shared is only a fallback, still at the file's rate, so even then
        /// the app does not resample; Windows may, to its mix format.
        /// </summary>
        private IWavePlayer CreateHiResOutput(IWaveProvider wave, WaveFormat format)
        {
            string described = DescribeFormat(format);

            try
            {
                var exclusive = new WasapiOut(AudioClientShareMode.Exclusive, true, 200);
                exclusive.PlaybackStopped += Output_PlaybackStopped;

                try
                {
                    exclusive.Init(wave);
                }
                catch
                {
                    exclusive.PlaybackStopped -= Output_PlaybackStopped;
                    exclusive.Dispose();
                    throw;
                }

                OutputName = "WASAPI exclusive · " + described;
                _exclusive = true;
                HiResFallbackReason = string.Empty;
                return exclusive;
            }
            catch (Exception exclusiveError)
            {
                HiResFallbackReason = "exclusive refused (" + exclusiveError.Message + ")";

                var shared = new WasapiOut(AudioClientShareMode.Shared, false, 150);
                shared.PlaybackStopped += Output_PlaybackStopped;

                try
                {
                    shared.Init(wave);
                }
                catch (Exception sharedError)
                {
                    shared.PlaybackStopped -= Output_PlaybackStopped;
                    shared.Dispose();
                    throw new InvalidOperationException(
                        "The output device refused " + described + " (" + sharedError.Message + ").",
                        sharedError);
                }

                OutputName = "WASAPI shared · " + described;
                _exclusive = false;
                return shared;
            }
        }

        private static string DescribeFormat(WaveFormat format) =>
            (format.SampleRate / 1000.0).ToString("0.###") + " kHz · float 32";

        private void Output_PlaybackStopped(object? sender, StoppedEventArgs e)
        {
            TraceLine("deviceStop manual=" + _manualStop +
                      " ex=" + (e.Exception?.Message ?? string.Empty) +
                      " pos=" + Position.ToString("0.00") + " dur=" + Duration.ToString("0.00"));

            if (_manualStop)
            {
                return;
            }

            if (e.Exception is not null)
            {
                LastError = e.Exception.Message;
                return;
            }

            // A device reset or a completed file both land here. Only a position at the end
            // counts as a natural end; otherwise leave the transport paused/stopped.
            double duration = Duration;
            double position = Position;
            if (duration > 0 && position < duration - 1.0)
            {
                return;
            }

            _ended = true;

            if (Interlocked.Exchange(ref _endedRaised, 1) == 0)
            {
                Ended?.Invoke(this, EventArgs.Empty);
            }
        }

        private void ApplyVolume()
        {
            if (_volume is null)
            {
                return;
            }

            _volume.Volume = CurrentGain();
        }

        /// <summary>
        /// Volume and mute always apply; leveling only on the 48 kHz chain, because the hi-res
        /// path exists to keep that correction out of the signal.
        /// </summary>
        private float CurrentGain()
        {
            if (_muted)
            {
                return 0f;
            }

            float gain = (float)(_volumePercent / 100.0);
            return _hiResActive ? gain : gain * (float)Math.Pow(10, _trackGainDb / 20.0);
        }

        private static string GainText(float gain) => gain < 0 ? "none" : gain.ToString("0.000");

        /// <summary>Releases the device and the DSP chain, leaving the file readers open.</summary>
        private void ReleaseChain()
        {
            try
            {
                if (_output is not null)
                {
                    _output.PlaybackStopped -= Output_PlaybackStopped;
                    _output.Dispose();
                }
            }
            catch (Exception)
            {
                // Releasing a dead audio device is best effort.
            }

            _output = null;

            if (_chain is not null)
            {
                _chain.Advanced -= Chain_Advanced;
            }

            _chain = null;
            _tap = null;
            _eq = null;
            _fm = null;
            _am = null;
            _fade = null;
            _volume = null;
            _hiResActive = false;
        }

        private void Close()
        {
            ReleaseChain();

            WaveStream[] stillOpen;
            lock (_queueGate)
            {
                _pendingReader = null;
                _pendingPath = string.Empty;
                stillOpen = _openReaders.ToArray();
                _openReaders.Clear();
            }

            // The active track and any pre-queued track share this list; both must go.
            foreach (WaveStream open in stillOpen)
            {
                try
                {
                    open.Dispose();
                }
                catch (Exception)
                {
                    // Same for the decoder.
                }
            }
            _reader = null;
            _paused = false;
        }
    }
}
