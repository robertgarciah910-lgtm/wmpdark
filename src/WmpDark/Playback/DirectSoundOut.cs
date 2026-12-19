using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>
    /// DirectSound 8 output for the host picker. NAudio 3.3 no longer ships DirectSound
    /// (ASIO, DMO and DirectSound were split off and the DirectSound package was never
    /// published for 3.x), so this is the small wrapper the setting needs: one looping
    /// secondary buffer of 16-bit PCM, filled by a background thread that refills the half
    /// the play cursor is not in.
    ///
    /// The device is created on that same background thread. DirectSound is a COM server,
    /// and a device created on WPF's STA thread would make every call from the audio thread
    /// marshal back to the message pump; while the UI thread is busy (a scan, a diagnostic
    /// sleeping) the cursor stops moving and the buffer runs dry. Creating and driving it
    /// from one MTA thread keeps every call direct.
    /// </summary>
    internal sealed class DirectSoundOut : IWavePlayer
    {
        private const int DsOk = 0;
        private const int DsSclPriority = 0x00000002;
        private const uint DsbcapsPrimaryBuffer = 0x00000001;
        private const uint DsbcapsGlobalFocus = 0x00008000;
        private const uint DsbcapsGetCurrentPosition2 = 0x00010000;
        private const uint DsbplayLooping = 0x00000001;

        private static readonly Guid DefaultPlayback = new Guid("DEF00000-9C6D-47ED-AAF1-4DDA8F2B5C03");

        private readonly int _latencyMs;
        private readonly object _deviceGate = new object();

        private IDirectSound? _device;
        private IDirectSoundBuffer? _primary;
        private IDirectSoundBuffer? _buffer;
        private IWaveProvider? _source;
        private WaveFormat? _format;
        private int _half;
        private int _lastFilled = 1;
        private Thread? _pump;
        private ManualResetEventSlim? _ready;
        private Exception? _prepareError;
        private volatile bool _running;
        private volatile bool _endedRaised;

        public DirectSoundOut(int latencyMs)
        {
            _latencyMs = Math.Max(60, latencyMs);
        }

        public event EventHandler<StoppedEventArgs>? PlaybackStopped;

        public PlaybackState PlaybackState { get; private set; } = PlaybackState.Stopped;

        public WaveFormat OutputWaveFormat => _format ?? new WaveFormat(48000, 16, 2);

        /// <summary>The chain applies its own gain; DirectSound plays the buffer unchanged.</summary>
        public float Volume { get; set; } = 1f;

        public void Init(IWaveProvider waveProvider)
        {
            _source = waveProvider;
            _format = waveProvider.WaveFormat;

            if (_format.Encoding != WaveFormatEncoding.Pcm || _format.BitsPerSample != 16)
            {
                throw new ArgumentException("DirectSound output needs 16-bit PCM.", nameof(waveProvider));
            }

            int blockAlign = _format.BlockAlign;
            int bufferBytes = Math.Max(_format.AverageBytesPerSecond * _latencyMs / 1000, blockAlign * 64);
            bufferBytes -= bufferBytes % (blockAlign * 2);
            _half = bufferBytes / 2;
        }

        public void Play()
        {
            if (_source is null || _half <= 0)
            {
                throw new InvalidOperationException("DirectSound output is not initialised.");
            }

            if (PlaybackState == PlaybackState.Playing && _running)
            {
                return;
            }

            _endedRaised = false;

            if (_pump is null)
            {
                _prepareError = null;
                _ready = new ManualResetEventSlim(false);

                _pump = new Thread(Run)
                {
                    IsBackground = true,
                    Name = "DirectSound buffer"
                };

                _pump.SetApartmentState(ApartmentState.MTA);
                _pump.Start();

                if (!_ready.Wait(4000))
                {
                    throw new InvalidOperationException("DirectSound did not open the device in time.");
                }

                if (_prepareError is not null)
                {
                    _pump = null;
                    throw new InvalidOperationException("DirectSound unavailable: " + _prepareError.Message,
                                                        _prepareError);
                }
            }

            PlaybackState = PlaybackState.Playing;
        }

        public void Pause()
        {
            _running = false;
            StopBuffer();
            PlaybackState = PlaybackState.Paused;
        }

        public void Stop()
        {
            _running = false;
            StopBuffer();
            PlaybackState = PlaybackState.Stopped;
        }

        public void Dispose()
        {
            Stop();

            Thread? pump = _pump;
            _pump = null;

            if (pump is not null && pump != Thread.CurrentThread)
            {
                try
                {
                    pump.Join(500);
                }
                catch (Exception)
                {
                    // Best effort.
                }
            }

            lock (_deviceGate)
            {
                Release(_buffer);
                Release(_primary);
                Release(_device);

                _buffer = null;
                _primary = null;
                _device = null;
            }

            _ready?.Dispose();
            _ready = null;
        }

        private void Run()
        {
            try
            {
                lock (_deviceGate)
                {
                    if (_buffer is null)
                    {
                        OpenDevice();
                    }
                }

                if (!_running)
                {
                    Check(_buffer!.Play(0, 0, DsbplayLooping), "Play");
                    _running = true;
                }

                if (_ready is not null && !_ready.IsSet)
                {
                    PlaybackState = PlaybackState.Playing;
                    _ready.Set();
                }

                var scratch = new byte[_half];

                while (_running && _buffer is not null)
                {
                    if (_buffer.GetCurrentPosition(out uint play, out _) != DsOk)
                    {
                        break;
                    }

                    int playing = (int)(play / (uint)_half) & 1;
                    int other = playing ^ 1;

                    if (other != _lastFilled)
                    {
                        FillBlock(other, scratch);
                        _lastFilled = other;
                    }

                    Thread.Sleep(8);
                }
            }
            catch (Exception ex)
            {
                if (_ready is not null && !_ready.IsSet)
                {
                    _prepareError ??= ex;
                    _ready.Set();
                    return;
                }

                Complete(ex);
            }
            finally
            {
                if (_ready is not null && !_ready.IsSet)
                {
                    _prepareError ??= new InvalidOperationException("DirectSound output closed before it started.");
                    _ready.Set();
                }
            }
        }

        private void OpenDevice()
        {
            Guid deviceId = DefaultPlayback;
            Check(DirectSoundCreate(ref deviceId, out IDirectSound device, IntPtr.Zero), "DirectSoundCreate");
            _device = device;

            Check(device.SetCooperativeLevel(GetDesktopWindow(), DsSclPriority), "SetCooperativeLevel");

            var primaryDescription = new BufferDescription
            {
                Size = Marshal.SizeOf<BufferDescription>(),
                Flags = DsbcapsPrimaryBuffer,
                BufferBytes = 0,
                Format = IntPtr.Zero
            };

            Check(device.CreateSoundBuffer(ref primaryDescription, out IDirectSoundBuffer primary, IntPtr.Zero),
                  "CreateSoundBuffer(primary)");
            _primary = primary;
            primary.Play(0, 0, DsbplayLooping);

            var format = new WaveFormatEx
            {
                FormatTag = 1, // WAVE_FORMAT_PCM
                Channels = (short)_format!.Channels,
                SamplesPerSec = _format.SampleRate,
                AvgBytesPerSec = _format.AverageBytesPerSecond,
                BlockAlign = (short)_format.BlockAlign,
                BitsPerSample = 16
            };

            IntPtr formatPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
            try
            {
                Marshal.StructureToPtr(format, formatPointer, false);

                var description = new BufferDescription
                {
                    Size = Marshal.SizeOf<BufferDescription>(),
                    Flags = DsbcapsGlobalFocus | DsbcapsGetCurrentPosition2,
                    BufferBytes = (uint)(_half * 2),
                    Format = formatPointer
                };

                Check(device.CreateSoundBuffer(ref description, out IDirectSoundBuffer buffer, IntPtr.Zero),
                      "CreateSoundBuffer");
                _buffer = buffer;
            }
            finally
            {
                Marshal.FreeHGlobal(formatPointer);
            }

            // Prime both halves before the buffer starts, so the first pass never reads the
            // region the cursor just entered.
            var scratch = new byte[_half];
            FillBlock(0, scratch);
            FillBlock(1, scratch);
            _lastFilled = 1;
            Check(_buffer.Play(0, 0, DsbplayLooping), "Play");
            _running = true;
            PlaybackState = PlaybackState.Playing;
        }

        private void StopBuffer()
        {
            IDirectSoundBuffer? buffer;

            lock (_deviceGate)
            {
                buffer = _buffer;
            }

            try
            {
                buffer?.Stop();
                buffer?.SetCurrentPosition(0);
            }
            catch (Exception)
            {
                // A device that disappeared must not throw out of the transport button.
            }
        }

        /// <summary>
        /// Refills one half of the buffer from the chain. The cursor tells which half is
        /// sounding, so the other one is safe to rewrite without stopping the mixer.
        /// </summary>
        private void FillBlock(int index, byte[] scratch)
        {
            if (_buffer is null || _source is null)
            {
                return;
            }

            int read;

            try
            {
                read = _source.Read(scratch.AsSpan());
            }
            catch (Exception ex)
            {
                Complete(ex);
                return;
            }

            if (read < scratch.Length)
            {
                Array.Clear(scratch, read, scratch.Length - read);
            }

            int result = _buffer.Lock((uint)(index * _half), (uint)_half,
                                      out IntPtr first, out uint firstBytes,
                                      out IntPtr second, out uint secondBytes, 0);

            if (result != DsOk)
            {
                return;
            }

            try
            {
                if (firstBytes > 0)
                {
                    Marshal.Copy(scratch, 0, first, (int)firstBytes);
                }

                if (secondBytes > 0 && second != IntPtr.Zero)
                {
                    Marshal.Copy(scratch, (int)firstBytes, second, (int)secondBytes);
                }
            }
            finally
            {
                _buffer.Unlock(first, firstBytes, second, secondBytes);
            }

            if (read == 0)
            {
                Complete(null);
            }
        }

        /// <summary>Raises PlaybackStopped once, off the buffer thread.</summary>
        private void Complete(Exception? error)
        {
            _running = false;

            if (_endedRaised)
            {
                return;
            }

            _endedRaised = true;

            try
            {
                _buffer?.Stop();
            }
            catch (Exception)
            {
                // Best effort.
            }

            PlaybackState = PlaybackState.Stopped;
            ThreadPool.QueueUserWorkItem(_ => PlaybackStopped?.Invoke(this, new StoppedEventArgs(error)));
        }

        private static void Release(object? item)
        {
            if (item is null)
            {
                return;
            }

            try
            {
                Marshal.FinalReleaseComObject(item);
            }
            catch (Exception)
            {
                // Best effort.
            }
        }

        private static void Check(int result, string step)
        {
            if (result != DsOk)
            {
                throw new InvalidOperationException(
                    "DirectSound " + step + " failed (0x" + result.ToString("X8") + ").");
            }
        }

        [DllImport("dsound.dll", EntryPoint = "DirectSoundCreate", SetLastError = true,
                   CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int DirectSoundCreate(ref Guid device, out IDirectSound directSound, IntPtr outer);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormatEx
        {
            public short FormatTag;
            public short Channels;
            public int SamplesPerSec;
            public int AvgBytesPerSec;
            public short BlockAlign;
            public short BitsPerSample;
            public short ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BufferDescription
        {
            public int Size;
            public uint Flags;
            public uint BufferBytes;
            public uint Reserved;
            public IntPtr Format;
            public Guid Algorithm;
        }

        // The base IDirectSound interface carries CreateSoundBuffer and SetCooperativeLevel,
        // which is all this output uses.
        [ComImport]
        [Guid("279AFA83-4981-11CE-A521-0020AF0BE560")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirectSound
        {
            [PreserveSig] int CreateSoundBuffer(ref BufferDescription description,
                                                out IDirectSoundBuffer buffer, IntPtr outer);

            [PreserveSig] int GetCaps(IntPtr caps);

            [PreserveSig] int DuplicateSoundBuffer(IntPtr original, out IntPtr copy);

            [PreserveSig] int SetCooperativeLevel(IntPtr window, int level);
        }

        [ComImport]
        [Guid("279AFA85-4981-11CE-A521-0020AF0BE560")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirectSoundBuffer
        {
            [PreserveSig] int GetCaps(IntPtr caps);

            [PreserveSig] int GetCurrentPosition(out uint play, out uint write);

            [PreserveSig] int GetFormat(IntPtr format, uint size, out uint written);

            [PreserveSig] int GetVolume(out int volume);

            [PreserveSig] int GetPan(out int pan);

            [PreserveSig] int GetFrequency(out uint frequency);

            [PreserveSig] int GetStatus(out uint status);

            [PreserveSig] int Initialize(IntPtr device, ref BufferDescription description);

            [PreserveSig] int Lock(uint offset, uint bytes,
                                   out IntPtr first, out uint firstBytes,
                                   out IntPtr second, out uint secondBytes, uint flags);

            [PreserveSig] int Play(uint reserved, uint priority, uint flags);

            [PreserveSig] int SetCurrentPosition(uint position);

            [PreserveSig] int SetFormat(IntPtr format);

            [PreserveSig] int SetVolume(int volume);

            [PreserveSig] int SetPan(int pan);

            [PreserveSig] int SetFrequency(uint frequency);

            [PreserveSig] int Stop();

            [PreserveSig] int Unlock(IntPtr first, uint firstBytes, IntPtr second, uint secondBytes);
        }
    }
}
