namespace WmpDark.Metadata
{
    /// <summary>
    /// The A/B scores measured once on the deterministic fixture that
    /// <c>tools/AbFixture</c> writes (a.wav 120 s, b20.wav from second 20, c45.wav from
    /// second 45, d.wav another signal). They are asserted with ±0.005 instead of a wide
    /// band, so a change in the engine, the threshold or the fixture fails the check.
    /// </summary>
    internal static class AbGolden
    {
        public const double Tolerance = 0.005;

        public const double SameSimilarity = 1.000;

        public const double Trim20Similarity = 0.729;

        public const double Trim20Offset = 20.5;

        public const double Trim45Similarity = 0.675;

        public const double Trim45Offset = 45.9;

        public const double DifferentSimilarity = 0.002;
    }
}
