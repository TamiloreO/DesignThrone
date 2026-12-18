import { uid, type Asset, type Cue, type Project } from './model'

const MEDIA_TIMEOUT = 15_000
const MAX_AUDIO_BYTES = 64 * 1024 * 1024
const DB_NAME = 'thronecut-projects'
const STORE = 'projects'

type StoredAsset = Asset & { thumbnail?: Blob }
type StoredProject = Omit<Project, 'assets'> & { assets: StoredAsset[] }
type RecordData = { id: string; name: string; updated: number; project: StoredProject }

function kindOf(file: File): Asset['kind'] {
  const mime = file.type.toLowerCase().split(';')[0]
  if (mime.startsWith('image/')) return 'image'
  if (mime.startsWith('video/')) return 'video'
  if (mime.startsWith('audio/')) return 'audio'
  if (!mime || mime === 'application/octet-stream') {
    const ext = file.name.split('.').pop()?.toLowerCase() || ''
    if (/^(png|jpe?g|webp|gif|avif|bmp|svg)$/.test(ext)) return 'image'
    if (/^(mp4|webm|mov|m4v|ogv|mkv)$/.test(ext)) return 'video'
    if (/^(mp3|wav|m4a|aac|ogg|oga|flac|opus)$/.test(ext)) return 'audio'
  }
  throw new Error('Unsupported file type. Choose an image, video or audio file.')
}

function imageInfo(url: string): Promise<{ width: number; height: number }> {
  return new Promise((resolve, reject) => {
    const image = new Image()
    const timer = setTimeout(() => finish(new Error('Image loading timed out.')), MEDIA_TIMEOUT)
    function finish(error?: Error) {
      clearTimeout(timer)
      image.onload = image.onerror = null
      if (error) reject(error)
      else resolve({ width: image.naturalWidth, height: image.naturalHeight })
    }
    image.onload = () => image.naturalWidth && image.naturalHeight
      ? finish() : finish(new Error('Image has invalid dimensions.'))
    image.onerror = () => finish(new Error('Cannot decode image: unsupported codec or damaged file.'))
    image.src = url
  })
}

function mediaInfo(url: string, kind: 'video' | 'audio'): Promise<{ duration: number; width: number; height: number; thumb: string }> {
  return new Promise((resolve, reject) => {
    const media = document.createElement(kind)
    media.preload = 'auto'
    let metadata = false
    let settled = false
    const timer = setTimeout(() => finish(new Error('Media loading timed out. The codec may not be supported.')), MEDIA_TIMEOUT)
    function finish(error?: Error) {
      if (settled) return
      settled = true
      clearTimeout(timer)
      let result: { duration: number; width: number; height: number; thumb: string } | undefined
      if (!error) {
        const video = media as HTMLVideoElement
        const width = kind === 'video' ? video.videoWidth : 0
        const height = kind === 'video' ? video.videoHeight : 0
        let thumb = ''
        try {
          if (kind === 'video') {
            if (!width || !height) throw new Error('Video has invalid dimensions.')
            const canvas = document.createElement('canvas')
            const scale = Math.min(1, 480 / Math.max(width, height))
            canvas.width = Math.max(1, Math.round(width * scale))
            canvas.height = Math.max(1, Math.round(height * scale))
            const context = canvas.getContext('2d')
            if (!context) throw new Error('Video thumbnail capture is unavailable.')
            context.drawImage(video, 0, 0, canvas.width, canvas.height)
            thumb = canvas.toDataURL('image/jpeg', 0.8)
            if (!thumb.startsWith('data:image/')) throw new Error('Video thumbnail capture failed.')
          }
          result = { duration: media.duration, width, height, thumb }
        } catch (reason) { error = reason instanceof Error ? reason : new Error('Video thumbnail capture failed.') }
      }
      media.onloadedmetadata = media.onloadeddata = media.onerror = null
      media.pause()
      media.removeAttribute('src')
      media.load()
      if (error) reject(error)
      else resolve(result!)
    }
    media.onerror = () => finish(new Error('Cannot decode media: unsupported codec or damaged file.'))
    media.onloadedmetadata = () => {
      if (!Number.isFinite(media.duration) || media.duration <= 0) {
        finish(new Error('Media has an invalid or unavailable duration.'))
        return
      }
      metadata = true
      if (kind === 'audio' || media.readyState >= 2) finish()
    }
    media.onloadeddata = () => { if (metadata) finish() }
    media.src = url
    media.load()
  })
}

/** Import a local file. The returned media URL stays alive for the editor to use. */
export async function importFile(file: File): Promise<Asset> {
  const kind = kindOf(file)
  if (!file.size) throw new Error('The selected file is empty.')
  const url = URL.createObjectURL(file)
  try {
    const info = kind === 'image'
      ? { ...await imageInfo(url), duration: 5, thumb: url }
      : await mediaInfo(url, kind)
    return { id: uid(), name: file.name, kind, url, file, ...info }
  } catch (error) {
    URL.revokeObjectURL(url)
    throw error
  }
}

