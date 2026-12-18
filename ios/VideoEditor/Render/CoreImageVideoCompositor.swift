import AVFoundation
import CoreGraphics
import CoreImage
import CoreText
import CoreVideo
import Foundation

/// Immutable snapshots avoid reading editor state from AVFoundation's threads.
/// Even a plain clip must use the compositor (passthrough would bypass titles,
/// fit/fill, color conversion and black timeline gaps).
final class ClipRenderInstruction: NSObject, AVVideoCompositionInstructionProtocol, @unchecked Sendable {
    let timeRange: CMTimeRange
    let enablePostProcessing = false
    let containsTweening: Bool
    let passthroughTrackID = kCMPersistentTrackID_Invalid
    let requiredSourceTrackIDs: [NSValue]?
    let trackID: CMPersistentTrackID?
    let preferredTransform: CGAffineTransform
    let naturalSize: CGSize
    let renderSize: CGSize
    let effects: RenderEffects?
    let captions: [CaptionCue]

    init(timeRange: CMTimeRange, renderSize: CGSize) {
        self.timeRange = timeRange
        self.renderSize = renderSize
        trackID = nil
        requiredSourceTrackIDs = []
        preferredTransform = .identity
        naturalSize = .zero
        effects = nil
        captions = []
        containsTweening = false
        super.init()
    }

    init(
        timeRange: CMTimeRange, trackID: CMPersistentTrackID,
        preferredTransform: CGAffineTransform, naturalSize: CGSize,
        renderSize: CGSize, style: ClipStyle, captions: [CaptionCue]
    ) {
        self.timeRange = timeRange
        self.trackID = trackID
        self.requiredSourceTrackIDs = [NSNumber(value: trackID)]
        self.preferredTransform = preferredTransform
        self.naturalSize = naturalSize
        self.renderSize = renderSize
        self.captions = captions
        effects = RenderEffects(style)
        containsTweening = !captions.isEmpty || style.fadeIn > 0 || style.fadeOut > 0
        super.init()
    }
}

struct RenderEffects: Sendable {
    let zoom: Double
    let brightness: Double
    let contrast: Double
    let saturation: Double
    let quarterTurns: Int
    let mirrored: Bool
    let fill: Bool
    let fadeIn: Double
    let fadeOut: Double
    let title: String
    /// Normalized title center measured upward from the bottom of a CI image.
    let titleAnchor: Double
    let filterName: String?

    init(_ style: ClipStyle) {
        zoom = style.zoom
        brightness = style.brightness
        contrast = style.contrast
        saturation = style.saturation
        quarterTurns = style.quarterTurns
        mirrored = style.mirrored
        fill = style.fill
        fadeIn = style.fadeIn
        fadeOut = style.fadeOut
        title = style.title
        switch style.titlePosition {
        case .top: titleAnchor = 0.85
        case .center: titleAnchor = 0.5
        case .bottom: titleAnchor = 0.15
        }
        switch style.filter {
        case .none: filterName = nil
        case .mono: filterName = "CIPhotoEffectMono"
        case .noir: filterName = "CIPhotoEffectNoir"
        case .chrome: filterName = "CIPhotoEffectChrome"
        case .fade: filterName = "CIPhotoEffectFade"
        case .instant: filterName = "CIPhotoEffectInstant"
        case .sepia: filterName = "CISepiaTone"
        }
    }
}

/// AVFoundation makes separate instances for preview/export; both invoke exactly
/// the same renderer. CIContext is expensive, so it lives for the compositor's
/// lifetime. All rendering/cache access is serialized off the main actor.
final class CoreImageVideoCompositor: NSObject, AVVideoCompositing, @unchecked Sendable {
    private let queue = DispatchQueue(label: "VideoEditor.CoreImageCompositor", qos: .userInitiated)
    private let cancellationLock = NSLock()
    private var generation: UInt64 = 0
    private let renderer = CoreImageFrameRenderer()

