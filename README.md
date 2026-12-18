# DesignThrone

**[Open the web editor](https://tamiloreo.github.io/DesignThrone/)** · [Windows setup](windows/README.md) · [iOS setup](ios/README.md)

DesignThrone edits video on your device, without an account or watermark. Windows and iOS share a C++20 timeline. The browser edition runs independently and saves projects in the current browser.

## Version 1.1 for Windows and web

Select the second clip or a later one. Open **Effects** (`Ctrl+T`) on Windows or **Transitions** in the web inspector. Choose a hard cut or one of six transitions. The editor holds the previous clip's last frame while the next clip starts, preserving the audio and timeline length.

Add up to eight timed stickers per clip in **Effects** on Windows or **Stickers** on the web. On the web, pause playback to drag a sticker in the preview. To remove a section of a clip, open **Cuts** (`Ctrl+K`) on Windows or **Cut range** (`X`) on the web. One undo restores the section. Music and captions stay at their project times.

The iOS app is unchanged. The public site is deployed separately. Use the local builds below to test the version in this source tree. To run the Windows engine and renderer tests on Linux with g++, Mono, FFmpeg and ffprobe installed, run `bash windows/test-portable.sh` from the repository root.

## Try the web editor

Press Play on the sample project, then pause and press **S** to split a clip. Choose **Projects → New project** to import your own footage. The theme selector next to Export switches between Mission Control, Rams / Braun and Dark Deco.

To run the [web source](web/README.md) locally with Node.js 22.13+ and pnpm 11.25.0:

```sh
cd web
pnpm install --frozen-lockfile
pnpm dev
```

Open `http://localhost:3000/`. Run `pnpm test` and `pnpm build` from `web/` to check the code and produce `web/dist/`. GitHub Pages serves the root of `gh-pages`, not `main`. Pushing source changes here does not update the live site.

## Windows PC

See [Windows setup and builds](windows/README.md) for the desktop editor, setup executable, portable distribution and tests. [First edit and shortcuts](windows/Packaging/Quick-start.txt).

## iPhone and iPad

See [iOS setup and first edit](ios/README.md) for Xcode setup, the controls, supported formats and a release checklist. An iPhone-only install needs a signed build such as [TestFlight](docs/testflight.md). The unsigned simulator workflow does not distribute an app.

## iOS features in this revision

- Named projects, autosave, duplicate, rename and reopen, with support for the original single-project file.
- Import movies from Photos or Files, then use a zoomable thumbnail timeline, drag trimming, frame stepping, split, duplicate, reorder, delete, undo and redo.
- Set clip speed, filters, color, cropping, rotation, mirroring, titles, volume and fades. Mix a looping soundtrack and add timed captions manually or from SRT.
- Choose the output canvas and frame rate, export MP4 with progress and cancellation, then save to Photos or share.

The portable engine and Swift persistence tests run without the Apple SDK. The SwiftUI interface, custom compositor, codec behavior and app signing require separate Apple-platform checks. The design documents below describe future scope too, not a list of verified shipping features.

## Documents

- [docs/features.md](docs/features.md) - the full feature specification, with priorities and competitor baselines
- [docs/roadmap.md](docs/roadmap.md) - phased build plan with exit criteria
- [docs/competitive-analysis.md](docs/competitive-analysis.md) - what CapCut, LumaFusion, Final Cut Pro, Resolve, Premiere, iMovie, VN, InShot, KineMaster, and Edits actually ship, and where the gaps are
- [docs/architecture.md](docs/architecture.md) - repository layout, module boundaries, and the decisions behind them
- [docs/project-format.md](docs/project-format.md) - the versioned JSON project manifest
- [docs/testflight.md](docs/testflight.md) - what has to exist in App Store Connect, and how the upload pipeline works

## Repository layout

```
core/       Portable C++20 editing engine: timeline model, edit operations, persistence
windows/    Desktop application, renderer, native bridge, tests and installer
web/        Browser editor, local sample media, tests and production build configuration
ios/        SwiftUI app, AVFoundation renderer, XcodeGen definition and tests
docs/       Specifications, roadmap, and decision records
```

## Build and test the core

```
cd core
cmake -S . -B build -DCMAKE_BUILD_TYPE=Debug
cmake --build build
ctest --test-dir build --output-on-failure
```

The core has no platform dependencies and no external libraries, so it builds on macOS, Windows, and Linux. CI runs the same suite on all three, in Debug and Release.

Apps talk to the core through `core/include/vx/c_api.h`, a plain C ABI. That keeps Swift and the Windows front end free of C++ interop, and lets the C++ internals change without touching either app.

## Constraints that shape the design

- App Store uploads must be built with Xcode 26 or later against the iOS 26 SDK (required since April 28, 2026). The deployment target can still be lower, so the plan is iOS 18 minimum with iOS 26 features behind availability checks.
- Everything that edits footage runs on device. No uploads, no per-use AI credits, no watermarks.
- The engine is written in portable C++ with no Apple frameworks inside it, so the Windows build reuses it unchanged.

## Not yet decided

- Product name and bundle identifier
- Monetization split between one-time purchase and subscription
- Whether a template marketplace ships in v1 (it triggers extra App Store review obligations)
