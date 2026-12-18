import SwiftUI
import AVFoundation
import UIKit

/// A compact, ripple-aware timeline. Gesture previews never mutate the engine;
/// each released handle produces at most one undoable trim operation.
@MainActor
struct TimelineView: View {
    @ObservedObject var model: EditorModel

    @State private var zoom: Double = 1
    @State private var scrollPosition = ScrollPosition(x: 0)
    @State private var visibleOffset: CGFloat = 0
    @State private var userScrolling = false
    @State private var trim: TrimPreview?
    @GestureState private var handleDragging = false
    @GestureState private var scrubbing = false

    private let mint = Color(red: 0.40, green: 0.94, blue: 0.77)
    private let inset: CGFloat = 24
    private var pointsPerSecond: CGFloat { CGFloat(32 * zoom) }
    private var frameDuration: Double { 1 / Double(max(1, model.fps)) }
    private var previewShift: Double {
        guard let trim else { return 0 }
        return trim.edge == .start ? -trim.delta : trim.delta
    }

    var body: some View {
        VStack(spacing: 0) {
            toolbar
            GeometryReader { geometry in
                let width = max(geometry.size.width, CGFloat(max(0, model.duration + previewShift)) * pointsPerSecond + inset * 2)
                ScrollView(.horizontal, showsIndicators: false) {
                    ZStack(alignment: .topLeading) {
                        ruler(width: width, viewport: geometry.size.width)
                        RoundedRectangle(cornerRadius: 8)
                            .fill(Color.white.opacity(0.035))
                            .frame(width: width - inset * 2, height: 58)
                            .offset(x: inset, y: 29)
                        ForEach(model.clips) { clip in
                            clipView(clip, viewport: geometry.size.width)
                                .offset(x: inset + CGFloat(previewStart(clip)) * pointsPerSecond, y: 29)
                                .zIndex(model.selectedClip == clip.id ? 2 : 1)
                        }
                        playhead
                            .offset(x: inset + CGFloat(model.playhead) * pointsPerSecond - 5, y: 20)
                            .zIndex(3)
                        if model.clips.isEmpty {
                            Text("Import video to start your timeline")
                                .font(.caption)
                                .foregroundStyle(.white.opacity(0.45))
                                .frame(width: geometry.size.width, height: 58)
                                .offset(y: 29)
                        }
                    }
                    .frame(width: width, height: 94, alignment: .topLeading)
                }
                .scrollPosition($scrollPosition)
                .scrollDisabled(handleDragging || trim != nil || scrubbing)
                .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.x } action: { _, value in
                    visibleOffset = max(0, value)
                }
                .onScrollPhaseChange { _, phase in
                    userScrolling = phase == .tracking || phase == .interacting || phase == .decelerating
                }
                .onChange(of: model.playhead) { _, _ in
                    followPlayhead(viewport: geometry.size.width)
                }
                .onChange(of: model.selectedClip) { _, id in
                    guard !handleDragging, !scrubbing,
                          let clip = model.clips.first(where: { $0.id == id }) else { return }
                    reveal(time: clip.start, viewport: geometry.size.width)
                }
                .onChange(of: zoom) { oldValue, newValue in
                    // Keep the time under the viewport center fixed when zooming.
                    let center = visibleOffset + geometry.size.width / 2 - inset
                    let target = (center * CGFloat(newValue / oldValue)) + inset - geometry.size.width / 2
                    scrollPosition.scrollTo(x: min(max(0, target), max(0, width - geometry.size.width)))
                }
                .onChange(of: model.duration) { _, _ in
                    scrollPosition.scrollTo(x: min(visibleOffset, max(0, width - geometry.size.width)))
                }
            }
            .frame(height: 94)
        }
        .frame(height: 130)
        .background(Color(red: 0.065, green: 0.075, blue: 0.085))
        .overlay(alignment: .top) { Rectangle().fill(Color.white.opacity(0.08)).frame(height: 1) }
        .onChange(of: handleDragging) { _, active in
            // A cancelled gesture must discard its preview without an engine edit.
            if !active { trim = nil }
        }
        .onChange(of: model.isBusy) { _, busy in
            if busy { trim = nil }
        }
        .onDisappear { trim = nil }
    }

    private var toolbar: some View {
        HStack(spacing: 10) {
            Image(systemName: "film.stack")
                .foregroundStyle(mint)
                .accessibilityHidden(true)
            Text("TIMELINE")
                .font(.system(size: 10, weight: .semibold, design: .rounded))
                .tracking(1.2)
                .foregroundStyle(.white.opacity(0.65))
            Text(timecode(model.playhead))
                .font(.system(size: 11, weight: .medium, design: .monospaced))
                .foregroundStyle(mint)
                .accessibilityLabel("Playhead \(timecode(model.playhead))")
            Spacer(minLength: 4)
            if model.isBusy {
                ProgressView().controlSize(.mini).tint(mint)
                    .accessibilityLabel("Processing timeline")
            }
            Button { zoom = max(0.25, zoom / 1.5) } label: {
                Image(systemName: "minus.magnifyingglass")
                    .frame(width: 32, height: 36)
            }
            .accessibilityLabel("Zoom out timeline")
            .disabled(zoom <= 0.25 || handleDragging || scrubbing)
            Text(String(format: "%.1f×", zoom))
                .font(.system(size: 10, design: .monospaced))
                .foregroundStyle(.white.opacity(0.55))
                .frame(width: 30)
                .accessibilityLabel("Timeline zoom \(String(format: "%.1f", zoom)) times")
            Button { zoom = min(8, zoom * 1.5) } label: {
                Image(systemName: "plus.magnifyingglass")
                    .frame(width: 32, height: 36)
            }
            .accessibilityLabel("Zoom in timeline")
            .disabled(zoom >= 8 || handleDragging || scrubbing)
        }
        .font(.system(size: 14))
        .buttonStyle(.plain)
        .foregroundStyle(.white.opacity(0.85))
        .padding(.horizontal, 12)
        .frame(height: 36)
    }

    private func ruler(width: CGFloat, viewport: CGFloat) -> some View {
        Canvas { context, _ in
            // Render only visible ticks, even on long projects at maximum zoom.
            let candidates: [Double] = [0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600]
            let step = candidates.first { CGFloat($0) * pointsPerSecond >= 58 } ?? 3600
            let minorStep = step / 5
            let first = max(0, Int(floor(Double((visibleOffset - inset) / pointsPerSecond) / minorStep)))
            let last = max(first, Int(ceil(Double((visibleOffset + viewport - inset) / pointsPerSecond) / minorStep)))
            var ticks = Path()
            for index in first...last {
                let seconds = Double(index) * minorStep
                let x = inset + CGFloat(seconds) * pointsPerSecond
                let major = index % 5 == 0
                ticks.move(to: CGPoint(x: x, y: major ? 17 : 21))
                ticks.addLine(to: CGPoint(x: x, y: 26))
                if major {
                    context.draw(
                        Text(rulerLabel(seconds, step: step))
                            .font(.system(size: 9, weight: .medium, design: .monospaced))
                            .foregroundStyle(Color.white.opacity(0.48)),
                        at: CGPoint(x: x + 3, y: 7), anchor: .leading
                    )
                }
            }
            context.stroke(ticks, with: .color(.white.opacity(0.24)), lineWidth: 1)
        }
        .frame(width: width, height: 27)
        .contentShape(Rectangle())
        .highPriorityGesture(
            DragGesture(minimumDistance: 0)
                .updating($scrubbing) { _, state, _ in state = true }
                .onChanged { value in seek(at: value.location.x) }
                .onEnded { value in seek(at: value.location.x) }
        )
        .allowsHitTesting(!model.isBusy && trim == nil && !model.clips.isEmpty)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Timeline ruler")
        .accessibilityValue(timecode(model.playhead))
        .accessibilityHint("Swipe up or down to seek one frame")
        .accessibilityAdjustableAction { direction in
            guard !model.isBusy else { return }
            switch direction {
            case .increment: model.seek(to: model.playhead + frameDuration)
            case .decrement: model.seek(to: model.playhead - frameDuration)
            @unknown default: break
            }
        }
    }

    private func clipView(_ clip: TimelineClip, viewport: CGFloat) -> some View {
        let selected = model.selectedClip == clip.id
        let duration = previewDuration(clip)
        let width = max(2, CGFloat(duration) * pointsPerSecond)
        let x = inset + CGFloat(previewStart(clip)) * pointsPerSecond
        let isVisible = x + width >= visibleOffset - 64 && x <= visibleOffset + viewport + 64
        let asset = model.assets[clip.media]
        let sourceIn = clip.sourceIn + ((trim?.id == clip.id && trim?.edge == .start) ? (trim?.delta ?? 0) * clip.speed : 0)
        let sourceOut = clip.sourceOut + ((trim?.id == clip.id && trim?.edge == .end) ? (trim?.delta ?? 0) * clip.speed : 0)
        let title = clip.style.title.isEmpty ? "Video clip" : clip.style.title

        return ZStack(alignment: .topLeading) {
            Button { model.select(clip.id) } label: {
                ZStack(alignment: .bottomLeading) {
                    Color(white: 0.18)
                    if let asset, isVisible {
                        thumbnailStrip(asset: asset, sourceIn: sourceIn, sourceOut: sourceOut, width: width)
                    } else if asset == nil {
                        Image(systemName: "video.slash")
                            .foregroundStyle(.white.opacity(0.35))
                            .frame(width: width, height: 58)
                    }
                    LinearGradient(colors: [.clear, .black.opacity(0.8)], startPoint: .top, endPoint: .bottom)
                    if width >= 48 {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(title).font(.system(size: 10, weight: .semibold)).lineLimit(1)
                            Text(String(format: "%.2fs", duration))
                                .font(.system(size: 9, design: .monospaced))
                                .foregroundStyle(selected ? mint : .white.opacity(0.65))
                        }
                        .padding(.horizontal, selected ? 14 : 6)
                        .padding(.bottom, 5)
                    }
                }
                .frame(width: width, height: 58)
                .clipShape(RoundedRectangle(cornerRadius: 7))
                .overlay {
                    RoundedRectangle(cornerRadius: 7)
                        .strokeBorder(selected ? mint : .white.opacity(0.12), lineWidth: selected ? 2 : 1)
                }
            }
            .buttonStyle(.plain)
            .foregroundStyle(.white)
            .disabled(model.isBusy || handleDragging)
            .accessibilityLabel("\(title), \(String(format: "%.2f", clip.duration)) seconds")
            .accessibilityValue("Starts at \(timecode(clip.start))")
            .accessibilityAddTraits(selected ? [.isSelected] : [])
            .accessibilityHint("Select clip to trim")

            if selected {
                // Targets extend outward, leaving the clip body free for scrolling.
                trimHandle(clip, edge: .start)
                    .offset(x: -22)
                trimHandle(clip, edge: .end)
                    .offset(x: width - 2)
                if trim?.id == clip.id {
                    Text(String(format: "%+.2fs · %.2fs", trim?.delta ?? 0, duration))
                        .font(.system(size: 9, weight: .semibold, design: .monospaced))
                        .foregroundStyle(.black)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 3)
                        .background(mint, in: Capsule())
                        .fixedSize()
                        .offset(x: max(0, min(width / 2 - 42, visibleOffset - inset - CGFloat(clip.start) * pointsPerSecond + 24)), y: 2)
                        .allowsHitTesting(false)
                        .accessibilityHidden(true)
                }
            }
        }
        .frame(width: width, height: 58, alignment: .topLeading)
    }

    private func thumbnailStrip(asset: MediaAsset, sourceIn: Double, sourceOut: Double, width: CGFloat) -> some View {
        // Bound decoding work per clip rather than launching one task per frame.
        let count = max(1, min(12, Int(ceil(width / 64))))
        return HStack(spacing: 1) {
            ForEach(0..<count, id: \.self) { index in
                let fraction = (Double(index) + 0.5) / Double(count)
                let seconds = min(max(0, asset.duration - frameDuration), max(0, sourceIn + (sourceOut - sourceIn) * fraction))
                TimelineThumbnail(url: asset.url, seconds: seconds)
                    .frame(width: max(1, (width - CGFloat(count - 1)) / CGFloat(count)), height: 58)
                    .clipped()
            }
        }
        .accessibilityHidden(true)
    }

    private func trimHandle(_ clip: TimelineClip, edge: TrimEdge) -> some View {
        let active = trim?.id == clip.id && trim?.edge == edge
        return ZStack {
            RoundedRectangle(cornerRadius: 4)
                .fill(active ? Color.white : mint)
                .frame(width: 8, height: active ? 54 : 44)
            Capsule().fill(.black.opacity(0.6)).frame(width: 2, height: 16)
        }
        .frame(width: 24, height: 58, alignment: edge == .start ? .trailing : .leading)
        .contentShape(Rectangle())
        .highPriorityGesture(
            DragGesture(minimumDistance: 0, coordinateSpace: .global)
                .updating($handleDragging) { _, active, _ in active = true }
                .onChanged { value in
                    guard !model.isBusy, model.selectedClip == clip.id else { return }
                    let delta = trimDelta(clip, edge: edge, translation: value.translation.width)
                    trim = TrimPreview(id: clip.id, edge: edge, delta: delta)
                }
                .onEnded { value in
                    defer { trim = nil }
                    guard !model.isBusy, model.selectedClip == clip.id else { return }
                    let delta = trimDelta(clip, edge: edge, translation: value.translation.width)
                    commitTrim(edge: edge, delta: delta)
                }
        )
        .allowsHitTesting(!model.isBusy)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(edge == .start ? "Trim clip start" : "Trim clip end")
        .accessibilityValue(timecode(edge == .start ? clip.sourceIn : clip.sourceOut))
        .accessibilityHint("Swipe up or down to adjust one frame")
        .accessibilityAdjustableAction { direction in
            guard !model.isBusy, model.selectedClip == clip.id else { return }
            let delta: Double
            switch direction {
            case .increment: delta = frameDuration
            case .decrement: delta = -frameDuration
            @unknown default: return
            }
            commitTrim(edge: edge, delta: trimDelta(clip, edge: edge, translation: CGFloat(delta) * pointsPerSecond))
        }
    }

    private var playhead: some View {
        VStack(spacing: 0) {
            Path { path in
                path.move(to: CGPoint(x: 0, y: 0))
                path.addLine(to: CGPoint(x: 10, y: 0))
                path.addLine(to: CGPoint(x: 10, y: 5))
                path.addLine(to: CGPoint(x: 5, y: 10))
                path.addLine(to: CGPoint(x: 0, y: 5))
                path.closeSubpath()
            }
            .fill(mint)
            .frame(width: 10, height: 10)
            Rectangle().fill(mint).frame(width: 1.5, height: 62)
        }
        .shadow(color: .black.opacity(0.6), radius: 2)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func trimDelta(_ clip: TimelineClip, edge: TrimEdge, translation: CGFloat) -> Double {
        let requested = (Double(translation / pointsPerSecond) / frameDuration).rounded() * frameDuration
        if edge == .start { return clip.startDelta(requested, fps: model.fps) }
        return clip.endDelta(requested, sourceDuration: model.assets[clip.media]?.duration ?? clip.sourceOut, fps: model.fps)
    }

    private func commitTrim(edge: TrimEdge, delta: Double) {
        guard abs(delta) > 0.000001 else { return }
        if edge == .start { model.trimStart(by: delta) }
        else { model.trimEnd(by: delta) }
    }

    private func previewStart(_ clip: TimelineClip) -> Double {
        guard let trim, let target = model.clips.first(where: { $0.id == trim.id }),
              clip.id != target.id, clip.start >= target.end else { return clip.start }
        return max(0, clip.start + previewShift)
    }

    private func previewDuration(_ clip: TimelineClip) -> Double {
        max(0, clip.duration + (trim?.id == clip.id ? previewShift : 0))
    }

    private func seek(at x: CGFloat) {
        guard !model.isBusy else { return }
        let seconds = max(0, min(model.duration, Double((x - inset) / pointsPerSecond)))
        model.seek(to: (seconds / frameDuration).rounded() * frameDuration)
    }

    private func followPlayhead(viewport: CGFloat) {
        guard !userScrolling, !scrubbing, !handleDragging, trim == nil else { return }
        reveal(time: model.playhead, viewport: viewport)
    }

    private func reveal(time: Double, viewport: CGFloat) {
        let x = inset + CGFloat(time) * pointsPerSecond
        let margin = min(48, viewport / 4)
        guard x < visibleOffset + margin || x > visibleOffset + viewport - margin else { return }
        let contentWidth = max(viewport, CGFloat(model.duration) * pointsPerSecond + inset * 2)
        scrollPosition.scrollTo(x: min(max(0, x - viewport * 0.35), max(0, contentWidth - viewport)))
    }

    private func timecode(_ seconds: Double) -> String {
        let fps = max(1, model.fps)
        let frames = Int((max(0, seconds) * Double(fps)).rounded())
        return String(format: "%02d:%02d:%02d", frames / fps / 60, (frames / fps) % 60, frames % fps)
    }

    private func rulerLabel(_ seconds: Double, step: Double) -> String {
        if step < 1 { return String(format: "%.1fs", seconds) }
        let value = Int(seconds.rounded())
        return String(format: "%02d:%02d", value / 60, value % 60)
    }

    private enum TrimEdge { case start, end }
    private struct TrimPreview {
        let id: UInt64
        let edge: TrimEdge
        let delta: Double
    }
}

