import Foundation

/// Encoded in the engine manifest, so a style change belongs to the same undo
/// history and the same atomic save as the cut it describes.
protocol StoredSettings: Codable, Equatable {
    init()
}

extension StoredSettings {
    func encoded() throws -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        return try encoder.encode(self).base64EncodedString()
    }

    static func decode(_ text: String) throws -> Self {
        guard !text.isEmpty else { return Self() }
        guard let data = Data(base64Encoded: text) else { throw SettingsError.unreadable }
        return try JSONDecoder().decode(Self.self, from: data)
    }
}

enum SettingsError: LocalizedError {
    case unreadable
    var errorDescription: String? { "This project contains settings this version cannot read. The original has not been changed." }
}

enum ClipFilter: String, CaseIterable, Codable {
    case none, mono, noir, chrome, fade, instant, sepia
}

enum TitlePosition: String, CaseIterable, Codable {
    case top, center, bottom
}

struct ClipStyle: StoredSettings {
    var volume = 1.0
    var audioFadeIn = 0.0
    var audioFadeOut = 0.0
    var fadeIn = 0.0
    var fadeOut = 0.0
    var zoom = 1.0
    var brightness = 0.0
    var contrast = 1.0
    var saturation = 1.0
    var quarterTurns = 0
    var mirrored = false
    var fill = false
    var title = ""
    var titlePosition = TitlePosition.bottom
    var filter = ClipFilter.none

    static let speeds: [Double] = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4]
}

enum CanvasRatio: String, Codable, CaseIterable {
    case landscape = "16:9"
    case portrait = "9:16"
    case square = "1:1"
    case feed = "4:5"
}

struct Soundtrack: Codable, Equatable {
    let file: String
    let name: String
}

struct ProjectSettings: StoredSettings {
    var canvas = CanvasRatio.landscape
    var shortEdge = 1080
    var fps = 30
    var captions: [CaptionCue]?
    var music: Soundtrack?
    var musicVolume = 0.25

    var width: Int { canvas == .landscape ? shortEdge * 16 / 9 : shortEdge }
    var height: Int {
        switch canvas {
        case .landscape, .square: return shortEdge
        case .portrait: return shortEdge * 16 / 9
        case .feed: return shortEdge * 5 / 4
        }
    }

    var isSupported: Bool {
        [720, 1080, 2160].contains(shortEdge) && [24, 25, 30, 60].contains(fps) &&
        (0...1).contains(musicVolume) && (music.map { !$0.file.isEmpty && !$0.file.contains("/") && !$0.file.hasPrefix(".") } ?? true)
    }
}

extension TimelineClip {
    // Trim deltas are in sequence seconds, while the limits belong to the source.
    func startDelta(_ request: Double, fps: Int) -> Double {
        let last = max(0, duration - 1 / Double(fps))
        return min(last, max(-sourceIn / speed, request))
    }

    func endDelta(_ request: Double, sourceDuration: Double, fps: Int) -> Double {
        let first = min(0, 1 / Double(fps) - duration)
        return min(max(0, (sourceDuration - sourceOut) / speed), max(first, request))
    }
}
