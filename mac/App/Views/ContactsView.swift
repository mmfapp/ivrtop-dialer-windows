import IVRTOPCore
import SwiftUI
import UniformTypeIdentifiers

/// The Contacts page of the main window: search, favourites first, call, edit, delete.
struct ContactsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var search = ""
    @State private var confirmDelete: Contact?

    private var shown: [Contact] {
        ContactBook.sorted(ContactBook.search(search, in: model.contacts))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                TextField("Contacts_Search", text: $search)
                    .textFieldStyle(.roundedBorder)
                Button { model.newContact() } label: { Image(systemName: "person.badge.plus") }
                    .help(Text("Contacts_Add"))
                    .accessibilityLabel(Text("Contacts_Add"))
                Menu {
                    Button("Contacts_Import") {
                        if let url = FilePanels.open([.vCard, .commaSeparatedText]) { model.importContacts(from: url) }
                    }
                    Divider()
                    Button("Contacts_ExportVcf") {
                        if let url = FilePanels.save(name: "contacts", type: .vCard) { model.exportContacts(to: url, vcard: true) }
                    }
                    .disabled(model.contacts.isEmpty)
                    Button("Contacts_ExportCsv") {
                        if let url = FilePanels.save(name: "contacts", type: .commaSeparatedText) {
                            model.exportContacts(to: url, vcard: false)
                        }
                    }
                    .disabled(model.contacts.isEmpty)
                } label: {
                    Image(systemName: "square.and.arrow.up.on.square")
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .help(Text("Contacts_Import") + Text(verbatim: " / ") + Text("Contacts_Export"))
                .accessibilityLabel(Text("Contacts_Import") + Text(verbatim: " / ") + Text("Contacts_Export"))
            }
            if shown.isEmpty {
                Text("Contacts_Empty")
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, minHeight: 120)
            } else {
                List(shown) { c in
                    ContactRow(contact: c) { confirmDelete = c }
                }
                .listStyle(.inset)
            }
        }
        .confirmationDialog(Text("Contacts_DeleteConfirmTitle"),
                            isPresented: Binding(get: { confirmDelete != nil }, set: { if !$0 { confirmDelete = nil } }),
                            presenting: confirmDelete) { c in
            Button("Contacts_Delete", role: .destructive) { model.deleteContact(c.id) }
        } message: { c in
            Text(verbatim: c.displayName)
        }
    }
}

struct ContactRow: View {
    @EnvironmentObject private var model: AppModel
    let contact: Contact
    let delete: () -> Void

    var body: some View {
        HStack(spacing: 10) {
            ContactAvatar(photo: contact.photo, initials: contact.initials, size: 32)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 4) {
                    Text(verbatim: contact.displayName).lineLimit(1)
                    if contact.isFavorite {
                        Image(systemName: "star.fill").font(.caption).foregroundStyle(.yellow)
                            .accessibilityLabel(Text("ContactEditor_Favorite"))
                    }
                }
                if let p = contact.phones.first {
                    (Text(LocalizedStringKey("PhoneLabel_" + p.label.rawValue)) + Text(verbatim: " \u{2066}\(p.number)\u{2069}"))
                        .font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 4)
            if let p = contact.phones.first {
                Button { model.callNumber(p.number, name: contact.displayName) } label: { Image(systemName: "phone.fill") }
                    .buttonStyle(.borderless)
                    .foregroundStyle(Brand.callGreen)
                    .help(Text("Contacts_Call"))
                    .accessibilityLabel(Text("Contacts_Call"))
                    .disabled(model.call != nil)
            }
        }
        .padding(.vertical, 2)
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { model.editingContact = contact }
        .contextMenu {
            ForEach(contact.phones, id: \.self) { p in
                Button {
                    model.callNumber(p.number, name: contact.displayName)
                } label: {
                    Text("Contacts_Call") + Text(verbatim: " \u{2066}\(p.number)\u{2069}")
                }
                .disabled(model.call != nil)
            }
            Button("Contacts_Edit") { model.editingContact = contact }
            Button("Contacts_ToggleFavorite") { model.toggleFavorite(contact.id) }
            Divider()
            Button("Contacts_Delete", role: .destructive, action: delete)
        }
    }
}

/// A contact's photo in a circle, else its initials (or a person symbol). Decorative: the name is next to it.
struct ContactAvatar: View {
    let photo: String?
    var initials: String?
    var size: CGFloat = 32

    var body: some View {
        Group {
            if let img = ContactPhotos.image(photo) {
                Image(nsImage: img).resizable().interpolation(.high).scaledToFill()
            } else {
                ZStack {
                    Circle().fill(Brand.ocean.opacity(0.15))
                    if let initials, !initials.isEmpty {
                        Text(verbatim: initials).font(.system(size: size * 0.4, weight: .semibold)).foregroundStyle(Brand.ocean)
                    } else {
                        Image(systemName: "person.fill").font(.system(size: size * 0.45)).foregroundStyle(Brand.ocean)
                    }
                }
            }
        }
        .frame(width: size, height: size)
        .clipShape(Circle())
        .accessibilityHidden(true)
    }
}

