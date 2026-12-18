import { dimensions, locate, total, type Asset, type Clip, type Project } from './model'

const finite = (value: number, fallback = 0) => Number.isFinite(value) ? value : fallback
const bound = (value: number, low: number, high: number) => Math.min(high, Math.max(low, finite(value, low)))
const aborted = () => new DOMException('Operation cancelled', 'AbortError')
const check = (signal: AbortSignal) => { if (signal.aborted) throw aborted() }

function validated(project: Project): Project {
  if (!project || !Array.isArray(project.clips) || !Array.isArray(project.assets)) throw new Error('Invalid project')
  if (!/^\d+(?:\.\d+)?:\d+(?:\.\d+)?$/.test(project.aspect) || project.aspect.split(':').some(x => Number(x) <= 0) || !Number.isFinite(project.resolution) || project.resolution <= 0) throw new Error('Invalid video dimensions')
  const size = dimensions(project)
  if (size.some(n => !Number.isFinite(n) || n < 2 || n > 16384)) throw new Error('Unsupported video dimensions')
  const clips = project.clips.map(c => {
    if (!c || !Number.isFinite(c.start) || !Number.isFinite(c.end) || c.start < 0 || c.end <= c.start) throw new Error('A clip has an invalid trim range')
    return { ...c, speed: bound(finite(c.speed, 1), .25, 4), zoom: finite(c.zoom, 1), brightness: finite(c.brightness, 1), contrast: finite(c.contrast, 1), saturation: finite(c.saturation, 1), volume: finite(c.volume, 1), title: typeof c.title === 'string' ? c.title : '' }
  })
  const result = { ...project, clips, assets: project.assets.filter(a => a && typeof a.id === 'string' && ['video', 'image', 'audio'].includes(a.kind)), captions: Array.isArray(project.captions) ? project.captions.filter(Boolean) : [], fps: bound(finite(project.fps, 30), 1, 120) }
  if (!Number.isFinite(total(result))) throw new Error('Invalid project duration')
  return result
}

function stableURL(asset: Asset): string {
  if (!asset.url) throw new Error(`Missing media URL: ${asset.name}`)
  const url = new URL(asset.url, document.baseURI)
  if (url.protocol !== 'blob:' && (url.origin !== location.origin || !['http:', 'https:'].includes(url.protocol))) throw new Error('Media must use a same-origin or Blob URL')
  return url.href
}

function waitFor(target: EventTarget, event: string, signal?: AbortSignal, timeout = 20000): Promise<void> {
  return new Promise((resolve, reject) => {
    const clean = () => {
      clearTimeout(timer)
      target.removeEventListener(event, success)
      target.removeEventListener('error', failure)
      signal?.removeEventListener('abort', cancel)
    }
    const success = () => { clean(); resolve() }
    const failure = () => { clean(); reject(new Error('Unable to decode media; check its format and URL')) }
    const cancel = () => { clean(); reject(aborted()) }
    const timer = setTimeout(() => { clean(); reject(new Error(`Timed out waiting for media (${event})`)) }, timeout)
    target.addEventListener(event, success, { once: true })
    target.addEventListener('error', failure, { once: true })
    signal?.addEventListener('abort', cancel, { once: true })
    if (signal?.aborted) cancel()
  })
}

function cancellable<T>(promise: Promise<T>, signal: AbortSignal): Promise<T> {
  return new Promise((resolve, reject) => {
    const cancel = () => reject(aborted())
    signal.addEventListener('abort', cancel, { once: true })
    promise.then(value => { signal.removeEventListener('abort', cancel); signal.aborted ? reject(aborted()) : resolve(value) }, error => { signal.removeEventListener('abort', cancel); reject(error) })
    if (signal.aborted) cancel()
  })
}

function delay(ms: number, signal: AbortSignal) {
  return new Promise<void>((resolve, reject) => {
    const cancel = () => { clearTimeout(timer); reject(aborted()) }
    const timer = setTimeout(() => { signal.removeEventListener('abort', cancel); resolve() }, ms)
    signal.addEventListener('abort', cancel, { once: true })
    if (signal.aborted) cancel()
  })
}

