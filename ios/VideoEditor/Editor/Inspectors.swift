import SwiftUI
import UniformTypeIdentifiers

/// All controls edit a value-type draft. Only Done invokes the engine-facing callback.
@MainActor
struct ClipInspector: View {
    let clip: TimelineClip
    let onApply: (ClipStyle, Double) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var style: ClipStyle
    @State private var speed: Double
    @State private var tab = ClipInspectorTab.timing

    init(clip: TimelineClip, onApply: @escaping (ClipStyle, Double) -> Void) {
        self.clip = clip
        self.onApply = onApply
        _style = State(initialValue: clip.style)
        _speed = State(initialValue: clip.speed)
    }

    private var sourceDuration: Double { max(0, clip.sourceOut - clip.sourceIn) }
    private var draftDuration: Double { sourceDuration / max(0.25, speed) }
    private var fadeLimit: Double { max(0.01, draftDuration) }

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                InspectorTabs(selection: $tab)
                Form {
                    switch tab {
                    case .timing: timingControls
                    case .image: imageControls
                    case .fades: fadeControls
                    case .audio: audioControls
                    case .title: titleControls
                    }
                    Section {
                        Button("Reset clip style and speed", role: .destructive) {
                            style = ClipStyle()
                            speed = 1
                        }
                        .accessibilityHint("Resets this draft only. Choose Done to apply the reset.")
                    } footer: {
                        Text("Changes are applied together when you choose Done. Cancel leaves the clip unchanged.")
                    }
                }
                .scrollContentBackground(.hidden)
            }
            .background(InspectorTheme.background)
            .navigationTitle("Clip settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") {
                        var appliedStyle = style
                        appliedStyle.fadeIn = min(max(0, style.fadeIn), draftDuration)
                        appliedStyle.fadeOut = min(max(0, style.fadeOut), draftDuration)
                        appliedStyle.audioFadeIn = min(max(0, style.audioFadeIn), draftDuration)
                        appliedStyle.audioFadeOut = min(max(0, style.audioFadeOut), draftDuration)
                        onApply(appliedStyle, speed)
                        dismiss()
                    }
                    .fontWeight(.semibold)
                    .accessibilityHint("Applies all clip settings and closes the inspector.")
                }
            }
        }
        .tint(InspectorTheme.mint)
        .preferredColorScheme(.dark)
    }

    private var timingControls: some View {
        Section {
            LabeledContent("Source duration", value: seconds(sourceDuration))
            LabeledContent("Timeline duration", value: seconds(draftDuration))
                .accessibilityHint("Duration after applying the selected playback speed.")
            Picker("Playback speed", selection: $speed) {
                ForEach(ClipStyle.speeds, id: \.self) { value in
                    Text("\(value.formatted(.number.precision(.fractionLength(0...2))))×")
                        .tag(value)
                }
            }
        } header: {
            Text("Duration & speed")
        } footer: {
            Text("Speed changes timeline duration without changing the source trim. Use the timeline to trim the clip.")
        }
    }

    @ViewBuilder private var imageControls: some View {
        Section("Filter") {
            Picker("Filter", selection: $style.filter) {
                ForEach(ClipFilter.allCases, id: \.self) { filter in
                    Text(filter.rawValue.capitalized).tag(filter)
                }
            }
        }
        Section("Color correction") {
            InspectorSlider("Brightness", value: $style.brightness, range: -0.5...0.5, format: .decimal)
            InspectorSlider("Contrast", value: $style.contrast, range: 0.5...1.5, format: .decimal)
            InspectorSlider("Saturation", value: $style.saturation, range: 0...2, format: .decimal)
        }
        Section("Framing") {
            InspectorSlider("Zoom", value: $style.zoom, range: 1...3, format: .multiplier)
            Toggle("Fill canvas", isOn: $style.fill)
                .accessibilityHint("Fills the frame by cropping the edges instead of fitting the entire image.")
            Picker("Rotation", selection: $style.quarterTurns) {
                Text("0°").tag(0)
                Text("90°").tag(1)
                Text("180°").tag(2)
                Text("270°").tag(3)
            }
            Toggle("Mirror horizontally", isOn: $style.mirrored)
        }
    }

    private var fadeControls: some View {
        Section {
            InspectorSlider("Fade in", value: $style.fadeIn, range: 0...fadeLimit, format: .seconds)
            InspectorSlider("Fade out", value: $style.fadeOut, range: 0...fadeLimit, format: .seconds)
        } header: {
            Text("Picture fades")
        } footer: {
            Text("Fade from black at the start and to black at the end. Fade lengths are limited to the clip’s timeline duration when applied.")
        }
    }

    @ViewBuilder private var audioControls: some View {
        Section("Clip audio") {
            InspectorSlider("Volume", value: $style.volume, range: 0...1, format: .percent)
            Text("Set volume to 0% to mute the original clip audio.")
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
        Section("Audio fades") {
            InspectorSlider("Audio fade in", value: $style.audioFadeIn, range: 0...fadeLimit, format: .seconds)
            InspectorSlider("Audio fade out", value: $style.audioFadeOut, range: 0...fadeLimit, format: .seconds)
        }
    }

    private var titleControls: some View {
        Section {
            TextField("Title text", text: $style.title, axis: .vertical)
                .lineLimit(1...5)
                .accessibilityLabel("Clip title text")
            Picker("Title position", selection: $style.titlePosition) {
                ForEach(TitlePosition.allCases, id: \.self) { position in
                    Text(position.rawValue.capitalized).tag(position)
                }
            }
            .pickerStyle(.segmented)
            if !style.title.isEmpty {
                Button("Remove title", role: .destructive) { style.title = "" }
            }
        } header: {
            Text("Title overlay")
        } footer: {
            Text("Leave the title empty for no overlay. Position is relative to the project canvas.")
        }
    }

    private func seconds(_ value: Double) -> String {
        "\(value.formatted(.number.precision(.fractionLength(2)))) s"
    }
}

