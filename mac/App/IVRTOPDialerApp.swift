import AppKit
import SwiftUI

/// Native macOS app (SwiftUI + AppKit), the Mac counterpart of the WinUI app. See docs/MACOS_PLAN.md.
@main
struct IVRTOPDialerApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate

    var body: some Scene {
        Window(Text("AppTitle"), id: "main") {
            MainView()
                .environmentObject(appDelegate.model)
        }
        .defaultSize(width: 380, height: 560)

        Settings {
            SettingsView()
                .environmentObject(appDelegate.model)
        }

        MenuBarExtra {
            MenuBarView()
                .environmentObject(appDelegate.model)
        } label: {
            MenuBarIcon()
                .environmentObject(appDelegate.model)
        }
    }
}

/// Owns the model, receives links, and keeps the app running in the menu bar when the window is closed.
@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    let model = AppModel()

    func applicationWillFinishLaunching(_ notification: Notification) {
        // Links (ivrtop-dialer://, tel:, sip:, sips:, callto:) arrive as a "get URL" Apple Event. Handling it here works
        // whether or not a window is open, and before SwiftUI's own URL routing (which could open extra windows).
        NSAppleEventManager.shared().setEventHandler(
            self, andSelector: #selector(handleGetURL(_:withReplyEvent:)),
            forEventClass: AEEventClass(kInternetEventClass), andEventID: AEEventID(kAEGetURL))
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        model.start()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        false   // keeps receiving calls from the menu bar
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if !flag { model.showMainWindow() }
        return true
    }

    func applicationWillTerminate(_ notification: Notification) {
        model.shutdown()
    }

    @objc private func handleGetURL(_ event: NSAppleEventDescriptor, withReplyEvent reply: NSAppleEventDescriptor) {
        guard let raw = event.paramDescriptor(forKeyword: AEKeyword(keyDirectObject))?.stringValue else { return }
        model.open(raw)
    }
}