/// New / edit contact (a sheet of the main window).
struct ContactEditorView: View {
    @EnvironmentObject private var model: AppModel
    @State var contact: Contact
    @State private var invalid = false
    /// Photos stored while this editor was open: the ones not saved with the contact are deleted when it closes.
    @State private var picked: [String] = []
    @State private var saved = false
    @State private var photoError: LocalizedStringKey?
    @State private var importing = false

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("ContactEditor").font(.title3.bold())
            HStack(spacing: 12) {
                ContactAvatar(photo: contact.photo, initials: contact.initials, size: 64)
                VStack(alignment: .leading, spacing: 6) {
                    Button("ContactEditor_ChoosePhoto") { choosePhoto() }
                        .disabled(importing)
                    if contact.photo != nil {
                        Button("ContactEditor_RemovePhoto", role: .destructive) { contact.photo = nil }
                            .buttonStyle(.link)
                    }
                    if let photoError {
                        Text(photoError).font(.caption).foregroundStyle(Brand.hangupRed)
                    }
                }
            }
            Form {
                TextField("ContactEditor_FirstName", text: $contact.firstName)
                TextField("ContactEditor_LastName", text: $contact.lastName)
                TextField("ContactEditor_Company", text: optional($contact.company))
                Section("ContactEditor_Phones") {
                    ForEach(contact.phones.indices, id: \.self) { i in
                        HStack {
                            Picker("", selection: phone(i).label) {
                                ForEach(PhoneLabel.allCases, id: \.self) { l in
                                    Text(LocalizedStringKey("PhoneLabel_" + l.rawValue)).tag(l)
                                }
                            }
                            .labelsHidden()
                            .fixedSize()
                            TextField("", text: phone(i).number)
                                .ltr()
                            Button(role: .destructive) {
                                if i < contact.phones.count { contact.phones.remove(at: i) }
                            } label: { Image(systemName: "minus.circle") }
                                .buttonStyle(.borderless)
                                .help(Text("Common_Delete"))
                                .accessibilityLabel(Text("Common_Delete"))
                        }
                    }
                    Button("ContactEditor_AddPhone") { contact.phones.append(ContactPhone(number: "")) }
                        .disabled(contact.phones.count >= ContactBook.maxPhones)
                }
                TextField("ContactEditor_Email", text: optional($contact.email))
                    .ltr()
                TextField("ContactEditor_Notes", text: optional($contact.notes), axis: .vertical)
                    .lineLimit(2...5)
                Toggle("ContactEditor_Favorite", isOn: $contact.isFavorite)
            }
            .formStyle(.grouped)
            if invalid {
                Text("Contacts_Invalid").font(.caption).foregroundStyle(Brand.hangupRed)
            }
            HStack {
                Spacer()
                Button("Common_Cancel") { model.editingContact = nil }
                    .keyboardShortcut(.cancelAction)
                Button("ContactEditor_Save") {
                    if model.saveContact(contact) {
                        saved = true
                        model.editingContact = nil
                    } else {
                        invalid = true
                    }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(importing)
            }
        }
        .padding(20)
        .frame(width: 420)
        .frame(minHeight: 540)
        .onDisappear {
            // Cancelled: every photo picked here goes. Saved: all but the one the contact keeps (the old one is the model's).
            let keep = saved ? contact.photo : nil
            for name in picked where name != keep { ContactPhotos.delete(name) }
        }
    }

    /// Open panel, then the picture is read and stored off the main thread (a large photo takes a moment).
    private func choosePhoto() {
        guard let url = FilePanels.open([.image]) else { return }
        importing = true
        photoError = nil
        Task { @MainActor in
            let result = await Task.detached(priority: .userInitiated) { () -> Result<String, Error> in
                Result { try ContactPhotos.importPhoto(from: url) }
            }.value
            importing = false
            switch result {
            case .success(let name):
                picked.append(name)
                contact.photo = name
            case .failure(let e as ContactPhotos.Failure) where e == .tooLarge:
                photoError = "ContactEditor_PhotoTooLarge"
            case .failure:
                photoError = "ContactEditor_PhotoUnreadable"
            }
        }
    }

    /// A binding to one phone row that survives the row being removed while SwiftUI still holds it.
    private func phone(_ i: Int) -> Binding<ContactPhone> {
        Binding(get: { i < contact.phones.count ? contact.phones[i] : ContactPhone(number: "") },
                set: { v in if i < contact.phones.count { contact.phones[i] = v } })
    }

    /// An optional text field: empty = nil.
    private func optional(_ b: Binding<String?>) -> Binding<String> {
        Binding(get: { b.wrappedValue ?? "" }, set: { b.wrappedValue = $0.isEmpty ? nil : $0 })
    }
}
