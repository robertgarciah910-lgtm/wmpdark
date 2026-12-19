using System.Text;

// Writes the fixture the local A/B check measures against, so the scores no longer
// depend on ffmpeg or on whatever audio file happens to be in the owner's Downloads.
//
//   AbFixture <folder>
//
// writes a.wav (120 s), b20.wav (a from second 20), c45.wav (a from second 45) and
// d.wav (a different signal). b20/c45 are sample slices of a, not re-encodes.
//
// The signal is deliberately NOT stationary: every 2 seconds it changes pitch set,
// tremolo rate, level and noise floor, and each section opens with a percussive
// attack. A tone or steady noise would compare high even without alignment, and the
// offset check would stop proving anything.
internal static class Program
{
    private const int Rate = 44100;
    private const int Seconds = 120;
    private const int SectionSeconds = 2;
    private const double TwoPi = Math.PI * 2;

    private static readonly double[] Notes =
    {
        130.81, 146.83, 164.81, 174.61, 196.00, 220.00, 246.94,
        261.63, 293.66, 329.63, 349.23, 392.00, 440.00, 493.88,
        523.25, 587.33, 659.25, 698.46, 783.99, 880.00
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        if (args.Length < 1)
        {
            Console.WriteLine("usage: AbFixture <folder>");
            return 2;
        }

        string folder = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(folder);

        short[] a = Build(0x5EED1A2BUL, 0);
        short[] d = Build(0x0BADF00DUL, 7);

        int start20 = Rate * 20;
        int start45 = Rate * 45;

        Write(Path.Combine(folder, "a.wav"), a, 0, a.Length);
        Write(Path.Combine(folder, "b20.wav"), a, start20, a.Length - start20);
        Write(Path.Combine(folder, "c45.wav"), a, start45, a.Length - start45);
        Write(Path.Combine(folder, "d.wav"), d, 0, d.Length);
        return 0;
    }

    private static short[] Build(ulong seed, int transpose)
    {
        var rng = new Lcg(seed);
        int total = Rate * Seconds;
        int sectionLength = Rate * SectionSeconds;
        var samples = new short[total];
        double shift = Math.Pow(2, transpose / 12.0);

        for (int start = 0; start < total; start += sectionLength)
        {
            int length = Math.Min(sectionLength, total - start);

            const int Voices = 4;
            var freq = new double[Voices];
            var amp = new double[Voices];
            var amRate = new double[Voices];
            var amPhase = new double[Voices];
            var phase = new double[Voices];

            for (int voice = 0; voice < Voices; voice++)
            {
                freq[voice] = Notes[rng.Int(Notes.Length)] * shift;
                amp[voice] = rng.Range(0.05, 0.13);
                amRate[voice] = rng.Range(0.4, 7.0);
                amPhase[voice] = rng.Range(0, TwoPi);
            }

            double gain = rng.Range(0.55, 1.0);
            double noiseLevel = rng.Range(0.010, 0.045);
            double kick = rng.Range(55, 150);
            double kickPhase = 0;

            for (int i = 0; i < length; i++)
            {
                double t = (double)i / Rate;
                double value = 0;

                for (int voice = 0; voice < Voices; voice++)
                {
                    double envelope =
                        0.72 + 0.28 * Math.Sin((TwoPi * amRate[voice] * t) + amPhase[voice]);
                    value += amp[voice] * envelope * Math.Sin(phase[voice]);

                    phase[voice] += TwoPi * freq[voice] / Rate;
                    if (phase[voice] > TwoPi)
                    {
                        phase[voice] -= TwoPi;
                    }
                }

                // Percussive attack at the start of every section: it gives the
                // fingerprint a time anchor, so a 20 s shift really is a 20 s shift.
                kickPhase += TwoPi * kick / Rate;
                if (kickPhase > TwoPi)
                {
                    kickPhase -= TwoPi;
                }

                value += 0.30 * Math.Exp(-t * 16) * Math.Sin(kickPhase);
                value += noiseLevel * rng.Range(-1, 1);
                value *= gain;
                value = Math.Tanh(value) * 0.85;

                samples[start + i] = (short)Math.Round(value * 32767);
            }
        }

        return samples;
    }

    private static void Write(string path, short[] data, int offset, int count)
    {
        int dataBytes = count * 2;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, false);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataBytes);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataBytes);

        for (int i = 0; i < count; i++)
        {
            writer.Write(data[offset + i]);
        }

        Console.WriteLine(
            Path.GetFileName(path) + "  " + (count / (double)Rate).ToString("0.0") +
            " s  " + (36 + dataBytes + 8) + " bytes");
    }

    /// <summary>
    /// A 64-bit LCG written out here instead of System.Random so the same seed gives
    /// the same samples on every machine and every runtime version.
    /// </summary>
    private sealed class Lcg
    {
        private ulong _state;

        public Lcg(ulong seed)
        {
            _state = seed | 1UL;
        }

        public uint Next()
        {
            _state = (_state * 6364136223846793005UL) + 1442695040888963407UL;
            return (uint)(_state >> 33);
        }

        public double Unit() => (Next() >> 8) / 16777216.0;

        public int Int(int max) => (int)(Next() % (uint)max);

        public double Range(double min, double max) => min + (Unit() * (max - min));
    }
}
