import test from 'node:test'
import assert from 'node:assert/strict'
import { importFile, peaks, saveProject, listProjects, loadProject, deleteProject, parseSrt, toSrt } from '../src/media'
import { blank, type Asset } from '../src/model'

function replace(name: string, value: unknown): () => void {
  const descriptor = Object.getOwnPropertyDescriptor(globalThis, name)
  Object.defineProperty(globalThis, name, { configurable: true, writable: true, value })
  return () => { if (descriptor) Object.defineProperty(globalThis, name, descriptor); else Reflect.deleteProperty(globalThis, name) }
}

// An asynchronous, structured-cloning IDB double: data outlives each connection.
function memoryIDB() {
  const records = new Map<string, unknown>()
  let created = false
  return {
    open() {
      const request: any = {}
      const db = {
        objectStoreNames: { contains: () => created },
        createObjectStore() { created = true }, close() {},
        transaction(_store: string, _mode: string) {
          const tx: any = {}
          const operation = (value: unknown) => {
            const result = { result: structuredClone(value), error: null }
            queueMicrotask(() => tx.oncomplete?.())
            return result
          }
          tx.objectStore = () => ({
            put(value: any) { records.set(value.id, structuredClone(value)); return operation(value.id) },
            get(id: string) { return operation(records.get(id)) },
            getAll() { return operation([...records.values()]) },
            delete(id: string) { records.delete(id); return operation(undefined) },
          })
          return tx
        },
      }
      queueMicrotask(() => { request.result = db; if (!created) request.onupgradeneeded?.(); request.onsuccess?.() })
      return request
    },
  }
}

const audioAsset = (file?: Blob): Asset => ({ id: 'audio', name: 'audio.wav', kind: 'audio', url: 'audio.wav', thumb: '', duration: 1, width: 0, height: 0, file })

test('SRT normalizes BOM/CRLF, keeps untrusted tags as literal text and round trips', () => {
  const cues = parseSrt('\uFEFF1\r\n00:00:01,020 --> 00:00:03,500\r\n<b>Hello</b>\r\n<script>x</script>\r\n\r\n2\r\n01:02:03.004 --> 01:02:04,005\r\nWorld\r\n')
  assert.equal(cues.length, 2)
  assert.equal(cues[0].start, 1.02)
  assert.equal(cues[0].text, '<b>Hello</b>\n<script>x</script>')
  const output = toSrt(cues)
  assert.match(output, /01:02:03,004 --> 01:02:04,005/)
  assert.ok(!output.includes('\r'))
  assert.deepEqual(parseSrt(output).map(({ id, ...cue }) => cue), cues.map(({ id, ...cue }) => cue))
  assert.deepEqual(parseSrt(' \r\n'), [])
  assert.equal(toSrt([]), '')
})

test('SRT rejects invalid numbering, timestamps, order and empty or ambiguous text', () => {
  for (const text of ['x\n00:00:00,000 --> 00:00:01,000\nText', '1\n00:60:00,000 --> 01:00:01,000\nText', '1\n00:00:02,000 --> 00:00:01,000\nText', '1\n00:00:00,000 --> 00:00:01,000']) assert.throws(() => parseSrt(text), /SRT/)
  for (const cue of [ { start: NaN, end: 1, text: 'X' }, { start: -1, end: 1, text: 'X' }, { start: 1, end: 1.0001, text: 'X' }, { start: 0, end: 1, text: 'a\n\nb' } ]) assert.throws(() => toSrt([{ id: 'c', ...cue }]), /SRT/)
})

test('image import reads dimensions, fixes duration and preserves a usable URL', async () => {
  const restore = replace('Image', class {
    naturalWidth = 1280; naturalHeight = 720; onload?: () => void
    set src(_value: string) { queueMicrotask(() => this.onload?.()) }
  })
  try {
    const file = new File(['pixels'], 'still.png', { type: 'image/png' })
    const asset = await importFile(file)
    assert.equal(asset.kind, 'image'); assert.equal(asset.duration, 5)
    assert.equal(asset.width, 1280); assert.equal(asset.height, 720)
    assert.equal(asset.thumb, asset.url); assert.equal(asset.file, file)
    assert.equal(await (await fetch(asset.url)).text(), 'pixels')
    URL.revokeObjectURL(asset.url)
  } finally { restore() }
})

test('video and audio import read metadata and video captures a real image thumbnail', async () => {
  const restore = replace('document', { createElement(kind: string) {
    if (kind === 'canvas') return { width: 0, height: 0, getContext: () => ({ drawImage() {} }), toDataURL: () => 'data:image/jpeg;base64,dGh1bWI=' }
    return { duration: 12.5, videoWidth: 1920, videoHeight: 1080, readyState: 2,
      pause() {}, removeAttribute() {}, load() { if ((this as any).src) queueMicrotask(() => (this as any).onloadedmetadata?.()) } }
  } })
  try {
    for (const kind of ['video', 'audio']) {
      const asset = await importFile(new File(['media'], `${kind}.mp4`, { type: `${kind}/mp4` }))
      assert.equal(asset.duration, 12.5)
      assert.equal(asset.width, kind === 'video' ? 1920 : 0)
      assert.equal(asset.height, kind === 'video' ? 1080 : 0)
      assert.equal(asset.thumb, kind === 'video' ? 'data:image/jpeg;base64,dGh1bWI=' : '')
      URL.revokeObjectURL(asset.url)
    }
  } finally { restore() }
})

