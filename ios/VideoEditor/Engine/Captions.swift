import Foundation

/// Cues are anchored to project time, independent of shot boundaries.
struct CaptionCue: Codable, Equatable, Sendable {
    let start: Int
    let end: Int
    let text: String

    static func stamp(_ milliseconds: Int) -> String {
        String(format: "%02d:%02d:%02d,%03d", milliseconds / 3_600_000,
               milliseconds / 60_000 % 60, milliseconds / 1000 % 60, milliseconds % 1000)
    }

    private static func parseTime(_ value: String) -> Int? {
        let fields = value.trimmingCharacters(in: .whitespaces).split(omittingEmptySubsequences: false) { ":,.".contains($0) }
        guard fields.count == 4, fields[3].count == 3,
              fields.allSatisfy({ !$0.isEmpty && $0.allSatisfy(\.isNumber) }),
              let h = Int(fields[0]), let m = Int(fields[1]), let s = Int(fields[2]), let ms = Int(fields[3]),
              h < 100, m < 60, s < 60, ms < 1000 else { return nil }
        return ((h * 60 + m) * 60 + s) * 1000 + ms
    }

    static func parse(_ raw: String) throws -> [CaptionCue] {
        guard raw.utf8.count <= 300_000 else { throw CaptionError("Choose an SRT file under 300 KB.") }
        let lines = raw.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
            .replacingOccurrences(of: "\u{feff}", with: "").components(separatedBy: "\n")
            .map { $0.trimmingCharacters(in: .whitespaces) }
        var result: [CaptionCue] = []
        for block in lines.split(whereSeparator: { $0.isEmpty }) {
            let number = result.count + 1
            let parts = Array(block.dropFirst(Int(block.first ?? "") == nil ? 0 : 1))
            let timing = (parts.first ?? "").components(separatedBy: "-->")
            guard timing.count == 2, let start = parseTime(timing[0]), let end = parseTime(timing[1]), end > start else {
                throw CaptionError("Check the times in caption \(number). Use 00:00:01,000 --> 00:00:03,000.")
            }
            guard start >= (result.last?.end ?? 0) else { throw CaptionError("Caption \(number) overlaps or comes before the previous caption.") }
            let text = parts.dropFirst().joined(separator: "\n")
            guard !text.isEmpty, text.count <= 300, !text.contains("-->") else {
                throw CaptionError("Caption \(number) needs 1 to 300 characters. Separate captions with a blank line.")
            }
            result.append(CaptionCue(start: start, end: end, text: text))
        }
        return result
    }

    static func srt(_ cues: [CaptionCue]) -> String {
        cues.enumerated().map { index, cue in
            "\(index + 1)\n\(stamp(cue.start)) --> \(stamp(cue.end))\n\(cue.text)"
        }.joined(separator: "\n\n")
    }

    static func active(in cues: [CaptionCue], seconds: Double) -> String? {
        guard !cues.isEmpty, seconds.isFinite, seconds >= 0, seconds < 360_000 else { return nil }
        let t = Int((seconds * 1000).rounded(.down))
        var low = 0, high = cues.count
        while low < high {
            let mid = low + (high - low) / 2
            if cues[mid].end <= t { low = mid + 1 } else { high = mid }
        }
        return low < cues.count && cues[low].start <= t ? cues[low].text : nil
    }
}

struct CaptionError: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}