function envelope(t: number, length: number, fadeIn: number, fadeOut: number): number {
  const incoming = Math.max(0, finite(fadeIn)), outgoing = Math.max(0, finite(fadeOut))
  return Math.max(0, Math.min(1, incoming > 0 ? t / incoming : 1, outgoing > 0 ? (length - t) / outgoing : 1))
}

function filter(clip: Clip): string {
  const base = `brightness(${bound(clip.brightness, 0, 2)}) contrast(${bound(clip.contrast, 0, 2)}) saturate(${bound(clip.saturation, 0, 2)})`
  const looks: Record<string, string> = { Original: '', Mono: 'grayscale(1)', Vivid: 'saturate(1.5) contrast(1.12)', Sepia: 'sepia(1)', Warm: 'sepia(.25) saturate(1.15) hue-rotate(-10deg)', Cool: 'sepia(.15) hue-rotate(170deg)', Negative: 'invert(1)' }
  return `${base} ${looks[clip.filter] ?? ''}`.trim()
}

type Resource = { asset: Asset; image?: HTMLImageElement; media?: HTMLMediaElement; gain?: GainNode; source?: MediaElementAudioSourceNode }

/** Shared canvas renderer and transport; each export owns an isolated instance. */
class Engine {
  private ctx: CanvasRenderingContext2D
  private resources = new Map<string, Promise<Resource>>()
  private loaded = new Set<Resource>()
  private operation?: AbortController
  private lifetime = new AbortController()
  private disposed = false
  private audio?: AudioContext
  private master?: GainNode
  private destination?: MediaStreamAudioDestinationNode
  private active?: Resource
  private activeClip = ''
  private music?: Resource

  constructor(private canvas: HTMLCanvasElement, private fullSize = false) {
    const context = canvas.getContext('2d')
    if (!context) throw new Error('Canvas rendering is not available')
    this.ctx = context
  }

  private begin() {
    if (this.disposed) throw new Error('Player has been destroyed')
    this.stop()
    this.operation = new AbortController()
    return this.operation.signal
  }

  private resize(p: Project) {
    const [w, h] = dimensions(p), scale = this.fullSize ? 1 : Math.min(1, 960 / Math.max(w, h))
    const width = Math.max(1, Math.round(w * scale)), height = Math.max(1, Math.round(h * scale))
    if (this.canvas.width !== width) this.canvas.width = width
    if (this.canvas.height !== height) this.canvas.height = height
  }

  private resource(asset: Asset): Promise<Resource> {
    const key = `${asset.id}:${asset.kind}:${asset.url}`
    const existing = this.resources.get(key)
    if (existing) return existing
    const promise = (async () => {
      if (this.disposed) throw new Error('Player has been destroyed')
      const url = stableURL(asset), result: Resource = { asset }
      if (asset.kind === 'image') {
        const image = new Image()
        result.image = image
        this.loaded.add(result)
        const ready = waitFor(image, 'load', this.lifetime.signal)
        image.src = url
        await ready
        if (!image.naturalWidth) throw new Error(`Empty image: ${asset.name}`)
      } else {
        const media = asset.kind === 'video' ? document.createElement('video') : document.createElement('audio')
        result.media = media
        this.loaded.add(result)
        media.preload = 'auto'
        media.muted = true
        if (media instanceof HTMLVideoElement) media.playsInline = true
        const ready = waitFor(media, 'loadeddata', this.lifetime.signal)
        media.src = url
        media.load()
        await ready
      }
      if (this.disposed) throw new Error('Player has been destroyed')
      return result
    })()
    this.resources.set(key, promise)
    // A failed load can be retried; prevent unhandled preload rejections.
    void promise.catch(() => this.resources.delete(key))
    return promise
  }

  private connect(resource: Resource) {
    if (!this.audio || !this.master || !resource.media || resource.source) return
    resource.source = this.audio.createMediaElementSource(resource.media)
    resource.gain = this.audio.createGain()
    resource.gain.gain.value = 0
    resource.source.connect(resource.gain).connect(this.master)
    resource.media.muted = false
  }

  async audioOutput(recording: boolean): Promise<MediaStreamAudioDestinationNode | undefined> {
    if (!this.audio) {
      if (typeof AudioContext === 'undefined') {
        if (recording) throw new Error('WebAudio is required for audible export')
        return undefined
      }
      this.audio = new AudioContext()
      this.master = this.audio.createGain()
      if (recording) {
        this.destination = this.audio.createMediaStreamDestination()
        this.master.connect(this.destination)
      } else this.master.connect(this.audio.destination)
    }
    await this.audio.resume()
    if (this.audio.state !== 'running') throw new Error('Audio is blocked; start playback or export with a user gesture')
    return this.destination
  }

