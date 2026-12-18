import AVFoundation
import Foundation

enum ExportError: Error, LocalizedError {
    case noSession
    case unsupportedMP4
    case failed(String)

    var errorDescription: String? {
        switch self {
        case .noSession:
            return "This project cannot be exported on this device."
        case .unsupportedMP4:
            return "This device cannot export the project using an MP4 container."
        case .failed(let message):
            return "Export failed: \(message)"
        }
    }
}

@MainActor
enum ExportService {
    /// The caller owns the returned temporary file. Cancel the calling Task to
    /// stop AVFoundation's async export; failed/cancelled partial files are removed.
    /// This pins the MP4 container, not a codec (the preset selects that).
    static func export(
        _ result: CompositionResult,
        named name: String,
        progress: @escaping @MainActor (Double) -> Void = { _ in }
    ) async throws -> URL {
        try Task.checkCancellation()
        let destination = FileManager.default.temporaryDirectory
            .appendingPathComponent("\(safeName(name))-\(UUID().uuidString)")
            .appendingPathExtension("mp4")
        guard let session = AVAssetExportSession(
            asset: result.composition, presetName: AVAssetExportPresetHighestQuality
        ) else { throw ExportError.noSession }
        guard session.supportedFileTypes.contains(.mp4) else { throw ExportError.unsupportedMP4 }
        session.videoComposition = result.videoComposition
        session.audioMix = result.audioMix
        session.shouldOptimizeForNetworkUse = true
        session.timeRange = CMTimeRange(start: .zero, duration: result.composition.duration)
        progress(0)

        // iOS 18's state sequence avoids deprecated status/progress polling. The
        // monitor inherits MainActor, so every callback is on the requested actor.
        let monitor = Task { @MainActor in
            var last = 0.0
            for await state in session.states(updateInterval: 0.1) {
                guard !Task.isCancelled else { break }
                if case .exporting(let value) = state {
                    let fraction = value.fractionCompleted
                    guard fraction.isFinite else { continue }
                    // Reserve 1 for a successfully completed and checked export.
                    let next = min(0.999, max(last, max(0, fraction)))
                    if next > last {
                        last = next
                        progress(next)
                    }
                }
            }
        }
        defer { monitor.cancel() }
        do {
            // Xcode 26's async API is back-deployed and available on iOS 18.
            // AVFoundation propagates cancellation of this task to its export.
            try await session.export(to: destination, as: .mp4)
            try Task.checkCancellation()
            let output = try FileHandle(forReadingFrom: destination)
            defer { try? output.close() }
            guard try output.seekToEnd() > 0 else {
                throw ExportError.failed("the output file is empty.")
            }
            monitor.cancel()
            progress(1)
            return destination
        } catch {
            monitor.cancel()
            try? FileManager.default.removeItem(at: destination)
            if Task.isCancelled || error is CancellationError {
                throw CancellationError()
            }
            if let error = error as? ExportError { throw error }
            throw ExportError.failed(error.localizedDescription)
        }
    }

    private static func safeName(_ name: String) -> String {
        // Prevent a user-supplied path, dot filename or huge component. UUIDs
        // ensure concurrent exports never overwrite or remove each other's files.
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-_"))
        let cleaned = String(name.unicodeScalars.map { allowed.contains($0) ? Character(String($0)) : "-" }.prefix(64))
        return cleaned.isEmpty ? "Export" : cleaned
    }
}
