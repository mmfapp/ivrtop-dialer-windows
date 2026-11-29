# System tray

Implementation: `App/Services/TrayIconService.cs`, Win32 `Shell_NotifyIconW` with no third-party library.

- Hidden window `IVRTOP.Dialer.TrayWindow` created on the UI thread. The `WndProc` is `[UnmanagedCallersOnly]`.
- `NOTIFYICON_VERSION_4`: left click / Enter → open or hide the main window; `WM_CONTEXTMENU` → native menu.
- **TaskbarCreated**: when Explorer restarts, the icon is added again automatically.
- Icons: `Assets/Tray/tray-<state>.ico` with 16–64px frames (crisp at every DPI), loaded at `SM_CXSMICON` size.
  States: connected · connecting · disconnected · incoming · active · dnd · missed. Priority: incoming > active > DND > missed > registration state.
- Tooltip: "IVRTOP Dialer – <state>", e.g. "3 missed calls".
- Menu: open dialer · new call · recent calls · contacts · accounts · ✓ DND · reconnect · settings · exit. With a Hebrew UI it uses `TPM_LAYOUTRTL`.
- Global hotkeys (`RegisterHotKey`) on the same window. Defaults: Ctrl+Shift+D (open dialer), Ctrl+Shift+C (dial the copied number).
  Optional: answer, hang up, mute, DND. A conflict with another app is logged and skipped.
- Balloon: on the first close to tray, "The dialer keeps running in the background and will receive calls".
- "Exit" in the menu is a full exit (`App.ExitAsync`): un-REGISTER, engine shutdown, audio release. No hidden process is left behind.
