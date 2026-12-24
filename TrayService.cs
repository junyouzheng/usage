using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using DrawingColor = System.Drawing.Color;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace usage;

internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly Dictionary<(int Bucket, bool Light), Icon> _icons = new();
    private Icon? _idleLight;
    private Icon? _idleDark;
    private int _shownBucket = int.MinValue;
    private bool _shownIdle;
    private bool _shownLight;
    private bool _themeKnown;
    private bool _lightTaskbar;
    private double _used;
    private bool _idle = true;
    private string? _extra;

    public TrayService(Action toggle)
    {
        _icon = new Forms.NotifyIcon
        {
            Visible = true,
            Text = "Grok 用量监控"
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) toggle();
        };
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SetPercent(0, idle: true);
    }

    public void SetPercent(double used, bool idle = false, string? extra = null)
    {
        _used = used;
        _idle = idle;
        _extra = extra;
        ApplyIcon();
        ApplyTip();
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _icon.Visible = false;
        _icon.Dispose();
        foreach (var icon in _icons.Values) icon.Dispose();
        _idleLight?.Dispose();
        _idleDark?.Dispose();
    }

    internal static void EnsureIcon(string label, bool darkGlyph)
    {
        using var icon = MakeIcon(label, darkGlyph);
        if (icon.Width <= 0 || icon.Height <= 0)
            throw new InvalidOperationException("托盘图标是空的。");
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;

        void Refresh()
        {
            _themeKnown = false;
            ApplyIcon();
        }

        if (_ui is null) Refresh();
        else _ui.Post(_ => Refresh(), null);
    }

    private void ApplyIcon()
    {
        var light = LightTaskbar();
        if (_idle)
        {
            if (_shownIdle && _shownLight == light && _icon.Icon is not null) return;
            _shownIdle = true;
            _shownLight = light;
            _shownBucket = int.MinValue;
            _icon.Icon = light
                ? _idleLight ??= MakeIcon("—", darkGlyph: true)
                : _idleDark ??= MakeIcon("—", darkGlyph: false);
            return;
        }

        var bucket = (int)Math.Round(Math.Clamp(100 - _used, 0, 100));
        if (!_shownIdle && _shownBucket == bucket && _shownLight == light) return;
        _shownIdle = false;
        _shownBucket = bucket;
        _shownLight = light;
        var key = (bucket, light);
        if (!_icons.TryGetValue(key, out var icon))
        {
            icon = MakeIcon(bucket.ToString(), darkGlyph: light);
            _icons[key] = icon;
        }

        _icon.Icon = icon;
    }

    private void ApplyTip()
    {
        var tip = _idle
            ? "Grok 用量监控"
            : $"Grok 剩余 {Math.Clamp(100 - _used, 0, 100):0.#}%  ·  已用 {Math.Clamp(_used, 0, 100):0.#}%";
        if (!string.IsNullOrWhiteSpace(_extra))
            tip += "\n" + _extra;
        if (tip.Length > 63) tip = tip[..63];
        if (_icon.Text != tip) _icon.Text = tip;
    }

    private bool LightTaskbar()
    {
        if (_themeKnown) return _lightTaskbar;
        _lightTaskbar = ReadLightTaskbar();
        _themeKnown = true;
        return _lightTaskbar;
    }

    private static bool ReadLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value > 0;
        }
        catch
        {
            return false;
        }
    }

    private static Icon MakeIcon(string label, bool darkGlyph)
    {
        const int size = 64;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(DrawingColor.Transparent);

        using var path = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        using var format = new StringFormat(StringFormat.GenericTypographic);
        path.AddString(label, family, (int)FontStyle.Bold, 100f, PointF.Empty, format);
        var bounds = path.GetBounds();
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            var scale = Math.Min(size / bounds.Width, size / bounds.Height);
            using var matrix = new Matrix();
            matrix.Translate(-bounds.X, -bounds.Y, MatrixOrder.Append);
            matrix.Scale(scale, scale, MatrixOrder.Append);
            matrix.Translate(
                (size - bounds.Width * scale) / 2f,
                (size - bounds.Height * scale) / 2f,
                MatrixOrder.Append);
            path.Transform(matrix);
            var color = darkGlyph ? DrawingColor.FromArgb(0x1A, 0x1A, 0x1A) : DrawingColor.White;
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        var hIcon = bmp.GetHicon();
        var icon = Icon.FromHandle(hIcon);
        var clone = (Icon)icon.Clone();
        icon.Dispose();
        NativeDestroy(hIcon);
        return clone;
    }

    [DllImport("user32.dll", EntryPoint = "DestroyIcon")]
    private static extern bool NativeDestroy(IntPtr handle);
}