  async preload(p: Project, signal: AbortSignal) {
    const ids = new Set(p.clips.map(c => c.assetId))
    if (p.musicId) ids.add(p.musicId)
    await cancellable(Promise.all(p.assets.filter(a => ids.has(a.id)).map(a => this.resource(a))), signal)
  }

  private async position(media: HTMLMediaElement, time: number, signal: AbortSignal) {
    check(signal)
    const end = Number.isFinite(media.duration) ? Math.max(0, media.duration - .001) : time
    const target = Math.min(Math.max(0, time), end)
    if (Math.abs(media.currentTime - target) < .015 && media.readyState >= 2 && !media.seeking) return
    const ready = waitFor(media, 'seeked', signal)
    try { media.currentTime = target } catch (error) { // Remove the event wait even when the assignment fails.
      void ready.catch(() => {})
      throw error
    }
    await ready
    check(signal)
  }

  private async frame(p: Project, t: number, playing: boolean, signal: AbortSignal) {
    check(signal)
    const found = locate(p, t)
    if (!found) { this.paint(p, t); return }
    const { clip, local } = found
    const asset = p.assets.find(a => a.id === clip.assetId && a.kind !== 'audio')
    let resource: Resource | undefined
    if (asset) resource = await cancellable(this.resource(asset), signal)
    check(signal)
    const clipKey = `${found.index}:${clip.id}`
    if (this.active !== resource || this.activeClip !== clipKey) {
      this.active?.media?.pause()
      if (this.active?.gain) this.active.gain.gain.value = 0
      this.active = resource
      this.activeClip = clipKey
      if (resource?.media) {
        this.connect(resource)
        resource.media.playbackRate = clip.speed
        await this.position(resource.media, clip.start + local * clip.speed, signal)
        if (playing) await cancellable(resource.media.play(), signal)
      }
    } else if (resource?.media && !playing) {
      resource.media.pause()
      await this.position(resource.media, clip.start + local * clip.speed, signal)
    } else if (resource?.media) {
      resource.media.playbackRate = clip.speed
      const expected = clip.start + local * clip.speed
      if (Math.abs(resource.media.currentTime - expected) > .3) await this.position(resource.media, expected, signal)
      if (resource.media.paused && !resource.media.ended) await cancellable(resource.media.play(), signal)
    }
    check(signal)
    if (resource?.gain) resource.gain.gain.value = bound(clip.volume, 0, 2) * envelope(local, (clip.end - clip.start) / clip.speed, clip.audioIn, clip.audioOut)
    if (this.music?.gain) this.music.gain.gain.value = bound(p.musicVolume, 0, 1) * envelope(t, total(p), p.musicIn, p.musicOut)
    this.paint(p, t, clip, local, resource)
  }

  private paint(p: Project, t: number, clip?: Clip, local = 0, resource?: Resource) {
    const ctx = this.ctx, w = this.canvas.width, h = this.canvas.height
    ctx.save()
    ctx.setTransform(1, 0, 0, 1, 0, 0)
    ctx.globalAlpha = 1
    ctx.filter = 'none'
    ctx.fillStyle = '#000'
    ctx.fillRect(0, 0, w, h)
    if (clip) {
      const image = resource?.image ?? resource?.media
      const iw = resource?.image?.naturalWidth ?? (resource?.media instanceof HTMLVideoElement ? resource.media.videoWidth : 0)
      const ih = resource?.image?.naturalHeight ?? (resource?.media instanceof HTMLVideoElement ? resource.media.videoHeight : 0)
      if (image && iw > 0 && ih > 0) {
        ctx.save()
        const angle = finite(clip.rotation) * Math.PI / 180
        const rw = Math.abs(iw * Math.cos(angle)) + Math.abs(ih * Math.sin(angle))
        const rh = Math.abs(iw * Math.sin(angle)) + Math.abs(ih * Math.cos(angle))
        const scale = (clip.fill ? Math.max(w / rw, h / rh) : Math.min(w / rw, h / rh)) * bound(clip.zoom, .01, 20)
        ctx.translate(w / 2, h / 2)
        ctx.rotate(angle)
        ctx.scale(clip.mirror ? -scale : scale, scale)
        ctx.filter = filter(clip)
        ctx.globalAlpha = envelope(local, (clip.end - clip.start) / clip.speed, clip.fadeIn, clip.fadeOut)
        ctx.drawImage(image as CanvasImageSource, -iw / 2, -ih / 2, iw, ih)
        ctx.restore()
      }
      if (clip.title?.trim()) {
        const y = clip.titlePosition === 'Top' ? h * .14 : clip.titlePosition === 'Center' ? h * .5 : h * .8
        this.text(clip.title, y, Math.max(14, h * .055), false)
      }
    }
    const captions = p.captions.filter(c => Number.isFinite(c.start) && Number.isFinite(c.end) && c.start <= t && t < c.end && typeof c.text === 'string').map(c => c.text).join('\n')
    if (captions) this.text(captions, h * .92, Math.max(12, h * .037), true)
    ctx.restore()
  }

