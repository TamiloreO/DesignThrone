# DesignThrone for iPhone and iPad

This is a native iOS 18+ source project. A ZIP of the code cannot be installed on an iPhone. Use one of the following routes.

## Install or test

**With a Mac:** Install Xcode 26 with an iOS simulator runtime. From the project root:

```sh
brew install xcodegen
cd ios
xcodegen generate
open VideoEditor.xcodeproj
```

Select the `VideoEditor` scheme and an iPhone simulator. Run Product > Test to run the native media tests, then Product > Run to open the app. Drag a short video into the simulator's Photos app to test import. For a connected iPhone or iPad, select your own team under Signing & Capabilities, choose an available bundle identifier if needed, enable Developer Mode on the device and select it as the run destination. Keep local signing overrides out of the shared project.

**Without a Mac:** The GitHub Actions **Core tests** workflow can run the unsigned simulator tests on a branch containing this revision. A successful test run is not an installable build. For a phone installation, complete the [TestFlight setup](../docs/testflight.md), then manually run the **TestFlight** workflow from the verified branch. Store `APPLE_TEAM_ID`, `ASC_KEY_ID`, `ASC_ISSUER_ID` and `ASC_KEY_P8` in GitHub Actions secrets, never in source or chat. After Apple processes the build, assign it to your internal test group and install through Apple's TestFlight app.

## Make a first edit

1. Use **Choose from Photos** or **Browse Files**. The **+** menu adds more clips. Imports copy playable movies to app storage. Keep enough space for the sources and the exported file.
2. Tap a clip, drag either mint grip, or use the single-frame trim and extend controls in the bottom strip. Scroll the strip for more actions. Drag the ruler to scrub. The transport buttons step in project frames. The scissors split the clip under the playhead, while the trash button removes the selected clip.
3. **Edit clip** changes the speed (0.25× to 4×), framing, color, filter, title, volume and fades. **Done** applies all changes as one undo step. **Earlier**, **Later** and **Duplicate** operate on the selected clip. Undo and redo are session-only.
4. **Canvas & music** chooses 16:9, 9:16, 1:1 or 4:5, a short edge of 720, 1080 or 2160 pixels, and 24, 25, 30 or 60 fps. The Music tab imports one audio file, looping it to cover the timeline. Set clip volume to zero for music alone.
5. **Captions** adds text at the paused playhead or opens a UTF-8 SRT file. Edit the timecodes and text, leaving a blank line between cues. Use **Prepare SRT file** then **Share SRT** for a separate file. Done renders captions into the video. Cues are tied to project time, so check timing again after rearranging clips. They are not generated from speech.
6. Tap the export icon. Check the duration, dimensions and frame rate, then tap **Export video**. Keep the app in front. Choose **Save to Photos** or **Share or save to Files** before closing the result. Exports initially live in temporary storage.
7. The folder opens **Projects**. Create, rename, duplicate or reopen edits. Swipe a non-active project to delete its edit file. Copies share the source media. Deleting an edit does not reclaim source storage. The original `current.vxproj` is used for the first project. Never downgrade an edited library without a backup, as older versions do not retain new settings.

Keyboard: Space plays or pauses, Command-B splits, Delete removes the selection, Command-Z undoes and Shift-Command-Z redoes.

## Checks and limits

The portable tests need Swift, CMake and a C++20 compiler. Run `bash ios/tools/test-portable.sh` from the repository root. They check the real C/Swift bridge, timing, settings, captions, project copies and malformed files, not AVFoundation.

The `VideoEditorTests` target creates its own short, silent H.264 fixtures. It tests portrait/mono and square/color exports, duration, dimensions, sampled pixels, and missing media. It needs an Apple SDK and simulator. Do not treat a syntax check or portable test pass as an iOS build.

Before distributing, use a physical device to test a portrait movie with sound, a silent landscape movie and an imported soundtrack together. Try trimming, speed changes, captions, an undo/redo cycle and a relaunch. Compare the saved MP4 with preview for orientation, title position, caption timing, audio sync and the final frame. Test cancellation, Photos permission denial and a long export. Repeat on iPad and in landscape.

This revision uses one main video sequence, original clip audio, one looping music bed and SDR output. Picture fades go through black, not an overlapping dissolve. MP4 codec and maximum practical resolution depend on AVFoundation and hardware. Multi-layer editing, voiceover recording, automatic transcription, HDR mastering and background export are not included. Edits and imported footage are local, not synced. Removing the app can remove the entire library.
