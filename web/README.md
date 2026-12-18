# DesignThrone Web

A local, single-sequence video editor with three workspaces adapted from [Style Labs](https://github.com/TamiloreO/style-labs). Use a current desktop version of Chrome or Edge for the widest codec support. Modern mobile browsers differ in supported file types, playback behavior, canvas effects and recording formats.

## First cut

The first visit opens a sample montage. Choose **Projects > New project** for a clean timeline. Use **Import media** or drop local files into the editor. Video and photos append to the timeline; the last imported audio file becomes the looping soundtrack. Use + to reuse a source. Select a timeline clip, drag its edges to trim it or drag the clip to reorder. The ruler and the preview scrubber change the playhead. Split with S. Use the inspector to add effects, text, captions and fades.

Save with Ctrl+S. **Projects** lists edits and original blobs saved in IndexedDB on this site and browser. There is no remote account, transfer between devices, or automatic backup. Browser storage limits, private sessions and clearing site data affect saved projects. Keep originals. This edition does not read or write the Windows `.dtproj` format.

Choose **Export**, confirm settings and leave the tab active until recording completes. Download the resulting video before closing the dialog. The recording takes roughly the duration of the edit. Browser, OS and available memory dictate which formats work, and the requested frame rate is a target. The Windows build is preferable for long projects, frame-accurate delivery and standardized H.264/AAC encoding.

## Build and test

Use Node 22.13+ and pnpm 11.25.0. Run `pnpm install --frozen-lockfile`, `pnpm test` and `pnpm build`. For local development run `pnpm dev`. `python3 tests/browser.py` tests built files under `/DesignThrone/` with Python Playwright, Chromium, FFmpeg and ffprobe. It creates a disposable local test project, not a real account.

Serve the contents of `dist/` over HTTPS (or localhost), including `.nojekyll`, with `index.html` at the publishing root. Paths are relative. No app server, secrets or build-time environment variables are required. For GitHub Pages use a dedicated `gh-pages` deployment branch, folder `/`. Avoid double-clicking the HTML file: module, storage and media APIs need an origin. For a local preview use `python3 -m http.server 8000 --directory dist` and visit `http://localhost:8000`.

See `public/credits.txt` for the NASA media archive and design credits. Sample footage uses a camera move over a NASA photograph. No sponsorship or endorsement is implied.
