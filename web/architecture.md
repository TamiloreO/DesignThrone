# DesignThrone

A local video cutting desk for creators who want to work inside a browser, without accounts or uploads. Precise, tactile, editorial. Show the work, not a marketing page. Labels describe actions: “Add media”, “Split at playhead”.

## Interface

The three design sources are the original stylesheets and screenshots at TamiloreO/style-labs (0ddec06). Mission Control uses an Apollo instrumentation desk: graphite green panels, small IBM Plex Mono readouts, Barlow Condensed lettering, amber #e9b65b keys and status-green cues. The three offset strokes in the wordmark represent sequential cuts. Rams / Braun recasts them as a speaker grille: warm enamel, lower-case Roboto, tactile rounded keys and forest-green switches with a burnt-orange needle. Dark Deco uses gold and rose against ink, condensed capitals, stepped brass rules, squared burgundy key shadows. Each changes shape, typography and affordances, never the underlying footage. The main focus is the player, flanked by a media rack and contextual controls, with a horizontal transport over a ruler and cut tracks. Use short hover and press feedback; no page animation competes with playback. Preserve a fixed monitor with tabbed tools on narrow screens. Provide accessible names, visible focus and touch-sized inputs.

## Runtime

React with TypeScript, Vite and locally bundled fonts, lucide-react for command glyphs. Vite emits a relative dist directory, including a no-Jekyll marker, for a static host. No server, remote font requests, telemetry, account or database service. Pure timeline functions supply immutable edits and undo snapshots. HTML media, canvas and Web Audio provide playback and real-time MediaRecorder export using supported codecs. IndexedDB stores local assets alongside project snapshots. Sample media is distributed with source credits. Treat user-supplied strings as text and file objects as local blobs. Test model invariants and check the site from the GitHub project path before release.

## Clip effects and cuts

Incoming transitions draw a held outgoing frame over the beginning of the current clip without moving audio or subtitles. Stickers are stored by local asset name, clip-relative seconds, normalized center and short-edge size. Clips may carry up to eight overlays. Splits and range cuts preserve source timing and avoid duplicating a transition at a new cut. The shared canvas renderer supplies both preview and export.