/// Async AVFoundation decoding with bounded image size, cancellation, and a
/// shared cost-limited cache. Missing or audio-only media retain a neutral tile.
@MainActor
private struct TimelineThumbnail: View {
    let url: URL
    let seconds: Double
    @State private var image: UIImage?

    private static let cache: NSCache<NSString, UIImage> = {
        let cache = NSCache<NSString, UIImage>()
        cache.countLimit = 180
        cache.totalCostLimit = 24 * 1024 * 1024
        return cache
    }()

    private var requestKey: String {
        // A tenth-second bucket avoids new decode jobs for tiny trim movements.
        "\(url.absoluteString)|\(Int((seconds * 10).rounded()))"
    }

    var body: some View {
        ZStack {
            Color(white: 0.18)
            if let image {
                Image(uiImage: image).resizable().scaledToFill()
            } else {
                Image(systemName: "film")
                    .font(.system(size: 14))
                    .foregroundStyle(.white.opacity(0.2))
            }
        }
        .task(id: requestKey) {
            image = nil
            let key = requestKey as NSString
            if let cached = Self.cache.object(forKey: key) {
                image = cached
                return
            }
            let generator = AVAssetImageGenerator(asset: AVURLAsset(url: url))
            generator.appliesPreferredTrackTransform = true
            generator.maximumSize = CGSize(width: 240, height: 160)
            generator.requestedTimeToleranceBefore = CMTime(seconds: 0.1, preferredTimescale: 600)
            generator.requestedTimeToleranceAfter = CMTime(seconds: 0.1, preferredTimescale: 600)
            do {
                let result = try await withTaskCancellationHandler {
                    try await generator.image(at: CMTime(seconds: seconds, preferredTimescale: 600))
                } onCancel: {
                    generator.cancelAllCGImageGeneration()
                }
                try Task.checkCancellation()
                let thumbnail = UIImage(cgImage: result.image)
                Self.cache.setObject(thumbnail, forKey: key, cost: result.image.bytesPerRow * result.image.height)
                image = thumbnail
            } catch {
                // Cancellation and unsupported sources intentionally show a tile.
            }
        }
    }
}
