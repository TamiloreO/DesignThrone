import AVFoundation
import CoreGraphics
import CoreVideo
import Foundation
import XCTest
@testable import VideoEditor

/// Real AVFoundation I/O, not mocks: all media is generated in the test sandbox.
@MainActor
final class RenderIntegrationTests: XCTestCase {
    func testHalfSpeedPortraitRotatedMonoExport() async throws {
        try await assertExport(speed: 0.5, canvas: .portrait, rotated: true, filter: .mono)
    }

    func testDoubleSpeedSquareColorExport() async throws {
        try await assertExport(speed: 2, canvas: .square, rotated: false, filter: .none)
    }

    func testEmptyTimelineProducesNoComposition() async throws {
        let result = try await CompositionBuilder.build(
            clips: [], assets: [:], settings: ProjectSettings(), musicURL: nil
        )
        XCTAssertNil(result)
    }

    func testMissingMediaDoesNotProduceBlankComposition() async throws {
        let clip = TimelineClip(id: 1, media: 99, start: 0, duration: 1,
                                sourceIn: 0, sourceOut: 1, speed: 1)
        // Either a deliberate validation error or nil is safe. Returning a
        // composition with no usable video would enable a misleading blank export.
        do {
            let result = try await CompositionBuilder.build(
                clips: [clip], assets: [:], settings: ProjectSettings(), musicURL: nil
            )
            XCTAssertNil(result, "An unresolved media ID must not produce an exportable composition")
        } catch CompositionError.missingMedia(let id) {
            XCTAssertEqual(id, clip.id)
        } catch {
            XCTFail("Unexpected error for unresolved media: \(error)")
        }
    }

    func testMissingSourceFileDoesNotProduceBlankComposition() async throws {
        let missing = FileManager.default.temporaryDirectory
            .appendingPathComponent("missing-\(UUID().uuidString).mp4")
        let media = MediaAsset(id: 99, url: missing, duration: 1,
                               naturalSize: CGSize(width: 96, height: 64),
                               preferredTransform: .identity)
        let clip = TimelineClip(id: 1, media: 99, start: 0, duration: 1,
                                sourceIn: 0, sourceOut: 1, speed: 1)
        do {
            let result = try await CompositionBuilder.build(
                clips: [clip], assets: [99: media], settings: ProjectSettings(), musicURL: nil
            )
            XCTAssertNil(result, "A missing file must not produce an exportable composition")
        } catch CompositionError.missingMedia(let id) {
            XCTAssertEqual(id, clip.id)
        } catch {
            XCTFail("Unexpected error for missing source file: \(error)")
        }
    }