    var sourcePixelBufferAttributes: [String: any Sendable]? {
        [kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA)]
    }

    var requiredPixelBufferAttributesForRenderContext: [String: any Sendable] {
        [
            kCVPixelBufferPixelFormatTypeKey as String: Int(kCVPixelFormatType_32BGRA),
            kCVPixelBufferMetalCompatibilityKey as String: true
        ]
    }

    // Deliberately SDR: AVFoundation converts source HDR/wide color frames to
    // the requested BGRA/Rec.709 pipeline rather than falsely claiming HDR support.
    var supportsWideColorSourceFrames: Bool { false }
    var supportsHDRSourceFrames: Bool { false }

    func renderContextChanged(_ newRenderContext: AVVideoCompositionRenderContext) {
        // A request carries its own render context, including size/transform and
        // buffer pool. Never allocate into a newer context for an older request.
    }

    func startRequest(_ request: AVAsynchronousVideoCompositionRequest) {
        let ticket = cancellationGeneration()
        queue.async { [self] in
            autoreleasepool {
                guard ticket == cancellationGeneration() else {
                    request.finishCancelledRequest()
                    return
                }
                do {
                    guard let instruction = request.videoCompositionInstruction as? ClipRenderInstruction else {
                        throw CompositionError.renderFailed("an unsupported composition instruction was supplied.")
                    }
                    guard let output = request.renderContext.newPixelBuffer() else {
                        throw CompositionError.renderFailed("the render context could not allocate an output buffer.")
                    }
                    let source: CVPixelBuffer?
                    if let id = instruction.trackID {
                        guard let frame = request.sourceFrame(byTrackID: id) else {
                            throw CompositionError.renderFailed("a required source video frame is missing.")
                        }
                        source = frame
                    } else {
                        source = nil // Explicit timeline gap, not missing media.
                    }
                    try renderer.render(
                        source: source, instruction: instruction,
                        at: request.compositionTime, into: output,
                        renderTransform: request.renderContext.renderTransform
                    )
                    if ticket == cancellationGeneration() {
                        request.finish(withComposedVideoFrame: output)
                    } else {
                        request.finishCancelledRequest()
                    }
                } catch {
                    if ticket == cancellationGeneration() {
                        request.finish(with: error)
                    } else {
                        request.finishCancelledRequest()
                    }
                }
            }
        }
    }

    func cancelAllPendingVideoCompositionRequests() {
        // A generation token cancels queued/in-flight requests without poisoning
        // later requests after a seek. Every request finishes exactly once.
        cancellationLock.lock()
        generation &+= 1
        cancellationLock.unlock()
    }

    private func cancellationGeneration() -> UInt64 {
        cancellationLock.lock()
        defer { cancellationLock.unlock() }
        return generation
    }
}

/// Core Image and Core Text only: no CALayer/UI view snapshots, no per-frame
/// font layout, and no independent preview implementation to drift from export.
private final class CoreImageFrameRenderer {
    private let colorSpace = CGColorSpace(name: CGColorSpace.sRGB)!
    private lazy var context = CIContext(options: [
        .workingColorSpace: colorSpace,
        .outputColorSpace: colorSpace,
        .cacheIntermediates: false
    ])
    private let titleCache: NSCache<NSString, CIImage> = {
        let cache = NSCache<NSString, CIImage>()
        cache.totalCostLimit = 32 * 1024 * 1024
        cache.countLimit = 48
        return cache
    }()

