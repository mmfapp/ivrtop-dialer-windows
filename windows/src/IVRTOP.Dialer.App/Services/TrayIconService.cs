using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// System tray icon implemented directly on Shell_NotifyIcon (NOTIFYICON_VERSION_4) with a hidden
/// message-only window created on the UI thread. The same window receives global hotkeys (WM_HOTKEY).
/// - Re-adds itself when Explorer restarts (TaskbarCreated).
/// - Icons are per-state .ico files with 16…64px frames → crisp at any DPI.
/// - Native context menu follows RTL layout when the UI language is Hebrew.
/// </summary>
public sealed unsafe partial class TrayIconService : ISystemTrayService
{
    private const uint WM_APP_TRAY = 0x8000 + 1;
    private const uint WM_HOTKEY = 0x0312, WM_COMMAND = 0x0111, WM_CONTEXTMENU = 0x007B, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203;
    private const uint NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800, MF_CHECKED = 0x8;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 2, TPM_LAYOUTRTL = 0x8000, TPM_BOTTOMALIGN = 0x20;
    private const uint MOD_NOREPEAT = 0x4000;

    private static TrayIconService? _instance;
    private readonly ILocalizer _loc;
    private readonly ISettingsStore _settings;
    private readonly ILogger<TrayIconService> _log;
    private nint _hwnd;
    private uint _taskbarCreatedMsg;
    private TrayState _state = TrayState.Disconnected;
    private string _tooltip = "IVRTOP Dialer";
    private readonly Dictionary<TrayState, nint> _icons = [];
    private readonly Dictionary<int, string> _hotkeys = [];
    private bool _added;
    private long _lastOpenTick;

    public event EventHandler<string>? CommandInvoked;

    public TrayIconService(ILocalizer loc, ISettingsStore settings, ILogger<TrayIconService> log)
    {
        _loc = loc; _settings = settings; _log = log;
        _instance = this;
    }

    public nint MessageWindow => _hwnd;

    public void Show()
    {
        if (_hwnd != 0) return;
        CreateMessageWindow();
        LoadIcons();
        Add();
        RegisterHotkeys(_settings.Current.Hotkeys);
    }

    public void SetState(TrayState state, string tooltip)
    {
        _state = state;
        _tooltip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        if (_added) Modify(NIF_ICON | NIF_TIP | NIF_SHOWTIP);
    }

    public void ShowBalloon(string title, string text)
    {
        if (!_added) return;
        var d = NewData(NIF_INFO);
        Copy(title, d.szInfoTitle, 64);
        Copy(text, d.szInfo, 256);
        d.dwInfoFlags = 0x4 | 0x20; // NIIF_USER | NIIF_LARGE_ICON
        d.hBalloonIcon = Icon(_state);
        Shell_NotifyIconW(NIM_MODIFY, &d);
    }

    /// <summary>(Re)registers global hotkeys. Conflicts with other apps are logged, skipped and returned.</summary>
    public IReadOnlyList<string> RegisterHotkeys(IEnumerable<HotkeyBinding> bindings)
    {
        SuspendHotkeys();
        var failed = new List<string>();
        if (_hwnd == 0) return failed;
        var next = 1;
        foreach (var b in bindings.Where(b => b.Enabled && HotkeyRules.IsValid(b.Modifiers, b.VirtualKey)))
        {
            if (RegisterHotKey(_hwnd, next, b.Modifiers | MOD_NOREPEAT, b.VirtualKey)) _hotkeys[next++] = b.Action;
            else { failed.Add(b.Action); _log.LogWarning("Hotkey for {Action} is already used by another application", b.Action); }
        }
        return failed;
    }

    public void SuspendHotkeys()
    {
        foreach (var id in _hotkeys.Keys) UnregisterHotKey(_hwnd, id);
        _hotkeys.Clear();
    }

    public void Dispose()
    {
        foreach (var id in _hotkeys.Keys) UnregisterHotKey(_hwnd, id);
        if (_added) { var d = NewData(0); Shell_NotifyIconW(NIM_DELETE, &d); _added = false; }
        foreach (var h in _icons.Values) DestroyIcon(h);
        _icons.Clear();
        if (_hwnd != 0) { DestroyWindow(_hwnd); _hwnd = 0; }
    }

