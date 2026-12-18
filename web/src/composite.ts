import { duration, type Clip, type Sticker } from './model'

const finite = (value: number, fallback: number) => Number.isFinite(value) ? value : fallback
const clamp = (value: number, low: number, high: number) => Math.min(high, Math.max(low, value))
const transitions = new Set(['Dissolve', 'Wipe left', 'Wipe right', 'Slide left', 'Dip black', 'Flash white'])

/** Incoming transitions occupy the beginning of this clip, never its predecessor's timeline. */
export function incomingTransition(clip: Clip, index: number, local: number) {
  const kind = clip.transition ?? 'Cut'
  const seconds = Math.min(duration(clip), clamp(finite(clip.transitionSeconds ?? .5, .5), .1, 2))
  if (index === 0 || !transitions.has(kind) || local < 0 || local >= seconds || seconds <= 0) return undefined
  return { kind, seconds, progress: clamp(local / seconds, 0, 1) }
}

/** [start,end) is measured in local timeline seconds, independent of source speed. */
export function visibleStickers(clip: Clip, local: number): Sticker[] {
  return (Array.isArray(clip.stickers) ? clip.stickers.slice(0, 8) : []).filter(sticker =>
    sticker && typeof sticker.kind === 'string' && Number.isFinite(sticker.start) && Number.isFinite(sticker.end) &&
    sticker.start >= 0 && sticker.end > sticker.start && sticker.start <= local && local < sticker.end)
}

export function stickerBox(sticker: Sticker, width: number, height: number) {
  const side = Math.min(width, height) * clamp(finite(sticker.size, .2), .05, .8)
  return {
    x: width * clamp(finite(sticker.x, .5), 0, 1) - side / 2,
    y: height * clamp(finite(sticker.y, .5), 0, 1) - side / 2,
    side,
    opacity: clamp(finite(sticker.opacity, 1), 0, 1),
  }
}

/** Composite opaque clip layers. Captions deliberately belong to neither input. */
export function compositeTransition(ctx: CanvasRenderingContext2D, incoming: CanvasImageSource, outgoing: CanvasImageSource | undefined,
  width: number, height: number, transition?: ReturnType<typeof incomingTransition>) {
  ctx.save()
  ctx.setTransform(1, 0, 0, 1, 0, 0)
  ctx.filter = 'none'
  ctx.globalAlpha = 1
  ctx.globalCompositeOperation = 'source-over'
  ctx.fillStyle = '#000'
  ctx.fillRect(0, 0, width, height)
  if (!transition || !outgoing) {
    ctx.drawImage(incoming, 0, 0, width, height)
    ctx.restore()
    return
  }
  const { kind, progress: p } = transition
  if (kind === 'Dip black' || kind === 'Flash white') {
    ctx.fillStyle = kind === 'Flash white' ? '#fff' : '#000'
    ctx.fillRect(0, 0, width, height)
    ctx.globalAlpha = Math.abs(2 * p - 1)
    ctx.drawImage(p < .5 ? outgoing : incoming, 0, 0, width, height)
  } else if (kind === 'Slide left') {
    ctx.drawImage(outgoing, -p * width, 0, width, height)
    ctx.drawImage(incoming, (1 - p) * width, 0, width, height)
  } else {
    ctx.drawImage(outgoing, 0, 0, width, height)
    if (kind === 'Dissolve') ctx.globalAlpha = p
    else {
      // Wipe left travels right-to-left; wipe right travels left-to-right.
      ctx.beginPath()
      ctx.rect(kind === 'Wipe left' ? (1 - p) * width : 0, 0, p * width, height)
      ctx.clip()
    }
    ctx.drawImage(incoming, 0, 0, width, height)
  }
  ctx.restore()
}
