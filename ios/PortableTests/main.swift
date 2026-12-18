import Foundation

// Uses the real Swift bridge, C ABI, project serializer and on-disk library.
// No AVFoundation or simulator required. Run with tools/test-portable.sh.
func verify() throws {
    let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    defer { try? FileManager.default.removeItem(at: root) }
    let store = ProjectStore(directory: root)
    var library = try store.library()
    let original = library.current
    let engine = try store.open(original)
    try store.update(library)
    let a = try engine.append(media: 44, sourceIn: 1, sourceOut: 7)
    let b = try engine.append(media: 55, sourceIn: 0, sourceOut: 2)
    try store.save(engine, as: original)
    let prior = try store.open(original)
    precondition(prior.settings == ProjectSettings() && prior.clips[0].style == ClipStyle())
    var style = ClipStyle()
    style.filter = .noir
    style.volume = 0.45
    style.audioFadeIn = 0.4
    style.title = "A \"quoted\" title\nLagos · 東京"
    style.mirrored = true
    for speed in ClipStyle.speeds {
        try engine.configure(clip: a, speed: speed, style: style)
        precondition(abs(engine.duration - (6 / speed + 2)) < 1e-7)
        precondition(engine.clips[0].speed == speed && engine.clips[0].style == style)
        precondition(engine.clips[0].end == engine.clips[1].start)
        try engine.undo()
        precondition(engine.clips[0].style == ClipStyle() && engine.duration == 8)
    }
    try engine.configure(clip: a, speed: 0.5, style: style)
    precondition(engine.clips[0].startDelta(-100, fps: 30) == -2)
    precondition(engine.clips[0].endDelta(100, sourceDuration: 8, fps: 30) == 2)
    let right = try engine.split(clip: a, at: 4)
    let copy = try engine.duplicate(clip: right)
    try engine.reorder(clip: copy, direction: 1)
    precondition(engine.clips.map(\.id) == [a, right, b, copy])
    precondition(engine.clips.last?.style == style)
    try engine.undo()
    precondition(engine.clips.last?.id == b)
    try engine.redo()
    let cues = try CaptionCue.parse("\u{feff}1\r\n00:00:00,125 --> 00:00:01,000\r\nHello\r\nWorld\r\n\r\n2\r\n00:00:01.000 --> 00:00:02.125\r\nNext")
    precondition(cues.count == 2)
    precondition(CaptionCue.active(in: cues, seconds: 0.124) == nil)
    precondition(CaptionCue.active(in: cues, seconds: 0.125) == "Hello\nWorld")
    precondition(CaptionCue.active(in: cues, seconds: 1) == "Next")
    precondition(CaptionCue.active(in: cues, seconds: 2.125) == nil)
    let roundTrip = try CaptionCue.parse(CaptionCue.srt(cues))
    precondition(roundTrip == cues)
    for bad in ["bad input", "00:00:02,000 --> 00:00:01,000\nText", CaptionCue.srt(cues + cues), "00:00:00,000 --> 00:00:05,000"] {
        do { _ = try CaptionCue.parse(bad); fatalError("Unexpectedly accepted malformed SRT") } catch is CaptionError {}
    }
    var settings = ProjectSettings()
    settings.captions = cues
    settings.music = Soundtrack(file: "test.m4a", name: "Theme")
    for ratio in CanvasRatio.allCases {
        settings.canvas = ratio
        for edge in [720, 1080, 2160] {
            settings.shortEdge = edge
            precondition(min(settings.width, settings.height) == edge)
            precondition(settings.width.isMultiple(of: 2) && settings.height.isMultiple(of: 2))
        }
    }
    settings.fps = 60
    try engine.configure(settings)
    try engine.undo()
    precondition(engine.settings == ProjectSettings())
    try engine.redo()
    let second = ProjectEntry(name: "  A copy / with punctuation  ")
    try store.save(engine, as: second)
    library.activate(second)
    try store.update(library)
    let restored = try store.library()
    precondition(restored.current.name == "A copy / with punctuation" && restored.projects.count == 2)
    let loaded = try store.open(restored.current)
    precondition(loaded.clips == engine.clips && loaded.settings == settings && !loaded.canUndo)
    try loaded.remove(clip: copy)
    try store.save(loaded, as: second)
    let previous = try store.open(original)
    precondition(previous.clips == prior.clips && previous.duration == 8)
    let bad = Data("corrupt".utf8)
    try bad.write(to: store.url(second))
    do { _ = try store.open(second); fatalError("Read corrupt project") } catch {}
    let unchanged = try Data(contentsOf: store.url(second))
    precondition(unchanged == bad && previous.clips == prior.clips)
    print("PASS Swift bridge, speed matrix, ripple edits, undo, captions, settings, copy, relaunch and corrupt file protection")
}
try verify()
