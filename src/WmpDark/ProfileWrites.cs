using System;

namespace WmpDark
{
    /// <summary>
    /// A diagnostic run reads the owner's profile but never writes it. Running
    /// <c>--toolstest</c>, <c>--a6check</c>, <c>--langtest</c> or any other switch that ends
    /// by itself used to open panels that index the library and close the window, which
    /// rewrote <c>library.json</c> and <c>settings.json</c>. Both stores ask this class
    /// first, so a diagnostic leaves the two files exactly as it found them.
    ///
    /// The normal player is unaffected: <see cref="App.DiagnosticMode"/> is false when no
    /// diagnostic switch is on the command line.
    /// </summary>
    internal static class ProfileWrites
    {
        /// <summary>Number of writes this guard stopped, for the A6 report.</summary>
        public static int Prevented { get; private set; }

        private static int _scratchWrites;

        /// <summary>True when the process must not touch the owner's profile files.</summary>
        public static bool Suppressed => App.DiagnosticMode && _scratchWrites == 0;

        /// <summary>
        /// Called by a store before it writes. Returns true when the write must be skipped,
        /// and counts it so the check can show the guard was on the real path.
        /// </summary>
        public static bool Refuse()
        {
            if (!Suppressed)
            {
                return false;
            }

            Prevented++;
            return true;
        }

        /// <summary>
        /// A diagnostic that points <c>WMPDARK_PROFILE</c> at a throwaway folder may write
        /// that folder: it is the only way to show a setting round-trips through
        /// settings.json. Without the override this returns a no-op and the guard stays on,
        /// so the owner's profile is still never written.
        /// </summary>
        public static IDisposable ScratchProfileWrites()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ProfilePaths.OverrideVariable)))
            {
                return new Noop();
            }

            _scratchWrites++;
            return new ScratchScope();
        }

        private sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }

        private sealed class ScratchScope : IDisposable
        {
            public void Dispose()
            {
                if (_scratchWrites > 0)
                {
                    _scratchWrites--;
                }
            }
        }
    }
}
