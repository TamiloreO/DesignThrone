import SwiftUI
import UniformTypeIdentifiers

struct CaptionEditor: View {
    @ObservedObject var model: EditorModel
    @Environment(\.dismiss) private var dismiss
    @State private var draft: String
    @State private var showingFiles = false
    @State private var error: String?
    @State private var newLine = ""
    @State private var shareURL: URL?

    init(model: EditorModel) {
        self.model = model
        _draft = State(initialValue: CaptionCue.srt(model.settings.captions ?? []))
    }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack {
                        TextField("Caption at \(timecode(model.playhead))", text: $newLine)
                        Button("Add") { addCue() }.disabled(newLine.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    }
                } footer: { Text("Add up to two seconds of text at the playhead, then adjust the times below. Captions stay at their project times when you move clips.") }
                Section("SubRip text") {
                    TextEditor(text: $draft)
                        .font(.callout.monospaced()).frame(minHeight: 220)
                        .autocorrectionDisabled().textInputAutocapitalization(.never)
                        .accessibilityLabel("Edit caption times and text")
                        .onChange(of: draft) { _, _ in shareURL = nil }
                    Button("Import SRT", systemImage: "folder") { showingFiles = true }
                    if let shareURL {
                        ShareLink(item: shareURL) { Label("Share SRT", systemImage: "square.and.arrow.up") }
                    } else {
                        Button("Prepare SRT file", systemImage: "doc.text") { prepareFile() }.disabled(draft.isEmpty)
                    }
                    Button("Clear draft", role: .destructive) { draft = "" }.disabled(draft.isEmpty)
                }
                Section { Text("Done burns the captions into preview and export. Use top or center titles to keep the bottom clear. Only UTF-8 plain text is supported.").font(.footnote) }
            }
            .navigationTitle("Captions").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button("Done") { apply() } }
            }
            .fileImporter(isPresented: $showingFiles, allowedContentTypes: [.data]) { result in
                do {
                    let url = try result.get()
                    let scoped = url.startAccessingSecurityScopedResource()
                    defer { if scoped { url.stopAccessingSecurityScopedResource() } }
                    let handle = try FileHandle(forReadingFrom: url)
                    defer { try? handle.close() }
                    guard let data = try handle.read(upToCount: 300_001), let text = String(data: data, encoding: .utf8) else {
                        throw CaptionError("Choose a UTF-8 SRT file.")
                    }
                    let cues = try CaptionCue.parse(text)
                    guard !cues.isEmpty else { throw CaptionError("No captions found.") }
                    draft = CaptionCue.srt(cues)
                } catch { self.error = error.localizedDescription }
            }
            .alert("Check captions", isPresented: Binding(get: { error != nil }, set: { if !$0 { error = nil } })) {
                Button("OK", role: .cancel) {}
            } message: { Text(error ?? "") }
        }
    }

    private func addCue() {
        do {
            var cues = try CaptionCue.parse(draft)
            let start = Int((model.playhead * 1000).rounded())
            let limit = Int((model.duration * 1000).rounded())
            let next = cues.first { $0.start > start }?.start ?? limit
            let end = min(start + 2000, next, limit)
            guard end > start, !cues.contains(where: { $0.start <= start && $0.end > start }) else {
                throw CaptionError("Move the playhead to a gap before the end of the project.")
            }
            cues.append(CaptionCue(start: start, end: end, text: newLine))
            draft = CaptionCue.srt(cues.sorted { $0.start < $1.start })
            newLine = ""
        } catch { self.error = error.localizedDescription }
    }

    private func prepareFile() {
        do {
            let text = try CaptionCue.srt(CaptionCue.parse(draft))
            let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".srt")
            try text.write(to: url, atomically: true, encoding: .utf8)
            shareURL = url
        } catch { self.error = error.localizedDescription }
    }

    private func apply() {
        do {
            guard newLine.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { throw CaptionError("Tap Add or clear the new caption first.") }
            let cues = try CaptionCue.parse(draft)
            var settings = model.settings
            settings.captions = cues.isEmpty ? nil : cues
            model.configure(settings)
            dismiss()
        } catch { self.error = error.localizedDescription }
    }
}
