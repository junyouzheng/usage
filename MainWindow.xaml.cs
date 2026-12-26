using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;

namespace usage;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _autoRefreshTimer = new();
    private int _failStreak;
    private readonly DispatcherTimer _resumeHideTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly MonitorSettings _settings;
    private readonly TrayService _tray;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource _cts = new();
    private UsageSnapshot? _snap;
    private bool _exitRequested;
    private bool _fetching;
    private bool _snapping;
    private bool _ignoreTrayToggle;
    private bool _confirmingExit;
    private bool _holdAnchor;
    private bool _suspendHide;
    private DateTimeOffset _lastPeriodRefreshAttempt = DateTimeOffset.MinValue;
    private string? _refreshError;

    public MainWindow()
    {
        _settings = AppSettings.Load();
        if (_settings.StartWithWindows)
            AppSettings.RefreshStartupCommand();
        InitializeComponent();
        DataContext = this;

        _tray = new TrayService(ToggleWindow);
        if (SnapshotStore.Load() is { } cached)
            ApplySnapshot(cached);

        Topmost = false;
        ShowInTaskbar = false;

        _clockTimer.Tick += (_, _) => RefreshClock();
        _clockTimer.Start();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SourceInitialized += (_, _) => HideFromTaskbar();
        Loaded += (_, _) => SnapToEdge();
        ContentRendered += (_, _) => SnapToEdge();
        SizeChanged += (_, e) =>
        {
            if (!_holdAnchor && e.HeightChanged)
                SnapToEdge();
        };

        _autoRefreshTimer.Tick += async (_, _) => await RefreshAsync();
        _resumeHideTimer.Tick += (_, _) =>
        {
            _resumeHideTimer.Stop();
            _suspendHide = false;
            _ignoreTrayToggle = false;
        };
        Dispatcher.BeginInvoke(new Action(() => _ = RefreshAsync()));
    }

    private void HideFromTaskbar()
    {
        ShowInTaskbar = false;
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(hwnd, GwlExStyle);
        SetWindowLong(hwnd, GwlExStyle, (ex | WsExToolWindow) & ~WsExAppWindow);
    }

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x80;
    private const int WsExAppWindow = 0x40000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly SolidColorBrush StartupOnBackground = CreateStartupOnBrush();

    public Brush StatusBrush => _snap?.StatusBrush ?? Palette.Muted;
    public Brush StartupForeground => _settings.StartWithWindows ? Palette.Gold : Palette.Muted;
    public Brush StartupBackground => _settings.StartWithWindows ? StartupOnBackground : System.Windows.Media.Brushes.Transparent;
    public Visibility NormalActionsVisibility => _confirmingExit ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConfirmExitVisibility => _confirmingExit ? Visibility.Visible : Visibility.Collapsed;
    public Brush RingBrush => UsedPercent >= 90 ? Palette.Red
        : UsedPercent >= 75 ? Palette.Amber
        : Palette.Gold;

    public string AccountLine => string.IsNullOrWhiteSpace(_snap?.DisplayName) ? "Grok 账号" : _snap!.DisplayName;
    public string Email => _snap?.Email ?? "读取 ~/.grok/auth.json";
    public string Tier => string.IsNullOrWhiteSpace(_snap?.Tier) ? "—" : _snap!.Tier;
    public double UsedPercent => _snap?.UsedPercent ?? 0;
    public string RemainingText => _snap is null ? "—" : $"{_snap.RemainingPercent:0.#}%";
    public string UsedLine => _snap is null ? "等待首次刷新" : $"已用 {_snap.UsedPercent:0.#}%";
    public string ResetLine => _snap?.PeriodEnd is null
        ? "重置时间未知"
        : $"重置倒计时  {UsageSnapshot.FormatRemaining(_snap.RemainingTime)}";
    public string PaceLine => _snap is null ? "" : _snap.PaceLabel;
    public string RunoutLine => _snap?.RunoutLabel ?? "";
    public string PeriodType => _snap?.PeriodType ?? "周期";
    public string PeriodRange => _snap?.PeriodStart is { } s && _snap.PeriodEnd is { } e
        ? $"{s.ToLocalTime():MM-dd HH:mm}  →  {e.ToLocalTime():MM-dd HH:mm}"
        : "—";
    public string PrepaidText => _snap is null ? "$0.00" : $"${_snap.PrepaidUsd:0.00}";
    public string PoolHint => _snap?.UnifiedPool == true
        ? "同一周额度池，按产品拆分"
        : "订阅周额度";
    public ObservableCollection<ProductShare> Products { get; } = new();
    public string EmptyProducts => Products.Count == 0 ? "暂无产品拆分" : "";
    public string FooterLabel => _fetching
        ? "刷新中"
        : _snap?.Error is not null
            ? "刷新失败"
            : _snap is null
                ? "尚未刷新"
                : "更新于";
    public string FooterClock => !_fetching && _snap?.Error is null && _snap is not null
        ? FormatFetched(_snap.FetchedAt)
        : "";
    public Brush FooterLabelBrush => _fetching
        ? Palette.Gold
        : _snap?.Error is not null
            ? Palette.Red
            : Palette.Muted;
    public Visibility FooterClockVisibility =>
        string.IsNullOrEmpty(FooterClock) ? Visibility.Collapsed : Visibility.Visible;
    public string ErrorText => _refreshError ?? _snap?.Error ?? "";
    public Visibility ErrorVisibility => string.IsNullOrWhiteSpace(ErrorText) ? Visibility.Collapsed : Visibility.Visible;
    public bool CanRefresh => !_fetching;

    private async Task RefreshAsync()
    {
        if (!await _gate.WaitAsync(0)) return;
        _fetching = true;
        RaiseFooter();
        var failed = false;
        var cancelled = false;
        try
        {
            var snap = await Task.Run(() => BillingClient.FetchAsync(_cts.Token));
            _refreshError = null;
            SnapshotStore.Save(snap);
            ApplySnapshot(snap);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            failed = true;
            _refreshError = ex.Message;
            if (_snap is null || _snap.Error is not null)
            {
                var auth = AuthService.ReadFromDisk();
                ApplySnapshot(new UsageSnapshot
                {
                    Email = auth?.Email ?? "",
                    DisplayName = auth?.DisplayName ?? "",
                    Error = ex.Message
                });
                _tray.SetPercent(0, idle: true, extra: "刷新失败");
            }
            else
            {
                RaiseFooter();
                Raise(nameof(ErrorText), nameof(ErrorVisibility));
            }
        }
        finally
        {
            _fetching = false;
            _gate.Release();
            RaiseFooter();
        }

        if (!cancelled && !_exitRequested)
            ArmRefreshTimer(failed);
    }

    internal static TimeSpan NextRefreshDelay(bool failed, int failStreak)
    {
        if (!failed) return TimeSpan.FromMinutes(15);
        return failStreak switch
        {
            <= 1 => TimeSpan.FromMinutes(1),
            2 => TimeSpan.FromMinutes(2),
            3 => TimeSpan.FromMinutes(5),
            _ => TimeSpan.FromMinutes(15)
        };
    }

    private void ArmRefreshTimer(bool failed)
    {
        if (failed) _failStreak++;
        else _failStreak = 0;
        _autoRefreshTimer.Stop();
        _autoRefreshTimer.Interval = NextRefreshDelay(failed, _failStreak);
        _autoRefreshTimer.Start();
    }

    private void ApplySnapshot(UsageSnapshot snap)
    {
        _snap = snap;
        Products.Clear();
        foreach (var p in snap.Products) Products.Add(p);

        if (snap.Error is null)
        {
            var remain = UsageSnapshot.FormatRemaining(snap.RemainingTime);
            _tray.SetPercent(snap.UsedPercent, extra: $"{snap.Tier} · {remain}");
        }

        Raise(
            nameof(StatusBrush), nameof(RingBrush), nameof(AccountLine), nameof(Email), nameof(Tier),
            nameof(UsedPercent), nameof(RemainingText), nameof(UsedLine), nameof(ResetLine),
            nameof(PaceLine), nameof(RunoutLine), nameof(PeriodType), nameof(PeriodRange),
            nameof(PrepaidText), nameof(PoolHint), nameof(EmptyProducts),
            nameof(FooterLabel), nameof(FooterClock), nameof(FooterLabelBrush), nameof(FooterClockVisibility),
            nameof(ErrorText), nameof(ErrorVisibility));
    }

    private void RaiseFooter() =>
        Raise(nameof(FooterLabel), nameof(FooterClock), nameof(FooterLabelBrush), nameof(FooterClockVisibility), nameof(CanRefresh));

    private static string FormatFetched(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        return local.Date == DateTime.Now.Date
            ? local.ToString("HH:mm:ss")
            : local.ToString("MM-dd HH:mm");
    }

    private string _resetShown = "";
    private string _paceShown = "";
    private string _runoutShown = "";

    private void RefreshClock()
    {
        if (_snap is null) return;
        var reset = ResetLine;
        var pace = PaceLine;
        var runout = RunoutLine ?? "";
        if (reset != _resetShown) { _resetShown = reset; Raise(nameof(ResetLine)); }
        if (pace != _paceShown) { _paceShown = pace; Raise(nameof(PaceLine)); }
        if (runout != _runoutShown) { _runoutShown = runout; Raise(nameof(RunoutLine)); }
        if (_snap.Error is null)
            _tray.SetPercent(_snap.UsedPercent, extra: $"{_snap.Tier} · {UsageSnapshot.FormatRemaining(_snap.RemainingTime)}");

        if (_snap.Error is null && _snap.PeriodEnd is { } end && end <= DateTimeOffset.Now &&
            _snap.FetchedAt < end &&
            DateTimeOffset.Now - _lastPeriodRefreshAttempt >= TimeSpan.FromMinutes(1))
        {
            _lastPeriodRefreshAttempt = DateTimeOffset.Now;
            _ = RefreshAsync();
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void OnStartupClick(object sender, RoutedEventArgs e) => ToggleStartup();

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        HoldFrame(() =>
        {
            _confirmingExit = true;
            Raise(nameof(NormalActionsVisibility), nameof(ConfirmExitVisibility));
        });
    }

    private void OnCancelExitClick(object sender, RoutedEventArgs e) => CancelExitConfirm();

    private void OnConfirmExitClick(object sender, RoutedEventArgs e) => ExitApp();

    private void ToggleStartup()
    {
        _settings.StartWithWindows = !_settings.StartWithWindows;
        AppSettings.Save(_settings);
        Raise(nameof(StartupForeground), nameof(StartupBackground));
    }

    public void ShowFromAnotherInstance()
    {
        _suspendHide = true;
        _ignoreTrayToggle = true;
        RestoreWindow();
        _resumeHideTimer.Stop();
        _resumeHideTimer.Start();
    }

    private void ToggleWindow()
    {
        Dispatcher.Invoke(() =>
        {
            if (IsVisible)
                HideToTray();
            else if (!_ignoreTrayToggle)
                RestoreWindow();
        });
    }

    private void RestoreWindow()
    {
        ShowInTaskbar = false;
        Show();
        WindowState = WindowState.Normal;
        SnapToEdge();
        Activate();
    }

    private void HideToTray()
    {
        CancelExitConfirm();
        ShowInTaskbar = false;
        Hide();
    }

    private void CancelExitConfirm()
    {
        if (!_confirmingExit) return;
        HoldFrame(() =>
        {
            _confirmingExit = false;
            Raise(nameof(NormalActionsVisibility), nameof(ConfirmExitVisibility));
        });
    }

    private void HoldFrame(Action change)
    {
        var left = Left;
        var top = Top;
        _holdAnchor = true;
        try
        {
            change();
            UpdateLayout();
        }
        finally
        {
            _holdAnchor = false;
        }

        if (Math.Abs(Left - left) > 0.5 || Math.Abs(Top - top) > 0.5)
        {
            _snapping = true;
            try
            {
                Left = left;
                Top = top;
            }
            finally
            {
                _snapping = false;
            }
        }
    }

    private void SnapToEdge()
    {
        if (_snapping || !IsVisible) return;
        _snapping = true;
        try { WindowAnchor.SnapToWorkAreaEdge(this); }
        finally { _snapping = false; }
    }

    private void OnActivated(object sender, EventArgs e)
    {
        if (IsVisible) SnapToEdge();
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        if (!IsVisible || _exitRequested || _suspendHide) return;
        HideToTray();
        // Tray left-click deactivates the window first, then fires MouseClick.
        // Ignore that same click so the window stays hidden instead of toggling back open.
        _ignoreTrayToggle = true;
        Dispatcher.BeginInvoke(() => _ignoreTrayToggle = false, DispatcherPriority.ApplicationIdle);
    }

    private void OnLocationChanged(object sender, EventArgs e)
    {
        if (!_snapping && IsVisible)
            SnapToEdge();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(SnapToEdge);

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_exitRequested) return;
        e.Cancel = true;
        HideToTray();
    }

    private void ExitApp()
    {
        _exitRequested = true;
        _autoRefreshTimer.Stop();
        _resumeHideTimer.Stop();
        _clockTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _cts.Cancel();
        _tray.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    private static SolidColorBrush CreateStartupOnBrush()
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3A, 0x30, 0x18));
        brush.Freeze();
        return brush;
    }

    private void Raise(params string[] names)
    {
        foreach (var n in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}
