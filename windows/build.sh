#!/usr/bin/env bash
set -Eeuo pipefail
export LC_ALL=C
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
cd -- "$here"
fail() { printf 'build: %s\n' "$*" >&2; exit 1; }
[[ $# -le 1 ]] || fail 'usage: build.sh [ABSOLUTE_OUTPUT_DIRECTORY]'
if [[ $# == 1 ]]; then
    [[ $1 == /* ]] || fail 'output directory must be absolute'
    output=$1
else
    output="$here/../build/windows"
fi
for tool in x86_64-w64-mingw32-g++ mcs makensis zip unzip sha256sum python3; do
    command -v "$tool" >/dev/null || fail "missing dependency: $tool (see README.md)"
done
output=$(realpath -m -- "$output")
repo=$(cd .. && pwd -P)
case "$output" in
    /|"$repo"|"$here"|"$here"/*|"$repo/core"|"$repo/core"/*|/tmp/dt-pack|/tmp/dt-pack/*)
        fail 'choose a dedicated output directory outside source and test payload directories' ;;
esac
mkdir -p -- "$output"
work=$(mktemp -d "$output/.dt-build.XXXXXXXX")
installer_pid= portable_pid=
cleanup() {
    local status=$?
    trap - EXIT INT TERM
    for pid in "$installer_pid" "$portable_pid"; do
        if [[ -n $pid ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi
    done
    rm -rf -- "$work"
    exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
pin=$(sed -n 's/^SHA-256: //p' Packaging/Third-party.txt | tr -d '\r')
url=$(sed -n 's/^Original package: //p' Packaging/Third-party.txt | tr -d '\r')
[[ $pin =~ ^[0-9a-f]{64}$ && $url == https://* ]] || fail 'invalid pinned media metadata'
# Metadata must continue to match this reviewed release; never trust a live checksum endpoint.
[[ $pin == b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd ]] || fail 'media release pin changed; review before building'
if [[ -n ${FFMPEG_ZIP:-} ]]; then
    [[ -f $FFMPEG_ZIP ]] || fail "FFMPEG_ZIP does not exist: $FFMPEG_ZIP"
    media=$(realpath -- "$FFMPEG_ZIP")
else
    command -v curl >/dev/null || fail 'curl is required for the fallback download'
    media="$work/media.zip"
    curl --fail --location --retry 3 --proto '=https' --proto-redir '=https' --output "$media" "$url"
fi
printf '%s  %s\n' "$pin" "$media" | sha256sum --check --strict -
unzip -tq "$media"
stage="$work/staging"
mkdir -p "$stage/Tools"
# Select exactly the four redistributed media files, dropping archive directories.
mapfile -t members < <(python3 - "$media" <<'PY'
import sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as z:
    for suffix in ('/bin/ffmpeg.exe', '/bin/ffprobe.exe', '/README.txt', '/LICENSE'):
        matches = [n for n in z.namelist() if n.endswith(suffix) and not n.endswith('/')]
        if len(matches) != 1:
            sys.exit('Expected exactly one archive member: ' + suffix)
        print(matches[0])
PY
)
[[ ${#members[@]} == 4 ]] || fail 'unexpected media archive layout'
unzip -j -q "$media" "${members[@]}" -d "$stage/Tools"
cp -- ../LICENSE "$stage/LICENSE.txt"
cp -- Packaging/Third-party.txt Packaging/Quick-start.txt Packaging/DesignThrone.exe.config "$stage/"
printf 'Compiling x64 native timeline engine...\n'
x86_64-w64-mingw32-g++ -std=c++20 -O2 -static -shared -Wl,--export-all-symbols -s \
    -I../core/include Native/bridge.cpp \
    ../core/src/{arith,model,project_io,time,timeline}.cpp -o "$stage/vxcore.dll"
printf 'Compiling x64 desktop app...\n'
mcs -sdk:4.8 -langversion:7.2 -optimize+ -platform:x64 -target:winexe \
    -win32icon:Packaging/DesignThrone.ico -r:System.Windows.Forms -r:System.Drawing \
    -r:System.Web.Extensions -out:"$stage/DesignThrone.exe" App/*.cs
# Both jobs read an immutable payload. Hard links avoid copying the large media binaries.
mkdir "$work/portable"
cp -al -- "$stage" "$work/portable/DesignThrone"
setup=DesignThrone-1.0.0-Setup-x64.exe
portable=DesignThrone-1.0.0-Portable-x64.zip
printf 'Compressing installer and portable ZIP in parallel...\n'
makensis "-DPAYLOAD=$stage" "-DOUTPUT=$work/$setup" Packaging/Installer.nsi &
installer_pid=$!
(cd "$work/portable" && zip -q -9 -r "$work/$portable" DesignThrone) &
portable_pid=$!
wait "$installer_pid" || fail 'NSIS compression failed'
installer_pid=
wait "$portable_pid" || fail 'portable compression failed'
portable_pid=
# Replace only these managed build products, and only after both jobs succeed.
rm -rf -- "$output/staging"
mv -- "$stage" "$output/staging"
mv -f -- "$work/$setup" "$output/$setup"
mv -f -- "$work/$portable" "$output/$portable"
printf 'Built:\n  %s\n  %s\nPayload: %s\n' "$output/$setup" "$output/$portable" "$output/staging"
printf 'Verify with: bash %q %q\n' "$here/verify.sh" "$output"