    // ---------------------------------------------------------------
    private void CreateMessageWindow()
    {
        var hInstance = GetModuleHandleW(null);
        fixed (char* className = "IVRTOP.Dialer.TrayWindow")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = hInstance,
                lpszClassName = className,
            };
            RegisterClassExW(&wc);
            // Not HWND_MESSAGE: TaskbarCreated is broadcast only to top-level windows.
            _hwnd = CreateWindowExW(0, className, className, 0, 0, 0, 0, 0, 0, 0, hInstance, 0);
        }
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
    }

    private void LoadIcons()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Tray");
        var size = GetSystemMetrics(49 /* SM_CXSMICON */);
        foreach (var state in Enum.GetValues<TrayState>())
        {
            var file = Path.Combine(dir, $"tray-{state.ToString().ToLowerInvariant()}.ico");
            var h = LoadImageW(0, file, 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */);
            if (h != 0) _icons[state] = h;
        }
    }

    private nint Icon(TrayState s) => _icons.TryGetValue(s, out var h) ? h : _icons.Values.FirstOrDefault();

    private void Add()
    {
        var d = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIconW(NIM_ADD, &d);
        d.uTimeoutOrVersion = 4; // NOTIFYICON_VERSION_4
        Shell_NotifyIconW(NIM_SETVERSION, &d);
    }

    private void Modify(uint flags)
    {
        var d = NewData(flags);
        Shell_NotifyIconW(NIM_MODIFY, &d);
    }

    private NOTIFYICONDATAW NewData(uint flags)
    {
        var d = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _hwnd,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = WM_APP_TRAY,
            hIcon = Icon(_state),
        };
        Copy(_tooltip, d.szTip, 128);
        return d;
    }

    private static void Copy(string s, char* dest, int cap)
    {
        var n = Math.Min(s.Length, cap - 1);
        for (var i = 0; i < n; i++) dest[i] = s[i];
        dest[n] = '\0';
    }

    private void ShowMenu()
    {
        var dnd = _settings.Current.Dnd.ManualOn;
        var m = CreatePopupMenu();
        AppendMenuW(m, MF_STRING, 1, _loc["Tray_OpenDialer"]);
        AppendMenuW(m, MF_STRING, 2, _loc["Tray_NewCall"]);
        AppendMenuW(m, MF_STRING, 3, _loc["Tray_Recent"]);
        AppendMenuW(m, MF_STRING, 4, _loc["Tray_Contacts"]);
        AppendMenuW(m, MF_STRING, 5, _loc["Tray_Accounts"]);
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING | (dnd ? MF_CHECKED : 0), 6, _loc["Tray_Dnd"]);
        AppendMenuW(m, MF_STRING, 7, _loc["Tray_Reconnect"]);
        AppendMenuW(m, MF_STRING, 8, _loc["Tray_Settings"]);
        AppendMenuW(m, MF_SEPARATOR, 0, null);
        AppendMenuW(m, MF_STRING, 9, _loc["Tray_Exit"]);

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd); // required so the menu closes when clicking elsewhere
        var flags = TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | (_loc.IsRightToLeft ? TPM_LAYOUTRTL : 0);
        var cmd = TrackPopupMenuEx(m, flags, pt.X, pt.Y, _hwnd, 0);
        DestroyMenu(m);
        var name = cmd switch
        {
            1 => "open", 2 => "new-call", 3 => "history", 4 => "contacts", 5 => "accounts",
            6 => "toggle-dnd", 7 => "reconnect", 8 => "settings", 9 => "exit", _ => null,
        };
        if (name is not null) CommandInvoked?.Invoke(this, name);
    }

    private nint OnMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP_TRAY)
        {
            var evt = (uint)(lParam & 0xFFFF);
            switch (evt)
            {
                case WM_CONTEXTMENU: ShowMenu(); break;
                // With NOTIFYICON_VERSION_4 one left click delivers BOTH WM_LBUTTONUP and NIN_SELECT (and a double
                // click adds more). Collapse them into a single "open" so the window is not shown and hidden again.
                case NIN_SELECT or NIN_KEYSELECT or WM_LBUTTONUP or WM_LBUTTONDBLCLK:
                    var now = Environment.TickCount64;
                    if (now - _lastOpenTick > 600) { _lastOpenTick = now; CommandInvoked?.Invoke(this, "open"); }
                    break;
            }
            return 0;
        }
        if (msg == WM_HOTKEY && _hotkeys.TryGetValue((int)wParam, out var action))
        {
            CommandInvoked?.Invoke(this, "hotkey:" + action);
            return 0;
        }
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            _added = false;
            Add(); // Explorer restarted
            return 0;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            var inst = _instance;
            if (inst is not null && (inst._hwnd == 0 || inst._hwnd == hwnd)) return inst.OnMessage(hwnd, msg, wParam, lParam);
        }
        catch { }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    // ---------------- Win32 ----------------
    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uTimeoutOrVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [LibraryImport("shell32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(uint msg, NOTIFYICONDATAW* data);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll")] private static partial nint CreateWindowExW(uint ex, char* cls, char* name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint msg, nint w, nint l);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadImageW(nint inst, string name, uint type, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint h);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")] private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint tpm);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyMenu(nint menu);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT pt);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint hwnd, int id);
}