    private func assertExport(speed: Double, canvas: CanvasRatio, rotated: Bool,
                              filter: ClipFilter) async throws {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("render-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let sourceURL = directory.appendingPathComponent("fixture.mp4")
        try await makeFixture(at: sourceURL, rotated: rotated)

        let source = AVURLAsset(url: sourceURL)
        let sourceDuration = try await source.load(.duration).seconds
        XCTAssertEqual(sourceDuration, 1, accuracy: 1.0 / 30)
        let sourceTracks = try await source.loadTracks(withMediaType: .video)
        let sourceTrack = try XCTUnwrap(sourceTracks.first)
        let sourceSize = try await sourceTrack.load(.naturalSize)
        let sourceTransform = try await sourceTrack.load(.preferredTransform)
        let media = MediaAsset(id: 1, url: sourceURL, duration: sourceDuration,
                               naturalSize: sourceSize, preferredTransform: sourceTransform)

        // Exercise the same engine settings path as the app rather than manually
        // manufacturing an already-retimed clip.
        let engine = Engine()
        var settings = ProjectSettings()
        settings.canvas = canvas
        settings.shortEdge = 720
        settings.fps = 30
        try engine.configure(settings)
        let id = try engine.append(media: 1, sourceIn: 0, sourceOut: sourceDuration)
        var style = ClipStyle()
        style.title = "TEST"
        style.titlePosition = .bottom
        style.filter = filter
        style.volume = 0.25
        try engine.configure(clip: id, speed: speed, style: style)
        let expectedDuration = sourceDuration / speed
        XCTAssertEqual(engine.duration, expectedDuration, accuracy: 0.002)
        XCTAssertEqual(engine.clips.first?.style, style)
        XCTAssertEqual(engine.settings, settings)

        let built = try await CompositionBuilder.build(
            clips: engine.clips, assets: [1: media], settings: engine.settings, musicURL: nil
        )
        let result = try XCTUnwrap(built)
        XCTAssertEqual(result.composition.duration.seconds, expectedDuration, accuracy: 1.0 / 30)
        XCTAssertEqual(result.videoComposition.renderSize,
                       CGSize(width: CGFloat(settings.width), height: CGFloat(settings.height)))
        var progressValues: [Double] = []
        let output = try await ExportService.export(
            result, named: "integration-\(UUID().uuidString)",
            progress: { progressValues.append($0) }
        )
        defer { try? FileManager.default.removeItem(at: output) }
        XCTAssertEqual(output.pathExtension.lowercased(), "mp4")
        let attributes = try FileManager.default.attributesOfItem(atPath: output.path)
        XCTAssertGreaterThan((attributes[.size] as? NSNumber)?.intValue ?? 0, 1_000)
        XCTAssertTrue(progressValues.allSatisfy { $0.isFinite && (0...1).contains($0) })

        // Reopen the exported file: composition metadata alone cannot catch
        // export failures, incorrect output geometry, or black rendered frames.
        let exported = AVURLAsset(url: output)
        let duration = try await exported.load(.duration).seconds
        XCTAssertEqual(duration, expectedDuration, accuracy: 2.0 / Double(settings.fps))
        let exportedTracks = try await exported.loadTracks(withMediaType: .video)
        let track = try XCTUnwrap(exportedTracks.first)
        let size = try await track.load(.naturalSize)
        let transform = try await track.load(.preferredTransform)
        let displayed = CGRect(origin: .zero, size: size).applying(transform)
        XCTAssertEqual(abs(displayed.width), CGFloat(settings.width), accuracy: 1)
        XCTAssertEqual(abs(displayed.height), CGFloat(settings.height), accuracy: 1)
        let generator = AVAssetImageGenerator(asset: exported)
        generator.appliesPreferredTrackTransform = true
        let frame = try await generator.image(at: CMTime(seconds: duration / 2,
                                                         preferredTimescale: 600)).image
        XCTAssertEqual(frame.width, settings.width)
        XCTAssertEqual(frame.height, settings.height)
        if rotated {
            // The 90-degree source rotation makes left/right bands top/bottom.
            // These samples would lie in black letterboxing if rotation were lost.
            let top = try sample(frame, x: 0.5, y: 0.3)
            let bottom = try sample(frame, x: 0.5, y: 0.7)
            for pixel in [top, bottom] {
                XCTAssertGreaterThan(pixel.reduce(0, +), 30, "Video must not render black")
                XCTAssertLessThan(abs(pixel[0] - pixel[1]), 18, "Mono filter must remove color")
                XCTAssertLessThan(abs(pixel[1] - pixel[2]), 18, "Mono filter must remove color")
            }
            XCTAssertGreaterThan(abs(top[0] - bottom[0]), 30, "Distinct fixture bands must survive rendering")
        } else {
            let left = try sample(frame, x: 0.25, y: 0.4)
            let right = try sample(frame, x: 0.75, y: 0.4)
            XCTAssertGreaterThan(left[0], 150, "Yellow source band must survive export")
            XCTAssertGreaterThan(left[1], 150)
            XCTAssertLessThan(left[2], 100)
            XCTAssertGreaterThan(right[2], 150, "Blue source band must survive export")
            XCTAssertLessThan(right[0], 100)
            XCTAssertLessThan(right[1], 100)
        }
    }

    /// One second of H.264, 96x64, yellow on the left and blue on the right.
    /// Static bands make codec tolerances and midpoint sampling deterministic.
    private func makeFixture(at url: URL, rotated: Bool) async throws {
        let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
        let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
            AVVideoCodecKey: AVVideoCodecType.h264,
            AVVideoWidthKey: 96,
            AVVideoHeightKey: 64
        ])
        input.expectsMediaDataInRealTime = false
        if rotated {
            input.transform = CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: 64, ty: 0)
        }
        let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: input,
            sourcePixelBufferAttributes: [
                kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
                kCVPixelBufferWidthKey as String: 96,
                kCVPixelBufferHeightKey as String: 64,
                kCVPixelBufferIOSurfacePropertiesKey as String: [:]
            ])
        XCTAssertTrue(writer.canAdd(input))
        writer.add(input)
        guard writer.startWriting() else { throw writer.error ?? FixtureError.writerFailed }
        writer.startSession(atSourceTime: .zero)
        defer { if writer.status == .writing { writer.cancelWriting() } }
        let deadline = Date().addingTimeInterval(20)
        for index in 0..<30 {
            while !input.isReadyForMoreMediaData {
                guard writer.status == .writing, Date() < deadline else {
                    throw writer.error ?? FixtureError.writerTimedOut
                }
                try await Task.sleep(nanoseconds: 10_000_000)
            }
            var buffer: CVPixelBuffer?
            let status = CVPixelBufferCreate(kCFAllocatorDefault, 96, 64,
                                            kCVPixelFormatType_32BGRA, nil, &buffer)
            guard status == kCVReturnSuccess, let buffer else { throw FixtureError.pixelBufferFailed }
            CVPixelBufferLockBaseAddress(buffer, [])
            guard let base = CVPixelBufferGetBaseAddress(buffer) else {
                CVPixelBufferUnlockBaseAddress(buffer, [])
                throw FixtureError.pixelBufferFailed
            }
            let bytes = base.assumingMemoryBound(to: UInt8.self)
            let stride = CVPixelBufferGetBytesPerRow(buffer)
            for y in 0..<64 {
                for x in 0..<96 {
                    let offset = y * stride + x * 4
                    bytes[offset] = x < 48 ? 0 : 255
                    bytes[offset + 1] = x < 48 ? 255 : 0
                    bytes[offset + 2] = x < 48 ? 255 : 0
                    bytes[offset + 3] = 255
                }
            }
            CVPixelBufferUnlockBaseAddress(buffer, [])
            guard adaptor.append(buffer, withPresentationTime: CMTime(value: Int64(index), timescale: 30)) else {
                throw writer.error ?? FixtureError.writerFailed
            }
        }
        input.markAsFinished()
        writer.endSession(atSourceTime: CMTime(value: 1, timescale: 1))
        await writer.finishWriting()
        guard writer.status == .completed else { throw writer.error ?? FixtureError.writerFailed }
    }

    /// Average a small patch; avoids exact codec-dependent single-pixel values.
    private func sample(_ image: CGImage, x: Double, y: Double) throws -> [Double] {
        let width = image.width
        let height = image.height
        var bytes = [UInt8](repeating: 0, count: width * height * 4)
        return try bytes.withUnsafeMutableBytes { storage in
            let context = try XCTUnwrap(CGContext(
                data: storage.baseAddress, width: width, height: height,
                bitsPerComponent: 8, bytesPerRow: width * 4,
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue |
                    CGBitmapInfo.byteOrder32Big.rawValue
            ))
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            let pixels = storage.bindMemory(to: UInt8.self)
            let centerX = Int(Double(width) * x)
            let centerY = Int(Double(height) * y)
            var sum = [Double](repeating: 0, count: 3)
            var count = 0.0
            for row in max(0, centerY - 3)...min(height - 1, centerY + 3) {
                for column in max(0, centerX - 3)...min(width - 1, centerX + 3) {
                    let offset = (row * width + column) * 4
                    for channel in 0..<3 { sum[channel] += Double(pixels[offset + channel]) }
                    count += 1
                }
            }
            return sum.map { $0 / count }
        }
    }
}

private enum FixtureError: Error {
    case writerFailed
    case writerTimedOut
    case pixelBufferFailed
}
