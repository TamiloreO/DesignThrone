import AVFoundation
import CoreGraphics
import Foundation

struct CompositionResult {
    let composition: AVMutableComposition
    let videoComposition: AVMutableVideoComposition
    /// Assign this to AVPlayerItem.audioMix as well as the export session.
    let audioMix: AVAudioMix?
}

enum CompositionError: Error, LocalizedError {
    case invalidSettings
    case invalidClip(UInt64, String)
    case missingMedia(UInt64)
    case unreadableMedia(String, String)
    case noVideoTrack
    case noAudioTrack
    case invalidMusic(String)
    case renderFailed(String)

    var errorDescription: String? {
        switch self {
        case .invalidSettings:
            return "The project's render dimensions, frame rate or music volume are invalid."
        case .invalidClip(let id, let reason):
            return "Clip \(id) cannot be rendered: \(reason)"
        case .missingMedia(let id):
            return "The source media for clip \(id) is missing. Restore it before rendering."
        case .unreadableMedia(let file, let reason):
            return "Could not read \(file): \(reason)"
        case .noVideoTrack:
            return "The device could not create a video composition track."
        case .noAudioTrack:
            return "The device could not create an audio composition track."
        case .invalidMusic(let reason):
            return "The background music cannot be rendered: \(reason)"
        case .renderFailed(let reason):
            return "Could not render a video frame: \(reason)"
        }
    }
}

/// Builds the same effects pipeline for playback and export. Sequence start and
/// duration are authoritative; sourceIn/sourceOut are relative to video-track
/// start, not the container's start. Invalid or unavailable clips always throw.
@MainActor
enum CompositionBuilder {
    // Sub-frame precision without repeatedly rounding every edit to a frame.
    static let timescale: CMTimeScale = 60_000

