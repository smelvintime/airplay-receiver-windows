using AirPlayReceiver.Services;
using FFmpeg.AutoGen;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace AirPlayReceiver;

public partial class App : Application
{
    private MainWindow? _window;
    private AirPlayService? _airPlayService;

    // ── Single instance ───────────────────────────────────────────────────────
    //
    // Only one receiver may run per user session: a second copy can't bind port
    // 7000 and would advertise a duplicate device. Launching the app again instead
    // asks the running copy to show its window (it is usually hidden in the tray).
    // Named per session ("Local\"), so the Debug build and the installed build
    // count as the same app — they'd fight over the same port anyway.
    private const string InstanceMutexName = @"Local\AirPlayReceiver.SingleInstance";
    private const string ShowEventName     = @"Local\AirPlayReceiver.ShowWindow";

    // Static so the handles live for the whole process; the OS releases them on exit.
    private static Mutex?           _instanceMutex;
    private static EventWaitHandle? _showSignal;

    private static bool LaunchMinimized => Environment.GetCommandLineArgs()
        .Any(a => string.Equals(a, StartupManager.MinimizedArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns true if this is the first instance. Otherwise signals the running
    /// instance to show itself (unless this launch is the silent sign-in autostart)
    /// and returns false.
    /// </summary>
    private static bool ClaimSingleInstance()
    {
        _instanceMutex = new Mutex(initiallyOwned: false, InstanceMutexName, out bool createdNew);
        _showSignal    = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (createdNew) return true;

        if (!LaunchMinimized)
        {
            // We hold the foreground right (the user just launched us); hand it on
            // so the running instance's SetForegroundWindow isn't just a taskbar flash.
            AllowSetForegroundWindow(ASFW_ANY);
            _showSignal.Set();
        }
        return false;
    }

    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    public App()
    {
        // Before anything else — including the log, so a second launch doesn't
        // create a log file or prune the running instance's logs.
        if (!ClaimSingleInstance())
        {
            Environment.Exit(0);
            return;
        }

        // Open the per-run log file first so every later failure — including one
        // in InitializeComponent — is captured in a Release build.
        Log.Init();

        this.InitializeComponent();

        // Catch and log any unhandled exception so a crash leaves a trace even after
        // the debugger detaches (the process otherwise just exits with 0xffffffff).
        WireCrashLogging();

        // Point FFmpeg.AutoGen at our bundled DLLs before any codec call.
        ffmpeg.RootPath = System.IO.Path.Combine(
            System.AppContext.BaseDirectory, "native", "x64");
    }

    private void WireCrashLogging()
    {
        // UI-thread exceptions (WinUI): log and mark handled so a recoverable error
        // (e.g. a render hiccup when a stream tears down) doesn't kill the process.
        this.UnhandledException += (_, e) =>
        {
            LogCrash("UI", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("AppDomain", e.ExceptionObject as Exception);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("Task", e.Exception);
            e.SetObserved();
        };
    }

    private static void LogCrash(string source, Exception? ex)
    {
        string msg = $"[Crash:{source}] {DateTime.Now:O}\n{ex}\n";
        Log.Error("Crash", $"({source}) unhandled exception", ex);
        try
        {
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(System.AppContext.BaseDirectory, "airplay-crash.log"), msg);
        }
        catch { /* best-effort */ }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Run in the background: register to launch at sign-in so the receiver is
        // always advertising and can be mirrored to at any time. (Toggle off in
        // Windows Settings → Apps → Startup.)
        StartupManager.Enable();

        _window = new MainWindow();
        _window.ExitRequested += OnExitRequested;
        _window.SessionEndRequested += () => _airPlayService?.EndActiveSessions();
        _window.RefreshRequested    += () => _ = _airPlayService?.RefreshDiscoveryAsync("user request", goodbye: true);
        _window.Activate();

        // A later launch of the app signals this event instead of starting a copy.
        var window = _window;
        ThreadPool.RegisterWaitForSingleObject(_showSignal!, (_, _) =>
        {
            Log.Info("App", "Another launch was requested — showing the existing window");
            window.DispatcherQueue.TryEnqueue(window.ShowFromTray);
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        // When launched at sign-in, come up hidden in the system tray so the
        // receiver runs fully in the background, advertising and ready to connect.
        if (LaunchMinimized)
            _window.HideToTray();

        // Boot the AirPlay service stack (mDNS + RTSP server).
        // Pass the window so the decoder/session can drive the HUD and overlays.
        // Guard startup so a failure (e.g. missing FFmpeg DLLs) leaves the window
        // open and usable instead of crashing the process on launch.
        _airPlayService = new AirPlayService(_window.VideoPresenter, _window);
        try
        {
            await _airPlayService.StartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("App", "AirPlay service failed to start", ex);
        }

    }

    /// <summary>
    /// Real shutdown, requested from the tray menu. Closing the window only hides
    /// it to the tray (see <see cref="MainWindow"/>), so this is the single path
    /// that stops the AirPlay service and exits the process.
    /// </summary>
    private async void OnExitRequested()
    {
        if (_airPlayService is not null)
            await _airPlayService.StopAsync();
        Application.Current.Exit();
    }
}
