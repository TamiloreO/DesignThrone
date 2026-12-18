import AVFoundation
import PhotosUI
import SwiftUI

@MainActor
final class EditorModel: ObservableObject {
    @Published private(set) var clips: [TimelineClip] = []
    @Published private(set) var assets: [UInt64: MediaAsset] = [:]
    @Published private(set) var library = ProjectLibrary()
    @Published private(set) var settings = ProjectSettings()
    @Published private(set) var canUndo = false
    @Published private(set) var canRedo = false
    @Published private(set) var ready = false
    @Published private(set) var busy: String?
    @Published private(set) var previewPending = false
    @Published private(set) var isPlaying = false
    @Published private(set) var exportProgress: Double?
    @Published private(set) var playhead = 0.0
    @Published var selectedClip: UInt64?
    @Published var errorMessage: String?
    @Published var output: ExportItem?

    let player = AVPlayer()
    private var engine = Engine()
    private let store = ProjectStore()
    private var rebuildTask: Task<Void, Never>?
    private var saveTask: Task<Void, Never>?
    private var exportTask: Task<Void, Never>?
    private var clock: Any?
    private var indexReady = false
    private var dirty = false

    var duration: Double { engine.duration }
    var fps: Int { settings.fps }
    var frame: Double { 1 / Double(fps) }
    var isBusy: Bool { busy != nil }
    var selectedClipValue: TimelineClip? { clips.first { $0.id == selectedClip } }
    var selectionIndex: Int? { clips.firstIndex { $0.id == selectedClip } }
    var missingMedia: Bool { clips.contains { assets[$0.media] == nil } }
    var splitCandidate: TimelineClip? {
        clips.first { playhead - $0.start >= frame - 1e-8 && $0.end - playhead >= frame - 1e-8 }
    }

    // MARK: Library

    func restoreLastProject() async {
        guard !isBusy, !ready else { return }
        do {
            library = try store.library()
            indexReady = true
            await open(library.current)
        } catch { report(error) }
    }

    func open(_ entry: ProjectEntry) async {
        guard indexReady, !isBusy, saveNow() else { return }
        pause()
        busy = "Opening project"
        defer { busy = nil }
        do {
            // Construct a separate engine first. A failed open must never
            // replace a good timeline or autosave over the unreadable file.
            let next = try store.open(entry)
            let files = try await MediaStore.restore(Set(next.clips.map(\.media)))
            var updated = library
            updated.activate(entry)
            try store.update(updated)
            engine = next
            assets = files
            library = updated
            selectedClip = nil
            playhead = 0
            ready = true
            refresh(edited: false)
        } catch { report(error) }
    }

    func create(name: String, duplicate: Bool = false) async {
        guard indexReady, !isBusy, saveNow(), !duplicate || ready else { return }
        let entry = ProjectEntry(name: name)
        do {
            try store.save(duplicate ? engine : Engine(), as: entry)
            await open(entry)
        } catch { report(error) }
    }

    func rename(_ name: String) {
        guard ready, !isBusy else { return }
        var updated = library
        updated.activate(ProjectEntry(id: library.active, name: name))
        do { try store.update(updated); library = updated } catch { report(error) }
    }

    func delete(_ entry: ProjectEntry) {
        guard indexReady, !isBusy, entry.id != library.active else { return }
        var updated = library
        updated.projects.removeAll { $0.id == entry.id }
        do {
            try store.update(updated)
            library = updated
            // Copies can share sources. Delete the manifest only.
            if FileManager.default.fileExists(atPath: store.url(entry).path) {
                try FileManager.default.removeItem(at: store.url(entry))
            }
        } catch { report(error) }
    }

    @discardableResult
    func saveNow() -> Bool {
        saveTask?.cancel()
        guard ready, dirty else { return true }
        do {
            try store.save(engine, as: library.current)
            dirty = false
            return true
        } catch {
            errorMessage = "Could not save this edit. \(error.localizedDescription)"
            return false
        }
    }

    // MARK: Import