    static func build(
        clips: [TimelineClip],
        assets: [UInt64: MediaAsset],
        settings: ProjectSettings,
        musicURL: URL? = nil
    ) async throws -> CompositionResult? {
        try Task.checkCancellation()
        guard !clips.isEmpty else { return nil }
        guard settings.width > 0, settings.width <= 8192,
              settings.height > 0, settings.height <= 8192,
              settings.fps > 0, settings.fps <= 240,
              settings.musicVolume.isFinite, (0...1).contains(settings.musicVolume) else {
            throw CompositionError.invalidSettings
        }

        let ordered = clips.sorted { $0.start < $1.start }
        let composition = AVMutableComposition()
        guard let video = composition.addMutableTrack(
            withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid
        ) else { throw CompositionError.noVideoTrack }

        var instructions: [AVVideoCompositionInstructionProtocol] = []
        var audioParameters: [AVAudioMixInputParameters] = []
        var cursor = CMTime.zero
        let size = CGSize(width: CGFloat(settings.width), height: CGFloat(settings.height))

        for clip in ordered {
            try Task.checkCancellation()
            try validate(clip)
            guard let media = assets[clip.media] else {
                throw CompositionError.missingMedia(clip.id)
            }
            try checkFile(media.url, clipID: clip.id)
            let start = time(clip.start)
            // Derive duration from quantized endpoints so adjacent clips meet
            // exactly even when their individual durations round differently.
            let end = time(clip.end)
            let duration = CMTimeSubtract(end, start)
            guard CMTimeCompare(duration, .zero) > 0 else {
                throw CompositionError.invalidClip(clip.id, "duration is below render time precision.")
            }
            guard CMTimeCompare(start, cursor) >= 0 else {
                throw CompositionError.invalidClip(clip.id, "video clips overlap.")
            }
            if CMTimeCompare(start, cursor) > 0 {
                let gap = CMTimeRange(start: cursor, end: start)
                video.insertEmptyTimeRange(gap)
                instructions.append(ClipRenderInstruction(timeRange: gap, renderSize: size))
            }

            let source = AVURLAsset(url: media.url)
            do {
                guard let sourceVideo = try await source.loadTracks(withMediaType: .video).first else {
                    throw CompositionError.invalidClip(clip.id, "the source has no video track.")
                }
                let videoRange = try await sourceVideo.load(.timeRange)
                let naturalSize = try await sourceVideo.load(.naturalSize)
                let transform = try await sourceVideo.load(.preferredTransform)
                try Task.checkCancellation()
                guard valid(videoRange), naturalSize.width.isFinite, naturalSize.height.isFinite,
                      naturalSize.width > 0, naturalSize.height > 0,
                      [transform.a, transform.b, transform.c, transform.d, transform.tx, transform.ty]
                        .allSatisfy({ $0.isFinite }),
                      abs(transform.a * transform.d - transform.b * transform.c) > 0.000001 else {
                    throw CompositionError.invalidClip(clip.id, "invalid video track geometry or timing.")
                }

                let localIn = time(clip.sourceIn)
                let localOut = time(clip.sourceOut)
                // Permit only a quantization tick at the media's end. Never
                // truncate a materially out-of-range trim and silently change it.
                guard CMTimeCompare(localOut, CMTimeAdd(videoRange.duration, time(1 / Double(timescale)))) <= 0 else {
                    throw CompositionError.invalidClip(clip.id, "the trim extends beyond the video track.")
                }
                let boundedOut = CMTimeMinimum(localOut, videoRange.duration)
                let sourceRange = CMTimeRange(
                    start: CMTimeAdd(videoRange.start, localIn),
                    duration: CMTimeSubtract(boundedOut, localIn)
                )
                guard valid(sourceRange), CMTimeCompare(sourceRange.duration, .zero) > 0 else {
                    throw CompositionError.invalidClip(clip.id, "the source trim is empty.")
                }
                // A hole in a video track cannot be substituted by a frozen
                // frame or quietly omitted; an intentional timeline gap is black.
                let videoSegments = try await sourceVideo.load(.segments)
                let covered = sampleRanges(videoSegments, within: sourceRange)
                if !videoSegments.isEmpty {
                    let coverage = covered.reduce(CMTime.zero) { CMTimeAdd($0, $1.duration) }
                    guard abs(CMTimeSubtract(coverage, sourceRange.duration).seconds) <= 1 / Double(timescale) else {
                        throw CompositionError.invalidClip(clip.id, "the selected video range contains missing samples.")
                    }
                }

                try video.insertTimeRange(sourceRange, of: sourceVideo, at: start)
                video.scaleTimeRange(CMTimeRange(start: start, duration: sourceRange.duration), toDuration: duration)
                instructions.append(ClipRenderInstruction(
                    timeRange: CMTimeRange(start: start, duration: duration),
                    trackID: video.trackID, preferredTransform: transform,
                    naturalSize: naturalSize, renderSize: size, style: clip.style,
                    captions: settings.captions ?? []
                ))

                // No audio track is a valid silent movie. Loading failures are
                // not treated as silence. Track offsets and internal empty edits
                // are preserved before the *entire* source interval is scaled.
                if let sourceAudio = try await source.loadTracks(withMediaType: .audio).first {
                    let audioRange = try await sourceAudio.load(.timeRange)
                    let segments = try await sourceAudio.load(.segments)
                    try Task.checkCancellation()
                    guard valid(audioRange) else {
                        throw CompositionError.invalidClip(clip.id, "invalid audio track timing.")
                    }
                    let available = intersection(sourceRange, audioRange)
                    let ranges = available.map { range in
                        segments.isEmpty ? [range] : sampleRanges(segments, within: range)
                    } ?? []
                    if !ranges.isEmpty {
                        guard let audio = composition.addMutableTrack(
                            withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid
                        ) else { throw CompositionError.noAudioTrack }
                        for range in ranges {
                            try Task.checkCancellation()
                            let destination = CMTimeAdd(start, CMTimeSubtract(range.start, sourceRange.start))
                            pad(audio, through: destination)
                            try audio.insertTimeRange(range, of: sourceAudio, at: destination)
                        }
                        pad(audio, through: CMTimeAdd(start, sourceRange.duration))
                        audio.scaleTimeRange(
                            CMTimeRange(start: start, duration: sourceRange.duration), toDuration: duration
                        )
                        let parameters = AVMutableAudioMixInputParameters(track: audio)
                        // Spectral pitch processing maintains pitch at altered
                        // playback rates; the time mapping is already in the track.
                        parameters.audioTimePitchAlgorithm = .spectral
                        applyEnvelope(
                            to: parameters, start: start, duration: duration,
                            volume: clip.style.volume,
                            fadeIn: clip.style.audioFadeIn, fadeOut: clip.style.audioFadeOut
                        )
                        audioParameters.append(parameters)
                    }
                }
            } catch is CancellationError {
                throw CancellationError()
            } catch let error as CompositionError {
                throw error
            } catch {
                try Task.checkCancellation()
                throw CompositionError.unreadableMedia(media.url.lastPathComponent, error.localizedDescription)
            }
            cursor = end
        }

        // Empty tails are significant: the last audible sample may precede the
        // last video frame by seconds, especially after speed scaling.
        for track in composition.tracks(withMediaType: .audio) {
            pad(track, through: cursor)
        }
        if let musicURL {
            let music = try await addMusic(url: musicURL, to: composition, duration: cursor)
            let parameters = AVMutableAudioMixInputParameters(track: music)
            parameters.setVolume(Float(settings.musicVolume), at: .zero)
            audioParameters.append(parameters)
        }
        try Task.checkCancellation()

        let videoComposition = AVMutableVideoComposition()
        videoComposition.customVideoCompositorClass = CoreImageVideoCompositor.self
        videoComposition.renderSize = size
        videoComposition.frameDuration = CMTime(value: 1, timescale: CMTimeScale(settings.fps))
        videoComposition.instructions = instructions
        videoComposition.colorPrimaries = AVVideoColorPrimaries_ITU_R_709_2
        videoComposition.colorTransferFunction = AVVideoTransferFunction_ITU_R_709_2
        videoComposition.colorYCbCrMatrix = AVVideoYCbCrMatrix_ITU_R_709_2

        let audioMix: AVAudioMix?
        if audioParameters.isEmpty {
            audioMix = nil
        } else {
            let mix = AVMutableAudioMix()
            mix.inputParameters = audioParameters
            audioMix = mix
        }
        return CompositionResult(composition: composition, videoComposition: videoComposition, audioMix: audioMix)
    }

