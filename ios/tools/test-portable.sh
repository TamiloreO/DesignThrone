#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
build=$(mktemp -d)
trap 'rm -rf "$build"' EXIT
cmake -S core -B "$build" -DCMAKE_BUILD_TYPE=Debug
cmake --build "$build" --parallel 4
ctest --test-dir "$build" --output-on-failure
runtime=-lstdc++
if [[ $(uname -s) == Darwin ]]; then runtime=-lc++; fi
swiftc -swift-version 5 -I core/include \
  -import-objc-header ios/VideoEditor/VideoEditor-Bridging-Header.h \
  ios/VideoEditor/Engine/*.swift ios/VideoEditor/Editor/ProjectStore.swift \
  ios/PortableTests/main.swift "$build/libvxcore.a" "$runtime" -o "$build/bridge-tests"
"$build/bridge-tests"
