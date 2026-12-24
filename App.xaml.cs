using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Path = System.IO.Path;
using File = System.IO.File;
using Directory = System.IO.Directory;

namespace usage;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\usage.SingleInstance";
    private const string ShowEventName = @"Local\usage.ShowWindow";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;

    [DllImport("kernel32.dll")] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int dwProcessId);

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF generates Main, so the WinForms high-DPI property is not applied on its own.
        // Set it before any window or tray icon exists. The manifest stays free of DPI
        // entries; declaring both makes SetHighDpiMode throw.
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--once", StringComparison.OrdinalIgnoreCase)))
        {
            if (!AttachConsole(-1)) AllocConsole();
            RunOnce();
            Shutdown();
            return;
        }

        // The Run key launches with --silent so sign-in does not open the window.
        var silent = e.Args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase));

        // Hold the event before taking the mutex, so a second launch can signal
        // this process even when it arrives before the wait is registered.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _mutex = new Mutex(true, MutexName, out var created);
        if (!created)
        {
            if (!silent)
                _showEvent.Set();
            Shutdown();
            return;
        }

        _ownsMutex = true;
        _showWait = ThreadPool.RegisterWaitForSingleObject(
            _showEvent,
            OnShowRequested,
            null,
            Timeout.InfiniteTimeSpan,
            executeOnlyOnce: false);

        var window = new MainWindow();
        MainWindow = window;
        if (!silent)
            window.Show();
    }

    private void OnShowRequested(object? state, bool timedOut)
    {
        if (timedOut) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is MainWindow window)
                window.ShowFromAnotherInstance();
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        // The loser of the single-instance check never owns the mutex.
        if (_ownsMutex)
            _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        _showEvent?.Dispose();
        base.OnExit(e);
    }

    private static void RunOnce()
    {
        try
        {
            var snapshot = Task.Run(() => BillingClient.FetchAsync(CancellationToken.None)).GetAwaiter().GetResult();
            var text = snapshot.ToDisplayText();
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(text);
            Directory.CreateDirectory(AppSettings.DataDir);
            File.WriteAllText(
                Path.Combine(AppSettings.DataDir, "last-once.txt"),
                text,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Environment.ExitCode = 1;
        }
    }
}