function withTimeout<T>(promise: Promise<T>, milliseconds: number): Promise<T> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('Operation timed out.')), milliseconds)
    promise.then(value => { clearTimeout(timer); resolve(value) }, error => { clearTimeout(timer); reject(error) })
  })
}

/** Best-effort waveform: 320 globally normalized, multichannel peak bins. */
export async function peaks(asset: Asset): Promise<number[]> {
  if (asset.kind === 'image') return []
  const AudioCtor = globalThis.AudioContext || (globalThis as typeof globalThis & { webkitAudioContext?: typeof AudioContext }).webkitAudioContext
  if (!AudioCtor || (asset.file && asset.file.size > MAX_AUDIO_BYTES)) return []
  let context: AudioContext | undefined
  try {
    let blob = asset.file
    if (!blob) {
      const response = await withTimeout(fetch(asset.url), MEDIA_TIMEOUT)
      if (!response.ok || Number(response.headers.get('content-length')) > MAX_AUDIO_BYTES) return []
      // Stream with a hard byte cap rather than buffering an unbounded response.
      if (!response.body) return []
      const reader = response.body.getReader()
      const chunks: Uint8Array<ArrayBuffer>[] = []
      let bytes = 0
      try {
        while (true) {
          const part = await withTimeout(reader.read(), MEDIA_TIMEOUT)
          if (part.done) break
          bytes += part.value.byteLength
          if (bytes > MAX_AUDIO_BYTES) { await reader.cancel(); return [] }
          chunks.push(new Uint8Array(part.value))
        }
      } finally { reader.releaseLock() }
      blob = new Blob(chunks)
    }
    if (!blob.size || blob.size > MAX_AUDIO_BYTES) return []
    context = new AudioCtor()
    const buffer = await withTimeout(context.decodeAudioData(await blob.arrayBuffer()), MEDIA_TIMEOUT)
    if (!buffer.length || !buffer.numberOfChannels || buffer.length * buffer.numberOfChannels > 50_000_000) return []
    const values = Array<number>(320).fill(0)
    let maximum = 0
    for (let channel = 0; channel < buffer.numberOfChannels; channel++) {
      const samples = buffer.getChannelData(channel)
      for (let index = 0; index < samples.length; index++) {
        const value = Math.abs(samples[index])
        if (!Number.isFinite(value)) continue
        const bin = Math.min(319, Math.floor(index * 320 / buffer.length))
        values[bin] = Math.max(values[bin], value)
        maximum = Math.max(maximum, value)
      }
    }
    return maximum ? values.map(value => value / maximum) : values
  } catch { return [] }
  finally { if (context) { try { await context.close() } catch { /* Waveforms are optional. */ } } }
}

function openDatabase(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    if (!globalThis.indexedDB) { reject(new Error('Project storage is unavailable in this browser.')); return }
    const request = indexedDB.open(DB_NAME, 1)
    let failed = false
    request.onupgradeneeded = () => {
      if (!request.result.objectStoreNames.contains(STORE)) request.result.createObjectStore(STORE, { keyPath: 'id' })
    }
    request.onerror = () => reject(new Error(`Cannot open project storage: ${request.error?.message || 'unknown error'}`))
    request.onblocked = () => { failed = true; reject(new Error('Project storage is blocked. Close other editor tabs and retry.')) }
    request.onsuccess = () => {
      if (failed) request.result.close()
      else { request.result.onversionchange = () => request.result.close(); resolve(request.result) }
    }
  })
}

async function transaction<T>(mode: IDBTransactionMode, operation: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await openDatabase()
  try {
    return await new Promise<T>((resolve, reject) => {
      const tx = db.transaction(STORE, mode)
      const request = operation(tx.objectStore(STORE))
      tx.oncomplete = () => resolve(request.result)
      tx.onerror = tx.onabort = () => reject(new Error(`Project storage failed: ${tx.error?.message || request.error?.message || 'transaction aborted'}`))
    })
  } finally { db.close() }
}

