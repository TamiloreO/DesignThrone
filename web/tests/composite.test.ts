import test from 'node:test'
import assert from 'node:assert/strict'
import { blank, makeClip, total, type Asset, type Sticker } from '../src/model'
import { compositeTransition, incomingTransition, stickerBox, visibleStickers } from '../src/composite'
import { Player } from '../src/player'

const asset: Asset = { id: 'shared', name: 'Shared source', kind: 'video', url: './source.mp4', thumb: '', duration: 10, width: 640, height: 360 }
const clip = () => ({ ...makeClip(asset), start: 0, end: 2 })
const sticker = (overrides: Partial<Sticker> = {}): Sticker => ({ id: 's', kind: 'Rocket', x: .5, y: .5, size: .2, start: .1, end: .4, opacity: .7, ...overrides })

test('incoming transition starts at the new clip, respects speed and does not change timeline duration', () => {
  const c = { ...clip(), transition: 'Dissolve', transitionSeconds: .5, speed: 2 }
  const project = { ...blank(), assets: [asset], clips: [clip(), c] }
  assert.equal(total(project), 3)
  assert.equal(incomingTransition(c, 0, .25), undefined)
  assert.equal(incomingTransition({ ...c, transition: 'Cut' }, 1, .25), undefined)
  assert.equal(incomingTransition({ ...c, transition: 'Unknown' }, 1, .25), undefined)
  assert.deepEqual(incomingTransition(c, 1, 0), { kind: 'Dissolve', seconds: .5, progress: 0 })
  assert.equal(incomingTransition(c, 1, .25)?.progress, .5)
  assert.equal(incomingTransition(c, 1, .5), undefined)
})

test('transition seconds default to .5, clamp to .1–2, and never exceed the clip', () => {
  const c = { ...clip(), transition: 'Wipe left' }
  assert.equal(incomingTransition(c, 1, 0)?.seconds, .5)
  assert.equal(incomingTransition({ ...c, transitionSeconds: NaN }, 1, 0)?.seconds, .5)
  assert.equal(incomingTransition({ ...c, transitionSeconds: 0 }, 1, 0)?.seconds, .1)
  assert.equal(incomingTransition({ ...c, end: 5, transitionSeconds: 9 }, 1, 0)?.seconds, 2)
  assert.equal(incomingTransition({ ...c, end: .04 }, 1, 0)?.seconds, .04)
  assert.equal(incomingTransition(c, 1, -.1), undefined)
})

test('sticker visibility uses half-open local timeline windows and caps each clip at eight', () => {
  const c = { ...clip(), speed: 4, stickers: [sticker()] }
  assert.equal(visibleStickers(c, .099).length, 0)
  assert.equal(visibleStickers(c, .1).length, 1)
  assert.equal(visibleStickers(c, .399).length, 1)
  assert.equal(visibleStickers(c, .4).length, 0)
  assert.equal(visibleStickers({ ...c, stickers: Array.from({ length: 12 }, (_, i) => sticker({ id: String(i) })) }, .2).length, 8)
  assert.equal(visibleStickers({ ...c, stickers: [sticker({ start: NaN }), sticker({ end: .1 }), sticker({ start: -1 })] }, .2).length, 0)
})

test('sticker size uses the short edge, preserves square aspect, and clamps geometry and opacity', () => {
  assert.deepEqual(stickerBox(sticker(), 1600, 900), { x: 710, y: 360, side: 180, opacity: .7 })
  assert.deepEqual(stickerBox(sticker(), 900, 1600), { x: 360, y: 710, side: 180, opacity: .7 })
  assert.deepEqual(stickerBox(sticker({ x: -5, y: 5, size: 9, opacity: 3 }), 100, 200), { x: -40, y: 160, side: 80, opacity: 1 })
  assert.equal(stickerBox(sticker({ size: 0 }), 100, 100).side, 5)
})

type Draw = { image: unknown; args: number[]; alpha: number; color: string }
class Context {
  globalAlpha = 1; globalCompositeOperation = 'source-over'; filter = 'none'; fillStyle = '#000'
  draws: Draw[] = []; rectangles: number[][] = []; fills: { color: string; alpha: number }[] = []; texts: string[] = []
  private stack: { alpha: number; color: string }[] = []
  constructor(public canvas: Canvas) {}
  save() { this.stack.push({ alpha: this.globalAlpha, color: this.fillStyle }) }
  restore() { const state = this.stack.pop()!; this.globalAlpha = state.alpha; this.fillStyle = state.color }
  setTransform() {} translate() {} rotate() {} scale() {} beginPath() {} clip() {}
  rect(...args: number[]) { this.rectangles.push(args) }
  fillRect() { this.fills.push({ color: this.fillStyle, alpha: this.globalAlpha }) }
  drawImage(image: unknown, ...args: number[]) { this.draws.push({ image, args, alpha: this.globalAlpha, color: this.fillStyle }) }
  measureText(text: string) { return { width: text.length * 7 } }
  strokeText() {} fillText(text: string) { this.texts.push(text) }
}
class Canvas {
  width = 640; height = 360; ctx = new Context(this)
  getContext() { return this.ctx }
}
const asContext = (ctx: Context) => ctx as unknown as CanvasRenderingContext2D
const incoming = {} as CanvasImageSource, outgoing = {} as CanvasImageSource

