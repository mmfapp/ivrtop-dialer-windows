using System.Runtime.InteropServices;
using IVRTOP.Dialer.App.AppWindows;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Domain;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// Owns every top-level window: main (full), compact (always-on-top optional), incoming-call popups.
/// Remembers size/position per window and validates it against the CURRENT displays on restore
/// (an external monitor that was unplugged → window comes back on the primary display).
/// </summary>
public sealed partial class WindowManager(ISettingsStore settings, ThemeService theme, ISystemTrayService tray, ILocalizer loc)
{
    private MainWindow? _main;
    private CompactWindow? _compact;
    private readonly Dictionary<Guid, IncomingCallWindow> _incoming = [];

    public MainWindow? Main => _main;
    public CompactWindow? Compact => _compact;
    public bool IsMainVisible => _main?.AppWindow.IsVisible == true;

    public void Initialize()
    {
        tray.CommandInvoked += (_, cmd) => _ = App.Services.GetService(typeof(ActivationRouter)) is ActivationRouter r ? r.HandleTrayCommandAsync(cmd) : Task.CompletedTask;
    }

    public MainWindow ShowMain(string? page = null)
    {
        if (_main is null)
        {
            _main = new MainWindow();
            Restore(_main.AppWindow, settings.Current.MainWindow, new SizeInt32(1120, 760));
            _main.AppWindow.Closing += OnMainClosing;
            theme.Apply(_main);
        }
        if (page is not null) _main.Navigate(page);
        _main.AppWindow.Show(true);
        if (_main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        _main.Activate();
        SetForegroundWindow(WindowNative.GetWindowHandle(_main));
        return _main;
    }

    public void HideMain()
    {
        if (_main is null) return;
        SavePlacement(_main.AppWindow, p => settings.Current.MainWindow = p);
        _main.AppWindow.Hide();
    }

    public CompactWindow ShowCompact()
    {
        if (_compact is null)
        {
            _compact = new CompactWindow();
            Restore(_compact.AppWindow, settings.Current.CompactWindow, new SizeInt32(380, 640));
            _compact.AppWindow.Closing += (s, e) =>
            {
                e.Cancel = true;
                SavePlacement(_compact.AppWindow, p => settings.Current.CompactWindow = p);
                _compact.AppWindow.Hide();
            };
            theme.Apply(_compact);
        }
        ApplyCompactTopmost(settings.Current.CompactAlwaysOnTop);
        _compact.AppWindow.Show(true);
        _compact.Activate();
        return _compact;
    }

    public void SwitchToCompact()
    {
        HideMain();
        ShowCompact();
    }

    public void SwitchToFull()
    {
        if (_compact is not null) { SavePlacement(_compact.AppWindow, p => settings.Current.CompactWindow = p); _compact.AppWindow.Hide(); }
        ShowMain();
    }

    public void ApplyCompactTopmost(bool topmost)
    {
        if (_compact?.AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = topmost;
    }

    public void ApplyThemeToAll()
    {
        if (_main is not null) theme.Apply(_main);
        if (_compact is not null) theme.Apply(_compact);
        foreach (var w in _incoming.Values) theme.Apply(w);
    }

    // ---------------- incoming call popups ----------------
    public void ShowIncoming(CallSession session)
    {
        if (_incoming.ContainsKey(session.Id)) return;
        var w = new IncomingCallWindow(session.Id);
        theme.Apply(w);
        var size = new SizeInt32(Scale(w, 380), Scale(w, 190));
        var area = DisplayArea.GetFromPoint(CursorPosition(), DisplayAreaFallback.Primary).WorkArea;
        var margin = Scale(w, 16);
        var pos = settings.Current.IncomingPopupPosition switch
        {
            IncomingPopupPosition.BottomLeft => new PointInt32(area.X + margin, area.Y + area.Height - size.Height - margin),
            IncomingPopupPosition.TopRight => new PointInt32(area.X + area.Width - size.Width - margin, area.Y + margin),
            IncomingPopupPosition.TopLeft => new PointInt32(area.X + margin, area.Y + margin),
            IncomingPopupPosition.Center => new PointInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2),
            _ => new PointInt32(area.X + area.Width - size.Width - margin, area.Y + area.Height - size.Height - margin),
        };
        // Stack multiple simultaneous incoming calls.
        pos.Y -= _incoming.Count * (size.Height + margin / 2) * (settings.Current.IncomingPopupPosition is IncomingPopupPosition.TopLeft or IncomingPopupPosition.TopRight ? -1 : 1);
        w.AppWindow.MoveAndResize(new RectInt32(pos.X, pos.Y, size.Width, size.Height));
        _incoming[session.Id] = w;
        w.AppWindow.Show(false); // do NOT steal keyboard focus from whatever the user is typing in
    }

    public void CloseIncoming(Guid sessionId)
    {
        if (_incoming.Remove(sessionId, out var w)) w.Close();
    }

    // ---------------- placement ----------------
    /// <summary>Async on purpose: blocking the UI thread on SaveAsync would deadlock (its continuations need this thread).</summary>
    public Task SavePlacementsAsync()
    {
        if (_main is not null) SavePlacement(_main.AppWindow, p => settings.Current.MainWindow = p);
        if (_compact is not null) SavePlacement(_compact.AppWindow, p => settings.Current.CompactWindow = p);
        return settings.SaveAsync();
    }

    private static void SavePlacement(AppWindow w, Action<WindowPlacement> set)
    {
        var maximized = w.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        if (w.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var display = DisplayArea.GetFromWindowId(w.Id, DisplayAreaFallback.Nearest);
        set(new WindowPlacement { X = w.Position.X, Y = w.Position.Y, Width = w.Size.Width, Height = w.Size.Height, Maximized = maximized, DisplayId = display?.DisplayId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }

    private static void Restore(AppWindow w, WindowPlacement? p, SizeInt32 defaultSize)
    {
        if (p is { Width: > 200, Height: > 200 })
        {
            var rect = new RectInt32(p.X, p.Y, p.Width, p.Height);
            // Require the title-bar area to be visible on a current display, otherwise fall back.
            var probe = new RectInt32(p.X + 40, p.Y + 8, Math.Max(1, p.Width - 80), 32);
            if (DisplayArea.GetFromRect(probe, DisplayAreaFallback.None) is not null)
            {
                w.MoveAndResize(rect);
                if (p.Maximized && w.Presenter is OverlappedPresenter op) op.Maximize();
                return;
            }
        }
        var area = DisplayArea.Primary.WorkArea;
        var size = new SizeInt32(Math.Min(defaultSize.Width, area.Width - 40), Math.Min(defaultSize.Height, area.Height - 40));
        w.MoveAndResize(new RectInt32(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height));
    }

    private void OnMainClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        switch (settings.Current.CloseBehavior)
        {
            case CloseBehavior.Exit:
                args.Cancel = true;
                _ = App.Current!.ExitAsync();
                break;
            case CloseBehavior.Minimize:
                args.Cancel = true;
                if (sender.Presenter is OverlappedPresenter p) p.Minimize();
                break;
            default:
                args.Cancel = true;
                HideMain();
                tray.ShowBalloon(loc["AppName"], loc["Tray_StillRunning"]);
                break;
        }
    }

    private static int Scale(Window w, int px) => (int)Math.Round(px * GetDpiForWindow(WindowNative.GetWindowHandle(w)) / 96.0);

    private static PointInt32 CursorPosition() => GetCursorPos(out var pt) ? new PointInt32(pt.X, pt.Y) : new PointInt32(0, 0);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT pt);
}
