import AVFoundation
import CoreTransferable
import Foundation
import UniformTypeIdentifiers

struct MediaAsset: Identifiable {
    let id: UInt64
    let url: URL
    let duration: Double
    let naturalSize: CGSize
    let preferredTransform: CGAffineTransform

    var displaySize: CGSize {
        let rect = CGRect(origin: .zero, size: naturalSize).applying(preferredTransform)
        return CGSize(width: abs(rect.width), height: abs(rect.height))
    }
}

struct PickedMovie: Transferable {
    let url: URL

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(contentType: .movie) { movie in
            SentTransferredFile(movie.url)
        } importing: { received in
            let ext = received.file.pathExtension.isEmpty ? "mov" : received.file.pathExtension
            let destination = FileManager.default.temporaryDirectory
                .appendingPathComponent(UUID().uuidString).appendingPathExtension(ext)
            try FileManager.default.copyItem(at: received.file, to: destination)
            return PickedMovie(url: destination)
        }
    }
}

enum MediaFailure: LocalizedError {
    case invalidVideo, invalidAudio, tooShort, unavailable
    var errorDescription: String? {
        switch self {
        case .invalidVideo: return "This file has no playable video. Try an unprotected MOV or MP4."
        case .invalidAudio: return "Choose an unprotected audio file with a playable track."
        case .tooShort: return "The replacement must cover the original clip's entire source range."
        case .unavailable: return "Photos could not provide this movie. Check that it is downloaded and try again."
        }
    }
}

/// Only copies kept under Application Support belong to us. Never move or
/// delete a security-scoped source, even if it is a local Files URL.
enum MediaStore {
    static var storageDirectory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("Media", isDirectory: true)
    }

    static func musicURL(_ sound: Soundtrack) -> URL {
        storageDirectory.appendingPathComponent(sound.file)
    }

    static func importSoundtrack(at source: URL) async throws -> Soundtrack {
        let scoped = source.startAccessingSecurityScopedResource()
        defer { if scoped { source.stopAccessingSecurityScopedResource() } }
        let asset = AVURLAsset(url: source)
        guard let track = try await asset.loadTracks(withMediaType: .audio).first,
              try await asset.load(.isPlayable),
              try await track.load(.timeRange).duration.seconds > 0 else { throw MediaFailure.invalidAudio }
        let destination = storageDirectory.appendingPathComponent(UUID().uuidString).appendingPathExtension(source.pathExtension)
        try copy(source, to: destination)
        return Soundtrack(file: destination.lastPathComponent, name: source.lastPathComponent)
    }

    static func importMovie(at source: URL, replacing missing: UInt64? = nil, minimum: Double = 0) async throws -> MediaAsset {
        let scoped = source.startAccessingSecurityScopedResource()
        defer { if scoped { source.stopAccessingSecurityScopedResource() } }
        // Random IDs fit signed JSON integers. Check every stored file, not just
        // the open project's timeline (a deleted clip can still be referenced).
        let files = try fileIndex()
        var id = missing ?? UInt64.random(in: 1...0xFFFF_FFFF_FFFF)
        if missing != nil && files[id] != nil { throw CocoaError(.fileWriteFileExists) }
        while files[id] != nil { id = UInt64.random(in: 1...0xFFFF_FFFF_FFFF) }
        let ext = source.pathExtension.isEmpty ? "mov" : source.pathExtension
        let destination = storageDirectory.appendingPathComponent(String(id)).appendingPathExtension(ext)
        try copy(source, to: destination)
        do {
            let asset = try await describe(url: destination, id: id)
            guard asset.duration + 0.000001 >= minimum else { throw MediaFailure.tooShort }
            return asset
        } catch {
            try? FileManager.default.removeItem(at: destination)
            throw error
        }
    }

    private static func copy(_ source: URL, to destination: URL) throws {
        try FileManager.default.createDirectory(at: storageDirectory, withIntermediateDirectories: true)
        try FileManager.default.copyItem(at: source, to: destination)
    }

    private static func fileIndex() throws -> [UInt64: URL] {
        let fm = FileManager.default
        guard fm.fileExists(atPath: storageDirectory.path) else { return [:] }
        var index: [UInt64: URL] = [:]
        for file in try fm.contentsOfDirectory(at: storageDirectory, includingPropertiesForKeys: nil) {
            if let id = UInt64(file.deletingPathExtension().lastPathComponent) { index[id] = file }
        }
        return index
    }

    static func restore(_ ids: Set<UInt64>) async throws -> [UInt64: MediaAsset] {
        let files = try fileIndex()
        var result: [UInt64: MediaAsset] = [:]
        for id in ids {
            if let file = files[id] { result[id] = try? await describe(url: file, id: id) }
        }
        return result
    }

    private static func describe(url: URL, id: UInt64) async throws -> MediaAsset {
        let asset = AVURLAsset(url: url)
        guard let track = try await asset.loadTracks(withMediaType: .video).first,
              try await asset.load(.isPlayable) else { throw MediaFailure.invalidVideo }
        let seconds = try await track.load(.timeRange).duration.seconds
        let size = try await track.load(.naturalSize)
        guard seconds.isFinite, seconds > 0, size.width > 0, size.height > 0 else { throw MediaFailure.invalidVideo }
        return MediaAsset(id: id, url: url, duration: seconds, naturalSize: size,
                          preferredTransform: try await track.load(.preferredTransform))
    }
}
