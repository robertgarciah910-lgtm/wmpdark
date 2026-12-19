using System;
using NAudio.Wave;

namespace WmpDark.Playback
{
    /// <summary>
    /// Lets one audio device run across a track boundary. The caller queues the next
    /// track's sample source while the current one is still playing, and the read loop
    /// continues into it at the exact sample where the previous track ends, so a live
    /// album (or any gapless album) never has the device stopped, restarted or faded
    /// between its tracks.
    /// </summary>
    internal sealed class GaplessSampleProvider : ISampleProvider
    {
        private readonly object _gate = new object();
        private ISampleProvider _current;
        private ISampleProvider? _next;

        public GaplessSampleProvider(ISampleProvider first)
        {
            _current = first;
        }

        /// <summary>Raised on the audio thread when playback crosses into a queued track.</summary>
        public event EventHandler? Advanced;

        public WaveFormat WaveFormat => _current.WaveFormat;

        public bool HasNext
        {
            get
            {
                lock (_gate)
                {
                    return _next is not null;
                }
            }
        }

        /// <summary>Queues the next source. Only one can wait at a time.</summary>
        public bool Queue(ISampleProvider next)
        {
            lock (_gate)
            {
                if (_next is not null)
                {
                    return false;
                }

                _next = next;
                return true;
            }
        }

        public void CancelQueued()
        {
            lock (_gate)
            {
                _next = null;
            }
        }

        public int Read(Span<float> buffer)
        {
            int total = 0;

            while (total < buffer.Length)
            {
                int read = _current.Read(buffer.Slice(total));

                if (read > 0)
                {
                    total += read;
                    continue;
                }

                ISampleProvider? next;
                lock (_gate)
                {
                    next = _next;
                    _next = null;
                }

                if (next is null)
                {
                    break;
                }

                // Take over inside this very read call: no gap, no silence, no new device.
                _current = next;
                Advanced?.Invoke(this, EventArgs.Empty);
            }

            return total;
        }
    }
}