  private text(text: string, y: number, size: number, bottom: boolean) {
    const ctx = this.ctx, w = this.canvas.width, h = this.canvas.height
    ctx.save()
    ctx.filter = 'none'
    ctx.globalAlpha = 1
    ctx.font = `600 ${size}px sans-serif`
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    const lines: string[] = []
    for (const paragraph of text.replace(/\r/g, '').split('\n')) {
      let line = ''
      for (const word of paragraph.split(/\s+/)) {
        const next = line ? `${line} ${word}` : word
        if (ctx.measureText(next).width > w * .88 && line) { lines.push(line); line = word } else line = next
      }
      lines.push(line)
    }
    const step = size * 1.25
    const start = bottom ? y - (lines.length - 1) * step : y - (lines.length - 1) * step / 2
    ctx.lineJoin = 'round'
    ctx.lineWidth = Math.max(2, size * .12)
    ctx.strokeStyle = 'rgba(0,0,0,.85)'
    ctx.fillStyle = '#fff'
    lines.forEach((line, i) => {
      const at = bound(start + i * step, size / 2, h - size / 2)
      ctx.strokeText(line, w / 2, at, w * .9)
      ctx.fillText(line, w / 2, at, w * .9)
    })
    ctx.restore()
  }

  async seek(project: Project, t: number): Promise<void> {
    const signal = this.begin()
    try {
      const p = validated(project)
      await delay(30, signal)
      this.resize(p)
      await this.frame(p, bound(t, 0, total(p)), false, signal)
    } catch (error) { if (!signal.aborted) { this.stop(); throw error } }
  }

  async play(project: Project, from: number, muted: boolean, onTime: (t: number) => void): Promise<void> {
    const signal = this.begin()
    try {
      const p = validated(project), end = total(p)
      this.resize(p)
      let time = bound(from, 0, end)
      if (!end || time >= end) { await this.frame(p, end, false, signal); onTime(end); return }
      await cancellable(this.audioOutput(this.fullSize), signal)
      check(signal)
      if (this.master) this.master.gain.value = muted ? 0 : 1
      const musicAsset = p.assets.find(a => a.id === p.musicId && a.kind === 'audio')
      if (musicAsset) {
        this.music = await cancellable(this.resource(musicAsset), signal)
        check(signal)
        this.connect(this.music)
        const media = this.music.media!
        media.loop = true
        media.playbackRate = 1
        await this.position(media, Number.isFinite(media.duration) && media.duration > 0 ? time % media.duration : 0, signal)
        await cancellable(media.play(), signal)
      }
      await this.frame(p, time, true, signal)
      onTime(time)
      let previous = performance.now()
      while (time < end) {
        await delay(1000 / p.fps, signal)
        check(signal)
        const now = performance.now()
        time = Math.min(end, time + (now - previous) / 1000)
        await this.frame(p, time, time < end, signal)
        check(signal)
        onTime(time)
        previous = now
      }
    } catch (error) { if (!signal.aborted) throw error }
    finally { if (this.operation?.signal === signal) this.stop() }
  }

  stop(): void {
    this.operation?.abort()
    this.operation = undefined
    for (const resource of this.loaded) {
      resource.media?.pause()
      if (resource.gain) resource.gain.gain.value = 0
    }
    this.active = undefined
    this.activeClip = ''
    this.music = undefined
  }