test('dissolve and slide composite a held outgoing layer beneath incoming motion', () => {
  const ctx = new Canvas().ctx
  compositeTransition(asContext(ctx), incoming, outgoing, 640, 360, { kind: 'Dissolve', seconds: .5, progress: .25 })
  assert.deepEqual(ctx.draws.map(d => [d.image, d.alpha]), [[outgoing, 1], [incoming, .25]])
  assert.equal(ctx.globalAlpha, 1)
  ctx.draws = []
  compositeTransition(asContext(ctx), incoming, outgoing, 640, 360, { kind: 'Slide left', seconds: .5, progress: .25 })
  assert.deepEqual(ctx.draws.map(d => d.args), [[-160, 0, 640, 360], [480, 0, 640, 360]])
})

test('directional wipes reveal the incoming layer from opposite edges', () => {
  for (const [kind, x] of [['Wipe left', 480], ['Wipe right', 0]] as const) {
    const ctx = new Canvas().ctx
    compositeTransition(asContext(ctx), incoming, outgoing, 640, 360, { kind, seconds: .5, progress: .25 })
    assert.deepEqual(ctx.rectangles, [[x, 0, 160, 360]])
    assert.deepEqual(ctx.draws.map(d => d.image), [outgoing, incoming])
  }
})

test('dip and flash pass through black or white and switch layers only at midpoint', () => {
  for (const [kind, color] of [['Dip black', '#000'], ['Flash white', '#fff']] as const) {
    for (const p of [0, .25, .5, .75]) {
      const ctx = new Canvas().ctx
      compositeTransition(asContext(ctx), incoming, outgoing, 640, 360, { kind, seconds: .5, progress: p })
      assert.equal(ctx.fills.at(-1)?.color, color)
      assert.equal(ctx.draws[0].image, p < .5 ? outgoing : incoming)
      assert.equal(ctx.draws[0].alpha, Math.abs(2 * p - 1))
    }
  }
})

test('cut or missing predecessor draws only the incoming layer', () => {
  for (const transition of [undefined, { kind: 'Dissolve', seconds: .5, progress: 0 }]) {
    const ctx = new Canvas().ctx
    compositeTransition(asContext(ctx), incoming, undefined, 640, 360, transition)
    assert.deepEqual(ctx.draws.map(d => d.image), [incoming])
  }
})

function replace(name: string, value: unknown) {
  const original = Object.getOwnPropertyDescriptor(globalThis, name)
  Object.defineProperty(globalThis, name, { configurable: true, writable: true, value })
  return () => { if (original) Object.defineProperty(globalThis, name, original); else Reflect.deleteProperty(globalThis, name) }
}

function environment() {
  const videos: Video[] = [], images: ImageDouble[] = [], canvases: Canvas[] = []
  class Video extends EventTarget {
    src = ''; duration = 10; readyState = 0; videoWidth = 640; videoHeight = 360
    seeking = false; muted = true; paused = true; ended = false; playbackRate = 1; preload = ''; playsInline = false
    plays = 0; private time = 0
    get currentTime() { return this.time }
    set currentTime(value: number) {
      this.time = value; this.seeking = true
      setTimeout(() => { this.seeking = false; this.dispatchEvent(new Event('seeked')) }, 4)
    }
    load() { if (this.src) setTimeout(() => { this.readyState = 2; this.dispatchEvent(new Event('loadeddata')) }, 4) }
    pause() { this.paused = true }
    async play() { this.paused = false; this.plays++ }
    removeAttribute() { this.src = '' }
  }
  class ImageDouble extends EventTarget {
    naturalWidth = 0; naturalHeight = 0; private url = ''
    get src() { return this.url }
    set src(value: string) {
      this.url = value
      if (value) setTimeout(() => { this.naturalWidth = 256; this.naturalHeight = 256; this.dispatchEvent(new Event('load')) }, 8)
    }
  }
  const restore = [
    replace('AudioContext', undefined),
    replace('HTMLVideoElement', Video),
    replace('Image', class extends ImageDouble { constructor() { super(); images.push(this) } }),
    replace('location', { origin: 'https://editor.test' }),
    replace('document', { baseURI: 'https://editor.test/DesignThrone/', createElement(kind: string) {
      if (kind === 'canvas') { const canvas = new Canvas(); canvases.push(canvas); return canvas }
      const video = new Video(); videos.push(video); return video
    } }),
  ]
  return { videos, images, canvases, restore: () => restore.reverse().forEach(fn => fn()) }
}