/// Music files may be copied during drafting, but project settings are committed only by Done.
@MainActor
struct ProjectInspector: View {
    let onApply: (ProjectSettings) -> Void

    @Environment(\.dismiss) private var dismiss
    @State private var draft: ProjectSettings
    @State private var tab = ProjectInspectorTab.canvas
    @State private var showsMusicImporter = false
    @State private var importTask: Task<Void, Never>?
    @State private var importID: UUID?
    @State private var importError: String?

    init(settings: ProjectSettings, onApply: @escaping (ProjectSettings) -> Void) {
        self.onApply = onApply
        _draft = State(initialValue: settings)
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                InspectorTabs(selection: $tab)
                Form {
                    switch tab {
                    case .canvas: canvasControls
                    case .music: musicControls
                    }
                }
                .scrollContentBackground(.hidden)
            }
            .background(InspectorTheme.background)
            .navigationTitle("Project settings")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") {
                        cancelMusicImport()
                        dismiss()
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") {
                        onApply(draft)
                        dismiss()
                    }
                    .fontWeight(.semibold)
                    .disabled(importID != nil || showsMusicImporter || !draft.isSupported)
                    .accessibilityHint("Applies project settings and closes the inspector.")
                }
            }
        }
        .tint(InspectorTheme.mint)
        .preferredColorScheme(.dark)
        .fileImporter(isPresented: $showsMusicImporter, allowedContentTypes: [.audio]) { result in
            switch result {
            case .success(let url): importMusic(at: url)
            case .failure(let error):
                if !isCancellation(error) { importError = error.localizedDescription }
            }
        }
        .alert("Couldn’t import music", isPresented: Binding(
            get: { importError != nil },
            set: { if !$0 { importError = nil } }
        )) {
            Button("OK", role: .cancel) { importError = nil }
        } message: {
            Text(importError ?? "Please choose another audio file.")
        }
        .onDisappear { cancelMusicImport() }
    }

    private var canvasControls: some View {
        Section {
            Picker("Canvas", selection: $draft.canvas) {
                ForEach(CanvasRatio.allCases, id: \.self) { canvas in
                    Text(canvasLabel(canvas)).tag(canvas)
                }
            }
            Picker("Resolution (short edge)", selection: $draft.shortEdge) {
                ForEach([720, 1080, 2160], id: \.self) { edge in
                    Text("\(edge) px").tag(edge)
                }
            }
            Picker("Frame rate", selection: $draft.fps) {
                ForEach([24, 25, 30, 60], id: \.self) { fps in
                    Text("\(fps) fps").tag(fps)
                }
            }
            LabeledContent("Output size", value: "\(draft.width) × \(draft.height) px")
        } header: {
            Text("Canvas & output")
        } footer: {
            Text("Resolution sets the shorter edge of the canvas. Higher resolutions and frame rates take longer to export. Changes apply only when you choose Done.")
        }
    }

    @ViewBuilder private var musicControls: some View {
        Section {
            if let soundtrack = draft.music {
                LabeledContent("Soundtrack") {
                    Text(soundtrack.name)
                        .multilineTextAlignment(.trailing)
                        .textSelection(.enabled)
                }
            } else {
                Label("No soundtrack", systemImage: "music.note")
                    .foregroundStyle(.secondary)
            }
            Button {
                showsMusicImporter = true
            } label: {
                Label(draft.music == nil ? "Import music" : "Replace music", systemImage: "folder")
            }
            .disabled(importID != nil)
            if importID != nil {
                HStack {
                    ProgressView()
                    Text("Importing music…")
                }
                .accessibilityElement(children: .combine)
                Button("Cancel music import", role: .cancel) { cancelMusicImport() }
            }
            if draft.music != nil {
                Button("Remove soundtrack", role: .destructive) {
                    cancelMusicImport()
                    draft.music = nil
                }
            }
        } header: {
            Text("Background music")
        } footer: {
            Text("Music starts at the beginning and loops to cover the project, then ends with the timeline. It mixes with the original clip audio. Cancel keeps the previously applied soundtrack.")
        }
        Section("Mix") {
            InspectorSlider("Music volume", value: $draft.musicVolume, range: 0...1, format: .percent)
                .disabled(draft.music == nil)
        }
    }

    private func importMusic(at url: URL) {
        cancelMusicImport()
        let id = UUID()
        importID = id
        importTask = Task { @MainActor in
            do {
                // MediaStore owns the security-scoped URL lifecycle and copies the file.
                let soundtrack = try await MediaStore.importSoundtrack(at: url)
                try Task.checkCancellation()
                guard importID == id else { return }
                draft.music = soundtrack
                importID = nil
                importTask = nil
            } catch {
                guard importID == id else { return }
                importID = nil
                importTask = nil
                if !isCancellation(error) { importError = error.localizedDescription }
            }
        }
    }

    private func cancelMusicImport() {
        // Invalidate first: even a non-cooperative importer cannot update this draft later.
        importID = nil
        importTask?.cancel()
        importTask = nil
        showsMusicImporter = false
    }

    private func isCancellation(_ error: Error) -> Bool {
        let cocoaError = error as NSError
        return error is CancellationError ||
            (cocoaError.domain == NSCocoaErrorDomain && cocoaError.code == NSUserCancelledError)
    }

    private func canvasLabel(_ canvas: CanvasRatio) -> String {
        switch canvas {
        case .landscape: return "Landscape · 16:9"
        case .portrait: return "Portrait · 9:16"
        case .square: return "Square · 1:1"
        case .feed: return "Feed · 4:5"
        }
    }
}