    private static func validate(_ clip: TimelineClip) throws {
        let values = [clip.start, clip.duration, clip.sourceIn, clip.sourceOut, clip.speed, clip.end]
        let maximum = Double(Int64.max / Int64(timescale)) / 2
        guard values.allSatisfy({ $0.isFinite && abs($0) < maximum }),
              clip.start >= 0, clip.duration > 0, clip.sourceIn >= 0,
              clip.sourceOut > clip.sourceIn, clip.speed > 0 else {
            throw CompositionError.invalidClip(clip.id, "invalid start, duration, trim or speed.")
        }
        let expected = (clip.sourceOut - clip.sourceIn) / clip.speed
        guard abs(expected - clip.duration) <= max(2 / Double(timescale), expected * 0.00000001) else {
            throw CompositionError.invalidClip(clip.id, "duration does not match the source trim and speed.")
        }
        let style = clip.style
        guard style.volume.isFinite, (0...1).contains(style.volume),
              [style.audioFadeIn, style.audioFadeOut, style.fadeIn, style.fadeOut]
                .allSatisfy({ $0.isFinite && $0 >= 0 }),
              style.zoom.isFinite, (1...3).contains(style.zoom),
              style.brightness.isFinite, (-0.5...0.5).contains(style.brightness),
              style.contrast.isFinite, (0.5...1.5).contains(style.contrast),
              style.saturation.isFinite, (0...2).contains(style.saturation),
              (0...3).contains(style.quarterTurns) else {
            throw CompositionError.invalidClip(clip.id, "invalid effect or audio settings.")
        }
    }

    private static func checkFile(_ url: URL, clipID: UInt64? = nil) throws {
        if url.isFileURL && !FileManager.default.isReadableFile(atPath: url.path) {
            if let clipID { throw CompositionError.missingMedia(clipID) }
            throw CompositionError.invalidMusic("the source file is missing or unreadable.")
        }
    }

