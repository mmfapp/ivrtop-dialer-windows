import IVRTOPCore
import SwiftUI

/// The account editor: what the user may change on the Mac (Windows AccountEditorDialog without the connection
/// details, which come from the setup link). Server and user are shown read-only.
struct AccountEditorView: View {
    @EnvironmentObject private var model: AppModel
    let account: SipAccount
    @State private var edit: AccountEdit
    @State private var problem: AccountEdit.Problem?

    init(account: SipAccount) {
        self.account = account
        _edit = State(initialValue: AccountEdit(account))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("AccountEditor.Title").font(.title3.bold())
            Text(verbatim: "\(account.username)@\(account.domain)")
                .font(.callout.monospaced())
                .foregroundStyle(.secondary)
                .ltr()
            Form {
                TextField("AccountEditor_DisplayName", text: $edit.displayName,
                          prompt: Text("AccountEditor_DisplayName.PlaceholderText"))
                TextField("AccountEditor_PhoneNumber", text: $edit.phoneNumber)
                    .ltr()
                TextField("AccountEditor_Voicemail", text: $edit.voicemailNumber,
                          prompt: Text(verbatim: "*97"))
                    .ltr()
                Picker("AccountEditor_DialFormat", selection: $edit.dialFormat) {
                    ForEach([DialNumberFormat.asTyped, .israeliLocal, .e164], id: \.self) { f in
                        Text(LocalizedStringKey("DialFormat_" + f.rawValue)).tag(f)
                    }
                }
                Picker("AccountEditor_Dtmf", selection: $edit.dtmfMode) {
                    ForEach(DtmfMode.allCases, id: \.self) { m in
                        Text(LocalizedStringKey("DtmfMode_" + m.rawValue)).tag(m)
                    }
                }
                Text("AccountEditor_DtmfHint_Mac").font(.caption).foregroundStyle(.secondary)
                TextField("AccountEditor_CallerIds", text: $edit.callerIds,
                          prompt: Text("AccountEditor_CallerIds.PlaceholderText"))
                    .ltr()
                Text("AccountEditor_CallerIds.Description").font(.caption).foregroundStyle(.secondary)
            }
            .formStyle(.grouped)
            if let problem {
                Text(LocalizedStringKey(problem.rawValue)).font(.caption).foregroundStyle(Brand.hangupRed)
            }
            HStack {
                Spacer()
                Button("Common_Cancel") { model.editingAccount = nil }
                    .keyboardShortcut(.cancelAction)
                Button("AccountEditor.PrimaryButtonText") {
                    problem = model.updateAccount(account.id, with: edit)
                    if problem == nil { model.editingAccount = nil }
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 420)
    }
}
