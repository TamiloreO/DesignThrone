import AVFoundation
import UIKit
import PhotosUI
import SwiftUI
import Combine
import UniformTypeIdentifiers

struct EditorView: View {
    @StateObject private var model = EditorModel()
    @State private var pickerItems: [PhotosPickerItem] = []
    @State private var showPhotos = false
    @State private var showFiles = false
    @State private var replacement: UInt64?
    @State private var sheet: Panel?
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.verticalSizeClass) private var verticalSize

    private enum Panel: String, Identifiable {
        case library, clip, project, captions, export
        var id: String { rawValue }
    }

    var body: some View {
        NavigationStack {
            workspace
                .background(Color(white: 0.055).ignoresSafeArea())
                .navigationTitle(model.library.current.name)
                .navigationBarTitleDisplayMode(.inline)
                .toolbar { toolbarContent }
                .disabled(model.isBusy)
                .overlay { if let status = model.busy { busyView(status) } }
        }
        .preferredColorScheme(.dark)
        .tint(.mint)
        .sheet(item: $sheet) { panel in panelView(panel).tint(.mint) }
        .sheet(item: $model.output) { ExportSheet(url: $0.url).tint(.mint) }
        .alert("DesignThrone", isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) {
            Button("OK", role: .cancel) {}
        } message: { Text(model.errorMessage ?? "") }
        .photosPicker(isPresented: $showPhotos, selection: $pickerItems, maxSelectionCount: 30,
                      selectionBehavior: .ordered, matching: .videos, preferredItemEncoding: .current)
        .onChange(of: pickerItems) { _, items in
            guard !items.isEmpty else { return }
            pickerItems = []
            Task { await model.importItems(items) }
        }
        .fileImporter(isPresented: $showFiles, allowedContentTypes: [.movie], allowsMultipleSelection: replacement == nil) { result in
            do {
                let files = try result.get()
                if let id = replacement, let url = files.first {
                    Task { await model.relink(id, url: url) }
                } else { Task { await model.importFiles(files) } }
            } catch { model.report(error) }
        }
        .onAppear { model.startClock() }
        .onDisappear { model.stopClock() }
        .task { await model.restoreLastProject() }
        .onReceive(NotificationCenter.default.publisher(for: AVPlayerItem.didPlayToEndTimeNotification)) { model.playbackEnded($0) }
        .onReceive(NotificationCenter.default.publisher(for: AVPlayerItem.failedToPlayToEndTimeNotification)) { note in
            if let item = note.object as? AVPlayerItem, item === model.player.currentItem {
                model.pause()
                model.errorMessage = item.error?.localizedDescription ?? "Playback failed. Check that the source is supported."
            }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase != .active { model.pause(); model.saveNow() }
        }
    }

    @ViewBuilder private var workspace: some View {
        if verticalSize == .compact && !model.clips.isEmpty {
            HStack(spacing: 0) {
                preview
                ScrollView { editingTools }.frame(maxWidth: 440)
            }
        } else {
            VStack(spacing: 0) {
                preview
                if !model.clips.isEmpty { editingTools }
            }
        }
    }

    @ViewBuilder private func panelView(_ panel: Panel) -> some View {
        switch panel {
        case .library: ProjectBrowser(model: model)
        case .clip:
            if let clip = model.selectedClipValue {
                ClipInspector(clip: clip) { style, speed in model.configure(clip, style: style, speed: speed) }
            }
        case .project: ProjectInspector(settings: model.settings) { model.configure($0) }
        case .captions: CaptionEditor(model: model)
        case .export: ExportOptions(model: model)
        }
    }

    private func present(_ panel: Panel) {
        model.pause()
        sheet = panel
    }

    @ToolbarContentBuilder private var toolbarContent: some ToolbarContent {
        ToolbarItem(placement: .topBarLeading) {
            Button("Projects", systemImage: "folder") { present(.library) }
                .disabled(model.isBusy)
        }
        ToolbarItemGroup(placement: .topBarTrailing) {
            Menu {
                Button("Photos", systemImage: "photo.on.rectangle.angled") { model.pause(); showPhotos = true }
                Button("Files", systemImage: "folder") { importFiles() }
            } label: { Label("Add video", systemImage: "plus") }
            .disabled(!model.ready || model.isBusy)
            Button("Export", systemImage: "square.and.arrow.up") { present(.export) }
                .disabled(model.clips.isEmpty || model.isBusy || model.missingMedia)
        }
    }

    private func importFiles(replacing id: UInt64? = nil) {
        model.pause()
        replacement = id
        showFiles = true
    }

    private var preview: some View {
        ZStack {
            Color.black
            if !model.ready && !model.isBusy {
                ContentUnavailableView {
                    Label("Project unavailable", systemImage: "folder.badge.questionmark")
                } description: {
                    Text("The last project could not be opened. Its file has not been replaced.")
                } actions: {
                    Button("Retry") { Task { await model.restoreLastProject() } }
                    Button("Other projects") { present(.library) }
                }
            } else if model.clips.isEmpty && model.ready {
                ScrollView {
                    VStack(spacing: 18) {
                        Image(systemName: "film.stack").font(.system(size: 45)).foregroundStyle(.mint)
                        Text("Start your edit").font(.title2.bold())
                        Text("Add videos in the order you want them to play.")
                            .foregroundStyle(.secondary).multilineTextAlignment(.center)
                        Button { showPhotos = true } label: {
                            Label("Choose from Photos", systemImage: "photo.stack")
                        }.buttonStyle(.borderedProminent).controlSize(.large)
                        Button("Browse Files") { importFiles() }.buttonStyle(.bordered)
                    }.padding(24).frame(maxWidth: .infinity)
                }.defaultScrollAnchor(.center)
            } else if model.missingMedia {
                ScrollView {
                    VStack(spacing: 10) {
                        Label("Footage unavailable", systemImage: "exclamationmark.triangle").font(.headline)
                        Text("Restore the original file for all projects using it, or select and remove the missing clip.")
                            .font(.callout).foregroundStyle(.secondary)
                        if let clip = model.clips.first(where: { model.assets[$0.media] == nil }) {
                            Button("Find original in Files") { importFiles(replacing: clip.media) }.buttonStyle(.bordered)
                            Button("Select missing clip") { model.select(clip.id) }
                        }
                    }.multilineTextAlignment(.center).padding()
                }.defaultScrollAnchor(.center)
            } else {
                PlayerSurface(player: model.player)
                    .contentShape(Rectangle()).onTapGesture { model.togglePlayback() }
                    .accessibilityHidden(true)
                if model.previewPending { ProgressView() }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var editingTools: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Text(timecode(model.playhead)).foregroundStyle(.mint)
                Slider(value: Binding(get: { model.playhead }, set: { model.seek(to: $0) }), in: 0...max(model.duration, 0.001))
                    .accessibilityLabel("Playhead").accessibilityValue(timecode(model.playhead))
                Text(timecode(model.duration)).foregroundStyle(.secondary)
            }
            .font(.caption.monospacedDigit()).padding(.horizontal, 14)
            HStack(spacing: 0) {
                transport("Undo", "arrow.uturn.backward", model.canUndo, model.undo).keyboardShortcut("z")
                transport("Redo", "arrow.uturn.forward", model.canRedo, model.redo).keyboardShortcut("z", modifiers: [.command, .shift])
                Spacer(minLength: 0)
                transport("Previous frame", "backward.frame", model.playhead > 0) { model.seek(to: model.playhead - model.frame) }
                transport(model.isPlaying ? "Pause" : "Play", model.isPlaying ? "pause.fill" : "play.fill",
                          !model.previewPending && !model.missingMedia, model.togglePlayback)
                    .keyboardShortcut(.space, modifiers: [])
                transport("Next frame", "forward.frame", model.playhead < model.duration) { model.seek(to: model.playhead + model.frame) }
                Spacer(minLength: 0)
                transport("Cut at playhead", "scissors", model.splitCandidate != nil, model.splitAtPlayhead).keyboardShortcut("b")
                transport("Delete selected clip", "trash", model.selectedClip != nil, model.removeSelected).keyboardShortcut(.delete, modifiers: [])
            }.padding(.horizontal, 6)
            TimelineView(model: model)
            Divider()
            toolStrip
        }
    }

    private var toolStrip: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 5) {
                tool("Edit clip", "slider.horizontal.3") { present(.clip) }
                tool("Canvas & music", "music.note.tv") { present(.project) }
                tool("Captions", "captions.bubble") { present(.captions) }
                tool("Duplicate", "plus.square.on.square", model.duplicateSelected)
                tool("Earlier", "arrow.left.to.line") { model.reorder(-1) }.disabled((model.selectionIndex ?? 0) == 0)
                tool("Later", "arrow.right.to.line") { model.reorder(1) }.disabled((model.selectionIndex ?? 0) >= model.clips.count - 1)
                tool("Trim in", "arrow.right.to.line") { model.trimStart(by: model.frame) }
                tool("Extend in", "arrow.left") { model.trimStart(by: -model.frame) }
                tool("Trim out", "arrow.left.to.line") { model.trimEnd(by: -model.frame) }
                tool("Extend out", "arrow.right") { model.trimEnd(by: model.frame) }
            }.padding(.horizontal, 8).padding(.vertical, 7)
        }
    }

    private func transport(_ title: String, _ icon: String, _ enabled: Bool, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: icon).font(.body.weight(.medium)).frame(width: 43, height: 44).contentShape(Rectangle())
        }.disabled(!enabled).accessibilityLabel(title)
    }

    private func tool(_ title: String, _ icon: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(spacing: 6) {
                Image(systemName: icon).font(.title3)
                Text(title).font(.caption).lineLimit(1)
            }.frame(minWidth: 62, minHeight: 48).padding(.horizontal, 5).contentShape(Rectangle())
        }.accessibilityLabel(title)
    }

    private func busyView(_ status: String) -> some View {
        ZStack {
            Color.black.opacity(0.65).ignoresSafeArea()
            VStack(spacing: 16) {
                Text(status).font(.headline)
                if let progress = model.exportProgress {
                    ProgressView(value: progress)
                    Text(progress.formatted(.percent)).monospacedDigit()
                    Button("Cancel export", role: .cancel) { model.cancelExport() }
                } else { ProgressView() }
            }.padding(22).frame(maxWidth: 280).background(.regularMaterial, in: RoundedRectangle(cornerRadius: 18))
        }
    }
}

func timecode(_ seconds: Double) -> String {
    guard seconds.isFinite, seconds >= 0 else { return "00:00.00" }
    let ticks = Int((seconds * 100).rounded())
    return String(format: "%02d:%02d.%02d", ticks / 6000, (ticks / 100) % 60, ticks % 100)
}

/// Use just the video layer: the timeline is the sole transport and seek UI.
private struct PlayerSurface: UIViewRepresentable {
    final class Surface: UIView {
        override class var layerClass: AnyClass { AVPlayerLayer.self }
    }
    let player: AVPlayer
    func makeUIView(context: Context) -> Surface {
        let view = Surface()
        (view.layer as? AVPlayerLayer)?.videoGravity = .resizeAspect
        return view
    }
    func updateUIView(_ view: Surface, context: Context) {
        (view.layer as? AVPlayerLayer)?.player = player
    }
}
