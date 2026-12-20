using System.Windows;
using System.Windows.Input;

namespace WmpDark
{
    /// <summary>What a key press means for fullscreen and the library drill-down.</summary>
    public enum FullscreenKeyAction
    {
        None,
        GoBack,
        ToggleFullscreen,
        ExitFullscreen
    }

    /// <summary>
    /// Pure key routing for fullscreen and drill-down navigation, kept out of the window so
    /// the precedence rules can be unit-tested without a message loop.
    /// </summary>
    public static class FullscreenRules
    {
        public static FullscreenKeyAction Resolve(
            Key key,
            ModifierKeys mods,
            bool fullscreen,
            bool libraryVisible,
            bool drilled)
        {
            if (mods == ModifierKeys.None && key == Key.F11)
            {
                return FullscreenKeyAction.ToggleFullscreen;
            }

            // While fullscreen the chrome is hidden, so Esc must always be a way out and
            // comes before the drill-down "go back" rule: otherwise an open album swallows
            // it and leaves the user with no visible control to leave.
            if (mods == ModifierKeys.None && key == Key.Escape && fullscreen)
            {
                return FullscreenKeyAction.ExitFullscreen;
            }

            // Alt+Left is the usual "up one level"; Escape leaves a drill-down too.
            if (libraryVisible
                && (mods == ModifierKeys.Alt && key == Key.Left
                    || mods == ModifierKeys.None && key == Key.Escape && drilled))
            {
                return FullscreenKeyAction.GoBack;
            }

            return FullscreenKeyAction.None;
        }
    }

    /// <summary>
    /// The grid metrics of the window chrome: title, toolbar, transport and status rows plus
    /// the playlist column beside the body. Fullscreen zeroes them so the body owns the
    /// whole window; leaving fullscreen puts the captured normal values back.
    /// </summary>
    public readonly record struct ChromeMetrics(
        GridLength TitleRow,
        GridLength ToolbarRow,
        GridLength TransportRow,
        GridLength StatusRow,
        GridLength PlaylistColumn)
    {
        public ChromeMetrics For(bool fullscreen) => fullscreen
            ? new ChromeMetrics(
                new GridLength(0),
                new GridLength(0),
                new GridLength(0),
                new GridLength(0),
                new GridLength(0))
            : this;
    }
}