    func importItems(_ items: [PhotosPickerItem]) async {
        await importBatch(items) { item in
            guard let movie = try await item.loadTransferable(type: PickedMovie.self) else { throw MediaFailure.unavailable }
            defer { try? FileManager.default.removeItem(at: movie.url) }
            return try await MediaStore.importMovie(at: movie.url)
        }
    }

    func importFiles(_ files: [URL]) async {
        await importBatch(files) { try await MediaStore.importMovie(at: $0) }
    }

    private func importBatch<T>(_ items: [T], load: (T) async throws -> MediaAsset) async {
        guard ready, !isBusy, !items.isEmpty else { return }
        pause()
        defer { busy = nil }
        var failures: [String] = []
        var first: UInt64?
        for (offset, item) in items.enumerated() {
            busy = "Importing \(offset + 1) of \(items.count)"
            do {
                let asset = try await load(item)
                let id = try engine.append(media: asset.id, sourceIn: 0, sourceOut: asset.duration)
                assets[asset.id] = asset
                if first == nil { first = id }
                dirty = true
            } catch { failures.append(error.localizedDescription) }
        }
        if let first { selectedClip = first; refresh(focus: first) }
        if let reason = failures.first { errorMessage = "Could not import \(failures.count) of \(items.count). \(reason)" }
    }

    func relink(_ id: UInt64, url: URL) async {
        guard ready, !isBusy, assets[id] == nil else { return }
        busy = "Restoring footage"
        defer { busy = nil }
        do {
            let minimum = clips.filter { $0.media == id }.map(\.sourceOut).max() ?? 0
            assets[id] = try await MediaStore.importMovie(at: url, replacing: id, minimum: minimum)
            refresh(edited: false)
        } catch { report(error) }
    }

    // MARK: Timeline

    func select(_ id: UInt64) {
        guard let clip = clips.first(where: { $0.id == id }) else { return }
        selectedClip = id
        seek(to: clip.start)
    }

    func trimStart(by delta: Double) {
        guard let clip = selectedClipValue, delta.isFinite else { return }
        let value = clip.startDelta(delta, fps: fps)
        guard abs(value) > 1e-8 else { return }
        apply(focus: clip.id) { try engine.trimStart(clip: clip.id, by: value) }
    }

    func trimEnd(by delta: Double) {
        guard let clip = selectedClipValue, let asset = assets[clip.media], delta.isFinite else { return }
        let value = clip.endDelta(delta, sourceDuration: asset.duration, fps: fps)
        guard abs(value) > 1e-8 else { return }
        apply { try engine.trimEnd(clip: clip.id, by: value) }
        if let end = selectedClipValue?.end { seek(to: max(clip.start, end - frame)) }
    }

    func splitAtPlayhead() {
        guard let clip = splitCandidate else { return }
        apply { selectedClip = try engine.split(clip: clip.id, at: playhead) }
    }

    func removeSelected() {
        guard let clip = selectedClipValue else { return }
        apply { try engine.remove(clip: clip.id); selectedClip = nil; playhead = clip.start }
    }

    func duplicateSelected() {
        guard let selectedClip else { return }
        apply { self.selectedClip = try engine.duplicate(clip: selectedClip) }
        if let id = self.selectedClip { select(id) }
    }

    func reorder(_ direction: Int) {
        guard let selectedClip else { return }
        apply(focus: selectedClip) { try engine.reorder(clip: selectedClip, direction: direction) }
    }

    func configure(_ clip: TimelineClip, style: ClipStyle, speed: Double) {
        guard clip.style != style || clip.speed != speed else { return }
        apply(focus: clip.id) { try engine.configure(clip: clip.id, speed: speed, style: style) }
    }

    func configure(_ newValue: ProjectSettings) {
        guard settings != newValue else { return }
        apply { try engine.configure(newValue) }
    }

    func undo() { if canUndo { apply { try engine.undo() } } }
    func redo() { if canRedo { apply { try engine.redo() } } }

    private func apply(focus: UInt64? = nil, _ edit: () throws -> Void) {
        guard ready, !isBusy else { return }
        do { try edit(); refresh(focus: focus) } catch { report(error) }
    }

