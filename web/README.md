# DesignThrone Web

A local, single-sequence video editor with three workspaces adapted from [Style Labs](https://github.com/TamiloreO/style-labs). Use a current desktop version of Chrome or Edge for the widest codec support. Modern mobile browsers differ in supported file types, playback behavior, canvas effects and recording formats.

## First cut

The first visit opens a sample montage. Choose **Projects > New project** for a clean timeline. Use **Import media** or drop local files into the editor. Video and photos append to the timeline; the last imported audio file becomes the looping soundtrack. Use + to reuse a source. Select a timeline clip, drag its edges to trim it or drag the clip to reorder. The ruler and the preview scrubber change the playhead. Split with S. Use the inspector to add effects, text, captions and fades.

Save with Ctrl+S. **Projects** lists edits and original blobs saved in IndexedDB on this site and browser. There is no remote account, transfer between devices, or automatic backup. Browser storage limits, private sessions and clearing site data affect saved projects. Keep originals. This edition does not read or write the Windows `.dtproj` format.

Choose **Export**, confirm settings and leave the tab active until recording completes. Download the resulting video before closing the dialog. The recording takes roughly the duration of the edit. Browser, OS and available memory dictate which formats work, and the requested frame rate is a target. The Windows build is preferable for long projects, frame-accurate delivery and standardized H.264/AAC encoding.

## Transitions, stickers and cuts (1.1)

Select a clip and use the second row of the Inspector. On a phone, tap **Inspector** at the bottom first.

* **Transitions:** Select the incoming clip or click its join label on the timeline. Try Dissolve, Wipe left or right, Slide left, Dip black or Flash white. The selected duration (0.1 to 2 seconds) is capped at the incoming clip length. These transitions hold the previous final frame and reveal the new shot without shortening the sequence or overlapping the audio. Use **Preview join** to watch it, or **Cut** to remove the effect.
* **Stickers:** Choose from 20 built-in designs. Drag the sticker on the paused preview or use the position controls. Adjust size, opacity and clip-relative start/end times, or choose **Full clip**. The layer picker lets you edit or remove any of up to eight stickers per clip. Artwork by Twitter, Inc. and contributors via [Twemoji](https://github.com/jdecked/twemoji) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), converted to transparent PNG. Include a credit when sharing videos with stickers.
* **Cut range (X):** Set two markers in seconds within one clip, using **Mark** at the playhead or typing times. Times snap to frames. Leave at least one frame before and after the section. **Cut out** removes it and closes the gap in one undoable edit. For edge cuts use **Trim in** or **Trim out**. Captions and music remain on project time, so check them after shortening the edit.

## Build and test

Use Node 22.13+ and pnpm 11.25.0. Run `pnpm install --frozen-lockfile`, `pnpm test` and `pnpm build`. For local development run `pnpm dev`. `python3 tests/browser.py` tests built files under `/DesignThrone/` with Python Playwright, Chromium, FFmpeg and ffprobe. It creates a disposable local test project, not a real account. Run `python3 tests/effects_browser.py` to verify range cuts, undo/redo, transitions, dragging, persistence, audio and decoded export pixels. Set `TEST_FORMAT=MP4` for browsers with MP4 support.

Serve the contents of `dist/` over HTTPS (or localhost), including `.nojekyll`, with `index.html` at the publishing root. Paths are relative. No app server, secrets or build-time environment variables are required. For GitHub Pages use a dedicated `gh-pages` deployment branch, folder `/`. Avoid double-clicking the HTML file: module, storage and media APIs need an origin. For a local preview use `python3 -m http.server 8000 --directory dist` and visit `http://localhost:8000`.

See `public/credits.txt` for the NASA media archive and design credits. Sample footage uses a camera move over a NASA photograph. No sponsorship or endorsement is implied.