    func render(
        source: CVPixelBuffer?, instruction: ClipRenderInstruction,
        at time: CMTime, into output: CVPixelBuffer,
        renderTransform: CGAffineTransform
    ) throws {
        let canvas = CGRect(origin: .zero, size: instruction.renderSize)
        let black = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 1)).cropped(to: canvas)
        var image = black
        if let source, let effects = instruction.effects {
            var footage = CIImage(cvPixelBuffer: source)
            footage = try place(footage, instruction: instruction, effects: effects)
            if let name = effects.filterName {
                let parameters: [String: Any] = name == "CISepiaTone" ? [kCIInputIntensityKey: 1.0] : [:]
                footage = try apply(name, to: footage, parameters: parameters)
            }
            if effects.brightness != 0 || effects.contrast != 1 || effects.saturation != 1 {
                footage = try apply("CIColorControls", to: footage, parameters: [
                    kCIInputBrightnessKey: effects.brightness,
                    kCIInputContrastKey: effects.contrast,
                    kCIInputSaturationKey: effects.saturation
                ])
            }
            image = footage.cropped(to: canvas).composited(over: black)
            if !effects.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                let title = try titleImage(text: effects.title, canvas: canvas)
                let x = (canvas.width - title.extent.width) / 2
                let wantedY = canvas.height * effects.titleAnchor - title.extent.height / 2
                let y = min(max(canvas.height * 0.04, wantedY), max(canvas.height * 0.04, canvas.height * 0.96 - title.extent.height))
                image = title.transformed(by: CGAffineTransform(translationX: x, y: y)).composited(over: image)
            }
            let elapsed = max(0, CMTimeSubtract(time, instruction.timeRange.start).seconds)
            let d = instruction.timeRange.duration.seconds
            let fi = min(effects.fadeIn, d)
            let fo = min(effects.fadeOut, d)
            let incoming = fi > 0 ? min(1, elapsed / fi) : 1
            let outgoing = fo > 0 ? min(1, max(0, (d - elapsed) / fo)) : 1
            let gain = max(0, min(incoming, outgoing))
            if gain < 1 {
                // Fade the complete frame, including the title, to opaque black.
                image = try apply("CIColorMatrix", to: image, parameters: [
                    "inputRVector": CIVector(x: gain, y: 0, z: 0, w: 0),
                    "inputGVector": CIVector(x: 0, y: gain, z: 0, w: 0),
                    "inputBVector": CIVector(x: 0, y: 0, z: gain, w: 0),
                    "inputAVector": CIVector(x: 0, y: 0, z: 0, w: 1)
                ])
            }
        }
        if let text = CaptionCue.active(in: instruction.captions, seconds: time.seconds) {
            let caption = try titleImage(text: text, canvas: canvas)
            let x = (canvas.width - caption.extent.width) / 2
            let y = canvas.height * 0.055
            let box = CGRect(x: x, y: y, width: caption.extent.width, height: caption.extent.height)
            let shade = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0.65)).cropped(to: box)
            image = caption.transformed(by: CGAffineTransform(translationX: x, y: y))
                .composited(over: shade.composited(over: image))
        }
        // renderTransform accounts for AVFoundation renderScale/pixel aspect
        // ratio. Destination bounds are the actual pool dimensions, not the
        // nominal project size (preview may request a reduced-resolution pool).
        let bounds = CGRect(x: 0, y: 0, width: CGFloat(CVPixelBufferGetWidth(output)), height: CGFloat(CVPixelBufferGetHeight(output)))
        let outputBlack = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 1)).cropped(to: bounds)
        // renderContext.renderTransform, like preferredTransform, has a
        // top-left origin. Convert it before applying it to Core Image.
        let ciRenderTransform = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: canvas.height)
            .concatenating(renderTransform)
            .concatenating(CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: bounds.height))
        image = image.cropped(to: canvas).transformed(by: ciRenderTransform)
            .composited(over: outputBlack).cropped(to: bounds)
        context.render(image, to: output, bounds: bounds, colorSpace: colorSpace)
    }

    private func place(
        _ source: CIImage, instruction: ClipRenderInstruction, effects: RenderEffects
    ) throws -> CIImage {
        let extent = source.extent
        guard extent.width.isFinite, extent.height.isFinite, extent.width > 0, extent.height > 0 else {
            throw CompositionError.renderFailed("invalid decoded source geometry.")
        }
        // Scale decoded pixel coordinates to AVAssetTrack.naturalSize. This also
        // covers sources whose sample presentation dimensions differ from the
        // decoder's padded buffer dimensions.
        var image = source.transformed(by: CGAffineTransform(translationX: -extent.minX, y: -extent.minY))
        image = image.transformed(by: CGAffineTransform(
            scaleX: instruction.naturalSize.width / extent.width,
            y: instruction.naturalSize.height / extent.height
        ))
        let rawSize = instruction.naturalSize
        let avBounds = CGRect(origin: .zero, size: rawSize).applying(instruction.preferredTransform)
        // Track preferred transforms use top-left video coordinates; CI uses
        // bottom-left. Sandwich the AV transform between Y flips, otherwise
        // portrait footage turns the wrong direction or appears upside down.
        let transform = CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: rawSize.height)
            .concatenating(instruction.preferredTransform)
            .concatenating(CGAffineTransform(translationX: -avBounds.minX, y: -avBounds.minY))
            .concatenating(CGAffineTransform(a: 1, b: 0, c: 0, d: -1, tx: 0, ty: avBounds.height))
        image = normalized(image.transformed(by: transform))
        if effects.quarterTurns != 0 {
            image = normalized(image.transformed(by: CGAffineTransform(rotationAngle: -CGFloat(effects.quarterTurns) * .pi / 2)))
        }
        if effects.mirrored {
            image = normalized(image.transformed(by: CGAffineTransform(scaleX: -1, y: 1)))
        }
        let canvas = instruction.renderSize
        let sx = canvas.width / image.extent.width
        let sy = canvas.height / image.extent.height
        let scale = (effects.fill ? max(sx, sy) : min(sx, sy)) * CGFloat(effects.zoom)
        image = image.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
        return image.transformed(by: CGAffineTransform(
            translationX: (canvas.width - image.extent.width) / 2 - image.extent.minX,
            y: (canvas.height - image.extent.height) / 2 - image.extent.minY
        ))
    }

    private func normalized(_ image: CIImage) -> CIImage {
        image.transformed(by: CGAffineTransform(translationX: -image.extent.minX, y: -image.extent.minY))
    }

    private func apply(_ name: String, to image: CIImage, parameters: [String: Any]) throws -> CIImage {
        guard let filter = CIFilter(name: name) else {
            throw CompositionError.renderFailed("the Core Image filter \(name) is unavailable.")
        }
        filter.setValue(image, forKey: kCIInputImageKey)
        for (key, value) in parameters { filter.setValue(value, forKey: key) }
        guard let output = filter.outputImage else {
            throw CompositionError.renderFailed("the Core Image filter \(name) produced no image.")
        }
        return output
    }

    private func titleImage(text: String, canvas: CGRect) throws -> CIImage {
        let key = "\(Int(canvas.width))x\(Int(canvas.height)):\(text)" as NSString
        if let image = titleCache.object(forKey: key) { return image }
        let width = Int(floor(canvas.width * 0.9))
        let maxHeight = Int(floor(canvas.height * 0.8))
        guard width > 0, maxHeight > 0 else {
            throw CompositionError.renderFailed("the canvas is too small for a title.")
        }
        let padding = max(2, canvas.height * 0.012)
        let available = CGSize(width: max(1, CGFloat(width) - 2 * padding), height: max(1, CGFloat(maxHeight) - 2 * padding))
        var fontSize = max(1, min(canvas.width, canvas.height) * 0.055)
        var attributed = NSAttributedString(string: "")
        var framesetter: CTFramesetter!
        var measured = CGSize.zero
        var fitted = CFRange(location: 0, length: 0)
        var alignment = CTTextAlignment.center
        var lineBreak = CTLineBreakMode.byWordWrapping
        let paragraph = withUnsafePointer(to: &alignment) { alignmentPointer in
            withUnsafePointer(to: &lineBreak) { lineBreakPointer in
                let settings = [
                    CTParagraphStyleSetting(spec: .alignment, valueSize: MemoryLayout<CTTextAlignment>.size, value: alignmentPointer),
                    CTParagraphStyleSetting(spec: .lineBreakMode, valueSize: MemoryLayout<CTLineBreakMode>.size, value: lineBreakPointer)
                ]
                return CTParagraphStyleCreate(settings, settings.count)
            }
        }
        // Measure once per unique title. Long titles shrink rather than being
        // silently clipped; all Unicode text goes through Core Text font fallback.
        for _ in 0..<24 {
            let font = CTFontCreateWithName("HelveticaNeue-Bold" as CFString, fontSize, nil)
            attributed = NSAttributedString(string: text, attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTForegroundColorAttributeName as String): CGColor(gray: 1, alpha: 1),
                NSAttributedString.Key(kCTParagraphStyleAttributeName as String): paragraph
            ])
            framesetter = CTFramesetterCreateWithAttributedString(attributed as CFAttributedString)
            measured = CTFramesetterSuggestFrameSizeWithConstraints(
                framesetter, CFRange(location: 0, length: 0), nil, available, &fitted
            )
            if fitted.length == attributed.length { break }
            fontSize *= 0.8
        }
        guard fitted.length == attributed.length else {
            throw CompositionError.renderFailed("the title is too long to fit on the canvas.")
        }
        let height = min(maxHeight, max(1, Int(ceil(measured.height + 2 * padding))))
        guard let bitmap = CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
            space: colorSpace, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { throw CompositionError.renderFailed("could not allocate a title bitmap.") }
        let path = CGPath(rect: CGRect(x: padding, y: padding, width: available.width, height: CGFloat(height) - 2 * padding), transform: nil)
        let frame = CTFramesetterCreateFrame(framesetter, CFRange(location: 0, length: attributed.length), path, nil)
        bitmap.setShadow(offset: CGSize(width: 0, height: -1), blur: max(1, fontSize * 0.1), color: CGColor(gray: 0, alpha: 0.95))
        CTFrameDraw(frame, bitmap)
        guard let cgImage = bitmap.makeImage() else {
            throw CompositionError.renderFailed("could not rasterize the title.")
        }
        let image = CIImage(cgImage: cgImage)
        titleCache.setObject(image, forKey: key, cost: width * height * 4)
        return image
    }
}