test('unsupported file, empty file, codec failures and timeouts are clear errors', async () => {
  await assert.rejects(importFile(new File(['x'], 'x.txt', { type: 'text/plain' })), /Unsupported/)
  await assert.rejects(importFile(new File([], 'x.png', { type: 'image/png' })), /empty/)
  const restoreImage = replace('Image', class { onerror?: () => void; set src(_value: string) { queueMicrotask(() => this.onerror?.()) } })
  try { await assert.rejects(importFile(new File(['bad'], 'x.png', { type: 'image/png' })), /unsupported codec/) } finally { restoreImage() }
  const restoreDocument = replace('document', { createElement: () => ({ pause() {}, removeAttribute() {}, load() { if ((this as any).src) queueMicrotask(() => (this as any).onerror?.()) } }) })
  try { await assert.rejects(importFile(new File(['bad'], 'x.mp4', { type: 'video/mp4' })), /unsupported codec/) } finally { restoreDocument() }
  const restoreTimer = replace('setTimeout', (callback: () => void) => { queueMicrotask(callback); return 0 })
  const restoreSlow = replace('Image', class { set src(_value: string) {} })
  try { await assert.rejects(importFile(new File(['slow'], 'x.png', { type: 'image/png' })), /timed out/) } finally { restoreSlow(); restoreTimer() }
})

test('waveforms are 320 normalized multichannel peaks and close the audio context', async () => {
  let closed = 0
  const restore = replace('AudioContext', class {
    async decodeAudioData() { return { length: 640, numberOfChannels: 2, getChannelData: (channel: number) => Float32Array.from({ length: 640 }, (_, i) => i === 0 ? channel ? -0.8 : 0.4 : 0) } }
    async close() { closed++ }
  })
  try {
    const result = await peaks(audioAsset(new Blob(['audio'])))
    assert.equal(result.length, 320); assert.equal(result[0], 1)
    assert.ok(result.slice(1).every(value => value === 0)); assert.equal(closed, 1)
    assert.deepEqual(await peaks({ ...audioAsset(), kind: 'image' }), [])
    assert.deepEqual(await peaks(audioAsset({ size: 64 * 1024 * 1024 + 1 } as Blob)), [])
  } finally { restore() }
})

test('silent, unavailable and failed audio decoding are safe', async () => {
  const absent = replace('AudioContext', undefined)
  try { assert.deepEqual(await peaks(audioAsset()), []) } finally { absent() }
  for (const fail of [false, true]) {
    const restore = replace('AudioContext', class {
      async decodeAudioData() { if (fail) throw new Error('codec'); return { length: 320, numberOfChannels: 1, getChannelData: () => new Float32Array(320) } }
      async close() {}
    })
    try { assert.deepEqual(await peaks(audioAsset(new Blob(['a']))), fail ? [] : Array(320).fill(0)) } finally { restore() }
  }
})

test('IDB saves full media and metadata, recreates URLs and preserves relative samples', async () => {
  const restore = replace('indexedDB', memoryIDB())
  try {
    const project = blank(); project.name = 'Saved edit'
    const file = new Blob(['original image'], { type: 'image/png' })
    const oldUrl = URL.createObjectURL(file)
    project.assets = [ { id: 'local', name: 'local.png', kind: 'image', url: oldUrl, thumb: oldUrl, duration: 5, width: 100, height: 50, file }, { id: 'sample', name: 'Sample', kind: 'video', url: './samples/video.mp4', thumb: './samples/poster.jpg', duration: 10, width: 1920, height: 1080 } ]
    project.captions = [{ id: 'cue', start: 0, end: 2, text: '<b>Literal</b>' }]
    await saveProject(project)
    URL.revokeObjectURL(oldUrl)
    const listing = await listProjects()
    assert.equal(listing.length, 1); assert.equal(listing[0].name, 'Saved edit'); assert.ok(listing[0].updated > 0)
    const loaded = await loadProject(project.id)
    assert.notEqual(loaded.assets[0].url, oldUrl)
    assert.equal(loaded.assets[0].thumb, loaded.assets[0].url)
    assert.equal(await (await fetch(loaded.assets[0].url)).text(), 'original image')
    assert.deepEqual(loaded.assets[1], project.assets[1])
    assert.deepEqual(loaded.captions, project.captions)
    assert.equal(loaded.aspect, project.aspect)
    URL.revokeObjectURL(loaded.assets[0].url)
    await deleteProject(project.id)
    assert.deepEqual(await listProjects(), [])
    await assert.rejects(loadProject(project.id), /not found/)
    await deleteProject(project.id)
  } finally { restore() }
})

test('IDB persists blob thumbnails and media with no original File reference', async () => {
  const restore = replace('indexedDB', memoryIDB())
  const mediaUrl = URL.createObjectURL(new Blob(['video'], { type: 'video/mp4' }))
  const thumbUrl = URL.createObjectURL(new Blob(['poster'], { type: 'image/png' }))
  try {
    const project = blank()
    project.assets = [{ id: 'v', name: 'video', kind: 'video', url: mediaUrl, thumb: thumbUrl, duration: 2, width: 20, height: 10 }]
    await saveProject(project)
    URL.revokeObjectURL(mediaUrl); URL.revokeObjectURL(thumbUrl)
    const loaded = await loadProject(project.id)
    assert.equal(await (await fetch(loaded.assets[0].url)).text(), 'video')
    assert.equal(await (await fetch(loaded.assets[0].thumb)).text(), 'poster')
    URL.revokeObjectURL(loaded.assets[0].url); URL.revokeObjectURL(loaded.assets[0].thumb)
  } finally { URL.revokeObjectURL(mediaUrl); URL.revokeObjectURL(thumbUrl); restore() }
})

test('unavailable persistence returns a useful error', async () => {
  const restore = replace('indexedDB', undefined)
  try { await assert.rejects(listProjects(), /storage is unavailable/) } finally { restore() }
})