    private func refresh(edited: Bool = true, focus: UInt64? = nil) {
        pause()
        clips = engine.clips
        settings = engine.settings
        canUndo = engine.canUndo
        canRedo = engine.canRedo
        if let focus, let clip = clips.first(where: { $0.id == focus }) { playhead = clip.start }
        playhead = min(playhead, max(0, duration))
        if selectedClipValue == nil { selectedClip = clips.first { $0.end > playhead }?.id ?? clips.last?.id }
        if edited {
            dirty = true
            saveTask?.cancel()
            saveTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(400))
                if !Task.isCancelled { self?.saveNow() }
            }
        }
        schedulePreview()
    }

    // MARK: Playback

    func startClock() {
        guard clock == nil else { return }
        clock = player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 30), queue: .main) { [weak self] time in
            Task { @MainActor in
                guard let self, self.isPlaying, time.seconds.isFinite else { return }
                self.playhead = min(self.duration, max(0, time.seconds))
            }
        }
    }

    func stopClock() {
        pause()
        if let clock { player.removeTimeObserver(clock); self.clock = nil }
    }

    func pause() { player.pause(); isPlaying = false }

    func seek(to seconds: Double) {
        guard seconds.isFinite else { return }
        pause()
        playhead = min(duration, max(0, seconds))
        let target = CMTime(seconds: playhead, preferredTimescale: 60000)
        player.seek(to: target, toleranceBefore: .zero, toleranceAfter: .zero)
    }

    func togglePlayback() {
        if isPlaying { pause(); return }
        guard !isBusy, !previewPending, player.currentItem != nil else { return }
        if playhead >= duration - 0.001 { seek(to: 0) }
        isPlaying = true
        player.play()
    }

    func playbackEnded(_ notification: Notification) {
        guard let item = notification.object as? AVPlayerItem, item === player.currentItem else { return }
        pause()
        playhead = duration
    }

    private func composition() async throws -> CompositionResult? {
        try await CompositionBuilder.build(clips: clips, assets: assets, settings: settings,
                                           musicURL: settings.music.map(MediaStore.musicURL))
    }

    private func schedulePreview() {
        rebuildTask?.cancel()
        player.replaceCurrentItem(with: nil)
        previewPending = !clips.isEmpty && !missingMedia
        guard previewPending else { return }
        rebuildTask = Task { [weak self] in
            guard let self else { return }
            defer { if !Task.isCancelled { self.previewPending = false } }
            do {
                try await Task.sleep(for: .milliseconds(70))
                guard let result = try await self.composition(), !Task.isCancelled else { return }
                let item = AVPlayerItem(asset: result.composition)
                item.videoComposition = result.videoComposition
                item.audioMix = result.audioMix
                self.player.replaceCurrentItem(with: item)
                self.seek(to: self.playhead)
            } catch { if !Task.isCancelled { self.report(error) } }
        }
    }

    // MARK: Export

    func exportProject() {
        guard ready, !isBusy, !clips.isEmpty, !missingMedia, saveNow() else { return }
        pause()
        busy = "Exporting MP4"
        exportProgress = 0
        exportTask = Task { [weak self] in
            guard let self else { return }
            defer { self.exportProgress = nil; self.busy = nil; self.exportTask = nil }
            do {
                guard let result = try await self.composition() else { throw MediaFailure.invalidVideo }
                try Task.checkCancellation()
                let url = try await ExportService.export(result, named: "DesignThrone") { value in
                    if self.exportProgress != nil { self.exportProgress = min(1, max(0, value)) }
                }
                if Task.isCancelled { try? FileManager.default.removeItem(at: url); return }
                self.output = ExportItem(url: url)
            } catch { if !Task.isCancelled { self.report(error) } }
        }
    }

    func cancelExport() { exportTask?.cancel() }
    func report(_ error: Error) {
        if !(error is CancellationError) && (error as? CocoaError)?.code != .userCancelled {
            errorMessage = error.localizedDescription
        }
    }
}

struct ExportItem: Identifiable {
    let url: URL
    var id: URL { url }
}
