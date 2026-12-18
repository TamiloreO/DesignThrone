import Photos
import SwiftUI

struct ProjectBrowser: View {
    @ObservedObject var model: EditorModel
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var action: LibraryAction?
    @State private var removing: ProjectEntry?

    private enum LibraryAction: String {
        case create = "New project"
        case rename = "Rename project"
        case copy = "Duplicate project"
    }

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Button("New project", systemImage: "plus") { name = ""; action = .create }
                    if model.ready {
                        Button("Rename current", systemImage: "pencil") { name = model.library.current.name; action = .rename }
                        Button("Duplicate current", systemImage: "square.on.square") {
                            name = model.library.current.name + " copy"
                            action = .copy
                        }
                    }
                }
                Section("On this device") {
                    ForEach(model.library.projects) { entry in
                        let current = model.ready && entry.id == model.library.active
                        Button {
                            dismiss()
                            if !current { Task { await model.open(entry) } }
                        } label: {
                            HStack {
                                Image(systemName: current ? "checkmark.circle.fill" : "film")
                                Text(entry.name).foregroundStyle(.primary)
                                Spacer()
                            }
                        }
                        .swipeActions {
                            if entry.id != model.library.active {
                                Button("Delete", role: .destructive) { removing = entry }
                            }
                        }
                    }
                }
            }
            .navigationTitle("Projects")
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Close") { dismiss() } } }
            .alert(action?.rawValue ?? "Project", isPresented: Binding(get: { action != nil }, set: { if !$0 { action = nil } }), presenting: action) { choice in
                TextField("Project name", text: $name)
                Button("Cancel", role: .cancel) {}
                Button("Save") {
                    dismiss()
                    let title = name
                    if choice == .rename { model.rename(title) }
                    else { Task { await model.create(name: title, duplicate: choice == .copy) } }
                }.disabled(name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
            .confirmationDialog("Delete project?", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }), titleVisibility: .visible, presenting: removing) { entry in
                Button("Delete \(entry.name)", role: .destructive) { model.delete(entry) }
                Button("Cancel", role: .cancel) {}
            } message: { _ in Text("This permanently removes the edit. Shared source files are kept.") }
        }
    }
}

struct ExportOptions: View {
    @ObservedObject var model: EditorModel
    @Environment(\.dismiss) private var dismiss
    var body: some View {
        NavigationStack {
            Form {
                Section("MP4 video") {
                    LabeledContent("Duration", value: timecode(model.duration))
                    LabeledContent("Size", value: "\(model.settings.width) × \(model.settings.height)")
                    LabeledContent("Frame rate", value: "\(model.fps) fps")
                }
                Section {
                    Button("Export video", systemImage: "square.and.arrow.up") {
                        dismiss()
                        model.exportProject()
                    }
                } footer: {
                    Text("Keep DesignThrone open until export finishes. Change resolution and frame rate in Canvas & music.")
                }
            }
            .navigationTitle("Export").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } } }
        }.presentationDetents([.medium, .large])
    }
}

struct ExportSheet: View {
    let url: URL
    @Environment(\.dismiss) private var dismiss
    @State private var saved = false
    @State private var saving = false
    @State private var failure: String?

    var body: some View {
        NavigationStack {
            VStack(spacing: 20) {
                Image(systemName: "checkmark.circle.fill").font(.system(size: 48)).foregroundStyle(.mint)
                Text("Export finished").font(.title2.bold())
                Button {
                    saving = true
                    Task { await saveToPhotos() }
                } label: {
                    Label(saved ? "Saved to Photos" : (saving ? "Saving…" : "Save to Photos"), systemImage: "photo")
                }.buttonStyle(.borderedProminent).disabled(saved || saving)
                ShareLink(item: url) { Label("Share or save to Files", systemImage: "square.and.arrow.up") }
                if let failure { Text(failure).foregroundStyle(.secondary).font(.callout) }
            }.multilineTextAlignment(.center).padding()
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() }.disabled(saving) } }
            .interactiveDismissDisabled(saving)
        }
    }

    private func saveToPhotos() async {
        defer { saving = false }
        failure = nil
        let permission = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
        guard permission == .authorized || permission == .limited else {
            failure = "Allow adding videos in Settings, or use Share to save to Files."
            return
        }
        let source = url
        do {
            try await PHPhotoLibrary.shared().performChanges {
                PHAssetCreationRequest.forAsset().addResource(with: .video, fileURL: source, options: nil)
            }
            saved = true
        } catch { failure = error.localizedDescription }
    }
}
