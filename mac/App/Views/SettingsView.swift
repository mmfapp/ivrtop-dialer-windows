import Combine
import IVRTOPCore
import SwiftUI

/// The Settings window (app menu > Settings…, ⌘, or the menu bar). Changes apply and save at once, as on Windows.
struct SettingsView: View {
    var body: some View {
        TabView {
            GeneralSettingsView()
                .tabItem { Label("Settings_General", systemImage: "gearshape") }
            AudioSettingsView()
                .tabItem { Label("Settings_Audio", systemImage: "speaker.wave.2") }
            // Long lists scroll inside the tab instead of growing the window.
            DndSettingsView()
                .frame(height: 520)
                .tabItem { Label("Settings_Dnd", systemImage: "moon") }
            BlockingSettingsView()
                .frame(height: 520)
                .tabItem { Label("Settings_Blocking", systemImage: "hand.raised") }
            AboutSettingsView()
                .tabItem { Label("Settings_About", systemImage: "info.circle") }
        }
        .frame(width: 480)
        .fixedSize(horizontal: false, vertical: true)
    }
}

struct GeneralSettingsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var confirmClear = false
    @State private var startAtLogin = false
    @State private var needsApproval = false
    @State private var isDefault = false

    var body: some View {
        Form {
            Section {
                Toggle("Settings_StartAtLogin", isOn: Binding(get: { startAtLogin }, set: { on in
                    LoginItem.set(on)
                    refresh()
                }))
                if needsApproval {
                    HStack {
                        Text("Settings_LoginNeedsApproval").font(.caption).foregroundStyle(.secondary)
                        Spacer()
                        Button("Settings_OpenSystemSettings") { LoginItem.openSystemSettings() }.controlSize(.small)
                    }
                }
            }
            Section {
                LabeledContent("Settings_ClickToCall") {
                    if isDefault {
                        Label("Settings_IsDefault", systemImage: "checkmark.circle.fill").foregroundStyle(Brand.callGreen)
                    } else {
                        Button("Settings_MakeDefault") { CallLinkHandler.makeDefault { refresh() } }
                    }
                }
            }
            Section {
                Toggle("Settings_MacContacts", isOn: $model.settings.macContacts)
                Text("Settings_MacContactsHint_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                if model.settings.macContacts && model.macContactCount > 0 {
                    Text(verbatim: localized("Settings_MacContactsCount_Mac", String(model.macContactCount)))
                        .font(.caption).foregroundStyle(.secondary)
                }
                if model.macContactsDenied {
                    HStack {
                        Text("Settings_MacContactsDenied_Mac").font(.caption).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                        Spacer()
                        Button("Settings_OpenSystemSettings") {
                            if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Contacts") {
                                NSWorkspace.shared.open(url)
                            }
                        }
                        .controlSize(.small)
                    }
                }
            }
            Section("Settings_Privacy") {
                LabeledContent {
                    Button("Settings_ShowRecordings_Mac") { model.showRecordings() }
                } label: {
                    Text("Settings_Recordings_Mac")
                    Text("Settings_RecordingsHint_Mac")
                }
                LabeledContent("Settings_ClearHistory") {
                    Button("Settings_ClearHistoryButton", role: .destructive) { confirmClear = true }
                        .disabled(model.history.isEmpty)
                }
            }
        }
        .formStyle(.grouped)
        .confirmationDialog(Text("Settings_ClearHistory"), isPresented: $confirmClear) {
            Button("Settings_ClearHistoryButton", role: .destructive) { model.clearHistory() }
        }
        .onAppear(perform: refresh)
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in refresh() }
    }

    private func refresh() {
        startAtLogin = LoginItem.isEnabled
        needsApproval = LoginItem.needsApproval
        isDefault = CallLinkHandler.isDefault
    }
}