private enum InspectorTheme {
    static let background = Color(white: 0.075)
    static let mint = Color(red: 0.40, green: 0.94, blue: 0.76)
}

private protocol InspectorTab: CaseIterable, Hashable {
    var label: String { get }
}

private enum ClipInspectorTab: String, InspectorTab {
    case timing, image, fades, audio, title
    var label: String {
        switch self {
        case .timing: return "Timing"
        case .image: return "Image"
        case .fades: return "Fades"
        case .audio: return "Audio"
        case .title: return "Title"
        }
    }
}

private enum ProjectInspectorTab: String, InspectorTab {
    case canvas, music
    var label: String { self == .canvas ? "Canvas" : "Music" }
}

private struct InspectorTabs<Tab: InspectorTab>: View {
    @Binding var selection: Tab

    var body: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                ForEach(Array(Tab.allCases), id: \.self) { tab in
                    Button { selection = tab } label: {
                        Text(tab.label)
                            .font(.subheadline.weight(.semibold))
                            .padding(.horizontal, 16)
                            .frame(minHeight: 44)
                            .background(selection == tab ? InspectorTheme.mint : Color(white: 0.16), in: Capsule())
                            .foregroundStyle(selection == tab ? Color.black : Color.white)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("\(tab.label) settings")
                    .accessibilityAddTraits(selection == tab ? .isSelected : [])
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
        }
    }
}

private struct InspectorSlider: View {
    enum ValueFormat { case decimal, multiplier, percent, seconds }

    let title: String
    @Binding var value: Double
    let range: ClosedRange<Double>
    let format: ValueFormat

    init(_ title: String, value: Binding<Double>, range: ClosedRange<Double>, format: ValueFormat) {
        self.title = title
        _value = value
        self.range = range
        self.format = format
    }

    private var formattedValue: String {
        switch format {
        case .decimal: return value.formatted(.number.precision(.fractionLength(2)))
        case .multiplier: return "\(value.formatted(.number.precision(.fractionLength(2))))×"
        case .percent: return value.formatted(.percent.precision(.fractionLength(0)))
        case .seconds: return "\(value.formatted(.number.precision(.fractionLength(2)))) s"
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            LabeledContent(title, value: formattedValue)
                .monospacedDigit()
                .accessibilityHidden(true)
            Slider(value: $value, in: range, step: 0.01) {
                Text(title)
            }
            .accessibilityLabel(title)
            .accessibilityValue(formattedValue)
        }
        .padding(.vertical, 4)
    }
}