test('seek awaits separate muted same-source decoding and stickers, then paints captions once', async () => {
  const env = environment(), canvas = new Canvas(), player = new Player(canvas as unknown as HTMLCanvasElement)
  const previous = { ...clip(), title: 'Previous title', stickers: [sticker({ start: 0, end: 2 })] }
  const current = { ...clip(), start: 4, end: 6, transition: 'Dissolve', stickers: [sticker()] }
  const project = { ...blank(), clips: [previous, current], assets: [asset], captions: [{ id: 'c', start: 0, end: 4, text: 'Caption' }] }
  try {
    await player.seek(project, 2.25)
    assert.equal(env.videos.length, 2)
    assert.equal(env.videos[0].src, env.videos[1].src)
    const live = env.videos.find(v => Math.abs(v.currentTime - 4.25) < 1e-8)!
    const freeze = env.videos.find(v => Math.abs(v.currentTime - (2 - 1 / project.fps)) < 1e-8)!
    assert.ok(live); assert.ok(freeze)
    assert.ok(env.videos.every(v => v.muted && v.paused && v.plays === 0 && !v.seeking))
    assert.ok(env.images.every(image => image.naturalWidth > 0))
    assert.deepEqual(canvas.ctx.texts, ['Caption'])
    assert.ok(env.canvases.some(c => c.ctx.texts.includes('Previous title')))
    assert.ok(env.canvases.every(c => !c.ctx.texts.includes('Caption')))
    assert.equal(canvas.ctx.draws.at(-1)?.alpha, .5)
    assert.equal(env.canvases.flatMap(c => c.ctx.draws).filter(d => env.images.includes(d.image as any)).length, 2)
    const frozenCanvas = canvas.ctx.draws.at(-2)?.image
    await player.seek(project, 2.3)
    assert.equal(env.videos.length, 2)
    assert.equal(canvas.ctx.draws.at(-2)?.image, frozenCanvas)
    await player.seek(project, 2.5)
    assert.equal(canvas.ctx.draws.at(-1)?.alpha, 1)
    // First clip never requests a transition/freeze, even with transition metadata.
    await player.seek({ ...project, clips: [{ ...previous, transition: 'Dissolve' }] }, .2)
    assert.equal(env.videos.length, 2)
    assert.equal(canvas.ctx.draws.at(-1)?.alpha, 1)
  } finally { player.destroy(); env.restore() }
})


test('playing uses the same transition compositor without ever playing the outgoing freeze', async () => {
  const env = environment(), canvas = new Canvas(), player = new Player(canvas as unknown as HTMLCanvasElement)
  const previous = { ...clip(), end: .12, title: 'Previous' }
  const current = { ...clip(), start: 4, end: 4.2, transition: 'Slide left', transitionSeconds: .1, stickers: [sticker({ start: 0, end: .2 })] }
  const project = { ...blank(), clips: [previous, current], assets: [asset], fps: 60 }
  const times: number[] = []
  try {
    await player.play(project, .12, true, t => times.push(t))
    assert.equal(times[0], .12)
    assert.equal(times.at(-1), total(project))
    assert.ok(times.every((t, i) => i === 0 || t >= times[i - 1]))
    assert.equal(env.videos.length, 2)
    const live = env.videos.find(v => v.plays > 0)!
    const freeze = env.videos.find(v => v.plays === 0)!
    assert.ok(live); assert.ok(freeze)
    assert.ok(freeze.muted && freeze.paused)
    assert.equal(freeze.currentTime, .12 - 1 / 60)
    // A slide moves the incoming canvas from the right; later frames return to an ordinary cut.
    assert.ok(canvas.ctx.draws.some(d => d.args[0] > 0))
    assert.equal(canvas.ctx.draws.at(-1)?.args[0], 0)
    assert.ok(env.canvases.flatMap(c => c.ctx.draws).some(d => env.images.includes(d.image as any)))
  } finally { player.destroy(); env.restore() }
})

test('a superseded seek cannot paint stale layers after a newer seek', async () => {
  const env = environment(), canvas = new Canvas(), player = new Player(canvas as unknown as HTMLCanvasElement)
  const project = { ...blank(), clips: [clip(), { ...clip(), start: 4, end: 6, transition: 'Dissolve', stickers: [sticker()] }], assets: [asset] }
  try {
    const first = player.seek(project, 2.25)
    // Allow the first request past debounce, but supersede it while media and PNGs are loading.
    await new Promise(resolve => setTimeout(resolve, 32))
    const second = player.seek(project, .5)
    await Promise.all([first, second])
    assert.equal(canvas.ctx.draws.length, 1)
    assert.equal(canvas.ctx.draws[0].alpha, 1)
    const live = env.videos.find(v => Math.abs(v.currentTime - .5) < 1e-8)
    assert.ok(live)
  } finally { player.destroy(); env.restore() }
})
