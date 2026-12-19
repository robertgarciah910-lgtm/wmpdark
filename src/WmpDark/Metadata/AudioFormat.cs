using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace WmpDark.Metadata
{
    /// <summary>
    /// The technical facts a player shows about a file — container, codec, bit depth, sample
    /// rate, channel layout and bitrate — read from the file itself. TagLib# is already the
    /// app's reader, so it does the work; a plain RIFF/WAVE header reader covers a WAV whose
    /// tag block it refuses. A fact the file does not carry is left out instead of guessed:
    /// an MP3 has no bit depth, and printing "0-bit" would be a lie.
    /// </summary>
    public sealed class AudioFormat
    {
        /// <summary>File type as Explorer names it: WAV, FLAC, MP3, M4A…</summary>
        public string Container { get; init; } = string.Empty;

        /// <summary>Encoding inside the container: PCM, FLAC, MPEG-1 Layer 3, Vorbis…</summary>
        public string Codec { get; init; } = string.Empty;

        public int BitsPerSample { get; init; }

        public int SampleRate { get; init; }

        public int Channels { get; init; }

        public int BitrateKbps { get; init; }

        /// <summary>
        /// The status-bar line: "FLAC | PCM | 24-bit | 96 kHz | Stereo | 2850 kbps", with the
        /// facts the file does not carry left out rather than shown as zero.
        /// </summary>
        public string Describe()
        {
            var parts = new List<string>(6);

            if (Container.Length > 0)
            {
                parts.Add(Container);
            }

            // A FLAC file's codec is FLAC: repeating it would only take room from the line.
            if (Codec.Length > 0 && !string.Equals(Codec, Container, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(Codec);
            }

            if (BitsPerSample > 0)
            {
                parts.Add(DescribeBits(BitsPerSample));
            }

            if (SampleRate > 0)
            {
                parts.Add(DescribeRate(SampleRate));
            }

            if (Channels > 0)
            {
                parts.Add(DescribeChannels(Channels));
            }

            if (BitrateKbps > 0)
            {
                parts.Add(BitrateKbps.ToString(CultureInfo.InvariantCulture) + " kbps");
            }

            return string.Join(" | ", parts);
        }

        /// <summary>Reads one file; null when there is no such file, and container-only when nothing else is known.</summary>
        public static AudioFormat? TryRead(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return null;
            }

            string container = ContainerName(path);

            try
            {
                using (TagLib.File file = TagLib.File.Create(path))
                {
                    TagLib.Properties properties = file.Properties;
                    string codec = AudioCodec(properties);
                    int bits = properties.BitsPerSample;
                    int rate = properties.AudioSampleRate;
                    int channels = properties.AudioChannels;
                    int kbps = properties.AudioBitrate;

                    // TagLib does not compute a bitrate for uncompressed WAV: the size over
                    // the length is the honest answer there, and it is what a collector reads.
                    if (kbps <= 0 && properties.Duration.TotalSeconds > 0.25)
                    {
                        kbps = (int)Math.Round(
                            new FileInfo(path).Length * 8 / properties.Duration.TotalSeconds / 1000.0,
                            MidpointRounding.AwayFromZero);
                    }

                    if (rate > 0 || channels > 0 || bits > 0 || codec.Length > 0 || kbps > 0)
                    {
                        return new AudioFormat
                        {
                            Container = container,
                            Codec = codec,
                            BitsPerSample = bits,
                            SampleRate = rate,
                            Channels = channels,
                            BitrateKbps = kbps
                        };
                    }
                }
            }
            catch (Exception)
            {
                // TagLib does not open every container the app can play; the WAV reader runs next.
            }

            return TryReadWaveHeader(path) ?? new AudioFormat { Container = container };
        }

        /// <summary>
        /// A RIFF/WAVE header read directly, with no tag library in the way. Used as the
        /// fallback above and by the diagnostics that check the reader against a known file.
        /// </summary>
        internal static AudioFormat? TryReadWaveHeader(string path)
        {
            if (!string.Equals(System.IO.Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                using FileStream stream = File.OpenRead(path);
                using var reader = new BinaryReader(stream);

                if (new string(reader.ReadChars(4)) != "RIFF")
                {
                    return null;
                }

                reader.ReadInt32();

                if (new string(reader.ReadChars(4)) != "WAVE")
                {
                    return null;
                }

                while (stream.Position + 8 <= stream.Length)
                {
                    string chunk = new string(reader.ReadChars(4));
                    int size = reader.ReadInt32();

                    if (size < 0)
                    {
                        return null;
                    }

                    if (chunk == "fmt " && size >= 16)
                    {
                        int tag = reader.ReadUInt16();
                        int channels = reader.ReadUInt16();
                        int rate = reader.ReadInt32();
                        reader.ReadInt32();   // byte rate
                        reader.ReadUInt16();  // block align
                        int bits = reader.ReadUInt16();

                        return new AudioFormat
                        {
                            Container = "WAV",
                            Codec = tag switch
                            {
                                1 => "PCM",
                                3 => "PCM float",
                                0xFFFE => "PCM",
                                _ => "0x" + tag.ToString("X4", CultureInfo.InvariantCulture)
                            },
                            BitsPerSample = bits,
                            SampleRate = rate,
                            Channels = channels,
                            BitrateKbps = (int)Math.Round(
                                rate * (double)bits * channels / 1000.0, MidpointRounding.AwayFromZero)
                        };
                    }

                    // Chunks are word aligned: an odd size has a pad byte after it.
                    stream.Seek(size + (size & 1), SeekOrigin.Current);
                }
            }
            catch (Exception)
            {
                // A truncated or unreadable WAV is described by its container and nothing more.
            }

            return null;
        }

        /// <summary>24 → "24-bit": the library column and the status bar print the same words.</summary>
        internal static string DescribeBits(int bits) =>
            bits.ToString(CultureInfo.InvariantCulture) + "-bit";

        /// <summary>44100 → "44.1 kHz"; 96000 → "96 kHz"; 22050 → "22.05 kHz".</summary>
        internal static string DescribeRate(int rate) => rate % 1000 == 0
            ? (rate / 1000).ToString(CultureInfo.InvariantCulture) + " kHz"
            : (rate / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " kHz";

        /// <summary>1 → Mono, 2 → Stereo, 6 → 5.1, anything else by count.</summary>
        internal static string DescribeChannels(int channels) => channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            6 => "5.1",
            8 => "7.1",
            _ => channels.ToString(CultureInfo.InvariantCulture) + " channels"
        };

        private static string AudioCodec(TagLib.Properties properties)
        {
            foreach (TagLib.ICodec codec in properties.Codecs)
            {
                if ((codec.MediaTypes & TagLib.MediaTypes.Audio) == 0 ||
                    string.IsNullOrWhiteSpace(codec.Description))
                {
                    continue;
                }

                // "MPEG Version 1 Audio, Layer 3" is an essay; "MPEG-1 Layer 3" is the name,
                // and TagLib's "PCM Audio" is the PCM line every player prints.
                string name = codec.Description
                    .Replace("MPEG Version ", "MPEG-", StringComparison.Ordinal)
                    .Replace(" Audio,", string.Empty, StringComparison.Ordinal)
                    .Trim();

                return name == "PCM Audio" ? "PCM" : name;
            }

            return string.Empty;
        }

        private static string ContainerName(string path)
        {
            string extension = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

            return extension switch
            {
                "WAVE" => "WAV",
                "AIF" or "AIFC" => "AIFF",
                _ => extension
            };
        }
    }
}