  destroy(): void {
    this.stop()
    this.disposed = true
    this.lifetime.abort()
    for (const resource of this.loaded) {
      resource.source?.disconnect()
      resource.gain?.disconnect()
      if (resource.media) { resource.media.removeAttribute('src'); resource.media.load() }
      if (resource.image) resource.image.src = ''
    }
    this.loaded.clear()
    this.resources.clear()
    this.master?.disconnect()
    if (this.audio) void this.audio.close().catch(() => {})
  }
}

export class Player {
  private engine: Engine
  constructor(canvas: HTMLCanvasElement) { this.engine = new Engine(canvas) }
  seek(project: Project, t: number): Promise<void> { return this.engine.seek(project, t) }
  play(project: Project, from: number, muted: boolean, onTime: (t: number) => void): Promise<void> { return this.engine.play(project, from, muted, onTime) }
  stop(): void { this.engine.stop() }
  destroy(): void { this.engine.destroy() }
}

const containers: Record<string, string[]> = {
  WebM: ['video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm'],
  MP4: ['video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4']
}
function mimeFor(format: string): string | undefined {
  if (typeof MediaRecorder === 'undefined' || typeof MediaRecorder.isTypeSupported !== 'function') return undefined
  return containers[format]?.find(mime => MediaRecorder.isTypeSupported(mime))
}
export function formats(): string[] { return Object.keys(containers).filter(format => !!mimeFor(format)) }

/** Real-time, local-only export. No connection to the speaker destination is made. */
export async function exportVideo(project: Project, format: string, onProgress: (fraction: number) => void, signal: AbortSignal): Promise<Blob> {
  check(signal)
  const p = validated(project), length = total(p), mime = mimeFor(format)
  if (!length) throw new Error('Add a clip before exporting')
  if (!mime) throw new Error(`Export format ${format} is not supported by this browser`)
  const canvas = document.createElement('canvas')
  if (typeof canvas.captureStream !== 'function') throw new Error('Canvas video capture is not supported by this browser')
  const engine = new Engine(canvas, true)
  let stream: MediaStream | undefined, recorder: MediaRecorder | undefined
  const chunks: Blob[] = []
  const cancel = () => { engine.stop(); if (recorder?.state !== 'inactive') recorder?.stop() }
  signal.addEventListener('abort', cancel, { once: true })
  try {
    onProgress(0)
    // Resume audio immediately, while the caller's user activation is still available.
    const audio = await cancellable(engine.audioOutput(true), signal)
    await engine.preload(p, signal)
    await cancellable(engine.seek(p, 0), signal)
    check(signal)
    stream = canvas.captureStream(p.fps)
    for (const track of audio?.stream.getAudioTracks() ?? []) stream.addTrack(track)
    recorder = new MediaRecorder(stream, { mimeType: mime, videoBitsPerSecond: Math.round(Math.max(2500000, canvas.width * canvas.height * p.fps * .16)), audioBitsPerSecond: 192000 })
    const recording = recorder
    const finished = new Promise<void>((resolve, reject) => {
      recording.ondataavailable = event => { if (event.data.size) chunks.push(event.data) }
      recording.onstop = () => resolve()
      recording.onerror = () => { engine.stop(); reject(new Error('Video recording failed')) }
    })
    // Attach a rejection handler immediately; playback and recording run concurrently.
    void finished.catch(() => {})
    recording.start(250)
    await Promise.race([engine.play(p, 0, false, t => onProgress(Math.min(.999, t / length))), finished.then(() => { if (signal.aborted) throw aborted(); throw new Error('Recording stopped unexpectedly') })])
    check(signal)
    if (recording.state !== 'inactive') recording.stop()
    await cancellable(finished, signal)
    check(signal)
    const blob = new Blob(chunks, { type: recording.mimeType || mime })
    if (!blob.size) throw new Error('The browser produced an empty recording')
    onProgress(1)
    return blob
  } finally {
    signal.removeEventListener('abort', cancel)
    engine.stop()
    if (recorder && recorder.state !== 'inactive') recorder.stop()
    stream?.getTracks().forEach(track => track.stop())
    engine.destroy()
  }
}