    private static func addMusic(
        url: URL, to composition: AVMutableComposition, duration: CMTime
    ) async throws -> AVMutableCompositionTrack {
        try Task.checkCancellation()
        try checkFile(url)
        do {
            let asset = AVURLAsset(url: url)
            guard let source = try await asset.loadTracks(withMediaType: .audio).first else {
                throw CompositionError.invalidMusic("the file has no audio track.")
            }
            let range = try await source.load(.timeRange)
            let segments = try await source.load(.segments)
            guard valid(range), CMTimeCompare(range.duration, .zero) > 0 else {
                throw CompositionError.invalidMusic("the audio track is empty or has an indefinite duration.")
            }
            let samples = segments.isEmpty ? [range] : sampleRanges(segments, within: range)
            guard !samples.isEmpty else {
                throw CompositionError.invalidMusic("the audio track contains only empty edits.")
            }
            guard let track = composition.addMutableTrack(
                withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid
            ) else { throw CompositionError.noAudioTrack }
            var loopStart = CMTime.zero
            while CMTimeCompare(loopStart, duration) < 0 {
                try Task.checkCancellation()
                let length = CMTimeMinimum(range.duration, CMTimeSubtract(duration, loopStart))
                let window = CMTimeRange(start: range.start, duration: length)
                for sample in samples {
                    guard let part = intersection(sample, window) else { continue }
                    let insertion = CMTimeAdd(loopStart, CMTimeSubtract(part.start, range.start))
                    pad(track, through: insertion)
                    try track.insertTimeRange(part, of: source, at: insertion)
                }
                let next = CMTimeAdd(loopStart, length)
                guard CMTimeCompare(next, loopStart) > 0 else {
                    throw CompositionError.invalidMusic("the loop duration is too short.")
                }
                pad(track, through: next)
                loopStart = next
            }
            return track
        } catch is CancellationError {
            throw CancellationError()
        } catch let error as CompositionError {
            throw error
        } catch {
            try Task.checkCancellation()
            throw CompositionError.unreadableMedia(url.lastPathComponent, error.localizedDescription)
        }
    }

    private static func applyEnvelope(
        to parameters: AVMutableAudioMixInputParameters, start: CMTime, duration: CMTime,
        volume: Double, fadeIn: Double, fadeOut: Double
    ) {
        let d = duration.seconds
        let fi = min(fadeIn, d)
        let fo = min(fadeOut, d)
        // If fades overlap, min(in, out) gives a continuous triangular envelope,
        // not overlapping ramps whose order changes the result.
        var points = [0.0, d]
        if fi > 0 { points.append(fi) }
        if fo > 0 { points.append(d - fo) }
        if fi > 0, fo > 0, fi + fo > d { points.append(fi * d / (fi + fo)) }
        let times = Array(Set(points.map { CMTimeConvertScale(time($0), timescale: timescale, method: .default).value })).sorted()
        func gain(_ t: Double) -> Float {
            let incoming = fi > 0 ? min(1, max(0, t / fi)) : 1
            let outgoing = fo > 0 ? min(1, max(0, (d - t) / fo)) : 1
            return Float(volume * min(incoming, outgoing))
        }
        parameters.setVolume(0, at: .zero)
        for (a, b) in zip(times, times.dropFirst()) {
            let begin = CMTime(value: a, timescale: timescale)
            let finish = CMTime(value: b, timescale: timescale)
            parameters.setVolumeRamp(
                fromStartVolume: gain(begin.seconds), toEndVolume: gain(finish.seconds),
                timeRange: CMTimeRange(start: CMTimeAdd(start, begin), duration: CMTimeSubtract(finish, begin))
            )
        }
        parameters.setVolume(0, at: CMTimeAdd(start, duration))
    }

    private static func time(_ seconds: Double) -> CMTime {
        CMTime(seconds: seconds, preferredTimescale: timescale)
    }

    private static func valid(_ range: CMTimeRange) -> Bool {
        range.isValid && range.start.isNumeric && range.duration.isNumeric &&
        CMTimeCompare(range.duration, .zero) >= 0 && range.end.isNumeric
    }

    private static func intersection(_ a: CMTimeRange, _ b: CMTimeRange) -> CMTimeRange? {
        let start = CMTimeMaximum(a.start, b.start)
        let end = CMTimeMinimum(a.end, b.end)
        guard CMTimeCompare(end, start) > 0 else { return nil }
        return CMTimeRange(start: start, end: end)
    }

    private static func sampleRanges(_ segments: [AVAssetTrackSegment], within range: CMTimeRange) -> [CMTimeRange] {
        segments.filter { !$0.isEmpty }.compactMap { intersection($0.timeMapping.target, range) }
            .sorted { CMTimeCompare($0.start, $1.start) < 0 }
    }

    /// Append silence only; inserting a range into the middle would ripple
    /// previously inserted samples and corrupt all subsequent offsets.
    private static func pad(_ track: AVMutableCompositionTrack, through end: CMTime) {
        let currentEnd = track.timeRange.end
        if CMTimeCompare(end, currentEnd) > 0 {
            track.insertEmptyTimeRange(CMTimeRange(start: currentEnd, end: end))
        }
    }
}
