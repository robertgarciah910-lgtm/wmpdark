using System.Windows;
using System.Windows.Input;
using Xunit;

namespace WmpDark.Tests
{
    public class FullscreenTests
    {
        // ---- key routing: Escape and F11 while fullscreen ----

        [Fact]
        public void EscapeInFullscreenInsideDrillDownExitsFullscreen()
        {
            Assert.Equal(
                FullscreenKeyAction.ExitFullscreen,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.None, fullscreen: true, libraryVisible: true, drilled: true));
        }

        [Fact]
        public void EscapeInFullscreenAtLibraryRootExitsFullscreen()
        {
            Assert.Equal(
                FullscreenKeyAction.ExitFullscreen,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.None, fullscreen: true, libraryVisible: true, drilled: false));
        }

        [Fact]
        public void EscapeInFullscreenOutsideTheLibraryExitsFullscreen()
        {
            Assert.Equal(
                FullscreenKeyAction.ExitFullscreen,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.None, fullscreen: true, libraryVisible: false, drilled: false));
        }

        [Fact]
        public void EscapeOutsideFullscreenInsideDrillDownGoesBack()
        {
            Assert.Equal(
                FullscreenKeyAction.GoBack,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.None, fullscreen: false, libraryVisible: true, drilled: true));
        }

        [Fact]
        public void EscapeOutsideFullscreenAtRootDoesNothing()
        {
            Assert.Equal(
                FullscreenKeyAction.None,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.None, fullscreen: false, libraryVisible: true, drilled: false));
        }

        [Fact]
        public void F11TogglesFullscreenInBothDirections()
        {
            Assert.Equal(
                FullscreenKeyAction.ToggleFullscreen,
                FullscreenRules.Resolve(Key.F11, ModifierKeys.None, fullscreen: false, libraryVisible: true, drilled: true));
            Assert.Equal(
                FullscreenKeyAction.ToggleFullscreen,
                FullscreenRules.Resolve(Key.F11, ModifierKeys.None, fullscreen: true, libraryVisible: true, drilled: true));
            Assert.Equal(
                FullscreenKeyAction.ToggleFullscreen,
                FullscreenRules.Resolve(Key.F11, ModifierKeys.None, fullscreen: true, libraryVisible: false, drilled: false));
        }

        [Fact]
        public void ModifiedF11OrEscapeIsNotAFullscreenShortcut()
        {
            Assert.Equal(
                FullscreenKeyAction.None,
                FullscreenRules.Resolve(Key.F11, ModifierKeys.Alt, fullscreen: false, libraryVisible: true, drilled: false));
            Assert.Equal(
                FullscreenKeyAction.None,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.Shift, fullscreen: true, libraryVisible: true, drilled: true));
            Assert.Equal(
                FullscreenKeyAction.None,
                FullscreenRules.Resolve(Key.Escape, ModifierKeys.Control, fullscreen: true, libraryVisible: true, drilled: true));
        }

        [Fact]
        public void AltLeftStillGoesBackInTheLibrary()
        {
            Assert.Equal(
                FullscreenKeyAction.GoBack,
                FullscreenRules.Resolve(Key.Left, ModifierKeys.Alt, fullscreen: false, libraryVisible: true, drilled: false));
            Assert.Equal(
                FullscreenKeyAction.GoBack,
                FullscreenRules.Resolve(Key.Left, ModifierKeys.Alt, fullscreen: true, libraryVisible: true, drilled: true));
            Assert.Equal(
                FullscreenKeyAction.None,
                FullscreenRules.Resolve(Key.Left, ModifierKeys.Alt, fullscreen: false, libraryVisible: false, drilled: false));
        }

        // ---- layout: fullscreen must not leave fixed rows or the playlist column behind ----

        private static ChromeMetrics NormalMetrics() => new ChromeMetrics(
            TitleRow: new GridLength(38),
            ToolbarRow: new GridLength(46),
            TransportRow: GridLength.Auto,
            StatusRow: new GridLength(24),
            PlaylistColumn: new GridLength(332));

        [Fact]
        public void FullscreenZeroesEveryFixedChromeRowAndThePlaylistColumn()
        {
            ChromeMetrics fullscreen = NormalMetrics().For(fullscreen: true);

            Assert.True(fullscreen.TitleRow.IsAbsolute && fullscreen.TitleRow.Value == 0);
            Assert.True(fullscreen.ToolbarRow.IsAbsolute && fullscreen.ToolbarRow.Value == 0);
            Assert.True(fullscreen.TransportRow.IsAbsolute && fullscreen.TransportRow.Value == 0);
            Assert.True(fullscreen.StatusRow.IsAbsolute && fullscreen.StatusRow.Value == 0);
            Assert.True(fullscreen.PlaylistColumn.IsAbsolute && fullscreen.PlaylistColumn.Value == 0);
        }

        [Fact]
        public void NormalModeKeepsTheChromeMetricsCapturedFromTheWindow()
        {
            ChromeMetrics normal = NormalMetrics();
            ChromeMetrics current = normal.For(fullscreen: false);

            Assert.Equal(normal, current);
            Assert.Equal(38, current.TitleRow.Value);
            Assert.Equal(46, current.ToolbarRow.Value);
            Assert.Equal(GridLength.Auto, current.TransportRow);
            Assert.Equal(24, current.StatusRow.Value);
            Assert.Equal(332, current.PlaylistColumn.Value);
        }

        [Fact]
        public void LeavingFullscreenRestoresTheNormalChromeMetrics()
        {
            ChromeMetrics normal = NormalMetrics();

            ChromeMetrics duringFullscreen = normal.For(fullscreen: true);
            ChromeMetrics afterExit = normal.For(fullscreen: false);

            Assert.NotEqual(normal, duringFullscreen);
            Assert.Equal(normal, afterExit);
        }
    }
}