struct AudioSettingsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var micLevel = 0.0
    private let levelTimer = Timer.publish(every: 0.1, on: .main, in: .common).autoconnect()

    var body: some View {
        Form {
            Section {
                devicePicker("Settings_Microphone", selection: $model.settings.inputDeviceUID, devices: model.audioDevices.filter(\.hasInput))
                LabeledContent("Settings_MicLevel") {
                    ProgressView(value: micLevel).frame(maxWidth: 220)
                }
                Toggle("Settings_EchoCancel", isOn: $model.settings.echoCancellation)
                Text("Settings_EchoCancelHint_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                devicePicker("Settings_Speaker", selection: $model.settings.outputDeviceUID, devices: model.audioDevices.filter(\.hasOutput))
                Toggle("Settings_KeypadTones", isOn: $model.settings.keypadTones)
                Toggle("Settings_CallWaiting", isOn: $model.settings.callWaiting)
                Text("Settings_CallWaitingHint_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Section {
                HStack {
                    Text("Settings_EchoTestHint_Mac").font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    if model.echoTestRunning {
                        Button("Settings_EchoTestStop_Mac") { model.stopEchoTest() }
                    } else {
                        Button("Settings_TestEcho") { model.startEchoTest() }
                            .disabled(model.call != nil || model.otherCall != nil)
                    }
                }
                if model.echoTestFailed {
                    Text("Settings_EchoTestFailed_Mac").font(.caption).foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                }
                if model.microphoneDenied {
                    HStack {
                        Text("Settings_MicDenied_Mac").font(.caption).foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                        Spacer()
                        Button("Settings_OpenSystemSettings") {
                            if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Microphone") {
                                NSWorkspace.shared.open(url)
                            }
                        }
                        .controlSize(.small)
                    }
                }
            }
            Section {
                devicePicker("Settings_Ringer", selection: $model.settings.ringerDeviceUID, devices: model.audioDevices.filter(\.hasOutput))
                Text("Settings_RingerHint").font(.caption).foregroundStyle(.secondary)
                Toggle("Settings_RingBoth", isOn: $model.settings.ringOnBothDevices)
                Text("Settings_RingBothHint_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                Picker("Settings_Ringtone", selection: $model.settings.ringtone) {
                    ForEach(ToneSynth.ringtoneIds, id: \.self) { id in
                        Text(LocalizedStringKey("Ringtone_" + id)).tag(id)
                    }
                }
                LabeledContent("Settings_RingerVolume") {
                    Slider(value: $model.settings.ringerVolume, in: 0...1)
                }
                HStack {
                    Spacer()
                    Button("Settings_TestRinger") { model.testRinger() }
                }
            }
        }
        .formStyle(.grouped)
        .onReceive(levelTimer) { _ in
            let level = model.microphoneLevel()
            if level != micLevel { micLevel = level }
        }
        .onDisappear { model.stopEchoTest() }   // the test never runs on with the settings window closed
    }

    private func devicePicker(_ title: LocalizedStringKey, selection: Binding<String?>, devices: [AudioDevice]) -> some View {
        Picker(title, selection: selection) {
            Text("Audio_SystemDefault_Mac").tag(String?.none)
            ForEach(devices) { d in
                Text(verbatim: d.name).tag(String?.some(d.uid))
            }
            // A chosen device that is unplugged now stays chosen (the system default plays meanwhile), so it is not lost.
            if let uid = selection.wrappedValue, !devices.contains(where: { $0.uid == uid }) {
                Text("Audio_Disconnected").tag(String?.some(uid))
            }
        }
    }
}

/// "Settings…" in the menu bar menu. The window is brought to the front: a menu bar click does not activate the app.
struct SettingsMenuButton: View {
    var body: some View {
        if #available(macOS 14.0, *) {
            OpenSettingsButton()
        } else {
            Button("Menu_Settings") {
                NSApp.activate(ignoringOtherApps: true)
                NSApp.sendAction(Selector(("showSettingsWindow:")), to: nil, from: nil)
            }
        }
    }
}

@available(macOS 14.0, *)
private struct OpenSettingsButton: View {
    @Environment(\.openSettings) private var openSettings

    var body: some View {
        Button("Menu_Settings") {
            NSApp.activate(ignoringOtherApps: true)
            openSettings()
        }
    }
}
