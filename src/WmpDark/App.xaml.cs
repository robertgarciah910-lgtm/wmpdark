using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace WmpDark
{
    /// <summary>Which library wall a <c>--reel</c> recording pans over.</summary>
    public enum ReelMode
    {
        Albums,
        Artists,
        Songs
    }

    public partial class App : Application
    {
        /// <summary>
        /// When set (via <c>--selftest &lt;file&gt;</c>) the app starts normally, writes one
        /// diagnostics line to this path and exits. Used to verify that the Windows
        /// Media Player engine can be hosted on this machine.
        /// </summary>
        public static string? SelfTestPath { get; private set; }

        /// <summary>Optional media file the self-test plays to prove the engine works.</summary>
        public static string? SelfTestMedia { get; private set; }

        /// <summary>
        /// When set (via <c>--probe &lt;file&gt;</c>) the app inspects the WMP media library,
        /// writes a capability report and exits.
        /// </summary>
        public static string? ProbePath { get; private set; }

        /// <summary>
        /// When set (via <c>--library &lt;file&gt;</c>) the app indexes the default music folder,
        /// writes a report and exits.
        /// </summary>
        public static string? LibraryReportPath { get; private set; }

        /// <summary>
        /// When set (via <c>--library-ui &lt;file&gt;</c>) the app opens the Library view, indexes
        /// the default music folder through the real UI path, reports and exits.
        /// </summary>
        public static string? LibraryUiReportPath { get; private set; }

        /// <summary>
        /// When set (via <c>--library-rebuild &lt;file&gt;</c>) the same as <c>--library-ui</c>, but
        /// the index is thrown away first and every file re-read, exercising Rebuild library.
        /// </summary>
        public static string? LibraryRebuildPath { get; private set; }

        /// <summary>
        /// <c>--reel &lt;file.mp4&gt;</c> records the Albums view scrolling from its first row to
        /// its last in a portrait 1440x2560 frame, then exits.
        /// </summary>
        public static string? ReelPath { get; private set; }

        /// <summary><c>--reel-seconds &lt;n&gt;</c> fixes the reel's length instead of pacing it.</summary>
        public static int ReelSeconds { get; private set; }

        /// <summary><c>--reel-audio &lt;file&gt;</c> lays this track under the reel.</summary>
        public static string? ReelAudioPath { get; private set; }

        /// <summary><c>--reel-fps &lt;n&gt;</c> frame rate for the reel, 60 by default.</summary>
        public static int ReelFps { get; private set; } = 60;

        /// <summary>
        /// <c>--reel-view &lt;albums|artists|songs&gt;</c> picks which library wall the reel
        /// pans over. Albums when the switch is not given.
        /// </summary>
        public static ReelMode ReelView { get; private set; } = ReelMode.Albums;

        /// <summary><c>--metadata &lt;report&gt;</c> runs a provider search and exits.</summary>
        public static string? MetadataReportPath { get; private set; }

        /// <summary>
        /// <c>--abtest &lt;report&gt;</c> compares a file with itself, with its 20 s and 45 s
        /// trimmed copies and with a different track, then exits with 0 only if all pass.
        /// </summary>
        public static string? AbTestPath { get; private set; }

        /// <summary>
        /// <c>--abui &lt;report&gt;</c> builds the review window, loads the fixture into both
        /// selectors, runs the Compare handler and asserts the line it shows, then exits.
        /// </summary>
        public static string? AbUiPath { get; private set; }

        /// <summary><c>--png &lt;file&gt;</c> saves the review window as evidence for <c>--abui</c>.</summary>
        public static string? AbUiPngPath { get; private set; }

        /// <summary>
        /// <c>--facetui &lt;report&gt;</c> builds the review window with two deterministic
        /// candidates (no network), asserts the label and facet lines it shows, renders it to
        /// a PNG and exits with 0 only when every check passes.
        /// </summary>
        public static string? FacetUiPath { get; private set; }

        /// <summary>
        /// <c>--modetest &lt;report&gt;</c> proves the metadata mode gate: off sends nothing,
        /// each mode grants its own sources, and the choice survives a reload.
        /// </summary>
        public static string? ModeCheckPath { get; private set; }

        /// <summary>
        /// <c>--resolvertest &lt;report&gt;</c> replays the 16 fallback rows through the online
        /// resolver, asserts 12/16 + 4/16 + 0/16, and exits with 0 only if every check passes.
        /// </summary>
        public static string? ResolveCheckPath { get; private set; }

        /// <summary>
        /// <c>--net-host &lt;host[:port]&gt;</c> points every metadata request at that host, so a
        /// check can prove a dead source makes the run fail instead of passing quietly.
        /// </summary>
        public static string? ResolveNetHost { get; private set; }

        /// <summary>
        /// <c>--barcodetest &lt;report&gt;</c> proves the bar code lookup: normalisation, the
        /// neighbouring GTIN length, the refusal before any request, off mode, and the
        /// recorded MusicBrainz answer with its tracklist.
        /// </summary>
        public static string? BarcodeCheckPath { get; private set; }

        /// <summary>
        /// <c>--barcodelookup &lt;report&gt; --barcode &lt;digits&gt; [--png &lt;file&gt;]</c> drives
        /// the real review window: it types the code, runs the button's own method, waits for
        /// the cover and renders the window, so the feature is seen and not only asserted.
        /// </summary>
        public static string? BarcodeLookupPath { get; private set; }

        /// <summary>The digits <c>--barcodelookup</c> types into the field.</summary>
        public static string BarcodeInput { get; private set; } = string.Empty;

        /// <summary><c>--rows &lt;n&gt;</c> replays only the first n rows (the dead-host negative).</summary>
        public static int ResolveRows { get; private set; }

        /// <summary>
        /// <c>--modeltest &lt;report&gt;</c> proves the optional model (F6) and the local album
        /// mark (F7): pinned bytes only, no partial file, no request without the owner asking,
        /// and no catalogue proposal for a marked album.
        /// </summary>
        public static string? ModelCheckPath { get; private set; }

        /// <summary>
        /// <c>--modeltest-ignore-hash</c> disables the hash check on purpose. Only the gate
        /// passes it, to prove that without the hash the check fails.
        /// </summary>
        public static bool ModelCheckIgnoreHash { get; private set; }

        /// <summary>
        /// <c>--a6check &lt;report&gt;</c> verifies the bundled fpcalc, the facet table, the
        /// local A/B comparison and the external resolver, then exits.
        /// </summary>
        public static string? IntegrationCheckPath { get; private set; }

        /// <summary>The 16 fallback rows the resolver check replays (<c>--fixture</c>).</summary>
        public static string? IntegrationFixture { get; private set; }

        /// <summary>Audio for <c>--a6check</c>: the reference WAV, its 20 s and 45 s
        /// trimmed copies, and a different track.</summary>
        public static string? AudioSamePath { get; private set; }

        public static string? AudioTrim20Path { get; private set; }

        public static string? AudioTrim45Path { get; private set; }

        public static string? AudioDifferentPath { get; private set; }

        public static string? MetadataTitle { get; private set; }

        public static string? MetadataArtist { get; private set; }

        public static string? MetadataAlbum { get; private set; }

        /// <summary><c>--tagtest &lt;report&gt; --file &lt;path&gt;</c> writes and re-reads tags on a throwaway copy.</summary>
        public static string? TagTestReportPath { get; private set; }

        public static string? TagTestFile { get; private set; }

        public static string? TagTestCover { get; private set; }

        /// <summary><c>--toolstest &lt;report&gt;</c> constructs the Tools window and exits.</summary>
        public static string? ToolsTestPath { get; private set; }

        /// <summary><c>--about &lt;report&gt;</c> writes the About facts and exits.</summary>
        public static string? AboutPath { get; private set; }

        /// <summary><c>--png &lt;file&gt;</c> with <c>--about</c> renders the About window.</summary>
        public static string? AboutPngPath { get; private set; }

        /// <summary>
        /// <c>--hiratestest &lt;report&gt;</c> plays generated WAVs through the hi-res path,
        /// records the negotiated output format and exits.
        /// </summary>
        public static string? HiResTestPath { get; private set; }

        /// <summary>
        /// <c>--fmtest &lt;report&gt; --fm-in &lt;wav&gt; --fm-ref &lt;wav&gt;</c> checks the FM KPAS
        /// toolbar button and the C# port against a reference rendered by the JS processor.
        /// </summary>
        public static string? FmTestPath { get; private set; }

        /// <summary>Input WAV for <c>--fmtest</c>.</summary>
        public static string? FmTestInput { get; private set; }

        /// <summary>Reference output WAV for <c>--fmtest</c>.</summary>
        public static string? FmTestReference { get; private set; }

        /// <summary>Self-contained AM Radio diagnostic report path.</summary>
        public static string? AmTestPath { get; private set; }

        /// <summary>
        /// <c>--nowplayingtest &lt;report&gt;</c> checks that the library table on the left marks
        /// the track selected in the playlist pane on the right, follows the selection and the
        /// palette, renders a PNG next to the report and exits with 0 only when every check passes.
        /// </summary>
        public static string? NowPlayingTestPath { get; private set; }

        /// <summary>
        /// <c>--fullscreentest &lt;report&gt;</c> reproduces the beta.13 fullscreen bug inside an
        /// album drill-down, checks that the chrome collapses, the library fills the monitor,
        /// the exit affordance stays visible and Esc leaves fullscreen first, writes a PNG
        /// next to the report and exits 0 only when every check passes.
        /// </summary>
        public static string? FullscreenTestPath { get; private set; }

        /// <summary>
        /// <c>--hosttest &lt;report&gt;</c> opens one generated WAV through each audio host
        /// (WASAPI, DirectSound, MME) and exits with 1 if the chosen host did not take it.
        /// </summary>
        public static string? HostTestPath { get; private set; }

        /// <summary>
        /// <c>--cfatest &lt;report&gt;</c> proves a file can be created in the library's folder,
        /// the operation Windows' controlled folder access blocks, and exits with 1 when not.
        /// </summary>
        public static string? CfaTestPath { get; private set; }

        /// <summary><c>--cfa-folder &lt;path&gt;</c> probes this folder instead of the library's.</summary>
        public static string? CfaFolder { get; private set; }

        /// <summary>
        /// <c>--devicetest &lt;report&gt;</c> opens the Rip, Burn and Sync sections through the
        /// sidebar and checks that each one really puts its panel on screen, then exits with 1
        /// when any of them stays hidden.
        /// </summary>
        public static string? DeviceTestPath { get; private set; }

        /// <summary>
        /// <c>--volumetest &lt;report&gt;</c> checks that the transport's volume slider and
        /// mute reach the samples, on the hi-res path and on the normal chain.
        /// </summary>
        public static string? VolumeTestPath { get; private set; }

        /// <summary>
        /// <c>--transporttest &lt;report&gt;</c> plays a generated WAV through the real UI
        /// handlers and checks that pause holds, resume continues and stop ends it.
        /// </summary>
        public static string? TransportTestPath { get; private set; }

        /// <summary>
        /// <c>--playbacktrace &lt;report&gt;</c> follows the library double-click path (an album
        /// queue with gapless hand-offs) through the real Play/Pause and Stop handlers and
        /// writes what the transport and the device actually did.
        /// </summary>
        public static string? PlaybackTracePath { get; private set; }

        /// <summary><c>--theme &lt;name&gt;</c> runs this session in one palette without saving it.</summary>
        public static string? ThemeOverride { get; private set; }

        /// <summary><c>--lang &lt;code&gt;</c> runs this session in one language without saving it.</summary>
        public static string? LanguageOverride { get; private set; }

        /// <summary><c>--langtest &lt;report&gt;</c> switches the Tools window through every language and exits.</summary>
        public static string? LanguageTestPath { get; private set; }

        /// <summary>
        /// <c>--rowmenu &lt;report&gt;</c> opens the album row context menus the way a
        /// right-click does, records any exception the popup raises, and exits.
        /// </summary>
        public static string? RowMenuReportPath { get; private set; }

        /// <summary>
        /// <c>--windowshot &lt;png&gt;</c> renders the whole window to a PNG and exits, so a
        /// layout that clips text can be looked at without a live session.
        /// </summary>
        public static string? WindowShotPath { get; private set; }

        /// <summary><c>--searchtext &lt;text&gt;</c> puts text in the library search box for <c>--windowshot</c>.</summary>
        public static string? WindowShotSearch { get; private set; }

        /// <summary>
        /// <c>--layouttest &lt;report&gt;</c> maximizes the real window and checks that the transport
        /// and the <b>Playing / Engine</b> status line stay inside the monitor work area, clear of
        /// the taskbar, then exits.
        /// </summary>
        public static string? LayoutTestPath { get; private set; }

        /// <summary>
        /// <c>--audiotest &lt;report&gt;</c> plays generated WAVs through the real transport and
        /// checks that the status bar names each file's container, codec, bit depth, sample
        /// rate, channels and bitrate, then exits.
        /// </summary>
        public static string? AudioTestPath { get; private set; }

        /// <summary>
        /// <c>--queuemenu &lt;report&gt;</c> opens the playlist pane's context menu the way a
        /// right-click does, exercises its items, and exits.
        /// </summary>
        public static string? QueueMenuReportPath { get; private set; }

        /// <summary>
        /// <c>--queuecheck &lt;report&gt;</c> plays a track, queues the next one with
        /// <b>Play next</b> through the row menu, follows the boundary into it and exits.
        /// </summary>
        public static string? QueueCheckPath { get; private set; }

        /// <summary>
        /// <c>--separatetest &lt;report&gt; --separate-file &lt;audio&gt;</c> runs the AI vocal
        /// separator on one file, checks the stems it produced and exits.
        /// </summary>
        public static string? SeparateTestPath { get; private set; }

        /// <summary>The input file for <c>--separatetest</c>.</summary>
        public static string? SeparateFile { get; private set; }

        /// <summary><c>--tagdump &lt;report&gt; --roots "a;b"</c> dumps every file's tag fields and exits.</summary>
        public static string? TagDumpPath { get; private set; }

        /// <summary><c>--albumreport &lt;report&gt; --roots "a;b"</c> compares old and new album keys.</summary>
        public static string? AlbumReportPath { get; private set; }

        /// <summary>Semicolon-separated folders for <c>--tagdump</c> and <c>--albumreport</c>.</summary>
        public static string? DiagnosticRoots { get; private set; }

        /// <summary>
        /// <c>--albumaudit &lt;report&gt;</c> checks every cached album against MusicBrainz and
        /// iTunes and writes what it found, then exits. Uses <c>--roots</c> and <c>--limit</c>.
        /// </summary>
        public static string? AlbumAuditReportPath { get; private set; }

        /// <summary><c>--limit &lt;n&gt;</c> caps how many albums a diagnostic looks at.</summary>
        public static int DiagnosticLimit { get; private set; }

        /// <summary>Accepts the English view names and the Spanish ones the UI uses.</summary>
        private static ReelMode ParseReelView(string value)
        {
            switch (value.Trim().ToLowerInvariant())
            {
                case "artists":
                case "artist":
                case "artistas":
                case "artista":
                    return ReelMode.Artists;

                case "songs":
                case "song":
                case "tracks":
                case "temas":
                case "tema":
                case "canciones":
                    return ReelMode.Songs;

                default:
                    return ReelMode.Albums;
            }
        }

        /// <summary>
        /// True when this process was started to run a diagnostic that exits by itself.
        /// Such a run reads the owner's profile but must never write library.json or
        /// settings.json, so both stores ask <see cref="ProfileWrites"/> before saving.
        /// </summary>
        public static bool DiagnosticMode { get; private set; }

        private const string InstanceMutexName = "Local\\WmpDark.SingleInstance";

        private Mutex? _instanceGuard;

        /// <summary>
        /// Switches that run a diagnostic and exit. They are allowed next to a running
        /// player; refusing them would make the app impossible to test while it is open.
        /// </summary>
        private static readonly HashSet<string> DiagnosticSwitches = new(StringComparer.OrdinalIgnoreCase)
        {
            "--selftest", "--probe", "--library", "--library-ui", "--library-rebuild", "--reel",
            "--metadata", "--tagtest", "--toolstest", "--hiratestest", "--hosttest", "--cfatest",
            "--fmtest", "--fm-in", "--fm-ref", "--amtest", "--nowplayingtest", "--fullscreentest",
            "--devicetest", "--volumetest",
            "--transporttest",
            "--playbacktrace",
            "--langtest", "--rowmenu", "--windowshot", "--layouttest", "--audiotest",
            "--queuemenu", "--queuecheck",
            "--separatetest", "--tagdump", "--albumreport", "--albumaudit",
            "--a6check", "--modetest", "--abtest", "--abui", "--resolvertest", "--facetui",
            "--barcodetest", "--barcodelookup", "--barcode", "--modeltest",
            "--modeltest-ignore-hash", "--about"
        };

        protected override void OnStartup(StartupEventArgs e)
        {
            DiagnosticMode = e.Args.Any(DiagnosticSwitches.Contains);
            ModelCheckIgnoreHash = e.Args.Any(arg =>
                string.Equals(arg, "--modeltest-ignore-hash", StringComparison.OrdinalIgnoreCase));

            // The metadata acceptance checks run without the main window. App.xaml has no
            // StartupUri; the window is created below for every other path, and the check is
            // posted once the dispatcher runs. See HeadlessDiagnostic: a desktop that
            // refuses window messages used to leave a Win32 1816 entry in crash.log.
            bool headless = WmpDark.Metadata.HeadlessDiagnostic.Wants(e.Args);
            if (headless)
            {
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            }

            // One player, one device. A second copy opens its own WASAPI stream, so the
            // transport of the window in front would control only half of the sound —
            // and in exclusive mode the other copy is often the one you can hear.
            if (!DiagnosticMode && !TakeSingleInstance())
            {
                FocusRunningPlayer();
                Shutdown();
                return;
            }

            for (int i = 0; i < e.Args.Length - 1; i++)
            {
                if (string.Equals(e.Args[i], "--selftest", StringComparison.OrdinalIgnoreCase))
                {
                    SelfTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--play", StringComparison.OrdinalIgnoreCase))
                {
                    SelfTestMedia = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--probe", StringComparison.OrdinalIgnoreCase))
                {
                    ProbePath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--library", StringComparison.OrdinalIgnoreCase))
                {
                    LibraryReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--library-ui", StringComparison.OrdinalIgnoreCase))
                {
                    LibraryUiReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--library-rebuild", StringComparison.OrdinalIgnoreCase))
                {
                    LibraryRebuildPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--reel", StringComparison.OrdinalIgnoreCase))
                {
                    ReelPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--reel-seconds", StringComparison.OrdinalIgnoreCase)
                         && int.TryParse(e.Args[i + 1], out int reelSeconds))
                {
                    ReelSeconds = reelSeconds;
                }
                else if (string.Equals(e.Args[i], "--reel-audio", StringComparison.OrdinalIgnoreCase))
                {
                    ReelAudioPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--reel-fps", StringComparison.OrdinalIgnoreCase)
                         && int.TryParse(e.Args[i + 1], out int reelFps)
                         && reelFps >= 10 && reelFps <= 120)
                {
                    ReelFps = reelFps;
                }
                else if (string.Equals(e.Args[i], "--reel-view", StringComparison.OrdinalIgnoreCase))
                {
                    ReelView = ParseReelView(e.Args[i + 1]);
                }
                else if (string.Equals(e.Args[i], "--metadata", StringComparison.OrdinalIgnoreCase))
                {
                    MetadataReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--abtest", StringComparison.OrdinalIgnoreCase))
                {
                    AbTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--abui", StringComparison.OrdinalIgnoreCase))
                {
                    AbUiPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--facetui", StringComparison.OrdinalIgnoreCase))
                {
                    FacetUiPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--png", StringComparison.OrdinalIgnoreCase))
                {
                    AbUiPngPath = e.Args[i + 1];
                    AboutPngPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--modetest", StringComparison.OrdinalIgnoreCase))
                {
                    ModeCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--resolvertest", StringComparison.OrdinalIgnoreCase))
                {
                    ResolveCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--barcodetest", StringComparison.OrdinalIgnoreCase))
                {
                    BarcodeCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--barcodelookup", StringComparison.OrdinalIgnoreCase))
                {
                    BarcodeLookupPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--barcode", StringComparison.OrdinalIgnoreCase))
                {
                    BarcodeInput = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--modeltest", StringComparison.OrdinalIgnoreCase))
                {
                    ModelCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--net-host", StringComparison.OrdinalIgnoreCase))
                {
                    ResolveNetHost = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--rows", StringComparison.OrdinalIgnoreCase)
                         && int.TryParse(e.Args[i + 1], out int resolveRows)
                         && resolveRows > 0)
                {
                    ResolveRows = resolveRows;
                }
                else if (string.Equals(e.Args[i], "--a6check", StringComparison.OrdinalIgnoreCase))
                {
                    IntegrationCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--fixture", StringComparison.OrdinalIgnoreCase))
                {
                    IntegrationFixture = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--audio-a", StringComparison.OrdinalIgnoreCase))
                {
                    AudioSamePath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--audio-b", StringComparison.OrdinalIgnoreCase))
                {
                    AudioTrim20Path = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--audio-c", StringComparison.OrdinalIgnoreCase))
                {
                    AudioTrim45Path = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--audio-d", StringComparison.OrdinalIgnoreCase))
                {
                    AudioDifferentPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--title", StringComparison.OrdinalIgnoreCase))
                {
                    MetadataTitle = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--artist", StringComparison.OrdinalIgnoreCase))
                {
                    MetadataArtist = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--album", StringComparison.OrdinalIgnoreCase))
                {
                    MetadataAlbum = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--tagtest", StringComparison.OrdinalIgnoreCase))
                {
                    TagTestReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--file", StringComparison.OrdinalIgnoreCase))
                {
                    TagTestFile = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--cover", StringComparison.OrdinalIgnoreCase))
                {
                    TagTestCover = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--toolstest", StringComparison.OrdinalIgnoreCase))
                {
                    ToolsTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--fmtest", StringComparison.OrdinalIgnoreCase))
                {
                    FmTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--amtest", StringComparison.OrdinalIgnoreCase))
                {
                    AmTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--fm-in", StringComparison.OrdinalIgnoreCase))
                {
                    FmTestInput = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--fm-ref", StringComparison.OrdinalIgnoreCase))
                {
                    FmTestReference = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--nowplayingtest", StringComparison.OrdinalIgnoreCase))
                {
                    NowPlayingTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--fullscreentest", StringComparison.OrdinalIgnoreCase))
                {
                    FullscreenTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--about", StringComparison.OrdinalIgnoreCase))
                {
                    AboutPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--transporttest", StringComparison.OrdinalIgnoreCase))
                {
                    TransportTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--hosttest", StringComparison.OrdinalIgnoreCase))
                {
                    HostTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--cfatest", StringComparison.OrdinalIgnoreCase))
                {
                    CfaTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--cfa-folder", StringComparison.OrdinalIgnoreCase))
                {
                    CfaFolder = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--hiratestest", StringComparison.OrdinalIgnoreCase))
                {
                    HiResTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--devicetest", StringComparison.OrdinalIgnoreCase))
                {
                    DeviceTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--volumetest", StringComparison.OrdinalIgnoreCase))
                {
                    VolumeTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--playbacktrace", StringComparison.OrdinalIgnoreCase))
                {
                    PlaybackTracePath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--theme", StringComparison.OrdinalIgnoreCase))
                {
                    ThemeOverride = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--lang", StringComparison.OrdinalIgnoreCase))
                {
                    LanguageOverride = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--langtest", StringComparison.OrdinalIgnoreCase))
                {
                    LanguageTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--rowmenu", StringComparison.OrdinalIgnoreCase))
                {
                    RowMenuReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--windowshot", StringComparison.OrdinalIgnoreCase))
                {
                    WindowShotPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--searchtext", StringComparison.OrdinalIgnoreCase))
                {
                    WindowShotSearch = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--layouttest", StringComparison.OrdinalIgnoreCase))
                {
                    LayoutTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--audiotest", StringComparison.OrdinalIgnoreCase))
                {
                    AudioTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--queuemenu", StringComparison.OrdinalIgnoreCase))
                {
                    QueueMenuReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--separatetest", StringComparison.OrdinalIgnoreCase))
                {
                    SeparateTestPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--separate-file", StringComparison.OrdinalIgnoreCase))
                {
                    SeparateFile = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--queuecheck", StringComparison.OrdinalIgnoreCase))
                {
                    QueueCheckPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--tagdump", StringComparison.OrdinalIgnoreCase))
                {
                    TagDumpPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--albumreport", StringComparison.OrdinalIgnoreCase))
                {
                    AlbumReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--roots", StringComparison.OrdinalIgnoreCase))
                {
                    DiagnosticRoots = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--albumaudit", StringComparison.OrdinalIgnoreCase))
                {
                    AlbumAuditReportPath = e.Args[i + 1];
                }
                else if (string.Equals(e.Args[i], "--limit", StringComparison.OrdinalIgnoreCase)
                         && int.TryParse(e.Args[i + 1], out int limit))
                {
                    DiagnosticLimit = limit;
                }
            }

            Loc.Initialize(LanguageOverride ?? SettingsStore.Current.Language);
            ThemeService.Initialize();

            DispatcherUnhandledException += App_DispatcherUnhandledException;

            base.OnStartup(e);

            if (!headless)
            {
                // The window StartupUri used to open. It is created here so the six
                // headless metadata checks above never create an HWND.
                MainWindow main = new MainWindow();
                main.Show();

                ShowAboutOnFirstLaunch(main);
                return;
            }

            // On the dispatcher, so an async check can await without blocking the loop;
            // Shutdown(code) is the only way out, because no window will ever close.
            Dispatcher.BeginInvoke(
                new Action(async () =>
                {
                    int code = 1;

                    try
                    {
                        code = await WmpDark.Metadata.HeadlessDiagnostic.RunAsync();
                    }
                    catch (Exception)
                    {
                        // The check wrappers already wrote their reports; the exit code
                        // still reports the failure and nothing is shown to a user.
                    }

                    Shutdown(code);
                }),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        /// <summary>
        /// Opens the About window by itself on the first launch after install: the
        /// version, the data folder and the license are on screen without looking for
        /// them. The flag is written before the dialog opens, so a failure inside the
        /// dialog cannot show it twice. A diagnostic run never reaches this code.
        /// </summary>
        private void ShowAboutOnFirstLaunch(Window main)
        {
            if (DiagnosticMode)
            {
                return;
            }

            AppSettings settings = SettingsStore.Current;
            if (settings.AboutShownOnFirstLaunch)
            {
                return;
            }

            settings.AboutShownOnFirstLaunch = true;
            SettingsStore.Save(settings);

            // Posted, not called: the modal loop must not start inside OnStartup, and the
            // owner has to be on screen for CenterOwner to place the dialog.
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    try
                    {
                        new AboutWindow { Owner = main }.ShowDialog();
                    }
                    catch (Exception)
                    {
                        // The dialog is information; it must not keep the player closed.
                    }
                }),
                DispatcherPriority.ApplicationIdle);
        }

        /// <summary>Registers this process as the player. False when one is already running.</summary>
        private bool TakeSingleInstance()
        {
            try
            {
                _instanceGuard = new Mutex(true, InstanceMutexName, out bool first);

                if (!first)
                {
                    _instanceGuard.Dispose();
                    _instanceGuard = null;
                }

                return first;
            }
            catch (Exception)
            {
                // A mutex that cannot be created must not keep the user out of the app.
                return true;
            }
        }

        /// <summary>Brings the copy that is already playing to the front instead of starting a twin.</summary>
        private static void FocusRunningPlayer()
        {
            try
            {
                foreach (Process process in Process.GetProcessesByName("WmpDark"))
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero)
                    {
                        continue;
                    }

                    ShowWindow(process.MainWindowHandle, 9);
                    SetForegroundWindow(process.MainWindowHandle);
                    return;
                }
            }
            catch (Exception)
            {
                // Focusing is a courtesy; the second copy still exits.
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static bool _crashReported;

        /// <summary>
        /// A menu or popup failure must not take the player down with it: log the exception,
        /// tell the user once, and keep playing.
        /// </summary>
        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            string log = ProfilePaths.File("crash.log");

            try
            {
                Directory.CreateDirectory(ProfilePaths.Directory);
                File.AppendAllText(log, DateTime.Now.ToString("s") + Environment.NewLine +
                                        e.Exception + Environment.NewLine + Environment.NewLine);
            }
            catch (Exception)
            {
                // Logging must never make a failure worse.
            }

            e.Handled = true;

            // A headless diagnostic writes the log and exits. A modal dialog here would hold
            // the process open until someone clicks OK, and the suite would look hung.
            if (_crashReported || DiagnosticMode)
            {
                return;
            }

            _crashReported = true;

            MessageBox.Show(
                Loc.F(
                    "WmpDark hit an error but kept running.\n\n{0}\n\nDetails were written to {1}",
                    e.Exception.Message,
                    log),
                "WmpDark",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
