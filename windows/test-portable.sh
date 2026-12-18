#!/usr/bin/env bash
# Native behavior checks on Linux using Mono and local FFmpeg, not a Windows install test.
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
for tool in g++ mcs mono ffmpeg ffprobe; do command -v "$tool" >/dev/null; done
g++ -std=c++20 -O2 -fPIC -shared -Icore/include windows/Native/bridge.cpp \
    core/src/{arith,model,project_io,time,timeline}.cpp -o "$work/libvxcore.so"
common=(-sdk:4.8 -langversion:7.2 -r:System.Drawing windows/App/Models.cs windows/App/StickerArt.cs)
mcs "${common[@]}" -r:System.Web.Extensions -out:"$work/EngineTests.exe" \
    windows/App/TimelineEngine.cs windows/Tests/EngineTests.cs
LD_LIBRARY_PATH="$work${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" mono "$work/EngineTests.exe"
mcs "${common[@]}" -out:"$work/RenderTests.exe" windows/App/{ProcessTools,Renderer,RenderEffects}.cs \
    windows/Tests/{RenderTests,VisualTests}.cs
(cd "$work" && mono RenderTests.exe)
