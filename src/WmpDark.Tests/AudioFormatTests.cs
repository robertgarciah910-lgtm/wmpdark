using System;
using System.IO;
using System.Text;
using WmpDark.Metadata;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// The technical line the status bar shows: container, codec, bit depth, sample rate,
    /// channels and bitrate. Every WAV here is written by the test itself, so the header says
    /// exactly what the reader is expected to report back, and a fact the file does not carry
    /// has to be left out instead of printed as zero.
    /// </summary>
    public class AudioFormatTests
    {
        [Theory]
        [InlineData(44100, 16, 2, "WAV | PCM | 16-bit | 44.1 kHz | Stereo")]
        [InlineData(96000, 24, 2, "WAV | PCM | 24-bit | 96 kHz | Stereo")]
        [InlineData(8000, 16, 1, "WAV | PCM | 16-bit | 8 kHz | Mono")]
        public void DescribesTheHeaderItWasGiven(int rate, int bits, int channels, string expected)
        {
            string folder = TempFolder();

            try
            {
                string path = WriteWave(folder, "probe.wav", rate, bits, channels);
                AudioFormat? format = AudioFormat.TryRead(path);

                Assert.NotNull(format);
                Assert.Equal("WAV", format!.Container);
                Assert.Contains("PCM", format.Codec);
                Assert.Equal(bits, format.BitsPerSample);
                Assert.Equal(rate, format.SampleRate);
                Assert.Equal(channels, format.Channels);
                Assert.StartsWith(expected + " | ", format.Describe());
                Assert.InRange(format.BitrateKbps, rate * bits * channels / 1000 - 2,
                    rate * bits * channels / 1000 + 2);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void LeavesOutFactsTheFileHasNot()
        {
            // An MP3 carries no bit depth; a 0-bit reading would be worse than no reading.
            var mp3 = new AudioFormat
            {
                Container = "MP3",
                Codec = "MPEG-1 Layer 3",
                SampleRate = 44100,
                Channels = 2,
                BitrateKbps = 320
            };

            Assert.Equal("MP3 | MPEG-1 Layer 3 | 44.1 kHz | Stereo | 320 kbps", mp3.Describe());
        }

        [Fact]
        public void DoesNotRepeatTheCodecAsTheContainer()
        {
            var flac = new AudioFormat
            {
                Container = "FLAC",
                Codec = "FLAC",
                BitsPerSample = 24,
                SampleRate = 96000,
                Channels = 2,
                BitrateKbps = 2850
            };

            Assert.Equal("FLAC | 24-bit | 96 kHz | Stereo | 2850 kbps", flac.Describe());
        }

        [Fact]
        public void WaveHeaderReaderCountsBytesPerSecond()
        {
            string folder = TempFolder();

            try
            {
                string path = WriteWave(folder, "mono.wav", 8000, 16, 1);
                AudioFormat? header = AudioFormat.TryReadWaveHeader(path);

                Assert.NotNull(header);
                Assert.Equal(128, header!.BitrateKbps);   // 8000 × 16 × 1
                Assert.Equal("8 kHz", AudioFormat.DescribeRate(8000));
                Assert.Equal("44.1 kHz", AudioFormat.DescribeRate(44100));
                Assert.Equal("5.1", AudioFormat.DescribeChannels(6));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void ColumnTextsAreTheStatusBarWords()
        {
            // The library's Sample rate / Bits / Channels columns print the same text as the
            // status bar, so one track reads the same in both places.
            Assert.Equal("96 kHz", AudioFormat.DescribeRate(96000));
            Assert.Equal("48 kHz", AudioFormat.DescribeRate(48000));
            Assert.Equal("24-bit", AudioFormat.DescribeBits(24));
            Assert.Equal("16-bit", AudioFormat.DescribeBits(16));
            Assert.Equal("Stereo", AudioFormat.DescribeChannels(2));
            Assert.Equal("Mono", AudioFormat.DescribeChannels(1));
        }

        [Fact]
        public void MissingFileGivesNothing()
        {
            Assert.Null(AudioFormat.TryRead(Path.Combine(Path.GetTempPath(), "wmpdark-no-such-file.wav")));
            Assert.Null(AudioFormat.TryRead(null));
        }

        private static string TempFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "WmpDark-audio-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static string WriteWave(string folder, string name, int rate, int bits, int channels)
        {
            string path = Path.Combine(folder, name);
            int blockAlign = channels * bits / 8;
            int frames = Math.Max(rate / 2, 1);
            int dataSize = frames * blockAlign;

            using var stream = File.Create(path);
            using var writer = new BinaryWriter(stream);

            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * blockAlign);
            writer.Write((short)blockAlign);
            writer.Write((short)bits);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);
            writer.Write(new byte[dataSize]);

            return path;
        }
    }
}