/** Save full media blobs, not session-only object URLs; static sample URLs remain unchanged. */
export async function saveProject(project: Project): Promise<void> {
  const assets: StoredAsset[] = await Promise.all(project.assets.map(async asset => {
    let file = asset.file
    if (!file && asset.url.startsWith('blob:')) {
      const response = await fetch(asset.url)
      if (!response.ok) throw new Error(`Cannot save media: ${asset.name}`)
      file = await response.blob()
    }
    let thumbnail: Blob | undefined
    if (asset.thumb.startsWith('blob:') && asset.thumb !== asset.url) {
      const response = await fetch(asset.thumb)
      if (!response.ok) throw new Error(`Cannot save thumbnail: ${asset.name}`)
      thumbnail = await response.blob()
    }
    return { ...asset, ...(file ? { file } : {}), url: file ? '' : asset.url,
      thumb: asset.thumb.startsWith('blob:') ? '' : asset.thumb, thumbnail }
  }))
  await transaction('readwrite', store => store.put({ id: project.id, name: project.name, updated: Date.now(), project: { ...project, assets } } satisfies RecordData))
}

export async function listProjects(): Promise<{ id: string; name: string; updated: number }[]> {
  const records = await transaction('readonly', store => store.getAll()) as RecordData[]
  return records.map(({ id, name, updated }) => ({ id, name, updated })).sort((a, b) => b.updated - a.updated)
}

export async function loadProject(id: string): Promise<Project> {
  const record = await transaction('readonly', store => store.get(id)) as RecordData | undefined
  if (!record) throw new Error('Project not found. It may have been deleted.')
  const created: string[] = []
  const objectUrl = (blob: Blob) => { const url = URL.createObjectURL(blob); created.push(url); return url }
  try {
    // Sequential restoration ensures all allocated URLs are tracked on failure.
    const assets: Asset[] = []
    for (const stored of record.project.assets) {
      const { thumbnail, ...asset } = stored
      const url = asset.file ? objectUrl(asset.file) : asset.url
      let thumb = thumbnail ? objectUrl(thumbnail) : asset.thumb
      if (!thumb && asset.kind === 'image') thumb = url
      if (!thumb && asset.kind === 'video') thumb = (await mediaInfo(url, 'video')).thumb
      assets.push({ ...asset, url, thumb })
    }
    return { ...record.project, assets }
  } catch (error) {
    created.forEach(url => URL.revokeObjectURL(url))
    throw error
  }
}

export async function deleteProject(id: string): Promise<void> {
  await transaction('readwrite', store => store.delete(id))
}

function parseTimestamp(value: string): number {
  const match = /^(\d{2,}):(\d{2}):(\d{2})[,.](\d{3})$/.exec(value)
  if (!match || Number(match[2]) > 59 || Number(match[3]) > 59) throw new Error(`Invalid SRT timestamp: ${value}`)
  return Number(match[1]) * 3600 + Number(match[2]) * 60 + Number(match[3]) + Number(match[4]) / 1000
}

/** Parse plain text only: subtitle markup is never interpreted as HTML. */
export function parseSrt(text: string): Cue[] {
  const normalized = text.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n').trim()
  if (!normalized) return []
  return normalized.split(/\n[\t ]*\n+/).map((block, index) => {
    const lines = block.split('\n')
    if (!/^\d+$/.test(lines[0].trim())) throw new Error(`Invalid SRT cue number at block ${index + 1}.`)
    const timing = /^\s*(\S+)\s+-->\s+(\S+)\s*$/.exec(lines[1] || '')
    if (!timing) throw new Error(`Invalid SRT timing at block ${index + 1}.`)
    const start = parseTimestamp(timing[1]), end = parseTimestamp(timing[2])
    if (end <= start) throw new Error(`SRT cue ${index + 1} must end after it starts.`)
    const content = lines.slice(2).join('\n')
    if (!content.trim()) throw new Error(`SRT cue ${index + 1} has no text.`)
    return { id: uid(), start, end, text: content }
  })
}

function timestamp(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) throw new Error('SRT times must be finite, nonnegative seconds.')
  const milliseconds = Math.round(seconds * 1000)
  if (!Number.isSafeInteger(milliseconds) || milliseconds < 0) throw new Error('SRT times must be finite, nonnegative seconds.')
  const hours = Math.floor(milliseconds / 3_600_000)
  const minutes = Math.floor(milliseconds / 60_000) % 60
  const wholeSeconds = Math.floor(milliseconds / 1000) % 60
  return `${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}:${String(wholeSeconds).padStart(2, '0')},${String(milliseconds % 1000).padStart(3, '0')}`
}

export function toSrt(cues: Cue[]): string {
  return cues.map((cue, index) => {
    const start = timestamp(cue.start), end = timestamp(cue.end)
    if (cue.end <= cue.start || start === end) throw new Error(`SRT cue ${index + 1} must end after it starts (at millisecond precision).`)
    const text = cue.text.replace(/\r\n?/g, '\n').trim()
    if (!text || /\n[\t ]*\n/.test(text)) throw new Error(`SRT cue ${index + 1} needs text without blank lines.`)
    return `${index + 1}\n${start} --> ${end}\n${text}`
  }).join('\n\n') + (cues.length ? '\n' : '')
}
